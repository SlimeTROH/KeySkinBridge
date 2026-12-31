using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed class MalodyToOsu
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        const double Height720 = 720.0;
        const double Scale720To480 = 1.0 / 1.5;        // 480 / 720
        const double Scale720To768 = 1.0 / 0.9375;     // 768 / 720
        const double Scale720To2xPx = 2.0 / 0.9375;    // 1536 / 720 = 2.133333

        internal sealed class LaneGeom
        {
            public int Index; // 1-based
            public Part Part;
            public double NearX, NearY, FarX, FarY;
            public double NearW, NearH, FarW, FarH;
            public double Left => NearX - NearW * 0.5;
            public double Right => NearX + NearW * 0.5;
        }

        internal sealed class StraightLayout
        {
            public int Keys;
            public bool UpsideDown;
            public double StageLeft, StageRight, StageWidth;
            public double JudgeCenterY, AvgNoteH, HitY720;
            public readonly List<LaneGeom> Lanes = new List<LaneGeom>();
        }

        readonly Dictionary<string, byte[]> oskFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> hashCache = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly HashSet<string> warnedSet = new HashSet<string>();
        readonly JudgeMode judgeMode;
        readonly double? userLnCutPx;
        readonly double vSourceLnCutPx;
        public readonly List<string> Warnings = new List<string>();
        long totalBytes;

        MalodyToOsu(JudgeMode judgeMode = JudgeMode.AutoDerive, double? userLnCutPx = null, double vSourceLnCutPx = 0)
        {
            this.judgeMode = judgeMode;
            this.userLnCutPx = userLnCutPx;
            this.vSourceLnCutPx = vSourceLnCutPx;
        }

        void Warn(string msg)
        {
            if (warnedSet.Add(msg) && Warnings.Count < 120) Warnings.Add(msg);
        }

        static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        static string IntStr(int v) => v.ToString(CultureInfo.InvariantCulture);
        static string SafeLine(string s) => Regex.Replace(s ?? "", @"[\x00-\x1f\u2028\u2029]+", " ").Trim();
        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

        static string CleanFileName(string raw, string fallback)
        {
            string s = Regex.Replace(SafeLine(raw), @"[<>:""/\\|?*]+", "_").Trim(' ', '.');
            if (s.Length > 75) s = s.Substring(0, 75).TrimEnd();
            if (s.Length == 0) s = fallback;
            if (Regex.IsMatch(s, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)) s = "_" + s;
            return s;
        }

        void PutFile(string relPath, byte[] bytes)
        {
            if (bytes == null) return;
            relPath = relPath.Replace('\\', '/').TrimStart('/');
            if (oskFiles.ContainsKey(relPath)) return;
            if (oskFiles.Count >= 22000 || (totalBytes += bytes.Length) > 512L * 1024 * 1024)
                throw new InvalidDataException("生成的 osu!mania 皮肤包体积超出上限。");
            oskFiles.Add(relPath, bytes);
        }

        string PutBlank()
        {
            const string path = "_blank.png";
            if (!oskFiles.ContainsKey(path)) PutFile(path, OsuSkin.MakeTransparentPng());
            return "_blank";
        }

        static byte[] DownscaleHalfPng(byte[] png2x)
        {
            using (var ms = new MemoryStream(png2x))
            using (var src = new Bitmap(ms))
            {
                int w = Math.Max(1, (int)Math.Round(src.Width * 0.5));
                int h = Math.Max(1, (int)Math.Round(src.Height * 0.5));
                using (var dst = OsuSkin.ResizeBitmap(src, w, h))
                    return Images.Encode(dst);
            }
        }

        // Write both @2x (HD, osu! >= 800p & lazer) and 1x (SD, osu!stable < 800p windowed)
        // so skins render faithfully at every osu! window resolution.
        string PutSprite2x(string relBase, byte[] pngBytes)
        {
            if (pngBytes == null) return PutBlank();
            PutFile(relBase + "@2x.png", pngBytes);
            PutFile(relBase + ".png", DownscaleHalfPng(pngBytes));
            return relBase;
        }

        string PutAnim2x(string relBase, IList<byte[]> frames)
        {
            if (frames == null || frames.Count == 0) return PutBlank();
            if (frames.Count == 1) return PutSprite2x(relBase, frames[0]);
            for (int i = 0; i < frames.Count; i++)
            {
                string stem = relBase + "-" + i.ToString(CultureInfo.InvariantCulture);
                PutFile(stem + "@2x.png", frames[i]);
                PutFile(stem + ".png", DownscaleHalfPng(frames[i]));
            }
            return relBase;
        }

        // Strict straight-track 2D validation for Malody 4.x .mui
        internal static bool ValidateStraight4x(Mui doc, Images imgs, int keys, out StraightLayout layout, out string reason)
        {
            layout = null;
            reason = null;
            if (doc.ThreeD)
            {
                reason = "检测到 3D 透视轨道（@apply 3d / @angle " + doc.Angle + "°），当前仅支持 2D 直轨皮肤转为 osu!mania。";
                return false;
            }

            var lanes = new List<LaneGeom>(keys);
            for (int i = 1; i <= keys; i++)
            {
                if (!doc.Parts.TryGetValue("note-" + i, out var p) || !p.Props.ContainsKey("pos") || !p.Props.ContainsKey("pos2"))
                {
                    reason = keys + "K 缺少第 " + i + " 轨音符定义（note-" + i + "），无法转为 osu!mania。";
                    return false;
                }
                double rot = Math.Abs(doc.Number(p, "rotate", 0)) % 360.0;
                if (rot > 5 && rot < 355)
                {
                    reason = keys + "K 第 " + i + " 轨存在旋转角度（" + Num(rot) + "°），当前仅支持垂直 2D 直轨。";
                    return false;
                }

                var tap = imgs.Texture(p, "tex");
                double farW = doc.Coord(p, "size", true);
                double farH = doc.Coord(p, "size", false);
                double nearW = doc.Coord(p, "size2", true);
                double nearH = doc.Coord(p, "size2", false);
                double natW = tap != null ? tap.LogicalWidth : 100;
                double natH = tap != null ? tap.LogicalHeight : 40;

                if (farW <= 0 && farH <= 0) { farW = natW; farH = natH; }
                else if (farW <= 0) farW = farH * natW / Math.Max(1, natH);
                else if (farH <= 0) farH = farW * natH / Math.Max(1, natW);

                if (nearW <= 0 && nearH <= 0) { nearW = farW; nearH = farH; }
                else if (nearW <= 0) nearW = nearH * natW / Math.Max(1, natH);
                else if (nearH <= 0) nearH = nearW * natH / Math.Max(1, natW);

                if (nearW <= 1 || nearH <= 1)
                {
                    reason = keys + "K 第 " + i + " 轨音符尺寸无效，无法转换。";
                    return false;
                }

                int anchor = p.Props.ContainsKey("anchor") ? doc.GridAnchor(p) : 4;
                double ax = (anchor % 3) * 0.5, ay = 1.0 - (anchor / 3) * 0.5;
                if (tap != null && Mui.PixelAnchor(p, out var px, out var py))
                {
                    ax = px / Math.Max(1.0, tap.Width);
                    ay = py / Math.Max(1.0, tap.Height);
                }

                double nearX = doc.Coord(p, "pos2", true) + (0.5 - ax) * nearW;
                double nearY = doc.Coord(p, "pos2", false) + (0.5 - ay) * nearH;
                double farX = doc.Coord(p, "pos", true) + (0.5 - ax) * farW;
                double farY = doc.Coord(p, "pos", false) + (0.5 - ay) * farH;

                double maxDx = Math.Max(4.0, nearW * 0.08);
                if (Math.Abs(farX - nearX) > maxDx)
                {
                    reason = keys + "K 检测到斜轨/扇形轨道（第 " + i + " 轨起终点水平偏移 " + Num(Math.Abs(farX - nearX)) + "），当前仅支持垂直 2D 直轨皮肤。";
                    return false;
                }
                if (Math.Abs(farY - nearY) < 80)
                {
                    reason = keys + "K 检测到非纵向或行程过短轨道（第 " + i + " 轨），当前仅支持垂直 2D 直轨。";
                    return false;
                }
                double maxDw = Math.Max(4.0, Math.Max(nearW, farW) * 0.08);
                if (Math.Abs(farW - nearW) > maxDw)
                {
                    reason = keys + "K 检测到透视变宽轨道（起终点轨宽分别为 " + Num(farW) + " 与 " + Num(nearW) + "），当前仅支持等宽 2D 直轨。";
                    return false;
                }

                lanes.Add(new LaneGeom
                {
                    Index = i, Part = p,
                    NearX = nearX, NearY = nearY, FarX = farX, FarY = farY,
                    NearW = nearW, NearH = nearH, FarW = farW, FarH = farH
                });
            }

            bool allDown = lanes.All(l => l.FarY > l.NearY);
            bool allUp = lanes.All(l => l.FarY < l.NearY);
            if (!allDown && !allUp)
            {
                reason = keys + "K 轨道下落方向不统一（混合上落与下落），不支持转为 osu!mania。";
                return false;
            }

            double avgH = lanes.Average(l => l.NearH);
            double minY = lanes.Min(l => l.NearY), maxY = lanes.Max(l => l.NearY);
            if (maxY - minY > Math.Max(6.0, avgH * 0.12))
            {
                reason = keys + "K 检测到弧形或高低不齐的判定线（高度差 " + Num(maxY - minY) + "），当前仅支持水平直线判定线。";
                return false;
            }

            for (int i = 1; i < lanes.Count; i++)
            {
                if (lanes[i].NearX <= lanes[i - 1].NearX + 2)
                {
                    reason = keys + "K 轨道未按从左到右顺序排列（非标准直轨），不支持转为 osu!mania。";
                    return false;
                }
                double overlap = lanes[i - 1].Right - lanes[i].Left;
                if (overlap > Math.Max(6.0, Math.Min(lanes[i - 1].NearW, lanes[i].NearW) * 0.15))
                {
                    reason = keys + "K 相邻轨道严重重叠（非直轨分列布局），不支持转为 osu!mania。";
                    return false;
                }
            }

            double judgeCenterY = lanes.Average(l => l.NearY);
            double hitY = allUp ? (judgeCenterY + avgH * 0.5) : (judgeCenterY - avgH * 0.5);

            layout = new StraightLayout
            {
                Keys = keys,
                UpsideDown = allUp,
                StageLeft = lanes[0].Left,
                StageRight = lanes[lanes.Count - 1].Right,
                StageWidth = lanes[lanes.Count - 1].Right - lanes[0].Left,
                JudgeCenterY = judgeCenterY,
                AvgNoteH = avgH,
                HitY720 = hitY
            };
            layout.Lanes.AddRange(lanes);
            return true;
        }

        // Convert a 4.x part's rect in 720p coordinates (bottom-left x, y, width, height)
        static bool PartBox720(Mui doc, Part part, Picture pic, out double left, out double bottom, out double w, out double h)
        {
            left = bottom = w = h = 0;
            if (part == null || !part.Props.ContainsKey("pos")) return false;
            w = doc.Coord(part, "size", true);
            h = doc.Coord(part, "size", false);
            double natW = pic != null ? pic.LogicalWidth : 0;
            double natH = pic != null ? pic.LogicalHeight : 0;
            if (w <= 0 && h <= 0) { w = natW; h = natH; }
            else if (w <= 0 && natH > 0) w = h * natW / natH;
            else if (h <= 0 && natW > 0) h = w * natH / natW;
            if (w <= 0.1 || h <= 0.1) return false;

            int anchor = part.Props.ContainsKey("anchor") ? doc.GridAnchor(part) : 4;
            double ax = (anchor % 3) * 0.5, ay = 1.0 - (anchor / 3) * 0.5;
            if (pic != null && Mui.PixelAnchor(part, out var px, out var py))
            {
                ax = px / Math.Max(1.0, pic.Width);
                ay = py / Math.Max(1.0, pic.Height);
            }
            double px0 = doc.Coord(part, "pos", true);
            double py0 = doc.Coord(part, "pos", false);
            left = px0 - ax * w;
            bottom = py0 - ay * h;
            return true;
        }

        static OsuColor ParseMuiColor(Part p)
        {
            string raw = p?.Get("color", "");
            if (string.IsNullOrWhiteSpace(raw)) return OsuColor.White;
            var m = Regex.Match(raw.Trim(), @"^#?([0-9a-fA-F]{6})([0-9a-fA-F]{2})?$");
            if (!m.Success) return OsuColor.White;
            byte r = System.Convert.ToByte(m.Groups[1].Value.Substring(0, 2), 16);
            byte g = System.Convert.ToByte(m.Groups[1].Value.Substring(2, 2), 16);
            byte b = System.Convert.ToByte(m.Groups[1].Value.Substring(4, 2), 16);
            byte a = m.Groups[2].Success ? System.Convert.ToByte(m.Groups[2].Value, 16) : (byte)255;
            return new OsuColor(r, g, b, a);
        }

        static bool HasDarkOpaqueCorners(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            if (w < 4 || h < 4) return false;
            var pts = new[]
            {
                bmp.GetPixel(0, 0), bmp.GetPixel(w - 1, 0),
                bmp.GetPixel(0, h - 1), bmp.GetPixel(w - 1, h - 1)
            };
            int darkOpaque = 0;
            foreach (var c in pts)
            {
                int lum = Math.Max(c.R, Math.Max(c.G, c.B));
                if (c.A >= 32 && lum <= 40) darkOpaque++;
            }
            return darkOpaque >= 3;
        }

        // Exact Additive/Screen black-background removal -> un-premultiplied straight alpha.
        // Algebraically preserves additive blending while making normal-alpha osu! slots 100% black-box free.
        internal static void ConvertBlackBgToAlpha(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var corners = new[]
            {
                bmp.GetPixel(0, 0), bmp.GetPixel(w - 1, 0),
                bmp.GetPixel(0, h - 1), bmp.GetPixel(w - 1, h - 1)
            };
            int bgR = 0, bgG = 0, bgB = 0, darkCount = 0;
            foreach (var c in corners)
            {
                if (c.A >= 20 && Math.Max(c.R, Math.Max(c.G, c.B)) <= 42)
                {
                    bgR = Math.Max(bgR, c.R);
                    bgG = Math.Max(bgG, c.G);
                    bgB = Math.Max(bgB, c.B);
                    darkCount++;
                }
            }
            if (darkCount < 3) { bgR = bgG = bgB = 0; }

            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    IntPtr ptr = IntPtr.Add(data.Scan0, y * data.Stride);
                    System.Runtime.InteropServices.Marshal.Copy(ptr, row, 0, row.Length);
                    for (int i = 0; i < row.Length; i += 4)
                    {
                        int a = row[i + 3];
                        if (a == 0) continue;
                        int b = Math.Max(0, row[i] - bgB);
                        int g = Math.Max(0, row[i + 1] - bgG);
                        int r = Math.Max(0, row[i + 2] - bgR);
                        int m = Math.Max(r, Math.Max(g, b));
                        if (m <= 2)
                        {
                            row[i] = row[i + 1] = row[i + 2] = row[i + 3] = 0;
                            continue;
                        }
                        int newA = (m * a + 127) / 255;
                        row[i]     = (byte)Math.Min(255, b * 255 / m);
                        row[i + 1] = (byte)Math.Min(255, g * 255 / m);
                        row[i + 2] = (byte)Math.Min(255, r * 255 / m);
                        row[i + 3] = (byte)Math.Min(255, newA);
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, ptr, row.Length);
                }
            }
            finally { bmp.UnlockBits(data); }
        }

        static byte[] BakePartImage(Picture pic, Part part, int targetW, int targetH, bool extraFlipY = false, bool forceKeyBlack = false)
        {
            if (pic == null) return null;
            using (var src = Images.Decode(pic.Bytes, pic.File ?? "sprite"))
            {
                int blend = part != null && part.Props.ContainsKey("blend")
                    ? (int)Math.Round(double.Parse(part.Get("blend", "0"), CultureInfo.InvariantCulture))
                    : 0;
                if (blend == 1 || blend == 2 || (forceKeyBlack && HasDarkOpaqueCorners(src)))
                    ConvertBlackBgToAlpha(src);

                int flip = part != null && part.Props.ContainsKey("flip") ? (int)Math.Round(double.Parse(part.Get("flip", "-1"), CultureInfo.InvariantCulture)) : -1;
                if (flip == 0) src.RotateFlip(RotateFlipType.RotateNoneFlipX);
                else if (flip == 1) src.RotateFlip(RotateFlipType.RotateNoneFlipY);
                else if (flip == 2) src.RotateFlip(RotateFlipType.RotateNoneFlipXY);
                if (extraFlipY) src.RotateFlip(RotateFlipType.RotateNoneFlipY);

                Bitmap resized = (src.Width == targetW && src.Height == targetH)
                    ? OsuSkin.CloneArgb(src)
                    : OsuSkin.ResizeBitmap(src, targetW, targetH);
                try
                {
                    byte[] png = Images.Encode(resized);
                    var tint = ParseMuiColor(part);
                    int opacity = part != null && part.Props.ContainsKey("opacity")
                        ? (int)Math.Round(Clamp(double.Parse(part.Get("opacity", "100"), CultureInfo.InvariantCulture), 0, 100))
                        : 100;
                    if (opacity < 100) tint.A = (byte)Math.Round(tint.A * opacity / 100.0);
                    return OsuSkin.TintPng(png, tint);
                }
                finally { resized.Dispose(); }
            }
        }

        static OsuColor SampleAverageColor(byte[] pngBytes)
        {
            try
            {
                using (var ms = new MemoryStream(pngBytes))
                using (var bmp = new Bitmap(ms))
                {
                    long r = 0, g = 0, b = 0, a = 0, n = 0;
                    int stepX = Math.Max(1, bmp.Width / 32), stepY = Math.Max(1, bmp.Height / 32);
                    for (int y = 0; y < bmp.Height; y += stepY)
                    {
                        for (int x = 0; x < bmp.Width; x += stepX)
                        {
                            var px = bmp.GetPixel(x, y);
                            if (px.A > 4) { r += px.R; g += px.G; b += px.B; a += px.A; n++; }
                        }
                    }
                    if (n == 0) return new OsuColor(255, 255, 255, 0);
                    return new OsuColor((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
                }
            }
            catch { return OsuColor.White; }
        }

        static bool IsTransparentPng(byte[] pngBytes)
        {
            if (pngBytes == null) return true;
            try
            {
                using (var ms = new MemoryStream(pngBytes))
                using (var bmp = new Bitmap(ms))
                using (var argb = OsuSkin.CloneArgb(bmp))
                    return OsuSkin.IsAllTransparentBitmap(argb);
            }
            catch { return true; }
        }

        // Convert one validated 4.x key mode into a [Mania] ini section + @2x assets
        string BuildManiaSection(Mui doc, Images imgs, StraightLayout lay, out int preferredFps, TrackLayout tracks=null)
        {
            preferredFps = 60;
            int k = lay.Keys;
            string ns = "mania/" + k + "k";
            var sb = new StringBuilder();

            // osu!stable requires INTEGER values for [Mania] layout properties (floats silently revert to defaults like 402/413!)
            int[] colW480 = new int[k];
            int[] spacing480 = new int[Math.Max(0, k - 1)];
            for (int i = 0; i < k; i++)
                colW480[i] = Math.Max(5, (int)Math.Round(lay.Lanes[i].NearW * Scale720To480));
            for (int i = 0; i < k - 1; i++)
                spacing480[i] = Math.Max(0, (int)Math.Round((lay.Lanes[i + 1].Left - lay.Lanes[i].Right) * Scale720To480));

            int minColW480 = colW480.Min();
            int colStart480 = Math.Max(0, (int)Math.Round(lay.StageLeft * Scale720To480));
            if(tracks!=null)
            {
                tracks.Legacy(doc,imgs,k);
                var columns=new OsuManiaSection(k);
                for(int i=0;i<k;i++)columns.ColumnWidth[i]=colW480[i];
                for(int i=0;i<spacing480.Length;i++)columns.ColumnSpacing[i]=spacing480[i];
                var values=new Dictionary<string,string>();
                tracks.Osu(columns,doc.SourceAspectRatio,values);
                colStart480=int.Parse(values["ColumnStart"]);
                colW480=values["ColumnWidth"].Split(',').Select(int.Parse).ToArray();
                if(k>1)spacing480=values["ColumnSpacing"].Split(',').Select(int.Parse).ToArray();
            }
            double hitFromBottom720 = lay.UpsideDown ? (Height720 - lay.HitY720) : lay.HitY720;
            int hitPos480 = (int)Clamp(Math.Round(480.0 - hitFromBottom720 * Scale720To480), 240, 480);
            // Exact 720p distance from bottom corresponding to the integer HitPosition emitted into skin.ini
            double exactHitFromEdge720 = (480 - hitPos480) * 1.5;
            double hitSnapDelta720 = exactHitFromEdge720 - hitFromBottom720;

            // Validate on-lane key receptors before deciding KeysUnderNotes (ignore off-track pets/chibis like Rurudo x=1280, y=610)
            bool[] validKey = new bool[k];
            for (int i = 0; i < k; i++)
            {
                if (!doc.Parts.TryGetValue("key-" + (i + 1), out var kp)) continue;
                var kUp = imgs.Texture(kp, "tex");
                var kDn = imgs.Texture(kp, "tex2") ?? kUp;
                var probe = kUp ?? kDn;
                if (probe == null || !PartBox720(doc, kp, probe, out double kx, out double kb, out double kw, out double kh)) continue;
                if (IsValidOnLaneKey(lay, lay.Lanes[i], kx, kb, kw, kh)) validKey[i] = true;
            }
            bool keysUnder = false;
            for (int i = 0; i < k; i++)
            {
                if (validKey[i] && doc.Parts.TryGetValue("key-" + (i + 1), out var kv))
                {
                    keysUnder = doc.Number(kv, "zindex", 20) < 10;
                    break;
                }
            }
            if (validKey.All(v => !v) && Enumerable.Range(1, k).Any(i => doc.Parts.ContainsKey("key-" + i)))
                Warn(k + "K 检测到位于轨道外的交互按键挂件（如桌面小人/侧栏角色），已略去以免截断显示在轨道中。");

            // Detect existing LN cut (from V script, 4.x header, or 4.x top-transparent body) and resolve effectiveCut (never stack!)
            double detectedCut = vSourceLnCutPx > 0.5 ? vSourceLnCutPx : doc.DeclaredLnCutPx;
            bool sourceHasTopBand = doc.DeclaredLnCutPx > 0.5;
            if (detectedCut <= 0.5)
            {
                for (int i = 0; i < k; i++)
                {
                    var p = lay.Lanes[i].Part;
                    int nt = (int)doc.Number(p, "type", 2);
                    var bPic = imgs.Texture(p, "tex2");
                    var tPic = imgs.Texture(p, "tex3");
                    if (nt == 2 && bPic != null && (tPic == null || IsTransparentPng(tPic.Bytes)) &&
                        ReverseSkin.DetectAndStripTopTransparent(bPic.Bytes, out double tf, out _) && tf >= 0.04 && tf < 0.75)
                    {
                        detectedCut = Math.Round(tf * 240.0);
                        sourceHasTopBand = true;
                        break;
                    }
                }
            }
            double effectiveLnCut = userLnCutPx.HasValue ? Clamp(userLnCutPx.Value, 0, 300) : detectedCut;
            if (detectedCut > 0.5)
            {
                if (!userLnCutPx.HasValue) Warn(k + "K 检测到源皮肤自带投机取巧（面尾缩短约 " + Num(detectedCut) + " px），已以 Percy LN 精确保留。");
                else Warn(k + "K 检测到源皮肤自带投机取巧（约 " + Num(detectedCut) + " px），已按设定调整为 " + Num(effectiveLnCut) + " px（未叠加）。");
            }
            else if (effectiveLnCut > 0.5)
            {
                Warn(k + "K 已启用投机取巧（osu!mania Percy LN 精确缩短面尾 " + Num(effectiveLnCut) + " px，保留原面尾形状）。");
            }

            // Detect NoteBodyStyle (0 = Stretch, 1 = RepeatTop for Percy LN, 3 = RepeatBottom for normal tiled)
            int bodyStyle = 0;
            int tiledCount = 0;
            for (int i = 0; i < k; i++)
            {
                if ((int)doc.Number(lay.Lanes[i].Part, "type", 2) == 3) tiledCount++;
            }
            if (effectiveLnCut > 0.5) bodyStyle = 1;
            else if (tiledCount > 0) bodyStyle = 3;

            // Detect barline
            double barlineH768 = 0;
            OsuColor barCol = OsuColor.White;
            if (doc.Parts.TryGetValue("bar", out var barPart))
            {
                var barPic = imgs.Texture(barPart, "tex");
                double bh720 = doc.Coord(barPart, "size2", false);
                if (bh720 <= 0) bh720 = doc.Coord(barPart, "size", false);
                if (bh720 <= 0 && barPic != null) bh720 = barPic.LogicalHeight;
                barlineH768 = Clamp(bh720 * Scale720To768, 0.5, 16.0);
                var mc = ParseMuiColor(barPart);
                if (barPic != null)
                {
                    var avg = SampleAverageColor(barPic.Bytes);
                    barCol = new OsuColor(
                        (byte)(avg.R * mc.R / 255),
                        (byte)(avg.G * mc.G / 255),
                        (byte)(avg.B * mc.B / 255),
                        (byte)(avg.A * mc.A / 255));
                }
                else barCol = mc;
                int op = (int)Math.Round(Clamp(doc.Number(barPart, "opacity", 100), 0, 100));
                barCol.A = (byte)Math.Round(barCol.A * op / 100.0);
            }

            // Detect judge position & export 4 -> 6 grades according to JudgeMode (always 6 distinct grades in osu!mania)
            int scorePos480 = 260;
            var hitGradePaths = new Dictionary<string, string>();
            var gradeFrames = new List<byte[]>[4];
            for (int g = 0; g < 4; g++) gradeFrames[g] = new List<byte[]>();

            if (doc.Parts.TryGetValue("judge-1", out var judgePart))
            {
                int jType = (int)doc.Number(judgePart, "type", 1);
                var firstPic = imgs.Frames(judgePart, "frame", true)?.Items.FirstOrDefault() ?? imgs.Texture(judgePart, "tex");
                if (PartBox720(doc, judgePart, firstPic, out _, out double jb, out double jw, out double jh))
                {
                    double jcY = jb + jh * 0.5;
                    scorePos480 = lay.UpsideDown
                        ? (int)Clamp(Math.Round(jcY * Scale720To480), 40, 440)
                        : (int)Clamp(Math.Round((Height720 - jcY) * Scale720To480), 40, 440);

                    if (judgeMode == JudgeMode.AutoDerive || judgeMode == JudgeMode.Hide300g)
                    {
                        int targetW = (int)Clamp(Math.Round(jw * Scale720To2xPx), 2, 1024);
                        int targetH = (int)Clamp(Math.Round(jh * Scale720To2xPx), 2, 1024);
                        if (jType == 3)
                        {
                            string[] keysProp = { "frame", "frame2", "frame3", "frame4" };
                            for (int g = 0; g < 4; g++)
                            {
                                var ser = imgs.Frames(judgePart, keysProp[g], true);
                                gradeFrames[g] = ser != null
                                    ? ser.Items.Select(p => BakePartImage(p, judgePart, targetW, targetH, forceKeyBlack: true)).ToList()
                                    : new List<byte[]>();
                            }
                            double interval = doc.Number(judgePart, "interval", 50);
                            if (interval > 0) preferredFps = (int)Clamp(Math.Round(1000.0 / interval), 1, 120);
                        }
                        else
                        {
                            var ser = imgs.Frames(judgePart, "frame", true);
                            for (int g = 0; g < 4; g++)
                            {
                                var p = ser != null && g < ser.Items.Count ? ser.Items[g] : null;
                                gradeFrames[g] = p != null
                                    ? new List<byte[]> { BakePartImage(p, judgePart, targetW, targetH, forceKeyBlack: true) }
                                    : new List<byte[]>();
                            }
                        }
                    }
                }
            }

            bool useUniversalJudges = judgeMode == JudgeMode.Universal || judgeMode == JudgeMode.UniversalHide300g;
            bool hide300g = judgeMode == JudgeMode.Hide300g || judgeMode == JudgeMode.UniversalHide300g;
            bool hasBest = !useUniversalJudges && IsAnimVisible(gradeFrames[0]);
            bool hasCool = !useUniversalJudges && IsAnimVisible(gradeFrames[1]);
            bool hasGood = !useUniversalJudges && IsAnimVisible(gradeFrames[2]);
            bool hasMiss = !useUniversalJudges && IsAnimVisible(gradeFrames[3]);

            if (!useUniversalJudges && !hasBest && !hasCool && !hasGood && !hasMiss)
            {
                useUniversalJudges = true;
                Warn(k + "K 源皮肤缺少可用判定贴图，已按默认设置补齐 6 档判定图。");
            }

            if (useUniversalJudges)
            {
                hitGradePaths["Hit300g"] = hide300g ? PutBlank() : PutUniversalJudge("300g");
                hitGradePaths["Hit300"]  = PutUniversalJudge("300");
                hitGradePaths["Hit200"]  = PutUniversalJudge("200");
                hitGradePaths["Hit100"]  = PutUniversalJudge("100");
                hitGradePaths["Hit50"]   = PutUniversalJudge("50");
                hitGradePaths["Hit0"]    = PutUniversalJudge("0");
            }
            else
            {
                // AutoDerive / Hide300g: keep original skin aesthetic while making all 6 osu! grades visually distinct
                hitGradePaths["Hit300g"] = (hide300g || !hasBest) ? PutBlank() : PutAnim2x(ns + "/hit-best", gradeFrames[0]);
                hitGradePaths["Hit300"]  = hasBest
                    ? PutAnim2x(ns + "/hit-300", gradeFrames[0].Select(b => DeriveJudgeVariant(b, forHit300: true)).ToList())
                    : PutUniversalJudge("300");
                hitGradePaths["Hit200"]  = hasCool ? PutAnim2x(ns + "/hit-cool", gradeFrames[1]) : PutUniversalJudge("200");
                hitGradePaths["Hit100"]  = hasGood ? PutAnim2x(ns + "/hit-good", gradeFrames[2]) : PutUniversalJudge("100");
                hitGradePaths["Hit50"]   = hasGood
                    ? PutAnim2x(ns + "/hit-50", gradeFrames[2].Select(b => DeriveJudgeVariant(b, forHit300: false)).ToList())
                    : PutUniversalJudge("50");
                hitGradePaths["Hit0"]    = hasMiss ? PutAnim2x(ns + "/hit-miss", gradeFrames[3]) : PutUniversalJudge("0");
            }

            // Detect ComboPosition (integer; keep readable and separated from ScorePosition if overlapping)
            int comboPos480 = 140;
            if (doc.Parts.TryGetValue("score-combo", out var comboPart) && comboPart.Props.ContainsKey("pos"))
            {
                double cy = doc.Coord(comboPart, "pos", false);
                comboPos480 = lay.UpsideDown
                    ? (int)Clamp(Math.Round(cy * Scale720To480), 40, 420)
                    : (int)Clamp(Math.Round((Height720 - cy) * Scale720To480), 40, 420);
            }

            // Analyze static decorations -> ColumnBackgrounds, ColumnLines, StageLeft, StageRight, StageHint, StageBottom
            var colBgs = new OsuColor[k];
            var hasColBg = new bool[k];
            var colLineW = new double[k + 1];
            OsuColor colLineColor = new OsuColor(255, 255, 255, 0);
            bool anyColLine = false;
            var leftDecos = new List<Tuple<Part, Picture, double, double, double, double>>();
            var rightDecos = new List<Tuple<Part, Picture, double, double, double, double>>();
            var hintDecos = new List<Tuple<Part, Picture, double, double, double, double>>();
            var bottomDecos = new List<Tuple<Part, Picture, double, double, double, double>>();

            foreach (var part in doc.Parts.Values.OrderBy(p => doc.Number(p, "zindex", 0)).ThenBy(p => p.Created))
            {
                if (!part.DefaultDecoration) continue;
                if (part.Name.Equals("_osu_scorebar_bg", StringComparison.OrdinalIgnoreCase) ||
                    part.Name.Equals("_hud_hp_bg", StringComparison.OrdinalIgnoreCase)) continue;
                double op = doc.Number(part, "opacity", 100);
                if (op <= 0.5) continue;
                int type = (int)doc.Number(part, "type", 0);
                if (type == 1) continue; // text label
                var pic = type == 2 ? null : (imgs.Texture(part, "tex") ?? imgs.Frames(part, "frame", true)?.Items.FirstOrDefault());
                if (type != 2 && pic == null) continue;
                if (!PartBox720(doc, part, pic, out double bx, out double by, out double bw, out double bh)) continue;

                // Skip absurd off-screen / track-plane overflow rectangles from 3D/V decorations
                if (bh > Height720 * 2.5 || bw > doc.SourceWidth * 2.0) continue;

                double z = doc.Number(part, "zindex", 0);
                double br = bx + bw, bt = by + bh, bcx = bx + bw * 0.5, bcy = by + bh * 0.5;

                // 1. Thin vertical column line on lane boundary
                if (z < 10 && bw <= 8 && bh >= 200 && (type == 2 || pic != null))
                {
                    int matchBound = -1;
                    for (int b = 0; b <= k; b++)
                    {
                        double boundX = b < k ? lay.Lanes[b].Left : lay.StageRight;
                        if (Math.Abs(bcx - boundX) <= 5.0) { matchBound = b; break; }
                    }
                    if (matchBound >= 0)
                    {
                        colLineW[matchBound] = Math.Max(colLineW[matchBound], bw / (0.740 * OsuSkin.Unit768To720));
                        var lc = type == 2 ? ParseMuiColor(part) : SampleAverageColor(pic.Bytes);
                        // Invert LegacyColourCompatibility.ApplyWithDoubledAlpha (alpha^2)
                        byte iniA = (byte)Math.Round(Math.Sqrt(Clamp(op / 100.0, 0, 1)) * 255.0);
                        colLineColor = new OsuColor(lc.R, lc.G, lc.B, iniA);
                        anyColLine = true;
                        continue;
                    }
                }

                // 2. Solid full-height column / track background
                if (z < 10 && type == 2 && bh >= Height720 * 0.7 && bx >= lay.StageLeft - 8 && br <= lay.StageRight + 8)
                {
                    var mc = ParseMuiColor(part);
                    byte iniA = (byte)Math.Round(Math.Sqrt(Clamp(op / 100.0, 0, 1)) * 255.0);
                    var bgc = new OsuColor(mc.R, mc.G, mc.B, iniA);
                    for (int i = 0; i < k; i++)
                    {
                        double lcx = lay.Lanes[i].NearX;
                        if (lcx >= bx - 2 && lcx <= br + 2)
                        {
                            colBgs[i] = bgc;
                            hasColBg[i] = true;
                        }
                    }
                    continue;
                }

                // 3. StageLeft / StageRight side panels & borders
                if (br <= lay.StageLeft + 6 && bw >= 1 && bw <= doc.SourceWidth * 0.65)
                {
                    leftDecos.Add(Tuple.Create(part, pic, bx, by, bw, bh));
                    continue;
                }
                if (bx >= lay.StageRight - 6 && bw >= 1 && bw <= doc.SourceWidth * 0.65)
                {
                    rightDecos.Add(Tuple.Create(part, pic, bx, by, bw, bh));
                    continue;
                }

                // 4. Horizontal judge line / StageHint across stage
                if (z < 10 && bw >= lay.StageWidth * 0.65 && bw <= lay.StageWidth * 1.25 &&
                    bh <= 180 && Math.Abs(bcy - lay.HitY720) <= 45)
                {
                    hintDecos.Add(Tuple.Create(part, pic, bx, by, bw, bh));
                    continue;
                }

                // 5. StageBottom foreground centered at bottom (or top for upscroll)
                bool nearBottom = lay.UpsideDown ? (bt >= Height720 - 160) : (by <= 120 && bt <= 240);
                if (z > 10 && nearBottom && Math.Abs(bcx - (lay.StageLeft + lay.StageWidth * 0.5)) <= 30 && bw <= lay.StageWidth * 1.6)
                {
                    bottomDecos.Add(Tuple.Create(part, pic, bx, by, bw, bh));
                }
            }

            string stageLeftPath = CompositeStageEdge(ns + "/stage-left", leftDecos, lay.StageLeft, isLeft: true, doc);
            string stageRightPath = CompositeStageEdge(ns + "/stage-right", rightDecos, lay.StageRight, isLeft: false, doc);
            string stageHintPath = CompositeStageHint(ns + "/stage-hint", hintDecos, lay, doc);
            string stageBottomPath = CompositeStageBottom(ns + "/stage-bottom", bottomDecos, lay, doc);

            // Press lights (StageLight + LightPosition + ColourLightN) — strictly on-lane & black-bg removed
            int lightPos480 = hitPos480;
            int lightFps = 60;
            string stageLightPath = PutBlank();
            var colLightTint = new OsuColor[k];
            for (int i = 0; i < k; i++) colLightTint[i] = OsuColor.White;

            var pressParts = new Part[k];
            for (int i = 0; i < k; i++)
            {
                if (!doc.Parts.TryGetValue("press-" + (i + 1), out var pp)) continue;
                var pf = imgs.Frames(pp, "frame", true)?.Items.FirstOrDefault() ?? imgs.Texture(pp, "tex");
                if (pf == null || !PartBox720(doc, pp, pf, out double px, out double pb, out double pw, out double ph)) continue;
                if (IsValidOnLanePress(lay, lay.Lanes[i], px, pb, pw, ph)) pressParts[i] = pp;
            }
            var firstPress = pressParts.FirstOrDefault(p => p != null);
            if (firstPress != null)
            {
                var pSeries = imgs.Frames(firstPress, "frame", true);
                var pFirst = pSeries?.Items.FirstOrDefault() ?? imgs.Texture(firstPress, "tex");
                if (pFirst != null && PartBox720(doc, firstPress, pFirst, out _, out double pb, out double pw, out double ph))
                {
                    double pFromBot = lay.UpsideDown ? (Height720 - (pb + ph)) : pb;
                    lightPos480 = (int)Clamp(Math.Round(480.0 - (pFromBot + hitSnapDelta720) * Scale720To480), 0, 480);
                    double interval = doc.Number(firstPress, "interval", 16.67);
                    if (interval > 0) lightFps = (int)Clamp(Math.Round(1000.0 / interval), 1, 120);

                    int lw = (int)Clamp(Math.Round(pw * Scale720To2xPx), 2, 512);
                    int lh = (int)Clamp(Math.Round(ph * Scale720To2xPx), 2, 1024);

                    // Check if all press parts share same source texture with only color tint differing
                    bool sameTex = pressParts.All(p => p == null || p.Get("tex") == firstPress.Get("tex") && p.Get("frame") == firstPress.Get("frame"));
                    var srcFrames = pSeries != null ? pSeries.Items : new List<Picture> { pFirst };
                    var outFrames = new List<byte[]>(srcFrames.Count);
                    int pBlend = (int)Math.Round(doc.Number(firstPress, "blend", 0));
                    int pOp = (int)Math.Round(Clamp(doc.Number(firstPress, "opacity", 100), 0, 100));
                    foreach (var f in srcFrames)
                    {
                        using (var bmp = Images.Decode(f.Bytes, f.File ?? "press"))
                        {
                            if (pBlend == 1 || pBlend == 2 || HasDarkOpaqueCorners(bmp))
                                ConvertBlackBgToAlpha(bmp);
                            if (lay.UpsideDown) bmp.RotateFlip(RotateFlipType.RotateNoneFlipY);
                            using (var res = OsuSkin.ResizeBitmap(bmp, lw, lh))
                            {
                                byte[] bytes = Images.Encode(res);
                                var tint = sameTex ? OsuColor.White : ParseMuiColor(firstPress);
                                if (pOp < 100) tint.A = (byte)Math.Round(tint.A * pOp / 100.0);
                                bytes = OsuSkin.TintPng(bytes, tint);
                                outFrames.Add(bytes);
                            }
                        }
                    }
                    stageLightPath = PutAnim2x(ns + "/stage-light", outFrames);
                    if (sameTex)
                    {
                        for (int i = 0; i < k; i++)
                            colLightTint[i] = pressParts[i] != null ? ParseMuiColor(pressParts[i]) : OsuColor.White;
                    }
                    else if (pressParts.Where(p => p != null).Select(p => p.Get("tex") + "|" + p.Get("frame")).Distinct().Count() > 1)
                    {
                        Warn(k + "K 各轨按键光效贴图不同，osu!mania 仅支持统一的 StageLight（通过 ColourLight 着色），已使用第 1 轨光效。");
                    }
                }
            }

            // LightingN (hit-1..K) and LightingL (hitl-1..K) — strictly on-lane, centered on HitPosition, black-bg removed
            int[] lightNWidths = new int[k];
            int[] lightLWidths = new int[k];
            string lightingNPath = ExportHitLighting(doc, imgs, lay, "hit-", ns + "/lightingN", lightNWidths);
            string lightingLPath = ExportHitLighting(doc, imgs, lay, "hitl-", ns + "/lightingL", lightLWidths);

            // Emit [Mania] section (all integer layout values for 100% osu!stable + osu!lazer compatibility)
            sb.AppendLine("[Mania]");
            sb.AppendLine("Keys: " + k);
            sb.AppendLine("ColumnStart: " + IntStr(colStart480));
            sb.AppendLine("ColumnWidth: " + string.Join(",", colW480.Select(IntStr)));
            if (spacing480.Length > 0 && spacing480.Any(s => s > 0))
                sb.AppendLine("ColumnSpacing: " + string.Join(",", spacing480.Select(IntStr)));
            sb.AppendLine("ColumnLineWidth: " + string.Join(",", colLineW.Select(w => IntStr(anyColLine ? Math.Max(0, (int)Math.Round(w)) : 0))));
            sb.AppendLine("BarlineHeight: " + Num(barlineH768));
            sb.AppendLine("WidthForNoteHeightScale: " + IntStr(minColW480));
            sb.AppendLine("HitPosition: " + IntStr(hitPos480));
            sb.AppendLine("LightPosition: " + IntStr(lightPos480));
            sb.AppendLine("ScorePosition: " + IntStr(scorePos480));
            sb.AppendLine("ComboPosition: " + IntStr(comboPos480));
            sb.AppendLine("JudgementLine: 0");
            sb.AppendLine("KeysUnderNotes: " + (keysUnder ? "1" : "0"));
            sb.AppendLine("UpsideDown: " + (lay.UpsideDown ? "1" : "0"));
            sb.AppendLine("NoteBodyStyle: " + bodyStyle);
            sb.AppendLine("LightFramePerSecond: " + lightFps);
            if (lightNWidths.Any(w => w > 0))
                sb.AppendLine("LightingNWidth: " + string.Join(",", lightNWidths.Select(w => IntStr(w > 0 ? w : 30))));
            if (lightLWidths.Any(w => w > 0))
                sb.AppendLine("LightingLWidth: " + string.Join(",", lightLWidths.Select(w => IntStr(w > 0 ? w : 30))));

            // Colours
            for (int i = 0; i < k; i++)
            {
                var bg = hasColBg[i] ? colBgs[i] : new OsuColor(0, 0, 0, 180);
                sb.AppendLine("Colour" + (i + 1) + ": " + bg.IniRgba);
            }
            for (int i = 0; i < k; i++)
                sb.AppendLine("ColourLight" + (i + 1) + ": " + colLightTint[i].IniRgba);
            if (anyColLine) sb.AppendLine("ColourColumnLine: " + colLineColor.IniRgba);
            sb.AppendLine("ColourBarline: " + barCol.IniRgba);

            // Stage sprites
            sb.AppendLine("StageLeft: " + stageLeftPath);
            sb.AppendLine("StageRight: " + stageRightPath);
            sb.AppendLine("StageBottom: " + stageBottomPath);
            sb.AppendLine("StageHint: " + stageHintPath);
            sb.AppendLine("StageLight: " + stageLightPath);
            sb.AppendLine("LightingN: " + lightingNPath);
            sb.AppendLine("LightingL: " + lightingLPath);

            // Judgement sprites
            foreach (var kv in hitGradePaths)
                sb.AppendLine(kv.Key + ": " + kv.Value);

            // Per-column Notes (NoteImage{i}, H, L, T) & Keys (KeyImage{i}, D)
            for (int i = 0; i < k; i++)
            {
                var lane = lay.Lanes[i];
                var p = lane.Part;
                int noteType = (int)doc.Number(p, "type", 2);
                bool single = noteType != 2 && noteType != 3;
                var tap = imgs.Texture(p, "tex");
                var body = imgs.Texture(p, "tex2");
                var head = body != null ? (single ? body : imgs.Texture(p, "tex5") ?? tap) : tap;
                var tail = single ? head : imgs.Texture(p, "tex3");

                // Exact pixel aspect ratio so osu! WidthForNoteHeightScale * (pxH/pxW) == NearH / 1.5
                double noteH480 = lane.NearH * Scale720To480;
                double targetRatioHOverW = noteH480 / Math.Max(1.0, minColW480);
                int notePxW = (int)Clamp(Math.Round(lane.NearW * Scale720To2xPx), 64, 512);
                int notePxH = (int)Clamp(Math.Round(notePxW * targetRatioHOverW), 2, 1024);

                string tapPath = tap != null ? PutSprite2x(ns + "/note" + i, BakePartImage(tap, p, notePxW, notePxH)) : PutBlank();
                string headPath = head == null ? tapPath
                    : ReferenceEquals(head, tap) ? tapPath
                    : PutSprite2x(ns + "/note" + i + "H", BakePartImage(head, p, notePxW, notePxH));

                string bodyPath;
                string tailPath;
                if (effectiveLnCut > 0.5 && body != null)
                {
                    byte[] cleanBodyBytes = body.Bytes;
                    if (sourceHasTopBand && ReverseSkin.DetectAndStripTopTransparent(cleanBodyBytes, out _, out var stripped))
                        cleanBodyBytes = stripped;
                    var cleanPic = new Picture { File = body.File, Bytes = cleanBodyBytes, Width = body.Width, Height = body.Height };
                    int bw = (int)Clamp(body.Width, 16, 256);
                    int bh = (int)Clamp(body.Height, 4, 512);
                    byte[] bakedBody = BakePartImage(cleanPic, p, bw, bh);
                    byte[] bakedTail = (tail != null && !IsTransparentPng(tail.Bytes))
                        ? BakePartImage(tail, p, 128, (int)Clamp(Math.Round(128.0 * lane.NearH / Math.Max(1.0, lane.NearW)), 8, 512), extraFlipY: false)
                        : null;
                    byte[] percyPng = BuildOsuPercyBodyPng(bakedBody, bakedTail, effectiveLnCut, lane.NearW, lane.NearH, noteType == 3);
                    string relBase = ns + "/note" + i + "L";
                    PutFile(relBase + ".png", percyPng);
                    bodyPath = relBase;
                    tailPath = PutBlank();
                }
                else
                {
                    if (body == null)
                    {
                        bodyPath = tapPath;
                    }
                    else
                    {
                        byte[] cleanBodyBytes = body.Bytes;
                        if (sourceHasTopBand && ReverseSkin.DetectAndStripTopTransparent(cleanBodyBytes, out _, out var stripped))
                            cleanBodyBytes = stripped;
                        var cleanPic = new Picture { File = body.File, Bytes = cleanBodyBytes, Width = body.Width, Height = body.Height };
                        int bw = (int)Clamp(body.Width, 16, 512);
                        int bh = (int)Clamp(body.Height, 4, 1024);
                        bodyPath = PutSprite2x(ns + "/note" + i + "L", BakePartImage(cleanPic, p, bw, bh));
                    }

                    if (tail == null || IsTransparentPng(tail.Bytes))
                    {
                        tailPath = PutBlank();
                    }
                    else
                    {
                        // Vertically flip tail in downscroll so osu!'s inverted tail orientation renders it right-side-up!
                        bool flipTail = !lay.UpsideDown;
                        tailPath = PutSprite2x(ns + "/note" + i + "T", BakePartImage(tail, p, notePxW, notePxH, extraFlipY: flipTail));
                    }
                }

                sb.AppendLine("NoteImage" + i + ": " + tapPath);
                sb.AppendLine("NoteImage" + i + "H: " + headPath);
                sb.AppendLine("NoteImage" + i + "L: " + bodyPath);
                sb.AppendLine("NoteImage" + i + "T: " + tailPath);

                // Keys (KeyImage{i}, KeyImage{i}D) — strictly validated on-lane & snapped to exact integer HitPosition
                string keyUpPath = PutBlank(), keyDnPath = PutBlank();
                if (validKey[i] && doc.Parts.TryGetValue("key-" + (i + 1), out var kp))
                {
                    var kUp = imgs.Texture(kp, "tex");
                    var kDn = imgs.Texture(kp, "tex2") ?? kUp;
                    var probe = kUp ?? kDn;
                    if (probe != null && PartBox720(doc, kp, probe, out _, out double kb, out double kw, out double kh))
                    {
                        double rawDistFromEdge = lay.UpsideDown ? (Height720 - (kb + kh)) : kb;
                        double distFromEdge = Math.Max(0, rawDistFromEdge + hitSnapDelta720);
                        double totalH720 = distFromEdge + kh;
                        int pxW = (int)Clamp(Math.Round(colW480[i] * OsuSkin.StableScale * 2.0), 16, 512);
                        int pxTotalH = (int)Clamp(Math.Round(totalH720 * Scale720To2xPx), 2, 1024);
                        int pxKeyH = (int)Clamp(Math.Round(kh * Scale720To2xPx), 1, pxTotalH);
                        int pxPadEdge = Math.Max(0, pxTotalH - pxKeyH);

                        keyUpPath = kUp != null && !IsTransparentPng(kUp.Bytes)
                            ? PutSprite2x(ns + "/key" + i, PlaceKeySprite(kUp, kp, pxW, pxTotalH, pxKeyH, pxPadEdge, lay.UpsideDown))
                            : PutBlank();
                        keyDnPath = ReferenceEquals(kDn, kUp) ? keyUpPath
                            : (kDn != null && !IsTransparentPng(kDn.Bytes)
                                ? PutSprite2x(ns + "/key" + i + "D", PlaceKeySprite(kDn, kp, pxW, pxTotalH, pxKeyH, pxPadEdge, lay.UpsideDown))
                                : PutBlank());
                    }
                }
                sb.AppendLine("KeyImage" + i + ": " + keyUpPath);
                sb.AppendLine("KeyImage" + i + "D: " + keyDnPath);
            }

            return sb.ToString();
        }

        static bool IsValidOnLaneKey(StraightLayout lay, LaneGeom lane, double bx, double by, double bw, double bh)
        {
            double bcx = bx + bw * 0.5;
            if (Math.Abs(bcx - lane.NearX) > Math.Max(lane.NearW * 0.65, 45.0)) return false;
            if (bw < lane.NearW * 0.35 || bw > lane.NearW * 1.85) return false;
            if (bh > Height720 * 0.55) return false;
            if (!lay.UpsideDown)
            {
                // Downscroll receptor must live in the lower half near HitPosition
                if (by > lay.HitY720 + lay.AvgNoteH * 2.2 + 60.0) return false;
                if (by + bh > Height720 * 0.55) return false;
            }
            else
            {
                if (by + bh < lay.HitY720 - lay.AvgNoteH * 2.2 - 60.0) return false;
                if (by < Height720 * 0.45) return false;
            }
            return true;
        }

        static bool IsValidOnLanePress(StraightLayout lay, LaneGeom lane, double bx, double by, double bw, double bh)
        {
            double bcx = bx + bw * 0.5;
            if (Math.Abs(bcx - lane.NearX) > Math.Max(lane.NearW * 0.65, 45.0)) return false;
            if (bw < lane.NearW * 0.35 || bw > lane.NearW * 1.85) return false;
            double edgeDist = lay.UpsideDown ? (Height720 - (by + bh)) : by;
            double hitDist = lay.UpsideDown ? (Height720 - lay.HitY720) : lay.HitY720;
            if (Math.Abs(edgeDist - hitDist) > 220.0) return false;
            return true;
        }

        static bool IsValidOnLaneHit(StraightLayout lay, LaneGeom lane, double bx, double by, double bw, double bh)
        {
            double bcx = bx + bw * 0.5, bcy = by + bh * 0.5;
            if (Math.Abs(bcx - lane.NearX) > Math.Max(lane.NearW * 0.85, 60.0)) return false;
            if (bw > lane.NearW * 5.0 || bh > Height720 * 0.9) return false;
            if (Math.Abs(bcy - lay.HitY720) > Math.Max(220.0, lay.AvgNoteH * 3.0)) return false;
            return true;
        }

        static byte[] PlaceKeySprite(Picture pic, Part kp, int canvasW, int canvasH, int drawH, int padFromEdge, bool upsideDown)
        {
            byte[] baked = BakePartImage(pic, kp, canvasW, drawH, extraFlipY: upsideDown, forceKeyBlack: false);
            if (padFromEdge <= 1) return baked;
            using (var ms = new MemoryStream(baked))
            using (var src = new Bitmap(ms))
            using (var dst = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                int y = upsideDown ? padFromEdge : 0;
                g.DrawImage(src, 0, y, canvasW, drawH);
                return Images.Encode(dst);
            }
        }

        // Center LightingN / LightingL vertically on HitY720 so upward-anchored Malody hit flashes
        // (e.g. Hatsune Miku anchor=7, pos.y=0) do not drop below HitPosition in osu!mania.
        static byte[] PlaceCenteredHitFrame(Picture pic, Part p, int drawW, int drawH, double dyFromHit720)
        {
            byte[] baked = BakePartImage(pic, p, drawW, drawH, forceKeyBlack: true);
            int shiftPx = (int)Math.Round(dyFromHit720 * Scale720To2xPx);
            if (Math.Abs(shiftPx) <= 4) return baked;
            int halfH = Math.Min(512, (int)Math.Ceiling(drawH * 0.5) + Math.Abs(shiftPx));
            int canvasH = Math.Max(drawH, halfH * 2);
            // Positive dyFromHit720 = hit center is ABOVE HitY720 -> draw higher (smaller top-down y)
            int y = (canvasH / 2) - shiftPx - (drawH / 2);
            using (var ms = new MemoryStream(baked))
            using (var src = new Bitmap(ms))
            using (var dst = new Bitmap(drawW, canvasH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.DrawImage(src, 0, y, drawW, drawH);
                return Images.Encode(dst);
            }
        }

        string ExportHitLighting(Mui doc, Images imgs, StraightLayout lay, string prefix, string outBase, int[] outWidths480)
        {
            int k = lay.Keys;
            Part first = null;
            double firstW = 0;
            for (int i = 0; i < k; i++)
            {
                if (!doc.Parts.TryGetValue(prefix + (i + 1), out var p)) continue;
                var ser = imgs.Frames(p, "frame", true);
                var pic = ser?.Items.FirstOrDefault() ?? imgs.Texture(p, "tex");
                if (pic == null) continue;
                if (!PartBox720(doc, p, pic, out double hx, out double hb, out double w, out double h)) continue;
                if (!IsValidOnLaneHit(lay, lay.Lanes[i], hx, hb, w, h)) continue;
                if (first == null)
                {
                    first = p;
                    firstW = w;
                    int pxW = (int)Clamp(Math.Round(w * Scale720To2xPx), 4, 1024);
                    int pxH = (int)Clamp(Math.Round(h * Scale720To2xPx), 4, 1024);
                    double dy = (hb + h * 0.5) - lay.HitY720;
                    var items = ser != null ? ser.Items : new List<Picture> { pic };
                    var baked = items.Select(it => PlaceCenteredHitFrame(it, p, pxW, pxH, dy)).ToList();
                    PutAnim2x(outBase, baked);
                }
                outWidths480[i] = firstW > 0 ? (int)Clamp(Math.Round(30.0 * (w / firstW)), 1, 300) : 30;
            }
            return first != null ? outBase : PutBlank();
        }

        string CompositeStageEdge(string outBase, List<Tuple<Part, Picture, double, double, double, double>> decos, double edgeX720, bool isLeft, Mui doc)
        {
            if (decos.Count == 0) return PutBlank();
            double minX = isLeft ? Math.Max(0, decos.Min(d => d.Item3)) : edgeX720;
            double maxX = isLeft ? edgeX720 : Math.Min(doc.SourceWidth, decos.Max(d => d.Item3 + d.Item5));
            double spanW720 = maxX - minX;
            if (spanW720 < 1) return PutBlank();

            int pxW = (int)Clamp(Math.Round(spanW720 * Scale720To2xPx), 2, 1536);
            int pxH = 1536; // 768 * 2 (@2x full screen height)
            double sx = pxW / spanW720, sy = pxH / Height720;

            using (var canvas = new Bitmap(pxW, pxH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                foreach (var d in decos)
                {
                    int dx = (int)Math.Round((d.Item3 - minX) * sx);
                    int dy = (int)Math.Round((Height720 - (d.Item4 + d.Item6)) * sy);
                    int dw = Math.Max(1, (int)Math.Round(d.Item5 * sx));
                    int dh = Math.Max(1, (int)Math.Round(d.Item6 * sy));
                    DrawDecoration(g, d.Item1, d.Item2, doc, dx, dy, dw, dh);
                }
                byte[] png = Images.Encode(canvas);
                return IsTransparentPng(png) ? PutBlank() : PutSprite2x(outBase, png);
            }
        }

        string CompositeStageHint(string outBase, List<Tuple<Part, Picture, double, double, double, double>> decos, StraightLayout lay, Mui doc)
        {
            if (decos.Count == 0) return PutBlank();
            double maxHalfH = decos.Max(d => Math.Max(Math.Abs(d.Item4 - lay.HitY720), Math.Abs(d.Item4 + d.Item6 - lay.HitY720)));
            double totalH720 = Math.Max(2.0, maxHalfH * 2.0);
            // Compensate for LegacyHitTarget.cs:45 Scale.Y = 0.9 * 1.6025
            int pxW = (int)Clamp(Math.Round(lay.StageWidth * Scale720To2xPx), 16, 1536);
            int pxH = (int)Clamp(Math.Round((totalH720 / OsuSkin.StageHintScaleY) * Scale720To2xPx), 2, 512);
            double sx = pxW / lay.StageWidth, sy = pxH / totalH720;
            double topY = lay.HitY720 + maxHalfH;

            using (var canvas = new Bitmap(pxW, pxH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                foreach (var d in decos)
                {
                    int dx = (int)Math.Round((d.Item3 - lay.StageLeft) * sx);
                    int dy = (int)Math.Round((topY - (d.Item4 + d.Item6)) * sy);
                    int dw = Math.Max(1, (int)Math.Round(d.Item5 * sx));
                    int dh = Math.Max(1, (int)Math.Round(d.Item6 * sy));
                    DrawDecoration(g, d.Item1, d.Item2, doc, dx, dy, dw, dh);
                }
                byte[] png = Images.Encode(canvas);
                return IsTransparentPng(png) ? PutBlank() : PutSprite2x(outBase, png);
            }
        }

        string CompositeStageBottom(string outBase, List<Tuple<Part, Picture, double, double, double, double>> decos, StraightLayout lay, Mui doc)
        {
            if (decos.Count == 0) return PutBlank();
            double cx = lay.StageLeft + lay.StageWidth * 0.5;
            double halfW = decos.Max(d => Math.Max(Math.Abs(d.Item3 - cx), Math.Abs(d.Item3 + d.Item5 - cx)));
            double totalW720 = Math.Max(4.0, halfW * 2.0);
            double totalH720 = lay.UpsideDown
                ? Math.Max(2.0, Height720 - decos.Min(d => d.Item4))
                : Math.Max(2.0, decos.Max(d => d.Item4 + d.Item6));

            // LegacyStageForeground scales StageBottom by 1.6f in 768p (= 1.5x in 720p)
            double to2x = (2.0 / OsuSkin.StableScale) * Scale720To768;
            int pxW = (int)Clamp(Math.Round(totalW720 * to2x), 4, 1536);
            int pxH = (int)Clamp(Math.Round(totalH720 * to2x), 4, 512);
            double sx = pxW / totalW720, sy = pxH / totalH720;

            using (var canvas = new Bitmap(pxW, pxH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                foreach (var d in decos)
                {
                    int dx = (int)Math.Round((d.Item3 - (cx - halfW)) * sx);
                    int dy = lay.UpsideDown
                        ? (int)Math.Round((Height720 - (d.Item4 + d.Item6)) * sy)
                        : (int)Math.Round((totalH720 - (d.Item4 + d.Item6)) * sy);
                    int dw = Math.Max(1, (int)Math.Round(d.Item5 * sx));
                    int dh = Math.Max(1, (int)Math.Round(d.Item6 * sy));
                    DrawDecoration(g, d.Item1, d.Item2, doc, dx, dy, dw, dh);
                }
                byte[] png = Images.Encode(canvas);
                return IsTransparentPng(png) ? PutBlank() : PutSprite2x(outBase, png);
            }
        }

        static void DrawDecoration(Graphics g, Part part, Picture pic, Mui doc, int x, int y, int w, int h)
        {
            int op = (int)Math.Round(Clamp(doc.Number(part, "opacity", 100), 0, 100));
            if (op <= 0) return;
            var tint = ParseMuiColor(part);
            tint.A = (byte)Math.Round(tint.A * op / 100.0);
            float rot = (float)doc.Number(part, "rotate", 0);
            var saved = g.Save();
            try
            {
                if (Math.Abs(rot) > 0.1f)
                {
                    float cx = x + w * 0.5f, cy = y + h * 0.5f;
                    g.TranslateTransform(cx, cy);
                    g.RotateTransform(rot);
                    g.TranslateTransform(-cx, -cy);
                }
                if (pic == null)
                {
                    using (var br = new SolidBrush(Color.FromArgb(tint.A, tint.R, tint.G, tint.B)))
                        g.FillRectangle(br, x, y, w, h);
                    return;
                }
                byte[] baked = BakePartImage(pic, part, Math.Max(1, w), Math.Max(1, h));
                using (var ms = new MemoryStream(baked))
                using (var bmp = new Bitmap(ms))
                    g.DrawImage(bmp, x, y, w, h);
            }
            finally { g.Restore(saved); }
        }

        static bool IsAnimVisible(List<byte[]> frames)
            => frames != null && frames.Count > 0 && frames.Any(b => b != null && !IsTransparentPng(b));

        // Adaptive color + subtle scale derivation so Malody 4 grades expand cleanly into 6 visually distinct osu! grades
        // while keeping the original skin's typography & style.
        static byte[] DeriveJudgeVariant(byte[] srcPng, bool forHit300)
        {
            if (srcPng == null || IsTransparentPng(srcPng)) return srcPng;
            using (var ms = new MemoryStream(srcPng))
            using (var raw = new Bitmap(ms))
            using (var src = OsuSkin.CloneArgb(raw))
            {
                int w = src.Width, h = src.Height;
                long sr = 0, sg = 0, sb = 0, n = 0;
                int stepX = Math.Max(1, w / 48), stepY = Math.Max(1, h / 24);
                for (int y = 0; y < h; y += stepY)
                {
                    for (int x = 0; x < w; x += stepX)
                    {
                        var px = src.GetPixel(x, y);
                        if (px.A >= 40) { sr += px.R; sg += px.G; sb += px.B; n++; }
                    }
                }
                double avgR = n > 0 ? sr / (double)n : 200;
                double avgG = n > 0 ? sg / (double)n : 200;
                double avgB = n > 0 ? sb / (double)n : 200;

                double tr, tg, tb, bright, scale;
                if (forHit300)
                {
                    bool alreadyGold = avgR > 180 && avgG > 140 && avgB < 135 && (avgR - avgB) > 55;
                    if (alreadyGold) { tr = 255; tg = 132; tb = 36; bright = 0.90; scale = 0.90; }
                    else             { tr = 255; tg = 206; tb = 48; bright = 0.95; scale = 0.92; }
                }
                else
                {
                    bool alreadyPurple = avgR > 125 && avgB > 135 && avgG < 115;
                    if (alreadyPurple) { tr = 240; tg = 112; tb = 48; bright = 0.88; scale = 0.90; }
                    else               { tr = 196; tg = 98;  tb = 255; bright = 0.92; scale = 0.90; }
                }

                var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] row = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr ptr = IntPtr.Add(data.Scan0, y * data.Stride);
                        System.Runtime.InteropServices.Marshal.Copy(ptr, row, 0, row.Length);
                        for (int i = 0; i < row.Length; i += 4)
                        {
                            if (row[i + 3] == 0) continue;
                            double b = row[i], g = row[i + 1], r = row[i + 2];
                            double lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                            double white = Math.Min(r, Math.Min(g, b)) / 255.0;
                            double nr = (lum * tr + white * 0.22 * (255.0 - tr)) * 0.82 + r * 0.18;
                            double ng = (lum * tg + white * 0.22 * (255.0 - tg)) * 0.82 + g * 0.18;
                            double nb = (lum * tb + white * 0.22 * (255.0 - tb)) * 0.82 + b * 0.18;
                            row[i]     = (byte)Clamp(Math.Round(nb * bright), 0, 255);
                            row[i + 1] = (byte)Clamp(Math.Round(ng * bright), 0, 255);
                            row[i + 2] = (byte)Clamp(Math.Round(nr * bright), 0, 255);
                        }
                        System.Runtime.InteropServices.Marshal.Copy(row, 0, ptr, row.Length);
                    }
                }
                finally { src.UnlockBits(data); }

                int dw = Math.Max(1, (int)Math.Round(w * scale));
                int dh = Math.Max(1, (int)Math.Round(h * scale));
                using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(src, (w - dw) / 2, (h - dh) / 2, dw, dh);
                    return Images.Encode(dst);
                }
            }
        }

        static byte[] RenderUniversalJudge2x(string label, Color topColor, Color botColor, Color? glowColor = null)
        {
            const int w = 420, h = 128;
            float fontPx = label.Length >= 4 ? 68f : 76f;
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var family = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                path.AddString(label, family, (int)FontStyle.Bold, fontPx, new RectangleF(0, 0, w, h), sf);
                if (glowColor.HasValue)
                {
                    using (var gpen1 = new Pen(Color.FromArgb(45, glowColor.Value), 20f) { LineJoin = LineJoin.Round })
                        g.DrawPath(gpen1, path);
                    using (var gpen2 = new Pen(Color.FromArgb(90, glowColor.Value), 12f) { LineJoin = LineJoin.Round })
                        g.DrawPath(gpen2, path);
                }
                using (var sm = new Matrix())
                {
                    sm.Translate(2f, 4f);
                    using (var spath = (GraphicsPath)path.Clone())
                    {
                        spath.Transform(sm);
                        using (var sbr = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
                            g.FillPath(sbr, spath);
                    }
                }
                using (var pen = new Pen(Color.FromArgb(235, 12, 16, 24), 6.0f) { LineJoin = LineJoin.Round })
                    g.DrawPath(pen, path);
                using (var grad = new LinearGradientBrush(new RectangleF(0, 16, w, h - 32), topColor, botColor, LinearGradientMode.Vertical))
                    g.FillPath(grad, path);
                return Images.Encode(bmp);
            }
        }

        static byte[] RenderUniversalRainbowJudge2x(string label)
        {
            const int w = 420, h = 128;
            float fontPx = 78f;
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var family = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                path.AddString(label, family, (int)FontStyle.Bold, fontPx, new RectangleF(0, 0, w, h), sf);
                var bounds = path.GetBounds();
                if (bounds.Width < 10) bounds = new RectangleF(90, 20, 240, 88);

                // Soft iridescent outer glow (cyan + magenta) so rainbow 300 pops unmistakably over yellow 300
                using (var glowBrush = new LinearGradientBrush(new RectangleF(bounds.Left - 24, 0, bounds.Width + 48, h),
                    Color.FromArgb(75, 96, 245, 255), Color.FromArgb(75, 255, 128, 240), LinearGradientMode.Horizontal))
                using (var gpen1 = new Pen(glowBrush, 22f) { LineJoin = LineJoin.Round })
                using (var gpen2 = new Pen(Color.FromArgb(115, 225, 252, 255), 11f) { LineJoin = LineJoin.Round })
                {
                    g.DrawPath(gpen1, path);
                    g.DrawPath(gpen2, path);
                }
                using (var sm = new Matrix())
                {
                    sm.Translate(2f, 4f);
                    using (var spath = (GraphicsPath)path.Clone())
                    {
                        spath.Transform(sm);
                        using (var sbr = new SolidBrush(Color.FromArgb(165, 0, 0, 0)))
                            g.FillPath(sbr, spath);
                    }
                }
                using (var pen = new Pen(Color.FromArgb(235, 16, 20, 32), 6.0f) { LineJoin = LineJoin.Round })
                    g.DrawPath(pen, path);

                // Vivid horizontal rainbow gradient across "300" (cyan -> pink -> gold -> mint -> sky)
                using (var grad = new LinearGradientBrush(new RectangleF(bounds.Left - 2, bounds.Top, bounds.Width + 4, bounds.Height),
                    Color.White, Color.White, 12f))
                {
                    grad.InterpolationColors = new ColorBlend
                    {
                        Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f },
                        Colors = new[]
                        {
                            Color.FromArgb(115, 248, 255),
                            Color.FromArgb(255, 152, 242),
                            Color.FromArgb(255, 244, 148),
                            Color.FromArgb(132, 255, 198),
                            Color.FromArgb(118, 218, 255),
                        }
                    };
                    g.FillPath(grad, path);
                }
                // Crisp top glossy sheen for authentic osu!mania rainbow 300 finish
                using (var sheen = new LinearGradientBrush(new RectangleF(0, bounds.Top, w, bounds.Height * 0.52f),
                    Color.FromArgb(125, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
                    g.FillPath(sheen, path);

                return Images.Encode(bmp);
            }
        }

        internal static byte[] RenderUniversalGradePng(string gradeKey)
        {
            var original = OsuDefaultJudges.Resolve(null, "mania-hit" + gradeKey)?.First;
            return original?.PngBytes ?? RenderLegacyGrade(gradeKey);
        }

        internal static bool IsLegacyGrade(byte[] bytes, string gradeKey)
        {
            OsuSim.ReadPngSize(bytes,out int w,out int h);
            if (w != 420 || h != 128) return false;
            var expected = RenderLegacyGrade(gradeKey);
            if (bytes.SequenceEqual(expected)) return true;
            // GDI+ emits different pHYs chunks in the GUI and the CLI. Compare
            // the re-encoded pixels before migrating any old bridge fallback.
            try
            {
                using (var a = Images.Decode(bytes,gradeKey))
                using (var b = Images.Decode(expected,gradeKey))
                    return Images.Encode(a).SequenceEqual(Images.Encode(b));
            }
            catch (ArgumentException) { return false; }
        }

        static byte[] RenderLegacyGrade(string gradeKey)
        {
            switch (gradeKey)
            {
                case "300g": return RenderUniversalRainbowJudge2x("300");
                case "300":  return RenderUniversalJudge2x("300",  Color.FromArgb(255, 244, 154), Color.FromArgb(255, 179, 32));
                case "200":  return RenderUniversalJudge2x("200",  Color.FromArgb(162, 240, 255), Color.FromArgb(44, 168, 255));
                case "100":  return RenderUniversalJudge2x("100",  Color.FromArgb(164, 255, 173), Color.FromArgb(44, 212, 107));
                case "50":   return RenderUniversalJudge2x("50",   Color.FromArgb(232, 180, 255), Color.FromArgb(163, 85, 232));
                default:     return RenderUniversalJudge2x("MISS", Color.FromArgb(255, 148, 148), Color.FromArgb(229, 57, 53));
            }
        }

        string PutUniversalJudge(string gradeKey)
        {
            string stem = "mania/judge-" + gradeKey;
            if (oskFiles.ContainsKey(stem + "@2x.png")) return stem;
            var original = OsuDefaultJudges.Resolve(null, "mania-hit" + gradeKey);
            if (original == null) Warn(OsuSim.NoDefaultJudge);
            else if (original.Frames.Count > 1)
                PutAnim2x(stem, original.Frames.Select(f => f.PngBytes).ToList());
            return PutSprite2x(stem, RenderUniversalGradePng(gradeKey));
        }

        // Crisp universal osu! bitmap font (Score, Accuracy %, and Combo) with dark outline & soft shadow
        // so every exported .osk renders readable Score, 100.00% Acc, and Combo reliably on any background.
        static byte[] RenderOsuGlyph2x(string ch, float fontPx, int canvasW, int canvasH, Color fillColor)
        {
            using (var bmp = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var family = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                path.AddString(ch, family, (int)FontStyle.Bold, fontPx, new RectangleF(0, 0, canvasW, canvasH), sf);
                using (var shadowMatrix = new Matrix())
                {
                    shadowMatrix.Translate(2f, 3f);
                    using (var spath = (GraphicsPath)path.Clone())
                    {
                        spath.Transform(shadowMatrix);
                        using (var sbr = new SolidBrush(Color.FromArgb(145, 0, 0, 0)))
                            g.FillPath(sbr, spath);
                    }
                }
                using (var pen = new Pen(Color.FromArgb(220, 12, 16, 24), Math.Max(3.0f, fontPx * 0.08f)) { LineJoin = LineJoin.Round })
                    g.DrawPath(pen, path);
                using (var br = new SolidBrush(fillColor))
                    g.FillPath(br, path);
                return Images.Encode(bmp);
            }
        }

        void ExportUniversalOsuFonts()
        {
            // Score & Accuracy font (score-0..9, dot, percent, comma, x)
            for (int d = 0; d < 10; d++)
                PutSprite2x("score-" + d, RenderOsuGlyph2x(d.ToString(CultureInfo.InvariantCulture), 54f, 44, 68, Color.White));
            PutSprite2x("score-dot", RenderOsuGlyph2x(".", 54f, 22, 68, Color.White));
            PutSprite2x("score-comma", RenderOsuGlyph2x(",", 54f, 22, 68, Color.White));
            PutSprite2x("score-percent", RenderOsuGlyph2x("%", 46f, 54, 68, Color.White));
            PutSprite2x("score-x", RenderOsuGlyph2x("x", 46f, 38, 68, Color.White));

            // Combo font (combo-0..9, combo-x) — slightly larger & bright crisp white
            for (int d = 0; d < 10; d++)
                PutSprite2x("combo-" + d, RenderOsuGlyph2x(d.ToString(CultureInfo.InvariantCulture), 70f, 56, 86, Color.White));
            PutSprite2x("combo-x", RenderOsuGlyph2x("x", 56f, 44, 86, Color.White));
        }

        void ExportGlobalHudAndAudio(Archive archive, Mui doc, Images imgs,
            out bool hasScoreDigits, out int scoreOverlap, out bool hasComboDigits, out int comboOverlap)
        {
            // Always provide a clean universal bitmap font for Score, Acc, and Combo in osu!mania
            ExportUniversalOsuFonts();
            hasScoreDigits = true; scoreOverlap = 2;
            hasComboDigits = true; comboOverlap = 2;

            // HP bar (scorebar-bg + scorebar-colour + transparent ki markers)
            if (doc.Parts.TryGetValue("hp-1", out var hpPart))
            {
                var hpPic = imgs.Texture(hpPart, "tex");
                if (hpPic != null && PartBox720(doc, hpPart, hpPic, out _, out _, out double hw, out double hh))
                {
                    int pw = (int)Clamp(Math.Round(hw * Scale720To2xPx), 8, 1536);
                    int ph = (int)Clamp(Math.Round(hh * Scale720To2xPx), 4, 256);
                    PutSprite2x("scorebar-colour", BakePartImage(hpPic, hpPart, pw, ph));
                    if (doc.Parts.TryGetValue("_osu_scorebar_bg", out var bgPart) || doc.Parts.TryGetValue("_hud_hp_bg", out bgPart))
                    {
                        var bgPic = imgs.Texture(bgPart, "tex");
                        if (bgPic != null && PartBox720(doc, bgPart, bgPic, out _, out _, out double bw, out double bh))
                        {
                            int bpw = (int)Clamp(Math.Round(bw * Scale720To2xPx), 8, 2732);
                            int bph = (int)Clamp(Math.Round(bh * Scale720To2xPx), 4, 1572);
                            PutSprite2x("scorebar-bg", BakePartImage(bgPic, bgPart, bpw, bph));
                        }
                    }
                    if (!oskFiles.ContainsKey("scorebar-bg@2x.png"))
                        PutFile("scorebar-bg.png", OsuSkin.MakeTransparentPng());
                    PutFile("scorebar-ki.png", OsuSkin.MakeTransparentPng());
                    PutFile("scorebar-kidanger.png", OsuSkin.MakeTransparentPng());
                    PutFile("scorebar-kidanger2.png", OsuSkin.MakeTransparentPng());
                }
            }

            // Skip / Pause
            if (doc.Parts.TryGetValue("skip", out var skipPart))
            {
                var ser = imgs.Frames(skipPart, "frame", true);
                var pic = ser?.Items.FirstOrDefault() ?? imgs.Texture(skipPart, "tex");
                if (pic != null && PartBox720(doc, skipPart, pic, out _, out _, out double sw, out double sh))
                {
                    int pw = (int)Clamp(Math.Round(sw * Scale720To2xPx), 16, 640);
                    int ph = (int)Clamp(Math.Round(sh * Scale720To2xPx), 16, 320);
                    var frames = (ser != null ? ser.Items : new List<Picture> { pic }).Select(it => BakePartImage(it, skipPart, pw, ph)).ToList();
                    PutAnim2x("play-skip", frames);
                }
            }

            // Hit sounds (@best / @cool / @good -> normal-hitnormal, soft-hitnormal, drum-hitnormal)
            string soundPath = null;
            foreach (var key in new[] { "best", "cool", "good" })
            {
                if (doc.Sounds.TryGetValue(key, out string spath) && archive.Has(spath))
                {
                    soundPath = spath;
                    break;
                }
            }
            if (soundPath != null)
            {
                string ext = Path.GetExtension(soundPath).ToLowerInvariant();
                if (ext == ".wav" || ext == ".ogg" || ext == ".mp3")
                {
                    try
                    {
                        byte[] data = archive.Read(soundPath, 32 << 20);
                        PutFile("normal-hitnormal" + ext, data);
                        PutFile("soft-hitnormal" + ext, data);
                        PutFile("drum-hitnormal" + ext, data);
                    }
                    catch { Warn("打击音效无法导出：" + soundPath); }
                }
            }
        }

        // Build authentic osu!mania Percy LN body (NoteBodyStyle: 1, 128x10000 1x PNG):
        // top `topGap` rows transparent = exact effectiveCut720 pixels in 720p,
        // optional right-side-up tail cap composited immediately below topGap so tail shape is preserved!
        internal static byte[] BuildOsuPercyBodyPng(byte[] bodyPng, byte[] tailCapPng, double cut720, double laneW720, double capH720, bool tiledSource)
        {
            const int outW = 128, outH = 10000;
            double pxPer720 = outW / Math.Max(1.0, laneW720);
            int topGap = (int)Clamp(Math.Round(cut720 * pxPer720), 1, 2000);

            using (var dst = new Bitmap(outW, outH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;

                Bitmap tailCrop = null;
                int drawCapH = 0;
                bool translucentCap = false;
                if (tailCapPng != null)
                {
                    try
                    {
                        using (var rawT = Images.Decode(tailCapPng, "osutail"))
                        using (var tBmp = OsuSkin.CloneArgb(rawT))
                        {
                            int tw = tBmp.Width, th = tBmp.Height;
                            int y0 = th, y1 = -1; long aSum = 0, aCnt = 0;
                            for (int y = 0; y < th; y++)
                                for (int x = 0; x < tw; x++)
                                {
                                    var px = tBmp.GetPixel(x, y);
                                    if (px.A > 8)
                                    {
                                        if (y < y0) y0 = y;
                                        if (y > y1) y1 = y;
                                        aSum += px.A; aCnt++;
                                    }
                                }
                            if (y1 >= y0 && aCnt > 0)
                            {
                                int ch = y1 - y0 + 1;
                                translucentCap = (aSum / aCnt) < 225;
                                tailCrop = new Bitmap(tw, ch, PixelFormat.Format32bppArgb);
                                using (var tg = Graphics.FromImage(tailCrop))
                                {
                                    tg.CompositingMode = CompositingMode.SourceCopy;
                                    tg.DrawImage(tBmp, new Rectangle(0, 0, tw, ch), new Rectangle(0, y0, tw, ch), GraphicsUnit.Pixel);
                                }
                                drawCapH = (int)Clamp(Math.Round(capH720 * (ch / (double)Math.Max(1, th)) * pxPer720), 4, 512);
                            }
                        }
                    }
                    catch { tailCrop?.Dispose(); tailCrop = null; }
                }

                try
                {
                    int bodyStartY = topGap + (drawCapH > 0 ? (translucentCap ? drawCapH : drawCapH / 2) : 0);
                    int bodyDrawH = Math.Max(1, outH - bodyStartY);
                    using (var rawB = Images.Decode(bodyPng, "osubody"))
                    using (var bBmp = OsuSkin.CloneArgb(rawB))
                    {
                        if (tiledSource && bBmp.Width > 0 && bBmp.Height > 0)
                        {
                            int tileH = Math.Max(8, (int)Math.Round(outW * (bBmp.Height / (double)bBmp.Width)));
                            g.SetClip(new Rectangle(0, bodyStartY, outW, bodyDrawH));
                            for (int y = bodyStartY; y < outH; y += tileH)
                                g.DrawImage(bBmp, new Rectangle(0, y, outW, tileH));
                            g.ResetClip();
                        }
                        else
                        {
                            // Draw stretched vertical strips via TextureBrush / DrawImage so uniform hold bodies stay crisp
                            using (var scaled = OsuSkin.ResizeBitmap(bBmp, outW, Math.Max(1, bBmp.Height)))
                            using (var attr = new ImageAttributes())
                            {
                                attr.SetWrapMode(WrapMode.TileFlipXY);
                                g.DrawImage(scaled, new Rectangle(0, bodyStartY, outW, bodyDrawH), 0, 0, outW, scaled.Height, GraphicsUnit.Pixel, attr);
                            }
                        }
                    }
                    if (tailCrop != null && drawCapH > 0)
                    {
                        using (var tAttr = new ImageAttributes())
                        {
                            tAttr.SetWrapMode(WrapMode.TileFlipXY);
                            g.DrawImage(tailCrop, new Rectangle(0, topGap, outW, drawCapH), 0, 0, tailCrop.Width, tailCrop.Height, GraphicsUnit.Pixel, tAttr);
                        }
                    }
                }
                finally { tailCrop?.Dispose(); }

                return Images.Encode(dst);
            }
        }

        public static Conversion.Result Convert(string input, string output, Action<string> log,
            double aspect = 16d / 9, double compensation = 0, string stockPath = null, JudgeMode judgeMode = JudgeMode.AutoDerive, double? lnCutPx = null,TrackLayout tracks=null)
        {
            string fullInput = Path.GetFullPath(input);
            string outDir = Path.GetFullPath(output);
            var format = Conversion.DetectFormat(fullInput);

            if (format == SkinFormat.OsuMania)
                throw new InvalidDataException("当前输入已是 osu!mania 皮肤，请选择转为 Malody 4.x 或 Malody V。");

            var tempDirs = new List<string>();
            var mszSources = new List<string>();
            string overrideTitle = "", overrideCreator = "";
            string srcLabel = format == SkinFormat.MalodyV ? "Malody V → osu!mania" : "Malody 4.x → osu!mania";

            double vSourceLnCut = 0;
            try
            {
                if (format == SkinFormat.MalodyV)
                {
                    string workDir = Path.Combine(Path.GetTempPath(), "keyskin-v2osu-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(workDir);
                    tempDirs.Add(workDir);
                    var rev = ReverseSkin.ConvertStraightPackage(fullInput, workDir, log, aspect, compensation, out overrideTitle, out overrideCreator, out vSourceLnCut);
                    mszSources.AddRange(rev.Files);
                    if (mszSources.Count == 0)
                        throw new InvalidDataException("未找到可转为 osu!mania 的直轨 Malody V 皮肤。");
                }
                else
                {
                    mszSources.Add(fullInput);
                }

                var exporter = new MalodyToOsu(judgeMode, lnCutPx, vSourceLnCut);
                var sections = new SortedDictionary<int, string>();
                var skippedReasons = new List<string>();
                int commonFps = 60;
                bool hudExported = false;
                bool hasScoreDigits = false, hasComboDigits = false;
                int scoreOverlap = 0, comboOverlap = 0;
                string title = overrideTitle, creator = overrideCreator;

                foreach (string src in mszSources)
                {
                    using (var archive = new Archive(src, format == SkinFormat.Malody4 ? stockPath : null))
                    {
                        var modes = archive.EntryPoints(aspect);
                        // Prioritize 4K first for global HUD extraction if present
                        var ordered = modes.OrderBy(kv => kv.Key == 4 ? 0 : 1).ThenBy(kv => kv.Key).ToList();
                        foreach (var kv in ordered)
                        {
                            int k = kv.Key;
                            if (sections.ContainsKey(k)) continue;
                            var doc = new Mui(archive, kv.Value, k, aspect);
                            if (string.IsNullOrEmpty(title))
                            {
                                var infoPath = archive.Closest("preview.json", kv.Value);
                                try
                                {
                                    var info = archive.Info(infoPath);
                                    if (info.TryGetValue("title", out var t) && t is string ts && !string.IsNullOrWhiteSpace(ts)) title = ts;
                                    if (info.TryGetValue("creator", out var c) && c is string cs && !string.IsNullOrWhiteSpace(cs)) creator = cs;
                                }
                                catch { }
                            }
                            if (string.IsNullOrEmpty(creator)) creator = doc.Creator;

                            using (var imgs = new Images(archive, doc))
                            {
                                if (!ValidateStraight4x(doc, imgs, k, out var straight, out string reason))
                                {
                                    skippedReasons.Add(reason);
                                    continue;
                                }
                                string secIni = exporter.BuildManiaSection(doc, imgs, straight, out int fps,tracks);
                                if (sections.Count == 0) commonFps = fps;
                                sections[k] = secIni;
                                if (!hudExported)
                                {
                                    exporter.ExportGlobalHudAndAudio(archive, doc, imgs,
                                        out hasScoreDigits, out scoreOverlap, out hasComboDigits, out comboOverlap);
                                    hudExported = true;
                                }
                            }
                        }
                    }
                }

                if (sections.Count == 0)
                {
                    string msg = skippedReasons.Count > 0 ? skippedReasons[0] : "未找到可转换的 2D 直轨 Key 布局。";
                    throw new InvalidDataException(msg);
                }

                string fallbackName = Directory.Exists(fullInput)
                    ? Path.GetFileName(fullInput.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : Path.GetFileNameWithoutExtension(fullInput);
                if (string.IsNullOrWhiteSpace(title)) title = fallbackName;
                title = SafeLine(title);
                creator = SafeLine(creator);

                // Build skin.ini
                var ini = new StringBuilder();
                ini.AppendLine("// Generated by MalodyKeyBridge 2.0.0 (" + srcLabel + ")");
                ini.AppendLine("[General]");
                ini.AppendLine("Name: " + title);
                ini.AppendLine("Author: " + creator);
                ini.AppendLine("Version: 2.7");
                ini.AppendLine("AnimationFramerate: " + commonFps);
                ini.AppendLine("CursorRotate: 0");
                ini.AppendLine("CursorExpand: 0");
                ini.AppendLine();
                ini.AppendLine("[Colours]");
                ini.AppendLine("MenuGlow: 0,78,155");
                ini.AppendLine();
                ini.AppendLine("[Fonts]");
                ini.AppendLine("ScorePrefix: " + (hasScoreDigits ? "score" : "score"));
                ini.AppendLine("ScoreOverlap: " + scoreOverlap.ToString(CultureInfo.InvariantCulture));
                ini.AppendLine("ComboPrefix: " + (hasComboDigits ? "combo" : (hasScoreDigits ? "score" : "score")));
                ini.AppendLine("ComboOverlap: " + (hasComboDigits ? comboOverlap : scoreOverlap).ToString(CultureInfo.InvariantCulture));
                ini.AppendLine();
                foreach (var kv in sections)
                    ini.AppendLine(kv.Value);

                exporter.PutFile("skin.ini", Utf8.GetBytes(ini.ToString()));

                Directory.CreateDirectory(outDir);
                string stem = CleanFileName(title, CleanFileName(fallbackName, "MalodySkin"));
                string tmp = Path.Combine(outDir, ".keyskin-osk-" + Guid.NewGuid().ToString("N") + ".tmp");
                var result = new Conversion.Result();
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        foreach (var kv in exporter.oskFiles)
                        {
                            var level = kv.Key.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                                ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                            Conversion.Write(zip, kv.Key, kv.Value, level);
                        }
                    }

                    // Self-verify generated .osk via OsuSkin parser
                    using (var checkArchive = new Archive(tmp, null, true))
                    {
                        var parsed = new OsuSkin(checkArchive, stem);
                        foreach (int k in sections.Keys)
                            if (!parsed.Mania.ContainsKey(k))
                                throw new InvalidDataException("生成的 .osk 缺少 " + k + "K 段落复读校验失败。");
                    }

                    string target = Conversion.Commit(tmp, outDir, stem, ".osk");
                    result.Files.Add(target);
                    log(Program.InputName(fullInput) + "   ·   " + srcLabel + "   ·   " + string.Join(" / ", sections.Keys.Select(k => k + "K")));
                    foreach (string s in skippedReasons) log("     · 已跳过非直轨：" + s);
                    foreach (string w in exporter.Warnings) log("     · " + w);
                    log("  已生成  " + Path.GetFileName(target) + "   ·   " + exporter.oskFiles.Count + " 个文件");
                    return result;
                }
                finally
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
            }
            finally
            {
                foreach (string d in tempDirs)
                    try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
            }
        }
    }
}
