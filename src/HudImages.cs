using System.Drawing;
using System.Drawing.Imaging;

namespace KeySkin
{
    internal sealed partial class Images
    {
        public Picture FlatColor(string hex)
        {
            int rgb;
            if(hex.Length!=7 || hex[0]!='#' || !int.TryParse(hex.Substring(1),System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture,out rgb)) rgb=0xffffff;
            string name="solid_"+rgb.ToString("X6")+".png";
            if(output.TryGetValue(name,out var found)) return found;
            using(var bitmap=new Bitmap(1,1,PixelFormat.Format32bppArgb))
            {
                bitmap.SetPixel(0,0,Color.FromArgb(unchecked((int)0xff000000)|rgb));
                var pic=new Picture {File=name,Width=1,Height=1,Bytes=Encode(bitmap)};
                output.Add(name,pic); return pic;
            }
        }
        public Picture TransparentHud()
        {
            const string name="hud_clear.png";
            if(output.TryGetValue(name,out var found)) return found;
            using(var bitmap=new Bitmap(1,1,PixelFormat.Format32bppArgb))
            {
                var pic=new Picture { File=name,Width=1,Height=1,Bytes=Encode(bitmap) };
                output.Add(name,pic); return pic;
            }
        }
    }
}
