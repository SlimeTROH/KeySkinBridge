using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Windows.Media.Imaging;

namespace KeySkin
{
    internal sealed class Picture
    {
        public string File;
        public byte[] Bytes;
        public int Width,Height;
        internal Size? LogicalSize;
        internal RectangleF? LayoutBounds;
        public int LogicalWidth => LogicalSize?.Width ?? Width;
        public int LogicalHeight => LogicalSize?.Height ?? Height;
        public RectangleF RenderBounds => LayoutBounds ?? new RectangleF(0,0,Width,Height);
    }
    internal enum FramePlayback { Once,Loop,HoldLast }
    internal sealed class Series
    {
        public string Prefix;
        public readonly List<Picture> Items = new List<Picture>();
        public int Start;
        public FramePlayback Playback;
    }
    internal sealed partial class Images : IDisposable
    {
        sealed class Frame
        {
            public string Sheet;
            public Rectangle Source;
            public Size Canvas;
            public PointF Trim;
            public bool Rotate;
        }
        readonly Archive archive;
        readonly Mui mui;
        readonly Dictionary<string,Frame> frames = new Dictionary<string,Frame>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> atlasNames = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Bitmap> sheets = new Dictionary<string,Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Picture> loaded = new Dictionary<string,Picture>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Series> series = new Dictionary<string,Series>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Series[]> placedFrames = new Dictionary<string,Series[]>();
        readonly Dictionary<string,Picture> output = new Dictionary<string,Picture>(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<Picture> Used => output.Values;
        int serial;
        long sheetPixels, outputBytes;
        public Images(Archive archive,Mui mui)
        {
            this.archive=archive; this.mui=mui;
            if(archive.HasStock)
                foreach(var common in new[]{"ui1080-0.plist","play1080-0.plist","play-key-0.plist"})
                    if(archive.Has("__stock__/"+common)) IndexPlist("__stock__/"+common);
            // A stock-atlas reskin may replace the PNG only, retaining the native frame map.
            IndexClassicSheetReplacements();
            // Older skins use the conventional UI atlas without an @texpack declaration.
            var defaultPack=archive.Closest("ui.plist",mui.Entry);
            if(defaultPack!=null && !mui.Packs.Contains(defaultPack,StringComparer.OrdinalIgnoreCase))
                IndexPlist(defaultPack);
            foreach (var path in mui.Packs)
                if (archive.HasOwn(path)) IndexPlist(path); else if(archive.Has(path)) IndexPlist("__stock__/"+path); else mui.Warn("找不到图集 " + path);
        }
        static Dictionary<string,XElement> Dict(XElement el)
        {
            var result = new Dictionary<string,XElement>();
            if (el == null || el.Name.LocalName != "dict") return result;
            var items=el.Elements().ToArray();
            if (items.Length%2!=0) throw new InvalidDataException("图集字典损坏。");
            for(int i=0;i<items.Length;i+=2)
            {
                if(items[i].Name.LocalName!="key") throw new InvalidDataException("图集字段无效。");
                result[items[i].Value]=items[i+1];
            }
            return result;
        }
        static string Get(Dictionary<string,XElement> d,string k,string fallback="")
            => d.TryGetValue(k,out var v) ? (v.Name.LocalName=="true"?"true":v.Value) : fallback;
        static int[] Numbers(string s) => Regex.Matches(s,@"-?\d+(?:\.\d+)?").Cast<Match>()
            .Select(m=>(int)Math.Round(double.Parse(m.Value,CultureInfo.InvariantCulture))).ToArray();
        static int Int(Dictionary<string,XElement> d,string k) => Numbers(Get(d,k,"0"))[0];
        void IndexPlist(string path,string replacementSheet=null)
        {
            var readerSettings = new XmlReaderSettings { DtdProcessing=DtdProcessing.Ignore, XmlResolver=null, MaxCharactersInDocument=12<<20 };
            XDocument xml;
            using(var stream=new MemoryStream(archive.Read(path,12<<20)))
            using(var reader=XmlReader.Create(stream,readerSettings)) xml=XDocument.Load(reader);
            var top=Dict(xml.Root?.Element("dict"));
            if(!top.TryGetValue("frames",out var list)) throw new InvalidDataException("图集缺少 frames：" + path);
            top.TryGetValue("metadata",out var meta);
            var data=Dict(meta);
            string folder=Archive.Dir(replacementSheet??path);
            string paired=Path.ChangeExtension(path,".png").Replace('\\','/');
            string sheet=Archive.Resolve(folder,Get(data,"textureFileName",Get(data,"realTextureFileName",Path.GetFileName(paired))));
            if(replacementSheet!=null) sheet=replacementSheet;
            if(!archive.Has(sheet)) sheet=paired;
            if(!archive.Has(sheet)) { mui.Warn("缺少图集图片 " + sheet); return; }
            foreach(var item in Dict(list))
            {
                try {
                var d=Dict(item.Value);
                var rect=Numbers(Get(d,"textureRect",Get(d,"frame")));
                if(rect.Length!=4 && d.ContainsKey("x"))
                    rect=new[]{Int(d,"x"),Int(d,"y"),Int(d,"width"),Int(d,"height")};
                if(rect.Length!=4) throw new InvalidDataException("无法读取图集区域：" + item.Key);
                var size=Numbers(Get(d,"spriteSourceSize",Get(d,"sourceSize")));
                if(size.Length!=2 && d.ContainsKey("originalWidth")) size=new[]{Math.Abs(Int(d,"originalWidth")),Math.Abs(Int(d,"originalHeight"))};
                if(size.Length!=2) size=new[]{rect[2],rect[3]};
                var trimSize=Numbers(Get(d,"spriteSize"));
                int w = trimSize.Length == 2 ? trimSize[0] : rect[2], h = trimSize.Length == 2 ? trimSize[1] : rect[3];
                var offset=Numbers(Get(d,"spriteOffset",Get(d,"offset")));
                if(offset.Length!=2) offset=new[]{Int(d,"offsetX"),Int(d,"offsetY")};
                bool rotated=Get(d,"textureRotated",Get(d,"rotated"))=="true";
                var frame=new Frame {
                    Sheet=sheet, Rotate=rotated, Canvas=new Size(size[0],size[1]),
                    Source=new Rectangle(rect[0],rect[1],rotated?h:w,rotated?w:h),
                    // 4.3.7 uses offset and the original size, ignoring sourceColorRect.
                    Trim=new PointF((size[0]-w)*.5f+offset[0],(size[1]-h)*.5f-offset[1])
                };
                if(!new RectangleF(0,0,frame.Canvas.Width,frame.Canvas.Height).Contains(new RectangleF(frame.Trim,new SizeF(w,h))))
                    mui.Warn("图集 "+path+" 的原始尺寸与裁剪边距不一致，已扩展还原画布保留全部像素。");
                CheckSize(frame.Canvas.Width,frame.Canvas.Height,item.Key);
                Register(folder,item.Key,frame);
                if(d.TryGetValue("aliases",out var aliases))
                    foreach(var alias in aliases.Elements()) Register(folder,alias.Value,frame);
                }
                catch(Exception e) when(e is InvalidDataException || e is FormatException || e is OverflowException || e is IndexOutOfRangeException)
                { mui.Warn("图集 "+path+" 的帧 "+item.Key+" 无法读取，跳过该帧："+e.Message); }
            }
        }
        void Register(string folder,string name,Frame f)
        {
            string canonical=Archive.Resolve(folder,name);frames[canonical]=f;
            if(!folder.StartsWith("__stock__",StringComparison.Ordinal))
                atlasNames[Archive.Resolve("",name)]=canonical; // Cocos SpriteFrameCache uses the plist's exact frame key.
        }
        static void CheckSize(int w,int h,string name)
        {
            if(w<1||h<1||w>8192||h>8192||(long)w*h>33554432) throw new InvalidDataException("图片尺寸不受支持：" + name);
        }
        static bool IsPng(byte[] b) => b.Length>=24 && b[0]==137 && b[1]==80 && b[2]==78 && b[3]==71;
        static int BigInt(byte[] b,int p) => b[p]<<24|b[p+1]<<16|b[p+2]<<8|b[p+3];
        // A 4.x texture can use a .png alias even when its payload is WebP.
        // Route by signature before GDI+ sees it, including plist sheets and frames.
        static bool IsWebP(byte[] b) => b.Length>=12 &&
            b[0]=='R' && b[1]=='I' && b[2]=='F' && b[3]=='F' &&
            b[8]=='W' && b[9]=='E' && b[10]=='B' && b[11]=='P';

        internal static Bitmap Decode(byte[] bytes,string name)
        {
            if(IsPng(bytes)) CheckSize(BigInt(bytes,16),BigInt(bytes,20),name);
            bool webp=IsWebP(bytes);
            if(webp && (bytes.Length<20 || BitConverter.ToUInt32(bytes,4)>bytes.Length-8))
                throw new InvalidDataException("WebP 图片数据不完整 "+name);
            try
            {
                using(var input=new MemoryStream(bytes,false))
                {
                    if(webp) return DecodeWebP(input,name);
                    using(var bitmap=new Bitmap(input))
                    {
                        CheckSize(bitmap.Width,bitmap.Height,name);
                        // GDI+ Clone can retain a lazy decoder after the stream closes.
                        return ReadRegion(bitmap,new Rectangle(Point.Empty,bitmap.Size));
                    }
                }
            }
            catch(Exception ex) when(ex is ArgumentException || ex is ExternalException ||
                ex is NotSupportedException || ex is FormatException || ex is InvalidOperationException ||
                ex is IOException)
            {
                string hint=webp ? "（WebP）。请检查图片是否完整，或安装 Windows 的 WebP 图像扩展。" :
                    "。请检查图片内容是否完整、格式是否受支持。";
                throw new InvalidDataException("无法解码图片 "+name+hint,ex);
            }
        }

        static Bitmap DecodeWebP(Stream input,string name)
        {
            // Delay pixel allocation until dimensions pass the same limits as PNG.
            var decoder=BitmapDecoder.Create(input,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat |
                BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            if(decoder.Frames.Count==0) throw new InvalidDataException("WebP 图片没有可用画面 "+name);
            var frame=decoder.Frames[0];
            int w=frame.PixelWidth,h=frame.PixelHeight;
            CheckSize(w,h,name);
            // GDI+ Format32bppArgb stores straight BGRA in memory. Premultiplying
            // here would darken translucent edges when the skin is rendered.
            BitmapSource pixels=frame;
            var format=System.Windows.Media.PixelFormats.Bgra32;
            if(frame.Format!=format) pixels=new FormatConvertedBitmap(frame,format,null,0);
            var result=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            try
            {
                var target=result.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try
                {
                    pixels.CopyPixels(System.Windows.Int32Rect.Empty,target.Scan0,checked(target.Stride*h),target.Stride);
                }
                finally { result.UnlockBits(target); }
                return result;
            }
            catch { result.Dispose();throw; }
        }
        internal static byte[] Encode(Bitmap bmp)
        {
            // GDI+ inherits the process DPI (WPF can differ from the CLI).
            // The skin format uses pixel units, independent of desktop scaling.
            bmp.SetResolution(96,96);
            using(var stream=new MemoryStream()) { bmp.Save(stream,ImageFormat.Png); return stream.ToArray(); }
        }
        Picture Crop(Frame frame,string name)
        {
            if(!sheets.TryGetValue(frame.Sheet,out var sheet))
            {
                sheet=Decode(archive.Read(frame.Sheet),frame.Sheet);
                sheetPixels+=(long)sheet.Width*sheet.Height;
                if(sheetPixels>64L*1024*1024)
                {
                    foreach(var old in sheets.Values) old.Dispose(); sheets.Clear();
                    sheetPixels=(long)sheet.Width*sheet.Height;
                }
                sheets[frame.Sheet]=sheet;
            }
            var region=frame.Source;
            CheckSize(region.Width,region.Height,name);
            bool outside=region.Left<0||region.Top<0||region.Right>sheet.Width||region.Bottom>sheet.Height;
            if(outside) mui.Warn("图集 "+frame.Sheet+" 的裁剪区域超出图片，超出部分取最近的边缘像素。");
            using(var cut=ReadRegion(sheet,region))
            {
                if(frame.Rotate) cut.RotateFlip(RotateFlipType.Rotate270FlipNone);
                var visible=new RectangleF(frame.Trim,cut.Size);
                var bounds=RectangleF.Union(new RectangleF(0,0,frame.Canvas.Width,frame.Canvas.Height),visible);
                int densityX=PixelDensity(visible.Left-bounds.Left,bounds.Width);
                int densityY=PixelDensity(visible.Top-bounds.Top,bounds.Height);
                using(var result=PlacePixels(cut,visible,bounds,densityX,densityY,name))
                    return new Picture { Bytes=Encode(result),Width=result.Width,Height=result.Height,
                        LogicalSize=frame.Canvas,LayoutBounds=bounds };
            }
        }
        static int PixelDensity(float offset,float size) => offset%1!=0 || size%1!=0 ? 2 : 1;
        static Bitmap PlacePixels(Bitmap source,RectangleF sourceBounds,RectangleF canvas,int densityX,int densityY,string name)
        {
            int width=(int)Math.Round(canvas.Width*densityX),height=(int)Math.Round(canvas.Height*densityY);
            CheckSize(width,height,name);
            var dest=new Rectangle(
                (int)Math.Round((sourceBounds.Left-canvas.Left)*densityX),
                (int)Math.Round((sourceBounds.Top-canvas.Top)*densityY),
                (int)Math.Round(sourceBounds.Width*densityX),(int)Math.Round(sourceBounds.Height*densityY));
            var image=new Bitmap(width,height,PixelFormat.Format32bppArgb);
            // Copy straight RGBA. Doubled axes repeat each source pixel.
            var src=source.LockBits(new Rectangle(Point.Empty,source.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                var dst=image.LockBits(dest,ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try
                {
                    var row=new byte[source.Width*4];
                    var expanded=dest.Width==source.Width?row:new byte[dest.Width*4];
                    for(int y=0;y<dest.Height;y++)
                    {
                        Marshal.Copy(IntPtr.Add(src.Scan0,y*source.Height/dest.Height*src.Stride),row,0,row.Length);
                        if(expanded!=row)
                            for(int x=0;x<dest.Width;x++)
                                Buffer.BlockCopy(row,x*source.Width/dest.Width*4,expanded,x*4,4);
                        Marshal.Copy(expanded,0,IntPtr.Add(dst.Scan0,y*dst.Stride),expanded.Length);
                    }
                }
                finally { image.UnlockBits(dst); }
            }
            catch { image.Dispose(); throw; }
            finally { source.UnlockBits(src); }
            return image;
        }
        static Bitmap ReadRegion(Bitmap sheet,Rectangle region)
        {
            var source=sheet.LockBits(new Rectangle(Point.Empty,sheet.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                var result=new Bitmap(region.Width,region.Height,PixelFormat.Format32bppArgb);
                try
                {
                    var target=result.LockBits(new Rectangle(Point.Empty,result.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                    try
                    {
                        var row=new byte[region.Width*4];
                        bool inside=region.Left>=0 && region.Right<=sheet.Width;
                        var sourceRow=inside?null:new byte[sheet.Width*4];
                        for(int y=0;y<region.Height;y++)
                        {
                            int sourceY=Math.Max(0,Math.Min(sheet.Height-1,region.Y+y));
                            var start=IntPtr.Add(source.Scan0,sourceY*source.Stride);
                            if(inside) Marshal.Copy(IntPtr.Add(start,region.X*4),row,0,row.Length);
                            else
                            {
                                Marshal.Copy(start,sourceRow,0,sourceRow.Length);
                                for(int x=0;x<region.Width;x++)
                                {
                                    int sourceX=Math.Max(0,Math.Min(sheet.Width-1,region.X+x));
                                    Buffer.BlockCopy(sourceRow,sourceX*4,row,x*4,4);
                                }
                            }
                            Marshal.Copy(row,0,IntPtr.Add(target.Scan0,y*target.Stride),row.Length);
                        }
                    }
                    finally { result.UnlockBits(target); }
                    return result;
                }
                catch { result.Dispose(); throw; }
            }
            finally { sheet.UnlockBits(source); }
        }
        string Locate(string dir,string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name=name.Trim().Trim('"','\'').Replace('\\','/');
            if(Path.GetExtension(name)=="") name+=".png";
            // Resolve parent-relative names against the file that declared them.
            // Retrying at the input root could reject an otherwise valid name.
            bool parentRelative=name.Split('/').Contains("..");
            var roots=parentRelative?new[]{dir}:new[]{dir,Archive.Dir(mui.Entry),""};
            var paths=roots.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(root=>Archive.Resolve(root,name)).ToArray();
            foreach(var path in paths) if(frames.ContainsKey(path)||archive.HasOwn(path)) return path;
            if(!parentRelative && atlasNames.TryGetValue(name,out var indexed)) return indexed;
            if(archive.HasStock)
                foreach(var path in paths)
                {
                    string stock="__stock__/"+path;
                    if(frames.ContainsKey(stock)||archive.Has(stock)) return stock;
                }
            return null;
        }
        Picture Read(string path)
        {
            if(path==null) return null;
            if(loaded.TryGetValue(path,out var cached)) return cached;
            Picture result;
            // 4.3.7 registers the selected directory's loose sprites after
            // its atlases. That enumeration does not visit child directories.
            bool rootOverride=Archive.Dir(path).Equals(Archive.Dir(mui.Entry),StringComparison.OrdinalIgnoreCase)
                && archive.HasOwn(path);
            if(!rootOverride && frames.TryGetValue(path,out var frame))
                result=Crop(frame,path);
            else
            {
                var bytes=archive.Read(path);
                using(var bmp=Decode(bytes,path)) result=new Picture { Bytes=IsPng(bytes)?bytes:Encode(bmp), Width=bmp.Width, Height=bmp.Height };
            }
            outputBytes+=result.Bytes.Length;
            if(outputBytes>384L*1024*1024) throw new InvalidDataException("本键数使用的素材过多。");
            result.File=Slug(path)+"_"+(++serial)+".png"; loaded[path]=result; return result;
        }
        static string Slug(string path)
        {
            string s=Regex.Replace(Path.GetFileNameWithoutExtension(path),@"[^A-Za-z0-9_-]+","_").Trim('_');
            return s.Length>40 ? s.Substring(0,40) : (s.Length==0?"img":s);
        }
        public Picture File(string dir,string name)
        {
            var p=Read(Locate(dir,name)); if(p!=null) output[p.File]=p; return p;
        }
        public Picture Texture(Part part,string prop)
        {
            if(!part.Props.TryGetValue(prop,out var value)) return null;
            // A texture can be assigned as an indexed list to a group.
            var names=value.Text.Split('$');
            var name=names[Math.Min(value.Ordinal,names.Length-1)];
            return SpriteFile(value.Directory,name);
        }
        Picture SpriteFile(string dir,string name)
        {
            var p=Read(LocateSprite(dir,name));
            if(p!=null) output[p.File]=p;
            return p;
        }
        string LocateSprite(string dir,string name)
        {
            name=name.Trim().Trim('"','\'');
            if(name.Length==0) return null;
            if(!name.Contains("/") && !name.Contains("\\"))
            {
                if(Path.GetExtension(name)=="") name+=".png";
                string root=Archive.Resolve(Archive.Dir(mui.Entry),name);
                if(archive.HasOwn(root)) return root;
            }
            return Locate(dir,name);
        }
        readonly Dictionary<string,Picture> fitted=new Dictionary<string,Picture>();
        readonly Dictionary<Tuple<Series,int>,Series> coloredSeries=new Dictionary<Tuple<Series,int>,Series>();
        public void TintVisual(Visual visual,int rgb)
        {
            if(rgb==0xffffff || visual.Picture==null) return;
            if(visual.Series==null)
            {
                visual.Picture=Tint(visual.Picture,rgb);
                return;
            }
            var source=visual.Series;
            var key=Tuple.Create(source,rgb);
            if(!coloredSeries.TryGetValue(key,out var result))
            {
                result=new Series { Prefix="rgb_s"+(++serial)+"-", Start=source.Start,Playback=source.Playback };
                foreach(var frame in source.Items)
                {
                    var tinted=TintPixels(frame,rgb);
                    var image=new Picture { File=result.Prefix+(result.Start+result.Items.Count)+".png",
                        Bytes=tinted.Bytes,Width=tinted.Width,Height=tinted.Height,
                        LogicalSize=tinted.LogicalSize,LayoutBounds=tinted.LayoutBounds };
                    result.Items.Add(image);
                    output.Add(image.File,image);
                }
                coloredSeries.Add(key,result);
            }
            visual.Series=result;
            visual.Picture=result.Items[visual.Start-result.Start];
        }
        public Picture Tint(Picture pic,int rgb)
        {
            var result=TintPixels(pic,rgb);
            if(result!=null) output[result.File]=result;
            return result;
        }
        Picture TintPixels(Picture pic,int rgb)
        {
            if(pic==null || rgb==0xffffff) return pic;
            string key=pic.File+"/rgb/"+rgb.ToString("X6");
            if(fitted.TryGetValue(key,out var cached)) return cached;
            using(var bitmap=Decode(pic.Bytes,pic.File))
            {
                var data=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),
                    ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
                try
                {
                    var row=new byte[bitmap.Width*4];
                    int blue=rgb&255,green=(rgb>>8)&255,red=rgb>>16;
                    for(int y=0;y<bitmap.Height;y++)
                    {
                        var address=IntPtr.Add(data.Scan0,y*data.Stride);
                        Marshal.Copy(address,row,0,row.Length);
                        for(int x=0;x<row.Length;x+=4)
                        {
                            row[x]=(byte)((row[x]*blue+127)/255);
                            row[x+1]=(byte)((row[x+1]*green+127)/255);
                            row[x+2]=(byte)((row[x+2]*red+127)/255);
                        }
                        Marshal.Copy(row,0,address,row.Length);
                    }
                }
                finally { bitmap.UnlockBits(data); }
                var result=new Picture { File="rgb_"+(++serial)+".png",Width=pic.Width,Height=pic.Height,
                    Bytes=Encode(bitmap),LogicalSize=pic.LogicalSize,LayoutBounds=pic.LayoutBounds };
                fitted.Add(key,result);
                return result;
            }
        }
        public Picture StripTopTransparent(Picture pic,out double topFrac)
        {
            topFrac=0;
            if(pic==null || !ReverseSkin.DetectAndStripTopTransparent(pic.Bytes,out topFrac,out var stripped)) return pic;
            string key=pic.File+"/striptop";
            if(fitted.TryGetValue(key,out var prior)) return prior;
            using(var bmp=Decode(stripped,pic.File))
            {
                var result=new Picture { File="strip_"+(++serial)+".png",Width=bmp.Width,Height=bmp.Height,Bytes=stripped };
                fitted.Add(key,result);
                return result;
            }
        }
        public Picture TileForLane(Picture pic,int laneWidth)
        {
            // V's Key track is laid out in native pixels before scene scaling.
            // Match one complete tile to that width, including transparent edges.
            int width=Math.Max(1,Math.Min(2048,laneWidth));
            int height=(int)Math.Max(1,Math.Round((double)pic.Height*width/pic.Width));
            if(height>2048) { width=Math.Max(1,(int)Math.Round(width*(2048.0/height))); height=2048; }
            string key=pic.File+"/tile/"+width+"x"+height;
            if(fitted.TryGetValue(key,out var prior)) return prior;
            using(var src=Decode(pic.Bytes,pic.File))
            using(var bmp=new Bitmap(width,height,PixelFormat.Format32bppArgb))
            using(var g=Graphics.FromImage(bmp))
            using(var attr=new ImageAttributes())
            {
                attr.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(src,new Rectangle(0,0,width,height),0,0,src.Width,src.Height,GraphicsUnit.Pixel,attr);
                // Keep most joins inside the PNG. At atlas boundaries Unity samples the
                // neighbouring transparent texel when a repeated quad lands between rows.
                int repeats=Math.Min(16,Math.Max(1,1024/height));
                var strip=new Rectangle(0,0,width,height);
                using(var band=new Bitmap(width,height*repeats,PixelFormat.Format32bppArgb))
                using(var graphics=Graphics.FromImage(band))
                {
                    graphics.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    for(int n=0;n<repeats;n++)
                        graphics.DrawImage(bmp,new Rectangle(0,n*height,width,height),strip,GraphicsUnit.Pixel);
                    // Pre-flip vertically so Unity Tiled mode with top pivot and
                    // negative Y scale scrolls tiles downward from tail to head.
                    band.RotateFlip(RotateFlipType.RotateNoneFlipY);
                    var tile=new Picture { File="tile_"+(++serial)+".png",Width=width,Height=band.Height,Bytes=Encode(band) };
                output.Add(tile.File,tile); fitted.Add(key,tile); return tile;
                }
            }
        }
        public Picture FitNote(Picture pic,double widthRatio,double heightRatio)
        {
            if(widthRatio>=.997 && heightRatio>=.997) return pic;
            int w=Math.Max(pic.Width,(int)Math.Round(pic.Width/widthRatio));
            int h=Math.Max(pic.Height,(int)Math.Round(pic.Height/heightRatio));
            if(w==pic.Width && h==pic.Height) return pic;
            if((long)w*h>4194304 || w>4096 || h>4096) return pic;
            string key=pic.File+"/"+w+"x"+h;
            if(fitted.TryGetValue(key,out var previous)) return previous;
            using(var input=new MemoryStream(pic.Bytes))
            using(var src=new Bitmap(input))
            using(var bmp=new Bitmap(w,h,PixelFormat.Format32bppArgb))
            {
                // DrawImageUnscaled uses the PNG's physical DPI. Copy pixels so padding
                // never enlarges or clips artwork saved at a different resolution.
                var from=src.LockBits(new Rectangle(0,0,src.Width,src.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try
                {
                    var area=new Rectangle((w-src.Width)/2,(h-src.Height)/2,src.Width,src.Height);
                    var to=bmp.LockBits(area,ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                    try
                    {
                        var row=new byte[src.Width*4];
                        for(int y=0;y<src.Height;y++)
                        {
                            Marshal.Copy(IntPtr.Add(from.Scan0,y*from.Stride),row,0,row.Length);
                            Marshal.Copy(row,0,IntPtr.Add(to.Scan0,y*to.Stride),row.Length);
                        }
                    }
                    finally { bmp.UnlockBits(to); }
                }
                finally { src.UnlockBits(from); }
                var result=new Picture {File="note_"+(++serial)+".png",Width=w,Height=h,Bytes=Encode(bmp)};
                output.Add(result.File,result);fitted.Add(key,result);return result;
            }
        }
        readonly Dictionary<string,Picture> sheared=new Dictionary<string,Picture>();
        public void ApplySkew(Visual v,Module m,double ax,double ay)
        {
            if(v.Picture==null) return;
            var pic=v.Picture; double w=pic.RenderBounds.Width,h=pic.RenderBounds.Height;
            double scaleX=v.W*mui.SourceWidth/(100*w),scaleY=v.H*Mui.Height/(100*h);
            if(scaleX<=0 || scaleY<=0) return;
            // Raster coordinates are scaled separately by this module, so
            // conjugate the native screen-space shear by that display scale.
            double sx=Math.Tan(ax*Math.PI/180)*scaleY/scaleX;
            double sy=Math.Tan(ay*Math.PI/180)*scaleX/scaleY;
            int pivot=m.Pivot;
            double ox=w*(pivot%3)*.5,oy=h*(pivot/3)*.5;
            Func<double,double,PointF> transform=(x,y)=>new PointF((float)(x-ox-sx*(y-oy)),(float)(y-oy-sy*(x-ox)));
            var corners=new[]{transform(0,0),transform(w,0),transform(0,h),transform(w,h)};
            float left=(float)Math.Floor(corners.Min(t=>t.X)),top=(float)Math.Floor(corners.Min(t=>t.Y));
            int width=(int)Math.Ceiling(corners.Max(t=>t.X)-left),height=(int)Math.Ceiling(corners.Max(t=>t.Y)-top);
              if(width<1||height<1||width>4096||height>4096||(long)width*height>4194304)
              {
                  mui.Warn(m.Name+" 的倾斜图像超过位图尺寸限制，已保留原图。");
                  return;
              }
            Func<Picture,Picture> bake=sourcePic=>
            {
                string key=string.Join("|",sourcePic.File,ax,ay,pivot,v.FlipX,v.FlipY,width,height);
                if(sheared.TryGetValue(key,out var cached)) return cached;
                using(var input=new MemoryStream(sourcePic.Bytes))
                using(var source=new Bitmap(input))
                using(var canvas=new Bitmap(width,height,PixelFormat.Format32bppArgb))
                {
                    if(v.FlipX) source.RotateFlip(RotateFlipType.RotateNoneFlipX);
                    if(v.FlipY) source.RotateFlip(RotateFlipType.RotateNoneFlipY);
                    var points=corners.Take(3).Select(t=>new PointF(t.X-left,t.Y-top)).ToArray();
                    using(var g=Graphics.FromImage(canvas))
                    {
                        g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                        g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        g.DrawImage(source,points,new RectangleF(0,0,source.Width,source.Height),GraphicsUnit.Pixel);
                    }
                    var baked=new Picture { File="skew_"+(++serial)+".png",Width=width,Height=height,Bytes=Encode(canvas) };
                    sheared.Add(key,baked);return baked;
                }
            };
            if(v.Series==null) { v.Picture=bake(pic);output[v.Picture.File]=v.Picture; }
            else
            {
                var sequence=new Series { Prefix="skew_s"+(++serial)+"-",Start=v.Start,Playback=v.Series.Playback };
                for(int i=0;i<v.Count;i++)
                {
                    var baked=bake(v.Series.Items[v.Start-v.Series.Start+i]);
                    var alias=new Picture {File=sequence.Prefix+(v.Start+i)+".png",Width=width,Height=height,Bytes=baked.Bytes};
                    sequence.Items.Add(alias);output.Add(alias.File,alias);
                }
                v.Series=sequence;v.Picture=sequence.Items[0];
            }
            m.TranslatePixels(left*scaleX,-top*scaleY,mui.SourceWidth);
            m.Pivot=0;
            v.W*=width/w;v.H*=height/h;v.FlipX=v.FlipY=false;
        }
        public Series Frames(Part part,string property,bool animation=false)
        {
            if(!part.Props.TryGetValue(property,out var value)) return null;
            var spec=value.Text.Trim().Trim('"','\'');
            var match=Regex.Match(spec,@"^(.+)/(\d+)-(\d+)([~+]?)$");
            if(!match.Success) return null;
            if(!int.TryParse(match.Groups[2].Value,out int first)||!int.TryParse(match.Groups[3].Value,out int end)
               || end<first || end>999999 || end-first>1023) throw new InvalidDataException("不支持的帧范围：" + spec);
            string key=value.Directory+"/"+spec+(animation?"|animation":"");
            if(series.TryGetValue(key,out var cached)) return cached;
            var paths=new List<string>();
            for(int i=first;i<=end;i++)
            {
                var path=LocateSprite(value.Directory,match.Groups[1].Value+"-"+i+".png");
                if(path==null)
                {
                    if(!animation) { mui.Warn("缺少序列 " + spec + " 的第 " + i + " 帧。"); series[key]=null; return null; }
                    mui.Warn("缺少序列 "+spec+" 的第 "+i+" 帧。已保留帧时序，缺失帧沿用上一张图，开头缺失时留空。");
                }
                paths.Add(path);
            }
            var pictures=paths.Select(Read).ToArray();
            if(!pictures.Any(p=>p!=null)) { series[key]=null; return null; }
            if(animation) NormalizeFrameCanvas(pictures,spec);
            var exemplar=pictures.First(p=>p!=null);
            string modifier=match.Groups[4].Value;
            var s=new Series { Prefix=Slug(match.Groups[1].Value)+"_s"+(++serial)+"-", Start=first,
                Playback=modifier=="+"?FramePlayback.Loop:modifier=="~"?FramePlayback.HoldLast:FramePlayback.Once };
            Picture previous=null,blank=null;
            for(int i=0;i<pictures.Length;i++)
            {
                // StateAnimator retains one entry per index. A missing
                // SpriteFrame leaves the currently displayed sprite alone.
                if(pictures[i]!=null) previous=pictures[i];
                if(previous==null && blank==null)
                {
                    // A blank first slot must retain the dimensions used by Size().
                    using(var bitmap=new Bitmap(exemplar.Width,exemplar.Height,PixelFormat.Format32bppArgb))
                        blank=new Picture {Width=bitmap.Width,Height=bitmap.Height,Bytes=Encode(bitmap),
                            LogicalSize=exemplar.LogicalSize,LayoutBounds=exemplar.LayoutBounds};
                }
                var p=previous??blank;
                var alias=new Picture { File=s.Prefix+(first+i)+".png",Width=p.Width,Height=p.Height,Bytes=p.Bytes,
                    LogicalSize=p.LogicalSize,LayoutBounds=p.LayoutBounds };
                s.Items.Add(alias); output.Add(alias.File,alias);
            }
            series[key]=s; return s;
        }
        void NormalizeFrameCanvas(Picture[] pictures,string name)
        {
            var frames=pictures.Where(p=>p!=null).Distinct().ToArray();
            if(!frames.Any(p=>p.RenderBounds!=new RectangleF(0,0,p.LogicalWidth,p.LogicalHeight))) return;
            var first=frames[0];
            if(frames.Any(p=>p.LogicalWidth!=first.LogicalWidth || p.LogicalHeight!=first.LogicalHeight))
            {
                mui.Warn("序列 "+name+" 同时包含越界裁剪与不等原始尺寸，沿用首帧的显示范围。");
                return;
            }
            var canvas=frames.Select(p=>p.RenderBounds).Aggregate(RectangleF.Union);
            int densityX=frames.Max(p=>Math.Max(PixelDensity(p.RenderBounds.Left-canvas.Left,canvas.Width),
                (int)Math.Round(p.Width/p.RenderBounds.Width)));
            int densityY=frames.Max(p=>Math.Max(PixelDensity(p.RenderBounds.Top-canvas.Top,canvas.Height),
                (int)Math.Round(p.Height/p.RenderBounds.Height)));
            var normalized=new Dictionary<Picture,Picture>();
            foreach(var p in frames)
            {
                if(p.RenderBounds==canvas && p.Width==canvas.Width*densityX && p.Height==canvas.Height*densityY) continue;
                using(var source=Decode(p.Bytes,p.File))
                using(var image=PlacePixels(source,p.RenderBounds,canvas,densityX,densityY,p.File))
                    normalized[p]=new Picture {File=p.File,Width=image.Width,Height=image.Height,Bytes=Encode(image),
                        LogicalSize=new Size(p.LogicalWidth,p.LogicalHeight),LayoutBounds=canvas};
            }
            for(int i=0;i<pictures.Length;i++)
                if(pictures[i]!=null && normalized.TryGetValue(pictures[i],out var p)) pictures[i]=p;
        }
        public bool NormalizeFrameGroups(IList<Visual> groups,int pivot,bool pixelPivot,bool anchorEachFrame=false,
            double pixelAnchorX=0,double pixelAnchorY=0)
        {
            var first=groups[0].Picture;
            var frames=groups.SelectMany(v=>v.Series.Items.Skip(v.Start-v.Series.Start).Take(v.Count)).Distinct().ToArray();
            if(frames.All(p=>p.LogicalWidth==first.LogicalWidth && p.LogicalHeight==first.LogicalHeight &&
                p.RenderBounds==first.RenderBounds)) return false;

            string key=string.Join(";",groups.Select(v=>v.Series.Prefix+":"+v.Start+":"+v.Count))+
                ";"+pivot+";"+pixelPivot+";"+anchorEachFrame+";"+groups[0].FlipX+";"+groups[0].FlipY+";"+
                pixelAnchorX.ToString("R",CultureInfo.InvariantCulture)+";"+pixelAnchorY.ToString("R",CultureInfo.InvariantCulture);
            if(!placedFrames.TryGetValue(key,out var rebuilt))
            {
                double ax=pixelPivot?pixelAnchorX/first.LogicalWidth:(pivot%3)*.5;
                double ay=pixelPivot?pixelAnchorY/first.LogicalHeight:1-(pivot/3)*.5;
                if(groups[0].FlipX) ax=1-ax;
                if(groups[0].FlipY) ay=1-ay;
                var boxes=frames.ToDictionary(p=>p,p=>{
                    var bounds=p.RenderBounds;
                    // Judgments use a bottom-left child in a fixed wrapper.
                    // StateAnimator has no wrapper, so every new texture
                    // recalculates the original anchor from its own content size.
                    if(anchorEachFrame) bounds.X+=(float)((first.LogicalWidth-p.LogicalWidth)*ax);
                    bounds.Y+=(float)((first.LogicalHeight-p.LogicalHeight)*(anchorEachFrame?1-ay:1));
                    return bounds;
                });
                var canvas=boxes.Values.Aggregate(RectangleF.Union);
                if(!pixelPivot)
                {
                    // Keep a middle pivot fixed during the pop animation.
                    if(pivot%3==1)
                    {
                        float half=Math.Max(first.LogicalWidth*.5f-canvas.Left,canvas.Right-first.LogicalWidth*.5f);
                        canvas.X=first.LogicalWidth*.5f-half;canvas.Width=2*half;
                    }
                    if(pivot/3==1)
                    {
                        float half=Math.Max(first.LogicalHeight*.5f-canvas.Top,canvas.Bottom-first.LogicalHeight*.5f);
                        canvas.Y=first.LogicalHeight*.5f-half;canvas.Height=2*half;
                    }
                }
                int densityX=frames.Max(p=>Math.Max(PixelDensity(boxes[p].Left-canvas.Left,canvas.Width),
                    (int)Math.Round(p.Width/boxes[p].Width)));
                int densityY=frames.Max(p=>Math.Max(PixelDensity(boxes[p].Top-canvas.Top,canvas.Height),
                    (int)Math.Round(p.Height/boxes[p].Height)));
                try { CheckSize((int)Math.Round(canvas.Width*densityX),(int)Math.Round(canvas.Height*densityY),"frames"); }
                catch(InvalidDataException)
                {
                    mui.Warn("动画帧的共用绘制区域超过图集尺寸，沿用原显示区域。");
                    return false;
                }
                var rasters=new Dictionary<Picture,Picture>();
                rebuilt=new Series[groups.Count];
                for(int grade=0;grade<groups.Count;grade++)
                {
                    var visual=groups[grade];
                    string prefix=(anchorEachFrame?"effect_s":"judge_s")+(++serial)+"-";
                    var series=new Series{Prefix=prefix,Start=visual.Start,Playback=visual.Series.Playback};
                    rebuilt[grade]=series;
                    foreach(var frame in visual.Series.Items.Skip(visual.Start-visual.Series.Start).Take(visual.Count))
                    {
                        if(!rasters.TryGetValue(frame,out var packed))
                        {
                            using(var source=Decode(frame.Bytes,frame.File))
                            using(var image=PlacePixels(source,boxes[frame],canvas,densityX,densityY,frame.File))
                                packed=new Picture{ Bytes=Encode(image),Width=image.Width,Height=image.Height,
                                    LogicalSize=new Size(first.LogicalWidth,first.LogicalHeight),LayoutBounds=canvas };
                            rasters.Add(frame,packed);
                        }
                        var file=prefix+(series.Start+series.Items.Count)+".png";
                        var alias=new Picture{File=file,Bytes=packed.Bytes,Width=packed.Width,Height=packed.Height,
                            LogicalSize=packed.LogicalSize,LayoutBounds=packed.LayoutBounds};
                        series.Items.Add(alias);
                        output.Add(file,alias);
                    }
                }
                placedFrames.Add(key,rebuilt);
            }
            for(int grade=0;grade<groups.Count;grade++)
            {
                groups[grade].Series=rebuilt[grade];
                groups[grade].Picture=rebuilt[grade].Items[0];
            }
            return true;
        }
        public void Dispose() { foreach(var sheet in sheets.Values) sheet.Dispose(); }
    }
}
