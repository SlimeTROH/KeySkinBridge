using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KeySkin
{
    internal sealed partial class ReverseSkin
    {
        readonly Archive archive;
        readonly string root,Script;
        readonly VMsg Meta,KeyMeta;
        readonly int Keys,Angle;
        readonly double Width,Scale,JudgeY,VAngle,Pitch,Pivot,Compensation;
        const double Height=720;
        readonly bool ThreeD,IsBridge,for4xRuntime;
        readonly double SourceLnCutPx,EffectiveLnCutPx;
        readonly List<VMsg> Modules;
        readonly HashSet<int> Disabled;
        readonly HashSet<VMsg> taken=new HashSet<VMsg>();
        readonly List<string> warnings=new List<string>();
        readonly Dictionary<string,byte[]> assets=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> mapped=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Size> dimensions=new Dictionary<string,Size>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> series=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly StringBuilder body=new StringBuilder(),directives=new StringBuilder(),motions=new StringBuilder();
        readonly HashSet<string> nodeNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Encoding UTF8=new UTF8Encoding(false);
        int assetSerial,frameSerial;
        long assetBytes;

        static string Num(double n)
        {
            if(double.IsNaN(n)||double.IsInfinity(n)||Math.Abs(n)>1e9)
                throw new InvalidDataException("布局包含无效或过大的数值。");
            return n.ToString("0.######",CultureInfo.InvariantCulture);
        }
        static string SafeLine(string text)=>Regex.Replace(text??"", @"[\x00-\x1f\u2028\u2029]+"," ").Trim();
        static double ClampV(double v,double min,double max)=>Math.Max(min,Math.Min(max,v));
        void Warn(string text)
        {
            string clean=SafeLine(text);
            if(warnings.Count<96 && !warnings.Contains(clean)) warnings.Add(clean.Length>300?clean.Substring(0,300):clean);
        }
        void Take(VMsg m)=>taken.Add(m);
        bool Taken(VMsg m)=>taken.Contains(m);
        string Label(VMsg m)=>SafeLine(m.M(3).S(3));
        int Trigger(VMsg m)=>m.M(5).I(1);
        int TriggerValue(VMsg m)=>m.M(5).I(3);
        int Lane(VMsg m)=>m.All(4).FirstOrDefault(v=>v.I(1)==1 && v.I(2)==0)?.I(3)??0;
        static bool Compare(VMsg cond,double actual)
        {
            double v=cond.Has(4)?cond.N(4):cond.N(3);
            switch(cond.I(2))
            {
                case 1:return Math.Abs(actual-v)>.00001;
                case 2:return actual>v;
                case 3:return actual<v;
                case 4:return true;
                default:return Math.Abs(actual-v)<=.00001;
            }
        }
        bool MatchesLane(VMsg m,int lane)=>m.All(4).Where(c=>c.I(1)==1).All(c=>Compare(c,lane));
        bool Enabled(VMsg m)
        {
            if(m.M(3).I(6)!=0) return false;
            foreach(var c in m.All(4))
            {
                double value;
                switch(c.I(1))
                {
                    case 0:case 1:case 7:case 14:case 15:case 16:case 17:continue;
                    case 3:value=Width*1.5;break;
                    case 4:value=1080;break;
                    case 5:value=Width/Height;break;
                    case 6:value=1;break;
                    case 8:value=VAngle;break;
                    case 9:value=Scale;break;
                    case 12:value=1;break;
                    case 13:value=0;break;
                    default:Warn("部分运行时条件无法固定到 4.x，保留其静态布局。");continue;
                }
                if(!Compare(c,value)) return false;
            }
            return true;
        }

        ReverseSkin(Archive source,string entry,double aspect,double compensation,bool for4xRuntime=true,double? lnCutPx=null)
        {
            this.for4xRuntime=for4xRuntime;
            archive=source;root=Archive.Dir(entry);Width=Height*aspect;Compensation=compensation;
            var skin=new VMsg(archive.Read(entry,16<<20));
            Meta=skin.M(1);
            if(Meta.I(5)!=0 || Meta.Has(8) || Meta.Has(9))
                throw new InvalidDataException("仅支持 Key 模式，当前 V 皮肤的模式编号为 "+Meta.I(5)+"。");
            KeyMeta=Meta.M(7);
            Keys=KeyMeta.I(4);
            if(Keys==0)
            {
                var json=Archive.Resolve(root,"info.json");
                if(archive.HasOwn(json))
                {
                    var info=archive.Info(json);
                    if(info.TryGetValue("mode",out var mode) && Convert.ToInt32(mode)!=0)
                        throw new InvalidDataException("只支持 Key 模式。");
                    if(info.TryGetValue("key",out var value)) Keys=Convert.ToInt32(value);
                }
            }
            if(Keys<3||Keys>10) throw new InvalidDataException("V 皮肤没有可用的 3K 至 10K 键数。");
            Scale=KeyMeta.N(5);
            if(Scale<=0) { Scale=1;Warn("皮肤未记录轨道缩放，按 100% 计算。"); }
            Scale=ClampV(Scale,.01,8);
            VAngle=KeyMeta.I(3)==0?0:ClampV(KeyMeta.N(2),0,85);
            Pivot=160/1.5*Scale;
            Pitch=(1920-240.494)/1.5*Scale/Keys*Math.Min(1,Width/1280);
            var q=KeyMeta.N(8)*Scale/1.5;
            var a=VAngle*Math.PI/180;
            JudgeY=ClampV((Pivot+q*(Math.Cos(a)+360*Math.Sin(a)/500))/Math.Max(.001,1+q*Math.Sin(a)/500),0,Height);
            Angle=(int)ClampV(Math.Round(Math.Atan2((720/1.1566)*Math.Sin(a),500*Math.Cos(a))*180/Math.PI),0,59);
            if(VAngle>=54) Warn("V 的高倾角接近旧版透视极限，使用近似角度。");
            Script="";
            string lua=Meta.S(23);
            if(lua.Length>0)
            {
                var file=FindSource(lua);
                if(file!=null) {
                    try { Script=archive.Text(file); }
                    catch(InvalidDataException) { Warn("脚本过大，跳过静态脚本解析。"); }
                }
                else Warn("缺少 V 皮肤脚本，按布局文件转换。");
            }
            IsBridge=(Script.Contains("local legacyBodies =") && Script.Contains("local tiledLanes ="))
                || Script.Contains("PlayNoteKeySkin in charge");
            if(IsBridge)
            {
                var plane=Regex.Match(Script,@"(?m)^\s*local plane=(-?\d+|false)\s*$");
                if(plane.Success) Angle=int.TryParse(plane.Groups[1].Value,out int pa)?Math.Max(-89,Math.Min(89,pa)):0;
            }
            var cutMatch=Regex.Match(Script,@"(?m)^\s*local\s+lnCutPx\s*=\s*([0-9]+(?:\.[0-9]+)?)\s*$");
            if(cutMatch.Success && double.TryParse(cutMatch.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double sc))
                SourceLnCutPx=ClampV(sc,0,300);
            EffectiveLnCutPx=lnCutPx.HasValue?ClampV(lnCutPx.Value,0,300):SourceLnCutPx;
            if(for4xRuntime && EffectiveLnCutPx>0.5)
            {
                if(SourceLnCutPx>0.5)
                    Warn(!lnCutPx.HasValue
                        ?"检测到源皮肤自带投机取巧（约 "+Num(SourceLnCutPx)+" px），已在 4.x 中通过固定尺寸尾帽遮罩精确保留。"
                        :"检测到源皮肤自带投机取巧（约 "+Num(SourceLnCutPx)+" px），已按设定调整为 "+Num(EffectiveLnCutPx)+" px（未叠加）。");
                else
                    Warn("Malody 4.x 已启用固定像素投机取巧（缩短 "+Num(EffectiveLnCutPx)+" px，保留原面身与面尾形状，不半空出现不变形）。");
            }
            if(Script.Length!=0) Warn(IsBridge?"检测到历史正转脚本，提取可识别的几何和参数。已经烘焙的图像与脚本逻辑无法完整逆推。":
                "皮肤含 Lua，仅静态读取布局和可识别的绑定。脚本自绘、动态调参和游戏事件无法完全移植。");
            ThreeD=Angle!=0;
            Disabled=new HashSet<int>(skin.Ints(2).Take(1024));
            var modules=skin.All(3).Take(6001).ToList();
            if(modules.Count>6000) throw new InvalidDataException("V 皮肤元件超过 6000 个。");
            Modules=modules.Where(Enabled).ToList();
            if(!Meta.Has(7) || modules.Count==0 && Script.Length>0)
                throw new InvalidDataException("缺少 V 的 Key 布局，无法从纯脚本构造旧版皮肤。");
            if(Modules.Count==0 && modules.Count>0) throw new InvalidDataException("当前窗口比例和平台下没有启用的皮肤元件。");
            if(skin.Has(5)) Warn("V 内置元件的单独布局覆盖在旧版可能不同。");
            if(Modules.Any(m=>m.All(5).Skip(1).Any())) Warn("多重触发条件按首个触发器转换。");
        }

        string FindSource(string path)
        {
            if(string.IsNullOrWhiteSpace(path)) return null;
            string name=Archive.Resolve(root,path);
            if(root!="" && !name.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("素材路径超出皮肤目录。");
            if(archive.HasOwn(name)) return name;
            if(!Path.HasExtension(name) && archive.HasOwn(name+".png")) return name+".png";
            return null;
        }
        byte[] ReadSource(string path)
        {
            string name=FindSource(path);
            return name==null?null:archive.Read(name);
        }
        void Asset(string name,byte[] bytes)
        {
            if(bytes==null || !Regex.IsMatch(name,@"^[A-Za-z0-9_-]+\.[A-Za-z0-9]{1,8}$"))
                throw new InvalidDataException("错误的目标素材名。");
            if(assets.TryGetValue(name,out var existing))
            {
                if(!ReferenceEquals(existing,bytes) && !existing.SequenceEqual(bytes)) throw new InvalidDataException("目标素材名冲突 "+name);
                return;
            }
            if(assets.Count>=23000 || (assetBytes+=bytes.Length)>512L*1024*1024)
                throw new InvalidDataException("反向转换后的素材包过大。");
            assets.Add(name,bytes);
        }
        string FileAsset(string path)
        {
            var name=FindSource(path);
            if(name==null) { if(!string.IsNullOrWhiteSpace(path)) Warn("缺少素材 "+path);return null; }
            if(mapped.TryGetValue(name,out var known)) return known;
            string extension=Path.GetExtension(name).ToLowerInvariant();
            bool media=Regex.IsMatch(extension,@"^\.(ogg|wav|m4a|mp3|flac|aac|mp4|mov|avi|webm|mkv|wmv)$");
            byte[] bytes=archive.Read(name,media?256<<20:96<<20);
            if(!media)
            {
                try {
                    using(var img=Images.Decode(bytes,name))
                    {
                        if(for4xRuntime && (img.Width>2048 || img.Height>2048))
                        {
                            double factor=2048.0/Math.Max(img.Width,img.Height);
                            int nw=Math.Max(1,(int)Math.Round(img.Width*factor));
                            int nh=Math.Max(1,(int)Math.Round(img.Height*factor));
                            using(var scaled=OsuSkin.ResizeBitmap(img,nw,nh))
                            {
                                dimensions[name]=scaled.Size;
                                bytes=Images.Encode(scaled);
                            }
                        }
                        else
                        {
                            dimensions[name]=img.Size;
                            if(bytes.Length<8 || bytes[0]!=137 || bytes[1]!=80 || bytes[2]!=78 || bytes[3]!=71)
                                bytes=Images.Encode(img);
                        }
                    }
                }
                catch(Exception ex) when(ex is ArgumentException || ex is InvalidDataException || ex is System.Runtime.InteropServices.ExternalException)
                { Warn("无法解码图片 "+path);mapped[name]=null;return null; }
                extension=".png";
            }
            var output="v"+(++assetSerial)+extension;
            Asset(output,bytes);mapped.Add(name,output);
            return output;
        }
        Size PictureSize(string path)
        {
            var name=FindSource(path);
            if(name==null) return Size.Empty;
            if(!dimensions.ContainsKey(name)) FileAsset(path);
            return dimensions.TryGetValue(name,out var size)?size:Size.Empty;
        }
        string Transparent()
        {
            const string file="clear-0.png";
            if(!assets.ContainsKey(file)) using(var b=new Bitmap(2,2)) Asset(file,Images.Encode(b));
            return file;
        }
        string FramePath(VMsg im,int index)
        {
            string file=im.S(1),prefix=im.S(11);
            if(index==0 && FindSource(file)!=null) return file;
            if(prefix.Length==0)
            {
                if(file.Length==0) return null;
                prefix=Regex.Replace(file,@"\d+\.[a-zA-Z0-9]+$","");
                if(prefix==file) return index==0?file:null;
            }
            var n=checked(im.I(12)+index);
            string ext=Path.GetExtension(file);
            if(ext=="") ext=".png";
            string path=prefix+n+ext;
            if(FindSource(path)!=null) return path;
            var digits=Regex.Match(file,@"(\d+)\.[a-zA-Z0-9]+$");
            if(digits.Success && digits.Groups[1].Length<=9)
            {
                var padded=prefix+n.ToString("D"+digits.Groups[1].Length,CultureInfo.InvariantCulture)+ext;
                if(FindSource(padded)!=null) return padded;
            }
            return path;
        }
        string ImagePath(VMsg image)=>image==null?null:FramePath(image,0);
        string ImageFile(VMsg image)=>FileAsset(ImagePath(image));
        string FrameFiles(IEnumerable<string> originalPaths)
        {
            var files=originalPaths.Take(1025).Select(FileAsset).ToArray();
            if(files.Length==0 || files.All(f=>f==null)) return null;
            if(files.Length>1024) throw new InvalidDataException("帧组超出 1024 帧。");
            string key=string.Join("|",files);
            if(series.TryGetValue(key,out var saved)) return saved;
            string prefix="seq"+(++frameSerial);
            string last=null;
            for(int i=0;i<files.Length;i++)
            {
                if(files[i]!=null) last=files[i];
                else Warn("缺帧时沿用前一帧，首帧缺失时使用透明图。");
                string actual=last??Transparent();
                if(!actual.EndsWith(".png",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("帧组引用了非图片素材。");
                Asset(prefix+"-"+i+".png",assets[actual]);
            }
            return series[key]=prefix+"/0-"+(files.Length-1);
        }
        string FrameGroup(IEnumerable<VMsg> images)=>FrameFiles(images.Select(ImagePath));
        string Frames(VMsg image,int count=0,string suffix="")
        {
            int n=count>0?count:Math.Max(1,image.I(3));
            if(n>1024) throw new InvalidDataException("动画帧数过多。");
            var spec=FrameFiles(Enumerable.Range(0,n).Select(i=>FramePath(image,i)));
            return spec==null?null:spec+suffix;
        }

        void Directive(string line)=>directives.AppendLine(SafeLine(line));
        void Node(string name,params string[] properties)
        {
            if(!Regex.IsMatch(name,@"^[A-Za-z0-9_-]+$") || !nodeNames.Add(name))
                throw new InvalidDataException("旧版节点名称错误或重复 "+name);
            body.AppendLine(name);
            foreach(var raw in properties)
            {
                if(string.IsNullOrWhiteSpace(raw)) continue;
                string prop=SafeLine(raw);
                if(prop.Length>8192 || !Regex.IsMatch(prop,@"^[A-Za-z_][a-zA-Z0-9_]*="))
                    throw new InvalidDataException("无效的旧版节点属性 "+name);
                body.Append("    ").AppendLine(prop);
            }
            if(body.Length>3<<20 || nodeNames.Count>6000) throw new InvalidDataException("生成的旧版脚本过大。");
        }
        string Title(string fallback)
        {
            var text=SafeLine(Meta.S(1));
            if(text.Length==0) text=fallback;
            if(!Regex.IsMatch(text,@"(?i)(?<!\d)"+Keys+@"k\b")) text+=" ["+Keys+"K]";
            return text;
        }
        void Save(string output,Action<string> log,Conversion.Result result)
        {
            string title=Title(Path.GetFileNameWithoutExtension(archive.Filename));
            string name=Regex.Replace(title,@"[<>:""/\\|?*\x00-\x1f]","_").Trim(' ','.');
            if(name.Length>75) name=name.Substring(0,75).TrimEnd();
            if(name.Length==0) name="Key "+Keys+"K";
            if(Regex.IsMatch(name,@"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",RegexOptions.IgnoreCase)) name="_"+name;
            log(Program.InputName(archive.Filename)+"   ·   V → 4.x   ·   "+Keys+"K");
            if(ThreeD) {Directive("@apply 3d");Directive("@angle "+Angle);}
            WriteNotes();
            WriteHud();
            WriteObjects();
            if(!nodeNames.Any(n=>n.StartsWith("note-"))) throw new InvalidDataException("没有可导出的 Key 音符。");
            string cutHeader=for4xRuntime && EffectiveLnCutPx>0.5
                ?"# KeyBridge-LnCut: "+Num(EffectiveLnCutPx)+"\r\n"
                :"";
            var script="# MalodyKeyBridge 2.0.0\r\n#Made by "+SafeLine(Meta.S(3))+"\r\n"+cutHeader+"@version 4.3.7\r\n@unit 720\r\n"+directives+motions.ToString()+body;
            var cover=FileAsset(Meta.S(4));
            if(cover==null || !cover.EndsWith(".png"))
                cover=assets.Keys.FirstOrDefault(n=>n.EndsWith(".png") && n!="clear-0.png" && !n.StartsWith("hud-blank-"))
                    ??assets.Keys.FirstOrDefault(n=>n.EndsWith(".png"))??Transparent();
            var preview=new JavaScriptSerializer().Serialize(new {title,desc=Meta.S(2),creator=Meta.S(3),cover,version=1,mode=0});
            string tmp=Path.Combine(output,".keyskin-"+Guid.NewGuid().ToString("N")+".tmp");
            Directory.CreateDirectory(output);
            try
            {
                var partFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var noteFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(for4xRuntime && !IsBridge)
                {
                    string curNode="";
                    var curFiles=new List<string>();
                    bool curHasPart=false;
                    Action flushNode=()=>{
                        if(curHasPart) foreach(var pf in curFiles) partFiles.Add(pf);
                        else if(curNode.StartsWith("note-",StringComparison.OrdinalIgnoreCase))
                            foreach(var nf in curFiles) noteFiles.Add(nf);
                        curFiles.Clear(); curHasPart=false;
                    };
                    foreach(var rawLine in script.Split(new[]{"\r\n","\n"},StringSplitOptions.None))
                    {
                        if(rawLine.Length==0 || rawLine[0]=='#' || rawLine[0]=='@') continue;
                        if(!char.IsWhiteSpace(rawLine[0])) { flushNode(); curNode=rawLine.Trim(); continue; }
                        string trim=rawLine.Trim();
                        if(trim.StartsWith("part=",StringComparison.OrdinalIgnoreCase)) curHasPart=true;
                        var mFile=Regex.Match(trim,@"^(?:tex\d*)=(.+\.png)$",RegexOptions.IgnoreCase);
                        if(mFile.Success) curFiles.Add(mFile.Groups[1].Value.Trim());
                    }
                    flushNode();
                }
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Create))
                {
                    Conversion.Write(zip,"preview.json",UTF8.GetBytes(preview));
                    Conversion.Write(zip,"script-key-"+Keys+"K.mui",UTF8.GetBytes(script));
                    foreach(var f in assets)
                    {
                        // Files looked up for sizing and sequence source frames
                        // need no second copy when only the numbered group is used.
                        if(f.Key!=cover && Regex.IsMatch(f.Key,@"^v\d+\.png$") &&
                            !Regex.IsMatch(script,@"[=,]"+Regex.Escape(f.Key)+@"(?:\r?\n|$)")) continue;
                        byte[] payload=f.Value;
                        if(for4xRuntime && !IsBridge && f.Key.EndsWith(".png",StringComparison.OrdinalIgnoreCase) && !partFiles.Contains(f.Key))
                        {
                            int cap=noteFiles.Contains(f.Key)?512:1280;
                            try
                            {
                                using(var img=Images.Decode(payload,f.Key))
                                {
                                    if(img.Width>cap || img.Height>cap)
                                    {
                                        double k=cap/(double)Math.Max(img.Width,img.Height);
                                        int nw=Math.Max(1,(int)Math.Round(img.Width*k));
                                        int nh=Math.Max(1,(int)Math.Round(img.Height*k));
                                        using(var scaled=OsuSkin.ResizeBitmap(img,nw,nh))
                                            payload=Images.Encode(scaled);
                                    }
                                }
                            }
                            catch(Exception) { }
                        }
                        Conversion.Write(zip,f.Key,payload,CompressionLevel.NoCompression);
                    }
                }
                using(var check=new Archive(tmp))
                {
                    var parsed=new Mui(check,"script-key-"+Keys+"K.mui",Keys,Width/Height);
                    if(!parsed.Parts.ContainsKey("note-1")) throw new InvalidDataException("旧版入口复读失败。");
                }
                var target=Conversion.Commit(tmp,output,name,".msz");
                result.Files.Add(target);
                foreach(var w in warnings) log("     · "+w);
                log("  已生成  "+Path.GetFileName(target)+"   ·   "+nodeNames.Count+" 个节点");
            }
            finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
        public static bool IsStraightTrackV(Archive archive,string entry,out string reason)
        {
            reason=null;
            var skin=new VMsg(archive.Read(entry,16<<20));
            var meta=skin.M(1);
            if(meta.I(5)!=0 || meta.Has(8) || meta.Has(9))
            {
                reason="仅支持 Key 模式直轨皮肤转为 osu!mania（当前模式编号为 "+meta.I(5)+"）。";
                return false;
            }
            var keyMeta=meta.M(7);
            double vAngle=keyMeta.I(3)==0?0:ClampV(keyMeta.N(2),0,85);
            if(vAngle>0.5)
            {
                reason="检测到 Malody V 3D/倾斜轨道皮肤（倾角 "+vAngle.ToString("0.#",CultureInfo.InvariantCulture)+"°），当前仅支持 2D 直轨皮肤转为 osu!mania。";
                return false;
            }
            string lua=meta.S(23);
            if(lua.Length>0)
            {
                string root=Archive.Dir(entry);
                string file=Archive.Resolve(root,lua);
                if(archive.HasOwn(file))
                {
                    try
                    {
                        string src=archive.Text(file);
                        var plane=Regex.Match(src,@"(?m)^\s*local plane=(-?\d+|false)\s*$");
                        if(plane.Success && int.TryParse(plane.Groups[1].Value,out int pa) && pa!=0)
                        {
                            reason="检测到 3D 倾斜轨道皮肤（倾角 "+pa+"°），当前仅支持 2D 直轨皮肤转为 osu!mania。";
                            return false;
                        }
                    }
                    catch(InvalidDataException) { }
                }
            }
            return true;
        }
        public static Conversion.Result ConvertStraightPackage(string input,string output,Action<string> log,double aspect,double compensation,out string firstTitle,out string firstCreator,out double detectedSourceCut)
        {
            firstTitle="";firstCreator="";detectedSourceCut=0;
            string path=Path.GetFullPath(input);
            if(File.Exists(path) && Path.GetFileName(path).Equals("info.asm",StringComparison.OrdinalIgnoreCase)) path=Path.GetDirectoryName(path);
            var result=new Conversion.Result();
            int rejected=0; string lastReason=null;
            using(var archive=new Archive(path,null,true))
            {
                var entries=archive.Names.Where(n=>Path.GetFileName(n).Equals("info.asm",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(entries.Length==0) throw new InvalidDataException("没有找到 V 皮肤布局 info.asm。");
                if(archive.HasOwn("info.asm")) entries=new[]{"info.asm"};
                foreach(string entry in entries)
                {
                    if(!IsStraightTrackV(archive,entry,out string reason))
                    {
                        rejected++; lastReason=reason;
                        if(entries.Length>1) { ++result.Failed; log("  跳过  "+entry+"："+reason); }
                        continue;
                    }
                    try
                    {
                        var rev=new ReverseSkin(archive,entry,aspect,compensation,for4xRuntime:false);
                        if(string.IsNullOrEmpty(firstTitle)) firstTitle=SafeLine(rev.Meta.S(1));
                        if(string.IsNullOrEmpty(firstCreator)) firstCreator=SafeLine(rev.Meta.S(3));
                        if(detectedSourceCut<=0 && rev.SourceLnCutPx>0) detectedSourceCut=rev.SourceLnCutPx;
                        rev.Save(Path.GetFullPath(output),_=>{},result);
                    }
                    catch(Exception e) when(entries.Length>1 && !(e is OutOfMemoryException))
                    { ++result.Failed;log("  失败  "+entry+"　"+e.Message); }
                }
            }
            if(result.Files.Count==0 && rejected>0)
                throw new InvalidDataException(lastReason??"当前仅支持 2D 直轨皮肤转为 osu!mania。");
            return result;
        }
        public static Conversion.Result ConvertPackage(string input,string output,Action<string> log,double aspect,double compensation,double? lnCutPx=null)
        {
            string path=Path.GetFullPath(input);
            if(File.Exists(path) && Path.GetFileName(path).Equals("info.asm",StringComparison.OrdinalIgnoreCase)) path=Path.GetDirectoryName(path);
            var result=new Conversion.Result();
            using(var archive=new Archive(path,null,true))
            {
                var entries=archive.Names.Where(n=>Path.GetFileName(n).Equals("info.asm",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(entries.Length==0) throw new InvalidDataException("没有找到 V 皮肤布局 info.asm。");
                if(archive.HasOwn("info.asm")) entries=new[]{"info.asm"};
                foreach(string entry in entries)
                {
                    try { new ReverseSkin(archive,entry,aspect,compensation,for4xRuntime:true,lnCutPx:lnCutPx).Save(Path.GetFullPath(output),log,result); }
                    catch(Exception e) when(entries.Length>1 && !(e is OutOfMemoryException))
                    { ++result.Failed;log("  失败  "+entry+"　"+e.Message); }
                }
            }
            return result;
        }
    }
}
