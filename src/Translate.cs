using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed class Translate
    {
        readonly Mui doc;
        readonly Images assets;
        readonly Skin skin;
        readonly int keys;
        double pitch, judgmentY;
        KeyProjection projection;
        readonly HashSet<int> customPaths=new HashSet<int>();
        readonly HashSet<int> down = new HashSet<int>(), hits = new HashSet<int>();
        readonly HashSet<Part> animatedTints=new HashSet<Part>();
        public Translate(Mui doc, Images assets, Skin skin)
        { this.doc=doc; this.assets=assets; this.skin=skin; keys=skin.Keys; }
        static double Limit(double x,double a,double b) => Math.Max(a,Math.Min(b,x));
        static double Median(List<double> values,double fallback)
        {
            if(values.Count==0) return fallback;
            values.Sort(); int n=values.Count; return (values[(n-1)/2]+values[n/2])*.5;
        }
        public void Run()
        {
            foreach(var part in doc.Parts.Values)
                if(part.Props.ContainsKey("color") && !Motion.IsDedicatedKey(doc,part) &&
                    Motion.AnimatesTint(part,doc)) animatedTints.Add(part);
            doc.NaturalExtent=(p,horizontal)=>{
                var pic=assets.Texture(p,"tex");
                if(pic==null && p.Props.ContainsKey("frame")) pic=assets.Frames(p,"frame",true)?.Items.FirstOrDefault();
                return pic==null?0:(horizontal?pic.LogicalWidth:pic.LogicalHeight);
            };
            MeasureTrack();
            for(int lane=1;lane<=keys;lane++)
                if(doc.Parts.TryGetValue("note-"+lane,out var n)) Note(n,lane);
            Judge();
            foreach(var part in doc.Parts.Values.OrderBy(p=>p.Created))
            {
                if(part.Name.StartsWith("note-")||part.Name.StartsWith("judge-")) continue;
                var indexed=Regex.Match(part.Name,@"^(key|hit|hitl|press)-(\d+)$");
                if(indexed.Success)
                {
                    int lane=int.Parse(indexed.Groups[2].Value);
                    if(lane<1||lane>keys) continue;
                    switch(indexed.Groups[1].Value)
                    {
                        case "key": Key(part,lane); break;
                        case "press":
                            if(Effect(part,lane,"frame","tex",7,1) && part.Props.ContainsKey("frame") && part.Props.ContainsKey("frame2"))
                                Effect(part,lane,"frame2","",7,3);
                            break;
                        case "hit": Hit(part,lane); break;
                        case "hitl": Effect(part,lane,"frame","tex",15,2); break;
                    }
                }
                else if(part.Name=="hit-fast" || part.Name=="hit-slow")
                    TimingIndicator(part);
                else if(part.Name.StartsWith("score-") && part.Name!="score-hp") Score(part);
                else if(part.Name=="touch") Touch(part);
                else if(part.Name=="hp-1"||part.Name=="hp-2"||part.Name=="score-hp"||part.Name=="progress") Gauge(part);
                else if(part.Name=="bar") MeasureBar(part);
                else if(part.Name=="musicbar") MusicBar(part);
                else if(part.Name=="bga") doc.Warn("本机 Malody V 的 BMS 解析器保留分层背景事件，但 Key 场景未提供旧版 bga 布局入口。此元件的位置和样式无法迁移。");
                else if(part.DefaultDecoration || part.Name=="pause" || part.Name=="skip") Other(part);
            }
            ApplyDrawOrder();
            if(skin.BarLayout!=null && !doc.IsClassic && doc.Parts.TryGetValue("bar",out var bar))
            {
                int z=(int)doc.Number(bar,"zindex",10);
                skin.BarBandOrder=z>10?10:-10;
                // The bar and note containers are created in this order at z=10.
                // The bar container is then assigned its authored z at 0x5AAEA3.
                foreach(var m in skin.Modules.Where(m=>m.Source!=null && m.Usage!=Usage.Bar &&
                    m.Z>=1 && m.Z<=98 && m.Z>=Math.Min(10,z) && m.Z<Math.Max(10,z))
                    .OrderBy(m=>m.Z).ThenBy(m=>m.PaintRank))
                    skin.BarBand.Add(Motion.LuaText(m.Name));
            }
            LinkParents();
            foreach(var m in skin.Modules.Where(m=>m.Source!=null && !m.Source.Name.StartsWith("judge-",StringComparison.Ordinal) &&
                (m.Kind==Kind.Number ||
                animatedTints.Contains(m.Source) && (m.Kind==Kind.Image || m.Kind==Kind.Frames ||
                    m.Kind==Kind.Fill || m.Kind==Kind.Color))))
            {
                int rgb=LegacyColor(m.Source);
                if(rgb!=0xffffff) skin.ModuleColors.Add("{"+Motion.LuaText(m.Name)+","+(rgb>>16)+","+((rgb>>8)&255)+","+(rgb&255)+"}");
            }
            Motion.Attach(doc,skin);
            foreach(var m in skin.Modules.Where(m=>m.RuntimeProjection))
            {
                skin.ProjectedModules.Add(Motion.LuaText(m.Name));
                // The combo can pulse independently from the number itself.
                if(m.Kind==Kind.Number && m.Source!=null && scoreVars.TryGetValue(m.Source.Name,out var key)
                    && key!="combo" && doc.DrawParent(m.Source)==null && !Motion.NeedsLiveProjection(m.Source,doc))
                    skin.FixedPlaneRows.Add("["+Motion.LuaText(m.Name)+"]=true");
            }
            skin.LegacyAngle=doc.Angle;
            skin.Disabled.Add(9); // DefaultSkinModule.FastSlow
            // ModeLayerKeyUIS leaves undeclared effect slots empty. The classic
            // fallback can still use V's stock visuals if no source art exists.
            if(!doc.IsClassic || down.Count==keys) skin.Disabled.Add(13);
            if(!doc.IsClassic || hits.Count==keys) skin.Disabled.Add(12);
            if(skin.Modules.Any(m=>!m.ScreenBlend && m.Source!=null && (int)doc.Number(m.Source,"blend",0)==2))
                doc.Warn("部分元件的旧版滤色只能沿用该元件在 V 中的混合方式。");
            var texts=skin.Modules.Where(m=>m.Kind==Kind.Text && m.Source!=null).Select(m=>m.Source.Get("text")).ToList();
            // ChartMeta is one V module containing both song and difficulty.
            // A 4.x skin can replace just one of those fields with authored text.
            if(texts.Any(t=>t.Contains("{title}") || t.Contains("{version}"))) skin.Disabled.Add(14);
            if(skin.Modules.Count==0) throw new InvalidDataException("脚本内没有能转换的 Key 素材或元件。");
        }
        void MeasureTrack()
        {
            var pitches=new List<double>(); var positions=new List<double>(); var centers=new List<double>();
            int previousLane=0; double previousX=0;
            for(int lane=1;lane<=keys;lane++)
            {
                if(!doc.Parts.TryGetValue("note-"+lane,out var note)) continue;
                Part p=note; string pos="pos2";
                if(!p.Props.ContainsKey(pos))
                { if(!doc.Parts.TryGetValue("key-"+lane,out p)) continue; pos="pos"; }
                double x=doc.Coord(p,pos,true),y=doc.Coord(p,pos,false);
                if(previousLane>0 && x>previousX+1) pitches.Add((x-previousX)/(lane-previousLane));
                previousX=x; previousLane=lane; positions.Add(y); centers.Add(x);
            }
            pitch=Median(pitches,Math.Min(110,110*4.0/keys));
            judgmentY=Median(positions,55);
            if(skin.PreferNative || !doc.ThreeD && !doc.IsClassic)
            {
                skin.NativeNotes=CanUseNativeNotes();
                if(skin.NativeNotes || skin.PreferNative || skin.TrackEdit)
                    doc.Warn(skin.NativeNotes
                    ?"使用 V 原生音符，按轨宽与倾角拟合，尺寸和滚动距离可能与旧版不同。"
                    :"布局未满足原生音符条件，已沿用默认绘制。");
            }
            skin.CustomLanePaths=BuildLanePaths();
            projection=KeyProjection.Solve(doc,keys,pitch,judgmentY,skin.Compensation,skin.CustomLanePaths!=null);
            skin.Scale=projection.Scale; skin.JudgePos=projection.JudgeOffset(judgmentY);
            skin.SourceThreeD=doc.ThreeD;
            skin.ThreeD=doc.ThreeD && doc.Angle>=0 && doc.Angle<60;
            skin.Angle=doc.ThreeD?projection.Angle:45;
            if(doc.ThreeD && skin.CustomLanePaths==null && !skin.NativeNotes)
                doc.Warn("轨道端点或普通音符素材不完整，3D 音符按 V 的厚度补偿 "+Math.Round(skin.Compensation*100)+"% 拟合。");
            if(skin.CustomLanePaths==null && positions.Count>1 && positions.Max()-positions.Min()>Mui.Height*.01)
                doc.Warn("轨道的判定终点高度不同，当前布局不能完整还原。");
            if(!skin.NativeNotes && skin.CustomLanePaths==null && centers.Count>1 && Math.Abs((centers.First()+centers.Last())*.5-Mui.Width/2)>pitch*.25)
                doc.Warn("源轨道偏离屏幕中心，落键轨道按 V 的居中布局排列。");
        }
        // V has one judgment line and one centered, equally spaced set
        // of lanes. Validate both ends, including each texture's pivot.
        // Never replace a radial, split, reversed or offset chart layout.
        bool CanUseNativeNotes()
        {
            if(keys<2 || doc.ThreeD && (doc.Angle<0 || doc.Angle>=60)) return false;
            var x=new double[keys];var far=new double[keys];
            double y=0,fy=0;
            for(int i=0;i<keys;i++)
            {
                if(!doc.Parts.TryGetValue("note-"+(i+1),out var p) ||
                    !p.Props.ContainsKey("pos") || !p.Props.ContainsKey("pos2")) return false;
                var tap=assets.Texture(p,"tex");
                if(tap==null) return false;
                var size=NoteCapSize(p,tap);
                if(size[0]<=0 || size[1]<=0 || size[2]<=0 || size[3]<=0) return false;
                int kind=(int)doc.Number(p,"type",1);
                if(assets.Texture(p,"tex2")!=null)
                {
                    if(kind!=2 && kind!=3) return false;
                    if(kind==2 && (p.Props.ContainsKey("part") || (int)doc.Number(p,"type2",0)==2)) return false;
                    if(kind==3 && (doc.ThreeD || !doc.IsClassic && doc.Coord(p,"size3",true)!=0)) return false;
                }
                if(!doc.ThreeD && (Math.Abs(size[0]-size[2])*Mui.Width>2 ||
                    Math.Abs(size[1]-size[3])*Mui.Height>2)) return false;
                x[i]=doc.Coord(p,"pos2",true)+size[4]*size[0]*Mui.Width;
                far[i]=doc.Coord(p,"pos",true)+size[4]*size[2]*Mui.Width;
                double start=doc.Coord(p,"pos2",false)+size[5]*size[1]*Mui.Height;
                double end=doc.Coord(p,"pos",false)+size[5]*size[3]*Mui.Height;
                if(i==0) { y=start;fy=end; }
                if(Math.Abs(start-y)>2 || Math.Abs(end-fy)>2 || end<=start ||
                    doc.ThreeD && (Math.Abs(size[4])>.0001 || Math.Abs(size[5])>.0001)) return false;
            }
            double nearPitch=(x[keys-1]-x[0])/(keys-1),farPitch=(far[keys-1]-far[0])/(keys-1);
            if(nearPitch<=0 || farPitch<=0 || farPitch>nearPitch+2 || !doc.ThreeD && Math.Abs(farPitch-nearPitch)>2) return false;
            if(!doc.ThreeD && (nearPitch*keys<112 || nearPitch*keys>1344)) return false;
            double center=skin.TrackEdit && !doc.ThreeD ? (x[0]+x[keys-1])*.5 : Mui.Width/2;
            for(int i=0;i<keys;i++)
            {
                double lane=i-(keys-1)*.5;
                if(Math.Abs(x[i]-center-lane*nearPitch)>3 ||
                    Math.Abs(far[i]-center-lane*farPitch)>3) return false;
            }
            pitch=nearPitch;
            judgmentY=y;
            return true;
        }
        string BuildLanePaths()
        {
            if(skin.NativeNotes || doc.IsClassic && doc.ThreeD) return null;
            var paths=new List<string>();bool irregular=false;
            for(int lane=1;lane<=keys;lane++)
            {
                if(!doc.Parts.TryGetValue("note-"+lane,out var p)||!p.Props.ContainsKey("pos")||!p.Props.ContainsKey("pos2"))
                { paths.Add("false");continue; }
                double x=doc.Coord(p,"pos2",true),y=doc.Coord(p,"pos2",false);
                double farX=doc.Coord(p,"pos",true),farY=doc.Coord(p,"pos",false);
                double regular=Mui.Width/2+(lane-(keys+1)*.5)*pitch;
                irregular|=Math.Abs(x-farX)>2 || Math.Abs(regular-x)>3 || Math.Abs(y-judgmentY)>2 || farY<y;
                int type=(int)doc.Number(p,"type",1);
                var tap=assets.Texture(p,"tex");
                var body=assets.Texture(p,"tex2");
                bool single=type!=2 && type!=3;
                var head=body!=null?(single?body:assets.Texture(p,"tex5")??tap):null;
                var tail=single||head==null?head:assets.Texture(p,"tex3")??head;
                var pic=tap??head;
                if(pic==null) { paths.Add("false");continue; }
                var tapSize=NoteCapSize(p,pic);
                var headSize=head==null?tapSize:NoteCapSize(p,head);
                var tailSize=head==null?tapSize:NoteCapSize(p,tail);
                if(doc.IsClassic && head!=null)
                {
                    // The tail of HitSpriteKeyHold is top-left anchored.
                    tailSize=(double[])tailSize.Clone();
                    tailSize[5]=-.5;
                }
                if(body!=null && head!=null)
                    skin.ShortHolds.Add(lane,tap,head,tail,tapSize,headSize,tailSize,single);
                bool separateCaps=!tapSize.SequenceEqual(headSize)||!tapSize.SequenceEqual(tailSize);
                // V can leave a pooled tail's SpriteRenderer.size at its prefab
                // width even on a straight lane. Use both authored cap rectangles
                // for stretched holds too, independently of the native sprite.
                irregular|=body!=null || separateCaps
                    || !p.Props.ContainsKey("size") || doc.Coord(p,"size",true)<=0 || doc.Coord(p,"size",false)<=0
                    || Math.Abs(tapSize[0]-tapSize[2])*Mui.Width>2
                    || Math.Abs(tapSize[1]-tapSize[3])*Mui.Height>2;
                var points=new[]{x/Mui.Width,y/Mui.Height,farX/Mui.Width,farY/Mui.Height};
                string values=string.Join(",",points.Concat(tapSize).Select(Num));
                if(separateCaps)
                    values+=",{"+string.Join(",",headSize.Select(Num))+"},{"+string.Join(",",tailSize.Select(Num))+"}";
                if (doc.SplitTailLanes.Contains(lane) && !doc.ThreeD && type==2 && x==farX)
                    values+=",capJoin=true";
                paths.Add("{"+values+"}");
                customPaths.Add(lane);
            }
            if(customPaths.Count==0 || !irregular && !doc.ThreeD)
            {
                customPaths.Clear();
                return null;
            }
            if(!doc.ThreeD) doc.Warn("已按各轨道的起点、终点及两端尺寸绘制音符；滚动速度与按键判定由 V 控制。");
            return string.Join(",",paths);
        }
        double[] NoteCapSize(Part p,Picture picture)
        {
            double farW=doc.Coord(p,"size",true)/Mui.Width;
            double farH=doc.Coord(p,"size",false)/Mui.Height;
            double nearW=doc.Coord(p,"size2",true)/Mui.Width;
            double nearH=doc.Coord(p,"size2",false)/Mui.Height;
            // 0x4F1120 and 0x4F16A6 gate interpolation on a positive size2 width.
            // Constant-size sprites retain the per-texture scale from 0x5084E3.
            if(nearW<=0 || farW==nearW && farH==nearH)
            {
                double naturalW=picture.Width/doc.SourceWidth,naturalH=picture.Height/Mui.Height;
                if(farW<=0 && farH<=0) { farW=naturalW;farH=naturalH; }
                else if(farW<=0) farW=farH*naturalW/naturalH;
                else if(farH<=0) farH=farW*naturalH/naturalW;
                nearW=farW;nearH=farH;
            }
            int anchor=p.Props.ContainsKey("anchor")?doc.GridAnchor(p):4;
            double ax=(anchor%3)*.5,ay=1-(anchor/3)*.5;
            if(Mui.PixelAnchor(p,out var px,out var py))
            { ax=px/(double)picture.Width;ay=py/(double)picture.Height; }
            return new[]{nearW,nearH,farW,farH,.5-ax,.5-ay};
        }
        Module Make(Part part,Kind kind,string suffix="")
        {
            Part root=doc.DrawRoot(part);
            int z=(int)doc.Number(root,"zindex",0);
            double rotation=0;
            for(var node=part;node!=null;node=doc.DrawParent(node)) rotation-=doc.Number(node,"rotate",0);
            // On the track root, 4.3.7 creates the bar container before the
            // note container at z=10. Authored roots at z=10 arrive later.
            return new Module {
                Name=part.Name+suffix, Source=part, Kind=kind, Layer=z<10?Layer.Background:Layer.Foreground,
                X=doc.Coord(part,"pos",true)/Mui.Width*100, Y=doc.Coord(part,"pos",false)/Mui.Height*100,
                Z=z, Pivot=doc.GridAnchor(part),
                Alpha=(int)Limit(doc.Number(part,"opacity",100),0,100), Rotate=(int)rotation,
                RuntimeProjection=OnPlane(part) && (kind==Kind.Judgment || kind==Kind.Number || kind==Kind.Text ||
                    kind==Kind.Fill || kind==Kind.Video || Motion.NeedsLiveProjection(part,doc))
            };
        }
        bool OnPlane(Part part)
        {
            if(!doc.ThreeD) return false;
            int z=(int)doc.Number(doc.DrawRoot(part),"zindex",0);
            return z>=1 && z<=98;
        }
        void ApplyDrawOrder()
        {
            // Cocos visits negative-z children, the node, then its remaining
            // children. The entire subtree occupies the root's position among siblings.
            var parts=doc.Parts.Values.OrderBy(p=>p.Created).ToList();
            var children=parts.ToLookup(p=>doc.DrawParent(p));
            var ranks=new Dictionary<Part,int>();
            var pending=new Stack<KeyValuePair<Part,bool>>();
            Action<Part,bool> push=(node,emit)=>pending.Push(new KeyValuePair<Part,bool>(node,emit));
            var roots=children[null].OrderBy(p=>doc.IsClassic?0:CreationPhase(p))
                .ThenBy(p=>doc.IsClassic||p.DefaultDecoration?p.Created:LaneNumber(p));
            foreach(var root in roots.Reverse()) push(root,false);
            while(pending.Count>0)
            {
                var entry=pending.Pop();var part=entry.Key;
                if(entry.Value) { ranks[part]=ranks.Count+1;continue; }
                var sorted=children[part].OrderBy(p=>doc.Number(p,"zindex",0)).ToList();
                for(int i=sorted.Count-1;i>=0;i--) if(doc.Number(sorted[i],"zindex",0)>=0) push(sorted[i],false);
                push(part,true);
                for(int i=sorted.Count-1;i>=0;i--) if(doc.Number(sorted[i],"zindex",0)<0) push(sorted[i],false);
            }
            foreach(var m in skin.Modules)
                if(m.Source!=null && ranks.TryGetValue(m.Source,out var rank)) m.PaintRank=rank;
        }
        // ModeLayerKeyUIS constructs named widgets in separate loops before
        // instantiating __def_group. Within each loop it visits ascending lanes.
        static int CreationPhase(Part p)
        {
            if(p.DefaultDecoration) return 17;
            string n=p.Name;
            if(n.StartsWith("press-")) return 0;
            if(n.StartsWith("key-")) return 1;
            if(n=="hit-fast") return 9;
            if(n=="hit-slow") return 10;
            if(n.StartsWith("hit-")||n.StartsWith("hitl-")) return 2;
            if(n.StartsWith("judge-")) return 3;
            switch(n)
            {
                case "score-acc": return 4;
                case "score-combo": return 5;
                case "score-maxcombo": return 6;
                case "score-score": return 7;
                case "score-hp": return 11;
                case "hp-1": return 12;
                case "hp-2": return 13;
                case "musicbar": return 14;
                case "pause": return 15;
                case "progress": return 19;
                default: return 16;
            }
        }
        static int LaneNumber(Part p)
        {
            int i=p.Name.LastIndexOf('-');
            return i>=0 && int.TryParse(p.Name.Substring(i+1),out var n)?n:p.Created;
        }
        void LinkParents()
        {
            var parents=skin.Modules.Where(m=>m.Source!=null && m.Name==m.Source.Name).ToDictionary(m=>m.Source);
            var active=new HashSet<Part>();
            foreach(var mod in skin.Modules.Where(m=>m.Source!=null).OrderBy(m=>m.Source.Created))
            {
                var parent=doc.DrawParent(mod.Source);
                if(parent==null || !parents.TryGetValue(parent,out var source)) continue;
                bool animated=active.Contains(parent) || new[]{"motion","hover","leave","press","release","skew","show","opacity"}
                    .Any(k=>parent.Props.ContainsKey(k));
                if(!animated) continue;
                if(OnPlane(parent) && !source.RuntimeProjection)
                {
                    if(parent.Props.ContainsKey("motion") || parent.Props.ContainsKey("skew"))
                        doc.Warn(parent.Name+" 的子元件使用初始投影，动态透视可能与 4.x 不同。");
                    continue;
                }
                active.Add(mod.Source);
                // The generic StateAnimator uses the Node default (cascade off).
                bool cascade=!Motion.IsLoopingDecoration(doc,parent,source);
                skin.ParentLinks.Add("{"+Motion.LuaText(mod.Name)+","+Motion.LuaText(source.Name)+","+
                    Num((mod.X-source.X)/100)+","+Num((mod.Y-source.Y)/100)+","+
                    Num(source.Rotate)+","+Num(mod.Rotate-source.Rotate)+","+
                    (cascade?"true":"false")+","+(Motion.InitialVisibility(doc,parent,source)?"true":"false")+"}");
            }
        }
        // Snapshot the first frame using the same anchor, source trim, tint and
        // projection as export. Never rasterise an entire animation for the editor.
        internal Visual PreviewSprite(Part p, LegacyCamera camera, out Module placement)
        {
            placement = Make(p, Kind.Image);
            var v = GetVisual(p, "frame", "tex");
            if (v == null) return null;
            v.Series = null;
            v.Count = 1;
            placement.RuntimeProjection = false;
            TransformSprite(p, v, placement, camera);
            return v;
        }
        void TransformSprite(Part p,Visual v,Module m,LegacyCamera previewCamera=null)
        {
            m.ScreenBlend=v.Blend==2;
            ColorVisual(p,v);
            if(v.Picture!=null && v.W>0 && v.H>0)
                m.LegacyScaleRatio=(v.W/v.H)*(doc.SourceWidth/Mui.Height)*
                    v.Picture.LogicalHeight/v.Picture.LogicalWidth;
            bool skew=Motion.TryInitialSkew(doc,p,m.LegacyScaleRatio,out var ax,out var ay);
            bool bakePlane=OnPlane(p) && !m.RuntimeProjection;
            bool animateSkew=previewCamera==null && Motion.NeedsLiveSkew(p,doc);
            bool live=m.RuntimeProjection || animateSkew;
            bool applyBeforeDraw=skew && (bakePlane || !live);
            PlaceSprite(p,v,m,applyBeforeDraw?ax:0,applyBeforeDraw?ay:0,animateSkew && !bakePlane);
            if(bakePlane) assets.ProjectVisual(v,m,previewCamera ?? projection.Camera,applyBeforeDraw?ax:0,applyBeforeDraw?ay:0,doc.SourceWidth);
            else if(live) {
                m.RuntimeSkew=true;
                if(skew && animateSkew) { m.InitialShearX=ax;m.InitialShearY=ay; }
            }
            else if(skew) assets.ApplySkew(v,m,ax,ay);
        }
        void PlaceSprite(Part p,Visual v,Module m,double skewX=0,double skewY=0,bool live=false)
        {
            var pic=v.Picture;
            if(pic==null) return;
            // A sprite's original dimensions set its scale and anchor even when
            // part of the atlas rect sticks out of that logical rectangle.
            var bounds=pic.RenderBounds;
            double left=bounds.X, bottom=pic.LogicalHeight-bounds.Bottom;
            if(v.FlipX) left=pic.LogicalWidth-bounds.Right;
            if(v.FlipY) bottom=bounds.Y;
            double ax=(m.Pivot%3)*.5,ay=1-(m.Pivot/3)*.5;
            double x=left+ax*(bounds.Width-pic.LogicalWidth);
            double y=bottom+ay*(bounds.Height-pic.LogicalHeight);
            if(Mui.PixelAnchor(p,out var px,out var py))
            {
                x=left-px;
                y=bottom-py;
                m.Pivot=6;
            }
            double dx=x*v.W*doc.SourceWidth/(100*pic.LogicalWidth);
            double dy=y*v.H*Mui.Height/(100*pic.LogicalHeight);
            if(live)
            {
                // The original node stays at its logical pivot. Its image is
                // moved in the local frame, before animated shear and rotation.
                m.ShearOffsetX=x/bounds.Width;
                m.ShearOffsetY=y/bounds.Height;
            }
            else m.TranslatePixels(dx+Math.Tan(skewX*Math.PI/180)*dy,
                dy+Math.Tan(skewY*Math.PI/180)*dx,doc.SourceWidth);
            v.W*=bounds.Width/pic.LogicalWidth;
            v.H*=bounds.Height/pic.LogicalHeight;
        }
        void ColorVisual(Part p,Visual v)
        {
            // A tint animation replaces the current color. These modules retain
            // neutral source pixels and receive the original tint before motion starts.
            if(!animatedTints.Contains(p)) assets.TintVisual(v,LegacyColor(p));
        }
        void Size(Visual v,Part p,string key="size")
        {
            if(v.Picture==null) return;
            double w=doc.Coord(p,key,true),h=doc.Coord(p,key,false);
            // Coord normalizes X to 1280 units; bitmap aspect ratios refer to
            // physical source pixels, which share the 720-high Y coordinate.
            double nx=Mui.Width/doc.SourceWidth;
            if(w==0 && h==0) { w=v.Picture.LogicalWidth*nx; h=v.Picture.LogicalHeight; }
            else if(w==0) w=Math.Abs(h)*v.Picture.LogicalWidth/v.Picture.LogicalHeight*nx;
            else if(h==0) h=Math.Abs(w)*v.Picture.LogicalHeight/v.Picture.LogicalWidth/nx;
            int flip=(int)doc.Number(p,"flip",-1);
            v.FlipX=(flip==0||flip==2)^(w<0); v.FlipY=(flip==1||flip==2)^(h<0);
            v.W=Math.Abs(w)/Mui.Width*100; v.H=Math.Abs(h)/Mui.Height*100;
            v.Blend=(int)doc.Number(p,"blend",0);
        }
        Visual GetVisual(Part p,string frame,string tex,bool requireFrames=false)
        {
            var seq=assets.Frames(p,frame,true);
            Visual v;
            if(seq!=null)
            {
                int interval=LegacyFrameInterval(p);
                double rate=interval==0?0:1000.0/interval;
                v=new Visual {Series=seq,Picture=seq.Items[0],Count=seq.Items.Count,Start=seq.Start,
                    Repeat=seq.Playback==FramePlayback.Loop,ExactFps=rate,
                    Fps=interval==0?0:(int)Limit(Math.Round(rate),1,1000)};
            }
            else
            {
                if(requireFrames) return null;
                var single=assets.Texture(p,tex);
                if(single==null) return null;
                v=new Visual {Picture=single};
            }
            if(doc.IsClassic && seq!=null && (p.Name.StartsWith("hit-") || p.Name.StartsWith("hitl-")))
                v.ExactFps=v.Fps=p.Name.StartsWith("hitl-")?30:60; // native animation state at 0x4DB374/0x4DB42E
            Size(v,p); return v;
        }
        void RecordFrameRate(Module m,Visual v)
        {
            if(m.Kind==Kind.Frames && v.Count>1 && v.Fps!=v.ExactFps)
                skin.FrameRates.Add("{"+Motion.LuaText(m.Name)+","+Num(v.ExactFps)+"}");
        }
        void Note(Part p,int lane)
        {
            int rgb=LegacyColor(p);
            Func<string,Picture> texture=name=>assets.Tint(assets.Texture(p,name),rgb);
            var tap=texture("tex");
            if(tap==null && p.Props.ContainsKey("tex")) doc.Warn(p.Name+" 的普通音符图缺失，沿用 V 的普通音符。");
            var body=assets.Texture(p,"tex2"); var tail=texture("tex3");
            var head=texture("tex5")??tap;
            var chord=texture("tex4");
            int kind=(int)doc.Number(p,"type",1);
            bool singleBody=kind!=2 && kind!=3;
            // The tile generator never receives the common style call. Tap,
            // cap sprites, stretched bodies and Scale3 children do receive it.
            if(kind!=3) body=assets.Tint(body,rgb);
            if(!doc.IsClassic && (tap!=null || body!=null && (singleBody || head!=null)))
            {
                int flags=(int)doc.Number(p,"toggle",0)&3;
                skin.NoteBehavior.Add("["+lane+"]={flags="+flags+",tap="+(tap!=null?"true":"false")+
                    ",hold="+(body!=null && (singleBody || head!=null)?"true":"false")+",single="+(singleBody?"true":"false")+"}");
            }
            double w=doc.Coord(p,"size2",true,doc.Coord(p,"size",true,pitch));
            double h=doc.Coord(p,"size2",false,doc.Coord(p,"size",false,0));
            double farW=doc.Coord(p,"size",true,w), farH=doc.Coord(p,"size",false,h);
            double nearY=doc.Coord(p,"pos2",false,judgmentY),farY=doc.Coord(p,"pos",false,Mui.Height);
            // A Key V2 note always fills its own lane. Its height field is a multiplier
            // (accepted by PlayNoteKeySkin only in [0.5,3]), not a percentage of the screen.
            Func<Picture,Tuple<Picture,double>> fit=pic=>{
                if(customPaths.Contains(lane)) return Tuple.Create(pic,1d);
                if(skin.NativeNotes)
                {
                    var size=NoteCapSize(p,pic);
                    double desired=projection.FitSize(nearY,farY,size[1]*Mui.Height,size[3]*Mui.Height,.5,judgmentY,true);
                    double fittedHeight=Limit(desired,.5,3);
                    double width=projection.FitSize(nearY,farY,size[0]*Mui.Width,size[2]*Mui.Width,0,judgmentY,false);
                    return Tuple.Create(assets.FitNote(pic,Limit(width,.05,1),Limit(desired/fittedHeight,.08,1)),fittedHeight);
                }
                double height=h>0?h:(w>0?w:pitch)*pic.Height/pic.Width*(doc.SourceWidth/Mui.Width);
                double endHeight=farH>0?farH:(farW>0?farW:pitch)*pic.Height/pic.Width*(doc.SourceWidth/Mui.Width);
                double anchor=1-(doc.GridAnchor(p)/3)*.5;
                if(Mui.PixelAnchor(p,out var px,out var py)) anchor=py/(double)pic.Height;
                double factor=projection.FitSize(nearY,farY,height,endHeight,anchor,judgmentY,true);
                double engineFactor=Limit(factor,.5,3);
                double widthRatio=w>0?Limit(projection.FitSize(nearY,farY,w,farW>0?farW:w,anchor,judgmentY,false),.05,1):1;
                double inkHeight=Limit(factor/engineFactor,.08,1);
                var fitted=assets.FitNote(pic,widthRatio,inkHeight);
                return Tuple.Create(fitted,engineFactor);
            };
            Func<Picture,Pb> image=pic=>{var result=fit(pic);return new Pb().Image(1,result.Item1).Real(7,result.Item2);};
            Action<Kind,Pb[]> add=(type,slots)=>{
                var list=new Pb(); foreach(var slot in slots) list.Msg(1,slot);
                skin.Modules.Add(new Module { Usage=Usage.Note,Kind=type,Name=(type==Kind.Tap?"tap ":"hold ")+lane,
                    Lane=lane,Layer=Layer.Foreground,Slot=11,Content=list });
            };
            if(tap!=null) add(Kind.Tap,new[]{image(tap),new Pb()});
            if(body!=null && (head!=null || singleBody))
            {
                // Detect & strip pre-existing 4.x top-transparent LN-cut band so V applies exact pixel Lua cut without stacking
                bool transparentTail=tail==null || OsuSkin.IsAllTransparentBytes(tail.Bytes);
                if(!singleBody && kind==2 && !p.Props.ContainsKey("part") && (doc.DeclaredLnCutPx>0.5 || transparentTail))
                {
                    var stripped=assets.StripTopTransparent(body,out double topFrac);
                    if(doc.DeclaredLnCutPx>0.5 || (topFrac>=0.04 && topFrac<0.75))
                    {
                        body=stripped;
                        if(skin.DetectedSourceLnCut<=0)
                            skin.DetectedSourceLnCut=doc.DeclaredLnCutPx>0.5?doc.DeclaredLnCutPx:Math.Round(topFrac*240.0);
                    }
                }
                if(!singleBody && kind==3)
                {
                    double bodyWidth=w>0?w:pitch;
                    if(customPaths.Contains(lane) && doc.IsClassic)
                    {
                        // Native Key tiles between the cap centers, but uses
                        // the full lane width, even when cap textures vary.
                        double laneWidth=doc.Coord(p,"size3",true,w)*doc.SourceWidth/Mui.Width;
                        skin.LegacyHoldBodies.Add("["+lane+"]={4,"+Num(laneWidth)+","+body.Width+","+
                            body.Height+","+body.Height+"}");
                    }
                    else if(customPaths.Contains(lane))
                    {
                        double unit=doc.SourceWidth/Mui.Width;
                        // The original tile advance is adjusted by size3.x,
                        // then scaled by the configured body width.
                        double step=body.Height-doc.Coord(p,"size3",true)*unit;
                        if(step>0) skin.LegacyHoldBodies.Add("["+lane+"]={3,"+Num(bodyWidth*unit)+","+
                            body.Width+","+body.Height+","+Num(step)+"}");
                        else doc.Warn(p.Name+" 的 size3 使长条贴图无法继续平铺，保留 V 的拉伸面身。");
                    }
                    else
                    {
                        double ratio=projection.FitSize(nearY,farY,bodyWidth,farW>0?farW:bodyWidth,0,judgmentY,false);
                        body=assets.FitNote(body,Limit(ratio,.05,1),1);
                        body=assets.TileForLane(body,KeyProjection.NativeLaneWidth(keys));
                        skin.TiledLanes.Add(lane);
                    }
                }
                var clear=new Pb().Image(1,assets.TransparentHud());
                if(singleBody || (kind==2 && p.Props.ContainsKey("part")))
                {
                    // The Key factory selects vertical Scale3Sprite for both
                    // branches. No part means the explicit interval 0..1.
                    double first=0,last=1;
                    if(p.Props.ContainsKey("part"))
                    {
                        var pair=p.Get("part").Split(',');
                        Func<string,double> number=s=>{
                            var match=Regex.Match(s.Trim(),@"^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?");
                            return match.Success&&double.TryParse(match.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
                        };
                        if(pair.Length==2){first=number(pair[0]);last=number(pair[1]);}
                        if(first==0 && last==0){first=body.Width/3.0;last=2*first;}
                    }
                    if(first>=0 && last>=first && last<=body.Height)
                    {
                        if(customPaths.Contains(lane) && !doc.IsClassic)
                        {
                            int flip=(int)doc.Number(p,"flip",-1);
                            skin.LegacyHoldBodies.Add("["+lane+"]={"+(singleBody?1:2)+","+body.Width+","+body.Height+
                                ","+Num(first)+","+Num(last)+","+(flip==0||flip==2?"true":"false")+","+
                                (flip==1||flip==2?"true":"false")+"}");
                        }
                        else skin.SlicedHolds.Add("["+lane+"]={"+Num(first)+","+Num(last)+","+body.Height+"}");
                    }
                    else doc.Warn(p.Name+" 的 part 超出长条原图，保留整张贴图。");
                    if(singleBody) add(Kind.Hold,new[]{clear,new Pb().Image(1,body),clear,new Pb(),new Pb()});
                    else add(Kind.Hold,new[]{image(head),new Pb().Image(1,body),image(tail??head),new Pb(),new Pb()});
                }
                else
                {
                    var end=tail??head;
                    if(skin.NativeNotes && kind==2)
                    {
                        skin.NativeStretch.Add(lane);
                        var size=NoteCapSize(p,head);
                        double width=projection.FitSize(nearY,farY,size[0]*Mui.Width,size[2]*Mui.Width,0,judgmentY,false);
                        body=assets.FitNote(body,Limit(width,.05,1),1);
                    }
                    if (skin.NativeNotes)
                    {
                        var nt=tap==null?null:fit(tap);
                        var nh=fit(head); var ne=fit(end);
                        skin.ShortHolds.AddNative(lane,nt?.Item1,nt?.Item2??1,nh.Item1,nh.Item2,ne.Item1,ne.Item2);
                    }
                    add(Kind.Hold,new[]{image(head),new Pb().Image(1,body),image(end),new Pb(),new Pb()});
                    if(kind==2 && !doc.IsClassic && !skin.NativeNotes)
                    {
                        // 4.3.7 NoteSpritePart3 sizes the body from the original cap
                        // rectangles, including their original transparent pixels.
                        // Only discard padding added by FitNote for V's lane-sized sprites.
                        var hFit=fit(head).Item1; var tFit=fit(end).Item1;
                        int axis=(int)doc.Number(p,"type2",0);
                        skin.StretchedHolds.Add("["+lane+"]={"+string.Join(",",new[]{
                            (axis==1||axis==2?axis:0).ToString(),Num((double)head.Width/hFit.Width),
                            Num((double)head.Height/hFit.Height),Num((double)end.Width/tFit.Width)})+"}");
                    }
                }
            }
            else if(doc.IsClassic && tap!=null)
            {
                // 4.3.7 0x4DBF3D constructs the ordinary tap sprite for a hold without a body frame.
                var clear=new Pb().Image(1,assets.TransparentHud());
                add(Kind.Hold,new[]{image(tap),clear,clear,new Pb(),new Pb()});
            }
            else if(p.Props.ContainsKey("tex2")) doc.Warn(p.Name+" 的长条素材不完整，沿用 V 默认长条。");
            if(chord!=null && (tap!=null || (!singleBody && head!=null && body!=null)))
            {
                var alternate=fit(chord).Item1;
                skin.ChordImages.Add("["+lane+"]={tap="+skin.LuaImage(tap==null?null:fit(tap).Item1)+
                    ",hold="+skin.LuaImage(singleBody || head==null || body==null?null:fit(head).Item1)+
                    ",alt="+skin.LuaImage(alternate)+"}");
            }
        }
        void Key(Part p,int lane)
        {
            var source=assets.Texture(p,"tex");
            bool dedicated=Motion.IsDedicatedKey(doc,p);
            if(dedicated && (p.Props.ContainsKey("frame") || p.Props.ContainsKey("frame2")))
                doc.Warn(p.Name+" 的帧序列在 4.3.7 专用键帽路径中不读取，键帽使用 tex 和 tex2。");
            var pressed=source==null?null:assets.Texture(p,"tex2");
            if(source!=null && (dedicated || pressed!=null))
            {
                var idle=new Visual {Picture=source};
                Size(idle,p);
                var display=Make(p,Kind.Image);
                if(pressed==null)
                {
                    TransformSprite(p,idle,display);
                    display.Content=idle.Write();
                    skin.Modules.Add(display);
                    return;
                }
                var active=new Visual {Picture=pressed, W=idle.W*pressed.LogicalWidth/source.LogicalWidth,
                    H=idle.H*pressed.LogicalHeight/source.LogicalHeight,FlipX=idle.FlipX,FlipY=idle.FlipY,Blend=idle.Blend};
                var downDisplay=Make(p,Kind.Image);
                // The original frame swap retains the Node's scale and its
                // normalized pivot, which was calibrated against the idle frame.
                if(Mui.PixelAnchor(p,out var px,out var py))
                {
                    double a=display.Rotate*Math.PI/180;
                    double dx=-px*active.W*doc.SourceWidth/100*(1d/source.LogicalWidth-1d/pressed.LogicalWidth);
                    double dy=-py*active.H*Mui.Height/100*(1d/source.LogicalHeight-1d/pressed.LogicalHeight);
                    downDisplay.X+=(Math.Cos(a)*dx-Math.Sin(a)*dy)*100/doc.SourceWidth;
                    downDisplay.Y+=(Math.Sin(a)*dx+Math.Cos(a)*dy)*100/Mui.Height;
                }
                TransformSprite(p,idle,display);
                TransformSprite(p,active,downDisplay);
                display.Content=idle.Write();
                skin.Modules.Add(display);
                if(idle.W>0 && idle.H>0 && active.W>0 && active.H>0)
                {
                    down.Add(lane);
                    skin.KeySprites.Add("["+lane+"]={"+Motion.LuaText(display.Name)+","+
                        skin.LuaImage(active.Picture)+","+Num(active.W/idle.W)+","+Num(active.H/idle.H)+","+
                        Num((downDisplay.X-display.X)/100)+","+Num((downDisplay.Y-display.Y)/100)+"}");
                }
                return;
            }
            if(dedicated) return;
            var up=GetVisual(p,"frame","tex");
            if(up!=null)
            {
                var m=Make(p,up.Series==null?Kind.Image:Kind.Frames);
                TransformSprite(p,up,m);
                RecordFrameRate(m,up);
                m.Content=up.Write(); skin.Modules.Add(m);
            }
            if(p.Props.ContainsKey("tex2")||p.Props.ContainsKey("frame2")) Effect(p,lane,"frame2","tex2",7,1);
        }
        void Hit(Part p,int lane)
        {
            string[] groups={"frame","frame2","frame3"};
            if(doc.IsClassic || groups.Any(k=>!p.Props.ContainsKey(k)) || p.Props.ContainsKey("frame4"))
            {
                Effect(p,lane,"frame","tex",15,1);
                Effect(p,lane,"frame2","tex2",15,2);
                Effect(p,lane,"frame3","tex3",15,4);
                return;
            }
            // The old Key layer retains one StateAnimator with three groups and repeats only its hold group.
            var names=new string[groups.Length];
            var stages=groups.Select(group=>GetVisual(p,group,"",true)).ToArray();
            var baseFrame=stages.FirstOrDefault(v=>v!=null);
            if(baseFrame==null) return;
            double baseW=baseFrame.W,baseH=baseFrame.H;
            int pivot=doc.GridAnchor(p);
            bool pixelPivot=Mui.PixelAnchor(p,out var anchorX,out var anchorY);
            bool unified=assets.NormalizeFrameGroups(stages.Where(v=>v!=null).ToArray(),pivot,pixelPivot,
                true,anchorX,anchorY);
            int alpha=0;
            for(int i=0;i<groups.Length;i++)
            {
                var v=stages[i];
                if(v==null) { names[i]="false";continue; }
                if(unified) { v.W=baseW;v.H=baseH; }
                v.Repeat|=i==1;
                v.HideOnStop=i==1 || !v.RetainLastFrame;
                var m=Make(p,Kind.Frames," "+groups[i]);
                m.Lane=lane;
                alpha=m.Alpha;
                TransformSprite(p,v,m);
                RecordFrameRate(m,v);
                m.Content=v.Write();
                skin.Modules.Add(m);
                names[i]=Motion.LuaText(m.Name);
            }
            hits.Add(lane);
            skin.HitEffects.Add("["+lane+"]={"+string.Join(",",names)+","+alpha+"}");
        }
        bool Effect(Part p,int lane,string frame,string tex,int trigger,int value)
        {
            var v=GetVisual(p,frame,tex); if(v==null) return false;
            bool press=trigger==7 && value==1;
            v.HideOnStop=!press && !v.RetainLastFrame;
            var m=Make(p,v.Series==null?Kind.Image:Kind.Frames," "+frame);
            m.Lane=lane; m.Trigger=trigger; m.TriggerValue=value;
            if(press) down.Add(lane);
            if(trigger==15 && value==1) hits.Add(lane);
            TransformSprite(p,v,m);
            RecordFrameRate(m,v);
            m.Content=v.Write(); skin.Modules.Add(m);
            return true;
        }
        void TimingIndicator(Part p)
        {
            var visual=GetVisual(p,"frame","tex");
            if(visual==null) return;
            bool animated=visual.Series!=null;
            var m=Make(p,animated?Kind.Frames:Kind.Image);
            visual.HideOnStop=animated && !visual.RetainLastFrame;
            TransformSprite(p,visual,m);
            int interval=animated?LegacyFrameInterval(p):0;
            int? duration=animated
                ? (interval>0 && !visual.Repeat && !visual.RetainLastFrame?(int?)checked(visual.Count*interval):null)
                : 250;
            string side=p.Name=="hit-fast"?"fast":"slow";
            skin.TimingIndicators.Add(side+"={name='"+p.Name+"',alpha="+m.Alpha+",duration="+(duration?.ToString()??"nil")+
                ",animated="+(animated?"true":"false")+(animated?",fps="+Num(visual.ExactFps):"")+"}");
            m.Alpha=0;
            m.Content=visual.Write();
            skin.Modules.Add(m);
        }
        int LegacyFrameInterval(Part p)
        {
            double interval=Math.Truncate(doc.Number(p,"interval",10));
            if(interval<0 || double.IsNaN(interval)) return 10;
            return (int)Limit(interval,0,int.MaxValue/1024);
        }
        void Touch(Part p)
        {
            int type=(int)doc.Number(p,"type",1);
            bool mixed=type==10;
            bool partialRectOrCircle=type==1||type==2;
            string field=type==3||type==4||mixed?"array":"rect";
            var modules=new List<Module>();
            var shapes=new List<string>();
            int missing=0;
            for(int i=1;i<=keys;i++)
            {
                if(!p.Props.TryGetValue(field+i,out var v) && !(i==1 && p.Props.TryGetValue(field,out v)))
                {
                    if(!partialRectOrCircle && !mixed) break;
                    // Rect/circle reserve an index at 0x5AB02B; mixed shapes
                    // skip the missing row at 0x5AAFD3.
                    missing++;
                    continue;
                }
                var terms=v.Text.Split(',');
                int shape=type==4?3:type, start=0;
                if(mixed)
                {
                    // The first token of the odd-length array is an unscaled
                    // number. 0x5378B7 truncates it to the rectangle/circle/triangle id.
                    var number=Regex.Match(terms[0].Trim(),@"^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?");
                    if(!number.Success || !double.TryParse(number.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var kind) ||
                        kind<1 || kind>=4) break;
                    shape=(int)kind;
                    start=1;
                }
                if(shape<1 || shape>3 || terms.Length-start!=(shape==3?6:4)) break;
                var raw=new double[terms.Length-start];
                try
                {
                    for(int n=0;n<raw.Length;n++)
                    {
                        double axis=n%2==0?v.BasisW:v.BasisH;
                        raw[n]=Measure.Eval(terms[start+n],Mui.Height/v.Unit,axis,doc.SourceWidth);
                    }
                }
                catch(FormatException) { break; }
                var box=new[]{raw[0],raw[1],raw[2],raw[3]};
                if(shape==2)
                {
                    // 0x537935 reads only center x/y and radius. Fourth entry is ignored.
                    double radius=raw[2];
                    box=new[]{raw[0]-radius,raw[1]-radius,2*radius,2*radius};
                }
                if(shape==3)
                {
                    if(Math.Abs((raw[2]-raw[0])*(raw[5]-raw[1])-(raw[4]-raw[0])*(raw[3]-raw[1]))<1e-8) break;
                    double x=Math.Min(raw[0],Math.Min(raw[2],raw[4])),y=Math.Min(raw[1],Math.Min(raw[3],raw[5]));
                    box=new[]{x,y,Math.Max(raw[0],Math.Max(raw[2],raw[4]))-x,Math.Max(raw[1],Math.Max(raw[3],raw[5]))-y};
                }
                if(box[2]<=0 || box[3]<=0) break;
                int lane=mixed?modules.Count+1:i;
                if(shape==2) shapes.Add("{lane="+lane+",circle=true}");
                if(shape==3) shapes.Add("{lane="+lane+",vertices={"+string.Join(",",raw.Select((coord,n)=>Num((coord-box[n%2])/box[2+n%2])))+"}}");
                for(int n=0;n<4;n++) box[n]*=100/(n%2==0?doc.SourceWidth:Mui.Height);
                // TouchAreaRect is a non-rendering foreground hit region. V's
                // factory interprets Image.Filestart as a 1-based Key index.
                var m=new Module {Name="touch-"+lane,Kind=Kind.TouchRect,Usage=Usage.Touch,Pivot=6,
                    X=box[0],Y=box[1],Alpha=0,Layer=Layer.Foreground,
                    Content=new Pb().Real(6,box[2]).Real(7,box[3]).Int(12,lane)};
                modules.Add(m);
            }
            if(modules.Count==0 || modules.Count+missing!=keys)
            {
                doc.Warn("源皮肤的触摸区不完整或类型未知，沿用 Malody V 的按键区。");
                return;
            }
            if(missing>0) doc.Warn(mixed
                ?"源皮肤有 "+missing+" 条混合触摸区未定义，已按 4.3.7 跳过缺号并依次分配触摸区。"
                :"源皮肤有 "+missing+" 个轨道未定义触摸区，已保留其余轨道的触摸区域。");
            skin.Modules.AddRange(modules);
            skin.TouchShapes.AddRange(shapes);
            if(mixed) skin.MixedTouchCount=modules.Count;
            skin.Disabled.Add(20);
        }
        void Judge()
        {
            // ModeLayerKeyUIS constructs one judgment sprite per lane and uses
            // the first sprite globally only when it is the sole valid sprite.
            var judges=new List<Module>();
            var staticJudges=new HashSet<Module>();
            var counters=new Dictionary<Module,string>();
            var offsets=new Dictionary<Module,string>();
            var rates=new Dictionary<Module,double>();
            for(int lane=1;lane<=keys;lane++)
            {
                if(!doc.Parts.TryGetValue("judge-"+lane,out var p)) continue;
                var items=new List<Visual>();
                int type=(int)doc.Number(p,"type",p.Props.ContainsKey("frame2")?3:1);
                if(type==1 || type==2)
                {
                    var frames=assets.Frames(p,"frame");
                    if(frames!=null && frames.Items.Count==4)
                        for(int i=0;i<4;i++)
                        {
                            var v=new Visual {Series=frames,Picture=frames.Items[i],Start=frames.Start+i,Count=1,Fps=0};
                            Size(v,p); items.Add(v);
                        }
                }
                else if(type==3)
                {
                    for(int i=0;i<4;i++)
                    {
                        string suffix=i==0?"":(i+1).ToString();
                        var v=GetVisual(p,"frame"+suffix,"tex"+suffix,true);
                        if(v==null) break;
                        // The old ScoreAnimation loader reads frame numbers and
                        // interval, but ignores the StateAnimator suffix.
                        v.Repeat=false;
                        items.Add(v);
                    }
                }
                if(items.Count!=4) { doc.Warn(p.Name+" 缺少四档判定或类型不支持。"); continue; }
                var m=Make(p,Kind.Judgment);
                m.ScreenBlend=items[0].Blend==2;
                double sourceX=m.X,sourceY=m.Y;
                var list=new Pb();
                var first=items[0].Picture;
                var gradeWidths=items.Select(v=>Num((double)v.Picture.LogicalWidth/first.LogicalWidth)).ToArray();
                double authoredHeight=items[0].H;
                bool pixelPivot=Mui.PixelAnchor(p,out var judgeAnchorX,out var judgeAnchorY);
                double ax=pixelPivot?(double)judgeAnchorX/first.LogicalWidth:(m.Pivot%3)*.5;
                double ay=pixelPivot?(double)judgeAnchorY/first.LogicalHeight:1-(m.Pivot/3)*.5;
                bool unified=assets.NormalizeFrameGroups(items,m.Pivot,pixelPivot);
                bool overscan=items.Any(v=>v.Picture.RenderBounds.Width!=v.Picture.LogicalWidth ||
                    v.Picture.RenderBounds.Height!=v.Picture.LogicalHeight);
                if(unified)
                    foreach(var v in items) { v.W=items[0].W;v.H=authoredHeight; }
                foreach(var v in items)
                {
                    if(overscan || pixelPivot)
                    {
                        var display=v==items[0]?m:Make(p,Kind.Judgment);
                        PlaceSprite(p,v,display);
                    }
                    list.Msg(1,v.Write());
                }
                m.Usage=Usage.Judge; m.Slot=9; m.Lane=lane; m.Content=list;
                judges.Add(m);
                if(type==3 && items.Any(v=>v.Fps!=v.ExactFps)) rates[m]=items[0].ExactFps;
                if(type!=3)
                {
                    staticJudges.Add(m);
                    if(items[0].W>0 && items[0].H>0 && (m.X!=sourceX || m.Y!=sourceY))
                        offsets[m]=",ox="+Num((m.X-sourceX)/items[0].W)+",oy="+Num((m.Y-sourceY)/items[0].H);
                }
                if(type==2)
                {
                    // ScoreSpriteIIDX has four separate counters; frame2 is the digit
                    // sequence. The two children share one pivot on their total width.
                    var digits=assets.Frames(p,"frame2");
                    if(digits==null || digits.Items.Count<10)
                    { doc.Warn(p.Name+" 的计数缺少十个数字帧，只转换判定图。"); continue; }
                    double spacing=DigitFactor(p,"size2");
                    var number=Make(p,Kind.Number," count");
                    number.Slot=10; number.Pivot=3; number.Alpha=0;
                    number.Content=new Pb().Image(1,digits.Items[0]).Str(2,"0").Real(3,authoredHeight)
                        .Real(4,(spacing-1)*digits.Items[0].Width).Str(5,digits.Prefix).Int(6,digits.Start)
                        .UseFrames(digits,digits.Start,12);
                    skin.Modules.Add(number);
                    AddGlyphLayout(number,digits.Items.Take(10).ToArray(),spacing,false,authoredHeight);
                    var bounds=items[0].Picture.RenderBounds;
                    counters[m]=",counter='"+number.Name+"',ax="+Num(ax)+",ay="+Num(ay)+
                        ",angle="+m.Rotate+",advance="+Num((double)digits.Items[0].Width/digits.Items[0].Height)+",space="+Num(spacing)+","+
                        "grades={"+string.Join(",",gradeWidths)+"},"+
                        "logicalW="+Num(items[0].Picture.LogicalWidth/bounds.Width)+
                        ",logicalH="+Num(items[0].Picture.LogicalHeight/bounds.Height);
                }
            }
            if(judges.Count==0) return;
            if(judges.Count==1 && judges[0].Lane==1) judges[0].Lane=0;
            foreach(var m in judges)
            {
                skin.Modules.Add(m);
                if(rates.TryGetValue(m,out var rate))
                    skin.JudgmentRates.Add("["+m.Lane+"]={"+Motion.LuaText(m.Name)+","+Num(rate)+"}");
                if(staticJudges.Contains(m)) skin.StaticJudges.Add("["+m.Lane+"]={name='"+m.Name+"'"+
                    (offsets.TryGetValue(m,out var offset)?offset:"")+
                    (counters.TryGetValue(m,out var counter)?counter:"")+"}");
            }
            skin.Disabled.Add(8);
        }
        static readonly Dictionary<string,string> scoreVars=new Dictionary<string,string>{
            {"score-combo","combo"},{"score-maxcombo","maxcombo"},{"score-score","score"},{"score-acc","acc"}
        };
        static readonly Dictionary<string,int> scoreTriggers=new Dictionary<string,int>{
            {"score",1},{"combo",2},{"acc",3},{"maxcombo",32}
        };
        static string Num(double n) => n.ToString("R",CultureInfo.InvariantCulture);
        double DigitFactor(Part p,string key)
        {
            if(!p.Props.TryGetValue(key,out var v)) return 1;
            // This is a spacing multiplier, even when written with a px suffix.
            return (v.X??0)*doc.SourceWidth/Mui.Width;
        }
        void AddGlyphLayout(Module module,IList<Picture> glyphs,double factor,bool proportional,double fontSize)
        {
            var first=glyphs[0];
            bool sameSize=glyphs.All(g=>g.Width==first.Width && g.Height==first.Height);
            // When high-res (@2x) uniform glyph PNGs are drawn at a smaller fsize with spacing != 1,
            // V's native UIDynamicNumber.padding does not scale raw PNG width by fsize/Height and
            // collapses digits together; let GlyphSpacing.lua lay them out accurately by displayHeight.
            bool scaledPaddingMismatch=Math.Abs(factor-1)>.001 && Math.Abs(first.Height-Math.Truncate(fontSize))>2;
            if(sameSize && !scaledPaddingMismatch) return;
            var dimensions=glyphs.Select(g=>"["+Motion.LuaText(Path.GetFileNameWithoutExtension(g.File))+"]={"+
                g.Width+","+g.Height+"}");
            skin.GlyphSpacing.Add("{"+Motion.LuaText(module.Name)+","+Num(factor)+","+(proportional?"true":"false")+","+
                first.Width+","+first.Height+",{"+string.Join(",",dimensions)+"}}");
        }
        static int LegacyColor(Part p)
        {
            string raw=p.Get("color","").Trim();
            if(raw.Length<7 || raw[0]!='#') return 0xffffff;
            int rgb=0;
            foreach(char c in raw.Substring(1,6).ToUpperInvariant())
                rgb=(rgb<<4)+((c>='0'&&c<='9')?c-'0':(c>='A'&&c<='F')?c-'A'+10:0);
            return rgb;
        }
        void Score(Part p)
        {
            if(!scoreVars.TryGetValue(p.Name,out var variable)) { doc.Warn("未映射 " + p.Name); return; }
            double fontSize=doc.Coord(p,"fsize",false,20);
            var s=assets.Frames(p,"frame");
            var m=Make(p,Kind.Number);
            string token="{"+variable+"}";
            // Old 0x60f3b0 accepts # followed by at least 6 characters,
            // consumes its three hex pairs, and defaults to white otherwise.
            int rgb=LegacyColor(p);
            if(s==null || s.Items.Count<(variable=="acc"?12:10))
            {
                m.Kind=Kind.Text; m.Slot=8;
                m.Content=new Pb().Str(1,token).Int(2,2).Str(3,"#"+rgb.ToString("X6")).Real(4,fontSize*100/Mui.Height);
                doc.Warn(p.Name+" 使用 V 的文字字体。");
            }
            else
            {
                double factor=DigitFactor(p,"pos2");
                bool proportional=(int)doc.Number(p,"type",0)!=0;
                var first=s.Items[0];
                var glyphs=s.Items.Take(variable=="acc"?12:10).ToArray();
                double padding=(factor-1)*first.Width;
                AddGlyphLayout(m,glyphs,factor,proportional,fontSize);
                double interval=Math.Max(0,Math.Truncate(doc.Number(p,"interval",1)));
                skin.ScoreDisplay.Add("{"+Motion.LuaText(m.Name)+","+scoreTriggers[variable]+","+Num(interval)+"}");
                // A literal prevents the V reader from binding a second formatter.
                string initial=variable=="acc"?"0.00%":"0";
                double height=Math.Truncate(fontSize)*100/Mui.Height;
                m.Slot=10; m.Content=new Pb().Image(1,s.Items[0]).Str(2,initial).Real(3,height)
                      .Real(4,padding).Str(5,s.Prefix).Int(6,s.Start).UseFrames(s,s.Start,12);
            }
            skin.Modules.Add(m);
            if(variable=="score") skin.Disabled.Add(3); if(variable=="combo") skin.Disabled.Add(4); if(variable=="acc") skin.Disabled.Add(5);
        }
        void MeasureBar(Part p)
        {
            // KeyNoteSpriteFactory makes one sprite for each chart bar from tex,
            // through the single-note path (0x4F33E2 -> 0x4F2A5A). In V usage
            // 9 is consumed by NoteObjectChoice and attached to PlayBarKey.
            var picture=assets.Tint(assets.Texture(p,"tex"),LegacyColor(p));
            if(picture==null)
            {
                if(p.Props.ContainsKey("tex")) doc.Warn("小节线缺少贴图 "+p.Get("tex")+"。");
                return;
            }
            var far=new Visual{Picture=picture};
            Size(far,p);
            var near=new Visual{Picture=picture,W=far.W,H=far.H,FlipX=far.FlipX,FlipY=far.FlipY};
            if(p.Props.ContainsKey("size2")) Size(near,p,"size2");
            var mod=Make(p,Kind.Bar);
            mod.Usage=Usage.Bar;
            var image=new Visual{Picture=picture,W=near.W*Mui.Width/(pitch*keys),
                FlipX=near.FlipX,FlipY=near.FlipY};
            mod.Content=image.Write();skin.Modules.Add(mod);
            int anchor=doc.GridAnchor(p);
            double ax=(anchor%3)*.5,ay=1-(anchor/3)*.5;
            if(Mui.PixelAnchor(p,out var px,out var py)) { ax=px/(double)picture.Width;ay=py/(double)picture.Height; }
            int sourceZ=(int)doc.Number(p,"zindex",10);
            var values=new[]{doc.Coord(p,"pos2",true)/Mui.Width,doc.Coord(p,"pos2",false)/Mui.Height,
                doc.Coord(p,"pos",true)/Mui.Width,doc.Coord(p,"pos",false)/Mui.Height,
                near.W/100,near.H/100,far.W/100,far.H/100,ax,ay,
                (double)(doc.ThreeD?doc.Angle:0),mod.Rotate,near.FlipX?-1:1,near.FlipY?-1:1,
                sourceZ>10?20:sourceZ<10?-20:-1};
            skin.BarLayout=string.Join(",",values.Select(Num));
        }
        void MusicBar(Part p)
        {
            // ModeLayerKeyUIS requests this independent widget at 0x5AAAF9.
            // Its factory requires both attributes, even when they have defaults elsewhere.
            if(!p.Props.ContainsKey("size") || !p.Props.ContainsKey("count")) return;
            double width=doc.Coord(p,"size",true)*doc.SourceWidth/Mui.Width;
            double height=doc.Coord(p,"size",false);
            int count=(int)Math.Min(int.MaxValue,Math.Max(0,doc.Number(p,"count",0)));
            if(width<=0 || height<=0 || count<=0) return;
            string dir=Archive.Dir(doc.Entry);
            var background=assets.File(dir,"g-white.png");
            var left=assets.File(dir,"play-start.png");
            var right=assets.File(dir,"play-end.png");
            var cursor=assets.File(dir,"play-seek.png");
            if(left==null || right==null || cursor==null)
                doc.Warn("musicbar 缺少旧版端点或游标贴图。指定 4.x 资源库可补全，缺失的游标以白线显示。");
            Func<Picture,string> resource=skin.LuaImage;
            Func<Picture,double> glyph=pic=>pic==null?0:.6*height/width*pic.Width/pic.Height;
            var m=Make(p,Kind.Image);
            m.RuntimeProjection=OnPlane(p);
            m.RuntimeSkew=true;
            if(Mui.PixelAnchor(p,out var px,out var py))
            {
                double a=m.Rotate*Math.PI/180;
                m.X+=(-px*Math.Cos(a)+py*Math.Sin(a))*100/doc.SourceWidth;
                m.Y+=(-px*Math.Sin(a)-py*Math.Cos(a))*100/Mui.Height;
            }
            m.Content=new Visual{Picture=assets.TransparentHud(),W=width*100/doc.SourceWidth,H=height*100/Mui.Height}.Write();
            skin.Modules.Add(m);
            skin.MusicBarLayout=string.Join(",",new[]{count.ToString(CultureInfo.InvariantCulture),Num(10/width),
                Num(glyph(left)),Num(glyph(right)),resource(background),resource(left),resource(right),resource(cursor)});
        }
        void Other(Part p)
        {
            bool back=Regex.IsMatch(p.Name,@"^_(?:bg|black$|background|trackbg|field|lane|board)");
            int decorationType=p.Name.StartsWith("_")?(int)doc.Number(p,"type",0):0;
            bool sliced=decorationType==4 || decorationType==5;
            if(p.Name.StartsWith("_") && doc.Number(p,"type",0)==6)
            {
                string file=doc.VideoFile(p);
                if(file==null) return;
                var video=Make(p,Kind.Video);
                video.Content=new Pb().Str(1,file).Int(4,100).Int(5,((int)doc.Number(p,"toggle",0)&1))
                    .Real(6,Math.Abs(doc.Coord(p,"size",true))*100/Mui.Width)
                    .Real(7,Math.Abs(doc.Coord(p,"size",false))*100/Mui.Height);
                skin.Modules.Add(video);
                return;
            }
            if(doc.Number(p,"type",0)==2 && !p.Props.ContainsKey("tex") && !p.Props.ContainsKey("frame") && p.Props.ContainsKey("color"))
            {
                var rectangle=Make(p,Kind.Color);
                if(OnPlane(p))
                {
                    rectangle.Kind=Kind.Image;
                    var quad=new Visual {Picture=assets.FlatColor("#FFFFFF")};
                    Size(quad,p);
                    TransformSprite(p,quad,rectangle);
                    rectangle.Content=quad.Write();
                }
                else rectangle.Content=new Pb().Real(6,Math.Abs(doc.Coord(p,"size",true))/Mui.Width*100)
                        .Real(7,Math.Abs(doc.Coord(p,"size",false))/Mui.Height*100).Str(15,animatedTints.Contains(p)?"#FFFFFF":p.Get("color","#FFFFFF"));
                skin.Modules.Add(rectangle);
                if(back) skin.Disabled.Add(11);
                return;
            }
            if(!sliced && p.Props.ContainsKey("text"))
            {
                var m=Make(p,Kind.Text);
                m.Slot=8; m.Content=new Pb().Str(1,ConvertText(p))
                    .Int(2,2).Str(3,p.Get("color","#FFFFFF")).Real(4,doc.Coord(p,"fsize",false,24)*100/Mui.Height);
                skin.Modules.Add(m); return;
            }
            var v=sliced?assets.SlicedDecoration(p,decorationType):GetVisual(p,"frame","tex");
            if(v==null)
            {
                if(p.DefaultDecoration && decorationType==0 && !p.Props.ContainsKey("tex") && !p.Props.ContainsKey("frame") &&
                   doc.Parts.Values.Any(child=>doc.DrawParent(child)==p))
                {
                    // The old factory creates an unpainted Node for a group with no texture.
                    var container=Make(p,Kind.Image);
                    container.Content=new Visual{Picture=assets.TransparentHud(),W=doc.DrawnExtent(p,true)*100/Mui.Width,
                        H=doc.DrawnExtent(p,false)*100/Mui.Height}.Write();
                    skin.Modules.Add(container);
                    return;
                }
                if(sliced) doc.Warn(p.Name+" 未生成分段图片，请检查 tex、裁切参数和显示尺寸。");
                else if(p.Props.ContainsKey("tex")||p.Props.ContainsKey("frame")) doc.Warn(p.Name + " 未包含对应图片，保留 V 默认组件或跳过装饰。");
                return;
            }
            var mod=Make(p,v.Series!=null?Kind.Frames:Kind.Image);
            // In the 4.3.7 custom sprite type=3 branch 0x50955B the animation
            // starts at group zero and its repeat count is set to -1.
            if(v.Series!=null && p.Name.StartsWith("_") && doc.Number(p,"type",0)==3) v.Repeat=true;
            TransformSprite(p,v,mod);
            RecordFrameRate(mod,v);
            if(back) skin.Disabled.Add(11);
            if(p.Name=="pause"||p.Name=="skip")
            { mod.Usage=p.Name=="pause"?Usage.Pause:Usage.Skip; if(p.Name=="pause") skin.Disabled.Add(1); }
            mod.Content=v.Write();
            skin.Modules.Add(mod);
        }
        void Gauge(Part p)
        {
            var kind=p.Name=="progress"?Usage.Progress:Usage.HP;
            var control=Make(p,Kind.Fill); control.Usage=kind;
            int type=(int)doc.Number(p,"type",0);
            if(type==0)
            {
                var picture=assets.Texture(p,"tex");
                if(picture==null) { doc.Warn(p.Name+" 的进度条缺图，保留 V 默认显示。"); return; }
                var visual=new Visual {Picture=picture}; Size(visual,p);
                TransformSprite(p,visual,control);
                control.Content=visual.Write().Int(13,doc.Number(p,"type2",0)==1?1:0).Int(14,100);
                skin.FillGauges.Add("{name="+Motion.LuaText(control.Name)+",source="+(int)kind+"}");
            }
            else if(type==1)
            {
                // The old dot renderer looks up prefix-0.png (lit) and prefix-1.png
                // (unlit), independent of the start of the declared frame range.
                if(!p.Props.TryGetValue("frame",out var frame)) { doc.Warn(p.Name+" 点阵条缺少帧组。");return; }
                var spec=Regex.Match(frame.Text.Trim(),@"^(.+)/(\d+)-(\d+)$");
                if(!spec.Success) { doc.Warn(p.Name+" 点阵条帧组无法解析。");return; }
                var lit=assets.File(frame.Directory,spec.Groups[1].Value+"-0.png");
                var unlit=assets.File(frame.Directory,spec.Groups[1].Value+"-1.png");
                int count=(int)doc.Number(p,"count",0);
                if(count==0) count=1;
                if(lit==null||unlit==null||count<1||count>512)
                { doc.Warn(p.Name+" 点阵条缺少两张状态图或分段数超限，保留 V 默认显示。");return; }
                double w=doc.Coord(p,"size",true,100),h=doc.Coord(p,"size",false,100);
                double sourceW=w*doc.SourceWidth/Mui.Width,scale=h/lit.Height;
                if(w<=0||h<=0) { doc.Warn(p.Name+" 点阵条尺寸无效。");return; }
                var clear=new Visual {Picture=assets.TransparentHud(),W=w/Mui.Width*100,H=h/Mui.Height*100};
                control.Content=clear.Write().Int(14,100);
                double step=p.Props.TryGetValue("pos2",out var pos)?(pos.X??0)*doc.SourceWidth/Mui.Width:0;
                if(step<.0001) step=scale*sourceW; // 4.3.7 0x4DED4E
                string prefix="kb.dot."+p.Name+".";
                foreach(bool on in new[]{false,true})
                {
                    var pic=on?lit:unlit;
                    for(int i=1;i<=count;i++)
                    {
                        var m=Make(p,Kind.Image);
                        m.Name=prefix+(on?"on":"off")+i;
                        m.Alpha=0; m.Pivot=6;
                        var dot=new Visual {Picture=pic,W=pic.Width*scale/doc.SourceWidth*100,H=pic.Height*scale/Mui.Height*100};
                        ColorVisual(p,dot);
                        m.Content=dot.Write();
                        skin.Modules.Add(m);
                    }
                }
                skin.DotGauges.Add("{name='"+p.Name+"',source="+(int)kind+", prefix='"+prefix+"', count="+count+",ax="+Num((control.Pivot%3)*.5)+
                    ",ay="+Num(1-control.Pivot/3*.5)+",pitch="+Num(step*scale/sourceW)+"}");
                if(Motion.TryInitialSkew(doc,p,1,out _,out _)) doc.Warn(p.Name+" 的点阵条 skew 尚未重建。");
            }
            else { doc.Warn(p.Name+" 使用未知进度条类型 "+type+"，保留 V 默认显示。");return; }
            skin.Modules.Add(control); skin.Disabled.Add(kind==Usage.HP?2:10);
        }
        string ConvertText(Part p)
        {
            // Legacy's Key text resolver (0x5a8e00) returns an empty string for
            // unrecognised variables. Do not leak the tag as literal V text.
            return Regex.Replace(p.Get("text"),@"\{([a-zA-Z_][a-zA-Z_0-9]*)\}",m=>{
                switch(m.Groups[1].Value)
                {
                    case "artist": return "{art}";
                    case "version": return "{ver}";
                    case "length": return "{total}";
                    case "title": case "player": case "creator": case "bpm": return m.Value;
                    default:
                        doc.Warn(p.Name+" 的文字变量 "+m.Value+" 不在 4.3.7 Key 的游玩变量表中，按旧版留空。");
                        return "";
                }
            }).TrimEnd();
        }
    }
}
