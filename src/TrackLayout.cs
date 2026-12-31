using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    // Absolute centre and total playable width, as percentages of the design viewport.
    internal sealed class TrackLayout
    {
        internal const int Minimum=5;
        internal const string Unsupported="轨道调整仅支持平面直轨，不能用于斜轨、透视、交叉或异形布局。";
        internal readonly double Center, Width;
        internal double Left=>Center-Width/2;
        internal string Label=>"轨心 "+SmallHands.Num(Center)+"% · 轨宽 "+SmallHands.Num(Width)+"%";
        internal TrackLayout(double center,double width)
        {
            if(!(width>=Minimum && width<=100 && center>=width/2 && center<=100-width/2))
                throw new ArgumentException("总宽度需为 5–100%，整组轨道必须在画面内。");
            Center=center;Width=width;
        }
        internal static TrackLayout Parse(string text)
        {
            var args=text.Split(',');
            if(args.Length!=2 || !BatchSettings.Number(args[0],0,100,out var x) || !BatchSettings.Number(args[1],Minimum,100,out var w))
                throw new ArgumentException("请输入轨道中心、总宽度两个百分比，例如 50,42。");
            return new TrackLayout(x,w);
        }
        internal static TrackLayout FromLegacy(string script)
        {
            if(!script.StartsWith("# KeyBridge-SmallHands ",StringComparison.Ordinal))return null;
            var marker=Regex.Match(script,@"(?m)^# KeyBridge-Track ([0-9.,]+)");
            return marker.Success?Parse(marker.Groups[1].Value):null;
        }
        internal sealed class Map
        {
            internal readonly double SourceCenter,SourceWidth,Factor;
            internal readonly TrackLayout Target;
            readonly double[] centers;
            internal Map(TrackLayout target,double x,double w,double[] columns=null)
            {
                if(!(w>.001 && w<=3 && x>=-1 && x<=2))throw new InvalidDataException(Unsupported);
                SourceCenter=x;SourceWidth=w;Target=target;centers=columns;
                Factor=target.Width/100/w;
            }
            internal double X(double x)=>Target.Center/100+(x-SourceCenter)*Factor;
            internal double Boundary(int index,int count)
            {
                if(index<=0)return Target.Left/100;
                if(index>=count)return (Target.Left+Target.Width)/100;
                if(centers!=null && centers.Length==count)
                    return X((centers[index-1]+centers[index])*.5);
                return (Target.Left+Target.Width*index/count)/100;
            }
            internal bool Art(string name,double x,double w,double h,bool trackLayer=false)
            {
                name=(name??"").ToLowerInvariant();
                if(name=="kb_sudden_mask" || name.StartsWith("kb_osu_") || name.StartsWith("kb_hb_") ||
                    name.StartsWith("score-") || name.StartsWith("judge-") || name.StartsWith("hp-") ||
                    name=="pause" || name=="skip" || name=="progress" || name=="musicbar")return false;
                if(trackLayer || Regex.IsMatch(name,@"^(?:(?:key|press|hitl?|note|touch)-\d|bar$|bar-|_osu_(?:stage|col|judge)|_trackbg|_kb_(?:edge|judge_line))"))return true;
                if(w>.98 && h>.9 || w>SourceWidth*1.45+.035 || Math.Abs(x-SourceCenter)>SourceWidth*.5+.04)return false;
                return h>.42 || (w>SourceWidth*.6 && h<.14) ||
                    Regex.IsMatch(name,@"track|lane|column|stage|keylight|judgeline|judge_line|divider|rail|split|border|beam|gear");
            }
        }

        // Same-pitch tracks span count * pitch, even when a texture leaves
        // a gutter on each side. Unequal pitches retain the outer note edges.
        internal static double Extent(double[] x,double first,double last,double left,double right,out double center)
        {
            center=(left+right)*.5;
            if(x.Length>1)
            {
                double step=(x[x.Length-1]-x[0])/(x.Length-1);
                if(step>0 && Math.Abs(first-last)<.001 && first<=step*1.15 &&
                   x.Select((v,i)=>Math.Abs(v-x[0]-step*i)).Max()<.001)
                {
                    center=(x[0]+x[x.Length-1])*.5;
                    return step*x.Length;
                }
            }
            return right-left;
        }
        internal Map Legacy(Mui doc,Images images,int keys)
        {
            if(!MalodyToOsu.ValidateStraight4x(doc,images,keys,out var layout,out var reason))
                throw new InvalidDataException(Unsupported+" "+reason);
            foreach(var l in layout.Lanes)
                if(Math.Abs(l.NearX-l.FarX)>1 || Math.Abs(l.NearW-l.FarW)>1 ||
                   Math.Abs(l.NearH-l.FarH)>1 || Math.Abs(l.NearY-layout.JudgeCenterY)>2 ||
                   Math.Abs(Math.IEEERemainder(doc.Number(l.Part,"rotate",0),360))>1)
                    throw new InvalidDataException(Unsupported);
            var x=layout.Lanes.Select(l=>l.NearX/1280).ToArray();
            double w=Extent(x,layout.Lanes.First().NearW/1280,layout.Lanes.Last().NearW/1280,
                layout.StageLeft/1280,layout.StageRight/1280,out var center);
            return new Map(this,center,w,x);
        }
        internal static bool Straight(PreviewLane[] lanes)
        {
            if(lanes.Length==0)return false;
            for(int i=0;i<lanes.Length;i++)
            {
                var l=lanes[i];
                if(l.W<=0 || Math.Abs(l.TopX-l.X)>.001 || Math.Abs(l.W-l.TopW)>.001 || Math.Abs(l.H-l.TopH)>.002 ||
                    Math.Abs(l.TopY-l.Y)<.1 || Math.Abs(l.Y-lanes[0].Y)>.003 ||
                    (l.TopY>l.Y)!=(lanes[0].TopY>lanes[0].Y) || i>0 && l.X<=lanes[i-1].X)
                    return false;
            }
            return true;
        }
        internal void Osu(OsuManiaSection m,double aspect,Dictionary<string,string> props)
        {
            if(m.SplitStages)throw new InvalidDataException("分屏轨道不支持整组调整。");
            var dims=m.ColumnWidth.Select(w=>Math.Max(1,w)).ToArray();
            double sum=dims.Sum()+m.ColumnSpacing.Sum();
            if(sum<=0 || m.ColumnSpacing.Any(x=>x<0))throw new InvalidDataException(Unsupported);
            int span=(int)Math.Round(Width*.01*480*aspect);
            double scale=span/sum;
            int[] cols=dims.Select(x=>(int)Math.Max(1,Math.Round(x*scale))).ToArray();
            int[] gaps=m.ColumnSpacing.Select(x=>(int)Math.Round(x*scale)).ToArray();
            int remainder=span-cols.Sum()-gaps.Sum();
            if(remainder!=0)
            {
                foreach(int k in Enumerable.Range(0,cols.Length).OrderByDescending(i=>cols[i]))
                { if(remainder==0)break;if(cols[k]+Math.Sign(remainder)>0){cols[k]+=Math.Sign(remainder);remainder-=Math.Sign(remainder);} }
            }
            if(remainder!=0 || cols.Min()<1)throw new InvalidDataException("目标轨宽过小，无法划分所有按键。");
            props["ColumnStart"]=((int)Math.Round(Left*.01*480*aspect)).ToString();
            props["ColumnWidth"]=string.Join(",",cols);
            if(gaps.Length>0)props["ColumnSpacing"]=string.Join(",",gaps);
            props["WidthForNoteHeightScale"]=Math.Max(1,Math.Round(m.EffectiveNoteHeightRefWidth)).ToString(CultureInfo.InvariantCulture);
            if(m.LightingNWidth.Any(v=>v>0))props["LightingNWidth"]=string.Join(",",m.LightingNWidth.Select(x=>(int)Math.Round(x*scale)));
            if(m.LightingLWidth.Any(v=>v>0))props["LightingLWidth"]=string.Join(",",m.LightingLWidth.Select(x=>(int)Math.Round(x*scale)));
        }
    }
}
