using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed partial class ReverseSkin
    {
        Dictionary<VMsg, int> layerZ;
        HashSet<string> screenBlends;
        readonly Dictionary<string, string> slicedCache = new Dictionary<string, string>(StringComparer.Ordinal);
        int motionSerial, sliceSerial;

        static int ModuleLayer(VMsg m)
        {
            int l = m.M(6).I(7);
            return l >= 1 && l <= 4 ? l : 4;
        }

        static bool TrackLayer(int layer) => layer == 2 || layer == 3;

        // V's track layers (2 = TrackBelow, 3 = TrackAbove) live on the 1680x20000
        // track plane whose origin y=0 is the judge line. Map linearly onto 4.x's
        // tilted plane (zindex 1..98) so 4.3.7 applies perspective consistently.
        double TrackPlaneScaleX() => NotePlaneWidth(JudgeY) * Keys / 1680.0;

        double TrackScreenY(double ty)
        {
            double q = (KeyMeta.N(8) + ty) * Scale / 1.5;
            if (!ThreeD || VAngle <= 0) return Pivot + q;
            double a = VAngle * Math.PI / 180;
            double den = Math.Max(.001, 1 + q * Math.Sin(a) / 500);
            return (Pivot + q * (Math.Cos(a) + 360 * Math.Sin(a) / 500)) / den;
        }

        double TrackPlaneScaleY()
        {
            if (!ThreeD || VAngle <= 0) return OriginalPitch * Keys / 1680.0;
            var cam = new LegacyCamera(Angle);
            double near = cam.UnprojectY(JudgeY);
            double step = cam.UnprojectY(TrackScreenY(10.0)) - near;
            return step > .0001 ? step / 10.0 : TrackPlaneScaleX();
        }

        int ModuleZ(VMsg m)
        {
            if (layerZ == null) BuildLayerZ();
            return layerZ.TryGetValue(m, out int z) ? z : (ModuleLayer(m) == 1 ? -100 : 110);
        }

        void BuildLayerZ()
        {
            layerZ = new Dictionary<VMsg, int>();
            bool hasDefaultField = !Disabled.Contains(11);
            // Keep screen layers strictly outside 1..98 (4.3.7 attaches 1..98 to
            // the 3D track parent at 0x5AE120; note/bar containers sit at z=10).
            var ranges = new Dictionary<int, Tuple<int, int>>
            {
                { 1, Tuple.Create(-500, 0) },
                { 2, Tuple.Create(hasDefaultField ? 4 : 1, 9) },
                { 3, Tuple.Create(11, 98) },
                { 4, Tuple.Create(100, 900) }
            };
            for (int layer = 1; layer <= 4; layer++)
            {
                var list = Modules.Where(x => ModuleLayer(x) == layer).ToList();
                if (list.Count == 0) continue;
                var orders = list.Select(x => x.M(6).I(8)).Distinct().OrderBy(o => o).ToList();
                var span = ranges[layer];
                int lo = span.Item1, hi = span.Item2, capacity = hi - lo + 1;
                var rank = new Dictionary<int, int>();
                if (orders.Count == 1)
                {
                    rank[orders[0]] = layer == 1 ? hi : lo;
                }
                else if (orders.Count <= capacity)
                {
                    int offset = layer == 1 ? hi - (orders.Count - 1) : lo;
                    for (int i = 0; i < orders.Count; i++) rank[orders[i]] = offset + i;
                }
                else
                {
                    for (int i = 0; i < orders.Count; i++)
                        rank[orders[i]] = lo + (int)Math.Round((double)i * (capacity - 1) / (orders.Count - 1));
                }
                foreach (var mod in list) layerZ[mod] = rank[mod.M(6).I(8)];
            }
        }

        bool IsBridgeScreenBlend(VMsg m)
        {
            if (!IsBridge || string.IsNullOrEmpty(Script)) return false;
            if (screenBlends == null)
            {
                screenBlends = new HashSet<string>(StringComparer.Ordinal);
                var block = Regex.Match(Script, @"local\s+targets\s*=\s*\{([^}]*)\}");
                if (block.Success && Script.Contains("ScreenBlend"))
                    foreach (Match item in Regex.Matches(block.Groups[1].Value, @"'([^']*)'"))
                        screenBlends.Add(item.Groups[1].Value);
            }
            return screenBlends.Contains(Label(m));
        }

        static double EvalBasic(double value, int unitType, double unit, double extent, bool toRatio)
        {
            if (unitType == 0) return toRatio ? value / 100.0 : value / 100.0 * extent;
            if (unitType == 1) return toRatio ? value * unit / extent : value * unit;
            return 0;
        }

        static double EvalExtent(double value, int unitType, double unit, double extent, double fallback)
        {
            if (unitType == 0) return extent * value / 100.0;
            if (unitType == 1) return unit * value;
            return fallback;
        }

        // Returns {anchorX, anchorY, w, h} on the 4.x logical canvas (Width x 720, bottom y=0).
        // Callers such as ReverseNotes.NoteTouch subtract pivot offsets themselves.
        double[] Box(VMsg m, VMsg image = null, int lane = 0)
        {
            var p = m.M(6);
            int layer = ModuleLayer(m);
            bool track = TrackLayer(layer);
            double extentW = track ? 1680.0 : Width * 1.5;
            double extentH = track ? 20000.0 : 1080.0;
            double parentW = extentW;
            double parentH = track ? Math.Max(1.0, 20000.0 - KeyMeta.N(8)) : 1080.0;
            double unit = track ? 20000.0 / 1080.0 : 1.0;

            // 0x5BE070 ApplyBasicParam: anchors use parent rect, offsets use layer extent.
            double ax = EvalBasic(p.N(4), p.I(9), unit, extentW, true);
            double ay = EvalBasic(p.N(5), p.I(10), unit, extentH, true);
            double dx = EvalBasic(p.N(11), p.I(13), unit, extentW, false);
            double dy = EvalBasic(p.N(12), p.I(14), unit, extentH, false);
            bool anchorNote = p.I(15) != 0 && lane >= 1 && lane <= Keys;
            if (anchorNote && track) ax = (lane - 0.5) / Keys;

            double localX = ax * parentW + dx;
            double localY = ay * parentH + dy;

            // 0x5BE320 ApplyImageSize: fill omitted axis from source bitmap aspect ratio.
            double rw = 0, rh = 0;
            if (image != null)
            {
                string path = ImagePath(image);
                var org = string.IsNullOrEmpty(path) ? Size.Empty : PictureSize(path);
                double rawW = image.N(6), rawH = image.N(7);
                int wu = image.I(17), hu = image.I(18);
                bool hasW = Math.Abs(rawW) > 1e-4, hasH = Math.Abs(rawH) > 1e-4;
                if (hasW && hasH)
                {
                    rw = EvalExtent(rawW, wu, unit, extentW, org.Width);
                    rh = EvalExtent(rawH, hu, unit, extentH, org.Height);
                }
                else if (hasW)
                {
                    rw = EvalExtent(rawW, wu, unit, extentW, org.Width);
                    rh = org.Width > 0 ? rw * org.Height / org.Width : (m.I(2) == 5004 ? 0 : rw);
                }
                else if (hasH)
                {
                    rh = EvalExtent(rawH, hu, unit, extentH, org.Height);
                    rw = org.Height > 0 ? rh * org.Width / org.Height : (m.I(2) == 5004 ? 0 : rh);
                }
                else if (!org.IsEmpty)
                {
                    rw = org.Width;
                    rh = org.Height;
                }
            }

            if (!track)
            {
                double x4 = localX / 1.5;
                if (anchorNote)
                    x4 = TrackOrigin + (lane - (Keys + 1) * 0.5) * NoteTrackWidth(JudgeY) + dx / 1.5;
                return new[] { x4, localY / 1.5, rw / 1.5, rh / 1.5 };
            }

            var cam = new LegacyCamera(ThreeD ? Angle : 0);
            double near = cam.UnprojectY(JudgeY);
            double sx = TrackPlaneScaleX(), sy = TrackPlaneScaleY();
            double tx = TrackOrigin + (localX - 840.0) * sx;
            double ty = near + localY * sy;
            double tw = rw * sx;
            double th = rh * sy;

            // Clamp huge vertical solid track backdrops (e.g. 400-500% of 20000) to a safe
            // span covering the full 4.3.7 playfield without hitting OpenGL near/far clip planes.
            if (m.I(2) == 5004 && Math.Abs(p.N(3)) < 1e-3 && th > 2000)
            {
                int pivot = Math.Max(0, Math.Min(8, p.I(2)));
                double py = 1.0 - (pivot / 3) * 0.5;
                double yBot = ty - py * th, yTop = yBot + th;
                if (yBot < 0 && yTop > Height)
                {
                    double clampedBot = Math.Max(-200, yBot);
                    double clampedTop = Math.Min(1100, yTop);
                    th = clampedTop - clampedBot;
                    ty = clampedBot + py * th;
                }
            }
            // For unrotated tall 9-sliced track images whose stretch extends far above the top
            // of the screen with no top cap border (e.g. 300% track rails), clamp the top edge
            // above the viewport so baked 9-slice pixels stay crisp at the bottom cap.
            else if (m.I(2) == 5000 && image != null && Math.Abs(p.N(3)) < 1e-3 && th > 2000)
            {
                var slice = image.Ints(10).Take(4).ToArray();
                if (slice.Length == 4 && slice[1] <= 0 && slice[3] > 0)
                {
                    int pivot = Math.Max(0, Math.Min(8, p.I(2)));
                    double py = 1.0 - (pivot / 3) * 0.5;
                    double yBot = ty - py * th, yTop = yBot + th;
                    double minTop = yBot + slice[3] * sy + 20;
                    if (yTop > 1100 && minTop < yTop)
                    {
                        double clampedTop = Math.Max(minTop, 1100.0);
                        th = clampedTop - yBot;
                        ty = yBot + py * th;
                    }
                }
            }
            return new[] { tx, ty, tw, th };
        }

        // Bake Malody V's ModuleImage field 10 9-slice border [left, top, right, bottom]
        // (1 border pixel = 1 V layout unit) into a compact cached PNG so 4.3.7 renders
        // sliced bezels and rails without stretching fixed caps or text.
        string SliceImageFile(VMsg m, VMsg im, double[] box)
        {
            if (im == null || box == null) return ImageFile(im);
            var slice = im.Ints(10).Take(4).ToArray();
            if (slice.Length != 4 || (slice[0] <= 0 && slice[1] <= 0 && slice[2] <= 0 && slice[3] <= 0))
                return ImageFile(im);
            string path = ImagePath(im);
            string baseFile = FileAsset(path);
            if (string.IsNullOrEmpty(baseFile) || !baseFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                return baseFile;
            var srcSize = PictureSize(path);
            double w4 = Math.Abs(box[2]), h4 = Math.Abs(box[3]);
            if (srcSize.Width < 2 || srcSize.Height < 2 || w4 <= 1e-3 || h4 <= 1e-3)
                return baseFile;

            int srcW = srcSize.Width, srcH = srcSize.Height;
            int sl = Math.Max(0, Math.Min(srcW, slice[0]));
            int st = Math.Max(0, Math.Min(srcH, slice[1]));
            int sr = Math.Max(0, Math.Min(srcW, slice[2]));
            int sb = Math.Max(0, Math.Min(srcH, slice[3]));
            bool hasX = sl > 0 || sr > 0, hasY = st > 0 || sb > 0;
            if (sl + sr >= srcW) { sl = 0; sr = 0; hasX = false; }
            if (st + sb >= srcH) { st = 0; sb = 0; hasY = false; }
            if (!hasX && !hasY) return baseFile;

            bool track = TrackLayer(ModuleLayer(m));
            double ux = track ? TrackPlaneScaleX() : 1.0 / 1.5;
            double uy = track ? TrackPlaneScaleY() : 1.0 / 1.5;
            double l4 = hasX ? sl * ux : 0, r4 = hasX ? sr * ux : 0;
            double t4 = hasY ? st * uy : 0, b4 = hasY ? sb * uy : 0;
            if (l4 + r4 > w4 && l4 + r4 > 1e-6) { double s = w4 / (l4 + r4); l4 *= s; r4 *= s; }
            if (t4 + b4 > h4 && t4 + b4 > 1e-6) { double s = h4 / (t4 + b4); t4 *= s; b4 *= s; }

            double rL = l4 / w4, rR = r4 / w4, rT = t4 / h4, rB = b4 / h4;
            bool sameX = !hasX || (Math.Abs(rL - (double)sl / srcW) < .02 && Math.Abs(rR - (double)sr / srcW) < .02);
            bool sameY = !hasY || (Math.Abs(rT - (double)st / srcH) < .02 && Math.Abs(rB - (double)sb / srcH) < .02);
            if (sameX && sameY) return baseFile;

            int outW = hasX ? (int)Math.Round(ClampV(w4 / ux, 2, 2048)) : Math.Min(srcW, 2048);
            int outH = hasY ? (int)Math.Round(ClampV(h4 / uy, 2, 2048)) : Math.Min(srcH, 2048);
            if (!hasX && outW > 1024 && w4 < 512) outW = Math.Max(2, (int)Math.Round(w4 * 2));
            if (!hasY && outH > 1024 && h4 < 512) outH = Math.Max(2, (int)Math.Round(h4 * 2));

            int dL = hasX ? Math.Max(0, Math.Min(outW, (int)Math.Round(outW * rL))) : 0;
            int dR = hasX ? Math.Max(0, Math.Min(outW - dL, (int)Math.Round(outW * rR))) : 0;
            int dT = hasY ? Math.Max(0, Math.Min(outH, (int)Math.Round(outH * rT))) : 0;
            int dB = hasY ? Math.Max(0, Math.Min(outH - dT, (int)Math.Round(outH * rB))) : 0;

            string key = string.Join("|", baseFile, sl, st, sr, sb, outW, outH, dL, dT, dR, dB);
            if (slicedCache.TryGetValue(key, out var cached)) return cached;

            byte[] raw;
            if (!assets.TryGetValue(baseFile, out raw)) return baseFile;
            try
            {
                using (var src = Images.Decode(raw, baseFile))
                using (var dst = new Bitmap(outW, outH, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(dst))
                using (var attr = new ImageAttributes())
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    attr.SetWrapMode(WrapMode.TileFlipXY);

                    int[] sxArr = { 0, sl, srcW - sr, srcW };
                    int[] syArr = { 0, st, srcH - sb, srcH };
                    int[] dxArr = { 0, dL, outW - dR, outW };
                    int[] dyArr = { 0, dT, outH - dB, outH };
                    for (int iy = 0; iy < 3; iy++)
                    {
                        int sh = syArr[iy + 1] - syArr[iy], dh = dyArr[iy + 1] - dyArr[iy];
                        if (sh <= 0 || dh <= 0) continue;
                        for (int ix = 0; ix < 3; ix++)
                        {
                            int sw = sxArr[ix + 1] - sxArr[ix], dw = dxArr[ix + 1] - dxArr[ix];
                            if (sw <= 0 || dw <= 0) continue;
                            g.DrawImage(src, new Rectangle(dxArr[ix], dyArr[iy], dw, dh),
                                sxArr[ix], syArr[iy], sw, sh, GraphicsUnit.Pixel, attr);
                        }
                    }
                    string name = "kb_slice_" + (++sliceSerial) + ".png";
                    Asset(name, Images.Encode(dst));
                    slicedCache[key] = name;
                    return name;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
            {
                return baseFile;
            }
        }

        List<string> Layout(VMsg m, VMsg image = null, int lane = 0)
        {
            var box = Box(m, image, lane);
            var p = m.M(6);
            int pivot = Math.Max(0, Math.Min(8, p.I(2)));
            var props = new List<string>
            {
                "anchor=" + pivot,
                "pos=" + NotePair(box[0], box[1])
            };
            double w = Math.Abs(box[2]), h = Math.Abs(box[3]);
            if (image != null && (w > 1e-4 || h > 1e-4))
                props.Add("size=" + NotePair(w, h));
            props.Add("zindex=" + ModuleZ(m));

            int alpha = Math.Max(0, Math.Min(100, p.I(6)));
            if (alpha != 100) props.Add("opacity=" + alpha);

            double rot = p.N(3);
            if (Math.Abs(rot) > 1e-4) props.Add("rotate=" + Num(-rot));

            if (image != null)
            {
                bool fx = image.I(8) != 0, fy = image.I(9) != 0;
                if (fx && fy) props.Add("flip=2");
                else if (fx) props.Add("flip=0");
                else if (fy) props.Add("flip=1");

                if (IsBridgeScreenBlend(m)) props.Add("blend=2");
                else if (image.I(19) == 1) props.Add("blend=1");
            }
            AttachMotions(m, props, box);
            return props;
        }

        void AttachMotions(VMsg m, List<string> props, double[] box)
        {
            var anims = m.All(20).ToList();
            if (anims.Count == 0) return;
            bool track = TrackLayer(ModuleLayer(m));
            double scaleX = track ? TrackPlaneScaleX() : 1.0 / 1.5;
            double scaleY = track ? TrackPlaneScaleY() : 1.0 / 1.5;
            var lines = new List<string>();
            foreach (var a in anims)
            {
                int type = a.I(1);
                double start = a.N(2), end = a.N(3);
                if (end < start) { double t = start; start = end; end = t; }
                int repeat = a.I(8), repeatType = a.I(9), ease = a.I(11);
                double delay = Math.Max(0, a.N(10));
                // V schedules countdown animations at negative song times. 4.3.7
                // starts :motion at t=0 when entering the play scene.
                if (start < 0)
                {
                    double dur = Math.Max(0, end - start);
                    start = 0;
                    end = dur;
                }
                double f0 = a.N(4), t0 = a.N(5), f1 = a.N(6), t1 = a.N(7);
                string name, from, to;
                switch (type)
                {
                    case 1:
                        name = "movex";
                        from = Num(box[0] + f0 * scaleX);
                        to = Num(box[0] + t0 * scaleX);
                        break;
                    case 2:
                        name = "movey";
                        from = Num(box[1] + f0 * scaleY);
                        to = Num(box[1] + t0 * scaleY);
                        break;
                    case 3:
                        name = "move";
                        from = "(" + Num(box[0] + f0 * scaleX) + "," + Num(box[1] + f1 * scaleY) + ")";
                        to = "(" + Num(box[0] + t0 * scaleX) + "," + Num(box[1] + t1 * scaleY) + ")";
                        break;
                    case 4:
                        name = "width";
                        from = Num(Math.Max(0, f0 * scaleX));
                        to = Num(Math.Max(0, t0 * scaleX));
                        break;
                    case 5:
                        name = "height";
                        from = Num(Math.Max(0, f0 * scaleY));
                        to = Num(Math.Max(0, t0 * scaleY));
                        break;
                    case 6:
                        name = "size";
                        from = "(" + Num(Math.Max(0, f0 * scaleX)) + "," + Num(Math.Max(0, f1 * scaleY)) + ")";
                        to = "(" + Num(Math.Max(0, t0 * scaleX)) + "," + Num(Math.Max(0, t1 * scaleY)) + ")";
                        break;
                    case 7: name = "scalex"; from = Num(f0); to = Num(t0); break;
                    case 8: name = "scaley"; from = Num(f0); to = Num(t0); break;
                    case 9:
                        name = "scale";
                        from = "(" + Num(f0) + "," + Num(f1) + ")";
                        to = "(" + Num(t0) + "," + Num(t1) + ")";
                        break;
                    case 10:
                        name = "fade";
                        from = Num(ClampV(f0, 0, 100));
                        to = Num(ClampV(t0, 0, 100));
                        break;
                    case 11:
                        name = "rotate";
                        from = Num(-f0);
                        to = Num(-t0);
                        break;
                    default:
                        Warn("部分 V 动画类型（" + type + "）在旧版无等价动作，已略去。");
                        continue;
                }
                var parts = new List<string>
                {
                    "n=" + name,
                    "t=(" + Num(start) + "," + Num(end) + ")",
                    "f=" + from,
                    "to=" + to
                };
                if (repeat > 0)
                {
                    string count = repeat >= 99999 ? "-1" : repeat.ToString(CultureInfo.InvariantCulture);
                    string rToken = (repeatType == 2 ? "r" : "") + count;
                    parts.Add("r=" + (delay > 1e-4 ? "(" + rToken + "," + Num(delay) + ")" : rToken));
                }
                if (ease == 1) parts.Add("tr=easein");
                else if (ease == 2) parts.Add("tr=easeout");
                lines.Add(string.Join(", ", parts));
            }
            if (lines.Count == 0) return;
            string id = "kb_m" + (++motionSerial);
            motions.Append(':').AppendLine(id);
            foreach (var line in lines) motions.Append("    ").AppendLine(line);
            props.Add("motion=" + id);
        }
    }
}
