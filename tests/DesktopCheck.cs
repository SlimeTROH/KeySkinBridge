// Build with ./build.ps1 -DesktopCheck. Runs on an STA dispatcher with no Window or desktop interaction.
using KeySkin;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class DesktopCheck
{
    static string root;
    static Studio studio;
    static T View<T>(string id) where T:FrameworkElement => (T)studio.Root.FindName(id);
    static T Edit<T>(string id) where T:FrameworkElement => (T)((Grid)View<Grid>("Editor").Children[0]).FindName(id);
    static void Check(bool ok,string why) { if (!ok) throw new Exception(why); }
    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    static void Toggle(CheckBox c,bool on)
    {
        c.IsChecked = on;
        c.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,c));
    }
    static async Task Draw(string name,int width=1080,int height=704,double scale=1)
    {
        var view = studio.Root;
        view.Measure(new Size(width,height));
        view.Arrange(new Rect(0,0,width,height));
        view.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        view.UpdateLayout();
        var frame = new RenderTargetBitmap((int)(width*scale),(int)(height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        frame.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using (var stream = File.Create(Path.Combine(root,name+".png"))) encoder.Save(stream);
        Console.WriteLine("Rendered "+name);
    }

    static async Task Run(string[] args)
    {
        root = Path.GetFullPath("work/ui-check");
        Directory.CreateDirectory(root);
        studio = new Studio();
        var target = View<ComboBox>("Target");
        var run = View<Button>("Run");
        var list = View<ListBox>("Jobs");
        if (args.Length == 3 && args[0] == "--export-judge")
        {
            await studio.Add(new[]{args[1]});
            target.SelectedIndex = (int)ConvertTarget.MalodyV;
            View<TextBox>("Output").Text = Path.GetFullPath(args[2]);
            Toggle(View<CheckBox>("Cut"),true);
            View<TextBox>("CutValue").Text = "60";
            Toggle(View<CheckBox>("Sim"),true);
            Toggle(View<CheckBox>("HitBar"),true);
            await studio.Preview();
            Check(View<Grid>("Editor").Children.Count == 1,View<TextBlock>("Status").Text);
            Click(Edit<Button>("RulesTab"));
            Toggle(Edit<CheckBox>("Judge6"),true);
            Click(Edit<Button>("Apply"));
            Check(studio.Validate(out var options, out string error) && options.Sim.ShowJudge6 &&
                  options.Sim.ShowHitBar && options.Sim.Enabled, error ?? "six-tier settings lost");
            await studio.Run(false);
            var exported = (Job)list.Items[0];
            Check(exported.Written.Count > 0 && exported.Failure == null,View<TextBox>("Log").Text);
            Console.WriteLine("WPF six-tier exports: " + exported.Written.Count);
            return;
        }
        await Draw("home");
        await Draw("compact",848,516);
        Check(!run.IsEnabled,"cannot convert empty queue");
        await studio.Preview();
        Toggle(Edit<CheckBox>("Sim"),true);
        Edit<TextBox>("X").Text = "NaN";
        Check(!Edit<Button>("Apply").IsEnabled,"NaN must be rejected");
        Edit<TextBox>("X").Text = "0";
        Edit<TextBox>("Font").Text = "18";
        Check(Edit<Button>("Apply").IsEnabled,"18% is supported for the score");
        Click(Edit<Button>("Cancel"));
        Check(View<CheckBox>("Sim").IsChecked == false && View<CheckBox>("HitBar").IsChecked == false,"cancel must not commit");
        if (args.Length != 0)
        {
            await studio.Add(args.Concat(args.Take(1)));
            Check(list.Items.Count == args.Length,"duplicate path");
            await Draw("queue");
            Toggle(View<CheckBox>("Sim"),true);
            Toggle(View<CheckBox>("Cut"),true);
            await Draw("mixed",848,516,1.25);
            target.SelectedIndex = (int)ConvertTarget.Malody4;
            Check(View<CheckBox>("Sim").Visibility == Visibility.Collapsed,"sim must disappear when not applicable");
            Check(studio.Validate(out var settings,out string invalid) && !settings.Sim.Enabled,invalid ?? "sim must not leak");
            target.SelectedIndex = 0;
            View<TextBox>("CutValue").Text = "301";
            Check(!run.IsEnabled,"invalid cut");
            View<TextBox>("CutValue").Text = "60";
            Check(run.IsEnabled,"valid cut");
            for(int i=0;i<args.Length;i++)
            {
                list.SelectedIndex = i;
                await studio.Preview();
                Check(View<Grid>("Editor").Children.Count == 1,View<TextBlock>("Status").Text);
                await Draw("preview-"+i);
                if (i == 0) await Draw("preview-small",848,516);
                Click(Edit<Button>("Apply"));
            }
            Click(View<Button>("Clear"));
        }
        string dir = Path.Combine(root,"case-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir,"test.msz");
        using(var streamOut = File.Create(src))
        using(var archive = new ZipArchive(streamOut, ZipArchiveMode.Create))
        {
            var raw = new byte[12*6*4];
            for(int j=0;j<raw.Length;j++) raw[j]=255;
            var sprite = BitmapSource.Create(12,6,96,96,PixelFormats.Bgra32,null,raw,12*4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(sprite));
            using(var stream = archive.CreateEntry("n.png").Open())
            using(var bytes = new MemoryStream())
            {
                png.Save(bytes);
                bytes.WriteTo(stream);
            }
            using(var stream = new StreamWriter(archive.CreateEntry("script-key-4K.mui").Open()))
            {
                stream.WriteLine("@unit 720");
                for(int j=1;j<=4;j++)
                    stream.WriteLine("note-"+j+"\n  anchor=4\n  pos="+(390+j*100)+",720\n  pos2="+(390+j*100)+",100\n  size=100,50\n  type=2\n  tex=n.png\n  tex2=n.png\n  tex3=n.png");
            }
        }
        Click(View<Button>("ResetAll"));
        var bad = Path.Combine(dir,"retry.msz");
        File.WriteAllText(bad,"broken");
        await studio.Add(new[]{src,bad});
        View<TextBox>("Output").Text = Path.Combine(dir,"out");
        Toggle(View<CheckBox>("Cut"),true);
        View<TextBox>("CutValue").Text = "110";
        var first = studio.Run(false);
        studio.Stop(false);
        await first;
        var job = (Job)list.Items[0];
        Check(job.Written.Count == 1 && job.Failure == null,View<TextBox>("Log").Text);
        string file = job.Written.Single();
        var other = (Job)list.Items[1];
        Check(other.Failure == null && other.Written.Count == 0,"stop after first input");
        await studio.Run(false);
        Check(other.Failure != null && job.Written.Single() == file,"resume pending input");
        File.Copy(src,bad,true);
        await studio.Run(true);
        Check(other.Failure == null && other.Written.Count == 1 && job.Written.Single() == file,"retry failed only");
        Click(View<Button>("Clear"));
        await studio.Add(new[]{file});
        target.SelectedIndex = (int)ConvertTarget.LnCutOnly;
        Toggle(View<CheckBox>("Cut"),false);
        Check(!run.IsEnabled,"same-version requires an actual change");
        Toggle(View<CheckBox>("Sim"),true);
        Check(run.IsEnabled,"sim-only must be supported");
        await studio.Preview();
        Edit<TextBox>("X").Text = "0";
        Edit<TextBox>("Font").Text = "18";
        Edit<ComboBox>("Widget").SelectedIndex = 4;
        Edit<TextBox>("X").Text = "50";
        Edit<TextBox>("Y").Text = "26";
        Edit<TextBox>("Font").Text = "120";
        Edit<ComboBox>("ScoreMode").SelectedIndex = 2; // osu!lazer
        Click(Edit<Button>("RulesTab"));
        Toggle(Edit<CheckBox>("Judge6"),true);
        Check(Edit<Border>("Judge6Box").Visibility == Visibility.Visible,"judge6 preset box must show when Judge6 is on");
        Edit<ComboBox>("JudgePreset").SelectedIndex = 1; // otya preset
        Check(Edit<System.Windows.Controls.Primitives.UniformGrid>("JudgePreviewGrid").Children.Count == 6,"judge6 preview grid must render 6 icons");
        await Draw("preview-judge6-presets");
        Toggle(Edit<CheckBox>("Card"),false);
        Click(Edit<Button>("Apply"));
        await studio.Run(false);
        job = (Job)list.Items[0];
        Check(job.Failure == null && job.Written.Count == 1,View<TextBox>("Log").Text);
        // Verify selected otya preset PNG bytes were actually written into kb_osu_j1.png!
        using (var arP = new Archive(job.Written[0], null, true))
        {
            var j1 = arP.Read(arP.Names.First(n => n.EndsWith("kb_osu_j1.png", StringComparison.OrdinalIgnoreCase)), 4 << 20);
            var expected = OsuSim.LoadPresetJudge6Pngs("otya")[0];
            Check(j1.SequenceEqual(expected), "kb_osu_j1.png must match selected otya preset bytes");
        }
        var skin = Job.Read(job.Written[0],16d/9);
        var sample = PreviewData.Load(skin,16d/9,null);
        Check(sample.Saved != null && sample.Saved.ScoreX == 0 && sample.Saved.ScoreFontSize == 18 &&
              sample.Saved.ScoreMode == OsuScoreMode.Lazer && sample.Saved.ShowHitBar &&
              sample.Saved.HitBarX == 50 && sample.Saved.HitBarY == 26 && sample.Saved.HitBarScale == 120 &&
              sample.Saved.Enabled && !sample.Saved.ShowResultCard && sample.DetectedCut == 110,"sim-only round trip");
        var res = Conversion.Convert(skin.Path,dir,ConvertTarget.LnCutOnly,Console.WriteLine,lnCutPx:40);
        var revised = PreviewData.Load(Job.Read(res.Files.Single(),16d/9),16d/9,null);
        Check(revised.Saved != null && !revised.Saved.ShowResultCard && revised.DetectedCut == 40,"LN-only must keep HUD");
        using (var ar = new Archive(res.Files.Single(),null,true))
        {
            var lua = ar.Text(ar.Names.First(n => n.EndsWith(".lua")));
            Check(lua.Contains(OsuSim.LuaMarkerBegin) && lua.Contains("local lnCutPx=40"),"intact Lua references");
        }
        // Standalone Malody Hit Error Bar mode (Sim=OFF, HitBar=ON)
        Click(View<Button>("Clear"));
        await studio.Add(new[]{file});
        target.SelectedIndex = (int)ConvertTarget.LnCutOnly;
        Toggle(View<CheckBox>("Cut"),false);
        Toggle(View<CheckBox>("Sim"),false);
        Toggle(View<CheckBox>("HitBar"),true);
        Check(run.IsEnabled,"standalone hitbar-only must be supported");
        await studio.Preview();
        Check(Edit<ComboBox>("Widget").SelectedIndex == 4,"standalone hitbar must lock widget to HitBar");
        Check(Edit<StackPanel>("Rules").Visibility == Visibility.Collapsed,"standalone hitbar must hide Osu rules");
        Edit<TextBox>("X").Text = "50";
        Edit<TextBox>("Y").Text = "24";
        Edit<TextBox>("Font").Text = "135";
        await Draw("preview-standalone-hitbar");
        Click(Edit<Button>("Apply"));
        await studio.Run(false);
        job = (Job)list.Items[0];
        Check(job.Failure == null && job.Written.Count == 1,View<TextBox>("Log").Text);
        var standalone = PreviewData.Load(Job.Read(job.Written[0],16d/9),16d/9,null);
        Check(standalone.Saved != null && !standalone.Saved.Enabled && standalone.Saved.ShowHitBar &&
              standalone.Saved.HitBarX == 50 && standalone.Saved.HitBarY == 24 && standalone.Saved.HitBarScale == 135 &&
              standalone.DetectedCut == 110,"standalone hitbar round trip");
        await Draw("done");
        Click(View<Button>("HelpButton"));
        await Draw("help");
        // EnvironmentCheck unit tests (current machine OK + simulated missing .NET / WPF / DirectX / GDI+)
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
        Console.WriteLine("Desktop, environment check and same-version round trips OK");
    }
    [STAThread]
    public static int Main(string[] args)
    {
        var app = DesktopApp.Create();
        var d = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
        int code = 0;
        d.BeginInvoke(new Action(async () =>
        {
            try { await Run(args); }
            catch(Exception ex) { Console.Error.WriteLine(ex); code=1; }
            finally { d.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        GC.KeepAlive(app);
        return code;
    }
}
