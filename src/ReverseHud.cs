using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed partial class ReverseSkin
    {
        // Read declarative fields and a small set of known literal bindings.
        // Never evaluate skin Lua or interpolate its source into the MUI.
        static readonly string[] hudGrades={"best","cool","good","miss"};
        static readonly string[] hudScores={"score","combo","acc","maxcombo"};
        int hudTextId;

        void WriteHud()
        {
            HudJudgments();
            HudTiming();
            HudGauges();
            HudNumbersAndText();
            HudSounds();
        }

        static void HudSet(List<string> props,string key,string value)
        {
            props.RemoveAll(p=>p!=null && p.StartsWith(key+"=",StringComparison.Ordinal));
            props.Add(key+"="+value);
        }

        static double HudComponent(List<string> props,string key,int axis)
        {
            var item=props.FirstOrDefault(p=>p!=null && p.StartsWith(key+"=",StringComparison.Ordinal));
            if(item==null) return 0;
            var xy=item.Substring(key.Length+1).Split(',');
            return xy.Length>axis && double.TryParse(xy[axis],NumberStyles.Float,CultureInfo.InvariantCulture,out double n)?n:0;
        }

        static string HudColor(string raw)
        {
            var match=Regex.Match(raw??"", @"^#?([a-fA-F0-9]{6})(?:[a-fA-F0-9]{2})?$");
            return match.Success?"color=#"+match.Groups[1].Value.ToUpperInvariant():null;
        }

        static int HudInterval(double fps)
        {
            return fps>0?(int)Math.Max(1,Math.Min(60000,Math.Round(1000/fps))):0;
        }

        int HudGrade(VMsg m)
        {
            int trigger=Trigger(m),value=TriggerValue(m);
            if(trigger==8 && value>=1 && value<=4) return value;
            if(trigger>=11 && trigger<=14) return trigger-10;
            return 0;
        }

        void HudJudgments()
        {
            var panels=new List<Tuple<VMsg,VMsg[]>>();
            var singles=new Dictionary<int,Tuple<VMsg[],VMsg[]>>();
            foreach(var m in Modules.Where(x=>!Taken(x)))
            {
                int type=m.I(2);
                if(type==4800 || type==4801)
                {
                    Take(m);
                    var images=m.M(9).All(1).ToArray();
                    if(type==4801 && images.Length>=5)
                    {
                        // 0x3513F2..0x35144F: slots 2/3 are large notes in V.
                        images=new[]{images[0],images[1],null,images[4]};
                        Warn("五档判定的大音符分支无法迁移到旧 Key，普通 Good 位置留空。");
                    }
                    if(images.Length<4) { Warn("判定组缺少四档图片，已跳过。");continue; }
                    panels.Add(Tuple.Create(m,images.Take(4).ToArray()));
                }
                else if((type==5000 || type==5002) && m.Has(7))
                {
                    int grade=HudGrade(m);
                    if(grade==0 && !string.IsNullOrEmpty(Script) && Trigger(m)==0)
                    {
                        var match=Regex.Match(Label(m),@"^judge[-_]?([1-4])$",RegexOptions.IgnoreCase);
                        if(match.Success && Script.IndexOf("judge",StringComparison.OrdinalIgnoreCase)>=0)
                            grade=match.Groups[1].Value[0]-'0';
                    }
                    if(grade==0) continue;
                    Take(m);
                    int lane=Lane(m);
                    if(!singles.TryGetValue(lane,out var group))
                        singles.Add(lane,group=Tuple.Create(new VMsg[4],new VMsg[4]));
                    if(group.Item1[grade-1]!=null) { Warn("同档判定有多张叠图，旧版仅保留第一张。"); continue; }
                    group.Item1[grade-1]=m;
                    group.Item2[grade-1]=m.M(7);
                }
            }
            foreach(var pair in singles.Values)
            {
                if(pair.Item2.Any(i=>i==null)) Warn("独立判定图只覆盖部分档位，其他档位使用透明帧。");
                panels.Add(Tuple.Create(pair.Item1.First(m=>m!=null),pair.Item2));
            }
            bool global=panels.All(p=>!p.Item1.All(4).Any(c=>c.I(1)==1));
            var written=new HashSet<int>();
            foreach(var panel in panels.OrderByDescending(p=>p.Item1.All(4).Any(c=>c.I(1)==1))
                    .ThenByDescending(p=>p.Item2.Where(i=>i!=null).Select(ImagePath).Distinct().Count()))
            {
                var lanes=global?new[]{1}:Enumerable.Range(1,Keys).Where(i=>MatchesLane(panel.Item1,i)).ToArray();
                if(lanes.All(i=>written.Contains(i)))
                {
                    Warn("相同轨道存在多个判定图层，旧版仅保留一组四档判定。");
                    continue;
                }
                var first=panel.Item2.First(i=>i!=null);
                var props=Layout(panel.Item1,first);
                bool animated=panel.Item2.Any(i=>i!=null && i.I(3)>1 && i.N(4)>0);
                if(!animated && panel.Item2.All(i=>i!=null))
                {
                    string frame=FrameGroup(panel.Item2);
                    if(string.IsNullOrEmpty(frame)) { Warn("四档判定帧不完整，已跳过。");continue; }
                    props.Add("frame="+frame);
                    var counter=IsBridge?Modules.FirstOrDefault(x=>x.I(2)==5003 && Label(x)==Label(panel.Item1)+" count"):null;
                    string digits=counter==null?null:HudDigits(counter.M(10),false,out _,out _);
                    if(counter!=null) Take(counter);
                    if(digits==null) props.Add("type=1");
                    else
                    {
                        props.Add("type=2");props.Add("frame2="+digits);
                        double spacing=HudSpacing(counter.M(10));
                        props.Add("size2="+Num(spacing)+"px,0");
                    }
                }
                else
                {
                    var rates=panel.Item2.Where(i=>i!=null && i.I(3)>1 && i.N(4)>0).Select(i=>i.N(4)).Distinct().ToList();
                    if(rates.Count>1) Warn("旧版四档判定共用帧间隔，已采用第一组动画的帧率。");
                    props.Add("type=3");
                    props.Add("interval="+HudInterval(rates.FirstOrDefault()));
                    for(int i=0;i<4;i++)
                    {
                        var image=panel.Item2[i];
                        string frame=image==null?null:Frames(image);
                        if(string.IsNullOrEmpty(frame)) frame=HudBlankFrame();
                        props.Add("frame"+(i==0?"":(i+1).ToString())+"="+frame);
                    }
                }
                if(panel.Item1.M(6).I(6)==0) HudSet(props,"opacity","100");
                foreach(int i in lanes)
                {
                    if(!written.Add(i)) continue;
                    var laneProps=global || panel.Item1.M(6).I(15)==0 ? props : Layout(panel.Item1,first,i);
                    if(!ReferenceEquals(laneProps,props))
                    {
                        foreach(var extra in props.Where(p=>p!=null && !p.StartsWith("anchor=") && !p.StartsWith("pos=") &&
                            !p.StartsWith("size=") && !p.StartsWith("zindex=") && !p.StartsWith("rotate=") &&
                            !p.StartsWith("flip=") && !p.StartsWith("blend=") && !p.StartsWith("motion=")))
                        {
                            if(extra.StartsWith("opacity=")) HudSet(laneProps,"opacity",extra.Substring(8));
                            else laneProps.Add(extra);
                        }
                    }
                    Node("judge-"+i,laneProps.ToArray());
                }
            }
            if(written.Count==0 && !Disabled.Contains(8))
                Node("judge-1","type=1","anchor=4","pos=50%,55%","size=200,0","zindex=112","frame=ui-play-score/0-3");
            // The sole judge-1 is global in 4.3.7. Suppress it on other lanes.
            if(!global && written.Count==1 && written.Contains(1))
                for(int i=2;i<=Keys;i++) Node("judge-"+i,"type=1","anchor=4","pos=-100,-100","size=1,1","frame="+HudBlankFrame(true));
        }

        bool hudBlankWritten;
        string HudBlankFrame(bool four=false)
        {
            if(!hudBlankWritten)
            {
                using(var b=new System.Drawing.Bitmap(1,1))
                using(var stream=new MemoryStream())
                {
                    b.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
                    byte[] bytes=stream.ToArray();
                    for(int i=0;i<4;i++) Asset("hud-blank-"+i+".png",bytes);
                }
                hudBlankWritten=true;
            }
            return four?"hud-blank/0-3":"hud-blank/0-0";
        }

        void HudTiming()
        {
            var written=new HashSet<string>();
            foreach(var m in Modules.Where(x=>!Taken(x) && (x.I(2)==5000 || x.I(2)==5002)))
            {
                int trigger=Trigger(m);
                string side=trigger==9?"fast":trigger==10?"slow":null;
                if(side==null && trigger==0 && !string.IsNullOrEmpty(Script))
                {
                    var match=Regex.Match(Label(m),@"^(?:hit[-_])?(fast|early|slow|late)$",RegexOptions.IgnoreCase);
                    if(!match.Success || Script.IndexOf(Label(m),StringComparison.OrdinalIgnoreCase)<0) continue;
                    string token=match.Groups[1].Value.ToLowerInvariant();
                    side=token=="fast" || token=="early"?"fast":"slow";
                }
                if(side==null) continue;
                Take(m);
                if(written.Contains(side)) { Warn("快慢指示有多个图层，旧版每个方向只保留一组。");continue; }
                var im=m.M(7);
                var props=Layout(m,im);
                int alpha=m.M(6).I(6);
                if(IsBridge)
                {
                    var a=Regex.Match(Script??"",side+@"=\{name='hit-"+side+@"',alpha=(\d{1,3})");
                    if(a.Success) alpha=int.Parse(a.Groups[1].Value,CultureInfo.InvariantCulture);
                }
                HudSet(props,"opacity",alpha>0?Math.Min(alpha,100).ToString():"100");
                bool frames=m.I(2)==5002 && im.I(3)>0;
                string file=frames?Frames(im):ImageFile(im);
                if(string.IsNullOrEmpty(file)) continue;
                props.Add((frames?"frame=":"tex=")+file);
                if(frames) props.Add("interval="+HudInterval(im.N(4,24)));
                Node("hit-"+side,props.ToArray());
                written.Add(side);
            }
        }

        void HudGauges()
        {
            int hp=0;
            bool progress=false;
            foreach(var m in Modules.Where(x=>!Taken(x)))
            {
                int use=m.I(1),type=m.I(2);
                bool scripted=(type==5000 || type==5004) && string.Equals(Label(m),"progress",StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(Script) && Regex.IsMatch(Script,@"\b\w*progress\s*(?::\s*DoWidth\s*\(|\.\s*Width\s*=)",RegexOptions.IgnoreCase);
                if(scripted) use=5;
                if(type==4900 && use!=4 && use!=5) use=Trigger(m);
                if((use!=4 && use!=5) || !m.Has(7)) continue;
                Take(m);
                if(use==5?progress:hp>=2) { Warn("旧版支持一条进度条和两条血条，多余的计量条已跳过。");continue; }
                var im=m.M(7);
                var props=Layout(m,im);
                string name=use==4?"hp-"+(hp+1):"progress";
                if(!HudDots(m,props))
                {
                    string file=type==5004?"g-white.png":SliceImageFile(m,im,Box(m,im));
                    if(string.IsNullOrEmpty(file)) continue;
                    if(type==5004) props.Add(HudColor(im.S(15)));
                    props.Add("type=0");props.Add("type2="+(im.I(13)==1?"1":"0"));props.Add("tex="+file);
                    if(scripted)
                    {
                        double h=HudComponent(props,"size",1);
                        HudSet(props,"size",Num(Width)+","+Num(h>0?h:4));
                        Warn("脚本控制的进度条按旧版歌曲进度填充。");
                    }
                }
                Node(name,props.ToArray());
                if(use==4) hp++; else progress=true;
            }
            if(hp==0 && !Disabled.Contains(2))
            {
                Node("_hud_hp_bg","anchor=2","pos=100%-8,100%-8","size=0,36","zindex=110","tex=ui-play-hp0.png");
                Node("hp-1","type=0","type2=1","anchor=5","pos=100%-20,100%-26","size=313,19","zindex=111","tex=ui-play-hp1.png");
            }
            if(!progress && !Disabled.Contains(10))
                Node("progress","type=0","type2=0","anchor=0","pos=0,100%","size=100%,3","zindex=111","tex=g-white.png");
        }

        bool HudDots(VMsg m,List<string> props)
        {
            if(!IsBridge || !Regex.IsMatch(Label(m),@"^(?:hp-1|hp-2|score-hp|progress)$")) return false;
            string prefix="kb.dot."+Label(m)+".";
            var dots=Modules.Where(x=>Label(x).StartsWith(prefix,StringComparison.Ordinal)).ToList();
            if(dots.Count==0) return false;
            foreach(var dot in dots) Take(dot);
            var lit=dots.FirstOrDefault(x=>Label(x)==prefix+"on1");
            var unlit=dots.FirstOrDefault(x=>Label(x)==prefix+"off1");
            if(lit==null || unlit==null) return false;
            var frame=FrameGroup(new[]{lit.M(7),unlit.M(7)});
            if(string.IsNullOrEmpty(frame)) return false;
            props.Add("type=1");props.Add("count="+(dots.Count/2));props.Add("frame="+frame);
            var match=Regex.Match(Script??"","prefix='"+Regex.Escape(prefix)+@"'[^}\r\n]{0,180}pitch=([0-9.Ee+-]+)");
            string file=ImagePath(lit.M(7));
            var size=string.IsNullOrEmpty(file)?System.Drawing.Size.Empty:PictureSize(file);
            double h=HudComponent(props,"size",1),w=HudComponent(props,"size",0);
            if(match.Success && h>0 && w>0 && size.Height>0 &&
                double.TryParse(match.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double pitch))
                props.Add("pos2="+Num(pitch*w*size.Height/h)+"px,0");
            return true;
        }

        static string HudNumberPath(VMsg n,int i)
        {
            string file=n.S(1),prefix=n.S(5);
            if(string.IsNullOrEmpty(file)) return null;
            if(string.IsNullOrEmpty(prefix)) prefix=Regex.Replace(file,@"\d+\.[a-zA-Z0-9]+$","");
            int start=n.I(6);
            if(start<0 || start>int.MaxValue-12 || prefix==file) return null;
            int dot=file.LastIndexOf('.');
            return prefix+(start+i).ToString(CultureInfo.InvariantCulture)+(dot<0?".png":file.Substring(dot));
        }
        double HudSpacing(VMsg n)
        {
            var path=HudNumberPath(n,0);
            int width=path==null?0:PictureSize(path).Width;
            return width<=0?1:Math.Max(.01,1+n.N(4)/width);
        }
        string HudDigits(VMsg n,bool acc,out bool proportional,out double spacing)
        {
            proportional=false;spacing=1;
            var files=Enumerable.Range(0,acc?12:10).Select(i=>HudNumberPath(n,i)).ToList();
            if(files.Any(f=>string.IsNullOrEmpty(f))) return null;
            var zero=PictureSize(files[0]);
            if(zero.Width<=0) return null;
            for(int i=1;i<files.Count;i++)
            {
                var size=PictureSize(files[i]);
                if(size.Width<=0) return null;
                if(size.Width!=zero.Width) proportional=true;
            }
            spacing=HudSpacing(n);
            return FrameFiles(files);
        }
        string HudScoreName(VMsg m)
        {
            bool number=m.I(2)==5003;
            string text=(number?m.M(10).S(2):m.M(8).S(1)).Trim().ToLowerInvariant();
            foreach(var key in hudScores)
                if(text=="{"+key+"}") return key;
            if(!number) return null;
            string name=Label(m).ToLowerInvariant();
            foreach(var key in hudScores)
                if(name=="score-"+key || name==key && !string.IsNullOrEmpty(Script)) return key;
            switch(Trigger(m))
            {
                case 1:return "score";case 2:return "combo";case 3:return "acc";case 32:return "maxcombo";
                default:return null;
            }
        }
        void HudNumbersAndText()
        {
            var written=new HashSet<string>();
            foreach(var m in Modules.Where(x=>!Taken(x) && (x.I(2)==5003 || x.I(2)==5001))
                    .OrderByDescending(x=>x.I(2)==5003))
            {
                Take(m);
                bool number=m.I(2)==5003;
                var data=m.M(number?10:8);
                string key=HudScoreName(m);
                bool hidden=m.M(6).I(6)==0;
                if(key==null)
                {
                    if(Trigger(m)!=0) { Warn("旧版无法按事件显示自定义文字，已跳过对应元件。"); continue; }
                    HudText(m,number?data.S(2):data.S(1),data.N(number?3:4),number?null:HudColor(data.S(3)));
                    continue;
                }
                // Invisible text modules often exist just to feed a script variable.
                if(hidden && !IsBridge && !number && !m.All(20).Any(a=>a.I(1)==10 && a.N(5)>0)) continue;
                if(!written.Add(key))
                {
                    if(m.M(6).I(6)>0) Warn("旧版仅支持一处 "+key+" 显示，优先保留位图数字。");
                    continue;
                }
                string frame=null;
                bool proportional=false;
                double spacing=1;
                if(number) frame=HudDigits(data,key=="acc",out proportional,out spacing);
                if(string.IsNullOrEmpty(frame))
                {
                    if(number) Warn("数字序列不完整，"+key+" 使用 4.3.7 内置字形。");
                    frame=key=="combo"?"font-combo/0-9":key=="acc"?"font-number/0-11":"font-number/0-9";
                    spacing=key=="combo" ? .75 : .65;
                }
                int interval=1;
                var props=Layout(m);
                if(IsBridge)
                {
                    var match=Regex.Match(Script??"",@"\{'score-"+key+@"',\d+,(\d{1,8})\}");
                    if(match.Success) interval=int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
                    var glyph=Regex.Match(Script??"",@"\{'score-"+key+@"',([0-9.Ee+-]+),(true|false),");
                    if(glyph.Success) proportional=glyph.Groups[2].Value=="true";
                }
                if(m.M(6).I(6)==0) HudSet(props,"opacity","100");
                props.Add("frame="+frame);
                props.Add("fsize="+HudFontSize(data.N(number?3:4)));
                props.Add("pos2="+Num(spacing)+"px,0");
                props.Add("type="+(proportional?"1":"0"));
                props.Add("interval="+interval);
                if(!number) props.Add(HudColor(data.S(3)));
                Node("score-"+key,props.ToArray());
            }
            if(!written.Contains("combo") && !Disabled.Contains(4))
                Node("score-combo","anchor=4","pos=50%,75%","fsize=40","frame=font-combo/0-9","pos2=0.75px,0","zindex=112");
            if(!written.Contains("score") && !Disabled.Contains(3))
                Node("score-score","anchor=2","pos=100%-18,100%-54","fsize=28","frame=font-number/0-9","pos2=0.65px,0","zindex=112");
            if(!written.Contains("acc") && !Disabled.Contains(5))
                Node("score-acc","anchor=1","pos=50%,70%","fsize=20","frame=font-number/0-11","pos2=0.65px,0","zindex=112");
        }

        int HudFontSize(double percent)
        {
            return percent<=0?20:(int)Math.Max(1,Math.Min(4096,Math.Round(percent*Height/100)));
        }
        void HudText(VMsg m,string text,double percent,string color)
        {
            if(string.IsNullOrWhiteSpace(text)) return;
            if(!IsBridge && InitHiddenModules().Contains(Label(m)) && !HasFadeIn(m)) return;
            int size=HudFontSize(percent);
            var layout=Layout(m);
            if(m.M(6).I(6)==0)
            {
                var alpha=m.All(20).FirstOrDefault(a=>a.I(1)==10 && a.N(5)>0);
                if(alpha!=null) HudSet(layout,"opacity",Num(Math.Min(100,alpha.N(5))));
                else if(IsBridge) HudSet(layout,"opacity","100");
                else if(!HudIntro(m,layout)) return;
            }
            if(!IsBridge && !Regex.IsMatch(text,@"\{(?:title|artist|creator|version|bpm|length|player|mode|diff)\}",RegexOptions.IgnoreCase)
                && ScriptWrittenTextModules().Contains(Label(m)))
            {
                Warn("旧版 Key 无法计算脚本统计值，已略去对应占位文字。");
                return;
            }
            if(Regex.IsMatch(text,@"^[\d. /%]+$") && !string.IsNullOrEmpty(Script)
                && Regex.IsMatch(Label(m),@"^[A-Za-z_][A-Za-z0-9_]{0,63}$") &&
                Regex.IsMatch(Script,@"\b"+Regex.Escape(Label(m))+@"\s*\.\s*Text\s*=\s*[A-Za-z_]\w*"))
            {
                Warn("旧版 Key 无法计算脚本统计值，已略去对应占位文字。");
                return;
            }
            var lines=Regex.Split(text,@"\r\n?|\n");
            int pivot=m.M(6).I(2),count=Math.Min(128,lines.Length);
            if(lines.Length>count) Warn("文字超过 128 行，已截断。");
            double x=HudComponent(layout,"pos",0),y=HudComponent(layout,"pos",1);
            for(int i=0;i<count;i++)
            {
                bool dynamic=false,unsupported=false;
                string line=Regex.Replace(lines[i],@"\{([^{}\r\n]*)\}",match=>{
                    string name=match.Groups[1].Value.ToLowerInvariant();
                    switch(name)
                    {
                        case "art": case "orgart": name="artist";break;
                        case "orgtitle":name="title";break;
                        case "ver":name="version";break;
                        case "total":name="length";break;
                        case "title":case "artist":case "version":case "length":case "player":case "creator":case "bpm":break;
                        default:unsupported=true;return "";
                    }
                    dynamic=true;
                    return "{"+name+"}";
                });
                if(unsupported)
                {
                    Warn("旧版 Key 无法显示部分 V 动态文字（例如统计计数或模组），已略去不支持的内容。");
                    if(!dynamic) continue;
                }
                line=SafeLine(line);
                if(string.IsNullOrWhiteSpace(line)) continue;
                var props=new List<string>(layout);
                if(count>1)
                {
                    double dy=((pivot/3)*.5*(count-1)-i)*size*1.2;
                    double angle=m.M(6).N(3)*Math.PI/180;
                    HudSet(props,"pos",Num(x-dy*Math.Sin(angle))+","+Num(y+dy*Math.Cos(angle)));
                }
                props.Add("type=1");props.Add("text="+line);props.Add("fsize="+size);props.Add(color);
                Node("_hud_text_"+(++hudTextId),props.ToArray());
            }
        }

        // Some skins place a hidden label at the upper edge, then slide it
        // into the field. Use only a literal endpoint, never a Lua expression.
        bool HudIntro(VMsg m,List<string> props)
        {
            if(string.IsNullOrEmpty(Script) || Label(m).Length>128) return false;
            var binding=Regex.Match(Script,@"\b([a-zA-Z_]\w{0,63})\s*=\s*Module\s*:\s*Find\s*\(\s*['""]"+
                Regex.Escape(Label(m))+@"['""]\s*\)");
            if(!binding.Success) return false;
            var move=Regex.Match(Script,@"\b"+Regex.Escape(binding.Groups[1].Value)+
                @"\s*:\s*DoMoveY\s*\(\s*\{[^}]{0,360}?\bto\s*=\s*(-?\d{1,6}(?:\.\d+)?)\s*[,}]");
            if(!move.Success || !double.TryParse(move.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double dy)) return false;
            // DoMoveY offsets use V's 1080-high script canvas.
            var p=m.M(6);
            if(p.N(12)!=0) return false;
            HudSet(props,"pos",Num(HudComponent(props,"pos",0))+","+Num(HudComponent(props,"pos",1)+dy*Height/1080));
            HudSet(props,"opacity","100");
            Warn("脚本入场文字按最终位置显示，省略入场动画。");
            return true;
        }

        void HudSounds()
        {
            var sounds=new Dictionary<int,string>();
            string common=null;
            foreach(var m in Modules.Where(x=>!Taken(x) && x.I(2)==5006))
            {
                Take(m);
                int grade=HudGrade(m);
                var sound=m.M(13);
                if(grade==0 && IsBridge) grade=Array.IndexOf(hudGrades,Label(m).Replace("kb.audio.",""))+1;
                bool all=grade==0 && (Trigger(m)==8 && TriggerValue(m)==0 || Trigger(m)==15 && TriggerValue(m)==1);
                if(grade==4 || grade==0 && !all || sound.I(2)!=0)
                {
                    Warn("旧版普通 Key 只播放 Best、Cool、Good 判定音，已略去其他触发音和循环音。");
                    continue;
                }
                string file=FileAsset(sound.S(1));
                if(string.IsNullOrEmpty(file)) continue;
                if(sound.Has(3) && sound.I(3)!=100) Warn("单个音效的独立音量沿用旧版游戏设置。");
                if(all) common=common??file;
                else if(!sounds.ContainsKey(grade)) sounds[grade]=file;
            }
            for(int i=1;i<=3;i++)
            {
                if(!sounds.TryGetValue(i,out string path)) path=common;
                if(path!=null) Directive("@"+hudGrades[i-1]+" "+path);
            }
            if(IsBridge && Regex.IsMatch(Script??"",@"\blocal\s+tailSound\s*=\s*true\b")) Directive("@apply soundend");
        }
    }
}
