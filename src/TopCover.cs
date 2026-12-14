using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    // X and Y measure travel within the remaining space, keeping the rect on screen.
    internal sealed class TopCover
    {
        internal const string Name="kb_sudden_mask", File="kb_sudden_mask.png";
        internal readonly int Height,Width,Fade,Opacity,X,Y;
        internal double Left=>(100-Width)*X/100d;
        internal double Top=>(100-Height)*Y/100d;
        internal TopCover(int height=30,int width=60,int fade=25,int opacity=100,int x=50,int y=0)
        {
            if(height<1 || width<1 || new[]{height,width,fade,opacity,x,y}.Any(v=>v<0 || v>100))
                throw new ArgumentException("上隐宽高为 1–100，其余参数为 0–100。");
            Height=height;Width=width;Fade=fade;Opacity=opacity;X=x;Y=y;
        }
        internal static TopCover Parse(string value)
        {
            int[] v={30,60,25,100,50,0};
            var fields=value.Split(',');
            if(fields.Length>6) throw new ArgumentException("上隐参数过多。");
            for(int i=0;i<fields.Length;i++)
                if(!int.TryParse(fields[i],out v[i])) throw new ArgumentException("上隐需要整数百分比。");
            return new TopCover(v[0],v[1],v[2],v[3],v[4],v[5]);
        }
        internal string Tag(string title)=>Regex.Replace(title,@"\s*\[上隐 \d+%\]","").TrimEnd()+(Opacity>0?" [上隐 "+Height+"%]":"");
        internal byte[] Texture()
        {
            using(var bmp=new Bitmap(8,512,PixelFormat.Format32bppArgb))
            {
                for(int y=0;y<512;y++)
                {
                    double a=Fade==0?1:Math.Min(1,(511-y)*100d/(511*Fade));
                    var c=Color.FromArgb((int)Math.Round(255*a*Opacity/100),0,0,0);
                    for(int x=0;x<8;x++) bmp.SetPixel(x,y,c);
                }
                return Images.Encode(bmp);
            }
        }
        internal Module Image()=>new Module { Name=Name, Kind=Kind.Image, Layer=Layer.Foreground,
            Pivot=0,X=Left,Y=100-Top,Z=int.MinValue,
            Content=new Pb().Str(1,File).Real(6,Width).Real(7,Height) };
    }

    internal static partial class LnCutAdjust
    {
        static byte[] WithCover(byte[] data,TopCover cover)
        {
            var mods=new VMsg(data).All(3).ToArray();
            int idx=0;
            int id=1766100000;
            while(mods.Any(m=>m.M(3).I(5)==id)) id++;
            using(var output=new MemoryStream())
            {
                bool insert=cover.Opacity>0;
                foreach(var f in ReadProtoRawFields(data,0,data.Length))
                {
                    if(f.Id==3 && f.Wire==2)
                    {
                        var m=mods[idx++];
                        if(m.M(3).S(3)==TopCover.Name && m.M(7).S(1)==TopCover.File) continue;
                        if(insert && m.M(6).I(7)==4)
                        {
                            WriteBlob(output,3,cover.Image().Write(0,id,"KeyBridge").ToArray());
                            insert=false;
                        }
                    }
                    output.Write(data,f.RawStart,f.RawLength);
                }
                if(insert) WriteBlob(output,3,cover.Image().Write(0,id,"KeyBridge").ToArray());
                return output.ToArray();
            }
        }
    }
}
