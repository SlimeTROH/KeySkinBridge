using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal static partial class LnCutAdjust
    {
        const string TrackStart="-- [KeyBridge-Track-Begin]",TrackEnd="-- [KeyBridge-Track-End]";
        const string TrackFields="nearX,nearY,farX,farY,nearW,nearH,farW,farH,anchorX,anchorY,angle,rotation,flipX,flipY,order";
        internal static TrackLayout SavedTrack(string script)
        {
            if(string.IsNullOrEmpty(script) || !script.Contains(TrackStart))return null;
            var m=Regex.Match(script,Regex.Escape(TrackStart)+@"\s+do\s+local center,width=([0-9.]+),([0-9.]+)");
            if(!m.Success)throw new InvalidDataException("轨道参数不完整。");
            double Read(int index)=>double.Parse(m.Groups[index].Value,CultureInfo.InvariantCulture)*100;
            return new TrackLayout(Math.Round(Read(1),4),Math.Round(Read(2),4));
        }
        static byte[] SetFields(byte[] data,byte[] extra,params int[] ids)
        {
            using(var ms=new MemoryStream())
            {
                foreach(var f in ReadProtoRawFields(data,0,data.Length))
                    if(!ids.Contains(f.Id))ms.Write(data,f.RawStart,f.RawLength);
                ms.Write(extra,0,extra.Length);
                return ms.ToArray();
            }
        }
        static string MapRow(string text,TrackLayout.Map map,bool cap=false)
        {
            var fields=ReverseSkin.NoteList(text).ToArray();
            if(fields.Length<(cap?6:10))throw new InvalidDataException("无法识别自定义音符坐标。");
            double Read(int n)=>double.Parse(fields[n],CultureInfo.InvariantCulture);
            if(!cap)
            {
                fields[0]=SmallHands.Num(map.X(Read(0)));
                fields[2]=SmallHands.Num(map.X(Read(2)));
                for(int i=10;i<fields.Length;i++) if(fields[i].StartsWith("{"))fields[i]=MapRow(fields[i],map,true);
            }
            foreach(int i in cap?new[]{0,2}:new[]{4,6})fields[i]=SmallHands.Num(Read(i)*map.Factor);
            return "{"+string.Join(",",fields)+"}";
        }
        // Preserve note bitmaps, lane IDs, Y values and the original script. Screen
        // artwork is transformed once at export. Native track-layer children inherit
        // their parent's X transform; applying it to those children would double it.
        internal static byte[] PlaceTracks(byte[] data,ref string lua,TrackLayout tracks,double aspect,int keys,
            TrackLayout.Map source=null)
        {
            var layout=new VMsg(data);
            var key=layout.M(1).M(7);
            // MetaModeKey field 1 locks the settings. Only field 3 selects 3D.
            if(key.I(3)!=0 || lua.Contains("TouchAreaPolygon") && Regex.IsMatch(lua,@"(?m)^\s*local shapes\s*=\s*\{") ||
                Regex.IsMatch(lua,@"(?m)^\s*local plane=-?\d+\s*$"))throw new InvalidDataException(TrackLayout.Unsupported);
            var saved=SavedTrack(lua);
            lua=StripBlock(lua,TrackStart,TrackEnd);
            var paths=Regex.Match(lua,@"(?m)^[ \t]*local paths[ \t]*=[ \t]*(\{[^\r\n]*\})[ \t]*\r?$");
            if(paths.Success && lua.Contains("legacyNoteGeometry"))
            {
                var rows=ReverseSkin.NoteList(paths.Groups[1].Value).ToArray();
                var lanes=rows.Select(x=>ReverseSkin.NoteNumbers(x,10)).ToArray();
                if(lanes.Length!=keys || lanes.Any(a=>a==null || Math.Abs(a[0]-a[2])>.001 || Math.Abs(a[4]-a[6])>.001 ||
                    Math.Abs(a[5]-a[7])>.002 || a[4]<=0 || Math.Abs(a[3]-a[1])<.1))
                    throw new InvalidDataException(TrackLayout.Unsupported);
                var first=lanes.First();
                for(int i=1;i<keys;i++)
                    if(lanes[i][0]<=lanes[i-1][0] || Math.Abs(lanes[i][1]-first[1])>.003 ||
                       (lanes[i][3]>lanes[i][1])!=(first[3]>first[1]))throw new InvalidDataException(TrackLayout.Unsupported);
                double left=first[0]+(first[8]-.5)*first[4],right=lanes.Last()[0]+(lanes.Last()[8]+.5)*lanes.Last()[4];
                var centers=lanes.Select(a=>a[0]+a[8]*a[4]).ToArray();
                double span=TrackLayout.Extent(centers,first[4],lanes.Last()[4],left,right,out var midpoint);
                source=new TrackLayout.Map(tracks,midpoint,span,centers);
                string moved="{"+string.Join(",",rows.Select(r=>MapRow(r,source)))+"}";
                var literal=paths.Groups[1];
                lua=lua.Remove(literal.Index,literal.Length).Insert(literal.Index,moved);
            }
            else if(lua.Contains("legacyNoteGeometry"))throw new InvalidDataException("无法识别此版本的自定义轨道。");
            if(source==null)
            {
                double scale=key.N(5);if(scale<=0)scale=1;
                double w=1679.506*scale*Math.Min(1,aspect*1080/1920d)/(1080*aspect);
                if(lua.Contains("PlayNoteKeySkin in charge"))w=1679.506*scale/1920d;
                source=new TrackLayout.Map(tracks,saved?.Center/100??.5,saved?.Width/100??w);
            }
            var bar=Regex.Match(lua,@"(?m)^\s*local "+TrackFields+@"=([^\r\n]+)");
            if(bar.Success)
            {
                var literal=bar.Groups[1];
                lua=lua.Remove(literal.Index,literal.Length).Insert(literal.Index,MapRow("{"+literal.Value+"}",source).Trim('{','}'));
            }
            // Existing bridge viewport code resizes the note child on both axes.
            // Its X is now owned by the track parent. Keep its vertical adjustment.
            lua=lua.Replace("baseScale.x*ratio,baseScale.y*(straight", "baseScale.x,baseScale.y*(straight")
                   .Replace("baseScale.x * ratio, baseScale.y * (straight","baseScale.x, baseScale.y * (straight");
            string body=Skin.ReadScript("StraightTrack.lua").Replace("TRACK_CENTER",SmallHands.Num(tracks.Center/100))
                .Replace("TRACK_WIDTH",SmallHands.Num(tracks.Width/100));
            const string cleanup="-- Ordinary Key skips the skin OnFinish binding.";
            if(!lua.Contains(cleanup))lua=lua.TrimEnd()+"\n"+Skin.ReadScript("UnityListeners.lua")+"\n"+Skin.SceneCleanup(keys);
            lua=lua.Insert(lua.IndexOf(cleanup,StringComparison.Ordinal),body+"\n");
            data=ReplaceBlob(data,1,meta=>ReplaceBlob(meta,7,k=>SetFields(k,new Pb().Int(6,1).Int(7,1).ToArray(),6,7)));
            using(var dest=new MemoryStream())
            {
                foreach(var f in ReadProtoRawFields(data,0,data.Length))
                {
                    if(f.Id!=3 || f.Wire!=2){dest.Write(data,f.RawStart,f.RawLength);continue;}
                    var buf=new byte[f.PayloadLength];
                    Buffer.BlockCopy(data,f.PayloadOffset,buf,0,buf.Length);
                    var m=new VMsg(buf);var p=m.M(6);var img=m.M(7);
                    string name=m.M(3).S(3);
                    bool touch=m.I(1)==(int)Usage.Touch;
                    bool image=m.I(2)==5000 || m.I(2)==5002 || m.I(2)==5004 || m.I(2)==4900;
                    if(p.I(7)!=2 && p.I(7)!=3 && (touch || (image && (m.I(1)==99 || m.I(1)==0))))
                    {
                        double screen=1080*aspect;
                        double x=p.N(4)/(p.I(9)==0?100:screen)+p.N(11)/(p.I(13)==0?100:screen);
                        double w=img.N(6)/(img.I(17)==0?100:screen), h=img.N(7)/(img.I(18)==0?100:1080);
                        bool linked=p.I(15)!=0;
                        double cx=x+(.5-(p.I(2)%3)*.5)*w;
                        if(touch || linked || m.M(5).I(1)==7 || m.M(5).I(1)==15 || source.Art(name,cx,w,h))
                        {
                            double left=source.X(x), newWidth=w*source.Factor;
                            int touchLane=img.I(12);
                            if(touch && touchLane>=1 && touchLane<=keys && w>0)
                            {
                                // Some skins use touch rectangles spanning most of the screen
                                // even with a narrow playfield. Align the rectangles by lane.
                                double l=source.Boundary(touchLane-1,keys);
                                newWidth=source.Boundary(touchLane,keys)-l;
                                left=l+(p.I(2)%3)*.5*newWidth;
                                linked=false;
                            }
                            if(linked)
                            {
                                int lane=m.All(4).FirstOrDefault(c=>c.I(1)==1)?.I(3)??img.I(12);
                                if(lane>=1 && lane<=keys)
                                {
                                    left=(tracks.Left+(lane-.5)*tracks.Width/keys)/100+
                                        p.N(11)/(p.I(13)==0?100:screen)*source.Factor;
                                    linked=false;
                                }
                            }
                            if(!linked)
                                buf=ReplaceBlob(buf,6,z=>SetFields(z,new Pb().Real(4,left*100).ToArray(),4,9,11,13,15));
                            if(w>0)buf=ReplaceBlob(buf,7,z=>SetFields(z,new Pb().Real(6,newWidth*100).ToArray(),6,17));
                        }
                    }
                    WriteBlob(dest,3,buf);
                }
                // The stock mobile touch map can span the original screen even
                // after moving Track Scale. Give each lane a real V touch region.
                if(!layout.All(3).Any(m=>m.I(1)==(int)Usage.Touch))
                {
                    var ids=new HashSet<int>(layout.All(3).Select(m=>m.M(3).I(5)));
                    int id=1660000000;
                    for(int i=0;i<keys;i++)
                    {
                        while(!ids.Add(++id)) {}
                        double left=source.Boundary(i,keys);
                        var zone=new Module{
                            Name="touch-"+(i+1),Kind=Kind.TouchRect,Usage=Usage.Touch,Pivot=6,
                            X=left*100,Y=0,Alpha=0,Layer=Layer.Foreground,
                            Content=new Pb().Real(6,100*(source.Boundary(i+1,keys)-left)).Real(7,100).Int(12,i+1)
                        };
                        WriteBlob(dest,3,zone.Write(i,id,layout.M(1).S(3)).ToArray());
                    }
                    if(!layout.Ints(2).Contains(20))WriteBlob(dest,2,new byte[]{20});
                }
                return dest.ToArray();
            }
        }
    }
}
