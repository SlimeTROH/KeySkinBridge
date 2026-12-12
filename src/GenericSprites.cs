using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed partial class Images
    {
        // The old renderer creates independent child sprites. Bake their source and
        // destination rectangles before V applies the module's layout and animation.
        public Visual SlicedDecoration(Part part,int type)
        {
            if(!part.Props.TryGetValue("tex",out var tex)) return null;
            string[] names=tex.Text.Split('$');
            string path=Locate(tex.Directory,names[Math.Min(tex.Ordinal,names.Length-1)]);
            var picture=Read(path);
            if(picture==null) return null;
            var bounds=picture.RenderBounds;
            var region=new RectangleF(0,0,bounds.Width,bounds.Height);
            if(picture.LogicalSize.HasValue && frames.TryGetValue(path,out var f))
                region=new RectangleF(f.Trim.X-bounds.Left,f.Trim.Y-bounds.Top,
                    f.Rotate?f.Source.Height:f.Source.Width,f.Rotate?f.Source.Width:f.Source.Height);
            double densityX=picture.Width/bounds.Width,densityY=picture.Height/bounds.Height;
            int mode=(int)mui.Number(part,"type2",0);
            bool vertical=type==4 && (mode==1||mode==3);
            bool fixedMiddle=type==4 && (mode==2||mode==3);
            bool hasSize2=part.Props.ContainsKey("size2");
            string sizeKey=type==4 && hasSize2?"size2":"size";
            double w=mui.Coord(part,sizeKey,true)*mui.SourceWidth/Mui.Width,h=mui.Coord(part,sizeKey,false);
            if(w<=0 || h<=0) return null;
            double firstX=0,endX=region.Width,firstY=0,endY=region.Height;
            double capScale;
            if(type==4)
            {
                if(!part.Props.TryGetValue("part",out var prop)) return null;
                string[] cuts=prop.Text.Split(',');
                if(cuts.Length<2) return null;
                // 0x50F9FB/0x50FA31 call atof. These are physical pixel cuts.
                double first=CutPixel(cuts[0]),end=CutPixel(cuts[1]);
                if(first==0 && end==0) { first=region.Width/3.0;end=region.Width*2.0/3; }
                if(vertical) { firstY=first; endY=end; } else { firstX=first;endX=end; }
                capScale=hasSize2?1:(vertical?w/region.Width:h/region.Height);
            }
            else
            {
                if(!part.Props.TryGetValue("rect",out var rect)) return null;
                var cuts=rect.Text.Split(',');
                if(cuts.Length!=4) return null;
                double[] cap=new double[4];
                try {
                    for(int i=0;i<4;i++) cap[i]=Measure.Eval(cuts[i],Mui.Height/rect.Unit,i%2==0?rect.BasisW:rect.BasisH,mui.SourceWidth);
                } catch(FormatException) { mui.Warn(part.Name+" 的九宫格 rect 无法换算。");return null; }
                if(cap.All(n=>n==0))
                { firstX=region.Width/3.0;endX=region.Width*2.0/3;firstY=region.Height/3.0;endY=region.Height*2.0/3; }
                else
                { firstX=cap[0];firstY=cap[1];endX=firstX+cap[2];endY=firstY+Math.Truncate(cap[3]); }
                // setPreferredSize at 0x714B50 divides by the node scale, so 'size'
                // stays the final outer size while size2 changes only the cap scale.
                capScale=hasSize2?Mui.Height/mui.Coord(part,"size2",false):1;
            }
            if(firstX<0 || firstY<0 || endX>region.Width || endY>region.Height || firstX>endX || firstY>endY ||
                double.IsInfinity(capScale) || capScale<=0)
            { mui.Warn(part.Name+" 的分段参数超出纹理或缩放值无效。");return null; }

            var horizontal=SliceAxis(region.Width,firstX,endX,w,capScale,fixedMiddle&&!vertical);
            var upright=SliceAxis(region.Height,firstY,endY,h,capScale,fixedMiddle&&vertical);
            // Retain the declared display size even for off-screen backgrounds.
            double resolution=Math.Min(1,Math.Min(4096/w,4096/h));
            int width=Math.Max(1,(int)Math.Round(w*resolution)),height=Math.Max(1,(int)Math.Round(h*resolution));
            string cache=string.Join("/",new[]{picture.File,"slice",width.ToString(),height.ToString()}
                .Concat(horizontal.Concat(upright).Select(x=>x.ToString("R",CultureInfo.InvariantCulture))));
            if(!fitted.TryGetValue(cache,out var result))
            {
                using(var src=Decode(picture.Bytes,picture.File))
                using(var canvas=new Bitmap(width,height,PixelFormat.Format32bppArgb))
                using(var g=Graphics.FromImage(canvas))
                using(var attr=new ImageAttributes())
                {
                    g.CompositingMode=CompositingMode.SourceOver;
                    g.InterpolationMode=InterpolationMode.Bilinear;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    attr.SetWrapMode(WrapMode.TileFlipXY);
                    // Native Scale3Sprite inserts the middle before both caps.
                    int[] order={1,0,2};
                    foreach(int row in order) foreach(int column in order)
                    {
                        double x0=horizontal[column],x1=horizontal[column+1],y0=upright[row],y1=upright[row+1];
                        double dx0=horizontal[column+4],dx1=horizontal[column+5],dy0=upright[row+4],dy1=upright[row+5];
                        if(x0==x1 || y0==y1 || dx0==dx1 || dy0==dy1) continue;
                        var dest=new[]{new PointF((float)(dx0/w*width),(float)(dy0/h*height)),
                            new PointF((float)(dx1/w*width),(float)(dy0/h*height)),
                            new PointF((float)(dx0/w*width),(float)(dy1/h*height))};
                        var from=new RectangleF((float)((region.X+x0)*densityX),(float)((region.Y+y0)*densityY),
                            (float)((x1-x0)*densityX),(float)((y1-y0)*densityY));
                        g.DrawImage(src,dest,from,GraphicsUnit.Pixel,attr);
                    }
                    result=new Picture { File="slice_"+(++serial)+".png",Bytes=Encode(canvas),Width=width,Height=height };
                    output.Add(result.File,result);fitted.Add(cache,result);
                }
            }
            int flip=(int)mui.Number(part,"flip",-1);
            int blend=(int)mui.Number(part,"blend",0);
            if(type==4 && hasSize2 && part.Props.ContainsKey("size"))
            {
                // First construct the three children at size2. The shared element
                // pass at 0x509E98 applies size again to the assembled parent.
                double targetW=mui.Coord(part,"size",true)*mui.SourceWidth/Mui.Width;
                double targetH=mui.Coord(part,"size",false);
                double localW=vertical?region.Width:w,localH=vertical?h:region.Height;
                if(targetW>0 && targetH>0) { w=targetW;h=targetH; }
                else if(targetW>0) { w=targetW;h=targetW*localH/localW; }
                else if(targetH>0) { h=targetH;w=targetH*localW/localH; }
            }
            return new Visual { Picture=result,W=w/mui.SourceWidth*100,H=h/Mui.Height*100,
                FlipX=flip==0||flip==2,FlipY=flip==1||flip==2,Blend=(int)blend };
        }
        static double CutPixel(string value)
        {
            var match=Regex.Match(value.TrimStart(),@"^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?");
            return match.Success && double.TryParse(match.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
        }
        static double[] SliceAxis(double source,double first,double end,double target,double capScale,bool fixedMiddle)
        {
            double left=first*capScale,right=target-(source-end)*capScale;
            if(fixedMiddle) { left=(target-(end-first)*capScale)/2;right=target-left; }
            return new[]{0,first,end,source,0,left,right,target};
        }
    }
}
