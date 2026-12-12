using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed partial class Images
    {
        internal static readonly string[] ClassicPacks = { "ui1080-0", "play1080-0", "play-key-0" };
        void IndexClassicSheetReplacements()
        {
            if(!archive.HasStock) return;
            foreach(string pack in ClassicPacks)
                foreach(string sheet in archive.Names.Where(n=>Path.GetFileName(n).Equals(pack+".png",StringComparison.OrdinalIgnoreCase)))
                {
                    string map=pack+".plist";
                    if(!archive.HasOwn(Archive.Resolve(Archive.Dir(sheet),map)) && archive.Has("__stock__/"+map))
                        IndexPlist("__stock__/"+map,sheet);
                }
        }
        internal bool HasClassicImage(string dir,string name) => Locate(dir,name)!=null;
        internal bool HasOwnClassicImage(string dir,string name)
        {
            string found=Locate(dir,name);
            return found!=null && !found.StartsWith("__stock__/",StringComparison.Ordinal);
        }
    }

    internal sealed partial class Mui
    {
        // ModeLayerKeyBase 0x5A7A00 asks the gameplay UI dictionary for hp and hpbar.
        // Parse the actual global MUI (including its defines, includes and texpacks)
        // and copy just those parts and their ancestor containers into this Key document.
        void ImportClassicHealthBar()
        {
            string path=archive.Closest("script_global.mui",Entry);
            if(path==null) return;
            var global=new Mui(archive,path,keys,SourceAspectRatio);
            var aliases=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
                {"hp","_stock_hp_back"},{"hpbar","hp-1"}
            };
            Action<string,HashSet<string>> copy=null;
            copy=(name,seen)=>{
                if(!global.Parts.TryGetValue(name,out var source) || !seen.Add(name)) return;
                if(!aliases.TryGetValue(name,out string alias)) aliases[name]=alias="_stock_hp_parent_"+aliases.Count;
                if(Parts.ContainsKey(alias)) return;
                // These nodes were selected by name from the global UI, so the
                // Key scene draws them even when the source declares them in a template.
                var part=new Part(alias);
                // The original hp node and fill are added directly at 100 and 101 (0x5A7B0F/0x5A7BBC).
                foreach(var property in source.Props) part.Props.Add(property.Key,property.Value);
                if(part.Props.TryGetValue("parent",out var parent) && global.Parts.ContainsKey(parent.Text))
                {
                    copy(parent.Text,seen);
                    if(aliases.TryGetValue(parent.Text,out string parentName))
                        part.Props["parent"]=new Value{Text=parentName,Directory=parent.Directory};
                }
                part.Created=++creationOrder;
                Parts[alias]=part;
            };
            copy("hp",new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            copy("hpbar",new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            if(Parts.TryGetValue("_stock_hp_back",out var hp)) hp.Props["zindex"]=new Value{Text="100"};
            if(Parts.TryGetValue("hp-1",out var hpbar)) hpbar.Props["zindex"]=new Value{Text="101"};
            foreach(string pack in global.Packs) if(!Packs.Contains(pack,StringComparer.OrdinalIgnoreCase)) Packs.Add(pack);
            foreach(var motion in global.Motions) if(!Motions.ContainsKey(motion.Key)) Motions.Add(motion.Key,motion.Value);
        }
    }

    internal sealed partial class Archive
    {
        // 3K uses the separate 0x79327A palette. 4K–10K data starts at 0x793220.
        static readonly string[] ClassicPalette = { "010","0110","01010","010010","0102010","01100110","010121010","0101010101" };
        static string F(double n) => n.ToString("0.########",CultureInfo.InvariantCulture);
        static string Center(double d) => d==0 ? "50%" : "50%"+(d>0?"+":"")+F(d);
        static string Top(double d) => "100%-"+F(d);
        static void Node(StringBuilder b,string name,int z,int anchor,string x,string y,params string[] properties)
        {
            b.AppendLine(name).AppendLine("    zindex="+z).AppendLine("    anchor="+anchor).AppendLine("    pos="+x+","+y);
            foreach(string property in properties) if(!string.IsNullOrEmpty(property)) b.AppendLine("    "+property);
        }
        void FindClassic(SortedDictionary<int,string> modes,double aspect,bool requireKeyAssets)
        {
            var candidates=requireKeyAssets?Names.Where(n=>Regex.IsMatch(Path.GetFileName(n),@"^(?:play-key-0[.]|ui-key-(?:note[0-5]|key[01]|side|line[01]|light)[.-])",RegexOptions.IgnoreCase)):Names;
            var roots=candidates.Where(s=>Regex.IsMatch(Path.GetFileName(s),@"^(?:(?:play-key-0|play1080-0|ui1080-0)\.(?:plist|png)|ui-key-(?:note[0-5]|key[01]|light(?:-\d+)?|side|line[01])\.png|ui-play-(?:score-[0-3]|scorelate|hp[01]|pause)\.png|font-(?:combo|number)-\d+\.png)$",RegexOptions.IgnoreCase))
                           .Select(Dir).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d=>d.Length).ToList();
            if(roots.Count==0 && !requireKeyAssets)
                roots=Names.Where(n=>Regex.IsMatch(Path.GetFileName(n),@"^layout(?:-basic|-h\d+)?\.json$",RegexOptions.IgnoreCase)
                    && Info(n).Keys.Any(k=>k.StartsWith("Key_",StringComparison.Ordinal))).Select(Dir)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d=>d.Length).ToList();
            if(roots.Count==0 && !requireKeyAssets)
                roots=Names.Where(n=>Path.GetFileName(n).Equals("script_global.mui",StringComparison.OrdinalIgnoreCase))
                    .Where(n=>Regex.IsMatch(Text(n),@"(?im)^\s*(?:hp|hpbar)\s*$")).Select(Dir)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d=>d.Length).ToList();
            if(roots.Count==0) return;
            var dir=roots[0];
            if(roots.Count>1 && roots[1].Length==dir.Length) throw new InvalidDataException("包里有多套旧版原生布局，请分开转换。");
            var packs=new StringBuilder();
            foreach(string pack in Images.ClassicPacks)
            {
                string map=Resolve(dir,pack+".plist");
                if(HasOwn(map)) packs.AppendLine("@texpack "+pack);
                else if(HasOwn(Resolve(dir,pack+".png")) && !Has("__stock__/"+pack+".plist"))
                    throw new InvalidDataException("图集 "+pack+".png 沿用 4.x 的帧表。请选择旧版资源库 skin.dll，或将同名 .plist 一并放入皮肤包。");
            }
            var layout=new Dictionary<string,object>();
            int shorter=(int)Math.Min(720,aspect*720);
            foreach(string name in new[]{"layout-basic.json","layout-h"+shorter+".json","layout.json"})
            {
                var file=Closest(name,Resolve(dir,"skin"));
                if(file!=null) foreach(var pair in Info(file)) layout[pair.Key]=pair.Value;
            }
            Func<string,double,double> dim=(key,fallback)=>{
                double n;
                if(!layout.TryGetValue(key,out var raw) || !double.TryParse(Convert.ToString(raw,CultureInfo.InvariantCulture),
                      NumberStyles.Float,CultureInfo.InvariantCulture,out n)) n=fallback;
                return n<0 ? -n*720/1080 : n;
            };
            var probe=Resolve(dir,".keybridge-stock-assets.mui");
            if(Has(probe)) throw new InvalidDataException("包内文件占用了原生资源索引的名称。");
            generated[probe]=packs.ToString();
            try
            {
                var setup=new Mui(this,probe,0,aspect);
                using(var images=new Images(this,setup))
                {
                    var notes=new Picture[3];
                    for(int i=0;i<3;i++) notes[i]=images.File(dir,"ui-key-note"+i+".png");
                    Func<string,bool> has=name=>images.HasClassicImage(dir,name);
                    for(int k=3;k<=10;k++)
                    {
                        if(modes.ContainsKey(k)) continue;
                        string path=Resolve(dir,".keybridge-stock-"+k+".mui");
                        if(Has(path)) throw new InvalidDataException("包内文件占用了生成脚本的名称："+path);
                        var b=new StringBuilder(packs.ToString());
                        double w=dim("Key_Note_W",-96),h=dim("Key_Note_H",-23),judge=dim("Key_Judge_H",-164);
                        if(w<=0 || h<=0) throw new InvalidDataException("旧版 Key 布局内的音符尺寸无效。");
                        ClassicLanes(b,k,w,h,judge,notes,has);
                        string left=Center(-k*w/2),right=Center(k*w/2);
                        Node(b,"_trackbg_upper",0,6,left,F(judge-.5),"type=2","color=#000000","opacity=78","size="+F(k*w)+",100%-"+F(judge-1));
                        Node(b,"_classic_lower",11,6,left,"0","type=2","color=#000000","size="+F(k*w)+","+F(judge));
                        if(has("ui-key-line1.png")) Node(b,"_stock_judgeline",3,6,left,F(judge),
                            "size="+F(k*w)+","+F(dim("Key_Judgebar_H",-40)),"tex=ui-key-line1.png");
                        if(has("ui-key-side.png"))
                        {
                            string size="size="+F(dim("Key_Side_W",-60))+",0";
                            Node(b,"_stock_side_l",16,8,left,"0",size,"tex=ui-key-side.png");
                            Node(b,"_stock_side_r",16,6,right,"0",size,"tex=ui-key-side.png","flip=0");
                        }
                        ClassicHud(b,dir,images,has,dim,Closest("script_global.mui",path)==null);
                        generated[path]=b.ToString();modes[k]=path;
                    }
                }
            }
            finally { generated.Remove(probe); }
        }

        static void ClassicLanes(StringBuilder b,int keys,double w,double h,double judge,Picture[] taps,Func<string,bool> has)
        {
            b.AppendLine("touch").AppendLine("    type=1");
            // Native hit testing extends the two outside columns by half a lane.
            for(int i=0;i<keys;i++)
            {
                double left=(i-keys*.5)*w-(i==0?w*.5:0);
                double hitWidth=w+(i==0||i==keys-1?w*.5:0);
                b.AppendLine("    rect"+(i+1)+"="+Center(left)+",0,"+F(hitWidth)+",100%");
            }
            bool explosion=Enumerable.Range(0,13).All(i=>has("ui-key-light-"+i+".png"));
            for(int lane=0;lane<keys;lane++)
            {
                int color=ClassicPalette[keys-3][lane]-'0', id=lane+1;
                double offset=(lane-(keys-1)*.5)*w;
                string x=Center(offset),left=Center(offset-w/2),y=F(judge);
                var tap=taps[color];
                // 0x5A3F0F computes both scale factors from note0; they are shared by all colors.
                double noteW=w, noteH=h;
                if(tap!=null && taps[0]!=null) { noteW*= (double)tap.Width/taps[0].Width; noteH*= (double)tap.Height/taps[0].Height; }
                string body="ui-key-note"+(color+3)+".png";
                // Native tap and hold head positions are bottom-left.
                Node(b,"note-"+id,10,6,left,F(judge+632.5), "pos2="+left+","+y,
                    "size="+F(noteW)+","+F(noteH),tap==null?null:"tex=ui-key-note"+color+".png",
                    has(body)?"tex2="+body:null,has(body)?"type=3":null,
                    has(body)?"size3="+F(w)+",0":null);
                if(has("ui-key-key0.png")||has("ui-key-key1.png"))
                    Node(b,"key-"+id,15,0,left,y,"size="+F(w)+","+y,has("ui-key-key0.png")?"tex=ui-key-key0.png":null,
                        has("ui-key-key1.png")?"tex2=ui-key-key1.png":null);
                if(has("ui-key-light.png")) Node(b,"press-"+id,4,6,left,y,"size="+F(w)+",0","tex=ui-key-light.png");
                if(explosion)
                {
                    Node(b,"hit-"+id,25,4,x,F(judge+h/2),"size="+F(w*2.5)+",0","blend=1",
                        "frame=ui-key-light/0-12","frame3=ui-key-light/5-12","interval=16");
                    Node(b,"hitl-"+id,25,4,x,F(judge+h/2),"size="+F(w*2.5)+",0","blend=1",
                        "frame=ui-key-light/1-4","interval=33");
                }
                if(has("ui-key-line0.png"))
                {
                    Node(b,"_stock_edge_"+lane+"_0",12,6,Center(offset-w/2-.5),"0","size=9,100%","tex=ui-key-line0.png","flip=0");
                    Node(b,"_stock_edge_"+lane+"_1",12,8,Center(offset+w/2+.5),"0","size=9,100%","tex=ui-key-line0.png");
                }
            }
        }
        static void ClassicHud(StringBuilder b,string dir,Images img,Func<string,bool> has,Func<string,double,double> dim,bool fallbackHP)
        {
            double combo=dim("Key_Combo_H",-60),top=dim("Key_Combo_Top",-120),pad=dim("Padding",-4);
            Action<string,string,int,string,double,double,int> digits=(node,font,anchor,y,height,spacing,last)=>{
                if(Enumerable.Range(0,last+1).All(i=>has(font+"-"+i+".png")))
                    Node(b,node,30,anchor,"50%",y,"fsize="+F(height),"pos2="+F(spacing)+",0","frame="+font+"/0-"+last);
            };
            digits("score-combo","font-combo",4,Top(top+combo/2),combo,.75,9);
            digits("score-acc","font-number",1,Top(top+combo+pad*1.5),combo/2,.6,11);
            digits("score-score","font-number",1,Top(dim("Play_Button_H",-64)*.5+2*pad),combo/1.5,.6,9);
            if(Enumerable.Range(0,4).All(i=>has("ui-play-score-"+i+".png")))
            {
                var best=img.File(dir,"ui-play-score-0.png");
                double w=dim("Key_JudgeIcon_W",-256),y=dim("Key_JudgeIcon_Y",-285),scale=w/best.Width;
                Node(b,"judge-1",30,7,"50%",F(y),"type=1","size="+F(w)+",0","frame=ui-play-score/0-3");
                if(img.HasOwnClassicImage(dir,"ui-play-scorelate.png"))
                {
                    var arrow=img.File(dir,"ui-play-scorelate.png");
                    string size="size="+F(arrow.Width*scale*.8)+","+F(arrow.Height*scale);
                    Node(b,"hit-fast",30,7,"50%",F(y+best.Height*scale),size,"tex=ui-play-scorelate.png");
                    Node(b,"hit-slow",30,1,"50%",F(y),size,"tex=ui-play-scorelate.png","flip=1");
                }
            }
            if(has("ui-play-pause.png")) Node(b,"pause",51,0,"0",Top(dim("Pause_Y",-10)),
                "size=0,"+F(dim("Pause_H",-100)),"tex=ui-play-pause.png");
            if(!fallbackHP) return;
            if(has("ui-play-hp0.png")) Node(b,"_stock_hp_back",50,2,"100%",Top(10.0*720/1080),
                "size=0,36","tex=ui-play-hp0.png");
            if(has("ui-play-hp1.png")) Node(b,"hp-1",51,5,"100%-12",Top(37.0*720/1080),
                "type=0","type2=1","size="+F(469.0*720/1080)+","+F(28.0*720/1080),"tex=ui-play-hp1.png");
        }
    }
}
