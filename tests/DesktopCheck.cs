// Build with ./build.ps1 -DesktopCheck. Runs on an STA dispatcher without displaying windows.
using KeySkin;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class DesktopCheck
{
    static string root;
    static Studio studio;
    static T View<T>(string id) where T : FrameworkElement => (T)studio.Root.FindName(id);
    static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    static void Toggle(CheckBox c, bool on)
    {
        c.IsChecked = on;
        c.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent, c));
    }

    static async Task Draw(string name, int width = 1200, int height = 740, double scale = 1)
    {
        await studio.WaitPreviewAsync();
        var view = studio.Root;
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Snapshot(name, width, height, scale);
    }

    static RenderTargetBitmap Snapshot(string name, int width, int height, double scale, FrameworkElement element = null)
    {
        var view = element ?? studio.Root;
        view.UpdateLayout();
        var frame = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        frame.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using (var stream = File.Create(Path.Combine(root, name + ".png"))) encoder.Save(stream);
        Console.WriteLine("Rendered " + name);
        return frame;
    }

    // Sample the empty queue area, where the system ListBox template paints
    // its disabled brush. Item backgrounds alone would miss this regression.
    static void CheckQueueBackground(RenderTargetBitmap frame)
    {
        var queue = View<ListBox>("Jobs");
        var point = queue.TranslatePoint(new Point(queue.ActualWidth / 2, queue.ActualHeight - 12), studio.Root);
        var pixel = new byte[4];
        frame.CopyPixels(new Int32Rect((int)(point.X * frame.DpiX / 96), (int)(point.Y * frame.DpiY / 96), 1, 1), pixel, 4, 0);
        var actual = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        var panel = ((SolidColorBrush)View<Border>("QueueCard").Background).Color;
        Check(actual == panel, "queue background " + actual + " instead of " + panel);
    }

    // Drive the same dispatcher and exporter used by the desktop application. Each
    // operation is started before yielding so the race tests don't depend on I/O timing.
    static async Task ReviewRegression(string dir, string plain, string saved)
    {
        var list = View<ListBox>("Jobs");
        var stage = (Stage)View<Grid>("StageHost").Children[0];
        object Field(string name) => typeof(Stage).GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(stage);
        PreviewData Preview() => (PreviewData)Field("source");
        bool Visible(string id) => View<FrameworkElement>(id).Visibility == Visibility.Visible;
        void Clear()
        {
            Click(View<Button>("Clear"));
            Click(View<Button>("ResetAll"));
            Click(View<Button>("AutoFolder"));
        }
        Clear();
        var folder = Directory.CreateDirectory(Path.Combine(dir, "mania")).FullName;
        var osk = Path.Combine(folder, "judge.osk");
        var art = OsuSim.LoadPresetJudge6Pngs("otya");
        using (var z = new ZipArchive(File.Create(osk), ZipArchiveMode.Create))
        {
            using (var ini = new StreamWriter(z.CreateEntry("skin.ini").Open()))
                ini.Write("[General]\nName: Judge check\nVersion: 2.7\n[Mania]\nKeys: 4\n" +
                    "Colour1: 10,14,22,0\nColour2: 10,14,22,128\nColour3: 10,14,22,255\nColour4: 10,14,22,0\n");
            void Put(string name, byte[] data)
            {
                using (var stream = z.CreateEntry(name + ".png").Open()) stream.Write(data, 0, data.Length);
            }
            int grade = 0;
            foreach (var suffix in new[] { "300g","300","200","100","50","0" }) Put("mania-hit" + suffix, art[grade++]);
            foreach (var name in new[] { "mania-stage-light", "lightingN", "mania-stage-bottom", "scorebar-colour" })
            {
                Put(name + "-0", art[0]);
                Put(name + "-1", art[1]);
            }
            Put("mania-note1", art[1]); Put("mania-note2", art[2]);
        }

        var invalid = Path.Combine(dir,"invalid.msp");
        File.WriteAllText(invalid, "no zip");
        await studio.Add(new[] { saved, osk, invalid, plain });
        Check(Visible("LoadSaved") && Field("judgeSample") != null &&
            ((OsuSimOptions)Field("options")).ShowJudge6 && !View<CheckBox>("Sim").IsChecked.Value,
            "saved six-tier preview must work without enabling editing");
        list.SelectedIndex = 1;
        var earlier = studio.WaitPreviewAsync();
        Check(!Visible("LoadSaved") && !Visible("LoadSavedSim") && Preview() == null, "stale controls while loading");
        list.SelectedIndex = 0;
        await Task.WhenAll(earlier, studio.WaitPreviewAsync());
        Check(Preview()?.Title == ((Job)list.SelectedItem).Name && Visible("LoadSaved") && Field("judgeSample") != null,
            "a background completion replaced a cached selection");
        list.SelectedIndex = 2;
        await studio.WaitPreviewAsync();
        Check(Visible("PreviewErrorBox") && Preview() == null && !Visible("LoadSaved"), "stale preview after error");
        Click(View<Button>("LoadSaved"));
        Check(View<CheckBox>("Sim").IsChecked == false, "stale saved layout applied after error");
        Clear();
        Check(!Visible("PreviewErrorBox") && !Visible("PreviewBusy") && Preview().Demo, "error on demo");
        await studio.Add(new[] { saved, osk });
        list.SelectedIndex = 1;
        earlier = studio.WaitPreviewAsync();
        Clear();
        await earlier;
        Check(!Visible("PreviewBusy") && !Visible("LoadSaved") && Preview().Demo, "busy or obsolete layout on demo");

        await studio.Add(new[] { plain, osk });
        var output = View<TextBox>("Output");
        Check(Path.GetDirectoryName(output.Text) == folder, "first eligible entry when V is blocked");
        Toggle(View<CheckBox>("Cut"), true);
        string shown = output.Text;
        Check(Path.GetDirectoryName(shown) == Path.GetDirectoryName(plain), "automatic path was stale after unblocking V");
        await studio.Run(false);
        Check(output.Text == shown && list.Items.Cast<Job>().All(j => j.Failure == null && j.Written.Count != 0 &&
            j.Written.All(path => Path.GetDirectoryName(path) == shown)), "automatic output differs from displayed path");
        string manual = Path.Combine(dir, "manual");
        output.Text = manual;
        Toggle(View<CheckBox>("Cut"), false);
        Check(output.Text == manual, "custom path lost after changing options");
        studio.SelectTarget(ConvertTarget.Auto);
        Toggle(View<CheckBox>("Sim"), true);
        Toggle(View<CheckBox>("Judge6"), true);
        Toggle(View<CheckBox>("Cut"), true);
        Check(Field("options") == null && Field("judgeSample") == null && (double)Field("customCut") == 0 &&
            !View<Button>("CenterTrack").IsEnabled, "V-only features leaked into V -> 4.x preview");
        list.SelectedIndex = 1;
        await studio.WaitPreviewAsync();
        var bg = Preview().Elements.Where(x => x.FillHex == "#0A0E16").ToArray();
        Check(bg.Length == 2 && bg[0].Alpha == .25 && bg[1].Alpha == 1, "osu! background is not using export opacity");
        Check(Preview().Elements.Count(x => x.Role == PreviewRole.KeyLight) == 2 &&
            Field("judgeSample") != null, "animated-only stage light, hit or six-tier preview missing");

        studio.SelectTarget(ConvertTarget.MalodyV);
        var loading = studio.ImportJudgesAsync(osk);
        View<ComboBox>("ScoreMode").SelectedIndex = 2;
        View<TextBox>("Od").Text = "7.5";
        Check(!View<Button>("Run").IsEnabled && !View<Button>("Retry").IsEnabled, "export enabled during judge import");
        var run = studio.Run(false);
        var retry = studio.Run(true);
        Check(!studio.IsConverting && run.IsCompleted && retry.IsCompleted && !Directory.Exists(manual), "import guard bypassed");
        await loading;
        Check(studio.Validate(out var options, out string msg) && options.Sim.JudgeSourcePath == osk &&
            options.Sim.ScoreMode == OsuScoreMode.Lazer && options.Sim.Od == 7.5 && View<Button>("Run").IsEnabled,
            msg ?? "judge load discarded concurrent edits");
        await studio.Run(false);
        var item = (Job)list.Items[0];
        Check(item.Failure == null && item.Written.Count == 1, "failed to export imported artwork");
        using (var a = new Archive(item.Written.Single(), null, true))
            Check(a.Read("kb_osu_j1.png", 4 << 20).SequenceEqual(art[0]), "imported bytes were lost");
        Check(PreviewData.Load(Job.Read(item.Written[0], 16d/9), 16d/9, null).Saved.ScoreMode == OsuScoreMode.Lazer,
            "new score mode was not exported");
        loading = studio.ImportJudgesAsync(osk);
        View<ComboBox>("JudgePreset").SelectedIndex = 1;
        await loading;
        Check(studio.Validate(out options, out msg) && options.Sim.JudgeSourcePath == "" && options.Sim.JudgePreset == "otya",
            "preset overridden by pending import");
        loading = studio.ImportJudgesAsync(osk);
        Click(View<Button>("ResetAll"));
        await loading;
        Check(studio.Validate(out options, out msg) && !options.Sim.Enabled && options.Sim.JudgeSourcePath == "",
            "reset overridden by pending import");
        Clear();

        // Synthetic native modules cover names unrelated to the converter, reversed ZIP order,
        // separate assets, nested roots, damaged children and identical skin titles.
        string vdir = Directory.CreateDirectory(Path.Combine(dir, "collection")).FullName;
        void Fixture(string path, int count)
        {
            Directory.CreateDirectory(path);
            var skin = new Skin { Keys = count, Scale = .5, Title = "same", Creator = "test" };
            var pic = new Picture { File = "n.png", Bytes = art[0] };
            var image = new KeySkin.Visual { Picture = pic, W = 10, H = 5 }.Write();
            skin.Modules.Add(new Module { Name = "tap", Usage = Usage.Note, Kind = Kind.Tap, Slot = 11, Content = new Pb().Msg(1, image) });
            skin.Modules.Add(new Module { Name = "overlay", Usage = Usage.Cover, Kind = Kind.Image, Content = image });
            skin.Modules.Add(new Module { Name = "skip", Usage = Usage.Skip, Kind = Kind.Image, Content = image });
            skin.Modules.Add(new Module { Name = "invisible", Alpha = 0, Kind = Kind.Image, Content = image });
            foreach (int trigger in new[] { 7, 15 })
                for (int n = 1; n <= count; n++)
                    skin.Modules.Add(new Module { Name = "lit" + trigger + "_" + n, Kind = Kind.Image,
                        Trigger = trigger, TriggerValue = 1, Lane = n, X = n * 10, Y = 10, Content = image });
            File.WriteAllBytes(Path.Combine(path, "n.png"), art[0]);
            File.WriteAllBytes(Path.Combine(path, "info.asm"), skin.Encode().ToArray());
            File.WriteAllText(Path.Combine(path, Skin.ScriptName), "-- original " + count);
            File.WriteAllText(Path.Combine(path, count + ".txt"), "belongs to this skin");
        }
        Fixture(Path.Combine(vdir, "Z6"), 6);
        Fixture(Path.Combine(vdir, "A4"), 4);
        var multi = Path.Combine(dir, "multi.zip");
        using (var zip = new ZipArchive(File.Create(multi), ZipArchiveMode.Create))
            foreach (var f in Directory.GetFiles(vdir, "*", SearchOption.AllDirectories).OrderByDescending(f => f))
                using (var src = File.OpenRead(f))
                using (var dst = zip.CreateEntry(f.Substring(vdir.Length + 1).Replace('\\', '/')).Open()) src.CopyTo(dst);
        foreach (string path in new[] { multi, vdir })
        {
            await studio.Add(new[] { path });
            var selector = View<ComboBox>("Keys");
            Check(selector.Items.Count == 2 && Preview()?.Keys == 4, "multi-entry keys missing");
            selector.SelectedIndex = 1;
            await studio.WaitPreviewAsync();
            Check(Preview()?.Keys == 6 && Preview().Elements.Count == 2 &&
                Preview().Elements.All(x => x.Role == PreviewRole.KeyLight && Math.Abs(x.X - .2) < .001),
                "V cover, hidden layer or extra transient shown");
            Toggle(View<CheckBox>("Cut"), true);
            output.Text = Path.Combine(dir,"multi-out");
            await studio.Run(false);
            var job = (Job)list.Items[0];
            Check(job.Written.Count == 2 && job.Failure == null, "lost multi-entry output");
            var keys = job.Written.Select(f => {
                using (var a = new Archive(f, null, true))
                {
                    int n = new VMsg(a.Read("info.asm", 16 << 20)).M(1).M(7).I(4);
                    Check(a.HasOwn(n + ".txt") && a.Names.Count(v => v.EndsWith(".txt")) == 1 &&
                        a.Text(Skin.ScriptName).Contains("-- original " + n), "sibling file leakage");
                    return n;
                }
            });
            Check(keys.SequenceEqual(new[] {4,6}), "unstable multi-entry order or wrong metadata");
            Clear();
        }
        Fixture(vdir, 5);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(vdir, "bad")).FullName,"info.asm"), "bad");
        var result = Conversion.Convert(vdir, Path.Combine(dir,"nested-out"), ConvertTarget.LnCutOnly, _ => {}, lnCutPx:60);
        Check(result.Files.Count == 3 && result.Failed == 1, "bad root masked good siblings or missing failure report");
        using (var ar = new Archive(result.Files[0], null, true))
            Check(ar.HasOwn("5.txt") && ar.Names.All(n => !n.Contains("/")), "child files copied into root");
        Console.WriteLine("Multi-root, routing, preview races, artwork import & transparency OK");
    }

    static void CheckSkinGuide()
    {
        // Exercise the real first-run branch without consuming the user's first run.
        string local = Path.Combine(root, "first-run-" + Guid.NewGuid().ToString("N"));
        int displayed = 0;
        SkinGuide.ShowOnce(local, () =>
        {
            displayed++;
            var window = SkinGuide.CreateDialog(null);
            Check(!window.ShowInTaskbar && window.SizeToContent == SizeToContent.Height, "guide window");
            var content = (Grid)window.Content;
            var steps = (ScrollViewer)content.FindName("Steps");
            var done = (Button)content.FindName("Done");
            Check(done.IsDefault, "guide must support Enter");
            foreach (int w in new[] { 476, 342 })
            {
                content.Measure(new Size(w, w == 476 ? double.PositiveInfinity : 305));
                int h = w == 476 ? (int)Math.Ceiling(content.DesiredSize.Height) : 305;
                content.Arrange(new Rect(0, 0, w, h));
                content.UpdateLayout();
                Check(done.IsEnabled && done.ActualWidth >= 100 && done.ActualHeight >= 34, "guide close button");
                Check(done.TranslatePoint(new Point(0, done.ActualHeight), content).Y <= h, "guide footer clipped");
                Check(steps.ScrollableWidth == 0, "guide needs horizontal scroll");
                Check(w == 476 ? steps.ScrollableHeight < 1 : steps.ScrollableHeight > 0, "guide scrolling");
                Snapshot("v-guide-" + w, w, h, 1, content);
            }
            bool closed = false;
            window.Closed += (s,e) => closed = true;
            Click(done);
            Check(closed, "guide did not close");
        });
        SkinGuide.ShowOnce(local, () => displayed++);
        Check(displayed == 1, "guide must not repeat after close");
        string blocked = Path.Combine(local, "blocked");
        File.WriteAllText(blocked, "");
        SkinGuide.ShowOnce(blocked, () => displayed++);
        Check(displayed == 2, "a read-only profile must still show the guide");
        Console.WriteLine("First run, repeat launch, unwritable profile and guide sizing OK");
    }

    static async Task Run(string[] args)
    {
        root = Path.GetFullPath("work/ui-check");
        Directory.CreateDirectory(root);
        CheckSkinGuide();
        if (args.Length == 1 && args[0] == "--guide") return;
        studio = new Studio();
        var run = View<Button>("Run");
        var list = View<ListBox>("Jobs");
        if(args.Length==1 && args[0]=="--tracks")
        {
            Click(View<Button>("TabLayout"));
            Toggle(View<CheckBox>("Tracks"),true);
            View<TextBox>("TrackWidth").Text="32";
            View<TextBox>("TrackCenter").Text="42";
            await Draw("track-edit");
            await Draw("track-small",900,560);
            Click(View<Button>("TrackRight"));
            Check(View<TextBox>("TrackCenter").Text=="84","right edge");
            Click(View<Button>("TrackMiddle"));
            Check(View<TextBox>("TrackCenter").Text=="50","centre track");
            Click(View<Button>("TrackReset"));
            Check(View<CheckBox>("Tracks").IsChecked==false,"restore");
            Toggle(View<CheckBox>("Sim"),true);
            Check(new[]{"Combo","Judge6","NativeJudge"}.All(n=>View<CheckBox>(n).IsChecked==false),"hidden grade defaults, original combo");
            Toggle(View<CheckBox>("Judge6"),true);
            Toggle(View<CheckBox>("NativeJudge"),true);
            Check(View<CheckBox>("Judge6").IsChecked==false,"native grade selected");
            Toggle(View<CheckBox>("Judge6"),true);
            Check(View<CheckBox>("NativeJudge").IsChecked==false,"osu grade selected");
            Toggle(View<CheckBox>("Judge6"),false);
            var owner=new Window();
            var entries=InstalledSkins.Scan(InstalledSkins.Locate(),Console.WriteLine);
            Console.WriteLine("Installed Key skins "+entries.Count);
            var installed=new InstalledSkins(null,entries);
            installed.Root.Measure(new Size(590,510)); installed.Root.Arrange(new Rect(0,0,590,510));
            Snapshot("installed-skins",590,510,1,installed.Root);
            var updates=new UpdateDialog(owner,studio);
            var grid=updates.Root;
            grid.UpdateLayout();
            grid.Measure(new Size(510,double.PositiveInfinity));grid.Arrange(new Rect(0,0,510,grid.DesiredSize.Height));
            grid.UpdateLayout();
            Snapshot("update-dialog",510,(int)Math.Ceiling(grid.DesiredSize.Height),1,grid);
            var access=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var offer=new UpdateClient.Offer{Source="CNB",Package=new UpdatePackage{Version="2.1.99",
                Notes="测试公告 · 此处显示已验证的更新内容。",Patches=new UpdateAsset[0]}};
            typeof(UpdateDialog).GetField("offer",access).SetValue(updates,offer);
            foreach(var method in new[]{"ShowOffer","Present"})typeof(UpdateDialog).GetMethod(method,access).Invoke(updates,null);
            Check(View<Button>("Updates").Content.ToString().Contains("2.1.99"),"update badge");
            grid.UpdateLayout();
            grid.Measure(new Size(510,double.PositiveInfinity));grid.Arrange(new Rect(0,0,510,grid.DesiredSize.Height));
            grid.UpdateLayout();
            Snapshot("update-available",510,(int)Math.Ceiling(grid.DesiredSize.Height),1,grid);
            await Draw("update-badge",900,560);
            return;
        }

        if (args.Length == 3 && args[0] == "--export-judge")
        {
            await studio.Add(new[] { args[1] });
            studio.SelectTarget(ConvertTarget.MalodyV);
            View<TextBox>("Output").Text = Path.GetFullPath(args[2]);
            Toggle(View<CheckBox>("Cut"), true);
            View<TextBox>("CutValue").Text = "60";
            Toggle(View<CheckBox>("Sim"), true);
            Toggle(View<CheckBox>("HitBar"), true);
            Click(View<Button>("TabSim"));
            Toggle(View<CheckBox>("Judge6"), true);
            Check(studio.Validate(out var options, out string error) && options.Sim.ShowJudge6 &&
                  options.Sim.ShowHitBar && options.Sim.Enabled, error ?? "six-tier settings lost");
            await Draw("queue-ready", 1200, 740, 1.5);
            var conversion = studio.Run(false);
            if (studio.IsConverting)
            {
                Check(!list.IsEnabled, "queue must be locked while converting");
                CheckQueueBackground(Snapshot("queue-converting", 1200, 740, 1.5));
            }
            await conversion;
            Check(list.IsEnabled, "queue stayed locked after conversion");
            await Draw("queue-complete", 1200, 740, 1.5);
            var exported = (Job)list.Items[0];
            Check(exported.Written.Count > 0 && exported.Failure == null, View<TextBox>("Log").Text);
            Console.WriteLine("WPF six-tier exports: " + exported.Written.Count);
            return;
        }

        // Short spans may need to grow visually. The tap-sized cap path
        // stays unrestricted and switching the cut off restores the source.
        var shortLane = new PreviewLane { Y=0, TopY=1, MinBodyRatio=.75, H=.12, TopH=.12 };
        Check(Math.Abs(shortLane.ShortenedEnd(.2,.21,60)-.29)<1e-7, "short hold preview remains thinner than a tap");
        Check(shortLane.ShortenedEnd(.2,.21,0)==.21, "cut disabled changed the original span");
        Check(Math.Abs(shortLane.ShortenedEnd(.2,.8,60)-(.8-60d/720))<1e-7, "full cut lost on long hold");
        shortLane.MinBodyRatio=0;
        Check(shortLane.ShortenedEnd(.2,.21,60)==.2, "tap-sized cap still needs full shortening");

        // 1. Default startup view: always-on live demo preview + compact left queue
        Check(View<Grid>("StageHost").Children.Count == 1, "live preview stage must be mounted by default");
        Check(View<TextBlock>("PreviewTitle").Text == "示例皮肤", "default preview must show demo skin");
        await Draw("home");
        await Draw("compact", 900, 560);
        Check(!run.IsEnabled, "cannot convert empty queue");

        // 2. Real-time validation directly on main workbench (no separate Apply/Cancel page)
        Toggle(View<CheckBox>("Sim"), true);
        Click(View<Button>("TabLayout"));
        View<TextBox>("PosX").Text = "NaN";
        Check(!studio.Validate(out _, out _), "NaN coordinate must be rejected");
        View<TextBox>("PosX").Text = "0";
        View<TextBox>("PosSize").Text = "18";
        Check(studio.Validate(out _, out string vErr), vErr ?? "18% is supported for the score");
        Click(View<Button>("ResetAll"));
        Check(View<CheckBox>("Sim").IsChecked == false && View<CheckBox>("HitBar").IsChecked == false, "reset must clear sim & hitbar");

        if (args.Length != 0)
        {
            await studio.Add(args.Concat(args.Take(1)));
            Check(list.Items.Count == args.Length, "duplicate path");
            await Draw("queue");
            Click(View<Button>("TabConvert"));
            Toggle(View<CheckBox>("Shade"),true);
            View<Slider>("ShadeWidth").Value=64;
            View<Slider>("ShadeY").Value=10;
            Check(studio.Validate(out var shadow,out _) && shadow.Cover.Width==64 && shadow.Cover.Top==7,"cover layout");
            Click(View<Button>("ResetShade"));
            await Draw("sudden");
            Toggle(View<CheckBox>("Shade"),false);
            Check(View<CheckBox>("AutoHud").IsChecked==true,"auto-layout default");
            Toggle(View<CheckBox>("Hands"),true);
            View<ComboBox>("HandsPreview").SelectedIndex=1;
            View<Slider>("HandsSlider").Value=76;
            Check(View<TextBox>("HandsValue").Text=="76" && studio.Validate(out var little,out _) && little.Hands==76,"scale slider and numeric input");
            View<TextBox>("HandsValue").Text="39";
            Check(!studio.Validate(out _,out _),"invalid scale");
            View<TextBox>("HandsValue").Text="80";
            studio.SelectTarget(ConvertTarget.Malody4);
            Check(((Job)list.Items[0]).Block==null,"resize 4.x without changing versions");
            studio.SelectTarget(ConvertTarget.MalodyV);
            Toggle(View<CheckBox>("Sim"),true);
            Click(View<Button>("TabConvert"));
            await Draw("small-hands");
            Toggle(View<CheckBox>("Hands"),false);
            var opt=new OsuSimOptions {Enabled=true,ShowHitBar=true};
            var scene=new PreviewData(4);
            scene.Elements.Add(new PreviewElement{X=.9,Y=.82,W=.18,H=.09});
            scene.Elements.Add(new PreviewElement{X=.5,Y=.28,W=.25,H=.09});
            var baseline=HudLayout.FromPreview(scene,16d/9);
            var fit=baseline.Fit(opt);
            Check(fit.ScoreY!=opt.ScoreY && fit.HitBarY!=opt.HitBarY && opt.ScoreY==82,"overlapping score and bar");
            opt.Pinned=1;
            Check(baseline.Fit(opt).ScoreY==82,"manual score moved");
            opt.AutoLayout=false;
            Check(baseline.Fit(opt).HitBarY==28,"disabled placement moved the bar");
            Toggle(View<CheckBox>("Cut"), true);
            await Draw("mixed", 900, 560, 1.25);
            studio.SelectTarget(ConvertTarget.Malody4);
            Check(View<StackPanel>("NoVFeatureBox").Visibility == Visibility.Visible, "non-V target must explain why V features are inactive");
            Check(studio.Validate(out var settings, out string invalid) && !settings.Sim.Enabled, invalid ?? "sim must not leak");
            studio.SelectTarget(ConvertTarget.MalodyV);
            View<TextBox>("CutValue").Text = "301";
            Check(!run.IsEnabled, "invalid cut");
            View<TextBox>("CutValue").Text = "60";
            Check(run.IsEnabled, "valid cut");
            for (int i = 0; i < args.Length; i++)
            {
                list.SelectedIndex = i;
                await studio.WaitPreviewAsync();
                await Draw("preview-" + i);
            }
            Click(View<Button>("Clear"));
        }

        // 3. Build synthetic 4.x skin, run stop/resume/retry & round-trip same-version V workflows
        string dir = Path.Combine(root, "case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "test.msz");
        using (var streamOut = File.Create(src))
        using (var archive = new ZipArchive(streamOut, ZipArchiveMode.Create))
        {
            var raw = new byte[12 * 6 * 4];
            for (int j = 0; j < raw.Length; j++) raw[j] = 255;
            var sprite = BitmapSource.Create(12, 6, 96, 96, PixelFormats.Bgra32, null, raw, 12 * 4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(sprite));
            using (var stream = archive.CreateEntry("n.png").Open())
            using (var bytes = new MemoryStream())
            {
                png.Save(bytes);
                bytes.WriteTo(stream);
            }
            using (var stream = new StreamWriter(archive.CreateEntry("script-key-4K.mui").Open()))
            {
                stream.WriteLine("@unit 720");
                for (int j = 1; j <= 4; j++)
                    stream.WriteLine("note-" + j + "\n  anchor=4\n  pos=" + (390 + j * 100) + ",720\n  pos2=" + (390 + j * 100) + ",100\n  size=100,50\n  type=2\n  tex=n.png\n  tex2=n.png\n  tex3=n.png");
            }
        }

        Click(View<Button>("ResetAll"));
        Click(View<Button>("TabConvert"));
        var bad = Path.Combine(dir, "retry.msz");
        File.WriteAllText(bad, "broken");
        await studio.Add(new[] { src, bad });
        View<TextBox>("Output").Text = Path.Combine(dir, "out");
        Toggle(View<CheckBox>("Cut"), true);
        View<TextBox>("CutValue").Text = "110";
        await Draw("queue-idle");
        list.IsEnabled = false;
        try { CheckQueueBackground(Snapshot("queue-disabled", 1200, 740, 1)); }
        finally { list.IsEnabled = true; }
        var first = studio.Run(false);
        studio.Stop(false);
        await first;
        var job = (Job)list.Items[0];
        Check(job.Written.Count == 1 && job.Failure == null, View<TextBox>("Log").Text);
        string file = job.Written.Single();
        var other = (Job)list.Items[1];
        Check(other.Failure == null && other.Written.Count == 0, "stop after first input");
        await studio.Run(false);
        Check(other.Failure != null && job.Written.Single() == file, "resume pending input");
        File.Copy(src, bad, true);
        await studio.Run(true);
        Check(other.Failure == null && other.Written.Count == 1 && job.Written.Single() == file, "retry failed only");

        // 4. Import generated V skin -> under default Malody V target, seamlessly adjusts in-place (no cryptic LnCutOnly error!)
        Click(View<Button>("Clear"));
        await studio.Add(new[] { file });
        Check(studio.Target == ConvertTarget.MalodyV, "default target must be Malody V");
        Check(View<StackPanel>("VFeatureControls").Visibility == Visibility.Visible, "V skin under Malody V target must keep V features directly available");
        Toggle(View<CheckBox>("Cut"), false);
        Check(!run.IsEnabled, "same-version V adjust requires an actual change");
        Toggle(View<CheckBox>("Sim"), true);
        Check(run.IsEnabled, "sim-only V adjust must be supported directly under Malody V target");

        // Configure Layout + test one-click CenterTrack + Sim directly on live workbench
        Click(View<Button>("TabLayout"));
        Click(View<Button>("CenterTrack"));
        View<TextBox>("PosX").Text = "0";
        View<TextBox>("PosSize").Text = "18";
        View<ComboBox>("Widget").SelectedIndex = 4;
        View<TextBox>("PosX").Text = "50";
        View<TextBox>("PosY").Text = "26";
        View<TextBox>("PosSize").Text = "120";
        await Draw("layout-tab");

        Click(View<Button>("TabSim"));
        View<ComboBox>("ScoreMode").SelectedIndex = 2; // osu!lazer
        Toggle(View<CheckBox>("Judge6"), true);
        Check(View<Border>("Judge6Box").Visibility == Visibility.Visible, "judge6 preset box must show when Judge6 is on");
        View<ComboBox>("JudgePreset").SelectedIndex = 1; // otya preset
        Check(View<UniformGrid>("JudgePreviewGrid").Children.Count == 6, "judge6 preview grid must render 6 icons");
        await Draw("sim-judge6-presets");
        Toggle(View<CheckBox>("Card"), false);
        await studio.Run(false);
        job = (Job)list.Items[0];
        Check(job.Failure == null && job.Written.Count == 1, View<TextBox>("Log").Text);

        using (var arP = new Archive(job.Written[0], null, true))
        {
            var j1 = arP.Read(arP.Names.First(n => n.EndsWith("kb_osu_j1.png", StringComparison.OrdinalIgnoreCase)), 4 << 20);
            var expected = OsuSim.LoadPresetJudge6Pngs("otya")[0];
            Check(j1.SequenceEqual(expected), "kb_osu_j1.png must match selected otya preset bytes");
        }
        var skin = Job.Read(job.Written[0], 16d / 9);
        var sample = PreviewData.Load(skin, 16d / 9, null);
        Check(sample.Saved != null && sample.Saved.ScoreX == 0 && sample.Saved.ScoreFontSize == 18 &&
              sample.Saved.ScoreMode == OsuScoreMode.Lazer && sample.Saved.ShowHitBar &&
              sample.Saved.HitBarX == 50 && sample.Saved.HitBarY == 26 && sample.Saved.HitBarScale == 120 &&
              sample.Saved.Enabled && !sample.Saved.ShowResultCard && sample.DetectedCut == 110, "sim-only round trip");

        var res = Conversion.Convert(skin.Path, dir, ConvertTarget.LnCutOnly, Console.WriteLine, lnCutPx: 40);
        var revised = PreviewData.Load(Job.Read(res.Files.Single(), 16d / 9), 16d / 9, null);
        Check(revised.Saved != null && !revised.Saved.ShowResultCard && revised.DetectedCut == 40, "LN-only must keep HUD");
        using (var ar = new Archive(res.Files.Single(), null, true))
        {
            var lua = ar.Text(ar.Names.First(n => n.EndsWith(".lua")));
            Check(lua.Contains(OsuSim.LuaMarkerBegin) && lua.Contains("local lnCutPx=40"), "intact Lua references");
        }

        // 5. Standalone Malody Hit Error Bar mode (Sim=OFF, HitBar=ON) + Focus Zoom
        Click(View<Button>("Clear"));
        await studio.Add(new[] { file });
        studio.SelectTarget(ConvertTarget.MalodyV);
        Toggle(View<CheckBox>("Cut"), false);
        Toggle(View<CheckBox>("Sim"), false);
        Toggle(View<CheckBox>("HitBar"), true);
        Check(run.IsEnabled, "standalone hitbar-only must be supported");
        Check(View<ComboBox>("Widget").SelectedIndex == 4, "standalone hitbar must lock widget to HitBar");
        Check(View<StackPanel>("OsuRulesBox").Visibility == Visibility.Collapsed, "standalone hitbar must hide Osu rules");
        Click(View<Button>("TabLayout"));
        View<TextBox>("PosX").Text = "50";
        View<TextBox>("PosY").Text = "24";
        View<TextBox>("PosSize").Text = "135";
        await Draw("standalone-hitbar");
        await studio.Run(false);
        job = (Job)list.Items[0];
        Check(job.Failure == null && job.Written.Count == 1, View<TextBox>("Log").Text);
        var standalone = PreviewData.Load(Job.Read(job.Written[0], 16d / 9), 16d / 9, null);
        Check(standalone.Saved != null && !standalone.Saved.Enabled && standalone.Saved.ShowHitBar &&
              standalone.Saved.HitBarX == 50 && standalone.Saved.HitBarY == 24 && standalone.Saved.HitBarScale == 135 &&
              standalone.DetectedCut == 110, "standalone hitbar round trip");

        // Test Focus Zoom (Expand -> Restore), LogPage, and Help
        Click(View<Button>("Expand"));
        await Draw("expanded");
        Click(View<Button>("Expand"));
        Click(View<Button>("TabConvert"));
        await Draw("done");
        Click(View<Button>("HelpButton"));
        await Draw("help");
        Check(View<Button>("ShowSkinGuide").IsEnabled && View<TextBox>("Manual").Text.Contains("皮肤变量"), "guide missing from help");
        Click(View<Button>("HelpButton"));

        await ReviewRegression(dir, file, skin.Path);

        // 6. EnvironmentCheck unit tests
        var liveEnv = EnvironmentCheck.Evaluate(true);
        Check(liveEnv.IsOk && liveEnv.NetRelease.HasValue && liveEnv.NetRelease.Value >= EnvironmentCheck.RequiredNetRelease,
            "current machine environment must pass: " + EnvironmentCheck.BuildDiagnosticSummary(liveEnv));
        var oldNet = EnvironmentCheck.Evaluate(true, releaseOverride: 394802, useReleaseOverride: true,
            assemblyProbeOverride: _ => true, gdiProbeOverride: () => true, nativeDllProbeOverride: _ => true);
        Check(!oldNet.IsOk && oldNet.Missing.Count == 1 && oldNet.PrimaryDownloadUrl == EnvironmentCheck.DotNetDownloadUrl,
            "old .NET 4.6.2 must be rejected with DotNetDownloadUrl");
        string oldPrompt = EnvironmentCheck.BuildPromptMessage(oldNet);
        Check(oldPrompt.Contains("4.6.2") && oldPrompt.Contains("4.7.2") && oldPrompt.Contains(EnvironmentCheck.DotNetDownloadUrl),
            "old .NET prompt must list detected version, required version and official download URL");
        var noD3d = EnvironmentCheck.Evaluate(true, releaseOverride: 528040, useReleaseOverride: true,
            assemblyProbeOverride: _ => true, gdiProbeOverride: () => true, nativeDllProbeOverride: _ => false);
        Check(!noD3d.IsOk && noD3d.Missing.Count == 1 && noD3d.PrimaryDownloadUrl == EnvironmentCheck.DirectXDownloadUrl,
            "missing d3dcompiler_47.dll must point to DirectXDownloadUrl");
        var cliNoWpf = EnvironmentCheck.Evaluate(false, releaseOverride: 528040, useReleaseOverride: true,
            assemblyProbeOverride: name => !name.StartsWith("Presentation"), gdiProbeOverride: () => true, nativeDllProbeOverride: _ => false);
        Check(cliNoWpf.IsOk, "CLI mode must not require WPF or d3dcompiler_47.dll");
        var brokenCore = EnvironmentCheck.Evaluate(true, releaseOverride: 528040, useReleaseOverride: true,
            assemblyProbeOverride: name => name != "System.IO.Compression" && name != "PresentationFramework",
            gdiProbeOverride: () => false, nativeDllProbeOverride: _ => true);
        Check(!brokenCore.IsOk && brokenCore.Missing.Count == 3, "missing Core + GDI+ + WPF must report 3 issues");
        Console.WriteLine("Desktop, unified live-preview workbench, environment check and round trips OK");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var app = DesktopApp.Create();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var d = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
        int code = 0;
        d.BeginInvoke(new Action(async () =>
        {
            try { await Run(args); }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            finally { d.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        GC.KeepAlive(app);
        return code;
    }
}
