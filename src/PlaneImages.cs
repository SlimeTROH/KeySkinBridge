using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace KeySkin
{
    internal sealed partial class Images
    {
        readonly Dictionary<string,Series> projectedSeries=new Dictionary<string,Series>();
        // SkinFile images live on a flat UI canvas. Rasterize the old camera's
        // homography, sampling in source space. A four-corner affine stretch
        // would still misplace art between the far and near ends of the track.
        public void ProjectVisual(Visual v,Module m,LegacyCamera camera,double skewX,double skewY,double sourceWidth)
        {
            Rasterize(v,m,camera,skewX,skewY,sourceWidth,this);
        }

        // A V preview needs one projected frame and no export atlas or animation.
        internal static void ProjectFrame(Visual v, Module m, LegacyCamera camera, double sourceWidth)
        {
            Rasterize(v,m,camera,0,0,sourceWidth,null);
        }

        static void Rasterize(Visual v,Module m,LegacyCamera camera,double skewX,double skewY,double sourceWidth,Images atlas)
        {
            var pic=v.Picture;
            if(pic==null || v.W<=0 || v.H<=0) return;
            double w=v.W*Mui.Width/100,h=v.H*Mui.Height/100;
            double x0=m.X*Mui.Width/100,y0=m.Y*Mui.Height/100;
            double ox=(m.Pivot%3)*.5,oy=(m.Pivot/3)*.5;
            double angle=m.Rotate*Math.PI/180,cs=Math.Cos(angle),sn=Math.Sin(angle);
            double sx=Math.Tan(skewX*Math.PI/180),sy=Math.Tan(skewY*Math.PI/180);
            // Scale and shear in physical y-up coordinates before rotating.
            // Normalize X only after rotation; the camera uses a 1280-wide plane.
            double nx=Mui.Width/sourceWidth;
            double ax=w/nx,ay=sy*ax,bx=-sx*h,by=-h;
            double a=(cs*ax-sn*ay)*nx,b=(cs*bx-sn*by)*nx,c=sn*ax+cs*ay,d=sn*bx+cs*by;
            double det=a*d-b*c;
            if(Math.Abs(det)<1e-7) return;
            double xmin=double.MaxValue,ymin=double.MaxValue,xmax=double.MinValue,ymax=double.MinValue;
            bool clipped=false;
            for(int i=0;i<4;i++)
            {
                double u=(i&1)-ox,t=(i/2)-oy,rawY=y0+c*u+d*t;
                if(!camera.InDepthRange(rawY)) { clipped=true; break; }
                double x=camera.X(x0+a*u+b*t,rawY),y=camera.Y(rawY);
                xmin=Math.Min(xmin,x);xmax=Math.Max(xmax,x);ymin=Math.Min(ymin,y);ymax=Math.Max(ymax,y);
            }
            if(clipped) { xmin=ymin=0;xmax=Mui.Width;ymax=Mui.Height; }
            int left=(int)Math.Floor(Math.Max(0,Math.Min(Mui.Width,xmin))),right=(int)Math.Ceiling(Math.Max(0,Math.Min(Mui.Width,xmax)));
            int bottom=(int)Math.Floor(Math.Max(0,Math.Min(Mui.Height,ymin))),top=(int)Math.Ceiling(Math.Max(0,Math.Min(Mui.Height,ymax)));
            // A transformed sprite can lie entirely outside the viewport.
            if(right<=left || top<=bottom) { m.X=-1000; m.Y=-1000;return; }
            int rw=right-left,rh=top-bottom;
            // Parent-space deltas of a single logical source texel. Keep low
            // resolution textures small, especially consecutive effect frames.
            double densityX=Math.Min(1,Math.Max(.25,pic.Width/w)),densityY=Math.Min(1,Math.Max(.25,pic.Height/h));
            int width=Math.Max(1,(int)Math.Ceiling(rw*densityX)),height=Math.Max(1,(int)Math.Ceiling(rh*densityY));
            var transformed=new Dictionary<byte[],Picture>();
            Func<Picture,Picture> convert=src=>{
                if(transformed.TryGetValue(src.Bytes,out var reused)) return reused;
                using(var bmp=Decode(src.Bytes,src.File))
                using(var result=new Bitmap(width,height,PixelFormat.Format32bppPArgb))
                {
                    int sw=bmp.Width,sh=bmp.Height;
                    byte[] pixels=new byte[sw*sh*4],row=new byte[width*4];
                    var reader=bmp.LockBits(new Rectangle(Point.Empty,bmp.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
                    try { for(int j=0;j<sh;j++) Marshal.Copy(IntPtr.Add(reader.Scan0,j*reader.Stride),pixels,4*j*sw,4*sw); }
                    finally { bmp.UnlockBits(reader); }
                    var writer=result.LockBits(new Rectangle(Point.Empty,result.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppPArgb);
                    try
                    {
                        for(int j=0;j<height;j++)
                        {
                            Array.Clear(row,0,row.Length);
                            double y=camera.UnprojectY(top-(j+.5)*rh/height);
                            if(!camera.InDepthRange(y))
                            {
                                Marshal.Copy(row,0,IntPtr.Add(writer.Scan0,writer.Stride*j),row.Length);
                                continue;
                            }
                            double x=camera.XInverse(left+.5*rw/width,y)-x0,dy=y-y0;
                            double inc=(double)rw/width/camera.Magnification(y);
                            double u=ox+(d*x-b*dy)/det,t=oy+(a*dy-c*x)/det;
                            double du=d*inc/det,dt=-c*inc/det;
                            for(int i=0;i<width;i++,u+=du,t+=dt)
                            {
                                if(u<0||u>1||t<0||t>1) continue;
                                double px=Math.Max(0,Math.Min(sw-1,(v.FlipX?1-u:u)*sw-.5));
                                double py=Math.Max(0,Math.Min(sh-1,(v.FlipY?1-t:t)*sh-.5));
                                int ix=(int)px,iy=(int)py,wx=(int)((px-ix)*256),wy=(int)((py-iy)*256);
                                int k=(iy*sw+ix)*4,dx=ix+1<sw?4:0,step=iy+1<sh?sw*4:0;
                                for(int n=0;n<4;n++,k++)
                                {
                                    int lo=pixels[k]*(256-wx)+pixels[k+dx]*wx;
                                    int hi=pixels[k+step]*(256-wx)+pixels[k+step+dx]*wx;
                                    row[4*i+n]=(byte)((lo*(256-wy)+hi*wy+32768)>>16);
                                }
                            }
                            Marshal.Copy(row,0,IntPtr.Add(writer.Scan0,writer.Stride*j),row.Length);
                        }
                    } finally { result.UnlockBits(writer); }
                    var baked=new Picture {File=atlas==null?src.File:"plane_"+(++atlas.serial)+".png",Width=width,Height=height,Bytes=Encode(result)};
                    transformed.Add(src.Bytes,baked); return baked;
                }
            };
            if (atlas==null) v.Picture=convert(pic);
            else if(v.Series==null) { v.Picture=convert(pic); atlas.output[v.Picture.File]=v.Picture; }
            else
            {
                string key=string.Join("|",v.Series.Prefix,v.Start,v.Count,m.Rotate,x0,y0,ox,oy,w,h,skewX,skewY,v.FlipX,v.FlipY);
                if(!atlas.projectedSeries.TryGetValue(key,out var sequence))
                {
                    sequence=new Series {Prefix="plane_s"+(++atlas.serial)+"-",Start=v.Start,Playback=v.Series.Playback};
                    for(int i=0;i<v.Count;i++)
                    {
                        var baked=convert(v.Series.Items[v.Start-v.Series.Start+i]);
                        var item=new Picture {File=sequence.Prefix+(v.Start+i)+".png",Width=width,Height=height,Bytes=baked.Bytes};
                        sequence.Items.Add(item);atlas.output[item.File]=item;
                    }
                    atlas.projectedSeries[key]=sequence;
                }
                v.Series=sequence;v.Picture=sequence.Items[0];
            }
            m.X=left*100.0/Mui.Width;m.Y=top*100.0/Mui.Height;m.Pivot=0;m.Rotate=0;
            v.W=rw*100.0/Mui.Width;v.H=rh*100.0/Mui.Height;v.FlipX=v.FlipY=false;
        }
    }
}
