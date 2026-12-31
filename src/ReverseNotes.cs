using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed partial class ReverseSkin
    {
        // V rotates around the track pivot. 4.3.7 stretches its playfield
        // before rotating it around the bottom of the screen. Convert the
        // endpoints through screen space so the judgment line stays fixed.
        double NoteTrackWidth(double screenY)
        {
            if(!ThreeD || VAngle<=0) return Pitch;
            double a=VAngle*Math.PI/180;
            double horizon=Height*.5+500/Math.Tan(a);
            return Pitch*Math.Max(.001,(horizon-screenY)/(horizon-Pivot));
        }

        double NotePlaneWidth(double screenY)
        {
            var cam=new LegacyCamera(ThreeD?Angle:0);
            return NoteTrackWidth(screenY)/cam.Magnification(cam.UnprojectY(screenY));
        }

        double NotePlaneHeight(double screenY,double multiplier)
        {
            double height=100*Scale*multiplier;
            if(!ThreeD || VAngle<=0) return height;
            double angle=VAngle*Math.PI/180;
            double c=Math.Cos(angle),sn=Math.Sin(angle);
            Func<double,double> correction=y=>{
                double t=(y-Height*.5)/500;
                return Math.Max(.1,Math.Cos(angle*Compensation)+Math.Sin(angle*Compensation)*
                    (sn+t*c)/Math.Max(.00001,c-t*sn));
            };
            double ratio=NoteTrackWidth(screenY)/Pitch;
            height*=ratio*ratio*(c+(Height*.5-Pivot)*sn/500)*correction(screenY)/correction(JudgeY);
            var cam=new LegacyCamera(Angle);
            double center=cam.UnprojectY(screenY);
            // Solve the projected span of a centered rectangle, avoiding
            // the distortion of applying the horizontal scale to its height.
            double lo=0,hi=Height*2;
            for(int i=0;i<30;i++)
            {
                double h=(lo+hi)*.5;
                double bot=center-h*.5;
                double q=1/cam.Magnification(bot);
                if(q<LegacyCamera.NearRatio || cam.SpriteHeight(center,h,.5)>height) hi=h;
                else lo=h;
            }
            return Math.Max(.01,(lo+hi)*.5);
        }

        internal static double NoteMultiplier(VMsg image)
        {
            // bgo.ApplyNoteWithFix 0x37480F: only 0.5 through 3 are accepted.
            double n=image==null?1:image.N(7,1);
            return n>=.5 && n<=3?n:1;
        }
        static string NotePair(double x,double y) => Num(x)+","+Num(y);
        static string NotePoint(double x,double y) => Num(x*100)+"%,"+Num(y*100)+"%";

        // Read only the small declarative arrays emitted by KeyBridge.
        // Do not execute Lua, expand expressions or splice script text into MUI.
        string NoteLiteral(string key,Func<string,bool> predicate=null)
        {
            if(!IsBridge || string.IsNullOrEmpty(Script)) return "";
            foreach(Match match in Regex.Matches(Script,@"(?m)^[ \t]*local[ \t]+"+Regex.Escape(key)+@"[ \t]*=[ \t]*"))
            {
                int start=match.Index+match.Length;
                int depth=0;
                bool quoted=false;
                string candidate="";
                for(int i=start;i<Script.Length && i-start<32768;i++)
                {
                    char c=Script[i];
                    if(c=='\'') quoted=!quoted;
                    if(quoted) continue;
                    if(c=='{') depth++;
                    else if(c=='}' && --depth==0) { candidate=Script.Substring(start,i-start+1); break; }
                    else if((c=='\n'||c=='\r') && depth==0) { candidate=Script.Substring(start,i-start); break; }
                }
                if(candidate.Length==0 && depth==0 && start<Script.Length) candidate=Script.Substring(start);
                if(candidate.Length>0 && (predicate==null || predicate(candidate))) return candidate;
            }
            return "";
        }

        internal static IEnumerable<string> NoteList(string text)
        {
            text=text.Trim();
            if(text.Length<2 || text[0]!='{' || text[text.Length-1]!='}') yield break;
            int start=1,depth=0;
            bool quoted=false;
            for(int i=1;i<text.Length-1;i++)
            {
                char c=text[i];
                if(c=='\'') quoted=!quoted;
                if(quoted) continue;
                if(c=='{') depth++;
                if(c=='}') depth--;
                if(c==',' && depth==0)
                {
                    yield return text.Substring(start,i-start).Trim();
                    start=i+1;
                }
            }
            if(start<text.Length-1) yield return text.Substring(start,text.Length-1-start).Trim();
        }

        internal static double[] NoteNumbers(string raw,int count)
        {
            var split=NoteList(raw).Take(count).ToArray();
            if(split.Length!=count) return null;
            var v=new double[count];
            for(int i=0;i<count;i++)
                if(!double.TryParse(split[i],NumberStyles.Float,CultureInfo.InvariantCulture,out v[i]) ||
                    double.IsNaN(v[i]) || Math.Abs(v[i])>1000000) return null;
            return v;
        }

        static string NoteRow(string table,int lane)
        {
            string key="["+lane+"]=";
            var row=NoteList(table).FirstOrDefault(x=>x.StartsWith(key,StringComparison.Ordinal));
            return row==null?"":row.Substring(key.Length);
        }

        static string NoteProperty(string row,string property)
        {
            var item=NoteList(row).FirstOrDefault(x=>x.StartsWith(property+"=",StringComparison.Ordinal));
            return item==null?"":item.Substring(property.Length+1);
        }

        string NoteAlt(string text)
        {
            if(text.Length<3 || text[0]!='\'' || text[text.Length-1]!='\'') return null;
            var bytes=new List<byte>();
            for(int i=1;i<text.Length-1;i++)
            {
                if(text[i]=='\\')
                {
                    if(i+3>=text.Length-1 || !byte.TryParse(text.Substring(i+1,3),out var b)) return null;
                    bytes.Add(b);i+=3;
                }
                else if(text[i]<128) bytes.Add((byte)text[i]);
                else return null;
            }
            return FileAsset(Encoding.UTF8.GetString(bytes.ToArray()));
        }

        // Preserve the original anchor even when head and tail used different
        // pixel sizes. MUI also supports integer offsets in the source bitmap.
        string NoteAnchor(double ax,double ay,VMsg image)
        {
            double col=ax*2,row=2-ay*2;
            if(col>=0 && row>=0 && col<=2 && row<=2 &&
                Math.Abs(col-Math.Round(col))<.00001 && Math.Abs(row-Math.Round(row))<.00001)
                return "anchor="+((int)Math.Round(row)*3+(int)Math.Round(col));
            var size=image==null?Size.Empty:PictureSize(ImagePath(image));
            if(size.Width==0 || size.Height==0) return "anchor=4";
            return "anchor="+NotePair(Math.Round(ax*size.Width),Math.Round(ay*size.Height));
        }

        readonly Dictionary<string,string> noteVariants=new Dictionary<string,string>();
        string NoteFallback(bool body)
        {
            string key=body?"body":"head";
            if(noteVariants.TryGetValue(key,out var cached)) return cached;
            string name="kb_note_"+key+".png";
            using(var bmp=new Bitmap(128,40,PixelFormat.Format32bppArgb))
            using(var g=Graphics.FromImage(bmp))
            using(var stream=new MemoryStream())
            {
                g.Clear(Color.Transparent);
                using(var fill=new SolidBrush(body?Color.FromArgb(160,48,163,197):Color.FromArgb(255,95,222,245)))
                    g.FillRectangle(fill,body?10:3,0,body?108:122,40);
                if(!body) g.FillRectangle(Brushes.White,3,0,122,6);
                bmp.Save(stream,ImageFormat.Png);
                Asset(name,stream.ToArray());
            }
            return noteVariants[key]=name;
        }

        internal static bool DetectAndStripTopTransparent(byte[] pngBytes,out double topFrac,out byte[] stripped)
        {
            topFrac=0; stripped=pngBytes;
            if(pngBytes==null || pngBytes.Length==0) return false;
            try
            {
                using(var raw=Images.Decode(pngBytes,"stripbody"))
                using(var bmp=OsuSkin.CloneArgb(raw))
                {
                    int w=bmp.Width,h=bmp.Height;
                    if(h<4) return false;
                    var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                    int topOpaque=-1;
                    try
                    {
                        byte[] row=new byte[w*4];
                        for(int y=0;y<h;y++)
                        {
                            System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                            for(int i=3;i<row.Length;i+=4)
                                if(row[i]>4) { topOpaque=y; break; }
                            if(topOpaque>=0) break;
                        }
                    }
                    finally { bmp.UnlockBits(data); }
                    if(topOpaque<=0 || topOpaque>=h-1) return false;
                    topFrac=topOpaque/(double)h;
                    int newH=h-topOpaque;
                    using(var dst=new Bitmap(w,newH,PixelFormat.Format32bppArgb))
                    using(var g=Graphics.FromImage(dst))
                    {
                        g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                        g.DrawImage(bmp,new Rectangle(0,0,w,newH),new Rectangle(0,topOpaque,w,newH),GraphicsUnit.Pixel);
                        stripped=Images.Encode(dst);
                    }
                    return true;
                }
            }
            catch(Exception e) when(e is ArgumentException || e is InvalidDataException || e is System.Runtime.InteropServices.ExternalException)
            { return false; }
        }

        // Malody 4.3.7's custom type=2 stretched hold-body quad draws Cocos2d-x premultiplied
        // PNG textures with GL_SRC_ALPHA, producing RGB * alpha^2 on screen (e.g. Nahida alpha=102
        // drops from 102 to 41 and looks nearly invisible). Compensate via alpha' = sqrt(alpha).
        internal static bool Compensate4xHoldBodyAlpha(byte[] pngBytes,out byte[] compensated)
        {
            compensated=pngBytes;
            if(pngBytes==null || pngBytes.Length==0) return false;
            try
            {
                using(var raw=Images.Decode(pngBytes,"holdbody"))
                using(var bmp=OsuSkin.CloneArgb(raw))
                {
                    int w=bmp.Width,h=bmp.Height;
                    var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
                    bool changed=false;
                    try
                    {
                        byte[] row=new byte[w*4];
                        for(int y=0;y<h;y++)
                        {
                            IntPtr ptr=IntPtr.Add(data.Scan0,y*data.Stride);
                            System.Runtime.InteropServices.Marshal.Copy(ptr,row,0,row.Length);
                            for(int i=3;i<row.Length;i+=4)
                            {
                                byte a=row[i];
                                if(a>0 && a<255)
                                {
                                    byte na=(byte)Math.Min(255,Math.Max(1,(int)Math.Round(Math.Sqrt(a/255.0)*255.0)));
                                    if(na!=a) { row[i]=na; changed=true; }
                                }
                            }
                            System.Runtime.InteropServices.Marshal.Copy(row,0,ptr,row.Length);
                        }
                    }
                    finally { bmp.UnlockBits(data); }
                    if(!changed) return false;
                    compensated=Images.Encode(bmp);
                    return true;
                }
            }
            catch(Exception e) when(e is ArgumentException || e is InvalidDataException || e is System.Runtime.InteropServices.ExternalException)
            { return false; }
        }

        string NoteBody4xAlpha(string assetFile)
        {
            if(!for4xRuntime || string.IsNullOrEmpty(assetFile) || !assets.TryGetValue(assetFile,out var raw)) return assetFile;
            string cacheKey="body4x|"+assetFile;
            if(noteVariants.TryGetValue(cacheKey,out var cached)) return cached;
            if(!Compensate4xHoldBodyAlpha(raw,out var fixedBytes)) return noteVariants[cacheKey]=assetFile;
            string name="kb_note_body4x_"+noteVariants.Count+".png";
            Asset(name,fixedBytes);
            return noteVariants[cacheKey]=name;
        }

        string NoteUnflipBody(VMsg image)
        {
            string path=ImagePath(image);
            if(string.IsNullOrEmpty(path)) return null;
            string cacheKey="unflip|"+path;
            if(noteVariants.TryGetValue(cacheKey,out var cached)) return cached;
            byte[] data=ReadSource(path);
            if(data==null) return null;
            try
            {
                string name="kb_note_tile_"+noteVariants.Count+".png";
                using(var bmp=Images.Decode(data,path))
                {
                    bmp.RotateFlip(RotateFlipType.RotateNoneFlipY);
                    Asset(name,Images.Encode(bmp));
                }
                return noteVariants[cacheKey]=name;
            }
            catch(Exception e) when(e is ArgumentException || e is InvalidDataException || e is System.Runtime.InteropServices.ExternalException)
            { return null; }
        }

        // MUI shares a single size for the tap, head and tail. Add transparent
        // padding to the shorter ones without enlarging the source bitmap.
        string NoteCap(VMsg image,double tallest)
        {
            if(image==null) return null;
            double ratio=NoteMultiplier(image)/tallest;
            if(ratio>=.995 || IsBridge) return ImageFile(image);
            string path=ImagePath(image);
            if(string.IsNullOrEmpty(path)) return ImageFile(image);
            string cacheKey=path+"|"+Num(ratio);
            if(noteVariants.TryGetValue(cacheKey,out var cached)) return cached;
            var size=PictureSize(path);
            if(size.Width<1 || size.Height<1 || size.Width>8192 || size.Height>8192 ||
               (long)size.Width*size.Height>16777216) return ImageFile(image);
            byte[] data=ReadSource(path);
            if(data==null) return ImageFile(image);
            try
            {
                double factor=Math.Min(1,Math.Min(2048.0/size.Width,2048.0*ratio/size.Height));
                int w=Math.Max(1,(int)Math.Round(size.Width*factor));
                int h=Math.Max(1,(int)Math.Round(size.Height*factor/ratio));
                int ink=Math.Max(1,(int)Math.Round(h*ratio));
                string name="kb_note_cap_"+noteVariants.Count+".png";
                using(var input=new MemoryStream(data))
                using(var src=new Bitmap(input))
                using(var bmp=new Bitmap(w,h,PixelFormat.Format32bppArgb))
                using(var g=Graphics.FromImage(bmp))
                using(var stream=new MemoryStream())
                {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(src,new Rectangle(0,(h-ink)/2,w,ink),0,0,src.Width,src.Height,GraphicsUnit.Pixel);
                    bmp.Save(stream,ImageFormat.Png);
                    Asset(name,stream.ToArray());
                }
                return noteVariants[cacheKey]=name;
            }
            catch(Exception e) when(e is ArgumentException || e is System.Runtime.InteropServices.ExternalException)
            {
                Warn("音符头尾高度无法分开适配，使用原贴图。");
                return ImageFile(image);
            }
        }

        internal static VMsg[] NoteImages(VMsg m)
        {
            if(m==null) return new VMsg[0];
            // SkinModuleSubType 1 has one Image, 3/4 use Images, 6/7 use
            // ModuleParamNotes. Some older editors left other slots empty.
            foreach(int slot in new[]{m.I(2)>=6?11:9,m.I(2)>=6?9:11})
            {
                var images=m.M(slot).All(1).Take(5).ToArray();
                if(images.Length>0) return images;
            }
            return m.Has(7)?new[]{m.M(7)}:new VMsg[0];
        }

        internal static VMsg SelectNote(IEnumerable<VMsg> notes,int lane,bool hold)
        {
            // SkinNoteChoiceKey.SelectObjectType 0x34C5C0–0x34C6D8 uses the
            // first matching regular module. FourKSP and mines are separate.
            var candidates=notes.Where(m=>MatchesLane(m,lane) &&
                (hold ? m.I(2)==3 || m.I(2)==4 || m.I(2)==6 : m.I(2)==1 || m.I(2)==2 || m.I(2)==7));
            var choice=candidates.FirstOrDefault(m=>!m.All(4).Any(c=>c.I(1)==15 || c.I(1)==16 || c.I(1)==17));
            if(choice!=null) return choice;
            return candidates.FirstOrDefault() ?? notes.FirstOrDefault(m=>MatchesLane(m,lane) &&
                (hold?m.I(2)==5:m.I(2)==8 || m.I(2)==9));
        }

        void WriteNotes()
        {
            var notes=Modules.Where(m=>m.I(1)==1).ToList();
            foreach(var m in notes)
            {
                Take(m);
                if(m.I(2)>=8 || m.I(2)==5 || m.All(4).Any(c=>c.I(1)>=15))
                    Warn("旧版不支持独立的特殊音符、地雷或拍分换图，按轨道选择常规贴图。");
            }
            var cam=new LegacyCamera(ThreeD?Angle:0);
            double near=cam.UnprojectY(JudgeY),far=Height;
            double pw=NotePlaneWidth(JudgeY),fw=NotePlaneWidth(Height);
            var paths=NoteList(NoteLiteral("paths")).Take(Keys).ToArray();
            string bodies=NoteLiteral("legacyBodies"),slices=NoteLiteral("sliceLanes");
            string tiles=NoteLiteral("tiledLanes");
            if(tiles.Length==0) tiles=NoteLiteral("lanes",s=>s.Contains("=true") && !s.Contains("tap="));
            string flags=NoteLiteral("lanes",s=>s.Contains("tap=") || s.Contains("hold=") || s.Contains("flags="));
            string rules=NoteLiteral("rules",s=>!s.Contains("tap=")),chords=NoteLiteral("named");
            if(!Disabled.Contains(11)) NotePlayField(near,pw);
            for(int lane=1;lane<=Keys;lane++)
            {
                var taps=NoteImages(SelectNote(notes,lane,false));
                var holds=NoteImages(SelectNote(notes,lane,true));
                var tap=taps.FirstOrDefault();
                var head=holds.FirstOrDefault();
                var body=holds.ElementAtOrDefault(1);
                var tail=holds.ElementAtOrDefault(2);
                if(taps.Skip(1).Concat(holds.Skip(3)).Any(i=>!string.IsNullOrEmpty(i.S(1))))
                    Warn("旧版没有 V 的重叠音符叠图槽，保留普通音符和长条头尾。");

                double tallest=IsBridge?NoteMultiplier(tap):new[]{tap,head,tail}.Where(i=>i!=null &&
                    !string.IsNullOrEmpty(ImagePath(i))).Select(NoteMultiplier).DefaultIfEmpty(1).Max();
                string tex=NoteCap(tap,tallest),tex5=NoteCap(head,tallest),tex3=NoteCap(tail,tallest);
                string tex2=body==null?null:ImageFile(body);
                if(IsBridge && Script.Contains("Center-pivot + 180") && body!=null && NoteRow(tiles,lane)=="true")
                    tex2=NoteUnflipBody(body)??tex2;
                var values=new List<string>();
                var path=lane<=paths.Length?NoteNumbers(paths[lane-1],10):null;
                string behavior=NoteRow(flags,lane);
                string raw=NoteRow(bodies,lane);
                var parameters=NoteNumbers(raw,5);
                var slice=NoteNumbers(NoteRow(slices,lane),3);
                var edge=NoteNumbers(NoteRow(rules,lane),4);
                bool single=NoteProperty(behavior,"single")=="true" || parameters!=null && parameters[0]==1;
                bool tiled=NoteRow(tiles,lane)=="true" || parameters!=null && parameters[0]>=3;
                if(for4xRuntime && !single && !tiled && !string.IsNullOrEmpty(tex2))
                    tex2=NoteBody4xAlpha(tex2);
                if(string.IsNullOrEmpty(tex))
                {
                    tex=!single && !string.IsNullOrEmpty(tex5)?tex5:NoteFallback(false);
                    Warn("部分轨道未提供普通音符，使用长条头图或内置替代图。");
                }
                if(string.IsNullOrEmpty(tex2))
                {
                    tex2=NoteFallback(true);
                    Warn("部分轨道缺少长条面身，使用内置替代图。");
                }

                if(path!=null)
                {
                    values.Add("anchor="+NoteAnchor(.5-path[8],.5-path[9],tap??head));
                    values.Add("pos="+NotePoint(path[2],path[3]));
                    values.Add("pos2="+NotePoint(path[0],path[1]));
                    values.Add("size="+NotePoint(path[6],path[7]));
                    values.Add("size2="+NotePoint(path[4],path[5]));
                }
                else
                {
                    double dx=lane-(Keys+1)*.5;
                    values.Add("anchor=4");
                    values.Add("pos="+NotePair(TrackOrigin+dx*fw,far));
                    values.Add("pos2="+NotePair(TrackOrigin+dx*pw,near));
                    values.Add("size="+NotePair(fw,NotePlaneHeight(Height,tallest)));
                    values.Add("size2="+NotePair(pw,NotePlaneHeight(JudgeY,tallest)));
                }
                values.Add("type="+(single?1:tiled?3:2));
                values.Add("toggle="+(int.TryParse(NoteProperty(behavior,"flags"),out var bits)?bits&3:3));
                values.Add("tex="+tex);
                values.Add("tex2="+tex2);
                if(!single)
                {
                    values.Add("tex3="+(tex3??Transparent()));
                    if(!string.IsNullOrEmpty(tex5) && tex5!=tex) values.Add("tex5="+tex5);
                }
                string alt=NoteAlt(NoteProperty(NoteRow(chords,lane),"alt"));
                if(!string.IsNullOrEmpty(alt)) values.Add("tex4="+alt);
                if(tiled && parameters!=null)
                {
                    double overlap=parameters[3]-parameters[4];
                    if(Math.Abs(overlap)>.00001) values.Add("size3="+NotePair(overlap,0));
                }
                else if(parameters!=null && parameters[0]<=2)
                {
                    values.Add("part="+NotePair(parameters[3],parameters[4]));
                    var flips=NoteList(raw).Skip(5).Take(2).ToArray();
                    if(flips.Length==2 && flips.Contains("true"))
                        values.Add("flip="+(flips[0]=="true"?(flips[1]=="true"?2:0):1));
                }
                else if(slice!=null) values.Add("part="+NotePair(slice[0],slice[1]));
                else if(!single && !tiled) values.Add("type2="+(edge==null?1:Math.Max(0,Math.Min(2,(int)edge[0]))));
                Node("note-"+lane,values.ToArray());
            }
            NoteTouch();
            NoteBar(near,pw,fw);
        }

        void NotePlayField(double y,double pitch)
        {
            double w=pitch*Keys,x=TrackOrigin-w*.5;
            Node("_trackbg_reverse","type=2","anchor=6","zindex=1","pos="+NotePair(x,0),
                "size="+NotePair(w,Height),"color=#05070B","opacity=78");
            for(int i=0;i<=Keys;i++)
                Node("_kb_edge_"+i,"type=2","anchor=7","zindex=2","pos="+NotePair(x+pitch*i,0),
                    "size="+NotePair(i==0||i==Keys?2:1,Height),"color=#DDEAF9","opacity="+(i==0||i==Keys?80:27));
            Node("_kb_judge_line","type=2","anchor=4","zindex=3","pos="+NotePair(TrackOrigin,y),
                "size="+NotePair(w,3),"color=#D8EEFF","opacity=95");
            Warn("V 默认轨道使用旧版色块、分轨线和判定线近似还原。");
        }

        void NoteBar(double near,double pitch,double farPitch)
        {
            var bars=Modules.Where(m=>m.I(1)==9).ToList();
            foreach(var m in bars) Take(m);
            var bar=bars.FirstOrDefault();
            if(bar==null) return;
            var img=bar.M(7);
            string file=ImageFile(img);
            if(string.IsNullOrEmpty(file)) { Warn("小节线缺少贴图。");return; }
            const string signature="nearX,nearY,farX,farY,nearW,nearH,farW,farH,anchorX,anchorY,angle,rotation,flipX,flipY,order";
            var args=NoteNumbers("{"+NoteLiteral(signature)+"}",15);
            if(args!=null)
            {
                int flip=args[12]<0?(args[13]<0?2:0):args[13]<0?1:-1;
                Node("bar","tex="+file,NoteAnchor(args[8],args[9],img),
                    "pos="+NotePoint(args[2],args[3]),"pos2="+NotePoint(args[0],args[1]),
                    "size="+NotePoint(args[6],args[7]),"size2="+NotePoint(args[4],args[5]),
                    "rotate="+Num(-args[11]),flip<0?null:"flip="+flip,"zindex="+(args[14]<-1?9:args[14]>0?11:10));
                return;
            }
            var size=PictureSize(ImagePath(img));
            double factor=img.N(6);
            double width=factor<=0?size.Width*Scale/1.5:img.I(17)==0?pitch*Keys*factor/100:factor*Scale/1.5;
            double height=size.Width>0?width*size.Height/size.Width:1;
            Node("bar","tex="+file,"anchor=4","zindex=10","pos="+NotePair(TrackOrigin,Height),
                "pos2="+NotePair(TrackOrigin,near),"size="+NotePair(width*farPitch/pitch,height),
                "size2="+NotePair(width,height),img.I(8)!=0?"flip=0":null);
        }

        void NoteTouch()
        {
            var shapes=NoteList(NoteLiteral("shapes")).ToArray();
            var zones=new Dictionary<int,Tuple<int,string>>();
            foreach(var mod in Modules.Where(m=>m.I(1)==10))
            {
                Take(mod);
                var img=mod.M(7);
                int lane=img.I(12,Lane(mod));
                if(lane<1 || lane>Keys || zones.ContainsKey(lane)) continue;
                var box=Box(mod,img,lane);
                double w=Math.Abs(box[2]),h=Math.Abs(box[3]);
                if(w<=0 || h<=0) continue;
                int pivot=mod.M(6).I(2);
                double x=box[0]-(pivot%3)*w*.5,y=box[1]-(1-(pivot/3)*.5)*h;
                string shape=shapes.FirstOrDefault(r=>NoteProperty(r,"lane")==lane.ToString())??"";
                double[] vertices=NoteNumbers(NoteProperty(shape,"vertices"),6);
                if(vertices!=null)
                {
                    for(int j=0;j<6;j++) vertices[j]=(j%2==0?x+w*vertices[j]:y+h*vertices[j]);
                    zones[lane]=Tuple.Create(3,string.Join(",",vertices.Select(Num)));
                }
                else if(NoteProperty(shape,"circle")=="true")
                    zones[lane]=Tuple.Create(2,NotePair(x+w*.5,y+h*.5)+","+NotePair(w*.5,0));
                else zones[lane]=Tuple.Create(1,NotePair(x,y)+","+NotePair(w,h));
            }
            if(zones.Count==0)
            {
                double pitch=NoteTrackWidth(JudgeY);
                for(int lane=1;lane<=Keys;lane++)
                {
                    double left=TrackOrigin+(lane-1-Keys*.5)*pitch;
                    zones[lane]=Tuple.Create(1,NotePair(left,0)+","+NotePair(pitch,Height));
                }
            }
            int kind=zones.Values.First().Item1;
            if(zones.Values.Any(q=>q.Item1!=kind) || Script!=null && IsBridge &&
                Script.Contains("-- For a new touch, give the earliest eligible lane priority")) kind=10;
            var props=new List<string>{"type="+kind};
            foreach(var p in zones.OrderBy(k=>k.Key))
                props.Add((kind==3 || kind==10?"array":"rect")+p.Key+"="+(kind==10?p.Value.Item1+",":"")+p.Value.Item2);
            Node("touch",props.ToArray());
        }
    }
}
