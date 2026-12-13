using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed class Value
    {
        public string Text, Directory;
        public int Ordinal;
        public double Unit;
        public double? X, Y;
        public double BasisW, BasisH;
        public bool Measured;
        public bool CompensateSkew;
    }
    internal sealed class Part
    {
        public readonly string Name;
        public string GroupName;
        public int Created;
        // Empty lookup in ModeLayerKeyUIS instantiates the __def_group list.
        public bool DefaultDecoration => GroupName=="__def_group" || (string.IsNullOrEmpty(GroupName) && Name.StartsWith("_"));
        public readonly Dictionary<string, Value> Props = new Dictionary<string,Value>(StringComparer.OrdinalIgnoreCase);
        public Part(string name) { Name = name; }
        public string Get(string key, string fallback = "") => Props.TryGetValue(key, out var p) ? p.Text : fallback;
    }
    internal sealed partial class Mui
    {
        public const double Width = 1280, Height = 720;
        readonly Archive archive;
        readonly int keys;
        public readonly double SourceAspectRatio;
        public bool IsClassic => archive.IsStock(Entry);
        public double SourceWidth => Height * SourceAspectRatio;
        public readonly Dictionary<string,string> Sounds = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public bool SoundEnd;
        readonly Dictionary<string,string> variables = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> reading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> warned = new HashSet<string>();
        public readonly Dictionary<string,Part> Parts = new Dictionary<string,Part>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Packs = new List<string>();
        public readonly Dictionary<string,List<Value>> Motions = new Dictionary<string,List<Value>>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Warnings = new List<string>();
        public readonly Dictionary<string,string> Videos = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public string VideoFile(Part part)
        {
            if(!part.Props.TryGetValue("file",out var source)) return null;
            string path=Archive.Resolve(source.Directory,source.Text);
            if(!archive.Has(path)) { Warn(part.Name+" 的视频不存在："+path); return null; }
            if(!Videos.TryGetValue(path,out var target))
            {
                string ext=Path.GetExtension(path).ToLowerInvariant();
                if(!Regex.IsMatch(ext,@"^\.[a-z0-9]{1,8}$")) ext=".video";
                Videos[path]=target="video-"+(Videos.Count+1)+ext;
            }
            return target;
        }
        public readonly SortedSet<int> KeyConditions = new SortedSet<int>();
        public readonly string Entry;
        public string Creator = "";
        public double DeclaredLnCutPx;
        public readonly HashSet<int> SplitTailLanes = new HashSet<int>();
        public string NoteSourceMui;
        public int Angle = 30;
        public bool ThreeD;
        static readonly Version ClientVersion=new Version(4,3,7);
        static readonly Version DirectSkewVersion=new Version(4,1,3);
        Version scriptVersion=new Version(0,0,0);
        double unit = 720;
        int lines,creationOrder;

        public Mui(Archive archive, string entry, int keys, double sourceAspectRatio=16.0/9)
        {
            this.archive = archive; this.keys = keys; Entry = entry;
            if (!(sourceAspectRatio > 0 && sourceAspectRatio <= 16))
                throw new InvalidDataException("无效的源屏幕宽高比。");
            SourceAspectRatio = sourceAspectRatio;
            Parse(entry);
            if(IsClassic && keys>=3) ImportClassicHealthBar();
            if(IsClassic) Warn("旧版原生 Key：使用 4.3.7 的桌面布局。旧游戏的个人轨宽、对齐和特效设置不保存在皮肤包中。");
        }
        public void Warn(string message)
        {
            if (warned.Add(message) && Warnings.Count < 120) Warnings.Add(message);
        }
        string Expand(string s, int depth)
        {
            if (depth > 12 || s.Length > 16384) throw new InvalidDataException("循环或过长的 @define 定义。");
            return Regex.Replace(s, @"\{([A-Za-z0-9_]+)\}", m =>
                variables.TryGetValue(m.Groups[1].Value, out var value) ? Expand(value, depth + 1) : m.Value);
        }
        void Parse(string path)
        {
            if (reading.Count == 32 || !reading.Add(path)) throw new InvalidDataException("皮肤脚本循环引用或嵌套过深：" + path);
            var dir = Archive.Dir(path);
            var targets = new List<Part>();
            var motionTargets = new List<string>();
            bool skipping=false;
            bool motion = false;
            string groupName="";
            double basisW=SourceWidth,basisH=Height;
            foreach (string raw in Regex.Split(archive.Text(path), @"\r\n?|\n"))
            {
                if (++lines > 110000) throw new InvalidDataException("皮肤脚本过大。");
                string line = raw.Trim();
                if (line.Length > 16384) throw new InvalidDataException("皮肤脚本行过长。");
                if (line.Length == 0 || line.StartsWith("//")) continue;
                if (line.StartsWith("#"))
                {
                    if (Creator == "")
                    {
                        var credit = Regex.Match(line, @"^#\s*(?:made\s+by|author\s*[:：]|作者\s*[:：])\s*(.+)$", RegexOptions.IgnoreCase);
                        if (credit.Success) Creator = credit.Groups[1].Value.Trim();
                    }
                    var lnCut = Regex.Match(line, @"^#\s*KeyBridge-LnCut\s*:\s*([0-9]+(?:\.[0-9]+)?)$", RegexOptions.IgnoreCase);
                    if (lnCut.Success && double.TryParse(lnCut.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double cutVal))
                        DeclaredLnCutPx = Math.Max(0, Math.Min(300, cutVal));
                    const string capJoin = "# KeyBridge-CapJoin: ";
                    if (line.StartsWith(capJoin, StringComparison.Ordinal) &&
                        int.TryParse(line.Substring(capJoin.Length), out int lane) && lane>0 && lane<=10)
                        SplitTailLanes.Add(lane);
                    continue;
                }
                if (line.StartsWith("@"))
                {
                    var split = Regex.Match(line, @"^@(\S+)\s*(.*)$");
                    var cmd = split.Groups[1].Value.ToLowerInvariant(); var arg = split.Groups[2].Value.Trim();
                    // Native 4.3.7 uses a single skip flag, not nested conditions.
                    if (skipping)
                    { if(cmd=="endif") skipping=false; }
                    else if(cmd=="endif") { }
                    else if(cmd=="if") skipping=!Condition(arg);
                    else
                    {
                        switch (cmd)
                        {
                            case "include": case "includex":
                                var includeArgs=Regex.Match(arg,@"^(\S+)\s+(.+)$");
                                if (includeArgs.Success && !arg.StartsWith("\"") && !arg.StartsWith("'"))
                                {
                                    if (!Condition(includeArgs.Groups[1].Value)) break;
                                    arg = includeArgs.Groups[2].Value;
                                }
                                var include = Archive.Resolve(dir, arg);
                                if (!archive.Has(include))
                                    Warn("原包缺少引用脚本 "+include+"，已继续转换现有定义；该脚本提供的内容无法还原。");
                                else Parse(include);
                                if (cmd == "includex") { reading.Remove(path); return; }
                                break;
                            case "del":
                                Parts.Remove(arg);
                                targets.RemoveAll(p=>p.Name.Equals(arg,StringComparison.OrdinalIgnoreCase));
                                break;
                            case "best": case "cool": case "good": case "miss": case "wipe":
                                string audio = Archive.Resolve(dir,arg);
                                if(archive.Has(audio)) Sounds[cmd]=audio;
                                else Warn("原包缺少 @"+cmd+" 判定音效 "+audio+"。");
                                break;
                            case "texpack":
                                string pack = Archive.Resolve(dir, Expand(arg.Trim('"','\''),0));
                                if (!pack.EndsWith(".plist",StringComparison.OrdinalIgnoreCase)) pack += ".plist";
                                if (!Packs.Contains(pack, StringComparer.OrdinalIgnoreCase)) Packs.Add(pack);
                                break;
                            case "unit":
                                if (int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int units) && units > 0) unit=units;
                                else Warn("无效的 @unit，沿用前一单位：" + arg);
                                break;
                            case "angle":
                                var signed=Regex.Match(arg,@"^\s*[+-]?\d+");
                                double angle;
                                if(signed.Success && double.TryParse(signed.Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out angle) && angle!=0)
                                    Angle=(int)Math.Max(int.MinValue,Math.Min(int.MaxValue,angle))%360;
                                break;
                            case "apply": if (arg.Equals("3d",StringComparison.OrdinalIgnoreCase)) ThreeD = true;
                                else if (arg.Equals("soundend",StringComparison.OrdinalIgnoreCase)) SoundEnd=true;
                                else Warn("未映射 @apply "+arg);
                                break;
                            case "define":
                                var def = Regex.Match(arg, @"^(\S+)\s+(.+)$");
                                if (def.Success)
                                {
                                    try {
                                        var expression=Expand(def.Groups[2].Value,0);
                                        // Native 0x50e340 evaluates once using the Y reference extent.
                                        var px=Measure.Eval(expression, Height/unit, basisH, SourceWidth);
                                        variables[def.Groups[1].Value.Trim('{','}')]=px.ToString("0.################",CultureInfo.InvariantCulture)+"px";
                                    } catch(FormatException) { Warn("无效的 @define：" + arg); }
                                }
                                break;
                            case "version":
                                var valid=Version.TryParse(arg,out var required);
                                // Includes reuse the same 4.3.7 parser. The new
                                // version applies only to actions read from here on.
                                if(valid) scriptVersion=required;
                                if(!valid || required>ClientVersion)
                                { Warn(path+" 需要其他客户端版本："+arg+"。按 4.3.7 的行为结束当前脚本。"); reading.Remove(path); return; }
                                break;
                            default: Warn("未映射脚本指令 @" + cmd); break;
                        }
                    }
                    continue;
                }
                if (skipping) continue;
                int eq = line.IndexOf('=');
                if (eq < 0)
                {
                    if(line.StartsWith("+"))
                    { groupName=line.Substring(1).Trim(); continue; }
                    basisW=SourceWidth; basisH=Height;
                    motion = line.StartsWith(":");
                    targets.Clear();
                    if (motion)
                    { motionTargets.Clear();motionTargets.AddRange(Group(line.Substring(1).ToLowerInvariant()));continue; }
                    foreach (string name in Group(line.ToLowerInvariant()))
                    {
                        if (!Parts.TryGetValue(name,out var part))
                            Parts.Add(name,part = new Part(name){ GroupName=groupName, Created=++creationOrder });
                        targets.Add(part);
                    }
                    if (Parts.Count > 6000) throw new InvalidDataException("皮肤包含的元件过多。");
                }
                else if (!motion)
                {
                    var key = line.Substring(0,eq).Trim(); var value = line.Substring(eq+1).Trim();
                    bool position=Regex.IsMatch(key,@"^(?:pos|size)\d?$",RegexOptions.IgnoreCase);
                    if (key.Equals("parent",StringComparison.OrdinalIgnoreCase) && Parts.TryGetValue(value,out var parentPart) && parentPart.Props.ContainsKey("size"))
                    {
                        basisW=LocalCoord(parentPart,"size",true)*SourceWidth/Width;
                        basisH=LocalCoord(parentPart,"size",false);
                    }
                    if(position || key.Equals("fsize",StringComparison.OrdinalIgnoreCase) ||
                        Regex.IsMatch(key,@"^(?:rect|array)\d*$",RegexOptions.IgnoreCase)) value=Expand(value,0);
                    for (int i=0;i<targets.Count;i++)
                    {
                        var v=new Value { Text=value, Directory=dir, Ordinal=i, Unit=unit, BasisW=basisW, BasisH=basisH,
                            CompensateSkew=scriptVersion<DirectSkewVersion };
                        // 4.3.7 applies group increments to these scalar fields; other
                        // properties clone the first node's value.
                        if (value.Contains("$") && Regex.IsMatch(key,@"^(?:tag|zindex|rotate|opacity)$",RegexOptions.IgnoreCase))
                        {
                            string[] steps=value.Split('$');
                            if(steps.Length==2 && double.TryParse(steps[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double first)
                                && double.TryParse(steps[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double delta))
                            {
                                bool integral=key.Equals("tag",StringComparison.OrdinalIgnoreCase)||key.Equals("zindex",StringComparison.OrdinalIgnoreCase);
                                double step=integral?Math.Truncate(delta):delta,n=integral?Math.Truncate(first):first;
                                for(int j=0;j<i;j++) n=Math.Truncate(n)+step;
                                v.Text=n.ToString("R",CultureInfo.InvariantCulture);
                            }
                        }
                        if (position)
                        {
                            v.X=EvaluateCoord(key,v,true,targets[i].Name);
                            v.Y=EvaluateCoord(key,v,false,targets[i].Name);
                            v.Measured=true;
                        }
                        if (Regex.IsMatch(targets[i].Name, @"^note-\d+$", RegexOptions.IgnoreCase))
                            NoteSourceMui = path;
                        targets[i].Props[key]=v;
                    }
                }
                else
                {
                    foreach(var name in motionTargets)
                    {
                        if(!Motions.TryGetValue(name,out var sequence)) Motions.Add(name,sequence=new List<Value>());
                        sequence.Add(new Value {Text=Expand(line,0),Directory=dir,Unit=unit,BasisW=basisW,BasisH=basisH,
                            CompensateSkew=scriptVersion<DirectSkewVersion});
                    }
                }
            }
            if (skipping) Warn(path+" 缺少 @endif，按文件末尾结束分支。");
            reading.Remove(path);
        }
        bool Condition(string input)
        {
            string s = input.Trim().ToLowerInvariant();
            if (s == "windows" || s == "pc" || s == "desktop" || s == "true") return true;
            if (s == "touch" || s == "phone" || s == "phonex" || s == "ios" || s == "android" || s == "mac" || s == "false") return false;
            var key = Regex.Match(s, @"^(\d{1,2})k$");
            if (key.Success)
            {
                int count = int.Parse(key.Groups[1].Value);
                KeyConditions.Add(count);
                return keys == count;
            }
            if (double.TryParse(s.TrimStart('<','>','='), NumberStyles.Float,CultureInfo.InvariantCulture,out double t))
                return t>0 && (s.StartsWith("<") ? (float)SourceAspectRatio <= (float)t : (float)SourceAspectRatio > (float)t);
            Warn("未识别条件 " + input + "，跳过该分支。"); return false;
        }
        static IEnumerable<string> Group(string section)
        {
            if (!section.Contains("[")) { yield return section; yield break; }
            var group = Regex.Match(section,@"^(.+)\[([\d,\s-]+)\]$");
            if (!group.Success) throw new InvalidDataException("无效的分组：" + section);
            foreach (string piece in group.Groups[2].Value.Split(','))
            {
                var bounds = piece.Split('-');
                if (bounds.Length > 2 || !int.TryParse(bounds[0],out int start) || !int.TryParse(bounds.Last(),out int end)
                    || start > end || end > 1000) throw new InvalidDataException("无效的分组范围：" + section);
                for (int i=start;i<=end;i++) yield return group.Groups[1].Value + i;
            }
        }
        public double Number(Part part, string key, double fallback)
        {
            if (!part.Props.TryGetValue(key,out var p)) return fallback;
            try { return Measure.Eval(p.Text, 1, 1); }
            catch (FormatException) { Warn(part.Name + "." + key + " 无法求值，使用默认值。"); return fallback; }
        }
        public Func<Part,bool,double> NaturalExtent;
        public static bool PixelAnchor(Part part,out int x,out int y)
        {
            x=y=0;var pair=part.Get("anchor").Split(',');
            if(pair.Length!=2) return false;
            // The 4.3.7 reader calls atoi on each side, including for fractional
            // input. For example "2.9,-1.5" stores pixel offsets (2,-1).
            int.TryParse(Regex.Match(pair[0],@"^\s*[+-]?\d+").Value,out x);
            int.TryParse(Regex.Match(pair[1],@"^\s*[+-]?\d+").Value,out y);
            return true;
        }
        public int GridAnchor(Part p)
        {
            if(PixelAnchor(p,out var x,out var y)) return 6;
            if(p.Props.ContainsKey("anchor"))
                return (int)Math.Max(0,Math.Min(8,Number(p,"anchor",0)));
            // The MUI attribute pass changes the pivot only when anchor is present.
            // A cocos Sprite initializes it to (.5,.5) at 0x6D0706..0x6D0714.
            if(p.DefaultDecoration || p.Name=="pause" || p.Name=="skip")
            {
                int type=(int)Number(p,"type",0);
                if(type==0 && p.Props.ContainsKey("tex") || type==4) return 4;
                if(type==3 && HasFrameArt(p)) return 4;
                if(type==0 && !p.Props.ContainsKey("frame")) return 6; // empty cocos Node
            }
            if(p.Name.StartsWith("key-") && p.Props.ContainsKey("tex")) return 4;
            if((p.Name.StartsWith("hit-") || p.Name.StartsWith("press-")) &&
                (HasFrameArt(p) || p.Props.ContainsKey("tex"))) return 4;
            if(p.Name.StartsWith("judge-")) return 6; // The legacy wrapper is a plain Node.
            // KeyNoteSpriteFactory creates the tap from CCSprite before the
            // common attributes, and binds that same sprite at 0x4F2ABB.
            if(p.Name.StartsWith("note-") && p.Props.ContainsKey("tex")) return 4;
            if(p.Name=="bar" && p.Props.ContainsKey("tex")) return 4;
            if(p.Name=="musicbar") return 6; // MusicBarSprite inherits the cocos Node pivot.
            return 0;
        }
        bool HasFrameArt(Part p) => p.Props.ContainsKey("frame") && (NaturalExtent?.Invoke(p,true)??0)>0;
        public Part DrawParent(Part part)
        {
            if((!part.DefaultDecoration && !IsClassic) || !Parts.TryGetValue(part.Get("parent"),out var parent) || parent==part) return null;
            // 0x5AABE4 creates default decorations one by one. 0x50AA12 can attach only
            // to a parent with a live node. Named Key widgets are created before this pass.
            if(parent.Created!=0 && (parent.Name.StartsWith("_") || parent.DefaultDecoration || IsClassic) &&
               ((!parent.DefaultDecoration && !IsClassic) || parent.Created>=part.Created)) return null;
            return parent;
        }
        public Part DrawRoot(Part part)
        {
            Part next;
            while((next=DrawParent(part))!=null) part=next;
            return part;
        }
        public double Coord(Part part, string key, bool horizontal, double fallback = 0, int depth = 0)
        {
            var parent=DrawParent(part);
            if(parent==null || !key.StartsWith("pos",StringComparison.OrdinalIgnoreCase)) return LocalCoord(part,key,horizontal,fallback);
            double x=LocalCoord(part,key,true,horizontal?fallback:0)*SourceWidth/Width;
            double y=LocalCoord(part,key,false,horizontal?0:fallback);
            while(parent!=null)
            {
                int pivot=GridAnchor(parent);
                double ax=(pivot%3)*.5,ay=1-(pivot/3)*.5;
                double w=DrawnExtent(parent,true)*SourceWidth/Width,h=DrawnExtent(parent,false);
                if(PixelAnchor(parent,out var px,out var py))
                {
                    double nw=NaturalExtent?.Invoke(parent,true)??0,nh=NaturalExtent?.Invoke(parent,false)??0;
                    ax=nw>0?px/nw:w>0?px/w:0; ay=nh>0?py/nh:h>0?py/h:0;
                }
                x-=ax*w; y-=ay*h;
                double angle=-Number(parent,"rotate",0)*Math.PI/180,cs=Math.Cos(angle),sn=Math.Sin(angle);
                double rx=x*cs-y*sn;
                y=x*sn+y*cs+LocalCoord(parent,"pos",false);
                x=rx+LocalCoord(parent,"pos",true)*SourceWidth/Width;
                parent=DrawParent(parent);
            }
            return horizontal?x*Width/SourceWidth:y;
        }
        public double DrawnExtent(Part part,bool horizontal)
        {
            double given=Math.Abs(LocalCoord(part,"size",horizontal));
            if(given!=0 || NaturalExtent==null) return given;
            double width=NaturalExtent(part,true),height=NaturalExtent(part,false);
            if(width<=0 || height<=0) return 0;
            double other=Math.Abs(LocalCoord(part,"size",!horizontal));
            double ratio=width/height*Width/SourceWidth;
            if(other>0) return horizontal?other*ratio:other/ratio;
            return horizontal?width*Width/SourceWidth:height;
        }
        public double LocalCoord(Part part,string key,bool horizontal,double fallback=0)
        {
            if (!part.Props.TryGetValue(key,out var p)) return fallback;
            var cached=horizontal?p.X:p.Y;
            return p.Measured ? (cached??fallback) : (EvaluateCoord(key,p,horizontal,part.Name)??fallback);
        }
        double? EvaluateCoord(string key,Value p,bool horizontal,string partName)
        {
            var s = p.Text; double origin = 0;
            int space = s.IndexOfAny(new[]{' ','\t'});
            if (space > 0 && Regex.IsMatch(s.Substring(0,space),@"^[A-Za-z_][A-Za-z0-9_./-]*$"))
            {
                var name=s.Substring(0,space);
                if(Parts.TryGetValue(name,out var parent))
                {
                    string referenceKey=parent.Props.ContainsKey(key)?key:Regex.Replace(key,@"\d$","");
                    origin = LocalCoord(parent,referenceKey,horizontal,0);
                }
                else Warn(partName+"."+key+" 引用了尚未定义的元件 "+name+"，只保留坐标偏移。");
                s=s.Substring(space+1).TrimStart();
            }
            var axes = s.Split(',');
            var term = axes[horizontal || axes.Length == 1 ? 0 : 1].Split('$');
            double factor = Height / p.Unit;
            double axis = horizontal ? p.BasisW : p.BasisH;
            try
            {
                double baseValue = Measure.Eval(term[0],factor,axis,SourceWidth);
                return origin + (baseValue + (term.Length == 2 ? p.Ordinal * Measure.Eval(term[1],factor,axis,SourceWidth) : 0)) * (horizontal ? Width/SourceWidth : 1);
            }
            catch (FormatException) { Warn(partName + "." + key + " 无法换算：" + s); return null; }
        }
    }

    // Calculate in the source unit space, then scale exactly once. Multipliers are dimensionless.
    internal sealed class Measure
    {
        readonly string s;
        readonly double scale, axis, width;
        int pos;
        Measure(string text,double scale,double axis,double width)
        { this.s=Regex.Replace(text,@"\s+",""); this.scale=scale; this.axis=axis; this.width=width; }
        public static double Eval(string text,double scale,double axis,double width=Mui.Width)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            var expr = new Measure(text,scale,axis,width);
            double value = expr.Sum(0)*scale;
            if (expr.pos != expr.s.Length || (double.IsNaN(value) || double.IsInfinity(value)) || Math.Abs(value)>1e8) throw new FormatException();
            return value;
        }
        bool Eat(char ch) { if (pos<s.Length && s[pos]==ch) { pos++; return true; } return false; }
        double Sum(int depth)
        {
            double x=Product(depth);
            while (true) { if (Eat('+')) x+=Product(depth); else if (Eat('-')) x-=Product(depth); else return x; }
        }
        double Product(int depth)
        {
            double x=Atom(depth);
            while (true) { if (Eat('*')) x*=Atom(depth); else if (Eat('/')) x/=Atom(depth); else return x; }
        }
        double Atom(int depth)
        {
            if (depth>48) throw new FormatException();
            if (Eat('-')) return -Atom(depth+1);
            if (Eat('+')) return Atom(depth+1);
            if (Eat('(')) { double x=Sum(depth+1); if (!Eat(')')) throw new FormatException(); return x; }
            int start=pos;
            while (pos<s.Length && (char.IsDigit(s[pos]) || s[pos]=='.')) pos++;
            if (!double.TryParse(s.Substring(start,pos-start),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)) throw new FormatException();
            if (Eat('%')) return n*axis/100/scale;
            if (Eat('p')) { if (!Eat('x')) throw new FormatException(); return n/scale; }
            if (Eat('x')) return n/scale;
            if (Eat('w')) return n*width/1280/scale;
            return n;
        }
    }
}
