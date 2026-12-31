using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KeySkin
{
    internal static partial class SmallHands
    {
        const string Header="# KeyBridge-SmallHands ";
        static readonly Encoding Utf8=new UTF8Encoding(false);
        // Keep the source entry in its own directory. Include paths, atlas
        // references, actions, judgement events and audio retain their scope.
        internal static string Original(Archive source,string entry)
        {
            string code=source.Text(entry);
            if(!code.StartsWith(Header,StringComparison.Ordinal)) return entry;
            var m=Regex.Match(code,@"^# KeyBridge-SmallHands \d+%\s+@include (kb-base-[0-9a-f]+\.mui)\s");
            if(!m.Success) throw new InvalidDataException("小手手入口缺少原始脚本。");
            string original=Archive.Resolve(Archive.Dir(entry),m.Groups[1].Value);
            if(!source.HasOwn(original)) throw new InvalidDataException("缺少备份脚本 "+original);
            return original;
        }

        internal static Conversion.Result Legacy(string input,string output,Action<string> log,double aspect,int pct,string stock,string stem=null,TopCover cover=null,bool keepScale=false,TrackLayout tracks=null)
        {
            var result=new Conversion.Result();
            output=Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            string tmp=Path.Combine(output,".keyskin-"+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                using(var archive=new Archive(input,stock))
                {
                    var modes=archive.EntryPoints(aspect);
                    var entries=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
                    var skip=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var meta=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int requestedPercent=pct;
                    var requestedCover=cover;
                    foreach(var pair in modes)
                    {
                        int k=pair.Key;
                        pct=requestedPercent;cover=requestedCover;
                        var track=tracks??TrackLayout.FromLegacy(archive.Text(pair.Value));
                        string dir=Archive.Dir(pair.Value),orig=Original(archive,pair.Value);
                        string entry=Archive.Resolve(dir,"script-key-"+k+"K.mui");
                        string info=archive.Closest("preview.json",pair.Value);
                        if(info!=null) meta.Add(info);
                        if(orig!=pair.Value)
                        {
                            skip.Add(orig);
                            skip.Add(orig.Substring(0,orig.Length-4)+"-progress.png");
                            string prefix=orig.Substring(0,orig.Length-4)+"-view-";
                            foreach(var f in archive.Names.Where(n=>n.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && n.EndsWith(".mui",StringComparison.OrdinalIgnoreCase))) skip.Add(f);
                        }
                        if(keepScale && orig!=pair.Value)
                        {
                            var saved=Regex.Match(archive.Text(pair.Value),@"^# KeyBridge-SmallHands (\d+)%");
                            if(saved.Success && int.TryParse(saved.Groups[1].Value,out int old) && old>=40 && old<100) pct=old;
                        }
                        if(orig!=pair.Value && cover==null)
                        {
                            var prior=Regex.Match(archive.Text(pair.Value),@"(?m)^# KeyBridge-Sudden ([0-9,]+)");
                            if(prior.Success) cover=TopCover.Parse(prior.Groups[1].Value);
                        }
                        if(cover!=null && cover.Opacity>0)
                            entries[Archive.Resolve(dir,TopCover.File)]=cover.Texture();
                        if(cover?.Opacity==0) skip.Add(Archive.Resolve(dir,TopCover.File));
                        if(pct==100 && track==null && !(cover!=null && cover.Opacity>0))
                        {
                            entries[entry]=Utf8.GetBytes(archive.Text(orig));
                            continue;
                        }
                        string id="kb-base-"+Guid.NewGuid().ToString("N").Substring(0,12);
                        entries[Archive.Resolve(dir,id+".mui")]=Utf8.GetBytes(archive.Text(orig));
                        var doc=new Mui(archive,orig,k,aspect);
                        var head=new StringBuilder().AppendLine(Header+pct+"%").AppendLine("@include "+id+".mui");
                        if(cover!=null && cover.Opacity>0)
                            head.AppendLine("# KeyBridge-Sudden "+string.Join(",",cover.Height,cover.Width,cover.Fade,cover.Opacity,cover.X,cover.Y));
                        if(track!=null)head.AppendLine("# KeyBridge-Track "+Num(track.Center)+","+Num(track.Width));
                        if(pct==100 && track==null)
                        {
                            head.AppendLine("@unit 720").AppendLine(CoverNode(Num(cover.Left)+"%,"+Num(100-cover.Top)+"%",
                                cover.Width+"%,"+cover.Height+"%"));
                            entries[entry]=Utf8.GetBytes(head.ToString());
                            log("  "+k+"K   ·   上隐 "+cover.Height+"%");
                            continue;
                        }
                        if(pct<100 && !doc.Parts.ContainsKey("progress"))
                            entries[Archive.Resolve(dir,id+"-progress.png")]=OsuSkin.MakeSolidPng(8,4,new OsuColor(255,255,255,210));
                        using(var images=new Images(archive,doc))
                        {
                            doc.NaturalExtent=(p,h)=>{
                                var pic=images.Texture(p,"tex");
                                if(pic==null && p.Props.ContainsKey("frame")) pic=images.Frames(p,"frame",true)?.Items.FirstOrDefault();
                                return pic==null?0:(h?pic.LogicalWidth:pic.LogicalHeight);
                            };
                            var map=track?.Legacy(doc,images,k);
                            if(map!=null)
                            {
                                log("  "+k+"K   ·   "+track.Label);
                                if(pct==100)
                                {
                                    head.Append(new LegacyView(doc,k,1,0,aspect,true,map).Build(id,cover));
                                    entries[entry]=Utf8.GetBytes(head.ToString());
                                    continue;
                                }
                            }
                            // A perpendicular plane is linear. For a tilted plane
                            // interpolate its inverse projection between common screen ratios.
                            double prev=0;
                            var stops=doc.ThreeD ? new[]{1d,1.25,4d/3,1.5,1.6,5d/3,16d/9,2d,2.4}.Where(a=>a<aspect-.00001).ToList() : new List<double>();
                            stops.Add(aspect);
                            for(int i=0;i<=stops.Count;i++)
                            {
                                bool wide=i==stops.Count;
                                double end=wide?aspect:stops[i];
                                string path=id+"-view-"+i+".mui";
                                head.AppendLine("@includex "+(wide?"":"<"+Num(end)+" ")+path);
                                entries[Archive.Resolve(dir,path)]=Utf8.GetBytes(new LegacyView(doc,k,pct/100d,prev,end,wide,map).Build(id,cover));
                                prev=end;
                            }
                        }
                        entries[entry]=Utf8.GetBytes(head.ToString());
                        log("  "+k+"K   ·   小手手 "+pct+"%   ·   "+(doc.ThreeD?"斜轨透视适配":"直轨等比适配"));
                    }
                    foreach(string path in meta)
                    {
                        var info=archive.Info(path);
                        if(info.TryGetValue("title",out object title) && title is string)
                            info["title"]=cover?.Tag(Title((string)title,pct))??Title((string)title,pct);
                        entries[path]=Utf8.GetBytes(new JavaScriptSerializer().Serialize(info));
                    }
                    using(var stream=new FileStream(tmp,FileMode.CreateNew))
                    using(var zip=new ZipArchive(stream,ZipArchiveMode.Create))
                    {
                        foreach(string path in archive.Names)
                        {
                            if(skip.Contains(path) || entries.ContainsKey(path)) continue;
                            using(var dest=zip.CreateEntry(path,CompressionLevel.NoCompression).Open()) archive.CopyTo(path,dest);
                        }
                        foreach(var item in entries) Conversion.Write(zip,item.Key,item.Value);
                    }
                    if(stem==null) stem=Directory.Exists(input)?Program.InputName(input):Path.GetFileNameWithoutExtension(input);
                    string file=Conversion.Commit(tmp,output,cover?.Tag(Title(stem,pct))??Title(stem,pct),".msz");
                    result.Files.Add(file);
                    log("  已生成 4.x    "+Path.GetFileName(file));
                }
                return result;
            }
            finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }

        static string CoverNode(string pos,string size)=>
            "_kb_sudden_mask\r\n    tex="+TopCover.File+"\r\n    anchor=0\r\n    zindex=99\r\n    pos="+pos+"\r\n    size="+size;
        sealed class LegacyView
        {
            readonly Mui doc;
            readonly int keys;
            readonly double ratio,lo,hi,width;
            readonly bool wide;
            readonly LegacyCamera cam;
            readonly TrackLayout.Map map;
            readonly StringBuilder code=new StringBuilder("@unit 720\r\n");
            internal LegacyView(Mui d,int count,double scale,double a,double b,bool isWide,TrackLayout.Map placement=null)
            {
                map=placement;
                doc=d;keys=count;ratio=scale;lo=a;hi=b;wide=isWide;width=d.SourceWidth;
                cam=new LegacyCamera(d.Angle);
            }
            double At(double a)=>wide?ratio:ratio*a/doc.SourceAspectRatio;
            static string Term(double value,bool plus,string unit="")=>(value>0 && plus?"+":"")+Num(value)+unit;
            // The MUI parser supports signed sums of %, width units and constants.
            // Express centre-relative positions directly to avoid a fixed tablet size.
            string ValueAt(bool center,Func<double,double> f)
            {
                double b=f(At(hi)),slope=wide?0:(b-f(At(lo)))/(hi-lo);
                double constant=b-slope*hi;
                if(!(Math.Abs(constant)<1e8 && Math.Abs(slope)<1e8)) throw new InvalidDataException("透视坐标超出有效范围。");
                string s=center?"50%":"";
                if(Math.Abs(constant)>.000001) s+=Term(constant,s.Length!=0);
                if(Math.Abs(slope)>.000001) s+=Term(slope*1280/720,s.Length!=0,"w");
                return s.Length>0?s:"0";
            }
            string Len(double v)=>ValueAt(false,q=>q*v);
            string Pos(double v)=>ValueAt(true,q=>q*v);
            void Row(string name,string value)=>code.Append("    ").Append(name).Append('=').AppendLine(value);
            void Touch(Part p)
            {
                code.AppendLine("touch");
                if(map!=null && (p==null || !p.Props.Keys.Any(s=>s.StartsWith("rect") || s.StartsWith("array"))))
                {
                    Row("type","1");
                    for(int i=0;i<keys;i++)
                        Row("rect"+(i+1),Pos(width*(map.Boundary(i,keys)-.5))+","+Pos(-360)+","+Len(width*(map.Boundary(i+1,keys)-map.Boundary(i,keys)))+","+Len(720));
                    return;
                }
                if(p==null || !p.Props.Keys.Any(s=>s.StartsWith("rect") || s.StartsWith("array")))
                {
                    Row("type","1");
                    for(int i=0;i<keys;i++) Row("rect"+(i+1),Pos(width*(i/(double)keys-.5))+","+Pos(-360)+","+Len(width/keys)+","+Len(720));
                    return;
                }
                int type=(int)doc.Number(p,"type",1);
                foreach(var e in p.Props.Where(e=>Regex.IsMatch(e.Key,@"^(rect|array)\d*$")))
                {
                    Value v=e.Value;
                    var args=v.Text.Split(',');
                    int start=type==10?1:0;
                    int shape=type==4?3:type;
                    if(start==1 && !int.TryParse(args[0],out shape)) continue;
                    for(int j=start;j<args.Length;j++)
                    {
                        bool x=(j-start)%2==0;
                        double val=Measure.Eval(args[j],720/v.Unit,x?v.BasisW:v.BasisH,width);
                        if(map!=null && x)
                        {
                            if(shape==2) throw new InvalidDataException("圆形触区不适用于横向直轨调整。");
                            if(shape==1)
                            {
                                int k=int.TryParse(Regex.Match(e.Key,@"\d+$").Value,out var number)?number:1;
                                double l=map.Boundary(k-1,keys);
                                val=width*(j==start?l:map.Boundary(k,keys)-l);
                            }
                            else val=map.X(val/width)*width;
                        }
                        args[j]=shape==3 || j-start<2 ? Pos(val-(x?width/2:360)) : Len(val);
                    }
                    Row(e.Key,string.Join(",",args));
                }
            }
            void Node(Part p)
            {
                bool lane=p.Name.StartsWith("note-") || p.Name=="bar" || p.Name.StartsWith("bar-");
                bool child=doc.DrawParent(p)!=null;
                bool mapped=false;
                if(map!=null)
                {
                    Part parent=doc.DrawRoot(p);
                    double w0=doc.DrawnExtent(parent,true)/1280;
                    double cx=doc.Coord(parent,"pos",true)/1280+(.5-doc.GridAnchor(parent)%3*.5)*w0;
                    mapped=lane || map.Art(parent.Name,cx,w0,doc.DrawnExtent(parent,false)/720);
                    if(!mapped && ratio==1)return;
                }
                bool gauge=p.Name=="score-hp" || p.Name=="hp-1" || p.Name=="hp-2" || p.Name=="progress";
                bool digits=p.Name.StartsWith("score-") && !gauge;
                double z=doc.Number(doc.DrawRoot(p),"zindex",0);
                bool plane=doc.ThreeD && !child && (lane || (z>=1 && z<=98));
                code.AppendLine(p.Name);
                for(int end=0;end<(lane?2:1);end++)
                {
                    string name=end==0?"pos":"pos2",size=end==0?"size":"size2";
                    bool hasPos=p.Props.ContainsKey(name);
                    double x=doc.LocalCoord(p,name,true)*width/1280-(child?0:width/2);
                    if(mapped) x=child?x*map.Factor:(map.X(x/width+.5)-.5)*width;
                    double y=doc.LocalCoord(p,name,false);
                    bool project=plane && cam.InDepthRange(y);
                    double NewY(double q)=>project?cam.UnprojectY(360+q*(cam.Y(y)-360)):360+q*(y-360);
                    double XScale(double q)=>project?q*cam.Magnification(y)/cam.Magnification(NewY(q)):q;
                    if(hasPos)
                        Row(name,child?Len(x)+","+Len(y):ValueAt(true,q=>x*XScale(q))+","+ValueAt(true,q=>NewY(q)-360));
                    double w=doc.LocalCoord(p,size,true)*width/1280,h=doc.LocalCoord(p,size,false);
                    if(end==0 && w==0 && h==0 && !digits && !p.Props.ContainsKey("fsize") && (p.Props.ContainsKey("tex") || p.Props.ContainsKey("frame")))
                    {
                        w=doc.DrawnExtent(p,true)*width/1280;h=doc.DrawnExtent(p,false);
                    }
                    if(mapped)
                    {
                        if(end==0 && (w==0 || h==0))
                        {
                            if(w==0)w=doc.DrawnExtent(p,true)*width/1280;
                            if(h==0)h=doc.DrawnExtent(p,false);
                        }
                        w*=map.Factor;
                    }
                    if(end==1 && project && !p.Props.ContainsKey(size))
                    {
                        w=doc.LocalCoord(p,"size",true)*width/1280; h=doc.LocalCoord(p,"size",false);
                    }
                    if((w!=0 || h!=0) && !digits)
                        Row(size,ValueAt(false,q=>w*XScale(q))+","+ValueAt(false,q=>h*(q==0?0:XScale(q)*XScale(q)/q)));
                }
                // For number rows the native font size drives the whole glyph
                // group. Setting an inferred image size would override the font.
                // pos2 is a spacing multiplier for numbers, a distance for dots.
                if(p.Props.ContainsKey("fsize") || digits)
                    Row("fsize",Len(doc.LocalCoord(p,"fsize",false,20)));
                if(gauge && doc.Number(p,"type",0)==1 && p.Props.ContainsKey("pos2"))
                    Row("pos2",Len(doc.LocalCoord(p,"pos2",true)*width/1280)+","+Len(doc.LocalCoord(p,"pos2",false)));
            }
            void Mask(int n,string x,string y,string w,string h)
            {
                code.AppendLine("_kb_mask"+n).AppendLine("    type=2\r\n    anchor=6\r\n    zindex=9999\r\n    color=#000000\r\n    fix=1");
                Row("pos",x+","+y);Row("size",w+","+h);
            }
            internal string Build(string id,TopCover cover)
            {
                foreach(var p in doc.Parts.Values.OrderBy(t=>t.Created))
                    if(p.Name!="touch" && (p.Props.ContainsKey("pos") || p.Props.ContainsKey("size") ||
                        p.Props.ContainsKey("fsize") || p.Name.StartsWith("score-") || p.Name.StartsWith("judge-"))) Node(p);
                if(ratio<1 && !doc.Parts.ContainsKey("pause"))
                {
                    code.AppendLine("pause").AppendLine("    tex=ui-play-pause.png").AppendLine("    anchor=0").AppendLine("    zindex=105");
                    Row("pos",Pos(-width/2)+","+Pos(354));Row("size","0,"+Len(67));
                }
                if(ratio<1 && !doc.Parts.ContainsKey("progress"))
                {
                    code.AppendLine("progress").AppendLine("    type=0").AppendLine("    type2=0").AppendLine("    anchor=0").AppendLine("    zindex=106");
                    Row("tex",id+"-progress.png");
                    Row("pos",Pos(-width/2)+","+Pos(360));Row("size",Len(width)+","+Len(4));
                }
                doc.Parts.TryGetValue("touch",out var touch);
                Touch(touch);
                if(cover!=null && cover.Opacity>0)
                    code.AppendLine(CoverNode(Pos(width*(cover.Left/100-.5))+","+Pos(360-7.2*cover.Top),
                        Len(width*cover.Width/100)+","+Len(7.2*cover.Height)));
                if(ratio==1)return code.ToString();
                Mask(1,"0","0",Pos(-width/2),"100%"); Mask(2,Pos(width/2),"0",Pos(-width/2),"100%");
                Mask(3,"0","0","100%",Pos(-360)); Mask(4,"0",Pos(360),"100%",Pos(-360));
                return code.ToString();
            }
        }
    }
}
