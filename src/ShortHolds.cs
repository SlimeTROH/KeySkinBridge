using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace KeySkin
{
    // Measure ink once per texture during conversion. Empty borders are often
    // much taller than a hold cap. They must not count as visible note height.
    internal sealed class ShortHolds
    {
        internal struct Ink
        {
            public double Lower, Upper;
            public double Height => Upper - Lower;
        }

        readonly Dictionary<string,Ink> measured = new Dictionary<string,Ink>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> rows = new List<string>();

        internal static Ink Measure(byte[] png)
        {
            if (png == null || png.Length == 0) return default;
            using (var bmp = Images.Decode(png, "note"))
            {
                int w = bmp.Width, h = bmp.Height;
                var alpha = new int[h];
                int peak = 0;
                var pixels = bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[w*4];
                    for (int y=0; y<h; ++y)
                    {
                        Marshal.Copy(IntPtr.Add(pixels.Scan0,y*pixels.Stride),row,0,row.Length);
                        int sum = 0;
                        for (int x=3; x<row.Length; x+=4) sum+=row[x];
                        alpha[y]=sum;
                        peak=Math.Max(peak,sum);
                    }
                }
                finally { bmp.UnlockBits(pixels); }
                return Bounds(alpha,peak);
            }
        }

        internal static Ink Bounds(int[] alpha, int peak)
        {
            if (peak == 0) return default;
            // A relative threshold ignores faint glow without dropping translucent art.
            int h=alpha.Length,top=0,bottom=h-1;
            while (alpha[top]*10 < peak) ++top;
            while (alpha[bottom]*10 < peak) --bottom;
            return new Ink { Lower=.5-(bottom+1.0)/h, Upper=.5-(double)top/h };
        }

        Ink Read(string file, Func<string,byte[]> read)
        {
            if (string.IsNullOrWhiteSpace(file)) return default;
            if (!measured.TryGetValue(file,out var ink))
            {
                try { ink=Measure(read(file)); }
                catch (Exception e) when (e is ArgumentException || e is InvalidDataException || e is ExternalException)
                { ink=default; }
                measured.Add(file,ink);
            }
            return ink;
        }

        // Head and tail centers follow the authored anchors. Only their
        // visible outer edges contribute to the envelope of a short hold.
        internal static double Minimum(Ink tap, Ink head, Ink tail,
            double tapH, double headH, double tailH, double headOffset=0, double tailOffset=0)
        {
            double reference=tap.Height*tapH;
            if (reference<=0 || head.Height*headH>=reference-1e-6) return 0;
            double lower=(headOffset+Math.Min(0,head.Lower))*headH;
            double upper=(tailOffset+Math.Max(0,tail.Upper))*tailH;
            // Keep both halves drawable even if their centers almost coincide.
            return Math.Max(reference*.02,reference+lower-upper);
        }

        // Preserve the ink edges so the lane renderer can solve for the tail
        // at its own depth. A single screen-space constant is wrong on a taper.
        void AddPath(int lane, Ink tap, Ink head, Ink tail, double[] size, double[] hs, double[] ts)
        {
            double At(int i) => Minimum(tap,head,tail,size[i]*720,hs[i]*720,ts[i]*720,hs[5],ts[5]);
            double near=At(1), far=At(3);
            if (near<=0 && far<=0) return;
            AddRow(lane,near,far,tap.Lower,tap.Upper,head.Lower,head.Upper,tail.Lower,tail.Upper);
        }

        Ink Get(Picture pic) => pic==null ? default : Read(pic.File, _=>pic.Bytes);

        internal void Add(int lane, Picture tap, Picture head, Picture tail, double[] tapSize,
                          double[] headSize, double[] tailSize, bool single)
        {
            var a=Get(tap);
            var h=single ? default : Get(head);
            var t=single ? default : Get(tail);
            AddPath(lane,a,h,t,tapSize,headSize,tailSize);
        }

        // Native V uses the prefab's 150-unit cap height before track scaling.
        internal void AddNative(int lane, Picture tap, double tapHeight, Picture head, double headHeight,
            Picture tail, double tailHeight)
        {
            double n=Minimum(Get(tap),Get(head),Get(tail),tapHeight*150,headHeight*150,tailHeight*150);
            AddRow(lane,n,n);
        }

        void AddRow(int lane, params double[] values)
        {
            if (!(values[0]>0 || values[1]>0)) return;
            string N(double v) => v.ToString("0.##########",CultureInfo.InvariantCulture);
            rows.Add("["+lane+"]={"+string.Join(",",values.Select(N))+"}");
        }

        internal bool Any => rows.Count>0;
        internal string Apply(string lua) => lua.Replace("local shortHolds={}",
            "local shortHolds={"+string.Join(",",rows)+"}");

        // Recover the same measurements from existing V packages without executing Lua.
        internal static ShortHolds FromPackage(Archive archive, string root, VMsg skin, int keys, string script)
        {
            var result=new ShortHolds();
            var notes=skin.All(3).Where(m=>m.I(1)==(int)Usage.Note && m.M(3).I(6)==0).Take(6000).ToArray();
            var paths = Regex.Match(script.Contains("-- Each lane has independent start") ? script : "",@"(?m)^    local paths=(\{[^\r\n]{1,32768}\})\r?$");
            var lanes = ReverseSkin.NoteList(paths.Groups[1].Value).Take(keys).ToArray();
            byte[] ReadLocal(string file)
            {
                string name=Archive.Resolve(root,Archive.Resolve("",file));
                if (!archive.HasOwn(name) && !Path.HasExtension(name)) name+=".png";
                return archive.HasOwn(name) ? archive.Read(name,32<<20) : null;
            }
            Ink Get(VMsg img)
            {
                if (img==null) return default;
                var ink=result.Read(img.S(1),ReadLocal);
                return img.I(9)==0 ? ink : new Ink { Lower=-ink.Upper, Upper=-ink.Lower };
            }
            for(int lane=1;lane<=keys;lane++)
            {
                var tap=ReverseSkin.NoteImages(ReverseSkin.SelectNote(notes,lane,false)).FirstOrDefault();
                var caps=ReverseSkin.NoteImages(ReverseSkin.SelectNote(notes,lane,true));
                if (caps.Length < 2) continue;
                var head=caps[0]; var tail=caps.ElementAtOrDefault(2);
                var a=Get(tap); var h=Get(head); var t=Get(tail);
                if(lanes.Length==0)
                {
                    double n=Minimum(a,h,t,150*ReverseSkin.NoteMultiplier(tap),
                        150*ReverseSkin.NoteMultiplier(head),150*ReverseSkin.NoteMultiplier(tail));
                    result.AddRow(lane,n,n);
                    continue;
                }
                if(lane>lanes.Length) continue;
                string path=lanes[lane-1];
                var data=ReverseSkin.NoteNumbers(path,10);
                if(data==null) continue;
                var sizes=ReverseSkin.NoteList(path).Skip(10).Take(2).ToArray();
                var size=data.Skip(4).ToArray();
                var hs=ReverseSkin.NoteNumbers(sizes.ElementAtOrDefault(0)??"",6)??size;
                var ts=ReverseSkin.NoteNumbers(sizes.ElementAtOrDefault(1)??"",6)??size;
                result.AddPath(lane,a,h,t,size,hs,ts);
            }
            return result;
        }
    }
}
