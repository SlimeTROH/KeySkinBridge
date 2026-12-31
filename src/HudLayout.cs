using System;
using System.Collections.Generic;
using System.Linq;

namespace KeySkin
{
    // Percent coordinates, Y measured from the bottom. Keep fitting out of the
    // per-frame Lua path. Only the final coordinates enter the skin metadata.
    internal sealed class HudLayout
    {
        readonly double aspect;
        readonly List<Box> reserved=new List<Box>();
        struct Box
        {
            internal double Left,Right,Top,Bottom;
            internal Box(double x,double y,double w,double h,int pivot)
            {
                Left=x-(pivot%3)*.5*w; Right=Left+w;
                Top=y+(pivot/3)*.5*h; Bottom=Top-h;
            }
            internal double Cost(Box other)
            {
                double dx=Math.Min(Right,other.Right)-Math.Max(Left,other.Left)+.65;
                double dy=Math.Min(Top,other.Top)-Math.Max(Bottom,other.Bottom)+.85;
                return dx>0 && dy>0 ? 4+dx*dy : 0;
            }
        }
        HudLayout(double ratio)
        {
            aspect=ratio;
            // Keep clear of the play controls and default judgement/combo.
            reserved.Add(new Box(0,100,21,12,0));
            reserved.Add(new Box(100,100,23,11,2));
            reserved.Add(new Box(50,52,21,25,4));
        }
        void Add(double x,double y,double w,double h,int pivot)
        {
            if(w<=0 || h<=0 || w*h>2300 || h>78 || (h>38 && w<4) || reserved.Count>256) return;
            reserved.Add(new Box(x,y,w,h,pivot));
        }
        internal static HudLayout FromV(VMsg skin,double aspect)
        {
            var layout=new HudLayout(aspect);
            foreach(var m in skin.All(3))
            {
                string name=m.M(3).S(3);
                if(name.StartsWith("kb_osu_") || name.StartsWith("kb_hb_") || m.Has(5)) continue;
                var p=m.M(6);
                if(p.I(6,100)<10 || p.I(7)==2 || p.I(7)==3) continue;
                int pivot=p.I(2);
                double x=p.N(4)+p.N(11)/10.8/aspect,y=p.N(5)+p.N(12)/10.8;
                switch((Kind)m.I(2))
                {
                    case Kind.Number: case Kind.Text:
                        double size=m.I(2)==5003?m.M(10).N(3):m.M(8).N(4);
                        layout.Add(x,y,Math.Min(48,6.5*size/aspect),1.25*size,pivot);
                        break;
                    case Kind.Judgment:layout.Add(x,y,22,11,pivot);break;
                    case Kind.Image: case Kind.Frames: case Kind.Fill: case Kind.Color:
                        var img=m.M(7);
                        layout.Add(x,y,img.N(6),img.N(7),pivot);
                        break;
                }
            }
            return layout;
        }
        internal static HudLayout FromMui(Mui doc)
        {
            var layout=new HudLayout(doc.SourceAspectRatio);
            foreach(var p in doc.Parts.Values)
            {
                if(!p.Props.ContainsKey("pos") || doc.Number(p,"opacity",255)<=0) continue;
                bool text=(p.Name.StartsWith("score-") && p.Name!="score-hp") || p.Props.ContainsKey("fsize");
                bool judge=p.Name.StartsWith("judge-");
                if(!text && !judge && !p.DefaultDecoration && p.Name!="pause" && p.Name!="hp-1" &&
                    p.Name!="hp-2" && p.Name!="score-hp" && p.Name!="progress") continue;
                double x=doc.Coord(p,"pos",true)/12.8,y=doc.Coord(p,"pos",false)/7.2;
                double fs=doc.Coord(p,"fsize",false,20)/7.2;
                double w=text?Math.Min(48,6.5*fs/doc.SourceAspectRatio):judge?22:Math.Abs(doc.Coord(p,"size",true))/12.8;
                double h=text?1.25*fs:judge?11:Math.Abs(doc.Coord(p,"size",false))/7.2;
                layout.Add(x,y,w,h,doc.GridAnchor(p));
            }
            return layout;
        }
        internal static HudLayout FromPreview(PreviewData data,double aspect)
        {
            var layout=new HudLayout(aspect);
            if(data!=null)
            foreach(var item in data.Elements)
            {
                if(item.Alpha<.1 || item.Layer==PreviewLayer.TrackBelow || item.Role==PreviewRole.KeyLight) continue;
                bool text=item.FontHeight>0;
                layout.Add(item.X*100,item.Y*100,text?Math.Min(48,item.FontHeight*650/aspect):item.W*100,
                    text?item.FontHeight*125:item.H*100,text?3+item.Align:4);
            }
            return layout;
        }
        Box Widget(int i,double x,double y,double size)
        {
            if(i==4) return new Box(x,y,34*size/100/aspect,3.7*size/100,4);
            double width=(i==0?7.45:i==1?7:i==2?5:9)*size/aspect;
            var b=new Box(x,y,width,size*1.23,5);
            if(i==3) b.Bottom-=6*Math.Max(2.2,1.38*size);
            return b;
        }
        internal OsuSimOptions Fit(OsuSimOptions settings,TrackLayout tracks=null)
        {
            if(settings==null || !settings.AutoLayout || !settings.HasAnyOutput || settings.Pinned==31) return settings;
            var result=settings.Clone();
            var blocks=new List<Box>(reserved);
            var lanes=tracks==null?default(Box):new Box(tracks.Center,50,tracks.Width,100,4);
            var enabled=new[]{result.Enabled,result.Enabled,result.Enabled && result.ShowRatio,
                result.Enabled && result.ShowJudgeCounts,result.ShowHitBar};
            bool Fixed(int i)=>(settings.Pinned&(1<<i))!=0;
            for(int i=0;i<5;i++)
            {
                if(!enabled[i] || !Fixed(i)) continue;
                var v=Stage.ReadWidget(settings,i);
                blocks.Add(Widget(i,v[0],v[1],v[2]));
            }
            double groupX=0,groupY=0;
            for(int i=0;i<5;i++)
            {
                if(!enabled[i] || Fixed(i)) continue;
                var v=Stage.ReadWidget(settings,i);
                bool bar=i==4;
                double aimX=v[0]+(bar?0:groupX),aimY=v[1]+(bar?0:groupY);
                double best=double.PositiveInfinity,bx=aimX,by=aimY;
                var shape=Widget(i,0,0,v[2]);
                void Try(double x,double y)
                {
                    x=Math.Max(1.2-shape.Left,Math.Min(98.8-shape.Right,x));
                    y=Math.Max(1.2-shape.Bottom,Math.Min(98.8-shape.Top,y));
                    x=Math.Round(Math.Min(100,x),1); y=Math.Round(Math.Min(100,y),1);
                    double cost=Math.Abs(y-aimY)+Math.Abs(x-aimX)*(bar?2.7:.6);
                    if(cost>=best) return;
                    var b=Widget(i,x,y,v[2]);
                    if(!bar && tracks!=null) cost+=100*b.Cost(lanes);
                    foreach(var other in blocks)
                    {
                        cost+=100*b.Cost(other);
                        if(cost>=best) return;
                    }
                    best=cost;bx=x;by=y;
                }
                Try(aimX,aimY);
                if(best>0)
                {
                    // Candidate positions abut the actual obstacles. No screen grid
                    // or fixed set of three offsets, even for an unusually large HUD.
                    var candidates=new List<double>{aimX,96.5,2-shape.Left,50d};
                    if(!bar && tracks!=null)
                    {
                        candidates.Add(lanes.Left-1.5-shape.Right);
                        candidates.Add(lanes.Right+1.5-shape.Left);
                    }
                    foreach(double x in candidates)
                    {
                        Try(x,aimY);
                        foreach(var b in blocks)
                        {
                            Try(x,b.Bottom-shape.Top-1);
                            Try(x,b.Top-shape.Bottom+1);
                        }
                    }
                }
                if(i==0) { groupX=bx-v[0];groupY=by-v[1]; }
                Stage.WriteWidget(result,i,new[]{bx,by,v[2]});
                blocks.Add(Widget(i,bx,by,v[2]));
            }
            return result;
        }
    }
}
