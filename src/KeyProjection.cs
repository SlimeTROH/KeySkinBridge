using System;
using System.Collections.Generic;
using System.Linq;

namespace KeySkin
{
    // Cocos2d in Malody 4.3.7 uses an eye distance of H/1.1566. ModeLayerKeyUIS
    // stretches the parent vertically, then rotates it about its bottom edge.
    internal sealed class LegacyCamera
    {
        const double Center=Mui.Height/2, Eye=Mui.Height/1.1566;
        internal const double NearRatio=10/Eye, FarRatio=1+4*1.1566;
        readonly double vertical, cos, depth;
        public LegacyCamera(double degrees)
        {
            double angle=degrees*Math.PI/180, halfView=Math.Atan(Center/Eye);
            cos=Math.Cos(angle);
            double denominator=Math.Cos(halfView+angle);
            vertical=Math.Cos(halfView)/denominator;
            depth=vertical*Math.Sin(angle)/Eye;
        }
        public double Magnification(double y) => 1/(1+y*depth);
        public bool InDepthRange(double y)
        {
            double q=1+y*depth;
            return q>=NearRatio && q<=FarRatio;
        }
        public double XInverse(double screenX,double y) => Mui.Width*.5+(screenX-Mui.Width*.5)*(1+y*depth);
        public double X(double x,double y) => Mui.Width/2+(x-Mui.Width/2)*Magnification(y);
        public double Y(double y) => Center+(vertical*y*cos-Center)*Magnification(y);
        public double UnprojectY(double y) => y/(vertical*cos-(y-Center)*depth);
        public double SpriteHeight(double center,double height,double anchorFromBottom)
        {
            double bottom=center-height*anchorFromBottom;
            return Math.Abs(Y(bottom+height)-Y(bottom));
        }
    }

    internal sealed class KeyProjection
    {
        const double Focal=500;                   // 720/(2 tan(71.4495087 degrees/2))
        const double BaseWidth=(1920-240.494)/1.5;
        public static int NativeLaneWidth(int keys) => (int)Math.Round(BaseWidth*1.5/keys);
        const double PivotHeight=(250-90)/1.5;    // Track Anchor inside Track Rect
        const double HeadHeight=150/1.5;          // PlayNoteKeySkin/Head
        readonly LegacyCamera legacy;
        readonly double cos,sin,horizon,compensation;
        readonly int keyCount;
        public double Scale { get; }
        public int Angle { get; }
        public LegacyCamera Camera => legacy;
        double Pivot => PivotHeight*Scale;

        KeyProjection(LegacyCamera old,int keys,int angle,double scale,double compensation)
        {
            legacy=old;keyCount=keys;Angle=angle;Scale=scale;this.compensation=compensation;
            double radians=angle*Math.PI/180; cos=Math.Cos(radians);sin=Math.Sin(radians);
            horizon=angle==0?double.PositiveInfinity:Mui.Height*.5+Focal*cos/sin;
        }
        static double Clamp(double v,double lo,double hi) => Math.Max(lo,Math.Min(hi,v));
        // Regression includes the actual lane index so partial source skins can skip lanes.
        static double Pitch(List<int> lanes,List<double> xs,double fallback)
        {
            if(lanes.Count<2)return fallback;
            double center=lanes.Average(),num=0,den=0;
            for(int i=0;i<xs.Count;i++){double x=lanes[i]-center;num+=x*xs[i];den+=x*x;}
            return den>0 && num>0 ? num/den : fallback;
        }
        public static KeyProjection Solve(Mui doc,int keys,double rawPitch,double rawJudge,double compensation,bool perLane)
        {
            int degrees=doc.ThreeD?doc.Angle:0;
            var old=new LegacyCamera(degrees);
            bool flatHost=doc.ThreeD && (degrees<0 || degrees>=60);
            if(flatHost)
            {
                doc.Warn("源 3D 倾角 "+degrees+"° 使用平面场景承载旧版透视，按旧相机的近平面和远平面裁剪。");
                double width=rawPitch*keys;
                if(old.InDepthRange(rawJudge)) width*=old.Magnification(rawJudge);
                return new KeyProjection(old,keys,0,Clamp(width/BaseWidth,.1,1.2),compensation);
            }
            if(!doc.ThreeD)return new KeyProjection(old,keys,0,Clamp(rawPitch*keys/BaseWidth,.1,1.2),compensation);
            var lanes=new List<int>();var nx=new List<double>();var fx=new List<double>();
            var ny=new List<double>();var fy=new List<double>();
            for(int i=1;i<=keys;i++)
            {
                if(!doc.Parts.TryGetValue("note-"+i,out var n)||!n.Props.ContainsKey("pos")||!n.Props.ContainsKey("pos2"))continue;
                double a=doc.Coord(n,"pos2",false),b=doc.Coord(n,"pos",false);
                lanes.Add(i); nx.Add(old.X(doc.Coord(n,"pos2",true),a)); fx.Add(old.X(doc.Coord(n,"pos",true),b));
                ny.Add(old.Y(a));fy.Add(old.Y(b));
            }
            double near=ny.Count>0?ny.Average():old.Y(rawJudge),far=fy.Count>0?fy.Average():Mui.Height;
            double pn=Pitch(lanes,nx,rawPitch*old.Magnification(rawJudge));
            double pf=Pitch(lanes,fx,pn*old.Magnification(Mui.Height)/old.Magnification(rawJudge));
            double gradient=far>near+1?(pf-pn)/(far-near):0;
            double vanish=gradient<-.0001?near-pn/gradient:double.PositiveInfinity;
            int angle=double.IsInfinity(vanish)?0:(int)Clamp(Math.Round(Math.Atan2(Focal,vanish-Mui.Height*.5)*180/Math.PI),0,85);
            if(perLane)
            {
                // Lane taper is applied by the note renderer. Match the camera plane
                // itself, so the track can reach every visible legacy endpoint.
                double a=degrees*Math.PI/180;
                double matched=Math.Atan2(Focal*Math.Sin(a),(Mui.Height/1.1566)*Math.Cos(a))*180/Math.PI;
                angle=(int)Clamp(Math.Floor(matched),0,85);
            }
            double worldWidth=BaseWidth/keys,scale;
            if(angle==0)scale=pn/worldWidth;
            else
            {
                double rounded=Mui.Height*.5+Focal/Math.Tan(angle*Math.PI/180);
                double y=perLane?near:(near+Math.Min(Mui.Height,far))*.5, width=pn+gradient*(y-near);
                scale=width*rounded/(worldWidth*(rounded-y)+width*PivotHeight);
            }
            return new KeyProjection(old,keys,angle,Clamp(scale,.1,1.2),compensation);
        }
        public int JudgeOffset(double rawY)
        {
            double y=legacy.Y(rawY);
            if(!legacy.InDepthRange(rawY)) y=rawY;
            y=Clamp(y,0,Mui.Height);
            double projection=cos-(y-Mui.Height*.5)*sin/Focal;
            return (int)Math.Round((y-Pivot)*1.5/(Scale*projection));
        }
        double Correction(double y)
        {
            double theta=Angle*Math.PI/180,angle=theta*compensation;
            double t=(y-Mui.Height*.5)/Focal;
            // sin(phi+c*theta)/sin(phi) in WidgetKeyTrack3D.GetNoteHeightScaleFromPosition.
            return Math.Max(.1,Math.Cos(angle)+Math.Sin(angle)*(sin+t*cos)/(cos-t*sin));
        }
        double VHeight(double y,double judgeY)
        {
            if(Angle==0)return HeadHeight*Scale;
            double ratio=(horizon-y)/(horizon-Pivot);
            return HeadHeight*Scale*(cos+(Mui.Height*.5-Pivot)*sin/Focal)*ratio*ratio*Correction(y)/Correction(judgeY);
        }
        public double FitSize(double nearY,double farY,double nearSize,double farSize,double anchor,double rawJudge,bool height)
        {
            double a=legacy.Y(nearY),b=legacy.Y(farY),j=legacy.Y(rawJudge);
            if(!legacy.InDepthRange(nearY) || !legacy.InDepthRange(farY) || !legacy.InDepthRange(rawJudge))
                return height?nearSize/(HeadHeight*Scale):nearSize/(BaseWidth*Scale/keyCount);
            // 4.x interpolates the two source sizes before projecting the quad. V offers
            // one size per sprite. Fit it across uniformly spaced visible rows.
            double start=Clamp(a,0,Mui.Height),end=Clamp(b,start,Mui.Height);
            double numerator=0,denominator=0;
            for(int i=0;i<24;i++)
            {
                double screen=start+(end-start)*(i+.5)/24;
                double y=legacy.UnprojectY(screen),progress=farY>nearY+1?Clamp((y-nearY)/(farY-nearY),0,1):0;
                double size=nearSize+(farSize-nearSize)*progress;
                double desired=height?legacy.SpriteHeight(y,size,anchor):size*legacy.Magnification(y);
                double width=BaseWidth*Scale/keyCount*(Angle==0?1:(horizon-screen)/(horizon-Pivot));
                double relative=(height?VHeight(screen,j):width)/Math.Max(.01,desired);
                numerator+=relative;denominator+=relative*relative;
            }
            return numerator/denominator;
        }
    }
}
