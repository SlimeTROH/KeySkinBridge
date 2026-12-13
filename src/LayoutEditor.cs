using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KeySkin
{
    internal sealed class LayoutEditor : Screen
    {
        readonly Job job;
        readonly string stock;
        readonly double aspect;
        readonly bool allowSim, hasCut, same;
        readonly Action<bool> close;
        readonly Stage stage;
        readonly Slider slider;
        PreviewData data;
        bool sync, loading;
        int active;
        string lastJudgeKey;
        BitmapSource judgePreviewTop;
        public OsuSimOptions Options { get; private set; }
        public bool UseCut => On("Cut");
        public double Cut { get; private set; }
        public bool IsMenuOpen => Select("Widget").IsDropDownOpen || Select("Keys").IsDropDownOpen || Select("ScoreMode").IsDropDownOpen || Select("JudgePreset").IsDropDownOpen;
        public bool Expanded => !Visible("RightSide");
        public void ShowAspect(string aspectText) { Text("AspectText").Text = aspectText; }
        public void Expand()
        {
            bool expand = !Expanded;
            Show("RightSide",!expand);
            Show("CutGroup",!expand && hasCut);
            Show("PreviewFooter",!expand);
            Show("StageHint",!expand && Root.ActualHeight >= 505);
            Grid.SetColumnSpan(Get<Border>("LeftSide"),expand ? 3 : 1);
            Btn("Expand").Content = expand ? "还原" : "放大";
        }

        void SwitchTab(bool rules)
        {
            Show("Positions",!rules);
            Show("Rules",rules);
            foreach (string id in new[]{"PositionTab","RulesTab"})
            {
                bool selected = id == "RulesTab" ? rules : !rules;
                Btn(id).Foreground = Color(selected ? "Mint" : "Dim");
                Btn(id).Background = Color(selected ? "Soft" : "Inset");
            }
        }

        public LayoutEditor(PreviewData source,Job item,double ratio,string stockPath,OsuSimOptions draft,
            bool cutOn,double cut,bool hasSim,bool hasCut,bool sameVersion,Action<bool> done) : base("Layout.xaml")
        {
            job = item; stock = stockPath; aspect = ratio; data = source; this.hasCut = hasCut;
            Options = draft; close = done; allowSim = hasSim; same = sameVersion;
            slider = Get<Slider>("Amount");
            stage = new Stage(ratio);
            Get<Grid>("StageHost").Children.Add(stage);
            Root.SizeChanged += (s,e) =>
            {
                bool small = e.NewSize.Height < 505;
                Root.Margin = small ? new Thickness(16,9,16,10) : new Thickness(24,15,24,21);
                Get<Border>("LeftSide").Padding = small ? new Thickness(12,7,12,7) : new Thickness(16,14,16,14);
                Get<Grid>("PreviewHeader").Margin = new Thickness(0,0,0,small ? 7 : 16);
                Get<DockPanel>("PreviewFooter").Margin = new Thickness(0,small ? 8 : 16,0,0);
                Show("StageHint",!small && !Expanded);
            };
            Text("Title").Text = data.Title;
            Text("Title").ToolTip = data.Title;
            Select("Keys").ItemsSource = data.Modes.Select(k => k + "K").ToArray();
            Select("Keys").SelectedIndex = Array.IndexOf(data.Modes,data.Keys);
            Select("Keys").IsEnabled = data.Modes.Length > 1;
            Select("Keys").SelectionChanged += async (s,e) => await ChangeMode();
            Select("Widget").ItemsSource = new[]{"分数  ·  Score","准度  ·  Accuracy","彩黄比  ·  MA","判定统计  ·  Judgements","实时判定条  ·  Hit Bar"};
            Select("Widget").SelectedIndex = 0;
            Select("Widget").SelectionChanged += (s,e) =>
            {
                if (sync) return;
                Choose(Select("Widget").SelectedIndex);
            };
            Select("ScoreMode").ItemsSource = new[]{"Score v1 (stable)","Score v2 (stable)","osu!lazer"};
            Select("ScoreMode").SelectedIndex = 0;
            Select("ScoreMode").SelectionChanged += (s,e) => { if (!sync) Update(); };
            Select("JudgePreset").ItemsSource = OsuSim.JudgePresets.Select(p => p.Name).ToArray();
            Select("JudgePreset").SelectedIndex = 0;
            Select("JudgePreset").SelectionChanged += (s,e) =>
            {
                if (sync) return;
                int pi = Select("JudgePreset").SelectedIndex;
                Options.JudgePreset = (pi >= 0 && pi < OsuSim.JudgePresets.Length) ? OsuSim.JudgePresets[pi].Id : "default";
                Options.ClearJudge();
                Update();
            };
            Click("ImportJudgeOsk", () => PickCustomJudgeSource(false));
            Click("ImportJudgeDir", () => PickCustomJudgeSource(true));
            Click("ClearJudgeSource", () =>
            {
                Options.ClearJudge();
                Update();
            });
            foreach(int n in new[]{0,40,60,80,110})
            {
                var button = new Button { Content = n.ToString(), Padding = new Thickness(7,0,7,0),
                    Margin = new Thickness(3,0,0,0), MinHeight = 29, FontSize = 12.5 };
                button.Click += (s,e) => SetCut(n);
                Get<System.Windows.Controls.Primitives.UniformGrid>("Presets").Children.Add(button);
            }
            Cut = cut;
            Show("CutGroup",hasCut);
            Toggle("Cut").IsChecked = cutOn;
            slider.Value = cut;
            Box("Value").Text = Num(cut);
            slider.ValueChanged += (s,e) => { if (!sync) SetCut(slider.Value); };
            Box("Value").TextChanged += (s,e) =>
            {
                if (sync) return;
                Toggle("Cut").IsChecked = true;
                Update();
            };
            Toggle("Sim").IsEnabled = allowSim;
            Toggle("HitBar").IsEnabled = allowSim;
            Toggle("Sim").Click += (s,e) =>
            {
                if (On("Sim") && !On("HitBar")) { sync = true; Toggle("HitBar").IsChecked = true; sync = false; }
                if (!On("Sim") && On("HitBar")) { SwitchTab(false); Choose(4); return; }
                Update();
            };
            Toggle("HitBar").Click += (s,e) =>
            {
                if (!On("Sim") && On("HitBar")) { SwitchTab(false); Choose(4); return; }
                if (active == 4 && !On("HitBar")) { Choose(0); return; }
                Update();
            };
            foreach(string id in new[]{"Cut","AutoOd","Ratio","Counters","Judge6","Combo","Card"})
                Toggle(id).Click += (s,e) =>
                {
                    if (active == 2 && !On("Ratio") || active == 3 && !On("Counters")) Choose(0);
                    Update();
                };
            foreach(string id in new[]{"X","Y","Font","Od"}) Box(id).TextChanged += (s,e) => { if (!sync) Update(); };
            Click("Back",() => close(false));
            Click("Cancel",() => close(false));
            Click("Apply",Apply);
            Click("Expand",Expand);
            Click("RulesTab",() => SwitchTab(true));
            Click("PositionTab",() => SwitchTab(false));
            SwitchTab(false);
            Click("Load",() => { if (data.Saved != null) { Options = data.Saved.Clone(); if (!Options.HasAnyOutput) Options.Enabled = true; SyncControls(); } });
            Click("Avoid",Avoid);
            Click("Default",() =>
            {
                var defaults = new OsuSimOptions();
                for (int i=0;i<5;i++) Set(i,Read(defaults,i));
                Choose(active);
            });
            stage.BeginEdit = i => { if (!Btn("Apply").IsEnabled) return false; SwitchTab(false); Choose(i); return true; };
            stage.Drag = (x,y) =>
            {
                var old = Read(Options,active);
                if (x == old[0] && y == old[1]) return;
                old[0]=x; old[1]=y;
                Set(active,old);
                sync=true;
                Box("X").Text=Num(x);
                Box("Y").Text=Num(y);
                sync=false;
                stage.InvalidateVisual();
            };
            stage.EndEdit = Update;
            SyncControls();
        }

        async Task ChangeMode()
        {
            if (sync || loading || Select("Keys").SelectedIndex < 0) return;
            loading = true;
            Select("Keys").IsEnabled = false;
            int next = data.Modes[Select("Keys").SelectedIndex];
            Update();
            string error = null;
            try { data = await Task.Run(() => PreviewData.Load(job,aspect,stock,next,data.GradeMode)); lastJudgeKey=null; }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            finally
            {
                sync = true;
                Select("Keys").SelectedIndex = Array.IndexOf(data.Modes,data.Keys);
                Select("Keys").IsEnabled = data.Modes.Length > 1;
                sync = false;
                loading = false;
                Update();
                if (error != null) Notice("切换失败   " + error, "Error");
            }
        }

        internal static double[] Read(OsuSimOptions o,int i)
        {
            switch(i)
            {
                case 0: return new[]{o.ScoreX,o.ScoreY,o.ScoreFontSize};
                case 1: return new[]{o.AccX,o.AccY,o.AccFontSize};
                case 2: return new[]{o.RatioX,o.RatioY,o.RatioFontSize};
                case 3: return new[]{o.JudgeCntX,o.JudgeCntY,o.JudgeCntFontSize};
                default:return new[]{o.HitBarX,o.HitBarY,o.HitBarScale};
            }
        }

        void Set(int i,double[] v)
        {
            switch(i)
            {
                case 0: Options.ScoreX=v[0]; Options.ScoreY=v[1]; Options.ScoreFontSize=v[2]; break;
                case 1: Options.AccX=v[0]; Options.AccY=v[1]; Options.AccFontSize=v[2]; break;
                case 2: Options.RatioX=v[0]; Options.RatioY=v[1]; Options.RatioFontSize=v[2]; break;
                case 3: Options.JudgeCntX=v[0]; Options.JudgeCntY=v[1]; Options.JudgeCntFontSize=v[2]; break;
                case 4: Options.HitBarX=v[0]; Options.HitBarY=v[1]; Options.HitBarScale=v[2]; break;
            }
        }

        void Avoid()
        {
            // Try the right and left columns. Move the complete stack, preserving text sizes.
            var defaults = new OsuSimOptions();
            double best = double.MaxValue, bx = 0, by = 0;
            foreach (double x in new[]{96.0,26.0})
            foreach (double offset in new[]{0,-12,-24})
            {
                double cost = Math.Abs(offset)*.02 + (x < 50 ? .2 : 0);
                foreach(var p in data.OriginalHud)
                    if (Math.Abs(p[0]*100-(x-10)) < 24 && p[1]*100 > 38+offset && p[1]*100 < 89+offset) cost += 10;
                if (cost < best) { best = cost; bx = x; by = offset; }
            }
            for(int i=0;i<4;i++)
                Set(i,new[]{bx,Read(defaults,i)[1]+by,Read(Options,i)[2]});
            Choose(active);
        }

        void SetCut(double n)
        {
            sync = true;
            Toggle("Cut").IsChecked = true;
            Box("Value").Text = Num(n);
            sync = false;
            Update();
        }

        void Choose(int i)
        {
            active = i;
            if (i == 2) Toggle("Ratio").IsChecked = true;
            if (i == 3) Toggle("Counters").IsChecked = true;
            if (i == 4) Toggle("HitBar").IsChecked = true;
            SyncPosition();
            Update();
        }

        void SyncPosition()
        {
            sync = true;
            Select("Widget").SelectedIndex = active;
            var pos = Read(Options,active);
            Box("X").Text = Num(pos[0]); Box("Y").Text = Num(pos[1]); Box("Font").Text = Num(pos[2]);
            Text("SizeLabel").Text = active == 4 ? "缩放 (%)" : "字号 (%)";
            Text("PosHint").Text = active == 4 ? "从左下角计算位置，判定条居中对齐（40–250% 缩放）。" : "从左下角计算位置，文字靠右对齐。";
            sync = false;
        }

        void SyncControls()
        {
            sync = true;
            Toggle("Sim").IsChecked = allowSim && Options.Enabled;
            Toggle("AutoOd").IsChecked = Options.UseOsuOd;
            Select("ScoreMode").SelectedIndex = (int)Options.ScoreMode;
            Toggle("Ratio").IsChecked = Options.ShowRatio;
            Toggle("Counters").IsChecked = Options.ShowJudgeCounts;
            Toggle("HitBar").IsChecked = Options.ShowHitBar;
            Toggle("Judge6").IsChecked = Options.ShowJudge6;
            int jpIdx = Array.FindIndex(OsuSim.JudgePresets, p => p.Id.Equals(OsuSim.NormalizeJudgePreset(Options.JudgePreset), StringComparison.OrdinalIgnoreCase));
            Select("JudgePreset").SelectedIndex = jpIdx >= 0 ? jpIdx : 0;
            Toggle("Combo").IsChecked = Options.ReplaceNativeCombo;
            Toggle("Card").IsChecked = Options.ShowResultCard;
            Box("Od").Text = Num(Options.Od);
            sync = false;
            Choose(!Options.Enabled && Options.ShowHitBar ? 4 : 0);
        }

        async void PickCustomJudgeSource(bool folder)
        {
            if (loading) return;
            var owner = Window.GetWindow(Root);
            string picked = null;
            if (folder)
            {
                picked = DesktopApp.Folder(owner, "选择 osu! 皮肤文件夹（提取 6 档判定图）");
            }
            else
            {
                var dlg = new OpenFileDialog
                {
                    Title = "选择 osu! 皮肤包导入 6 档判定图",
                    Filter = "osu! 皮肤|*.osk;*.zip;skin.ini|所有文件|*.*"
                };
                if (dlg.ShowDialog(owner) == true) picked = dlg.FileName;
            }
            if (string.IsNullOrWhiteSpace(picked)) return;
            var draft = Options.Clone();
            string err = null;
            loading = true;
            Get<StackPanel>("Controls").IsEnabled = false;
            Select("Keys").IsEnabled = false;
            Btn("Load").IsEnabled = false;
            Btn("Apply").IsEnabled = false;
            Notice("正在读取判定图…","Lilac");
            bool loaded = false;
            try { loaded = await Task.Run(() => draft.ImportJudge(picked,out err)); }
            catch (Exception ex) { err=ex.GetBaseException().Message; }
            finally
            {
                loading=false;
                Get<StackPanel>("Controls").IsEnabled = true;
                Select("Keys").IsEnabled = data.Modes.Length > 1;
                Btn("Load").IsEnabled = true;
            }
            if (!loaded) { Update(); Notice(err,"Error"); return; }
            Options = draft;
            lastJudgeKey = null;
            sync = true;
            Toggle("Judge6").IsChecked = true;
            sync = false;
            Options.ShowJudge6 = true;
            Update();
            Notice("已导入 osu! 判定图  " + Options.JudgeSourceLabel, "Mint");
        }

        static BitmapSource DecodePng(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var ms = new MemoryStream(bytes))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    if (bytes.Length >= 24)
                    {
                        OsuSim.ReadPngSize(bytes,out int w,out int h);
                        if (w > 512 || h > 512)
                        {
                            if (w >= h) bmp.DecodePixelWidth = 512;
                            else bmp.DecodePixelHeight = 512;
                        }
                    }
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { return null; }
        }

        void RefreshJudgePreview(bool active6)
        {
            Show("Judge6Box", active6);
            if (!active6) return;
            bool hasCustom = !string.IsNullOrWhiteSpace(Options.JudgeSourcePath);
            Show("JudgeSourceRow", hasCustom);
            if (hasCustom)
            {
                string label = Options.JudgeSourceLabel;
                Text("JudgeSourceText").Text = "已导入：" + label;
                Text("JudgeSourceText").ToolTip = Options.JudgeSourcePath;
            }
            string key = OsuSim.NormalizeJudgePreset(Options.JudgePreset) + "|" + Options.JudgeSourcePath;
            if (key == lastJudgeKey) return;
            lastJudgeKey = key;
            var grades = OsuSim.ResolveGrades(Options,data.SourceGrades,data.Keys,data.GradeMode);
            OsuSim.GradeSize(grades[0],Mui.Height*aspect,out data.GradeWidth,out data.GradeHeight);
            var grid = Get<UniformGrid>("JudgePreviewGrid");
            grid.Children.Clear();
            judgePreviewTop = null;
            for (int i = 0; i < 6; i++)
            {
                var bmp = DecodePng(grades[i].First.PngBytes);
                if (i == 0) judgePreviewTop = bmp;
                var cell = new StackPanel { Margin = new Thickness(2, 2, 2, 2), HorizontalAlignment = HorizontalAlignment.Center };
                var img = new Image
                {
                    Source = bmp,
                    Height = 20,
                    MaxWidth = 76,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var lbl = new TextBlock
                {
                    Text = OsuSim.JudgeCntLabels[i],
                    FontSize = 10,
                    Foreground = Color("Dim"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                cell.Children.Add(img);
                cell.Children.Add(lbl);
                grid.Children.Add(cell);
            }
        }

        void Notice(string message,string brush)
        {
            Text("Notice").Text = message;
            Text("Notice").Foreground = Color(brush);
        }

        void Update()
        {
            if (sync) return;
            bool sim = allowSim && On("Sim");
            bool bar = allowSim && On("HitBar");
            bool anyHud = sim || bar;
            if (allowSim) { Options.Enabled = sim; Options.ShowHitBar = bar; }
            if (!sim && bar && active != 4)
            {
                active = 4;
                SwitchTab(false);
                SyncPosition();
            }
            Show("Controls",anyHud);
            Show("TabBar",sim);
            if (!sim && bar) Show("Rules",false);
            Show("TipBox",!anyHud);
            Show("Load",allowSim && data.Saved != null);
            Show("Avoid",sim && data.OriginalHud.Count > 0);
            Text("TipTitle").Text = allowSim ? "在画面中拖动计分或判定条" : "当前目标不写入计分与判定条";
            Text("Tip").Text = !allowSim ? "计分显示与实时判定条仅支持 Malody V。返回队列更改目标格式后即可编辑。" :
                "可开启 osu! 计分显示，或单独勾选「实时判定条」（未开 osu! 计分时自动采用 Malody 原生 3 档判定区间）。" +
                (same ? "\n\n两个开关都关闭时，原皮肤已有的计分脚本保持不变。" : "");
            string problem = null;
            if (hasCut && UseCut)
            {
                if (BatchSettings.Number(Box("Value").Text,0,300,out double n))
                {
                    Cut = n; sync = true; slider.Value = n; sync = false;
                }
                else problem = "面尾缩短范围为 0 到 300 像素。";
            }
            Text("SourceCut").Text = "原面尾缩短  " + Num(data.DetectedCut) + " px";
            Text("StageHint").Text = anyHud ? (sim ? "拖动计分文字或判定条调整位置，虚线框表示当前组件。" : "当前为独立实时判定条（Malody 3 档判定区间），可直接拖动位置或调整缩放。") :
                "静态示意，仅显示音符首帧和部分按键，不执行脚本。";
            if (anyHud)
            {
                if (sim)
                {
                    Options.UseOsuOd = On("AutoOd");
                    int smIdx = Select("ScoreMode").SelectedIndex;
                    Options.ScoreMode = smIdx >= 0 && smIdx <= 2 ? (OsuScoreMode)smIdx : OsuScoreMode.ScoreV1;
                    Options.ShowRatio = On("Ratio"); Options.ShowJudgeCounts = On("Counters");
                    Options.ShowJudge6 = On("Judge6"); Options.ReplaceNativeCombo = On("Combo");
                    Options.ShowResultCard = On("Card");
                    if (BatchSettings.Number(Box("Od").Text,0,10,out double od)) Options.Od = od;
                    else problem = "OD 应为 0 到 10 的数值。";
                }
                double minSz = active == 4 ? 40 : 1, maxSz = active == 4 ? 250 : active == 3 ? 12 : 18;
                if (!BatchSettings.Number(Box("X").Text,0,100,out double x) || !BatchSettings.Number(Box("Y").Text,0,100,out double y))
                    problem = "X 和 Y 应在 0 到 100 之间。";
                else if (!BatchSettings.Number(Box("Font").Text,minSz,maxSz,out double size))
                    problem = active == 4 ? "判定条缩放应在 40 到 250 之间。" : "字号应在 1 到 " + maxSz + " 之间。";
                else Set(active,new[]{x,y,size});
            }
            var visibleSim = anyHud ? Options : same && job?.Format == SkinFormat.MalodyV ? data.Saved : null;
            RefreshJudgePreview(sim && Options.ShowJudge6);
            stage.Show(data,visibleSim,hasCut && UseCut ? (double?)Cut : null,anyHud ? active : -1, sim && Options.ShowJudge6 ? judgePreviewTop : null);
            Btn("Apply").IsEnabled = problem == null && !loading;
            Select("Widget").IsEnabled = sim && (problem == null || !Visible("Positions"));
            if (loading) Notice("正在读取键数…","Lilac");
            else if (problem != null) Notice(problem,"Error");
            else if (sim && Options.ShowJudgeCounts && Options.JudgeCntY < 1+Math.Max(2.2,Options.JudgeCntFontSize*1.38)*6)
                Notice("判定统计可能超出下边界，请上移或减小字号。","Warn");
            else Notice("键数仅用于预览。应用后，设置对队列内所有兼容项目生效。","Dim");
        }

        public void Apply()
        {
            Update();
            if (Btn("Apply").IsEnabled) close(true);
        }
    }
}
