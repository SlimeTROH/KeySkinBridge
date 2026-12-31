using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KeySkin
{
    // Full gameplay static preview surface with magnetic HUD alignment snapping.
    // Drag hit areas are derived from measured elements in the actual letterboxed viewport.
    internal sealed partial class Stage : FrameworkElement
    {
        double aspect;
        internal double HandsScale=1, DeviceAspect;
        TopCover shade;
        internal TopCover Shade
        {
            get=>shade;
            set { if(!Equals(value,shade)) { shade=value;track=null;InvalidateVisual(); } }
        }
        internal void DragWidget(int index,double[] data)
        {
            if(options!=null) WriteWidget(options,index,data);
            InvalidateVisual();
        }
        readonly Dictionary<string, Brush> palette = new Dictionary<string, Brush>();
        readonly Dictionary<(string Text, string Color, double Font, double Dpi), FormattedText> captions =
            new Dictionary<(string, string, double, double), FormattedText>();
        static readonly string[] labels = { "OSU 00967320", "OSU 98.52%", "MA 4.26" };
        static readonly string[] colors = { "#FFD966", "#7CE8FF", "#B5F2C9" };
        static readonly string[] counts = { "247", "58", "6", "3", "1", "0" };
        static readonly string[] widgetNames = { "分数", "准度", "彩黄比", "判定统计", "判定条" };
        double captionDpi;
        readonly Rect[] hit = new Rect[5];
        readonly Typeface type = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.DemiBold, FontStretches.Normal);
        Rect area;
        int active = -1, moving = -1;
        PreviewData source;
        OsuSimOptions options;
        double? customCut;
        BitmapSource judgeSample;
        DrawingGroup track;
        Rect lastArea;
        bool lastHideNativeJudge, lastHideNativeCombo;
        Point origin;
        double[] initial;
        double? snapLineX, snapLineY;
        string snapTextX, snapTextY;
        internal Func<int, bool> BeginEdit;
        internal Action<double, double> Drag;
        internal Action EndEdit;

        public Stage(double ratio)
        {
            aspect = ratio;
            ClipToBounds = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public void SetAspect(double ratio)
        {
            if (ratio <= 0 || Math.Abs(aspect - ratio) < 1e-6) return;
            aspect = ratio;
            track = null;
            InvalidateVisual();
        }

        public double CenterWidgetOnTrackX(int widgetIndex)
        {
            double trackCenter = layout?.Center ?? (source?.TrackCenterX ?? 0.5) * 100.0;
            if (widgetIndex == 4 || area.Width < 2 || widgetIndex < 0 || widgetIndex >= hit.Length || hit[widgetIndex].IsEmpty)
                return Math.Round(Clamp(trackCenter, 0, 100), 1);
            double halfW = (hit[widgetIndex].Width / area.Width) * 50.0;
            return Math.Round(Clamp(trackCenter + halfW, 0, 100), 1);
        }

        internal static double[] ReadWidget(OsuSimOptions o, int i)
        {
            switch (i)
            {
                case 0: return new[] { o.ScoreX, o.ScoreY, o.ScoreFontSize };
                case 1: return new[] { o.AccX, o.AccY, o.AccFontSize };
                case 2: return new[] { o.RatioX, o.RatioY, o.RatioFontSize };
                case 3: return new[] { o.JudgeCntX, o.JudgeCntY, o.JudgeCntFontSize };
                default: return new[] { o.HitBarX, o.HitBarY, o.HitBarScale };
            }
        }

        internal static void WriteWidget(OsuSimOptions o, int i, double[] v)
        {
            switch (i)
            {
                case 0: o.ScoreX = v[0]; o.ScoreY = v[1]; o.ScoreFontSize = v[2]; break;
                case 1: o.AccX = v[0]; o.AccY = v[1]; o.AccFontSize = v[2]; break;
                case 2: o.RatioX = v[0]; o.RatioY = v[1]; o.RatioFontSize = v[2]; break;
                case 3: o.JudgeCntX = v[0]; o.JudgeCntY = v[1]; o.JudgeCntFontSize = v[2]; break;
                case 4: o.HitBarX = v[0]; o.HitBarY = v[1]; o.HitBarScale = v[2]; break;
            }
        }

        public void Show(PreviewData skin, OsuSimOptions sim, double? cut, int selected, BitmapSource judgePreview = null)
        {
            bool hideJudge = sim?.Enabled == true && (sim.ShowJudge6 || !sim.ShowMalodyJudge);
            bool hideCombo = sim?.Enabled == true && sim.ReplaceNativeCombo;
            if (source != skin || customCut != cut || hideJudge != lastHideNativeJudge || hideCombo != lastHideNativeCombo)
            {
                track = null;
                lastHideNativeJudge = hideJudge;
                lastHideNativeCombo = hideCombo;
            }
            source = skin; options = sim; customCut = cut; active = selected; judgeSample = judgePreview;
            InvalidateVisual();
        }

        Brush Ink(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return Brushes.Transparent;
            if (!palette.TryGetValue(hex, out var b))
            {
                try { b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
                catch { b = Brushes.White; }
                b.Freeze();
                palette[hex] = b;
            }
            return b;
        }

        Point ScreenPoint(double x, double y) => new Point(area.Left + x * area.Width, area.Bottom - y * area.Height);
        static double Clamp(double v, double min, double max) => double.IsNaN(v) ? min : Math.Max(min, Math.Min(v, max));
        static double Mix(double a, double b, double t) => a + (b - a) * t;

        Rect Bounds(PreviewLane l, double t)
        {
            Point c = ScreenPoint(Clamp(Mix(l.X, l.TopX, t), -5, 5), Clamp(Mix(l.Y, l.TopY, t), -5, 5));
            double w = Clamp(Mix(l.W, l.TopW, t), .0001, 3) * area.Width;
            double h = Clamp(Mix(l.H, l.TopH, t), .0001, 2) * area.Height;
            return new Rect(c.X - w / 2, c.Y - h / 2, w, h);
        }

        static StreamGeometry Quad(Rect a, Rect b)
        {
            var shape = new StreamGeometry();
            double ay = a.Top + a.Height / 2, by = b.Top + b.Height / 2;
            using (var c = shape.Open())
            {
                c.BeginFigure(new Point(a.Left, ay), true, true);
                c.LineTo(new Point(a.Right, ay), true, false);
                c.LineTo(new Point(b.Right, by), true, false);
                c.LineTo(new Point(b.Left, by), true, false);
            }
            shape.Freeze();
            return shape;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (source == null || ActualWidth < 2 || ActualHeight < 2) return;
            captionDpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double device=DeviceAspect>0 ? DeviceAspect : aspect;
            double panelW=Math.Min(ActualWidth,ActualHeight*device),panelH=panelW/device;
            if(HandsScale<1)
                dc.DrawRectangle(Brushes.Black,null,new Rect((ActualWidth-panelW)/2,(ActualHeight-panelH)/2,panelW,panelH));
            double w = Math.Min(panelW, panelH * aspect)*HandsScale, h = w / aspect;
            area = new Rect((ActualWidth - w) / 2, (ActualHeight - h) / 2, w, h);
            dc.PushClip(new RectangleGeometry(area, 6, 6));
            if (track == null || lastArea != area)
            {
                track = new DrawingGroup();
                using (var draw = track.Open()) DrawGameplayScene(draw);
                track.Freeze();
                lastArea = area;
            }
            dc.DrawDrawing(track);
            for (int i = 0; i < 5; i++) hit[i] = Rect.Empty;
            if (options?.HasAnyOutput == true) Hud(dc);
            if(trackEditing && layout!=null) DrawTrackHandles(dc);
            dc.Pop();
        }

        void DrawGameplayScene(DrawingContext dc)
        {
            double h = area.Height;
            var bg = new LinearGradientBrush(Color.FromRgb(23, 29, 46), Color.FromRgb(12, 16, 26), 75);
            dc.DrawRectangle(bg, null, area);
            var faint = new Pen(Ink("#0BCAE1FF"), 1);
            for (int i = 1; i < 16; i++) dc.DrawLine(faint, ScreenPoint(i / 16d, 0), ScreenPoint(i / 16d, 1));
            for (int i = 1; i < 9; i++) dc.DrawLine(faint, ScreenPoint(0, i / 9d), ScreenPoint(1, i / 9d));

            // Layer 0: Background
            DrawElements(dc, PreviewLayer.Background);

            if (map!=null)dc.PushTransform(TrackTransform());
            // Default lane backdrop (when skin doesn't provide its own track backdrop)
            if (!source.CustomTrackBackdrop)
            {
                foreach (var lane in source.Lanes)
                {
                    var near = Bounds(lane, 0);
                    dc.DrawGeometry(Ink("#E40A0E17"), new Pen(Ink("#2E384B"), .9), Quad(near, Bounds(lane, 1)));
                    double y = near.Top + near.Height * .5;
                    dc.DrawLine(new Pen(Ink("#8A9CC0"), 1.2), new Point(near.Left, y), new Point(near.Right, y));
                }
            }

            if (map!=null)dc.Pop();
            // Layer 1: TrackBelow (stage edges, lane backgrounds, judge line, barlines, key lights)
            DrawElements(dc, PreviewLayer.TrackBelow);

            if (map!=null)dc.PushTransform(TrackTransform());
            // Keys underneath notes if skin specifies KeysUnderNotes
            if (source.KeysUnderNotes) DrawKeys(dc, h);

            // Notes & Hold bodies/caps
            for (int i = 0; i < source.Keys; i++)
            {
                var lane = source.Lanes[i];
                string color = i % 3 == 1 ? "#B69CFF" : i % 3 == 2 ? "#78BDFF" : "#60E6CC";
                if (i % 3 == 0) Hold(dc, lane, .115, .84, color);
                else if (lane.MinBodyRatio > 0 && i == 1)
                {
                    Hold(dc, lane, .29, .39, color);
                    Note(dc, lane.Tap, Bounds(lane, .65), color);
                }
                else
                {
                    double t = i % 3 == 1 ? .29 : .48;
                    Note(dc, lane.Tap, Bounds(lane, t), color);
                    Note(dc, lane.Tap, Bounds(lane, t + .36), color);
                }
            }

            // Keys above notes (default)
            if (!source.KeysUnderNotes) DrawKeys(dc, h);

            if (map!=null)dc.Pop();
            DrawCover(dc);
            // Layer 2: TrackAbove (stage bottom cover, hit burst glow)
            DrawElements(dc, PreviewLayer.TrackAbove);

            // Layer 3: Foreground (HP bar, progress bar, native score/acc/combo/judge)
            DrawElements(dc, PreviewLayer.Foreground);
        }

        void DrawCover(DrawingContext dc)
        {
            var o=Shade;
            if(o==null)
            {
                var old=source.SavedCover;
                if(old?.Image!=null)
                    dc.DrawImage(old.Image,new Rect(ScreenPoint(old.X,old.Y),new Size(old.W*area.Width,old.H*area.Height)));
                return;
            }
            if(o.Opacity==0) return;
            var c=Color.FromArgb((byte)Math.Round(255*o.Opacity/100d),0,0,0);
            var brush=new LinearGradientBrush(c,Color.FromArgb(0,0,0,0),new Point(0,0),new Point(0,1));
            brush.GradientStops.Add(new GradientStop(c,1-o.Fade/100d));
            dc.DrawRectangle(o.Fade==0?(Brush)new SolidColorBrush(c):brush,null,new Rect(
                area.X+area.Width*o.Left/100,area.Y+area.Height*o.Top/100,area.Width*o.Width/100,area.Height*o.Height/100));
        }

        void DrawKeys(DrawingContext dc, double h)
        {
            int pressedIdx = Math.Min(source.Keys - 1, 1);
            for (int i = 0; i < source.Keys; i++)
            {
                var lane = source.Lanes[i];
                var sprite = (i == pressedIdx && lane.KeyDown != null) ? lane.KeyDown : lane.Key;
                if (sprite != null)
                {
                    if (lane.HasKeyRect)
                    {
                        var c = ScreenPoint(lane.KeyX, lane.KeyY);
                        double kw = lane.KeyW * area.Width, kh = lane.KeyH * area.Height;
                        dc.DrawImage(sprite, new Rect(c.X - kw / 2, c.Y - kh / 2, kw, kh));
                    }
                    else
                    {
                        var near = Bounds(lane, 0);
                        double y = near.Top + near.Height * .5;
                        double extent = Math.Min(h * .27, near.Width * sprite.PixelHeight / Math.Max(1, sprite.PixelWidth));
                        dc.DrawImage(sprite, new Rect(near.X, y - extent * .45, near.Width, extent));
                    }
                }
                else if (source.Demo)
                {
                    var near = Bounds(lane, 0);
                    double y = near.Top + near.Height * .5;
                    string fill = i == pressedIdx ? "#395D69" : "#253047";
                    dc.DrawRoundedRectangle(Ink(fill), null, new Rect(near.Left + 1, y + 2, Math.Max(0, near.Width - 2), h * .068), 3, 3);
                }
            }
        }

        void DrawElements(DrawingContext dc, PreviewLayer layer)
        {
            for (int i = 0; i < source.Elements.Count; i++)
            {
                var el = source.Elements[i];
                if (el.Layer != layer) continue;
                if (el.Role == PreviewRole.Judge && lastHideNativeJudge) continue;
                if (el.Role == PreviewRole.Combo && lastHideNativeCombo) continue;
                if (el.Alpha <= 0) continue;

                bool shift=map!=null && (el.Role==PreviewRole.JudgeLine || el.Role==PreviewRole.KeyLight ||
                    el.Role==PreviewRole.Decor && map.Art(el.ModuleName,el.X,el.W,el.H,el.Plane ||
                        (el.ModuleName==null && (layer==PreviewLayer.TrackAbove || layer==PreviewLayer.TrackBelow))));
                if(shift)dc.PushTransform(TrackTransform());
                bool pushedOpacity = el.Alpha < 1;
                if (pushedOpacity) dc.PushOpacity(el.Alpha);
                try
                {
                    if (el.Digits != null && !string.IsNullOrEmpty(el.Text))
                    {
                        DrawSpriteText(dc, el);
                    }
                    else if (!string.IsNullOrEmpty(el.Text) && el.Image == null && el.FillHex == null)
                    {
                        DrawPlainElementText(dc, el);
                    }
                    else
                    {
                        var c = ScreenPoint(el.X, el.Y);
                        double rw = el.W * area.Width, rh = el.H * area.Height;
                        if (rw >= 0.5 && rh >= 0.5)
                        {
                            var rect = new Rect(c.X - rw / 2, c.Y - rh / 2, rw, rh);
                            bool xform = Math.Abs(el.Rotate) > 0.1 || el.FlipX || el.FlipY;
                            if (xform)
                            {
                                var group = new TransformGroup();
                                if (el.FlipX || el.FlipY) group.Children.Add(new ScaleTransform(el.FlipX ? -1 : 1, el.FlipY ? -1 : 1, c.X, c.Y));
                                if (Math.Abs(el.Rotate) > 0.1) group.Children.Add(new RotateTransform(el.Rotate, c.X, c.Y));
                                dc.PushTransform(group);
                            }
                            if (el.Image != null) dc.DrawImage(el.Image, rect);
                            else if (el.FillHex != null) dc.DrawRectangle(Ink(el.FillHex), null, rect);
                            if (xform) dc.Pop();
                        }
                    }
                }
                finally
                {
                    if (pushedOpacity) dc.Pop();
                    if(shift)dc.Pop();
                }
            }
        }

        void DrawSpriteText(DrawingContext dc, PreviewElement el)
        {
            double gh = Math.Max(.5, area.Height * el.FontHeight);
            var glyphs = new List<(BitmapSource bmp, double w)>(el.Text.Length);
            double totalW = 0;
            foreach (char ch in el.Text)
            {
                int idx = ch >= '0' && ch <= '9' ? (ch - '0') : ch == '%' ? 10 : ch == '.' ? 11 : -1;
                if (idx < 0 || idx >= el.Digits.Length || el.Digits[idx] == null) continue;
                var bmp = el.Digits[idx];
                double gw = gh * (bmp.PixelWidth / (double)Math.Max(1, bmp.PixelHeight));
                glyphs.Add((bmp, gw));
                totalW += gw * el.Spacing;
            }
            if (glyphs.Count == 0) { DrawPlainElementText(dc, el); return; }
            var p = ScreenPoint(el.X, el.Y);
            double x = el.Align == 2 ? (p.X - totalW) : el.Align == 1 ? (p.X - totalW * 0.5) : p.X;
            double top = p.Y - gh * 0.5;
            foreach (var g in glyphs)
            {
                dc.DrawImage(g.bmp, new Rect(x, top, g.w, gh));
                x += g.w * el.Spacing;
            }
        }

        void DrawPlainElementText(DrawingContext dc, PreviewElement el)
        {
            double font = Math.Max(.5, area.Height * el.FontHeight);
            string hex = string.IsNullOrEmpty(el.ColorHex) ? "#EEF3FF" : el.ColorHex;
            var key = (el.Text, hex, Math.Round(font, 2), captionDpi);
            if (!captions.TryGetValue(key, out var ft))
            {
                if (captions.Count >= 48) captions.Clear();
                ft = new FormattedText(el.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, type, font, Ink(hex), captionDpi);
                captions[key] = ft;
            }
            var p = ScreenPoint(el.X, el.Y);
            double x = el.Align == 2 ? (p.X - ft.Width) : el.Align == 1 ? (p.X - ft.Width * 0.5) : p.X;
            dc.DrawText(ft, new Point(x, p.Y - ft.Height * 0.5));
        }

        void Note(DrawingContext dc, BitmapSource image, Rect rect, string color)
        {
            if (image != null) { dc.DrawImage(image, rect); return; }
            if (!source.Demo) return;
            double dx = Math.Min(3, rect.Width / 8);
            rect.Inflate(-dx, -.08 * rect.Height);
            dc.DrawRoundedRectangle(Ink(color), null, rect, 3, 3);
            dc.DrawRoundedRectangle(Ink("#66FFFFFF"), null, new Rect(rect.Left + dx, rect.Top + 1, Math.Max(0, rect.Width - 2 * dx), rect.Height * .24), 1.5, 1.5);
        }

        void Hold(DrawingContext dc, PreviewLane lane, double headT, double tailT, string color)
        {
            var head = Bounds(lane, headT);
            double cut = customCut ?? lane.Cut ?? source.DetectedCut;
            double end = lane.ShortenedEnd(headT, tailT, cut);
            var tail = Bounds(lane, end);
            var original = Bounds(lane, tailT);
            if (cut > .5 && end < tailT)
            {
                dc.DrawGeometry(Ink("#222DB6B6"), null, Quad(tail, original));
                var dash = new Pen(Ink("#99B1F9EF"), 1) { DashStyle = DashStyles.Dash };
                dc.DrawLine(dash, new Point(original.Left, original.Top + original.Height / 2), new Point(original.Right, original.Top + original.Height / 2));
            }
            if (lane.Body != null && end > headT)
            {
                var sprite = lane.Body;
                var shape = Quad(head, tail);
                double height = Math.Abs(tail.Y + tail.Height / 2 - head.Y - head.Height / 2);
                double wide = Math.Max(head.Width, tail.Width);
                double tile = Math.Max(2, (head.Width + tail.Width) * .5 * sprite.PixelHeight / Math.Max(1, sprite.PixelWidth));
                double total = lane.Tiled ? height / tile : 1;
                if (Math.Abs(head.Width - tail.Width) < .1 && Math.Abs(head.X - tail.X) < .1)
                {
                    var brush = new ImageBrush(sprite)
                    {
                        Stretch = Stretch.Fill,
                        TileMode = TileMode.Tile,
                        Viewport = new Rect(0, 0, 1, 1 / Math.Max(.001, total)),
                        ViewportUnits = BrushMappingMode.RelativeToBoundingBox
                    };
                    dc.DrawGeometry(brush, null, shape);
                }
                else if (wide > 0 && height > .1)
                {
                    dc.PushClip(shape);
                    int steps = Math.Max(1, Math.Min(240, (int)Math.Ceiling(height / 2)));
                    bool down = head.Top + head.Height / 2 > tail.Top + tail.Height / 2;
                    for (int i = 0; i < steps; i++)
                    {
                        double f = (i + .5) / steps;
                        var mid = Bounds(lane, Mix(headT, end, f));
                        double dy = mid.Y + mid.Height * .5;
                        double slab = height / steps;
                        double offset = (down ? 1 - f : f) * total;
                        var brush = new ImageBrush(sprite)
                        {
                            TileMode = TileMode.Tile,
                            Stretch = Stretch.Fill,
                            Viewport = new Rect(mid.X - 1, dy - offset * height / Math.Max(.001, total), mid.Width + 2, height / Math.Max(.001, total)),
                            ViewportUnits = BrushMappingMode.Absolute
                        };
                        dc.DrawRectangle(brush, null, new Rect(mid.X - 1, dy - slab / 2 - .4, mid.Width + 2, slab + .8));
                    }
                    dc.Pop();
                }
            }
            else if (source.Demo) dc.DrawGeometry(Ink("#554CCFBE"), null, Quad(head, tail));
            if (end > headT) Note(dc, lane.Tail, tail, color);
            Note(dc, lane.Head ?? lane.Tap, head, color);
        }

        Rect Caption(DrawingContext dc, string value, string hex, double x, double y, double size, bool center = false)
        {
            double font = Math.Max(.5, area.Height * size / 100);
            var key = (value, hex, Math.Round(font, 2), captionDpi);
            if (!captions.TryGetValue(key, out var text))
            {
                if (captions.Count >= 48) captions.Clear();
                text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, type, font, Ink(hex), captionDpi);
                captions[key] = text;
            }
            var pos = ScreenPoint(x / 100, y / 100);
            var top = new Point(pos.X - text.Width * (center ? .5 : 1), pos.Y - text.Height / 2);
            dc.DrawText(text, top);
            return new Rect(top, new Size(text.Width, text.Height));
        }

        void Hud(DrawingContext dc)
        {
            if (options.Enabled)
            {
                if (options.ReplaceNativeCombo) Caption(dc, "128", "#F4F6FF", source.ComboX * 100, source.ComboY * 100, 5.2, true);
                if (options.ShowJudge6 && judgeSample != null && judgeSample.PixelWidth > 0 && judgeSample.PixelHeight > 0)
                {
                    double jh = area.Height * source.GradeHeight / 100;
                    double jw = area.Width * source.GradeWidth / 100;
                    var jp = ScreenPoint(source.GradeX, source.GradeY);
                    dc.DrawImage(judgeSample, new Rect(jp.X - jw / 2, jp.Y - jh / 2, jw, jh));
                }
                for (int i = 0; i < 4; i++)
                {
                    if (i == 2 && !options.ShowRatio || i == 3 && !options.ShowJudgeCounts) continue;
                    var v = ReadWidget(options, i);
                    double x = v[0], y = v[1], size = v[2];
                    if (i < 3)
                    {
                        hit[i] = Caption(dc, labels[i], colors[i], x, y, size);
                    }
                    else
                    {
                        hit[i] = Caption(dc, "OD" + options.Od.ToString("0.0", CultureInfo.InvariantCulture) + " " + options.ModeBadge,
                            "#B8D0D8", x, y, Math.Max(1.4, size * .88));
                        for (int j = 0; j < 6; j++)
                            hit[i].Union(Caption(dc, OsuSim.JudgeCntLabels[j] + "   " + counts[j], OsuSim.JudgeCntColors[j],
                                x, Clamp(y - Math.Max(2.2, size * 1.38) * (j + 1), 1, 99), size));
                    }
                    hit[i].Inflate(5, 3);
                }
            }
            if (options.ShowHitBar) DrawHitBar(dc);
            if (active < 0 || hit[active].IsEmpty) return;

            var rect = hit[active];
            var boxPen = new Pen(Ink("#C45DE7CA"), 1.1) { DashStyle = DashStyles.Dash };
            dc.DrawRoundedRectangle(Ink("#145DE7CA"), boxPen, rect, 3, 3);

            if (moving >= 0)
            {
                // Draw subtle crosshair at current anchor, plus crisp bright magnetic snap guides!
                var v = ReadWidget(options, active);
                var p = ScreenPoint(v[0] / 100, v[1] / 100);
                var faintCross = new Pen(Ink("#445DE7CA"), 1) { DashStyle = DashStyles.Dash };
                if (!snapLineX.HasValue) dc.DrawLine(faintCross, new Point(p.X, area.Top), new Point(p.X, area.Bottom));
                if (!snapLineY.HasValue) dc.DrawLine(faintCross, new Point(area.Left, p.Y), new Point(area.Right, p.Y));

                var snapPen = new Pen(Ink("#EE5DE7CA"), 1.35);
                if (snapLineX.HasValue)
                {
                    double sx = ScreenPoint(snapLineX.Value / 100.0, 0).X;
                    dc.DrawLine(snapPen, new Point(sx, area.Top), new Point(sx, area.Bottom));
                    if (!string.IsNullOrEmpty(snapTextX))
                        DrawSnapBadge(dc, snapTextX, sx, area.Top + 14);
                }
                if (snapLineY.HasValue)
                {
                    double sy = ScreenPoint(0, snapLineY.Value / 100.0).Y;
                    dc.DrawLine(snapPen, new Point(area.Left, sy), new Point(area.Right, sy));
                    if (!string.IsNullOrEmpty(snapTextY))
                        DrawSnapBadge(dc, snapTextY, area.Left + 52, sy);
                }
            }
        }

        void DrawSnapBadge(DrawingContext dc, string text, double cx, double cy)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, type, 11, Ink("#092A27"), captionDpi);
            double pw = ft.Width + 10, ph = ft.Height + 4;
            double x = Clamp(cx - pw / 2, area.Left + 4, area.Right - pw - 4);
            double y = Clamp(cy - ph / 2, area.Top + 4, area.Bottom - ph - 4);
            dc.DrawRoundedRectangle(Ink("#EB5DE7CA"), null, new Rect(x, y, pw, ph), 4, 4);
            dc.DrawText(ft, new Point(x + 5, y + 2));
        }

        void DrawHitBar(DrawingContext dc)
        {
            double s = Clamp(options.HitBarScale, 40, 250) / 100.0;
            double u = area.Height / 1080.0 * s;
            double barW = 320 * u, capW = 340 * u, capH = 28 * u, stripH = 5.5 * u;
            Point c = ScreenPoint(options.HitBarX / 100.0, options.HitBarY / 100.0);
            var bgRect = new Rect(c.X - capW / 2, c.Y - capH / 2, capW, capH);
            dc.DrawRoundedRectangle(Ink("#70080C14"), new Pen(Ink("#388CE8FF"), Math.Max(.6, .9 * u)), bgRect, capH * .36, capH * .36);

            void Band(double halfRatio, string hex)
            {
                double bw = Math.Max(1, barW * Clamp(halfRatio, 0, 1));
                dc.DrawRoundedRectangle(Ink(hex), null, new Rect(c.X - bw / 2, c.Y - stripH / 2, bw, stripH), stripH * .45, stripH * .45);
            }
            if (options.Enabled)
            {
                double od = Clamp(options.Od, 0, 10);
                double wMeh = Math.Max(1, 151 - 3 * od);
                double wOk = Math.Max(1, 127 - 3 * od);
                double wGood = Math.Max(1, 97 - 3 * od);
                double wGreat = Math.Max(1, 64 - 3 * od);
                double wPf = options.ScoreMode == OsuScoreMode.ScoreV1 ? 16 : (od <= 5 ? 22.4 - 0.6 * od : 24.9 - 1.1 * od);
                Band(1.0, "#B8E87A48");
                Band(wOk / wMeh, "#C4F5C542");
                Band(wGood / wMeh, "#CC57E37A");
                Band(wGreat / wMeh, "#DC38B6FF");
                Band(wPf / wMeh, "#F284F5FF");
            }
            else
            {
                Band(1.0, "#C45CE082");
                Band(76.0 / 110.0, "#D8FFD454");
                Band(36.0 / 110.0, "#F260E6FF");
            }

            double tickH = 16 * u, tickW = Math.Max(1.2, 2.4 * u);
            var samples = options.Enabled
                ? new[] { (-0.42, "#5557E37A"), (-0.22, "#7738B6FF"), (-0.08, "#AA84F5FF"), (0.03, "#EE84F5FF"), (0.11, "#BB84F5FF"), (0.26, "#8838B6FF"), (-0.04, "#D884F5FF") }
                : new[] { (-0.55, "#66FFD454"), (-0.26, "#9960E6FF"), (-0.10, "#CC60E6FF"), (0.04, "#EE60E6FF"), (0.18, "#BB60E6FF"), (0.45, "#88FFD454"), (0.78, "#555CE082") };
            foreach (var sp in samples)
            {
                double x=c.X + sp.Item1 * (barW / 2);
                var tint=((SolidColorBrush)Ink(sp.Item2)).Color;
                var glow=new RadialGradientBrush(Color.FromArgb((byte)(tint.A*.63),tint.R,tint.G,tint.B),
                    Color.FromArgb(0,tint.R,tint.G,tint.B));
                dc.DrawEllipse(glow,null,new Point(x,c.Y),12*u,18*u);
                dc.DrawRectangle(Ink(sp.Item2), null, new Rect(x-tickW/2,c.Y-tickH/2,tickW,tickH));
            }
            double ctrW = Math.Max(1.4, 2.2 * u), ctrH = 22 * u;
            dc.DrawRectangle(Ink("#F2FFFFFF"), null, new Rect(c.X - ctrW / 2, c.Y - ctrH / 2, ctrW, ctrH));

            double ax = c.X + 0.04 * (barW / 2), ay = c.Y - stripH / 2 - 3 * u, aw = 5.5 * u, ah = 5.5 * u;
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(ax, ay), true, true);
                g.LineTo(new Point(ax - aw, ay - ah), true, false);
                g.LineTo(new Point(ax + aw, ay - ah), true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(Ink("#F0FFFFFF"), null, tri);

            hit[4] = new Rect(bgRect.X - 4, bgRect.Y - 4, bgRect.Width + 8, bgRect.Height + 8);
        }

        void ApplySnap(ref double x, ref double y)
        {
            snapLineX = null; snapLineY = null;
            snapTextX = null; snapTextY = null;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 || source == null || area.Width < 2) return;

            const double tol = 1.3;
            double trackL = layout?.Left ?? source.TrackLeftX * 100.0;
            double trackR = layout!=null?layout.Left+layout.Width:source.TrackRightX*100;
            double trackC = layout?.Center ?? source.TrackCenterX*100;
            double judgeY = source.JudgeLineY * 100.0;

            double curX = x, curY = y;
            double bestDx = tol + 1e-6;
            double bestX = curX;
            void TryX(double snappedAnchor, double guideX, string label)
            {
                double d = Math.Abs(curX - snappedAnchor);
                if (d < bestDx)
                {
                    bestDx = d;
                    bestX = snappedAnchor;
                    snapLineX = guideX;
                    snapTextX = label;
                }
            }

            if (moving == 4)
            {
                // Center-aligned HitBar
                TryX(trackC, trackC, "轨道居中");
                if (Math.Abs(trackC - 50.0) > 0.6) TryX(50.0, 50.0, "画面居中");
                TryX(trackL, trackL, "轨道左沿");
                TryX(trackR, trackR, "轨道右沿");
            }
            else
            {
                // Right-aligned HUD text (widgets 0..3): snap both visual center AND right/left edges!
                double halfW = !hit[moving].IsEmpty ? (hit[moving].Width / area.Width) * 50.0 : 0;
                TryX(trackC + halfW, trackC, "轨道居中");
                if (Math.Abs(trackC - 50.0) > 0.6) TryX(50.0 + halfW, 50.0, "画面居中");
                TryX(trackL - 1.5, trackL, "轨道左侧");
                TryX(trackR + 1.5 + halfW * 2, trackR, "轨道右侧");
                TryX(96.5, 96.5, "默认右边距");
                for (int j = 0; j < 4; j++)
                {
                    if (j == moving || hit[j].IsEmpty) continue;
                    double ox = ReadWidget(options, j)[0];
                    TryX(ox, ox, "对齐 · " + widgetNames[j]);
                }
            }
            if (snapLineX.HasValue) x = Clamp(bestX, 0, 100);

            double bestDy = tol + 1e-6;
            double bestY = curY;
            void TryY(double snappedY, string label)
            {
                double d = Math.Abs(curY - snappedY);
                if (d < bestDy)
                {
                    bestDy = d;
                    bestY = snappedY;
                    snapLineY = snappedY;
                    snapTextY = label;
                }
            }
            TryY(50.0, "垂直居中");
            TryY(judgeY, "判定线");
            TryY(source.GradeY * 100.0, "判定高度");
            for (int j = 0; j < 5; j++)
            {
                if (j == moving || hit[j].IsEmpty) continue;
                double oy = ReadWidget(options, j)[1];
                TryY(oy, "水平对齐 · " + widgetNames[j]);
            }
            if (snapLineY.HasValue) y = Clamp(bestY, 0, 100);
        }

        int Target(Point p)
        {
            if (active < 0 || !area.Contains(p)) return -1;
            if (hit[active].Contains(p)) return active;
            for (int i = 0; i < hit.Length; i++) if (hit[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            origin = e.GetPosition(this);
            if(BeginTrack(origin)) {e.Handled=true;return;}
            int index = Target(origin);
            if (index < 0 || !BeginEdit(index)) return;
            moving = index;
            initial = ReadWidget(options, index);
            snapLineX = snapLineY = null;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if(trackDrag!=0 && e.LeftButton==MouseButtonState.Pressed){MoveTrack(p);return;}
            Cursor = moving >= 0 || Target(p) >= 0 ? Cursors.SizeAll : TrackCursor(p);
            if (moving < 0 || e.LeftButton != MouseButtonState.Pressed) return;
            double x = Clamp(initial[0] + 100 * (p.X - origin.X) / Math.Max(1, area.Width), 0, 100);
            double y = Clamp(initial[1] - 100 * (p.Y - origin.Y) / Math.Max(1, area.Height), 0, 100);
            ApplySnap(ref x, ref y);
            Drag(Math.Round(x, 1), Math.Round(y, 1));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            moving = -1;
            trackDrag=0;
            snapLineX = snapLineY = null;
            snapTextX = snapTextY = null;
            EndEdit?.Invoke();
            InvalidateVisual();
        }
    }
}
