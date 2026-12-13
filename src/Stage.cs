using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KeySkin
{
    // Static drawing surface: no timer and no Lua. Drag hit areas are derived from
    // measured text in the actual letterboxed viewport, including on high-DPI displays.
    internal sealed class Stage : FrameworkElement
    {
        readonly double aspect;
        readonly Dictionary<string,Brush> palette = new Dictionary<string,Brush>();
        // Layout stays valid while a HUD label only changes its position.
        // Bound the cache per editor so continuous size edits cannot grow it.
        readonly Dictionary<(string Text,string Color,double Font,double Dpi),FormattedText> captions =
            new Dictionary<(string,string,double,double),FormattedText>();
        static readonly string[] labels = { "OSU 00967320","OSU 98.52%","MA 4.26" };
        static readonly string[] colors = { "#FFD966","#7CE8FF","#B5F2C9" };
        static readonly string[] counts = { "247","58","6","3","1","0" };
        double captionDpi;
        readonly Rect[] hit = new Rect[5];
        readonly Typeface type = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"),FontStyles.Normal,FontWeights.DemiBold,FontStretches.Normal);
        Rect area;
        int active = -1, moving = -1;
        PreviewData source;
        OsuSimOptions options;
        double? customCut;
        BitmapSource judgeSample;
        DrawingGroup track;
        Rect lastArea;
        Point origin;
        double[] initial;
        internal Func<int,bool> BeginEdit;
        internal Action<double,double> Drag;
        internal Action EndEdit;

        public Stage(double ratio)
        {
            aspect = ratio;
            ClipToBounds = true;
            RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        }

        public void Show(PreviewData skin,OsuSimOptions sim,double? cut,int selected,BitmapSource judgePreview = null)
        {
            if (source != skin || customCut != cut) track = null;
            source = skin; options = sim; customCut = cut; active = selected; judgeSample = judgePreview;
            InvalidateVisual();
        }

        Brush Ink(string hex)
        {
            if (!palette.TryGetValue(hex,out var b))
            {
                b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                b.Freeze(); palette[hex] = b;
            }
            return b;
        }

        Point ScreenPoint(double x,double y) => new Point(area.Left+x*area.Width,area.Bottom-y*area.Height);
        static double Clamp(double v,double min,double max) => double.IsNaN(v) ? min : Math.Max(min,Math.Min(v,max));
        static double Mix(double a,double b,double t) => a+(b-a)*t;
        Rect Bounds(PreviewLane l,double t)
        {
            Point c = ScreenPoint(Clamp(Mix(l.X,l.TopX,t),-5,5),Clamp(Mix(l.Y,l.TopY,t),-5,5));
            double w = Clamp(Mix(l.W,l.TopW,t),.0001,3)*area.Width;
            double h = Clamp(Mix(l.H,l.TopH,t),.0001,2)*area.Height;
            return new Rect(c.X-w/2,c.Y-h/2,w,h);
        }

        static StreamGeometry Quad(Rect a,Rect b)
        {
            var shape = new StreamGeometry();
            double ay = a.Top+a.Height/2, by = b.Top+b.Height/2;
            using(var c = shape.Open())
            {
                c.BeginFigure(new Point(a.Left,ay),true,true);
                c.LineTo(new Point(a.Right,ay),true,false);
                c.LineTo(new Point(b.Right,by),true,false);
                c.LineTo(new Point(b.Left,by),true,false);
            }
            shape.Freeze();
            return shape;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (source == null || ActualWidth < 2 || ActualHeight < 2) return;
            double w = Math.Min(ActualWidth,ActualHeight*aspect), h = w/aspect;
            area = new Rect((ActualWidth-w)/2,(ActualHeight-h)/2,w,h);
            dc.PushClip(new RectangleGeometry(area,6,6));
            // Moving a HUD label should not re-slice textured holds.
            if (track == null || lastArea != area)
            {
                track = new DrawingGroup();
                using (var draw = track.Open()) DrawTrack(draw);
                track.Freeze();
                lastArea = area;
            }
            dc.DrawDrawing(track);
            for(int i=0;i<5;i++) hit[i] = Rect.Empty;
            if (options?.HasAnyOutput == true) Hud(dc);
            dc.Pop();
        }

        void DrawTrack(DrawingContext dc)
        {
            double h = area.Height;
            var bg = new LinearGradientBrush(Color.FromRgb(28,35,55),Color.FromRgb(16,21,33),75);
            dc.DrawRectangle(bg,null,area);
            var faint = new Pen(Ink("#0DCAE1FF"),1);
            for(int i=1;i<16;i++) dc.DrawLine(faint,ScreenPoint(i/16d,0),ScreenPoint(i/16d,1));
            for(int i=1;i<9;i++) dc.DrawLine(faint,ScreenPoint(0,i/9d),ScreenPoint(1,i/9d));
            foreach(var lane in source.Lanes)
            {
                var near = Bounds(lane,0);
                dc.DrawGeometry(Ink("#EE0B0E18"),new Pen(Ink("#364154"),.9),Quad(near,Bounds(lane,1)));
                double y = near.Top+near.Height*.5;
                dc.DrawLine(new Pen(Ink("#97A7CB"),1.3),new Point(near.Left,y),new Point(near.Right,y));
                if (lane.Key != null)
                {
                    double extent = Math.Min(h*.27,near.Width*lane.Key.PixelHeight/lane.Key.PixelWidth);
                    dc.DrawImage(lane.Key,new Rect(near.X,y-extent*.45,near.Width,extent));
                }
                else if (source.Demo)
                    dc.DrawRoundedRectangle(Ink("#253047"),null,new Rect(near.Left+1,y+2,Math.Max(0,near.Width-2),h*.068),3,3);
            }
            for(int i=0;i<source.Keys;i++)
            {
                var lane = source.Lanes[i];
                string color = i%3 == 1 ? "#B69CFF" : i%3 == 2 ? "#78BDFF" : "#60E6CC";
                if (i%3 == 0) Hold(dc,lane,.115,.84,color);
                else
                {
                    double t = i%3 == 1 ? .29 : .48;
                    Note(dc,lane.Tap,Bounds(lane,t),color);
                    Note(dc,lane.Tap,Bounds(lane,t+.36),color);
                }
            }
        }

        void Note(DrawingContext dc,BitmapSource image,Rect rect,string color)
        {
            if (image != null) { dc.DrawImage(image,rect); return; }
            if (!source.Demo) return;
            double dx = Math.Min(3,rect.Width/8);
            rect.Inflate(-dx,-.08*rect.Height);
            dc.DrawRoundedRectangle(Ink(color),null,rect,3,3);
            dc.DrawRoundedRectangle(Ink("#66FFFFFF"),null,new Rect(rect.Left+dx,rect.Top+1,Math.Max(0,rect.Width-2*dx),rect.Height*.24),1.5,1.5);
        }

        void Hold(DrawingContext dc, PreviewLane lane,double headT,double tailT,string color)
        {
            var head = Bounds(lane,headT);
            double cut = customCut ?? lane.Cut ?? source.DetectedCut;
            double end = Math.Max(headT,tailT-cut/720/Math.Max(.05,Math.Abs(lane.TopY-lane.Y)));
            var tail = Bounds(lane,end);
            var original = Bounds(lane,tailT);
            if (cut > .5)
            {
                dc.DrawGeometry(Ink("#222DB6B6"),null,Quad(tail,original));
                var dash = new Pen(Ink("#99B1F9EF"),1) { DashStyle = DashStyles.Dash };
                dc.DrawLine(dash,new Point(original.Left,original.Top+original.Height/2),new Point(original.Right,original.Top+original.Height/2));
            }
            if (lane.Body != null && end > headT)
            {
                // Apply an affine map for parallel edges. Subdivide perspective lanes
                // into short strips, clipped to the lane so repeats never tile sideways.
                var sprite = lane.Body;
                var shape = Quad(head,tail);
                double height = Math.Abs(tail.Y+tail.Height/2-head.Y-head.Height/2);
                double wide = Math.Max(head.Width,tail.Width);
                double tile = Math.Max(2,(head.Width+tail.Width)*.5*sprite.PixelHeight/sprite.PixelWidth);
                double total = lane.Tiled ? height/tile : 1;
                if (Math.Abs(head.Width-tail.Width)<.1 && Math.Abs(head.X-tail.X)<.1)
                {
                    var brush = new ImageBrush(sprite) { Stretch=Stretch.Fill, TileMode=TileMode.Tile,
                        Viewport = new Rect(0,0,1,1/Math.Max(.001,total)), ViewportUnits=BrushMappingMode.RelativeToBoundingBox };
                    dc.DrawGeometry(brush,null,shape);
                }
                else if (wide > 0 && height > .1)
                {
                    dc.PushClip(shape);
                    int steps = Math.Max(1,Math.Min(240,(int)Math.Ceiling(height/2)));
                    bool down = head.Top+head.Height/2 > tail.Top+tail.Height/2;
                    for(int i=0;i<steps;i++)
                    {
                        double f = (i+.5)/steps;
                        var mid = Bounds(lane,Mix(headT,end,f));
                        double dy = mid.Y+mid.Height*.5;
                        double slab = height/steps;
                        double offset = (down ? 1-f : f)*total;
                        var brush = new ImageBrush(sprite) { TileMode=TileMode.Tile, Stretch=Stretch.Fill,
                            Viewport=new Rect(mid.X-1,dy-offset*height/Math.Max(.001,total),mid.Width+2,height/Math.Max(.001,total)),
                            ViewportUnits=BrushMappingMode.Absolute };
                        dc.DrawRectangle(brush,null,new Rect(mid.X-1,dy-slab/2-.4,mid.Width+2,slab+.8));
                    }
                    dc.Pop();
                }
            }
            else if (source.Demo) dc.DrawGeometry(Ink("#554CCFBE"),null,Quad(head,tail));
            Note(dc,lane.Tail,tail,color);
            Note(dc,lane.Head ?? lane.Tap,head,color);
        }

        Rect Caption(DrawingContext dc,string value,string hex,double x,double y,double size,bool center = false)
        {
            double font = Math.Max(.5,area.Height*size/100);
            var key = (value,hex,font,captionDpi);
            if (!captions.TryGetValue(key,out var text))
            {
                if (captions.Count >= 32) captions.Clear();
                text = new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,type,font,Ink(hex),captionDpi);
                captions[key] = text;
            }
            var pos = ScreenPoint(x/100,y/100);
            var top = new Point(pos.X-text.Width*(center ? .5 : 1),pos.Y-text.Height/2);
            dc.DrawText(text,top);
            return new Rect(top,new Size(text.Width,text.Height));
        }

        void Hud(DrawingContext dc)
        {
            captionDpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (options.Enabled)
            {
                if (options.ReplaceNativeCombo) Caption(dc,"128","#F4F6FF",50,58,5.2,true);
                if (options.ShowJudge6 && judgeSample != null && judgeSample.PixelWidth > 0 && judgeSample.PixelHeight > 0)
                {
                    double jh = area.Height * 0.068;
                    double jw = jh * (judgeSample.PixelWidth / (double)judgeSample.PixelHeight);
                    double maxJw = area.Width * 0.24;
                    if (jw > maxJw) { jw = maxJw; jh = jw * (judgeSample.PixelHeight / (double)judgeSample.PixelWidth); }
                    var jp = ScreenPoint(0.5, 0.45);
                    dc.DrawImage(judgeSample, new Rect(jp.X - jw / 2, jp.Y - jh / 2, jw, jh));
                }
                for(int i=0;i<4;i++)
                {
                    if (i == 2 && !options.ShowRatio || i == 3 && !options.ShowJudgeCounts) continue;
                    var v = LayoutEditor.Read(options,i);
                    double x = v[0], y = v[1], size = v[2];
                    if (i < 3)
                    {
                        hit[i] = Caption(dc,labels[i],colors[i],x,y,size);
                    }
                    else
                    {
                        hit[i] = Caption(dc,"OD" + options.Od.ToString("0.0",CultureInfo.InvariantCulture) + " " + options.ModeBadge,
                            "#B8D0D8",x,y,Math.Max(1.4,size*.88));
                        for(int j=0;j<6;j++)
                            hit[i].Union(Caption(dc,OsuSim.JudgeCntLabels[j]+"   "+counts[j],OsuSim.JudgeCntColors[j],
                                x,Clamp(y-Math.Max(2.2,size*1.38)*(j+1),1,99),size));
                    }
                    hit[i].Inflate(5,3);
                }
            }
            if (options.ShowHitBar) DrawHitBar(dc);
            if (active < 0 || hit[active].IsEmpty) return;
            var rect = hit[active];
            var line = new Pen(Ink("#B35DE7CA"),1) { DashStyle = DashStyles.Dash };
            dc.DrawRoundedRectangle(Ink("#115DE7CA"),line,rect,3,3);
            if (moving >= 0)
            {
                var v = LayoutEditor.Read(options,active);
                var p = ScreenPoint(v[0]/100,v[1]/100);
                dc.DrawLine(line,new Point(area.Left,p.Y),new Point(area.Right,p.Y));
                dc.DrawLine(line,new Point(p.X,area.Top),new Point(p.X,area.Bottom));
            }
        }

        void DrawHitBar(DrawingContext dc)
        {
            double s = Clamp(options.HitBarScale,40,250)/100.0;
            double u = area.Height/1080.0*s;
            double barW = 320*u, capW = 340*u, capH = 28*u, stripH = 5.5*u;
            Point c = ScreenPoint(options.HitBarX/100.0,options.HitBarY/100.0);
            var bgRect = new Rect(c.X-capW/2,c.Y-capH/2,capW,capH);
            dc.DrawRoundedRectangle(Ink("#70080C14"),new Pen(Ink("#388CE8FF"),Math.Max(.6,.9*u)),bgRect,capH*.36,capH*.36);

            void Band(double halfRatio,string hex)
            {
                double bw = Math.Max(1,barW*Clamp(halfRatio,0,1));
                dc.DrawRoundedRectangle(Ink(hex),null,new Rect(c.X-bw/2,c.Y-stripH/2,bw,stripH),stripH*.45,stripH*.45);
            }
            if (options.Enabled)
            {
                double od = Clamp(options.Od,0,10);
                double wMeh = Math.Max(1,151-3*od);
                double wOk = Math.Max(1,127-3*od);
                double wGood = Math.Max(1,97-3*od);
                double wGreat = Math.Max(1,64-3*od);
                double wPf = options.ScoreMode == OsuScoreMode.ScoreV1 ? 16 : (od<=5 ? 22.4-0.6*od : 24.9-1.1*od);
                Band(1.0,"#B8E87A48");
                Band(wOk/wMeh,"#C4F5C542");
                Band(wGood/wMeh,"#CC57E37A");
                Band(wGreat/wMeh,"#DC38B6FF");
                Band(wPf/wMeh,"#F284F5FF");
            }
            else
            {
                // Standalone Malody mode: 3-tier Judge C bands (GOOD ±110 / COOL ±76 / BEST ±36)
                Band(1.0,"#C45CE082");
                Band(76.0/110.0,"#D8FFD454");
                Band(36.0/110.0,"#F260E6FF");
            }

            // Sample faded hit ticks + crisp center 0ms line + moving-average chevron
            double tickH = 16*u, tickW = Math.Max(1.2,2.4*u);
            var samples = options.Enabled
                ? new[]{(-0.42,"#5557E37A"),(-0.22,"#7738B6FF"),(-0.08,"#AA84F5FF"),(0.03,"#EE84F5FF"),(0.11,"#BB84F5FF"),(0.26,"#8838B6FF"),(-0.04,"#D884F5FF")}
                : new[]{(-0.55,"#66FFD454"),(-0.26,"#9960E6FF"),(-0.10,"#CC60E6FF"),(0.04,"#EE60E6FF"),(0.18,"#BB60E6FF"),(0.45,"#88FFD454"),(0.78,"#555CE082")};
            foreach (var sp in samples)
                dc.DrawRectangle(Ink(sp.Item2),null,new Rect(c.X+sp.Item1*(barW/2)-tickW/2,c.Y-tickH/2,tickW,tickH));
            double ctrW = Math.Max(1.4,2.2*u), ctrH = 22*u;
            dc.DrawRectangle(Ink("#F2FFFFFF"),null,new Rect(c.X-ctrW/2,c.Y-ctrH/2,ctrW,ctrH));

            double ax = c.X+0.04*(barW/2), ay = c.Y-stripH/2-3*u, aw = 5.5*u, ah = 5.5*u;
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(ax,ay),true,true);
                g.LineTo(new Point(ax-aw,ay-ah),true,false);
                g.LineTo(new Point(ax+aw,ay-ah),true,false);
            }
            tri.Freeze();
            dc.DrawGeometry(Ink("#F0FFFFFF"),null,tri);

            hit[4] = new Rect(bgRect.X-4,bgRect.Y-4,bgRect.Width+8,bgRect.Height+8);
        }

        int Target(Point p)
        {
            if (active < 0 || !area.Contains(p)) return -1;
            if (hit[active].Contains(p)) return active;
            for (int i=0;i<hit.Length;i++) if (hit[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            origin = e.GetPosition(this);
            int index = Target(origin);
            if (index < 0 || !BeginEdit(index)) return;
            moving = index;
            initial = LayoutEditor.Read(options,index);
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            Cursor = moving >= 0 || Target(p) >= 0 ? Cursors.SizeAll : Cursors.Arrow;
            if (moving < 0 || e.LeftButton != MouseButtonState.Pressed) return;
            double x = initial[0]+100*(p.X-origin.X)/area.Width, y = initial[1]-100*(p.Y-origin.Y)/area.Height;
            Drag(Math.Round(Clamp(x,0,100),1),Math.Round(Clamp(y,0,100),1));
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { moving=-1; EndEdit?.Invoke(); InvalidateVisual(); }
    }
}
