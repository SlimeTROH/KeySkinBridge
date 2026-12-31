using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace KeySkin
{
    internal enum PreviewLayer { Background = 0, TrackBelow = 1, TrackAbove = 2, Foreground = 3 }
    internal enum PreviewRole { Decor, Judge, Combo, Score, Acc, Gauge, JudgeLine, KeyLight }

    internal sealed class PreviewElement
    {
        public PreviewLayer Layer;
        public PreviewRole Role;
        public int Order;
        public double X, Y, W, H;       // normalized 0..1 screen coords (center X, center Y, width, height)
        internal string ModuleName;
        internal bool Plane;
        public double Rotate;           // degrees
        public double Alpha = 1.0;      // 0..1
        public bool FlipX, FlipY;
        public BitmapSource Image;
        public BitmapSource[] Digits;   // 0..9 (+ 10='%', 11='.') for native sprite digits
        public double Spacing = 1.0;
        public string Text;
        public string ColorHex;
        public string FillHex;
        public double FontHeight;       // normalized 0..1 screen height
        public int Align = 1;           // 0=left, 1=center, 2=right
    }

    // Screen fractions, measured from the bottom-left. Image data is frozen on the
    // worker thread. No archive handles, Lua VM or GDI objects cross into the UI.
    internal sealed class PreviewLane
    {
        public double X, Y = .14, W, H = .054, TopX, TopY = 1, TopW, TopH = .054;
        public BitmapSource Tap, Head, Body, Tail, Key, KeyDown;
        public double KeyX, KeyY, KeyW, KeyH;
        public bool HasKeyRect;
        public bool Tiled;
        public double? Cut;
        public double MinBodyRatio;

        // Static previews use the frozen, decoded frames. Use the same alpha
        // threshold as the export, without any image reads while dragging.
        public void MeasureHold()
        {
            if (Body == null || Tap == null || Head == Tap) return;
            ShortHolds.Ink Ink(BitmapSource image)
            {
                if (image == null) return default;
                var src = image.Format == System.Windows.Media.PixelFormats.Bgra32 ? image :
                    new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                int width=src.PixelWidth, height=src.PixelHeight, peak=0;
                var pixels=new byte[width*height*4];
                src.CopyPixels(pixels,width*4,0);
                var alpha=new int[height];
                for (int y=0, i=3; y<height; y++)
                {
                    int sum=0;
                    for (int x=0; x<width; x++, i+=4) sum+=pixels[i];
                    alpha[y]=sum;
                    peak=Math.Max(peak,sum);
                }
                return ShortHolds.Bounds(alpha,peak);
            }
            MinBodyRatio=ShortHolds.Minimum(Ink(Tap),Ink(Head),Ink(Tail),1,1,1);
        }

        public double ShortenedEnd(double start, double end, double cut)
        {
            if (cut <= 0) return end;
            double span=Math.Max(.0001, Math.Abs(TopY-Y));
            double keep=MinBodyRatio*(H+(TopH-H)*start)/span;
            return Math.Max(start+keep,end-cut/(720*span));
        }

        public void Project(LegacyCamera camera, double x, double y, double w, double h,
                            double farX, double farY, double farW, double farH)
        {
            if (!camera.InDepthRange(y)) return;
            X = camera.X(x, y) / Mui.Width;
            Y = camera.Y(y) / Mui.Height;
            W = w * camera.Magnification(y) / Mui.Width;
            H = camera.SpriteHeight(y, h, .5) / Mui.Height;
            if (!camera.InDepthRange(farY)) farY = camera.UnprojectY(720);
            TopX = camera.X(farX, farY) / Mui.Width;
            TopY = camera.Y(farY) / Mui.Height;
            TopW = farW * camera.Magnification(farY) / Mui.Width;
            TopH = camera.SpriteHeight(farY, farH, .5) / Mui.Height;
        }
    }

    internal sealed class PreviewData
    {
        public string Title;
        public readonly PreviewLane[] Lanes;
        public readonly List<PreviewElement> Elements = new List<PreviewElement>();
        public int[] Modes;
        public int Keys => Lanes.Length;
        public double DetectedCut;
        public OsuSimOptions Saved;
        public PreviewElement SavedCover;
        public HudLayout Hud;
        public JudgeMode GradeMode;
        public double GradeX = 0.5, GradeY = 0.45, GradeWidth, GradeHeight;
        public double ComboX = 0.5, ComboY = 0.58;
        public OsuAnim[] SourceGrades;
        public bool Demo, UnlockedTrack, NonVertical;
        internal bool CanMoveTrack=>!NonVertical && TrackLayout.Straight(Lanes);
        internal TrackLayout SavedTrack;
        internal bool NeedsPlacement;
        internal double Span=>Lanes.Length<2?TrackRightX-TrackLeftX:
            TrackLayout.Extent(Lanes.Select(l=>l.X).ToArray(),Lanes[0].W,Lanes[Keys-1].W,TrackLeftX,TrackRightX,out _);
        public bool CustomTrackBackdrop;
        public bool KeysUnderNotes;
        public readonly List<double[]> OriginalHud = new List<double[]>();
        readonly Dictionary<string, BitmapSource> sprites = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        internal BitmapSource Cached(string file) => sprites.TryGetValue(file, out var image) ? image : null;

        public double TrackLeftX => Lanes.Length == 0 ? 0.3 : Lanes.Min(l => l.X - l.W * 0.5);
        public double TrackRightX => Lanes.Length == 0 ? 0.7 : Lanes.Max(l => l.X + l.W * 0.5);
        public double TrackCenterX => (TrackLeftX + TrackRightX) * 0.5;
        public double JudgeLineY => Lanes.Length == 0 ? 0.14 : Lanes.Average(l => l.Y);

        public PreviewData(int keys)
        {
            if (keys < 1 || keys > 18) throw new InvalidDataException("不支持此键数的预览。");
            double pitch = Math.Min(.095, .76 / keys);
            Lanes = Enumerable.Range(0, keys).Select(i => new PreviewLane
            {
                X = .5 + (i - (keys - 1) * .5) * pitch,
                TopX = .5 + (i - (keys - 1) * .5) * pitch,
                W = pitch,
                TopW = pitch
            }).ToArray();
            Modes = new[] { keys };
        }

        internal static PreviewData CreateDemo(int keys)
        {
            var d = new PreviewData(keys > 0 ? keys : 4)
            {
                Title = "示例皮肤",
                Modes = new[] { 4, 5, 6, 7, 8, 9, 10 },
                Demo = true
            };
            double left = d.TrackLeftX, right = d.TrackRightX, width = right - left, cx = d.TrackCenterX;
            // Stage borders & glow judgement line
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.TrackBelow, Role = PreviewRole.Decor, Order = 1, X = left - 0.003, Y = 0.5, W = 0.004, H = 1.0, FillHex = "#5A7696" });
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.TrackBelow, Role = PreviewRole.Decor, Order = 1, X = right + 0.003, Y = 0.5, W = 0.004, H = 1.0, FillHex = "#5A7696" });
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.TrackBelow, Role = PreviewRole.JudgeLine, Order = 5, X = cx, Y = 0.14, W = width, H = 0.006, FillHex = "#C85DE7CA" });
            // Demo pressed lane beam
            if (d.Lanes.Length >= 2)
            {
                var l2 = d.Lanes[1];
                d.Elements.Add(new PreviewElement { Layer = PreviewLayer.TrackBelow, Role = PreviewRole.KeyLight, Order = 4, X = l2.X, Y = 0.36, W = l2.W * 0.96, H = 0.44, FillHex = "#245DE7CA" });
            }
            // Demo progress bar (top) + HP gauge (top-left)
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Gauge, Order = 1, X = 0.34, Y = 0.996, W = 0.68, H = 0.007, FillHex = "#B05DE7CA" });
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Gauge, Order = 2, X = 0.125, Y = 0.945, W = 0.21, H = 0.022, FillHex = "#781B2536" });
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Gauge, Order = 3, X = 0.105, Y = 0.945, W = 0.165, H = 0.013, FillHex = "#D85DE7CA" });
            // Demo native gameplay HUD (Score / Acc / Combo / Judge)
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Score, Order = 10, X = 0.975, Y = 0.945, Align = 2, Text = "00964800", FontHeight = 0.042, ColorHex = "#E4ECFA" });
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Acc, Order = 11, X = 0.975, Y = 0.895, Align = 2, Text = "99.24%", FontHeight = 0.029, ColorHex = "#9EC4DC" });
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Combo, Order = 12, X = cx, Y = 0.59, Align = 1, Text = "128", FontHeight = 0.056, ColorHex = "#EEF3FF" });
            d.ComboX = cx; d.ComboY = 0.59;
            d.Elements.Add(new PreviewElement { Layer = PreviewLayer.Foreground, Role = PreviewRole.Judge, Order = 13, X = cx, Y = 0.44, Align = 1, Text = "BEST", FontHeight = 0.044, ColorHex = "#7BF2DF" });
            d.OriginalHud.Add(new[] { 0.975, 0.945 });
            d.OriginalHud.Add(new[] { 0.975, 0.895 });
            return d;
        }

        internal BitmapSource Image(byte[] bytes, string key = null)
        {
            if (bytes == null || bytes.Length == 0) return null;
            if (key != null && sprites.TryGetValue(key, out var image)) return image;
            try
            {
                using (var input = new MemoryStream(bytes, false))
                {
                    var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    var first = decoder.Frames[0];
                    int w = first.PixelWidth, h = first.PixelHeight;
                    if (w < 1 || h < 1 || (long)w * h > 48000000) return null;
                    input.Position = 0;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = input;
                    double scale = Math.Min(1, Math.Min(768d / w, 1536d / h));
                    bitmap.DecodePixelWidth = Math.Max(1, (int)(w * scale));
                    bitmap.DecodePixelHeight = Math.Max(1, (int)(h * scale));
                    bitmap.EndInit();
                    bitmap.Freeze();
                    if (key != null) sprites[key] = bitmap;
                    return bitmap;
                }
            }
            catch { return null; }
        }

        // DrawingContext uses normal alpha. Convert additive sprites before caching so
        // dark RGB pixels do not cover the lane or the other notes.
        internal BitmapSource Sprite(byte[] png, string key, bool additive)
        {
            if (png == null || png.Length == 0) return null;
            if (!additive) return Image(png, key);
            string id = "blend:" + key;
            if (sprites.TryGetValue(id, out var found)) return found;
            using (var bmp = Images.Decode(png, key))
            {
                MalodyToOsu.ConvertBlackBgToAlpha(bmp);
                return Image(Images.Encode(bmp), id);
            }
        }

        internal static void AnchorToCenter(int pivot, double ax, double ay, double w, double h, out double cx, out double cy)
        {
            int p = pivot >= 0 && pivot <= 8 ? pivot : 4;
            double col = (p % 3) * 0.5;
            double row = (p / 3) * 0.5;
            cx = ax + (0.5 - col) * w;
            cy = ay + (row - 0.5) * h;
        }

        internal static int PivotAlign(int pivot)
        {
            int col = (pivot >= 0 && pivot <= 8 ? pivot : 4) % 3;
            return col; // 0=left, 1=center, 2=right
        }

        public static PreviewData Load(Job job, double aspect, string stock, int pick = 0, JudgeMode gradeMode = JudgeMode.AutoDerive)
        {
            if (job == null) return CreateDemo(pick > 0 ? pick : 4);
            using (var ar = new Archive(job.Path, job.Format == SkinFormat.Malody4 ? stock : null, job.Format != SkinFormat.Malody4))
            {
                PreviewData result;
                int Choose(IEnumerable<int> modes)
                {
                    var values = modes.ToArray();
                    if (values.Length == 0) throw new InvalidDataException("找不到 Key 模式的入口。");
                    return values.Contains(pick) ? pick : values.Contains(4) ? 4 : values.First();
                }
                if (job.Format == SkinFormat.Malody4)
                {
                    var modes = ar.EntryPoints(aspect, _ => { });
                    int k = Choose(modes.Keys);
                    var doc = new Mui(ar, SmallHands.Original(ar,modes[k]), k, aspect);
                    result = new PreviewData(k) { Modes = modes.Keys.ToArray(), DetectedCut = doc.DeclaredLnCutPx };
                    using (var images = new Images(ar, doc)) result.ReadLegacy(doc, images);
                    result.Hud=HudLayout.FromMui(doc);
                    result.SavedTrack=TrackLayout.FromLegacy(ar.Text(modes[k]));
                    result.NeedsPlacement=result.SavedTrack!=null;
                }
                else if (job.Format == SkinFormat.MalodyV)
                {
                    string issue=null;
                    var entries = ar.VKeyEntries(message => issue=message).ToArray();
                    if (entries.Length==0) throw new InvalidDataException(issue ?? "找不到 info.asm。");
                    var modes = entries.Select(e=>e.Key).Distinct().OrderBy(k=>k).ToArray();
                    int wanted = Choose(modes);
                    result = ReverseSkin.ReadPreview(ar,entries.First(e=>e.Key==wanted).Value,aspect);
                    result.Modes = modes;
                }
                else
                {
                    var osu = new OsuSkin(ar, job.Name);
                    int k = Choose(osu.Mania.Keys);
                    result = new PreviewData(k) { Modes = osu.Mania.Keys.ToArray() };
                    try
                    {
                        var section = osu.Mania[k];
                        result.GradeMode = gradeMode;
                        result.GradeY = OsuToMalody.GradeY(section) / 720;
                        result.SourceGrades = OsuSim.JudgeSet(osu, section, gradeMode);
                    }
                    catch (InvalidDataException) { }
                    result.ReadMania(osu, osu.Mania[k], aspect);
                }
                if (!result.Lanes.Any(l => l.Tap != null || l.Head != null || l.Body != null))
                    throw new InvalidDataException("没有可显示的音符贴图。需要内置资源的皮肤请在高级设置中指定 skin.dll。");
                foreach (var lane in result.Lanes) lane.MeasureHold();
                result.Title = job.Name;
                return result;
            }
        }

        void ReadLegacy(Mui doc, Images images)
        {
            var camera = new LegacyCamera(doc.ThreeD ? doc.Angle : 0);
            double nx = Mui.Width / Math.Max(1.0, doc.SourceWidth);
            var translator = new Translate(doc, images, new Skin { Keys = Keys, SourceWidth = doc.SourceWidth });
            doc.NaturalExtent = (p,horizontal) => {
                var pic = images.Texture(p,"tex") ?? images.Frames(p,"frame",true)?.Items.FirstOrDefault();
                return pic == null ? 0 : horizontal ? pic.LogicalWidth : pic.LogicalHeight;
            };

            BitmapSource Pic(Part part, string slot)
            {
                var image = images.Texture(part, slot);
                return image == null ? null : Image(image.Bytes, image.File);
            }

            BitmapSource FirstFrame(Part part, string prop)
            {
                var seq = images.Frames(part, prop, true);
                if (seq != null && seq.Items.Count > 0)
                    return Image(seq.Items[0].Bytes, seq.Items[0].File);
                return null;
            }

            BitmapSource[] DigitSeq(Part part, string prop)
            {
                var seq = images.Frames(part, prop, true);
                if (seq == null || seq.Items.Count < 10) return null;
                var arr = new BitmapSource[seq.Items.Count];
                for (int i = 0; i < seq.Items.Count; i++)
                    arr[i] = Image(seq.Items[i].Bytes, seq.Items[i].File);
                return arr.Take(10).All(b => b != null) ? arr : null;
            }

            int noteZ = 10;
            for (int i = 0; i < Keys; i++)
            {
                var lane = Lanes[i];
                if (!doc.Parts.TryGetValue("note-" + (i + 1), out var p) || !p.Props.ContainsKey("pos") || !p.Props.ContainsKey("pos2"))
                {NonVertical=true; continue;}
                if(doc.ThreeD || Math.Abs(doc.Number(p,"rotate",0))%360>1) NonVertical=true;
                noteZ = (int)doc.Number(p, "zindex", 10);
                double x = doc.Coord(p, "pos2", true, lane.X * 1280), y = doc.Coord(p, "pos2", false, 100);
                double w = doc.Coord(p, "size2", true, doc.Coord(p, "size", true, lane.W * 1280));
                double h = doc.Coord(p, "size2", false, doc.Coord(p, "size", false, 40));
                double fx=doc.Coord(p,"pos",true,x),fy=doc.Coord(p,"pos",false,720);
                double fw=doc.Coord(p,"size",true,w),fh=doc.Coord(p,"size",false,h);
                if(!doc.ThreeD)
                {
                    var tex=images.Texture(p,"tex");
                    int anchor=p.Props.ContainsKey("anchor")?doc.GridAnchor(p):4;
                    double ax=(anchor%3)*.5,ay=1-(anchor/3)*.5;
                    if(tex!=null && Mui.PixelAnchor(p,out var px,out var py))
                    { ax=px/(double)tex.Width;ay=py/(double)tex.Height; }
                    if(tex!=null && !p.Props.ContainsKey("size"))
                    {
                        fw=tex.Width*1280/doc.SourceWidth;fh=tex.Height;
                        if(!p.Props.ContainsKey("size2")) {w=fw;h=fh;}
                    }
                    x+=(.5-ax)*w;y+=(.5-ay)*h;fx+=(.5-ax)*fw;fy+=(.5-ay)*fh;
                }
                lane.Project(camera,x,y,w,h,fx,fy,fw,fh);
                lane.Tap = Pic(p, "tex");
                lane.Head = Pic(p, "tex5") ?? lane.Tap;
                lane.Body = Pic(p, "tex2");
                lane.Tail = Pic(p, "tex3");
                lane.Tiled = doc.Number(p, "type", 1) >= 3;
                if (doc.Parts.TryGetValue("key-" + (i + 1), out var key))
                {
                    lane.Key = Pic(key, "tex") ?? FirstFrame(key, "frame");
                    lane.KeyDown = Pic(key, "tex2") ?? FirstFrame(key, "frame2") ?? lane.Key;
                    int kz = (int)doc.Number(key, "zindex", 5);
                    if (kz < noteZ) KeysUnderNotes = true;
                    if (TryLegacyBox(doc, key, lane.Key, camera, nx, kz, out double kcx, out double kcy, out double kw, out double kh))
                    {
                        lane.KeyX = kcx; lane.KeyY = kcy; lane.KeyW = kw; lane.KeyH = kh; lane.HasKeyRect = true;
                    }
                }
            }

            int sampleLane = Math.Min(Keys, 2);
            int order = 0;
            foreach (var p in doc.Parts.Values.OrderBy(pt => doc.Number(doc.DrawRoot(pt), "zindex", 0)))
            {
                order++;
                string nm = p.Name ?? "";
                string low = nm.ToLowerInvariant();
                if (low.StartsWith("note-") || low.StartsWith("key-") || low.StartsWith("touch") ||
                    low.StartsWith("sound") || low.StartsWith("audio") || low == "hit-fast" || low == "hit-slow")
                    continue;
                if (Regex.IsMatch(low, @"^(?:hit|hitl|press)-(\d+)$"))
                {
                    int ln = int.Parse(Regex.Match(low, @"(\d+)$").Groups[1].Value);
                    if (ln != sampleLane) continue;
                }

                int z = (int)doc.Number(doc.DrawRoot(p), "zindex", 0);
                var layer = z <= 0 ? PreviewLayer.Background : z < noteZ ? PreviewLayer.TrackBelow : z < 99 ? PreviewLayer.TrackAbove : PreviewLayer.Foreground;
                double alpha = Math.Max(0, Math.Min(100, doc.Number(p, "opacity", 100))) / 100.0;
                double rot = doc.Number(p, "rotate", 0);

                // Native scores & combo
                if (low == "score-combo" || low == "score-score" || low == "score-acc")
                {
                    var role = low == "score-combo" ? PreviewRole.Combo : low == "score-score" ? PreviewRole.Score : PreviewRole.Acc;
                    double ax = doc.Coord(p, "pos", true) / Mui.Width;
                    double ay = doc.Coord(p, "pos", false) / Mui.Height;
                    double fh = Math.Max(0.018, Math.Min(0.14, doc.Coord(p, "fsize", false, role == PreviewRole.Combo ? 42 : 24) / Mui.Height));
                    int anchor = doc.GridAnchor(p);
                    var digits = DigitSeq(p, "frame");
                    string txt = role == PreviewRole.Combo ? "128" : role == PreviewRole.Score ? "00964800" : "99.24%";
                    if (role == PreviewRole.Score || role == PreviewRole.Acc)
                        OriginalHud.Add(new[] { ax, ay });
                    else if (role == PreviewRole.Combo)
                    { ComboX = ax; ComboY = ay; }
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.Foreground,
                        Role = role,
                        Order = order,
                        X = ax,
                        Y = ay,
                        FontHeight = fh,
                        Digits = digits,
                        Text = txt,
                        ColorHex = CleanHex(p.Get("color")) ?? "#EEF3FF",
                        Align = PivotAlign(anchor),
                        Alpha = alpha > 0.05 ? alpha : 1.0
                    });
                    continue;
                }

                // Native judge
                if (low == "judge-1" || low == "judge")
                {
                    var bmp = FirstFrame(p, "frame") ?? FirstFrame(p, "frame1") ?? Pic(p, "tex");
                    if (bmp != null && TryLegacyBox(doc, p, bmp, camera, nx, z, out double cx, out double cy, out double w, out double h))
                    {
                        GradeX = cx; GradeY = cy;
                        Elements.Add(new PreviewElement
                        {
                            Layer = PreviewLayer.Foreground,
                            Role = PreviewRole.Judge,
                            Order = order,
                            X = cx, Y = cy, W = w, H = h,
                            Image = bmp,
                            Alpha = alpha > 0.05 ? alpha : 1.0,
                            Rotate = rot
                        });
                    }
                    continue;
                }

                // Measure bar
                if (low == "bar")
                {
                    var bmp = Pic(p, "tex");
                    double bw = doc.Coord(p, "size2", true, doc.Coord(p, "size", true, (TrackRightX - TrackLeftX) * Mui.Width)) / Mui.Width;
                    double bh = Math.Max(0.002, doc.Coord(p, "size2", false, doc.Coord(p, "size", false, 2)) / Mui.Height);
                    foreach (double bt in new[] { 0.38, 0.72 })
                        Elements.Add(new PreviewElement
                        {
                            Layer = PreviewLayer.TrackBelow,
                            Role = PreviewRole.Decor,
                            Order = order,
                            X = TrackCenterX, Y = bt, W = bw, H = bh,
                            Image = bmp,
                            FillHex = bmp == null ? "#55FFFFFF" : null,
                            Alpha = 0.65
                        });
                    continue;
                }

                if (alpha <= 0.01) continue;
                int ptype = (int)doc.Number(p, "type", 0);
                BitmapSource img = null;
                string fillHex = null;
                var v = translator.PreviewSprite(p, camera, out var placement);
                double pcx, pcy, pw, ph;
                bool fx = false, fy = false;
                if (v != null)
                {
                    img = Sprite(v.Picture.Bytes, v.Picture.File, v.Blend == 1 || v.Blend == 2);
                    if (img == null || placement.X == -1000) continue;
                    pw = v.W / 100;
                    ph = v.H / 100;
                    AnchorToCenter(placement.Pivot, placement.X / 100, placement.Y / 100, pw, ph, out pcx, out pcy);
                    rot = -placement.Rotate;
                    fx = v.FlipX;
                    fy = v.FlipY;
                }
                else
                {
                    if (ptype != 2 || !TryLegacyBox(doc, p, null, camera, nx, z, out pcx, out pcy, out pw, out ph)) continue;
                    fillHex = CleanHex(p.Get("color")) ?? "#000000";
                }
                if (pw < 0.0005 || ph < 0.0005) continue;

                var elemRole = (low.StartsWith("hp") || low.StartsWith("life") || low == "progress") ? PreviewRole.Gauge
                    : Regex.IsMatch(low, @"^(?:hit|hitl|press)-") ? PreviewRole.KeyLight
                    : PreviewRole.Decor;
                if (layer == PreviewLayer.Background || layer == PreviewLayer.TrackBelow) CustomTrackBackdrop = true;
                Elements.Add(new PreviewElement
                {
                    Layer = layer,
                    Role = elemRole, ModuleName=nm,
                    Order = order,
                    X = pcx, Y = pcy, W = pw, H = ph,
                    Image = img,
                    FillHex = fillHex,
                    Alpha = elemRole == PreviewRole.KeyLight ? Math.Min(alpha, 0.85) : alpha,
                    Rotate = rot,
                    FlipX = fx,
                    FlipY = fy
                });
            }
        }

        static bool TryLegacyBox(Mui doc, Part p, BitmapSource bmp, LegacyCamera camera, double nx, int z,
            out double cx, out double cy, out double w, out double h)
        {
            cx = cy = w = h = 0;
            if (!p.Props.ContainsKey("pos") && !p.Props.ContainsKey("size")) return false;
            double ax = doc.Coord(p, "pos", true, Mui.Width * 0.5);
            double ay = doc.Coord(p, "pos", false, Mui.Height * 0.5);
            double pw = doc.Coord(p, "size", true, 0);
            double ph = doc.Coord(p, "size", false, 0);
            if (pw == 0 && ph == 0 && bmp != null) { pw = bmp.PixelWidth * nx; ph = bmp.PixelHeight; }
            else if (pw == 0 && bmp != null && bmp.PixelHeight > 0) pw = Math.Abs(ph) * bmp.PixelWidth / bmp.PixelHeight * nx;
            else if (ph == 0 && bmp != null && bmp.PixelWidth > 0) ph = Math.Abs(pw) * bmp.PixelHeight / bmp.PixelWidth / nx;
            pw = Math.Abs(pw); ph = Math.Abs(ph);
            if (pw <= 0.1 || ph <= 0.1) return false;

            int anchor = doc.GridAnchor(p);
            AnchorToCenter(anchor, ax, ay, pw, ph, out double x720, out double y720);
            if (doc.ThreeD && z >= 1 && z <= 98 && camera.InDepthRange(y720))
            {
                double sx = camera.X(x720, y720);
                double sy = camera.Y(y720);
                double sw = pw * camera.Magnification(y720);
                double sh = camera.SpriteHeight(y720, ph, .5);
                cx = sx / Mui.Width; cy = sy / Mui.Height; w = sw / Mui.Width; h = sh / Mui.Height;
            }
            else
            {
                cx = x720 / Mui.Width; cy = y720 / Mui.Height; w = pw / Mui.Width; h = ph / Mui.Height;
            }
            return true;
        }

        void ReadMania(OsuSkin osu, OsuManiaSection m, double aspect)
        {
            double width = 720 * aspect;
            NonVertical=m.SplitStages;
            var layout = OsuToMalody.Layout(osu, m, width);
            bool animated = false;
            KeysUnderNotes = m.KeysUnderNotes;
            CustomTrackBackdrop = true;
            double hitY = layout.Hit;
            double hitYFromBottom = m.UpsideDown ? (720 - hitY) : hitY;
            double stageLeft = layout.Lefts[0];
            double stageRight = layout.Lefts[Keys - 1] + layout.Widths[Keys - 1];
            double stageW = stageRight - stageLeft;
            int order = 0;

            // 1. Per-lane column backgrounds (Colour1..N)
            for (int i = 0; i < Keys; i++)
            {
                var bg = m.GetColour("Colour" + (i + 1), OsuColor.Black);
                double a = bg.ManiaOpacity / 100.0;
                if (a <= 0) continue;
                Elements.Add(new PreviewElement
                {
                    Layer = PreviewLayer.TrackBelow,
                    Role = PreviewRole.Decor,
                    Order = ++order,
                    X = layout.Centers[i] / width,
                    Y = 0.5,
                    W = layout.Widths[i] / width,
                    H = 1.0,
                    FillHex = bg.HexRgb,
                    Alpha = a
                });
            }

            // 2. Column divider lines
            var lineCol = m.GetColour("ColourColumnLine", OsuColor.White);
            double lineAlpha = lineCol.ManiaOpacity / 100.0;
            if (lineAlpha > 0)
            {
                double lineH = Math.Max(0, 720 - hitYFromBottom);
                double lineCy = m.UpsideDown ? (lineH * 0.5) : (hitYFromBottom + lineH * 0.5);
                for (int i = 0; i <= Keys; i++)
                {
                    double lwRaw = i < m.ColumnLineWidth.Length ? m.ColumnLineWidth[i] : 2;
                    if (lwRaw <= 0) continue;
                    double lw = Math.Max(0.75, lwRaw * 0.740 * OsuSkin.Unit768To720);
                    double lx = i < Keys ? layout.Lefts[i] : stageRight;
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.TrackBelow,
                        Role = PreviewRole.Decor,
                        Order = ++order,
                        X = lx / width,
                        Y = lineCy / 720,
                        W = lw / width,
                        H = lineH / 720,
                        FillHex = lineCol.HexRgb,
                        Alpha = lineAlpha
                    });
                }
            }

            // 3. StageLeft / StageRight edges
            void AddEdge(string custom, string def, double edgeX, bool isLeft)
            {
                var anim = osu.ResolveAnimation(custom, def, allowAnim: false);
                if (anim.IsAllTransparent || anim.First == null) return;
                double w720 = anim.First.DisplayWidth * OsuSkin.Unit768To720;
                if (w720 <= 0.5) return;
                var bmp = Image(anim.First.PngBytes, "edge:" + anim.First.SourcePath);
                if (bmp == null) return;
                Elements.Add(new PreviewElement
                {
                    Layer = PreviewLayer.TrackBelow,
                    Role = PreviewRole.Decor,
                    Order = ++order,
                    X = (isLeft ? edgeX - w720 * 0.5 : edgeX + w720 * 0.5) / width,
                    Y = 0.5,
                    W = w720 / width,
                    H = 1.0,
                    Image = bmp
                });
            }
            AddEdge(m.GetImage("StageLeft"), "mania-stage-left", stageLeft, true);
            AddEdge(m.GetImage("StageRight"), "mania-stage-right", stageRight, false);

            // 4. StageHint & JudgementLine
            var hintAnim = osu.ResolveAnimation(m.GetImage("StageHint"), "mania-stage-hint", allowAnim: false);
            if (!hintAnim.IsAllTransparent && hintAnim.First != null)
            {
                var hs = hintAnim.First;
                double hintH = Math.Max(1.5, hs.DisplayHeight * OsuSkin.StageHintScaleY * OsuSkin.Unit768To720);
                var bmp = Image(hs.PngBytes, "hint:" + hs.SourcePath);
                if (bmp != null)
                {
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.TrackBelow,
                        Role = PreviewRole.JudgeLine,
                        Order = ++order,
                        X = (stageLeft + stageW * 0.5) / width,
                        Y = hitY / 720,
                        W = stageW / width,
                        H = hintH / 720,
                        Image = bmp,
                        FlipY = m.UpsideDown
                    });
                }
            }
            if (m.ShowJudgementLine)
            {
                var jl = m.GetColour("ColourJudgementLine", OsuColor.White).DisallowZeroAlpha();
                Elements.Add(new PreviewElement
                {
                    Layer = PreviewLayer.TrackBelow,
                    Role = PreviewRole.JudgeLine,
                    Order = ++order,
                    X = (stageLeft + stageW * 0.5) / width,
                    Y = hitY / 720,
                    W = stageW / width,
                    H = Math.Max(1.5, OsuSkin.Unit768To720) / 720,
                    FillHex = jl.HexRgb,
                    Alpha = 0.92
                });
            }

            // 5. Measure barlines
            double barH = m.BarlineHeight * OsuSkin.Unit768To720;
            if (barH > 0.05)
            {
                var barCol = m.GetColour("ColourBarline", OsuColor.White);
                if (barCol.A > 0)
                    foreach (double bt in new[] { 0.42, 0.76 })
                        Elements.Add(new PreviewElement
                        {
                            Layer = PreviewLayer.TrackBelow,
                            Role = PreviewRole.Decor,
                            Order = ++order,
                            X = (stageLeft + stageW * 0.5) / width,
                            Y = bt,
                            W = stageW / width,
                            H = Math.Max(1.0, barH) / 720,
                            FillHex = barCol.HexRgb,
                            Alpha = (barCol.A / 255.0) * 0.7
                        });
            }

            // 6. Notes & Keys (exact osu! sizing + pressed key sample on lane 2)
            for (int i = 0; i < Keys; i++)
            {
                var note = OsuToMalody.LoadNote(osu, m, layout, i, ref animated);
                var lane = Lanes[i];
                lane.X = lane.TopX = layout.Centers[i] / width;
                lane.W = lane.TopW = layout.Widths[i] / width;
                lane.H = lane.TopH = note.Height / 720;
                lane.Y = (hitY + note.Height * (m.UpsideDown ? -.5 : .5)) / 720;
                lane.TopY = m.UpsideDown ? 0 : 1;
                lane.Tap = Image(note.Tap);
                lane.Body = Image(note.Body);
                lane.Head = Image(note.Head);
                lane.Tail = Image(note.Tail);
                lane.Tiled = note.Tiled;
                lane.Cut = note.SourceCut;
                DetectedCut = Math.Max(DetectedCut, note.SourceCut);

                if (OsuToMalody.LoadKey(osu, m, i, out var up, out var down, out double keyH))
                {
                    lane.Key = Image(up);
                    lane.KeyDown = Image(down);
                    lane.KeyX = lane.X;
                    lane.KeyW = lane.W;
                    lane.KeyH = keyH / 720;
                    lane.KeyY = m.UpsideDown ? (1.0 - lane.KeyH * 0.5) : (lane.KeyH * 0.5);
                    lane.HasKeyRect = lane.KeyH > 0.005;
                }
            }

            // 7. Sample lane StageLight + LightingN glow
            int sampleIdx = Math.Min(Keys - 1, 1);
            var lightAnim = osu.ResolveAnimation(m.GetImage("StageLight"), "mania-stage-light", firstOnly: true);
            if (!lightAnim.IsAllTransparent && lightAnim.First != null)
            {
                var tint = m.GetColour("ColourLight" + (sampleIdx + 1), OsuColor.White).DisallowZeroAlpha();
                var tinted = OsuSkin.TintPng(lightAnim.First.PngBytes, tint);
                var bmp = Image(tinted);
                if (bmp != null)
                {
                    double lightY = (480.0 - m.LightPosition) * OsuSkin.Unit480To720;
                    if (m.UpsideDown) lightY = 720 - lightY;
                    double lh = Math.Max(4, lightAnim.First.DisplayHeight * OsuSkin.Unit768To720);
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.TrackBelow,
                        Role = PreviewRole.KeyLight,
                        Order = ++order,
                        X = layout.Centers[sampleIdx] / width,
                        Y = (m.UpsideDown ? (lightY - lh * 0.5) : (lightY + lh * 0.5)) / 720,
                        W = layout.Widths[sampleIdx] / width,
                        H = lh / 720,
                        Image = bmp,
                        FlipY = m.UpsideDown,
                        Alpha = 0.85
                    });
                }
            }

            var hitN = osu.ResolveAnimation(m.GetImage("LightingN"), "lightingN", firstOnly: true);
            if (hitN.IsAllTransparent) hitN = osu.ResolveAnimation(m.GetImage("LightingL"), "lightingL", firstOnly: true);
            if (!hitN.IsAllTransparent && hitN.First != null)
            {
                var bmp = Sprite(hitN.First.PngBytes, "hitn:" + hitN.First.SourcePath, true);
                if (bmp != null)
                {
                    double sc = m.ExplosionScale(sampleIdx, osu.Version) * layout.Fit;
                    double hw = hitN.First.DisplayWidth * OsuSkin.Unit768To720 * sc;
                    double hh = hitN.First.DisplayHeight * OsuSkin.Unit768To720 * sc;
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.TrackAbove,
                        Role = PreviewRole.KeyLight,
                        Order = ++order,
                        X = layout.Centers[sampleIdx] / width,
                        Y = hitY / 720,
                        W = hw / width,
                        H = hh / 720,
                        Image = bmp,
                        Alpha = 0.85
                    });
                }
            }

            // 8. StageBottom foreground
            var bottomAnim = osu.ResolveAnimation(m.GetImage("StageBottom"), "mania-stage-bottom", firstOnly: true);
            if (!bottomAnim.IsAllTransparent && bottomAnim.First != null)
            {
                var bs = bottomAnim.First;
                var bmp = Image(bs.PngBytes, "bot:" + bs.SourcePath);
                if (bmp != null)
                {
                    double bw = bs.DisplayWidth * OsuSkin.StableScale * OsuSkin.Unit768To720 * layout.Fit;
                    double bh = bs.DisplayHeight * OsuSkin.StableScale * OsuSkin.Unit768To720 * layout.Fit;
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.TrackAbove,
                        Role = PreviewRole.Decor,
                        Order = ++order,
                        X = 0.5,
                        Y = m.UpsideDown ? (1.0 - bh * 0.5 / 720) : (bh * 0.5 / 720),
                        W = bw / width,
                        H = bh / 720,
                        Image = bmp,
                        FlipY = m.UpsideDown
                    });
                }
            }

            // 9. HP Scorebar (top-left)
            var sbCol = osu.ResolveAnimation(null, "scorebar-colour", firstOnly: true).First;
            var sbBg = osu.LoadSprite("scorebar-bg");
            if (sbBg != null && !sbBg.IsTransparent && sbBg.DisplayHeight < 480)
            {
                var bmp = Image(sbBg.PngBytes, "sbbg:" + sbBg.SourcePath);
                if (bmp != null)
                {
                    double bw = sbBg.DisplayWidth * OsuSkin.Unit768To720;
                    double bh = sbBg.DisplayHeight * OsuSkin.Unit768To720;
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.Foreground,
                        Role = PreviewRole.Gauge,
                        Order = ++order,
                        X = bw * 0.5 / width,
                        Y = 1.0 - bh * 0.5 / 720,
                        W = bw / width,
                        H = bh / 720,
                        Image = bmp
                    });
                }
            }
            if (sbCol != null && !sbCol.IsTransparent)
            {
                var bmp = Image(sbCol.PngBytes, "sbcol:" + sbCol.SourcePath);
                if (bmp != null)
                {
                    double fw = Math.Min(width * 0.35, sbCol.DisplayWidth * OsuSkin.Unit768To720);
                    double fh = Math.Min(48, sbCol.DisplayHeight * OsuSkin.Unit768To720);
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.Foreground,
                        Role = PreviewRole.Gauge,
                        Order = ++order,
                        X = (14 + fw * 0.42) / width,
                        Y = 1.0 - (12 + fh * 0.5) / 720,
                        W = fw * 0.84 / width,
                        H = fh / 720,
                        Image = bmp
                    });
                }
            }

            // 10. Real Score / Acc / Combo digits + Native Judge
            BitmapSource[] LoadOsuDigits(string prefix, bool acc)
            {
                int n = acc ? 12 : 10;
                var arr = new BitmapSource[n];
                for (int d = 0; d < 10; d++)
                {
                    var sp = osu.LoadSprite(prefix + "-" + d);
                    if (sp == null) return null;
                    arr[d] = Image(sp.PngBytes, "dig:" + sp.SourcePath);
                    if (arr[d] == null) return null;
                }
                if (acc)
                {
                    var pct = osu.LoadSprite(prefix + "-percent");
                    var dot = osu.LoadSprite(prefix + "-dot");
                    if (pct == null || dot == null) return null;
                    arr[10] = Image(pct.PngBytes, "dig:" + pct.SourcePath);
                    arr[11] = Image(dot.PngBytes, "dig:" + dot.SourcePath);
                }
                return arr;
            }

            var scoreDigs = LoadOsuDigits(osu.ScorePrefix, false);
            var accDigs = LoadOsuDigits(osu.ScorePrefix, true);
            var comboDigs = LoadOsuDigits(osu.ComboPrefix, false) ?? scoreDigs;
            double comboY = (m.UpsideDown ? m.ComboPosition : 480 - m.ComboPosition) * OsuSkin.Unit480To720 / 720;
            comboY = Math.Max(0.08, Math.Min(0.92, comboY));

            Elements.Add(new PreviewElement
            {
                Layer = PreviewLayer.Foreground,
                Role = PreviewRole.Score,
                Order = ++order,
                X = 0.985, Y = 0.955, Align = 2,
                Digits = scoreDigs,
                Text = "00964800",
                FontHeight = 0.040,
                ColorHex = "#E4ECFA"
            });
            Elements.Add(new PreviewElement
            {
                Layer = PreviewLayer.Foreground,
                Role = PreviewRole.Acc,
                Order = ++order,
                X = 0.985, Y = 0.905, Align = 2,
                Digits = accDigs,
                Text = "99.24%",
                FontHeight = 0.028,
                ColorHex = "#A7CEE6"
            });
            OriginalHud.Add(new[] { 0.985, 0.955 });
            OriginalHud.Add(new[] { 0.985, 0.905 });

            ComboX = (stageLeft + stageW * 0.5) / width;
            ComboY = comboY;
            Elements.Add(new PreviewElement
            {
                Layer = PreviewLayer.Foreground,
                Role = PreviewRole.Combo,
                Order = ++order,
                X = ComboX,
                Y = ComboY,
                Align = 1,
                Digits = comboDigs,
                Text = "128",
                FontHeight = 0.056,
                ColorHex = "#F4F6FF"
            });

            if (SourceGrades != null && SourceGrades[0]?.First != null && !SourceGrades[0].First.IsTransparent)
            {
                OsuSim.GradeSize(SourceGrades[0], width, out double gw, out double gh);
                var jbmp = Image(SourceGrades[0].First.PngBytes, "srcj0:" + SourceGrades[0].First.SourcePath);
                if (jbmp != null)
                {
                    GradeX = (stageLeft + stageW * 0.5) / width;
                    Elements.Add(new PreviewElement
                    {
                        Layer = PreviewLayer.Foreground,
                        Role = PreviewRole.Judge,
                        Order = ++order,
                        X = GradeX,
                        Y = GradeY,
                        W = gw / 100.0,
                        H = gh / 100.0,
                        Image = jbmp
                    });
                }
            }
        }

        static string CleanHex(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var m = Regex.Match(raw.Trim(), @"^#?([a-fA-F0-9]{6})(?:[a-fA-F0-9]{2})?$");
            return m.Success ? "#" + m.Groups[1].Value.ToUpperInvariant() : null;
        }
    }

    internal sealed partial class ReverseSkin
    {
        public static PreviewData ReadPreview(Archive ar, string entry, double aspect)
        {
            var parsed = new VMsg(ar.Read(entry, 16 << 20));
            var skin = new ReverseSkin(ar, entry, aspect, 0, for4xRuntime: false, parsed: parsed);
            var data = new PreviewData(skin.Keys) { DetectedCut = skin.SourceLnCutPx, Hud=HudLayout.FromV(parsed,aspect) };
            var saved = new OsuSimOptions();
            if (OsuSim.TryReadFromVAsm(parsed, saved, out double cut))
            {
                data.Saved = saved;
                data.SourceGrades = OsuSim.SavedGrades(ar, Archive.Dir(entry), parsed);
            }
            var judges = parsed.All(3).Where(m => m.I(1) == (int)Usage.Judge).ToArray();
            if (judges.Length == 1)
            {
                OsuSim.JudgeCenter(judges[0], aspect, out var cx, out var cy);
                data.GradeX = cx / 100;
                data.GradeY = cy / 100;
            }
            if (cut >= 0) data.DetectedCut = cut;
            data.NonVertical=skin.ThreeD || skin.KeyMeta.I(3)!=0;
            data.SavedTrack=skin.Placement;
            skin.FillPreview(data);
            return data;
        }

        void FillPreview(PreviewData preview)
        {
            // When either lock is off V can use local player settings instead.
            preview.UnlockedTrack = KeyMeta.I(1) == 0 && (KeyMeta.I(6) == 0 || KeyMeta.I(7) == 0);
            var notes = Modules.Where(m => m.I(1) == 1).ToArray();
            var paths = NoteList(NoteLiteral("paths")).Take(Keys).ToArray();
            string tiles = NoteLiteral("tiledLanes"), bodies = NoteLiteral("legacyBodies");
            if (tiles.Length == 0) tiles = NoteLiteral("lanes", s => s.Contains("=true") && !s.Contains("tap="));
            var cam = new LegacyCamera(ThreeD ? Angle : 0);

            BitmapSource Pic(VMsg image)
            {
                if (image == null) return null;
                string file = ImagePath(image);
                if (string.IsNullOrEmpty(file)) return null;
                bool blend = image.I(19) == 1;
                return preview.Cached(blend ? "blend:" + file : file) ?? preview.Sprite(ReadSource(file), file, blend);
            }

            BitmapSource PicPath(string file)
            {
                if (string.IsNullOrEmpty(file)) return null;
                return preview.Cached(file) ?? preview.Image(ReadSource(file), file);
            }

            // 1. Notes geometry & sprites
            for (int i = 0; i < Keys; i++)
            {
                var lane = preview.Lanes[i];
                int n = i + 1;
                var tap = NoteImages(SelectNote(notes, n, false)).FirstOrDefault();
                var hold = NoteImages(SelectNote(notes, n, true));
                lane.Tap = Pic(tap);
                lane.Head = Pic(hold.FirstOrDefault()) ?? lane.Tap;
                lane.Body = Pic(hold.ElementAtOrDefault(1));
                lane.Tail = Pic(hold.ElementAtOrDefault(2));
                var body = NoteNumbers(NoteRow(bodies, n), 5);
                lane.Tiled = NoteRow(tiles, n) == "true" || body != null && body[0] >= 3;
                var p = i < paths.Length ? NoteNumbers(paths[i], 10) : null;
                if (p != null)
                    lane.Project(cam, (p[0]+p[8]*p[4])*1280,(p[1]+p[9]*p[5])*720,p[4]*1280,p[5]*720,(p[2]+p[8]*p[6])*1280,(p[3]+p[9]*p[7])*720,p[6]*1280,p[7]*720);
                else
                {
                    double offset = n - (Keys + 1) * .5;
                    lane.W = NoteTrackWidth(JudgeY) / Width;
                    lane.TopW = NoteTrackWidth(720) / Width;
                    lane.Y = JudgeY / 720;
                    double center=TrackOrigin/Width;
                    lane.X = center + offset * lane.W;
                    lane.TopX = center + offset * lane.TopW;
                    double mult = NoteMultiplier(tap ?? hold.FirstOrDefault());
                    lane.H = cam.SpriteHeight(cam.UnprojectY(JudgeY), NotePlaneHeight(JudgeY, mult), .5) / 720;
                    lane.TopH = cam.SpriteHeight(cam.UnprojectY(720), NotePlaneHeight(720, mult), .5) / 720;
                }
            }

            // 2. Full gameplay modules in exact (Layer, Order) z-order
            int sampleLane = Math.Min(Keys, 2);
            // One tap can have multiple additive layers. Hold and release are
            // different events, so only sample those if the tap has no artwork.
            int hitPhase = Modules.Where(m => Trigger(m) == 15 && MatchesLane(m, sampleLane) && m.Has(7))
                .Select(TriggerValue).Where(v => v == 1 || v == 2 || v == 4).DefaultIfEmpty(1).Min();
            int seqOrder = 0;
            foreach (var m in Modules.OrderBy(ModuleLayer).ThenBy(x => x.M(6).I(8)))
            {
                seqOrder++;
                int use = m.I(1), kind = m.I(2);
                string name = Label(m) ?? "";
                if(name==TopCover.Name && m.M(7).S(1)==TopCover.File)
                {
                    var hit=m.M(6);var art=m.M(7);
                    preview.SavedCover=new PreviewElement { X=hit.N(4)/100,Y=hit.N(5)/100,W=art.N(6)/100,H=art.N(7)/100,Image=Pic(art) };
                    continue;
                }
                if (use == (int)Usage.Note || use == (int)Usage.Touch || use == (int)Usage.ScriptVar ||
                    use == (int)Usage.Cover || use == (int)Usage.Skip) continue;
                if (m.All(4).Any(c => c.I(1) == 14 && !Compare(c, 2))) continue;
                if (name.StartsWith("kb_osu_", StringComparison.Ordinal) || name.StartsWith("kb_hb_", StringComparison.Ordinal)) continue;

                var pos = m.M(6);
                int layerNum = ModuleLayer(m);
                var layer = (PreviewLayer)(layerNum - 1);
                int pivot = pos.I(2);
                double rot = pos.N(3);
                double alpha = Math.Max(0, Math.Min(100, pos.I(6))) / 100.0;
                int trig = Trigger(m);
                int lane = Lane(m);

                // Native Judgment panel (4800 / 4801)
                if (use == (int)Usage.Judge || kind == 4800 || kind == 4801)
                {
                    var firstGrade = m.M(9).All(1).FirstOrDefault();
                    var bmp = Pic(firstGrade);
                    if (bmp != null)
                    {
                        var box = Box(m, firstGrade, lane);
                        PreviewData.AnchorToCenter(pivot, box[0], box[1], box[2], box[3], out double cx, out double cy);
                        preview.Elements.Add(new PreviewElement
                        {
                            Layer = PreviewLayer.Foreground,
                            Role = PreviewRole.Judge,
                            Order = seqOrder,
                            X = cx / Width, Y = cy / 720, W = box[2] / Width, H = box[3] / 720,
                            Image = bmp,
                            Alpha = alpha > 0.05 ? alpha : 1.0,
                            Rotate = rot
                        });
                    }
                    continue;
                }

                // Native Numbers (5003) & Text (5001)
                if (kind == 5003 || kind == 5001)
                {
                    string key = HudScoreName(m);
                    var box = Box(m, null, lane);
                    if (key == "score" || key == "acc") preview.OriginalHud.Add(new[] { box[0] / Width, box[1] / 720 });
                    else if (key == "combo") { preview.ComboX = box[0] / Width; preview.ComboY = box[1] / 720; }
                    if (alpha <= 0.01 && key != "combo") continue;

                    PreviewRole role = key == "combo" ? PreviewRole.Combo
                        : key == "score" ? PreviewRole.Score
                        : key == "acc" ? PreviewRole.Acc
                        : PreviewRole.Decor;
                    string sampleText = key == "combo" ? "128"
                        : key == "score" ? "00964800"
                        : key == "acc" ? "99.24%"
                        : key == "maxcombo" ? "128"
                        : kind == 5001 ? m.M(8).S(1) : "";
                    if (string.IsNullOrWhiteSpace(sampleText)) continue;

                    BitmapSource[] digits = null;
                    double fontH = 0.032;
                    string colorHex = "#EEF3FF";
                    int align = PreviewData.PivotAlign(pivot);
                    if (kind == 5003)
                    {
                        var num = m.M(10);
                        fontH = Math.Max(0.016, Math.Min(0.14, num.N(3, 3.5) / 100.0));
                        int needed = key == "acc" ? 12 : 10;
                        var arr = new BitmapSource[needed];
                        bool ok = true;
                        for (int d = 0; d < needed; d++)
                        {
                            var dp = HudNumberPath(num, d);
                            arr[d] = dp != null ? PicPath(dp) : null;
                            if (d < 10 && arr[d] == null) { ok = false; break; }
                        }
                        if (ok) digits = arr;
                    }
                    else
                    {
                        var txt = m.M(8);
                        fontH = Math.Max(0.014, Math.Min(0.14, txt.N(4, 2.8) / 100.0));
                        string c = txt.S(3);
                        if (!string.IsNullOrEmpty(c)) colorHex = c.StartsWith("#") ? c : "#" + c;
                        int a = txt.I(2);
                        if (a == 1) align = 0; else if (a == 2) align = 1; else if (a == 3) align = 2;
                    }

                    preview.Elements.Add(new PreviewElement
                    {
                        Layer = layer,
                        Role = role,
                        Order = seqOrder,
                        X = box[0] / Width,
                        Y = box[1] / 720,
                        FontHeight = fontH,
                        Digits = digits,
                        Text = sampleText,
                        ColorHex = colorHex,
                        Align = align,
                        Alpha = alpha > 0.05 ? alpha : 1.0
                    });
                    continue;
                }

                // Measure bar (4600)
                if (kind == 4600 || use == (int)Usage.Bar)
                {
                    var im = m.M(7);
                    var bmp = Pic(im);
                    var box = Box(m, im, lane);
                    double bw = box[2] > 1 ? box[2] / Width : (preview.TrackRightX - preview.TrackLeftX);
                    double bh = Math.Max(0.002, box[3] > 0.5 ? box[3] / 720 : 0.003);
                    foreach (double bt in new[] { 0.38, 0.72 })
                        preview.Elements.Add(new PreviewElement
                        {
                            Layer = PreviewLayer.TrackBelow,
                            Role = PreviewRole.Decor,
                            Order = seqOrder,
                            X = preview.TrackCenterX, Y = bt, W = bw, H = bh,
                            Image = bmp,
                            FillHex = bmp == null ? "#55FFFFFF" : null,
                            Alpha = 0.65
                        });
                    continue;
                }

                // Images (5000), Frames (5002), Fill (4900), Color (5004)
                if (kind != 5000 && kind != 5002 && kind != 4900 && kind != 5004) continue;
                int tv = TriggerValue(m);
                bool isKeyDownTrig = trig == 7 && tv == 1;
                bool isHitEffect = trig == 15 && tv == hitPhase;
                if (name.Equals("hit-fast", StringComparison.OrdinalIgnoreCase) || name.Equals("hit-slow", StringComparison.OrdinalIgnoreCase)) continue;
                if (trig != 0)
                {
                    if (!(isKeyDownTrig || isHitEffect) || !MatchesLane(m, sampleLane)) continue;
                    lane = sampleLane;
                }
                else
                {
                    if (!IsVisibleStatic(m)) continue;
                    if (alpha == 0 && HasFadeIn(m)) alpha = 1;
                }

                var imgMsg = m.Has(7) ? m.M(7) : null;
                if (imgMsg == null) continue;
                var mbox = Box(m, imgMsg, lane);
                if (mbox[2] <= 0.5 || mbox[3] <= 0.5) continue;
                bool fx = imgMsg.I(8) != 0, fy = imgMsg.I(9) != 0;
                bool project = ThreeD && TrackLayer(layerNum);
                bool blend = imgMsg.I(19) == 1;
                string fill = null;
                BitmapSource sprite = null;
                string asset = null;
                byte[] png = null;
                if (kind == 5004)
                {
                    fill = imgMsg.S(15).TrimStart('#');
                    if (!Regex.IsMatch(fill, @"^(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")) fill = "000000";
                    fill = "#" + fill;
                }
                else
                {
                    // Box on a track layer is a 4.x plane rectangle. Preserve its
                    // nine-slice borders before projecting it onto the screen.
                    asset = SliceImageFile(m, imgMsg, mbox);
                    if (asset == null || !assets.TryGetValue(asset, out png)) continue;
                    if (!project) sprite = preview.Sprite(png, "v:" + asset, blend);
                }
                if (project)
                {
                    if (png == null)
                    {
                        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fill);
                        png = OsuSkin.MakeSolidPng(2, 2, new OsuColor(color.R, color.G, color.B, color.A));
                        asset = "fill";
                        fill = null;
                    }
                    OsuSim.ReadPngSize(png, out int w, out int h);
                    var picture = new Picture { File = asset, Bytes = png, Width = w, Height = h };
                    var v = new Visual { Picture = picture, W = mbox[2] * 100 / Width, H = mbox[3] * 100 / Height, FlipX = fx, FlipY = fy };
                    var place = new Module { Pivot = pivot, X = mbox[0] * 100 / Width, Y = mbox[1] * 100 / Height, Rotate = (int)rot };
                    Images.ProjectFrame(v, place, cam, Width);
                    if (place.X == -1000) continue;
                    sprite = preview.Sprite(v.Picture.Bytes, "plane:" + seqOrder, blend);
                    mbox[0] = place.X * Width / 100;
                    mbox[1] = place.Y * Height / 100;
                    mbox[2] = v.W * Width / 100;
                    mbox[3] = v.H * Height / 100;
                    pivot = place.Pivot;
                    rot = place.Rotate;
                    fx = v.FlipX;
                    fy = v.FlipY;
                }
                if (sprite == null && fill == null) continue;
                PreviewData.AnchorToCenter(pivot, mbox[0], mbox[1], mbox[2], mbox[3], out double mcx, out double mcy);
                if (layerNum == 1 || layerNum == 2) preview.CustomTrackBackdrop = true;
                var mRole = (use == (int)Usage.HP || use == (int)Usage.Progress) ? PreviewRole.Gauge
                    : (isHitEffect || isKeyDownTrig) ? PreviewRole.KeyLight
                    : PreviewRole.Decor;
                preview.Elements.Add(new PreviewElement
                {
                    Layer = layer,
                    Role = mRole, ModuleName=name, Plane=TrackLayer(layerNum),
                    Order = seqOrder,
                    X = mcx / Width, Y = mcy / 720, W = mbox[2] / Width, H = mbox[3] / 720,
                    Image = sprite,
                    FillHex = fill,
                    Alpha = (isHitEffect || isKeyDownTrig) ? Math.Min(alpha > 0.05 ? alpha : 0.85, 0.85) : alpha,
                    Rotate = rot,
                    FlipX = fx,
                    FlipY = fy
                });
            }
        }
    }
}
