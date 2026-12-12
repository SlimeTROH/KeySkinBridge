using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal static class Motion
    {
        static readonly Dictionary<string,int> Types = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase) {
            {"movex",1},{"mx",1},{"movey",2},{"my",2},{"move",3},{"m",3},{"width",4},{"w",4},{"height",5},{"h",5},{"size",6},
            {"scalex",7},{"sx",7},{"scaley",8},{"sy",8},{"scale",9},{"s",9},{"f",10},{"fade",10},{"r",11},{"rotate",11},
            {"tint",12},{"show",13},{"hide",14},{"skew",15},{"skewx",16},{"skewy",17},
            {"skewo",15},{"skewxo",16},{"skewyo",17},{"tag",18},{"etag",19}
        };
        static readonly Dictionary<string,string> Aliases=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {"n","name"},{"f","from"},{"t","time"},{"r","repeat"},{"tr","trans"}
        };
        static string[] Pair(string value) => value.Trim().Trim('(',')').Split(',').Select(s=>s.Trim()).ToArray();
        static double Num(string value) => Measure.Eval(value,1,1);
        static int RepeatCount(string input)
        {
            // 4.3.7 calls the Windows CRT atoi. Long decimal counts saturate.
            // Reserve one count for the first cycle, which V adds to this field.
            var number=Regex.Match(input,@"^\s*([+-]?)([0-9]+)");
            if(!number.Success) return 0;
            long count=0;
            foreach(char digit in number.Groups[2].Value)
                count=Math.Min(int.MaxValue-1L,count*10+digit-'0');
            if(number.Groups[1].Value=="-" && count>0) return int.MaxValue-1;
            return (int)count;
        }
        static readonly string[] Bindings={"motion","hover","leave","press","release"};
        static readonly Regex KeyCap=new Regex(@"^key-\d+$",RegexOptions.CultureInvariant);
        static readonly Regex DeferredBinding=new Regex(@"^(?:action|event)[0-9]*$",RegexOptions.IgnoreCase);
        static readonly Regex Field=new Regex(@"(\w+)\s*=\s*(\([^)]*\)|[^,]+)");
        static Dictionary<string,string> Fields(string text)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match match in Field.Matches(text)) {
                var key=match.Groups[1].Value;
                result[Aliases.TryGetValue(key,out var full)?full:key]=match.Groups[2].Value.Trim();
            }
            return result;
        }
        static void Times(Dictionary<string,string> fields,out double start,out double finish)
        {
            var value=fields.TryGetValue("atime",out var time)||fields.TryGetValue("time",out time)?time:"0";
            var times=Pair(value);
            start=times.Length==1?0:Num(times[0]); finish=Num(times.Last());
            if(times.Length==2 && times[1].StartsWith("+",StringComparison.Ordinal)) finish+=start;
            finish=Math.Max(start,finish);
        }
        static IEnumerable<Value> Sequence(Mui doc,Part p,string binding)
        {
            string name=p.Get(binding).Trim().TrimStart(':');
            if(name.Length==0) return Enumerable.Empty<Value>();
            if(doc.Motions.TryGetValue(name,out var list)) return list;
            if(Field.IsMatch(name) && p.Props.TryGetValue(binding,out var inline)) return new[]{inline};
            return Enumerable.Empty<Value>();
        }
        internal static bool IsDedicatedKey(Mui doc,Part part)
            => !doc.IsClassic && !part.DefaultDecoration && KeyCap.IsMatch(part.Name);
        static bool IsSkew(int type) => type>=15 && type<=17;
        static bool HasFilledEndpoint(Dictionary<string,string> fields)
            => fields.Values.Any(v=>v.Equals("fill",StringComparison.OrdinalIgnoreCase));
        static bool IsFinishedSkew(string binding,Dictionary<string,string> fields,double finish)
            => binding=="motion" && finish<=0 && !fields.ContainsKey("repeat") && !HasFilledEndpoint(fields);
        static bool CompensatesSkew(Value value,string name)
            => value.CompensateSkew || name.EndsWith("o",StringComparison.OrdinalIgnoreCase);
        static double CompensatedSkew(double angle,double ratio,bool vertical)
        {
            double scale=vertical?1/ratio:ratio;
            return Math.Atan(Math.Tan(angle*Math.PI/180)*scale)*180/Math.PI;
        }
        public static bool TryInitialSkew(Mui doc,Part part,double ratio,out double x,out double y)
        {
            x=0;y=0;
            var direct=Pair(part.Get("skew"));
            try
            {
                x=Measure.Eval(direct[0],1,100);
                if(direct.Length>1) y=Measure.Eval(direct[1],1,100);
            }
            catch(FormatException) { }
            double timeX=double.NegativeInfinity,timeY=timeX;
            if(!IsDedicatedKey(doc,part))
                foreach(var value in Sequence(doc,part,"motion"))
                {
                    var fields=Fields(value.Text);
                    if(!fields.TryGetValue("name",out var name)||!Types.TryGetValue(name,out var kind)||!IsSkew(kind)) continue;
                    try
                    {
                        Times(fields,out _,out var finish);
                        if(!IsFinishedSkew("motion",fields,finish)) continue;
                        var endpoint=Pair(fields.TryGetValue("to",out var to)?to:"0");
                        bool compensate=CompensatesSkew(value,name);
                        if(kind!=17 && finish>=timeX)
                        {
                            double angle=Num(endpoint[0]);
                            x=compensate?CompensatedSkew(angle,ratio,false):angle;
                            timeX=finish;
                        }
                        if(kind!=16 && finish>=timeY)
                        {
                            double angle=Num(endpoint[kind==15?Math.Min(1,endpoint.Length-1):0]);
                            y=compensate?CompensatedSkew(angle,ratio,true):angle;
                            timeY=finish;
                        }
                    }
                    catch(FormatException) { }
                }
            return (Math.Abs(x)>.01 || Math.Abs(y)>.01) && Math.Abs(x)<75 && Math.Abs(y)<75;
        }
        public static bool NeedsLiveSkew(Part p,Mui doc)
        {
            if(IsDedicatedKey(doc,p)) return false;
            foreach(var binding in Bindings)
                foreach(var row in Sequence(doc,p,binding)) {
                    var fields=Fields(row.Text);
                    if(!fields.TryGetValue("name",out var name)||!Types.TryGetValue(name,out var kind)||!IsSkew(kind)) continue;
                    try {
                        Times(fields,out _,out var finish);
                        if(!IsFinishedSkew(binding,fields,finish)) return true;
                    } catch(FormatException) { }
                }
            return false;
        }
        public static bool AnimatesTint(Part p,Mui doc)
        {
            return Bindings.Any(binding=>Sequence(doc,p,binding).Any(row=>
                Fields(row.Text).TryGetValue("name",out var name) && name.Equals("tint",StringComparison.OrdinalIgnoreCase)));
        }
        public static bool NeedsLiveProjection(Part p,Mui doc)
        {
            for(var node=p;node!=null;node=doc.DrawParent(node))
            {
                if(IsDedicatedKey(doc,node)) continue;
                foreach(var binding in Bindings)
                    foreach(var row in Sequence(doc,node,binding))
                    {
                        var fields=Fields(row.Text);
                        if(!fields.TryGetValue("name",out var name)||!Types.TryGetValue(name,out var kind)) continue;
                        if(!(kind>=1&&kind<=9 || kind==11 || kind>=15&&kind<=17)) continue;
                        try
                        {
                            Times(fields,out var start,out var finish);
                            if(binding!="motion" || finish>0 || fields.ContainsKey("repeat") ||
                                HasFilledEndpoint(fields)) return true;
                        }
                        catch(FormatException) { }
                    }
            }
            return false;
        }
        static string F(double n) => n.ToString("R",CultureInfo.InvariantCulture);
        // Skin-controlled text is data even when the destination is a Lua string literal.
        internal static string LuaText(string s) => "'"+string.Concat(Encoding.UTF8.GetBytes(s).Select(b=>
            b>=32 && b<=126 && b!=39 && b!=92 ? ((char)b).ToString() : "\\"+b.ToString("D3",CultureInfo.InvariantCulture)))+"'";
        static int Color(string s)
        {
            int c;
            if(s.Length!=7 || s[0]!='#' || !int.TryParse(s.Substring(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out c))
                throw new FormatException();
            return c;
        }
        internal static bool IsLoopingDecoration(Mui doc,Part part,Module module)
            => module.Kind==Kind.Frames && part.Name.StartsWith("_") && doc.Number(part,"type",0)==3;
        internal static bool InitialVisibility(Mui doc,Part part,Module module)
            // 0x509573 starts the looping StateAnimator after applying the sprite properties.
            => IsLoopingDecoration(doc,part,module) || doc.Number(part,"show",1)!=0;
        public static void Attach(Mui doc,Skin skin)
        {
            foreach(var part in doc.Parts.Values)
                foreach(var key in part.Props.Keys.Where(k=>DeferredBinding.IsMatch(k) && part.Get(k).Trim().Length>0))
                    doc.Warn(part.Name+" 的 "+key+" 在已追踪的 Windows 4.3.7 Key 游玩路径中无触发调用。");
            foreach(var module in skin.Modules)
            {
                string source=module.Name.Split(' ')[0];
                if(!doc.Parts.TryGetValue(source,out var part)) continue;
                int originalAlpha=module.Alpha;
                bool visible=InitialVisibility(doc,part,module);
                if(!visible) module.Alpha=0;
                if(IsDedicatedKey(doc,part))
                {
                    if(Bindings.Any(key=>part.Get(key).Trim().Length>0))
                        doc.Warn(part.Name+" 的动作声明在 4.3.7 专用键帽路径中不会注册。");
                    continue;
                }
                bool visibility=!visible || Bindings.Any(key=>Sequence(doc,part,key).Any(v=>
                    Regex.IsMatch(v.Text,@"\b(?:n|name)\s*=\s*(?:show|hide)\b",RegexOptions.IgnoreCase)));
                bool gate=module.Trigger!=0 && (visibility || Bindings.Any(key=>Sequence(doc,part,key).Any(v=>
                    Regex.IsMatch(v.Text,@"\b(?:n|name)\s*=\s*(?:f|fade)\b",RegexOptions.IgnoreCase))));
                if(gate && Bindings.Any(key=>Sequence(doc,part,key).Any())) module.Alpha=100; // native press/hit owns Image.color.a
                foreach(string binding in Bindings)
                {
                if(part.Get(binding).Trim().Length==0) continue;
                var values=Sequence(doc,part,binding).ToList();
                int keyLane=0;
                var indexedKey=Regex.Match(source,@"^key-(\d+)$");
                if(indexedKey.Success) int.TryParse(indexedKey.Groups[1].Value,out keyLane);
                if(values.Count==0) { doc.Warn(source+" 的 "+binding+" 绑定未找到动作序列："+part.Get(binding));continue; }
                foreach(var value in values)
                {
                    var fields=Fields(value.Text);
                    if(!fields.TryGetValue("name",out var name)) { doc.Warn(source+" 缺少动画名称："+value.Text);continue; }
                    try
                    {
                        Times(fields,out var start,out var finish);
                        if(!Types.TryGetValue(name,out var type)) { doc.Warn("尚未映射动画 "+name+"（"+source+"）。");continue; }
                        if(type==18||type==19) { doc.Warn(source+" 的 "+name+" 设置旧引擎节点事件路由编号；V 无对应的旧 UI 事件分发器。");continue; }
                        if(type>=15 && !module.RuntimeSkew) {
                            if(NeedsLiveSkew(part,doc)) doc.Warn(source+" 的投影或专用元件未重建动态 skew。");
                            continue;
                        }
                        bool step=type==13||type==14;
                        string fallback=type==12?"#FFFFFF":"0";
                        string from=fields.TryGetValue("from",out var rawFrom)?rawFrom:fallback;
                        string to=fields.TryGetValue("to",out var rawTo)?rawTo:fallback;
                        // The old parser uses one fill-current-start flag for both endpoint spellings.
                        bool fill=from.Equals("fill",StringComparison.OrdinalIgnoreCase)||to.Equals("fill",StringComparison.OrdinalIgnoreCase);
                        if(from.Equals("fill",StringComparison.OrdinalIgnoreCase)) from=fallback;
                        if(to.Equals("fill",StringComparison.OrdinalIgnoreCase)) to=fallback;
                        double[] a,b;
                        if(type==12) { a=new double[]{Color(from)}; b=new double[]{Color(to)}; }
                        else if(step) { a=b=new double[]{type==13?1:0};finish=start; }
                        else {
                            var fv=Pair(from);var tv=Pair(to);
                            int axes=(type==3 || type==6 || type==9 || type==15)?2:1;
                            a=new double[axes];b=new double[axes];
                            for(int axis=0;axis<axes;axis++) {
                                a[axis]=ConvertValue(fv[Math.Min(axis,fv.Length-1)],type,axis,value,doc,module);
                                b[axis]=ConvertValue(tv[Math.Min(axis,tv.Length-1)],type,axis,value,doc,module);
                            }
                        }
                        if(IsSkew(type) && CompensatesSkew(value,name)) {
                            for(int axis=0;axis<a.Length;axis++) {
                                bool vertical=type==17||axis==1;
                                a[axis]=CompensatedSkew(a[axis],module.LegacyScaleRatio,vertical);
                                b[axis]=CompensatedSkew(b[axis],module.LegacyScaleRatio,vertical);
                            }
                        }
                        if(module.Trigger!=0 && binding=="motion" && !fields.ContainsKey("atime") && finish==0 && !fill) {
                            if(type==11) { module.Rotate=(int)b[0];continue; }
                        }
                        int extra=0,direction=0,ease=0;
                        double delay=0;
                        if(fields.TryGetValue("repeat",out var repeat)) {
                            var r=Pair(repeat);
                            direction=r[0].StartsWith("r",StringComparison.OrdinalIgnoreCase)?2:1;
                            extra=RepeatCount(direction==2?r[0].Substring(1):r[0]);
                            if(r.Length>1) delay=Math.Max(0,Num(r[1]));
                        }
                        double[] curve=null;
                        if(fields.TryGetValue("trans",out var transition))
                        {
                            if(transition.Equals("easein",StringComparison.OrdinalIgnoreCase)) ease=1;
                            else if(transition.Equals("easeout",StringComparison.OrdinalIgnoreCase)) ease=2;
                            else if(transition.StartsWith("(")) {
                                curve=Pair(transition).Select(Num).ToArray(); if(curve.Length!=4) throw new FormatException();
                            } else if(!transition.Equals("linear",StringComparison.OrdinalIgnoreCase)) doc.Warn(source+" 未知缓动 "+transition+"，沿用旧版的线性默认值。");
                        }
                        bool custom=type>=12 || ((visibility||gate) && type==10) || curve!=null || fill || binding!="motion";
                        if(custom) {
                            string row="{"+LuaText(module.Name)+","+type+","+F(start)+","+F(finish)+","
                                +F(a[0])+","+F(b[0])+","+(a.Length==2?F(a[1])+","+F(b[1]):"0,0")+","
                                +extra+","+direction+","+F(delay)+","+ease+","
                                +(curve==null?"false":"{"+string.Join(",",curve.Select(F))+"}")+","
                                +originalAlpha+","+(visible?"true":"false")+","+((visibility||gate)?"true":"false")+","+LuaText(binding)+","+(fill?"true":"false")+","+(gate?"true":"false")+","+keyLane
                                +","+F(module.ShearOffsetX)+","+F(module.ShearOffsetY)+","+F(module.InitialShearX)+","+F(module.InitialShearY)+"}";
                            skin.ScriptMotions.Add(row);
                        } else {
                            var animation=new Pb().Int(1,type).Real(2,start).Real(3,finish).Real(4,a[0]).Real(5,b[0])
                                .Int(8,extra).Int(9,direction).Real(10,delay).Int(11,ease);
                            if(a.Length==2) animation.Real(6,a[1]).Real(7,b[1]);
                            module.Animations.Add(animation);
                        }
                    } catch(FormatException) { doc.Warn(source+" 的动画参数无法解析："+value.Text); }
                }
                }
            }
        }
        static double ConvertValue(string s,int type,int axis,Value v,Mui doc,Module module)
        {
            if((type>=7 && type<=9)||type>=15) return Num(s);
            if(type==10) return Math.Max(0,Math.Min(100,Measure.Eval(s,1,100)));
            if(type==11) return -Num(s);
            bool horizontal=type==1||type==4||((type==3||type==6)&&axis==0);
            double basis=horizontal?v.BasisW:v.BasisH;
            if(basis<=0) basis=horizontal?doc.SourceWidth:Mui.Height;
            double pixels=Measure.Eval(s,Mui.Height/v.Unit,basis,doc.SourceWidth)*1.5*(horizontal?Mui.Width/doc.SourceWidth:1);
            if(type<=3)
            {
                var part=module.Source;
                if(part!=null && doc.DrawParent(part)!=null)
                    pixels-=doc.LocalCoord(part,"pos",horizontal)*1.5;
                else pixels-=horizontal?module.X*19.2:module.Y*10.8;
            }
            return pixels;
        }
    }
}
