using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace KeySkin
{
    internal sealed partial class Studio : Screen
    {
        enum Mode { Idle, Reading, Writing }
        enum Page { Workspace, Log, Help }
        enum RightTab { Convert = 0, Sim = 1, Layout = 2 }

        readonly ObservableCollection<Job> jobs = new ObservableCollection<Job>();
        readonly ListBox list;
        readonly TextBox output, log;
        readonly ComboBox aspect, judge, thickness;
        readonly Stage stage;
        readonly Slider cutSlider;
        readonly DispatcherTimer previewDebounce;

        ConvertTarget selectedTarget = ConvertTarget.MalodyV;

        OsuSimOptions simulation = new OsuSimOptions();
        PreviewData previewData, cachedPreview;
        Job previewOwner, defaultOutputJob;
        readonly System.Threading.SemaphoreSlim previewGate = new System.Threading.SemaphoreSlim(1, 1);
        int judgeRequest;
        bool HasCurrentPreview => previewData != null && previewOwner == FocusJob && !previewLoading;
        bool PreviewV => FocusJob == null ? HasVRoute() : FocusJob.Route?.Error == null && FocusJob.Route?.HasSim == true;
        bool PreviewCut => FocusJob == null ? routes != null && routes.Any(r => r.HasCut)
            : FocusJob.Route?.Error == null && FocusJob.Route?.HasCut == true;
        Task previewTask = Task.CompletedTask;
        int previewToken, previewPickKey;
        string previewKeyLoaded, lastJudgeKey;
        BitmapSource judgePreviewTop;
        bool previewLoading, expanded;

        Mode mode;
        Page page, beforeHelp = Page.Workspace;
        RightTab rightTab = RightTab.Convert;
        int activeWidget;
        bool internalChange, manualPath, stopRequested, closeRequested, finished, importingJudge;
        string validation;
        Route[] routes;
        int logLength;
        readonly Dictionary<ConvertTarget, Route[]> routeCache = new Dictionary<ConvertTarget, Route[]>();

        Route Resolve(SkinFormat format)
        {
            var targetId = Target;
            if (!routeCache.TryGetValue(targetId, out var choices))
            {
                choices = Enum.GetValues(typeof(SkinFormat)).Cast<SkinFormat>().Select(f => new Route(f, targetId)).ToArray();
                routeCache.Add(targetId, choices);
            }
            return choices[(int)format];
        }

        bool Busy => mode != Mode.Idle;
        public bool IsBusy => Busy || importingJudge;
        public bool HasJobs => jobs.Count!=0;
        public bool IsConverting => mode == Mode.Writing;
        public Task WaitPreviewAsync()
        {
            if (previewDebounce.IsEnabled) SchedulePreview(true);
            return previewTask;
        }
        Job FocusJob => list.SelectedItem as Job ?? jobs.FirstOrDefault();
        public ConvertTarget Target => selectedTarget;
        Window Owner => Window.GetWindow(Root);

        bool IsAnyDropDownOpen =>
            aspect.IsDropDownOpen || judge.IsDropDownOpen || thickness.IsDropDownOpen ||
            Select("HandsPreview").IsDropDownOpen || Select("Keys").IsDropDownOpen || Select("Widget").IsDropDownOpen ||
            Select("ScoreMode").IsDropDownOpen || Select("JudgePreset").IsDropDownOpen;

        public Studio() : base("Studio.xaml")
        {
            Text("BuildVersion").Text=UpdateClient.Current.ToString(3);
            list = Get<ListBox>("Jobs");
            list.ItemsSource = jobs;
            output = Box("Output");
            log = Box("Log");
            aspect = Select("Aspect");
            judge = Select("Judge");
            thickness = Select("Thickness");
            cutSlider = Get<Slider>("CutSlider");

            stage = new Stage(16d / 9);
            Get<Grid>("StageHost").Children.Add(stage);

            previewDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            previewDebounce.Tick += (s, e) => SchedulePreview(true);

            Select("HandsPreview").ItemsSource=new[]{"跟随设计比例","4:3","3:2","16:10","16:9","21:9"};
            aspect.ItemsSource = new[] { "16:9", "16:10", "4:3", "3:2", "21:9", "5:4", "9:16" };
            judge.ItemsSource = new[] { "自动 · 优先原图", "通用 · osu! 默认", "隐藏彩 300", "通用并隐藏彩 300" };
            thickness.ItemsSource = new[] { "自动", "0", "25", "50", "75", "100" };
            Select("ScoreMode").ItemsSource = new[] { "Score v1 (stable)", "Score v2 (stable)", "osu!lazer" };
            Select("JudgePreset").ItemsSource = OsuSim.JudgePresets.Select(p => p.Name).ToArray();
            Select("Widget").ItemsSource = new[]
            {
                "分数  ·  Score",
                "准度  ·  Accuracy",
                "彩黄比  ·  MA",
                "判定统计  ·  Judgements",
                "实时判定条  ·  Hit Bar"
            };

            foreach (int n in new[] { 0, 40, 60, 80, 110 })
            {
                var btn = new Button
                {
                    Content = n.ToString(),
                    Padding = new Thickness(6, 0, 6, 0),
                    Margin = new Thickness(3, 0, 0, 0),
                    MinHeight = 26,
                    FontSize = 11.5
                };
                btn.Click += (s, e) => SetCutPreset(n);
                Get<UniformGrid>("CutPresets").Children.Add(btn);
            }

            WireEvents();
            ResetSettings();
            SwitchRightTab(RightTab.Convert);

            Root.Focusable = true;
            Root.Loaded += (s, e) => Root.Focus();
        }

        void WireEvents()
        {
            WireTracks();
            // 顶栏视图切换
            Get<RadioButton>("WorkspaceTab").Checked += (s, e) => { if (!internalChange) Navigate(Page.Workspace); };
            Get<RadioButton>("LogTab").Checked += (s, e) => { if (!internalChange) Navigate(Page.Log); };
            Click("HelpButton", ToggleHelp);
            Click("GuideBack", ToggleHelp);
            Click("ShowSkinGuide", () => SkinGuide.Show(Owner));

            // 右栏三标签切换
            Click("TabConvert", () => SwitchRightTab(RightTab.Convert));
            Click("TabSim", () => SwitchRightTab(RightTab.Sim));
            Click("TabLayout", () => SwitchRightTab(RightTab.Layout));
            Click("GoSimTab", () => SwitchRightTab(RightTab.Sim));
            Click("GoLayoutTab", () => SwitchRightTab(RightTab.Layout));
            Click("GoHitBarLayout", () => { ChooseWidget(4, switchTab: true); });

            // 一键切换为支持 V 附加功能的路线
            Click("SwitchToVRoute", SwitchToVCompatibleTarget);
            Click("SwitchToVRoute2", SwitchToVCompatibleTarget);
            Click("SwitchToVRoute3", SwitchToVCompatibleTarget);
            Click("QuickEnableSim", () => SetHudFlags(true, simulation.ShowHitBar, fromSimToggle: true));
            Click("QuickEnableHitBar", () => SetHudFlags(false, true, fromSimToggle: false));

            // 输出目标四宫格卡片
            Click("TargetV", () => SelectTarget(ConvertTarget.MalodyV));
            Click("Target4x", () => SelectTarget(ConvertTarget.Malody4));
            Click("TargetOsu", () => SelectTarget(ConvertTarget.OsuMania));
            Click("TargetBoth", () => SelectTarget(ConvertTarget.Auto));

            // 转换基础设置
            judge.SelectionChanged += (s, e) =>
            {
                if (internalChange) return;
                lastJudgeKey = null;
                Changed();
                SchedulePreview(immediate: true);
            };
            aspect.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((s, e) =>
            {
                if (internalChange) return;
                Changed();
                if (Program.TryAspect(aspect.Text, out double ratio))
                {
                    stage.SetAspect(ratio);
                    Text("AspectBadge").Text = aspect.Text.Trim();
                    SchedulePreview(immediate: false);
                }
            }));
            thickness.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((s, e) => Changed()));
            Toggle("Native").Click += (s, e) => Changed();
            Box("Stock").TextChanged += (s, e) =>
            {
                if (internalChange) return;
                Changed();
                if (FocusJob?.Format == SkinFormat.Malody4) SchedulePreview(immediate: false);
            };
            Click("StockPick", () =>
            {
                var dialog = new OpenFileDialog { Title = "选择 4.x 原版素材库", Filter = "Malody 4.x 资源库|skin.dll|所有文件|*.*" };
                if (dialog.ShowDialog(Owner) == true) Box("Stock").Text = dialog.FileName;
            });
            Click("More", () =>
            {
                bool more = !Visible("Advanced");
                Show("Advanced", more);
                Btn("More").Content = more ? "收起高级设置" : "高级设置";
                if (more) Get<ScrollViewer>("OptionsScroll").ScrollToEnd();
            });
            Click("ResetAll", ResetSettings);

            // 面尾缩短（集成在画布底栏）
            Toggle("Shade").Click += (s,e)=>Changed();
            foreach(var name in shadeControls)
                Get<Slider>("Shade"+name).ValueChanged+=(s,e)=>Changed();
            Click("ResetShade",()=>{internalChange=true;ResetShade();internalChange=false;Changed();});
            Toggle("Hands").Click += (s,e)=>Changed();
            Toggle("AutoHud").Click += (s,e)=>{
                simulation.AutoLayout=On("AutoHud");
                SyncPositionBoxes();
                Changed();
            };
            Select("HandsPreview").SelectionChanged += (s,e)=>{ if(!internalChange) RenderStage(); };
            var handsSlider=Get<Slider>("HandsSlider");
            handsSlider.ValueChanged += (s,e)=>{
                if(internalChange) return;
                internalChange=true;
                Box("HandsValue").Text=Num(handsSlider.Value);
                internalChange=false;
                Changed();
            };
            Box("HandsValue").TextChanged += (s,e)=>{
                if(internalChange) return;
                if(int.TryParse(Box("HandsValue").Text,out int p) && p>=SmallHands.MinimumPercent && p<=100)
                {
                    internalChange=true; handsSlider.Value=p; internalChange=false;
                }
                Changed();
            };
            Toggle("Cut").Click += (s, e) => Changed();
            cutSlider.ValueChanged += (s, e) => { if (!internalChange) SetCutPreset(cutSlider.Value); };
            Box("CutValue").TextChanged += (s, e) =>
            {
                if (internalChange) return;
                if (!On("Cut"))
                {
                    internalChange = true;
                    Toggle("Cut").IsChecked = true;
                    internalChange = false;
                }
                if (BatchSettings.Number(Box("CutValue").Text, 0, 300, out double val))
                {
                    internalChange = true;
                    cutSlider.Value = val;
                    internalChange = false;
                }
                Changed();
            };

            // 预览顶栏控制
            Select("Keys").SelectionChanged += (s, e) =>
            {
                if (internalChange || Select("Keys").SelectedIndex < 0) return;
                var modes = previewData?.Modes ?? FocusJob?.Keys;
                if (modes == null || Select("Keys").SelectedIndex >= modes.Length) return;
                previewPickKey = modes[Select("Keys").SelectedIndex];
                SchedulePreview(immediate: true);
            };
            Click("Expand", ToggleExpand);
            Click("LoadSaved", ApplySavedFromPreview);
            Click("LoadSavedSim", ApplySavedFromPreview);

            // 计分与六档判定设置
            Toggle("Sim").Click += (s, e) => SetHudFlags(On("Sim"), simulation.ShowHitBar, fromSimToggle: true);
            Toggle("Sim2").Click += (s, e) => SetHudFlags(On("Sim2"), simulation.ShowHitBar, fromSimToggle: true);
            Toggle("HitBar").Click += (s, e) => SetHudFlags(simulation.Enabled, On("HitBar"), fromSimToggle: false);
            Toggle("HitBar2").Click += (s, e) => SetHudFlags(simulation.Enabled, On("HitBar2"), fromSimToggle: false);

            Select("ScoreMode").SelectionChanged += (s, e) =>
            {
                if (internalChange) return;
                int idx = Select("ScoreMode").SelectedIndex;
                simulation.ScoreMode = idx >= 0 && idx <= 2 ? (OsuScoreMode)idx : OsuScoreMode.ScoreV1;
                Changed();
            };
            Box("Od").TextChanged += (s, e) =>
            {
                if (internalChange) return;
                if (BatchSettings.Number(Box("Od").Text, 0, 10, out double od)) simulation.Od = od;
                Changed();
            };
            foreach (string id in new[] { "AutoOd", "Ratio", "Counters", "Judge6", "NativeJudge", "Combo", "Card" })
            {
                Toggle(id).Click += (s, e) =>
                {
                    if (internalChange) return;
                    simulation.UseOsuOd = On("AutoOd");
                    simulation.ShowRatio = On("Ratio");
                    simulation.ShowJudgeCounts = On("Counters");
                    if(id=="Judge6" && On(id))Toggle("NativeJudge").IsChecked=false;
                    if(id=="NativeJudge" && On(id))Toggle("Judge6").IsChecked=false;
                    simulation.ShowMalodyJudge=On("NativeJudge");
                    simulation.ShowJudge6 = On("Judge6");
                    if (!simulation.ShowJudge6) CancelJudgeImport();
                    simulation.ReplaceNativeCombo = On("Combo");
                    simulation.ShowResultCard = On("Card");
                    if ((activeWidget == 2 && !simulation.ShowRatio) || (activeWidget == 3 && !simulation.ShowJudgeCounts))
                        ChooseWidget(0, switchTab: false);
                    else
                        Changed();
                };
            }
            Select("JudgePreset").SelectionChanged += (s, e) =>
            {
                if (internalChange) return;
                int pi = Select("JudgePreset").SelectedIndex;
                simulation.JudgePreset = (pi >= 0 && pi < OsuSim.JudgePresets.Length) ? OsuSim.JudgePresets[pi].Id : "default";
                CancelJudgeImport();
                simulation.ClearJudge();
                lastJudgeKey = null;
                Changed();
            };
            Click("ImportJudgeOsk", () => PickCustomJudgeSource(folder: false));
            Click("ImportJudgeDir", () => PickCustomJudgeSource(folder: true));
            Click("ClearJudgeSource", () =>
            {
                CancelJudgeImport();
                simulation.ClearJudge();
                lastJudgeKey = null;
                Changed();
            });

            // 布局位置微调
            Select("Widget").SelectionChanged += (s, e) =>
            {
                if (internalChange || Select("Widget").SelectedIndex < 0) return;
                ChooseWidget(Select("Widget").SelectedIndex, switchTab: false);
            };
            foreach (string id in new[] { "PosX", "PosY", "PosSize" })
            {
                Box(id).TextChanged += (s, e) =>
                {
                    if (internalChange) return;
                    ApplyPositionBoxes();
                    Changed();
                };
            }
            Click("ResetLayout", () =>
            {
                simulation.Pinned=0;
                var defaults = new OsuSimOptions();
                for (int i = 0; i < 5; i++) Stage.WriteWidget(simulation, i, Stage.ReadWidget(defaults, i));
                SyncPositionBoxes();
                Changed();
            });
            Click("CenterTrack", () =>
            {
                if (Busy || !HasCurrentPreview || !PreviewV) return;
                var cur = Stage.ReadWidget(EffectiveHud(), activeWidget);
                cur[0] = stage.CenterWidgetOnTrackX(activeWidget);
                simulation.Pinned |= 1<<activeWidget;
                Stage.WriteWidget(simulation, activeWidget, cur);
                SyncPositionBoxes();
                Changed();
            });
            Click("Avoid", AvoidOriginalHud);

            // 画布直接拖拽 HUD（所见即所得，无需再点应用！）
            stage.BeginEdit = idx =>
            {
                if (Busy || !HasCurrentPreview || !PreviewV || !simulation.HasAnyOutput) return false;
                ChooseWidget(idx, switchTab: true);
                return true;
            };
            stage.Drag = (x, y) =>
            {
                var cur = Stage.ReadWidget(EffectiveHud(), activeWidget);
                if (x == cur[0] && y == cur[1]) return;
                cur[0] = x; cur[1] = y;
                simulation.Pinned |= 1<<activeWidget;
                Stage.WriteWidget(simulation, activeWidget, cur);
                internalChange = true;
                Box("PosX").Text = Num(x);
                Box("PosY").Text = Num(y);
                internalChange = false;
                stage.DragWidget(activeWidget,cur);
            };
            stage.EndEdit = () => Changed();

            // 队列与导入操作
            Click("FromGame",FromLibrary);
            Click("AddFiles", PickFiles);
            Click("AddFolder", PickFolder);
            list.SelectionChanged += (s, e) =>
            {
                if (internalChange) return;
                SelectionChanged();
            };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if (e.OriginalSource is Button b && b.DataContext is Job item) Remove(new[] { item });
            }));
            Click("Remove", RemoveSelected);
            Click("Clear", () => Remove(jobs.ToArray()));

            // 输出目录与转换执行
            output.TextChanged += (s, e) =>
            {
                if (internalChange) return;
                manualPath = !string.IsNullOrWhiteSpace(output.Text);
                Changed();
            };
            output.LostKeyboardFocus += (s, e) => { if (!manualPath && !Busy) Refresh(path: true); };
            Click("AutoFolder", () => { manualPath = false; Changed(path: true); });
            Click("Browse", () =>
            {
                string folder = DesktopApp.Folder(Owner, "选择输出目录", FolderPath() ?? "");
                if (folder != null) { manualPath = true; output.Text = folder; Refresh(); }
            });
            Click("OpenOutput", () =>
            {
                try
                {
                    var path = FolderPath();
                    if (!Directory.Exists(path)) throw new IOException("当前输出目录尚未创建。");
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                catch (Exception ex) { Status(ex.Message, "Error"); }
            });
            Click("Run", async () => { if (IsConverting) Stop(false); else await Run(false); });
            Click("Retry", async () => await Run(true));

            // 日志操作
            Click("CopyLog", () =>
            {
                try { Clipboard.SetText(log.Text); Status("运行记录已复制。"); }
                catch (Exception ex) { Status(ex.Message, "Error"); }
            });
            Click("ClearLog", () => { log.Clear(); logLength = 0; Show("LogDot", false); });

            // 全窗口拖放（任何非写入/非帮助状态都可直接拖皮肤进来并立即预览）
            Root.AllowDrop = true;
            Root.PreviewDragOver += (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                bool allowed = !Busy && page != Page.Help;
                e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
                Show("Dropping", allowed && page == Page.Workspace);
                e.Handled = true;
            };
            Root.PreviewDragLeave += (s, e) => Show("Dropping", false);
            Root.PreviewDrop += async (s, e) =>
            {
                Show("Dropping", false);
                if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                {
                    e.Handled = true;
                    if (!Busy && page != Page.Help)
                    {
                        if (page != Page.Workspace) Navigate(Page.Workspace);
                        await Add(paths);
                    }
                }
            };

            // 快捷键与自适应窗口尺寸
            Root.PreviewKeyDown += Shortcut;
            Root.SizeChanged += (s, e) => UpdateResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
        }

        void UpdateResponsiveLayout(double width, double height)
        {
            bool compactH = height < 620;
            bool compactW = width < 980;
            ((RowDefinition)Root.FindName("TopRow")).Height = new GridLength(compactH ? 44 : 52);
            Get<Grid>("Workspace").Margin = (compactH || compactW) ? new Thickness(10, 8, 10, 10) : new Thickness(16, 12, 16, 14);
            Get<Border>("Export").Padding = compactH ? new Thickness(12, 8, 12, 8) : new Thickness(14, 10, 14, 10);
            Get<Border>("Export").Margin = new Thickness(0, compactH ? 8 : 11, 0, 0);
            Get<Border>("StageCard").Padding = compactH ? new Thickness(10, 7, 10, 7) : new Thickness(12, 10, 12, 10);
            Show("StageHint", !expanded && height >= 575);
            if (!expanded)
            {
                ((ColumnDefinition)Root.FindName("ColQueue")).Width = new GridLength(compactW ? 202 : 234);
                ((ColumnDefinition)Root.FindName("GapLeft")).Width = new GridLength(compactW ? 8 : 12);
                ((ColumnDefinition)Root.FindName("GapRight")).Width = new GridLength(compactW ? 8 : 12);
                ((ColumnDefinition)Root.FindName("ColSettings")).Width = new GridLength(compactW ? 286 : 316);
            }
        }

        async void Shortcut(object sender, KeyEventArgs e)
        {
            if (e.IsRepeat || e.Handled) return;
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (e.Key == Key.F1) { ToggleHelp(); e.Handled = true; return; }
            if (e.Key == Key.Escape)
            {
                if (IsAnyDropDownOpen) return;
                if (page == Page.Help) { ToggleHelp(); e.Handled = true; return; }
                if (expanded) { ToggleExpand(); e.Handled = true; return; }
                if (page == Page.Log) { Navigate(Page.Workspace); e.Handled = true; return; }
                return;
            }
            if (page != Page.Workspace || Busy) return;
            if (ctrl && e.Key == Key.O)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) PickFolder(); else PickFiles();
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.Enter)
            {
                e.Handled = true;
                await Run(false);
            }
            else if (list.IsKeyboardFocusWithin && e.Key == Key.Delete)
            {
                RemoveSelected();
                e.Handled = true;
            }
        }

        void ToggleHelp()
        {
            if (page != Page.Help && !Busy)
            {
                if (Box("Manual").Text.Length == 0)
                    using (var reader = new StreamReader(DesktopApp.Resource("Manual.txt"))) Box("Manual").Text = reader.ReadToEnd();
                beforeHelp = page;
                Navigate(Page.Help);
            }
            else if (page == Page.Help)
            {
                Navigate(beforeHelp);
            }
        }

        void Navigate(Page where)
        {
            page = where;
            Show("Workspace", where == Page.Workspace);
            Show("LogPage", where == Page.Log);
            Show("Guide", where == Page.Help);
            Btn("HelpButton").Content = where == Page.Help ? "关闭说明" : "使用说明";
            internalChange = true;
            Get<RadioButton>("WorkspaceTab").IsChecked = where == Page.Workspace;
            Get<RadioButton>("LogTab").IsChecked = where == Page.Log;
            internalChange = false;
            if (where == Page.Log)
            {
                Show("LogDot", false);
                log.ScrollToEnd();
            }
            Root.Focus();
        }

        void SwitchRightTab(RightTab next)
        {
            rightTab = next;
            RenderStage();
            Show("PanelConvert", next == RightTab.Convert);
            Show("PanelSim", next == RightTab.Sim);
            Show("PanelLayout", next == RightTab.Layout);
            StyleTab("TabConvert", next == RightTab.Convert);
            StyleTab("TabSim", next == RightTab.Sim);
            StyleTab("TabLayout", next == RightTab.Layout);
            Get<ScrollViewer>("OptionsScroll").ScrollToHome();
        }

        void StyleTab(string id, bool active)
        {
            var b = Btn(id);
            b.Foreground = Color(active ? "Mint" : "Dim");
            b.Background = Color(active ? "Soft" : "Inset");
            b.FontWeight = active ? FontWeights.DemiBold : FontWeights.Normal;
        }

        public void ToggleExpand()
        {
            expanded = !expanded;
            Show("QueueCard", !expanded);
            Show("SettingsCard", !expanded);
            Show("Export", !expanded);
            Show("CutBar", !expanded);
            if (expanded)
            {
                ((ColumnDefinition)Root.FindName("ColQueue")).Width = new GridLength(0);
                ((ColumnDefinition)Root.FindName("GapLeft")).Width = new GridLength(0);
                ((ColumnDefinition)Root.FindName("GapRight")).Width = new GridLength(0);
                ((ColumnDefinition)Root.FindName("ColSettings")).Width = new GridLength(0);
            }
            else
            {
                UpdateResponsiveLayout(Root.ActualWidth > 0 ? Root.ActualWidth : 1220, Root.ActualHeight > 0 ? Root.ActualHeight : 776);
            }
            Btn("Expand").Content = expanded ? "还原" : "放大";
        }

        bool HasVRoute() => routes != null && routes.Any(r => r.HasSim);

        public void SelectTarget(ConvertTarget next)
        {
            if (next == ConvertTarget.LnCutOnly)
                next = jobs.Any(j => j.Format == SkinFormat.OsuMania) && !jobs.Any(j => j.Format == SkinFormat.MalodyV)
                    ? ConvertTarget.OsuMania : ConvertTarget.MalodyV;
            else if (next == ConvertTarget.MalodyBoth)
                next = ConvertTarget.Auto;
            if (selectedTarget == next && !internalChange) return;
            selectedTarget = next;
            StyleTargetCards();
            Changed(path: true);
        }

        void StyleTargetCards()
        {
            void SetCard(string btnId, string titleId, bool active)
            {
                var b = Btn(btnId);
                b.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(active ? "#172E32" : "#121622"));
                b.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(active ? "#42B5A2" : "#293145"));
                Text(titleId).Foreground = Color(active ? "Mint" : "Ink");
            }
            SetCard("TargetV", "TargetVTitle", selectedTarget == ConvertTarget.MalodyV);
            SetCard("Target4x", "Target4xTitle", selectedTarget == ConvertTarget.Malody4);
            SetCard("TargetOsu", "TargetOsuTitle", selectedTarget == ConvertTarget.OsuMania);
            SetCard("TargetBoth", "TargetBothTitle", selectedTarget == ConvertTarget.Auto);
        }

        static string TargetDisplayName(ConvertTarget t)
        {
            switch (t)
            {
                case ConvertTarget.MalodyV: return "Malody V (.msp)";
                case ConvertTarget.Malody4: return "Malody 4.x (.msz)";
                case ConvertTarget.OsuMania: return "osu!mania (.osk)";
                default: return "4.x + V (双版本 / 自动互转)";
            }
        }

        void SwitchToVCompatibleTarget()
        {
            if (Busy) return;
            SelectTarget(ConvertTarget.MalodyV);
        }

        void SetHudFlags(bool sim, bool bar, bool fromSimToggle)
        {
            if (internalChange || Busy) return;
            if (fromSimToggle && sim && !bar) bar = true;
            if (!sim) CancelJudgeImport();
            simulation.Enabled = sim;
            simulation.ShowHitBar = bar;
            SyncSimControls();
            if (!sim && bar) ChooseWidget(4, switchTab: false);
            else if (activeWidget == 4 && !bar) ChooseWidget(0, switchTab: false);
            else Changed();
        }

        void SetCutPreset(double n)
        {
            internalChange = true;
            Toggle("Cut").IsChecked = true;
            cutSlider.Value = Math.Max(0, Math.Min(300, n));
            Box("CutValue").Text = Num(n);
            internalChange = false;
            Changed();
        }

        void ChooseWidget(int idx, bool switchTab)
        {
            activeWidget = Math.Max(0, Math.Min(4, idx));
            if (activeWidget == 2 && simulation.Enabled && !simulation.ShowRatio) simulation.ShowRatio = true;
            if (activeWidget == 3 && simulation.Enabled && !simulation.ShowJudgeCounts) simulation.ShowJudgeCounts = true;
            if (activeWidget == 4 && !simulation.ShowHitBar) simulation.ShowHitBar = true;
            SyncSimControls();
            SyncPositionBoxes();
            if (switchTab) SwitchRightTab(RightTab.Layout);
            Changed();
        }

        void SyncSimControls()
        {
            internalChange = true;
            Toggle("AutoHud").IsChecked=simulation.AutoLayout;
            Toggle("Sim").IsChecked = simulation.Enabled;
            Toggle("Sim2").IsChecked = simulation.Enabled;
            Toggle("HitBar").IsChecked = simulation.ShowHitBar;
            Toggle("HitBar2").IsChecked = simulation.ShowHitBar;
            Select("ScoreMode").SelectedIndex = (int)simulation.ScoreMode;
            Box("Od").Text = Num(simulation.Od);
            Toggle("AutoOd").IsChecked = simulation.UseOsuOd;
            Toggle("Ratio").IsChecked = simulation.ShowRatio;
            Toggle("Counters").IsChecked = simulation.ShowJudgeCounts;
            Toggle("Judge6").IsChecked = simulation.ShowJudge6;
            Toggle("NativeJudge").IsChecked = simulation.ShowMalodyJudge && !simulation.ShowJudge6;
            Toggle("Combo").IsChecked = simulation.ReplaceNativeCombo;
            Toggle("Card").IsChecked = simulation.ShowResultCard;
            int jpIdx = Array.FindIndex(OsuSim.JudgePresets, p => p.Id.Equals(OsuSim.NormalizeJudgePreset(simulation.JudgePreset), StringComparison.OrdinalIgnoreCase));
            Select("JudgePreset").SelectedIndex = jpIdx >= 0 ? jpIdx : 0;
            internalChange = false;
        }

        void SyncPositionBoxes()
        {
            internalChange = true;
            Select("Widget").SelectedIndex = activeWidget;
            var pos = Stage.ReadWidget(EffectiveHud(), activeWidget);
            Box("PosX").Text = Num(pos[0]);
            Box("PosY").Text = Num(pos[1]);
            Box("PosSize").Text = Num(pos[2]);
            Text("SizeLabel").Text = activeWidget == 4 ? "缩放 (%)" : "字号 (%)";
            Text("PosHint").Text = activeWidget == 4
                ? "从左下角计算位置，判定条居中对齐（40–250% 缩放）。"
                : "从左下角计算位置，文字靠右对齐。";
            internalChange = false;
        }

        void ApplyPositionBoxes()
        {
            double minSz = activeWidget == 4 ? 40 : 1;
            double maxSz = activeWidget == 4 ? 250 : activeWidget == 3 ? 12 : 18;
            if (BatchSettings.Number(Box("PosX").Text, 0, 100, out double x) &&
                BatchSettings.Number(Box("PosY").Text, 0, 100, out double y) &&
                BatchSettings.Number(Box("PosSize").Text, minSz, maxSz, out double sz))
            {
                simulation.Pinned |= 1<<activeWidget;
                Stage.WriteWidget(simulation, activeWidget, new[] { x, y, sz });
            }
        }

        OsuSimOptions EffectiveHud()
        {
            if(!simulation.AutoLayout || !simulation.HasAnyOutput || !HasCurrentPreview || !PreviewV)
                return simulation;
            if(!Program.TryAspect(aspect.Text,out double ratio)) ratio=16d/9;
            return (previewData.Hud ?? HudLayout.FromPreview(previewData,ratio)).Fit(simulation,TrackValues()??previewData.SavedTrack);
        }

        void AvoidOriginalHud()
        {
            if (Busy || !HasCurrentPreview || !PreviewV) return;
            var defaults=new OsuSimOptions();
            for(int i=0;i<5;i++)
            {
                var v=Stage.ReadWidget(defaults,i);
                v[2]=Stage.ReadWidget(simulation,i)[2];
                Stage.WriteWidget(simulation,i,v);
            }
            simulation.Pinned=0;
            Toggle("AutoHud").IsChecked=simulation.AutoLayout=true;
            SyncPositionBoxes();
            Changed();
        }

        void ApplySavedFromPreview()
        {
            if (Busy || !HasCurrentPreview || !PreviewV || previewData.Saved == null) return;
            CancelJudgeImport();
            simulation = previewData.Saved.Clone();
            simulation.Pinned=31;
            if (!simulation.HasAnyOutput) simulation.Enabled = true;
            lastJudgeKey = null;
            activeWidget = !simulation.Enabled && simulation.ShowHitBar ? 4 : 0;
            SyncSimControls();
            SyncPositionBoxes();
            Changed();
            Status("已读取当前皮肤的计分布局与参数。", "Mint");
        }

        static readonly string[] shadeControls={"Height","Width","Fade","Opacity","X","Y"};
        void ResetShade()
        {
            int[] defaults={30,60,25,100,50,0};
            for(int i=0;i<shadeControls.Length;i++) Get<Slider>("Shade"+shadeControls[i]).Value=defaults[i];
        }
        TopCover CurrentShade()
        {
            if(Target==ConvertTarget.OsuMania || !On("Shade")) return null;
            int V(string id)=>(int)Get<Slider>("Shade"+id).Value;
            return new TopCover(V("Height"),V("Width"),V("Fade"),V("Opacity"),V("X"),V("Y"));
        }

        void ResetSettings()
        {
            CancelJudgeImport();
            internalChange = true;
            selectedTarget = ConvertTarget.MalodyV;
            StyleTargetCards();
            judge.SelectedIndex = 0;
            aspect.Text = "16:9";
            Text("AspectBadge").Text = "16:9";
            stage.SetAspect(16d / 9);
            thickness.Text = "自动";
            Box("Stock").Text = Program.AdjacentStock() ?? "";
            simulation = new OsuSimOptions();
            activeWidget = 0;
            lastJudgeKey = null;
            Toggle("Cut").IsChecked = Toggle("Native").IsChecked = false;
            Toggle("Tracks").IsChecked=false;
            SetTrack(50,40);
            Toggle("Shade").IsChecked=false;
            ResetShade();
            Toggle("Hands").IsChecked=false;
            Get<Slider>("HandsSlider").Value=SmallHands.DefaultPercent;
            Box("HandsValue").Text=SmallHands.DefaultPercent.ToString();
            Select("HandsPreview").SelectedIndex=0;
            cutSlider.Value = 60;
            Box("CutValue").Text = "60";
            internalChange = false;
            SyncSimControls();
            SyncPositionBoxes();
            Changed(path: true);
            SchedulePreview(immediate: true);
        }

        void Changed(bool path = false)
        {
            if (internalChange || Busy) return;
            if (finished)
            {
                foreach (var job in jobs) job.Reset();
                finished = false;
            }
            Refresh(path);
        }

        void Status(string message, string color = "Mint")
        {
            Text("Status").Text = message;
            Text("Status").ToolTip = message;
            Text("Status").Foreground = Color(color == "Mint" ? "Dim" : color);
            Get<System.Windows.Shapes.Ellipse>("Dot").Fill = Color(color);
        }

        void Append(string text, bool warnDot = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (logLength > 450000)
            {
                string prior = log.Text;
                log.Text = "… 较早的记录已折叠 …\n" + prior.Substring(Math.Max(0, prior.Length - 260000));
                logLength = log.Text.Length;
            }
            log.AppendText(text + Environment.NewLine);
            logLength += text.Length + Environment.NewLine.Length;
            if (page == Page.Log) log.ScrollToEnd();
            else if (warnDot) Show("LogDot", true);
        }

        async void PickFiles()
        {
            if (Busy) return;
            var dialog = new OpenFileDialog
            {
                Multiselect = true,
                Title = "添加 Key 皮肤",
                Filter = "皮肤包与入口|*.msz;*.msp;*.osk;*.zip;*.7z;info.asm;skin.ini|Malody 4.x|*.msz|Malody V|*.msp;info.asm|osu!mania|*.osk;skin.ini|压缩包|*.zip;*.7z"
            };
            if (dialog.ShowDialog(Owner) == true) await Add(dialog.FileNames);
        }

        async void PickFolder()
        {
            if (Busy) return;
            string folder = DesktopApp.Folder(Owner, "选择单个皮肤文件夹");
            if (folder != null) await Add(new[] { folder });
        }

        public async Task Add(IEnumerable<string> paths)
        {
            if (Busy) return;
            if (page != Page.Workspace) Navigate(Page.Workspace);
            SetMode(Mode.Reading);
            Status("正在读取皮肤信息…", "Lilac");
            var seen = new HashSet<string>(jobs.Select(j => j.Path), StringComparer.OrdinalIgnoreCase);
            var added = new List<Job>();
            var skipped = new List<string>();
            if (!Program.TryAspect(aspect.Text, out double ratio)) ratio = 16d / 9;
            try
            {
                await Task.Run(() =>
                {
                    foreach (var path in paths)
                    {
                        try
                        {
                            string full = Job.Normalize(path);
                            if (!seen.Add(full)) { skipped.Add("已跳过重复项 " + Program.InputName(full)); continue; }
                            added.Add(Job.Read(full, ratio));
                        }
                        catch (Exception ex) { skipped.Add(ex.Message); }
                    }
                });
                internalChange = true;
                foreach (var job in added)
                {
                    job.Route = Resolve(job.Format);
                    jobs.Add(job);
                }
                if (added.Count > 0) list.SelectedItem = added[0];
            }
            finally
            {
                internalChange = false;
                SetMode(Mode.Idle);
                Refresh(path: true);
            }
            if (added.Count > 0)
            {
                list.ScrollIntoView(added[0]);
                previewPickKey = 0;
                SchedulePreview(true);
                await previewTask;
            }
            if (skipped.Count > 0)
            {
                Append(string.Join("\n", skipped), warnDot: true);
                Status(skipped.Count == 1 ? skipped[0] : "已忽略 " + skipped.Count + " 项，可查看运行记录。", "Warn");
            }
        }

        void RemoveSelected() => Remove(list.SelectedItems.Cast<Job>().ToArray());

        void Remove(IEnumerable<Job> items)
        {
            if (Busy) return;
            int at = Math.Max(0, list.SelectedIndex);
            var priorFocus = FocusJob;
            internalChange = true;
            if (items is Job[] all && all.Length == jobs.Count) jobs.Clear();
            else foreach (var job in items) jobs.Remove(job);
            if (list.SelectedIndex == -1 && jobs.Count != 0) list.SelectedIndex = Math.Min(at, jobs.Count - 1);
            internalChange = false;
            if (jobs.Count == 0) finished = false;
            Refresh(path: true);
            if (FocusJob != priorFocus)
            {
                previewPickKey = 0;
                SchedulePreview(immediate: true);
            }
        }

        void SelectionChanged()
        {
            Btn("Remove").IsEnabled = !Busy && list.SelectedItems.Count > 0;
            previewPickKey = 0;
            SchedulePreview(immediate: true);
        }

        void SchedulePreview(bool immediate)
        {
            previewDebounce.Stop();
            // Invalidate even on a cache hit, clearing the queue, or a deferred read.
            int token = ++previewToken;
            if (immediate) previewTask = LoadPreviewAsync(token, previewPickKey);
            else
            {
                BeginPreview();
                previewDebounce.Start();
            }
        }

        void BeginPreview()
        {
            previewLoading = true;
            previewData = null;
            lastJudgeKey = null;
            judgePreviewTop = null;
            Get<UniformGrid>("JudgePreviewGrid").Children.Clear();
            stage.Show(null, null, null, -1);
            SyncPreviewHeader();
            Refresh();
        }

        async Task LoadPreviewAsync(int token, int pickKey)
        {
            var item = FocusJob;
            if (!Program.TryAspect(aspect.Text, out double ratio)) ratio = 16d / 9;
            string stock = item?.Format == SkinFormat.Malody4 ? Box("Stock").Text.Trim().Trim('"') : "";
            var gradeMode = item?.Format == SkinFormat.OsuMania
                ? (JudgeMode)Math.Max(0, judge.SelectedIndex) : JudgeMode.AutoDerive;
            string cacheKey = pickKey + "|" + ratio.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + stock + "|" + (int)gradeMode;
            bool cached = previewOwner == item && cacheKey == previewKeyLoaded && cachedPreview != null;
            if (!cached && item != null) BeginPreview();
            PreviewData loaded = null;
            string error = null;
            try
            {
                if (cached) loaded = cachedPreview;
                else if (item == null) loaded = PreviewData.Load(null, ratio, null, pickKey, gradeMode);
                else
                {
                    // At most one archive may be decoding. Skip superseded requests before opening it.
                    await previewGate.WaitAsync();
                    try
                    {
                        if (token != previewToken) return;
                        loaded = await Task.Run(() => PreviewData.Load(item, ratio, stock, pickKey, gradeMode));
                    }
                    finally { previewGate.Release(); }
                }
            }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            if (token != previewToken || item != FocusJob) return;
            previewLoading = false;
            lastJudgeKey = null;
            previewData = cachedPreview = loaded;
            previewOwner = item;
            previewKeyLoaded = cacheKey;
            stage.SetAspect(ratio);
            SyncPreviewHeader(error);
            Refresh();
        }

        void SyncPreviewHeader(string error = null)
        {
            Show("PreviewBusy", previewLoading);
            Show("PreviewErrorBox", error != null);
            Text("PreviewErrorText").Text = error ?? "";
            Text("PreviewTitle").Text = previewData?.Title ?? FocusJob?.Name ?? "示例皮肤";
            Text("PreviewTitle").ToolTip = FocusJob?.Path ?? "示例皮肤（拖入皮肤包即可实时预览）";
            internalChange = true;
            var keysBox = Select("Keys");
            var modes = previewData?.Modes ?? FocusJob?.Keys ?? Array.Empty<int>();
            keysBox.ItemsSource = modes.Select(k => k + "K").ToArray();
            keysBox.SelectedIndex = Array.IndexOf(modes, previewData?.Keys ?? previewPickKey);
            keysBox.IsEnabled = !previewLoading && modes.Length > 1;
            internalChange = false;
            bool hasDetected = previewData?.DetectedCut > 0.5;
            Show("SourceCutBadge", hasDetected);
            if (hasDetected) Text("SourceCutText").Text = "原缩短 " + Num(previewData.DetectedCut) + " px";
        }

        async void PickCustomJudgeSource(bool folder)
        {
            if (Busy || importingJudge) return;
            string picked = null;
            if (folder)
            {
                picked = DesktopApp.Folder(Owner, "选择 osu! 皮肤文件夹（提取 6 档判定图）");
            }
            else
            {
                var dlg = new OpenFileDialog
                {
                    Title = "选择 osu! 皮肤包导入 6 档判定图",
                    Filter = "osu! 皮肤|*.osk;*.zip;skin.ini|所有文件|*.*"
                };
                if (dlg.ShowDialog(Owner) == true) picked = dlg.FileName;
            }
            await ImportJudgesAsync(picked);
        }

        void CancelJudgeImport()
        {
            if (!importingJudge) return;
            ++judgeRequest;
            importingJudge = false;
            Btn("ImportJudgeOsk").IsEnabled = Btn("ImportJudgeDir").IsEnabled = true;
        }

        internal async Task ImportJudgesAsync(string picked)
        {
            if (Busy || importingJudge || !simulation.Enabled || !simulation.ShowJudge6 || string.IsNullOrWhiteSpace(picked)) return;
            int request = ++judgeRequest;
            var draft = new OsuSimOptions();
            string err = null;
            importingJudge = true;
            Btn("ImportJudgeOsk").IsEnabled = Btn("ImportJudgeDir").IsEnabled = false;
            Refresh();
            bool loaded = false;
            try { loaded = await Task.Run(() => draft.ImportJudge(picked, out err)); }
            catch (Exception ex) { err = ex.GetBaseException().Message; }
            if (request != judgeRequest) return;
            CancelJudgeImport();
            if (!loaded)
            {
                Refresh();
                Status(err ?? "读取 osu! 判定图失败。", "Error");
                return;
            }
            simulation.AdoptJudge(draft);
            lastJudgeKey = null;
            Changed();
            Status("已导入 6 档判定图：" + simulation.JudgeSourceLabel, "Mint");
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
                        OsuSim.ReadPngSize(bytes, out int w, out int h);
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

        void RefreshJudgePreview(OsuSimOptions effective)
        {
            bool editing = HasVRoute() && simulation.Enabled && simulation.ShowJudge6;
            Show("Judge6Box", editing);
            bool hasCustom = !string.IsNullOrWhiteSpace(simulation.JudgeSourcePath);
            Show("JudgeSourceRow", hasCustom);
            if (hasCustom)
            {
                string label = simulation.JudgeSourceLabel ?? Path.GetFileName(simulation.JudgeSourcePath.TrimEnd('\\', '/'));
                Text("JudgeSourceText").Text = "已导入：" + label;
                Text("JudgeSourceText").ToolTip = simulation.JudgeSourcePath;
            }
            if (!Program.TryAspect(aspect.Text, out double ratio)) ratio = 16d / 9;
            bool saved = !editing && effective?.Enabled == true && effective.ShowJudge6;
            if (!HasCurrentPreview || (!editing && !saved)) return;
            var gradesFrom = saved ? effective : simulation;
            string key = (saved ? "saved|" : "edit|") + OsuSim.NormalizeJudgePreset(gradesFrom.JudgePreset) + "|" + gradesFrom.JudgeSourcePath + "|" + previewData.Keys + "|" + (int)previewData.GradeMode + "|" + Math.Round(ratio, 3);
            if (key == lastJudgeKey) return;
            lastJudgeKey = key;
            var grades = OsuSim.ResolveGrades(gradesFrom, previewData.SourceGrades, previewData.Keys, previewData.GradeMode);
            OsuSim.GradeSize(grades[0], Mui.Height * ratio, out previewData.GradeWidth, out previewData.GradeHeight);
            var grid = Get<UniformGrid>("JudgePreviewGrid");
            grid.Children.Clear();
            judgePreviewTop = null;
            for (int i = 0; i < 6; i++)
            {
                var bmp = DecodePng(grades[i].First.PngBytes);
                if (i == 0) judgePreviewTop = bmp;
                var cell = new StackPanel { Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Center };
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

        void RenderStage()
        {
            bool current = HasCurrentPreview && PreviewV;
            bool eligible = FocusJob?.Block == null;
            bool anyHud = current && simulation.HasAnyOutput && eligible;
            bool same = current && FocusJob?.Route?.Same == true;
            bool applyCut = PreviewCut && (eligible || same);
            double? cutVal = applyCut ? (double?)null : 0;
            if (applyCut && On("Cut") &&
                BatchSettings.Number(Box("CutValue").Text, 0, 300, out double c)) cutVal = c;
            var visibleSim = anyHud ? EffectiveHud() : (same ? previewData.Saved : null);
            if(anyHud && simulation.AutoLayout && (simulation.Pinned & (1<<activeWidget))==0
                && !Box("PosX").IsKeyboardFocused && !Box("PosY").IsKeyboardFocused && !Box("PosSize").IsKeyboardFocused)
            {
                var v=Stage.ReadWidget(visibleSim,activeWidget);
                if(BatchSettings.Number(Box("PosX").Text,0,100,out _) && BatchSettings.Number(Box("PosY").Text,0,100,out _)
                   && BatchSettings.Number(Box("PosSize").Text,1,250,out _))
                {
                    internalChange=true;
                    Box("PosX").Text=Num(v[0]);Box("PosY").Text=Num(v[1]);Box("PosSize").Text=Num(v[2]);
                    internalChange=false;
                }
            }
            bool resized=On("Hands") && Target!=ConvertTarget.OsuMania;
            stage.Shade=CurrentShade();
            stage.SetTracks(HasCurrentPreview?previewData:null,TrackValues(),!Busy && rightTab==RightTab.Layout && On("Tracks"));
            stage.HandsScale=resized?Get<Slider>("HandsSlider").Value/100:1;
            stage.DeviceAspect=stage.HandsScale<1 && Program.TryAspect(Select("HandsPreview").SelectedItem as string ?? "",out double device)?device:0;
            RefreshJudgePreview(visibleSim);
            bool six = visibleSim?.Enabled == true && visibleSim.ShowJudge6;
            stage.Show(HasCurrentPreview ? previewData : null, visibleSim, cutVal, anyHud ? activeWidget : -1, six ? judgePreviewTop : null);
        }

        void DefaultPath(Job first)
        {
            defaultOutputJob = first;
            internalChange = true;
            string path = "";
            if (first != null)
            {
                var effTarget = first.Route != null && first.Route.Same && !first.Route.Four ? ConvertTarget.LnCutOnly : Target;
                path = Conversion.DefaultOutput(first.Path, effTarget, first.Format);
                if (Target == ConvertTarget.Auto && jobs.Any(j => j.Format != first.Format))
                    path = Path.Combine(Path.GetDirectoryName(first.Path), "转换结果");
            }
            output.Text = path;
            output.CaretIndex = path.Length;
            internalChange = false;
        }

        string FolderPath()
        {
            try
            {
                string path = output.Text.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ||
                    !(path.StartsWith(@"\\") || path.Length >= 3 && (path[2] == '\\' || path[2] == '/'))) return null;
                return Path.GetFullPath(path);
            }
            catch (Exception) { return null; }
        }

        public bool Validate(out BatchSettings options, out string error)
        {
            error = null;
            bool hasV = HasVRoute();
            bool hasCut = routes != null && routes.Any(r => r.HasCut);
            options = new BatchSettings
            {
                Target = Target,
                Cover=CurrentShade(),
                Sim = simulation.Clone(),
                Judge = (JudgeMode)Math.Max(0, judge.SelectedIndex),
                Output = FolderPath()
            };
            options.Sim.Enabled = simulation.Enabled && hasV;
            options.Sim.ShowHitBar = simulation.ShowHitBar && hasV;
            options.Native = On("Native") && routes != null && routes.Any(r => r.HasNative);

            if (importingJudge) { error = "正在读取 osu! 判定图…"; return false; }
            if (!Program.TryAspect(aspect.Text, out options.Aspect))
                error = "屏幕比例请使用宽:高，例如 16:9 或 1920:1080。";
            if(error==null && On("Hands") && Target!=ConvertTarget.OsuMania)
            {
                if(int.TryParse(Box("HandsValue").Text,out int pct) && pct>=SmallHands.MinimumPercent && pct<=100) options.Hands=pct;
                else error="小手手模式请输入 40 到 100 的整数百分比。";
            }
            if(error==null && On("Tracks"))
            {
                options.Tracks=TrackValues();
                if(options.Tracks==null) error="轨道总宽需为 5–100%，请让左右边缘都在画面内。";
            }
            if (error == null && hasCut && On("Cut"))
            {
                if (BatchSettings.Number(Box("CutValue").Text, 0, 300, out double n)) options.Cut = n;
                else error = "面尾缩短应为 0 到 300 像素。";
            }
            if (error == null && hasV && simulation.Enabled)
            {
                if (BatchSettings.Number(Box("Od").Text, 0, 10, out double od)) options.Sim.Od = od;
                else error = "默认 OD 应为 0 到 10 的数值。";
            }
            if (error == null && hasV && simulation.HasAnyOutput)
            {
                double minSz = activeWidget == 4 ? 40 : 1;
                double maxSz = activeWidget == 4 ? 250 : activeWidget == 3 ? 12 : 18;
                if (!BatchSettings.Number(Box("PosX").Text, 0, 100, out double x) ||
                    !BatchSettings.Number(Box("PosY").Text, 0, 100, out double y))
                    error = "HUD 坐标 X 和 Y 应在 0 到 100 之间。";
                else if (!BatchSettings.Number(Box("PosSize").Text, minSz, maxSz, out double sz))
                    error = activeWidget == 4 ? "判定条缩放应在 40 到 250 之间。" : "字号应在 1 到 " + maxSz + " 之间。";
                else if(!simulation.AutoLayout || (simulation.Pinned & (1<<activeWidget))!=0)
                    Stage.WriteWidget(options.Sim, activeWidget, new[] { x, y, sz });
            }
            if (error == null && Visible("ThicknessRow") && thickness.Text.Trim() != "自动")
            {
                if (int.TryParse(thickness.Text, out int n) && n >= 0 && n <= 100) options.Thickness = n;
                else error = "3D 厚度补偿应为 0 到 100 的整数，或选择自动。";
            }
            if (error == null && Visible("StockRow") && !string.IsNullOrWhiteSpace(Box("Stock").Text))
            {
                options.Stock = Box("Stock").Text.Trim().Trim('"');
                string file = Directory.Exists(options.Stock) ? Path.Combine(options.Stock, "skin.dll") : options.Stock;
                if (!File.Exists(file)) error = "找不到 4.x 素材库，请在高级设置中更正路径或留空。";
            }
            if (error == null && jobs.Count > 0 && (options.Output == null || File.Exists(options.Output)))
                error = "请设置有效的完整输出目录。";
            return error == null;
        }

        void Refresh(bool path = false)
        {
            if (Busy || internalChange) return;
            int count = jobs.Count;
            bool cut = On("Cut"), hud = simulation.HasAnyOutput;
            int available = 0, pending = 0;
            bool anyWritten = false, retry = false;
            var activeRoutes = new HashSet<Route>();
            foreach (var job in jobs)
            {
                var previous = job.Route;
                job.Route = Resolve(job.Format);
                string reason = job.Route.Blocked(cut, hud, On("Hands") || On("Shade"), On("Tracks"));
                if (reason == null && job.Keys.Length != 0 && job.OutputKeys.Length == 0)
                    reason = "跨版本仅支持 3K 到 10K";
                if (job.Block != reason || previous != job.Route)
                {
                    job.Block = reason;
                    job.Notify();
                }
                if (job.Route.Error == null) activeRoutes.Add(job.Route);
                if (reason != null) continue;
                available++;
                if (job.Written.Count > 0) anyWritten = true;
                if (job.Failure != null) retry = true;
                else if (job.Written.Count == 0) pending++;
            }
            routes = activeRoutes.ToArray();
            if (routes.Length == 0) routes = Route.Available(Target).ToArray();
            var first = jobs.FirstOrDefault(j => j.Block == null) ?? jobs.FirstOrDefault();
            if (!manualPath && (path || first != defaultOutputJob)) DefaultPath(first);

            // 左侧队列区
            Show("Placeholder", output.Text.Length == 0);
            Show("Jobs", count > 0);
            Show("EmptyQueue", count == 0);
            Show("QueueActions", count > 0);
            Btn("Remove").IsEnabled = !Busy && list.SelectedItems.Count > 0;
            Text("Count").Text = count.ToString();

            // 目标路线说明
            Text("RouteHint").Text =
                Target == ConvertTarget.MalodyV ? "4.x / osu! 转为 .msp；源已是 V 时自动同版本调整" :
                Target == ConvertTarget.Malody4 ? "V / osu! 转为 .msz，4.x 可直接调整小手手模式" :
                Target == ConvertTarget.OsuMania ? "2D 直轨转为 .osk；源已是 osu! 时自动调整面尾" :
                "osu! 同时输出 4.x + V，4.x 与 V 混合自动互转";

            bool hasV = HasVRoute();
            bool hasCut = routes.Any(r => r.HasCut);
            bool sim = hasV && simulation.Enabled;
            bool bar = hasV && simulation.ShowHitBar;
            bool anyHud = sim || bar;
            bool same = FocusJob?.Route?.Same == true || routes.All(r => r.Same);
            string switchVLabel = "切换到「Malody V (.msp)」";

            if (!sim && bar && activeWidget != 4)
            {
                activeWidget = 4;
                SyncPositionBoxes();
            }

            // Tab 1: 转换设置
            Show("ShadeCard",Target!=ConvertTarget.OsuMania);
            Show("ShadeOptions",On("Shade"));
            Show("HandsCard",Target!=ConvertTarget.OsuMania);
            Show("HandsOptions",On("Hands"));
            Text("HandsBadge").Text=On("Hands")?(Get<Slider>("HandsSlider").Value==100?"原尺寸":Num(Get<Slider>("HandsSlider").Value)+"%"):"";
            Show("JudgeGroup", routes.Any(r => r.HasJudge));
            Show("VFeatureControls", hasV);
            Show("NoVFeatureBox", !hasV);
            if (!hasV)
            {
                Text("NoVFeatureText").Text = "osu! 计分显示与实时判定条仅作用于 Malody V 输出。";
                Btn("SwitchToVRoute").Content = switchVLabel;
            }
            else
            {
                string judgeTag = sim && simulation.ShowJudge6
                    ? (!string.IsNullOrWhiteSpace(simulation.JudgeSourcePath) ? " · 自定义6档" : " · 6档判定")
                    : "";
                Text("SimSummary").Text = sim
                    ? simulation.ModeDisplayName + " · OD " + Num(simulation.Od) + (bar ? " · 含判定条" : "") + judgeTag
                    : bar ? "单开模式：Malody 原生 3 档判定区间"
                    : same ? "均关闭时保留原皮肤已有脚本" : "开启后可直接在左侧画布拖动位置";
                Show("GoLayoutTab", anyHud);
            }

            Show("Native", routes.Any(r => r.HasNative));
            Show("StockRow", routes.Any(r => r.HasStock));
            Show("ThicknessRow", routes.Any(r => r.HasThickness));
            Show("More", Visible("Native") || Visible("ThicknessRow") || Visible("StockRow"));
            if (!Visible("More")) { Show("Advanced", false); Btn("More").Content = "高级设置"; }

            // Tab 2: 计分与六档判定
            Show("SimActiveDot", anyHud);
            Show("SimBlockedCard", !hasV);
            Show("SimPanelBody", hasV);
            if (!hasV)
            {
                Text("SimBlockedText").Text = "将输出目标切为「Malody V」即可启用并实时预览计分 HUD、判定条与 6 档判定图（V 皮肤会另存为新包）。";
                Btn("SwitchToVRoute2").Content = switchVLabel;
            }
            else
            {
                Show("SimOffTip", !anyHud);
                if (!anyHud)
                {
                    Text("SimOffTipText").Text = "开启「osu! 计分显示」后，默认保留 Malody 连击，隐藏两套判定图。可单独开启判定条，保留皮肤原有显示。" +
                        (same ? "\n\n均关闭时保留源皮肤已有脚本。" : "");
                }
                Show("SimStandaloneTip", !sim && bar);
                Show("OsuRulesBox", sim);
            }
            bool hasSaved = PreviewV && HasCurrentPreview && previewData.Saved != null;
            Show("LoadSaved", hasSaved);
            Show("LoadSavedSim", hasSaved);

            // Tab 3: HUD 布局
            Btn("CenterTrack").IsEnabled = anyHud && PreviewV && HasCurrentPreview && FocusJob?.Block == null;
            Btn("Avoid").IsEnabled = Btn("CenterTrack").IsEnabled;
            UpdateTrackTip();
            Show("LayoutEmptyBox", !anyHud);
            Show("LayoutControls", anyHud);
            if (!anyHud)
            {
                Text("LayoutEmptyTitle").Text = hasV ? "尚未开启计分或判定条" : "当前目标不支持 HUD 布局";
                Text("LayoutEmptyText").Text = hasV
                    ? "开启下方任一功能后，即可直接在中间画布拖动位置，或在这里微调坐标与字号。"
                    : "HUD 布局仅适用于 Malody V 输出，点击下方按钮即可快速切换目标。";
                Show("LayoutQuickEnable", hasV);
                Show("SwitchToVRoute3", !hasV);
                if (!hasV) Btn("SwitchToVRoute3").Content = switchVLabel;
            }
            else
            {
                Select("Widget").IsEnabled = sim;
                bool overflow = sim && simulation.ShowJudgeCounts &&
                    simulation.JudgeCntY < 1 + Math.Max(2.2, simulation.JudgeCntFontSize * 1.38) * 6;
                Show("LayoutWarnBox", overflow);
                if (overflow) Text("LayoutWarnText").Text = "判定统计底部可能超出画面，建议在画布中上移或调小字号。";
            }

            // 中央画布底栏：面尾缩短控制
            Show("CutControls", hasCut);
            Show("CutSliderRow", hasCut);
            if (hasCut)
            {
                bool cutOn = On("Cut");
                cutSlider.Opacity = cutOn ? 1.0 : 0.45;
                Box("CutValue").Opacity = cutOn ? 1.0 : 0.55;
            }
            Text("StageHint").Text = On("Tracks") && HasCurrentPreview && !previewData.CanMoveTrack ? TrackLayout.Unsupported
                : On("Tracks") && rightTab==RightTab.Layout ? "拖动轨道中部左右移动，拖动两侧边线调整宽度。"
                : HasCurrentPreview && previewData.UnlockedTrack && PreviewV
                ? "按皮肤保存的轨道参数预览。未锁定的轨宽或倾角会随游戏设置变化。"
                : FocusJob?.Block != null
                ? "本项将跳过 · " + FocusJob.Block
                : !PreviewCut
                ? "当前目标（Malody 4.x）不缩短长条外观，仅预览原皮肤布局。"
                : anyHud && PreviewV
                    ? (sim ? "可直接拖动画面中的分数、准度、统计或判定条调整位置（实时生效）。" : "当前为独立实时判定条（Malody 3 档判定），可直接拖动位置或改缩放。")
                    : "静态轨道预览（仅显示音符首帧与部分按键）。拖入皮肤即可实时查看。";

            // 绘制画布 + 刷新判定图缩略图
            RenderStage();

            // 校验与底部转换按钮状态
            bool valid = Validate(out var options, out validation);
            if (pending == 0) pending = available;
            Btn("Run").IsEnabled = available != 0 && valid;
            Btn("Run").Content = available == 0 ? "开始转换"
                : pending < available ? "转换剩余 " + pending + " 项"
                : anyWritten ? "重新转换 " + available + " 项"
                : "转换 " + available + " 项";
            Btn("Run").ToolTip = validation ?? (count == 0 ? "请先添加皮肤" : available == 0 ? jobs[0].Block : "开始转换    Ctrl + Enter");
            Show("Retry", retry);
            Btn("Retry").IsEnabled = valid;
            Btn("OpenOutput").IsEnabled = Directory.Exists(options.Output);
            Btn("AutoFolder").Foreground = Color(manualPath ? "Dim" : "Mint");

            if (!valid) Status(validation, importingJudge ? "Lilac" : "Error");
            else if (previewLoading) Status("正在读取预览素材…", "Lilac");
            else if (count == 0) Status("已就绪 · 当前预览示例皮肤，拖入皮肤文件即可开始");
            else if (available == 0) Status(jobs[0].Block, "Warn");
            else if (available < count) Status("可转换 " + available + " 项，另有 " + (count - available) + " 项将跳过。", "Warn");
            else Status("已就绪 · 共 " + count + " 项（原文件将保留）");
        }

        void SetMode(Mode next)
        {
            mode = next;
            foreach (string name in new[] { "ImportBar", "QueueActions", "Settings", "CutBar", "Location", "HelpButton", "Retry" })
                Get<FrameworkElement>(name).IsEnabled = !Busy;
            list.IsEnabled = !Busy;
            Btn("LoadSaved").IsEnabled = !Busy;
            Btn("Run").IsEnabled = mode != Mode.Reading && !importingJudge;
            Btn("Run").Content = IsConverting ? "停止转换" : "开始转换";
            Btn("Run").Tag = Application.Current.FindResource(IsConverting ? "Stop" : "Arrow");
            if (IsConverting) Btn("Run").ToolTip = "完成当前皮肤后停止，不中断写入";
            foreach (var job in jobs) job.CanRemove = !Busy;
            Show("Progress", IsConverting);
        }

        public void Stop(bool close)
        {
            if (!IsConverting) return;
            stopRequested = true;
            closeRequested |= close;
            Btn("Run").IsEnabled = false;
            Status(closeRequested ? "当前皮肤写入完成后将退出。" : "正在完成当前皮肤，随后停止。", "Warn");
        }

        Job[] Pending(bool retry)
        {
            var eligible = jobs.Where(j => j.Block == null).ToArray();
            if (retry) return eligible.Where(j => j.Failure != null).ToArray();
            var todo = eligible.Where(j => j.Written.Count == 0 && j.Failure == null).ToArray();
            return todo.Length == 0 ? eligible : todo;
        }

        public async Task Run(bool retry)
        {
            if (Busy || page != Page.Workspace) return;
            if (!Validate(out var options, out string error)) { Status(error, importingJudge ? "Lilac" : "Error"); return; }
            var batch = Pending(retry);
            if (batch.Length == 0) { Refresh(); return; }
            foreach (var j in batch) j.Reset();
            stopRequested = closeRequested = false;
            SetMode(Mode.Writing);
            Show("Retry", false);
            var progress = new ScaleTransform(0, 1);
            Get<FrameworkElement>("ProgressFill").RenderTransform = progress;
            Append((retry ? "重试" : "转换") + "   " + DateTime.Now.ToString("HH:mm:ss") + "   ·   " + TargetDisplayName(Target) +
                "   ·   " + aspect.Text + "\n" + options.Output);
            if (!retry) foreach (var j in jobs.Where(j => j.Block != null)) Append("跳过  " + j.Name + "   " + j.Block);
            int done = 0, failures = 0, files = 0;
            try
            {
                foreach (var job in batch)
                {
                    if (stopRequested) break;
                    job.Running = true;
                    job.Notify();
                    list.ScrollIntoView(job);
                    Status("正在转换  " + (done + 1) + " / " + batch.Length + "    " + job.Name, "Lilac");
                    var details = new StringBuilder();
                    string lastError = null;
                    try
                    {
                        var result = await Task.Run(() => options.ConvertOne(job, line =>
                        {
                            if (line.Contains("失败")) lastError = line.Trim();
                            if (details.Length < 150000) details.AppendLine(line);
                        }));
                        job.Written.AddRange(result.Files);
                        files += result.Files.Count;
                        if (result.Failed > 0 || result.Files.Count == 0)
                            job.Failure = lastError ?? "未完整生成，请查看运行记录";
                    }
                    catch (Exception ex)
                    {
                        job.Failure = ex.GetBaseException().Message;
                        details.AppendLine("失败  " + job.Name + "   " + job.Failure);
                    }
                    finally
                    {
                        job.Running = false;
                        if (job.Failure != null) failures++;
                        job.Notify();
                        progress.ScaleX = ++done / (double)batch.Length;
                        Append(details.ToString().TrimEnd(), warnDot: job.Failure != null);
                    }
                }
            }
            finally
            {
                SetMode(Mode.Idle);
                finished = true;
                Refresh();
                bool stopped = done < batch.Length;
                int skipped = retry ? 0 : jobs.Count(j => j.Block != null);
                string summary = (stopped ? "已停止" : "已完成") + "   ·   生成 " + files + " 个文件" +
                    (failures > 0 ? "   ·   " + failures + " 项异常，详见运行记录" : "") +
                    (skipped > 0 ? "   ·   跳过 " + skipped + " 项" : "") +
                    (stopped ? "   ·   剩余 " + (batch.Length - done) + " 项" : "");
                Append(summary + "\n", warnDot: failures > 0);
                Status(summary, failures > 0 || stopped || skipped > 0 ? "Warn" : "Mint");
                if (closeRequested) Owner?.Close();
            }
        }
    }
}
