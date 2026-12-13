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
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace KeySkin
{
    internal sealed class Studio : Screen
    {
        enum Mode { Idle, Reading, Writing }
        enum Page { Queue, Preview, Help }

        readonly ObservableCollection<Job> jobs = new ObservableCollection<Job>();
        readonly ListBox list;
        readonly TextBox output, log;
        readonly ComboBox target, aspect, judge, thickness;
        OsuSimOptions simulation = new OsuSimOptions();
        Mode mode;
        Page page;
        LayoutEditor editor;
        bool internalChange, manualPath, stopRequested, closeRequested, finished;
        string validation;
        Route[] routes;
        int logLength;
        readonly Dictionary<ConvertTarget,Route[]> routeCache = new Dictionary<ConvertTarget,Route[]>();

        Route Resolve(SkinFormat format)
        {
            var targetId = Target;
            if (!routeCache.TryGetValue(targetId,out var choices))
            {
                choices = Enum.GetValues(typeof(SkinFormat)).Cast<SkinFormat>().Select(f => new Route(f,targetId)).ToArray();
                routeCache.Add(targetId,choices);
            }
            return choices[(int)format];
        }
        bool Busy => mode != Mode.Idle;
        public bool IsConverting => mode == Mode.Writing;
        Job FocusJob => list.SelectedItem as Job ?? jobs.FirstOrDefault();
        ConvertTarget Target => (ConvertTarget)target.SelectedIndex;
        Window Owner => Window.GetWindow(Root);

        public Studio() : base("Studio.xaml")
        {
            list = Get<ListBox>("Jobs");
            list.ItemsSource = jobs;
            output = Box("Output");
            log = Box("Log");
            target = Select("Target");
            aspect = Select("Aspect");
            judge = Select("Judge");
            thickness = Select("Thickness");
            Get<ContentControl>("Art").Content = DesktopApp.View<Viewbox>("DropArt.xaml");
            target.ItemsSource = new[]{ "自动匹配", "Malody V   ·   .msp", "Malody 4.x   ·   .msz", "osu!mania   ·   .osk", "Malody 双版本   ·   4.x + V", "同版本调整   ·   V / osu!" };
            aspect.ItemsSource = new[]{ "16:9", "16:10", "4:3", "3:2", "21:9", "5:4", "9:16" };
            judge.ItemsSource = new[]{ "自动（优先原皮肤）", "通用（osu! 默认）", "隐藏彩 300", "通用并隐藏彩 300" };
            thickness.ItemsSource = new[]{ "自动", "0", "25", "50", "75", "100" };
            ResetSettings();

            target.SelectionChanged += (s,e) => Changed(true);
            judge.SelectionChanged += (s,e) => Changed();
            foreach (var c in new[] {aspect,thickness})
                c.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e) => Changed()));
            foreach (string id in new[]{"Cut","Native"})
                Toggle(id).Click += (s,e) => Changed();
            Toggle("Sim").Click += (s,e) =>
            {
                if (On("Sim") && !On("HitBar")) { internalChange = true; Toggle("HitBar").IsChecked = true; internalChange = false; }
                Changed();
            };
            Toggle("HitBar").Click += (s,e) => Changed();
            foreach (string id in new[]{"CutValue","Stock"})
                Box(id).TextChanged += (s,e) => Changed();
            output.TextChanged += (s,e) =>
            {
                if (internalChange) return;
                manualPath = !string.IsNullOrWhiteSpace(output.Text);
                Changed();
            };
            output.LostKeyboardFocus += (s,e) => { if (!manualPath && !Busy) Refresh(true); };
            Click("AutoFolder", () => { manualPath = false; Changed(true); });
            Click("ResetAll", ResetSettings);
            Click("More", () =>
            {
                bool more = !Visible("Advanced");
                Show("Advanced",more);
                Btn("More").Content = more ? "收起高级设置" : "高级设置";
                if (more) Get<ScrollViewer>("OptionsScroll").ScrollToEnd();
                else Get<ScrollViewer>("OptionsScroll").ScrollToHome();
            });
            Click("AddFiles", PickFiles);
            Click("Empty", PickFiles);
            Click("AddFolder", PickFolder);
            Click("StockPick", () =>
            {
                var dialog = new OpenFileDialog { Title = "选择 4.x 原版素材库", Filter = "Malody 4.x 资源库|skin.dll|所有文件|*.*" };
                if (dialog.ShowDialog(Owner) == true) Box("Stock").Text = dialog.FileName;
            });
            Click("Browse", () =>
            {
                string folder = DesktopApp.Folder(Owner,"选择输出目录",FolderPath() ?? "");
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
                catch(Exception ex) { Status(ex.Message,"Error"); }
            });

            list.SelectionChanged += (s,e) => { if (!internalChange) Selection(); };
            list.MouseDoubleClick += async (s,e) =>
            {
                if (e.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(list,o) != null)
                { e.Handled = true; await Preview(); }
            };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler((s,e) =>
            {
                if (e.OriginalSource is Button b && b.DataContext is Job item) Remove(new[]{item});
            }));
            Click("Remove", RemoveSelected);
            Click("Clear", () => Remove(jobs.ToArray()));
            Click("Preview", async () => await Preview());
            Click("Run", async () => { if (IsConverting) Stop(false); else await Run(false); });
            Click("Retry", async () => await Run(true));
            Click("CopyLog", () =>
            {
                try { Clipboard.SetText(log.Text); Status("运行记录已复制。"); }
                catch (Exception ex) { Status(ex.Message, "Error"); }
            });
            Get<RadioButton>("LogTab").Checked += (s,e) => SetTab(true);
            Get<RadioButton>("JobsTab").Checked += (s,e) => SetTab(false);
            Click("HelpButton", Help);
            Click("GuideBack", Help);
            Root.AllowDrop = true;
            Root.PreviewDragOver += (s,e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                bool allowed = !Busy && page == Page.Queue;
                e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
                Show("Dropping",allowed); e.Handled = true;
            };
            Root.PreviewDragLeave += (s,e) => Show("Dropping",false);
            Root.PreviewDrop += async (s,e) =>
            {
                Show("Dropping",false);
                if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                {
                    e.Handled = true;
                    if (!Busy && page == Page.Queue) await Add(paths);
                }
            };
            Root.PreviewKeyDown += Shortcut;
            Root.SizeChanged += (s,e) =>
            {
                bool shortView = e.NewSize.Height < 635;
                ((RowDefinition)Root.FindName("TopRow")).Height = new GridLength(shortView ? 52 : 68);
                foreach (var id in new[]{"JobsHeader","SettingsHeader"})
                    ((RowDefinition)Root.FindName(id)).Height = new GridLength(shortView ? 49 : 62);
                Get<Grid>("Workspace").Margin = shortView ? new Thickness(16,11,16,12) : new Thickness(24,20,24,22);
                Get<Border>("Export").Padding = shortView ? new Thickness(15,9,15,10) : new Thickness(19,15,19,15);
                Get<Border>("Export").Margin = new Thickness(0,shortView ? 11 : 16,0,0);
                Get<StackPanel>("Formats").Margin = shortView ? new Thickness(0,15,0,6) : new Thickness(0,24,0,14);
                Btn("Preview").Margin = shortView ? new Thickness(18,5,18,10) : new Thickness(18,8,18,16);
            };
            Root.Focusable = true;
            Root.Loaded += (s,e) => Root.Focus();
            Refresh(true);
        }

        async void Shortcut(object sender, KeyEventArgs e)
        {
            if (e.IsRepeat || e.Handled) return;
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (e.Key == Key.F1) Help();
            else if (page == Page.Help && e.Key == Key.Escape) Help();
            else if (page == Page.Preview)
            {
                if (e.Key == Key.Escape && !editor.IsMenuOpen)
                {
                    if (editor.Expanded) editor.Expand(); else CloseEditor(false);
                }
                else if (ctrl && e.Key == Key.Enter) editor.Apply();
                else return;
            }
            else if (page != Page.Queue || Busy) return;
            else if (ctrl && e.Key == Key.O)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) PickFolder(); else PickFiles();
            }
            else if (ctrl && e.Key == Key.P) { e.Handled = true; await Preview(); }
            else if (ctrl && e.Key == Key.Enter) { e.Handled = true; await Run(false); }
            else if (list.IsKeyboardFocusWithin && e.Key == Key.Delete) RemoveSelected();
            else if (list.IsKeyboardFocusWithin && e.Key == Key.Enter) { e.Handled = true; await Preview(); }
            else return;
            e.Handled = true;
        }

        void Help()
        {
            if (page != Page.Help && !Busy)
            {
                if (Box("Manual").Text.Length == 0)
                    using (var reader = new StreamReader(DesktopApp.Resource("Manual.txt"))) Box("Manual").Text = reader.ReadToEnd();
                Navigate(Page.Help);
            }
            else if (page == Page.Help) Navigate(editor == null ? Page.Queue : Page.Preview);
        }

        void Navigate(Page where)
        {
            page = where;
            Show("Workspace",where == Page.Queue);
            Show("Editor",where == Page.Preview);
            Show("Guide",where == Page.Help);
            Btn("HelpButton").Content = where == Page.Help ? "关闭说明" : "使用说明";
            Root.Focus();
        }

        void SetTab(bool showLog)
        {
            Show("JobsView",!showLog);
            Show("ImportBar",!showLog);
            Show("SelectionBar",!showLog && jobs.Count > 0);
            Show("Log",showLog);
            Show("CopyLog",showLog);
            if (showLog) log.ScrollToEnd();
        }

        void ResetSettings()
        {
            internalChange = true;
            target.SelectedIndex = judge.SelectedIndex = 0;
            aspect.Text = "16:9";
            thickness.Text = "自动";
            Box("Stock").Text = Program.AdjacentStock() ?? "";
            simulation = new OsuSimOptions();
            Toggle("Sim").IsChecked = Toggle("HitBar").IsChecked = Toggle("Cut").IsChecked = Toggle("Native").IsChecked = false;
            Box("CutValue").Text = "60";
            internalChange = false;
            Changed(true);
        }

        void Changed(bool path = false)
        {
            if (internalChange || Busy) return;
            if (finished)
            {
                foreach(var job in jobs) job.Reset();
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

        void Append(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (logLength > 450000)
            {
                string prior = log.Text;
                log.Text = "… 较早的记录已折叠 …\n" + prior.Substring(Math.Max(0,prior.Length-260000));
                logLength = log.Text.Length;
            }
            log.AppendText(text + Environment.NewLine);
            logLength += text.Length + Environment.NewLine.Length;
            if (Visible("Log")) log.ScrollToEnd();
        }

        async void PickFiles()
        {
            if (Busy) return;
            var dialog = new OpenFileDialog { Multiselect = true, Title = "添加 Key 皮肤",
                Filter = "皮肤包与入口|*.msz;*.msp;*.osk;*.zip;*.7z;info.asm;skin.ini|Malody 4.x|*.msz|Malody V|*.msp;info.asm|osu!mania|*.osk;skin.ini|压缩包|*.zip;*.7z" };
            if (dialog.ShowDialog(Owner) == true) await Add(dialog.FileNames);
        }

        async void PickFolder()
        {
            if (Busy) return;
            string folder = DesktopApp.Folder(Owner,"选择单个皮肤文件夹");
            if (folder != null) await Add(new[]{folder});
        }

        public async Task Add(IEnumerable<string> paths)
        {
            if (Busy) return;
            Get<RadioButton>("JobsTab").IsChecked = true;
            SetMode(Mode.Reading);
            Status("正在读取皮肤信息…","Lilac");
            var seen = new HashSet<string>(jobs.Select(j => j.Path),StringComparer.OrdinalIgnoreCase);
            var added = new List<Job>();
            var skipped = new List<string>();
            if (!Program.TryAspect(aspect.Text,out double ratio)) ratio = 16d/9;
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
                            added.Add(Job.Read(full,ratio));
                        }
                        catch (Exception ex) { skipped.Add(ex.Message); }
                    }
                });
                internalChange = true;
                foreach(var job in added)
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
                Refresh(true);
            }
            if (added.Count > 0) list.ScrollIntoView(added[0]);
            if (skipped.Count > 0)
            {
                Append(string.Join("\n",skipped));
                Status(skipped.Count == 1 ? skipped[0] : "已忽略 " + skipped.Count + " 项，可查看运行记录。","Warn");
            }
        }

        void RemoveSelected() => Remove(list.SelectedItems.Cast<Job>().ToArray());

        void Remove(IEnumerable<Job> items)
        {
            if (Busy) return;
            int at = Math.Max(0,list.SelectedIndex);
            internalChange = true;
            if (items is Job[] all && all.Length == jobs.Count) jobs.Clear();
            else foreach (var job in items) jobs.Remove(job);
            if (list.SelectedIndex == -1 && jobs.Count != 0) list.SelectedIndex = Math.Min(at,jobs.Count-1);
            internalChange = false;
            if (jobs.Count == 0) finished = false;
            Refresh(true);
        }

        void Selection()
        {
            Btn("Remove").IsEnabled = !Busy && list.SelectedItems.Count > 0;
            Text("SelectedInfo").Text = list.SelectedItems.Count > 1 ? "已选 " + list.SelectedItems.Count + " 项   ·   Delete 移除"
                : "双击皮肤预览   ·   Delete 移除";
            Btn("Preview").Content = jobs.Count == 0 ? "预览与布局" : "预览所选皮肤";
        }

        void DefaultPath()
        {
            if (manualPath) return;
            internalChange = true;
            var first = jobs.FirstOrDefault(j => j.Block == null) ?? jobs.FirstOrDefault();
            string path = "";
            if (first != null)
            {
                path = Conversion.DefaultOutput(first.Path,Target,first.Format);
                if (Target == ConvertTarget.Auto && jobs.Any(j => j.Format != first.Format))
                    path = Path.Combine(Path.GetDirectoryName(first.Path),"转换结果");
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
                    !(path.StartsWith(@"\\") || path.Length >= 3 && (path[2]=='\\' || path[2]=='/'))) return null;
                return Path.GetFullPath(path);
            }
            catch (Exception) { return null; }
        }

        public bool Validate(out BatchSettings options, out string error)
        {
            error = null;
            options = new BatchSettings { Target = Target, Sim = simulation.Clone(), Judge = (JudgeMode)judge.SelectedIndex, Output = FolderPath() };
            options.Sim.Enabled = On("Sim") && routes.Any(r => r.HasSim);
            options.Sim.ShowHitBar = On("HitBar") && routes.Any(r => r.HasSim);
            options.Native = On("Native") && routes.Any(r => r.HasNative);
            if (!Program.TryAspect(aspect.Text,out options.Aspect)) error = "屏幕比例请使用宽:高，例如 16:9 或 1920:1080。";
            if (Visible("Cut") && On("Cut"))
            {
                if (BatchSettings.Number(Box("CutValue").Text,0,300,out double n)) options.Cut = n;
                else error = "面尾缩短应为 0 到 300 像素。";
            }
            if (Visible("ThicknessRow") && thickness.Text.Trim() != "自动")
            {
                if (int.TryParse(thickness.Text,out int n) && n>=0 && n<=100) options.Thickness = n;
                else error = "3D 厚度补偿应为 0 到 100 的整数，或选择自动。";
            }
            if (Visible("StockRow") && !string.IsNullOrWhiteSpace(Box("Stock").Text))
            {
                options.Stock = Box("Stock").Text.Trim().Trim('"');
                string file = Directory.Exists(options.Stock) ? Path.Combine(options.Stock,"skin.dll") : options.Stock;
                if (!File.Exists(file)) error = "找不到 4.x 素材库，请在高级设置中更正路径或留空。";
            }
            if (jobs.Count > 0 && (options.Output == null || File.Exists(options.Output))) error = "请设置有效的完整输出目录。";
            return error == null;
        }

        void Refresh(bool path = false)
        {
            if (Busy || internalChange) return;
            int count = jobs.Count;
            bool cut = On("Cut"), hud = On("Sim") || On("HitBar");
            int available = 0, pending = 0;
            bool anyWritten = false, retry = false;
            var activeRoutes = new HashSet<Route>();
            foreach(var job in jobs)
            {
                var previous = job.Route;
                job.Route = Resolve(job.Format);
                string reason = job.Route.Blocked(cut,hud);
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
            if (path) DefaultPath();
            Show("Placeholder",output.Text.Length == 0);
            Show("Jobs",count > 0);
            Show("Empty",count == 0);
            Show("SelectionBar",count > 0 && !Visible("Log"));
            Text("Count").Text = count.ToString();
            string[] hints = {
                "4.x 与 V 互转，osu! 输出两个版本",
                "按键数分别生成 .msp 文件",
                "4.x 仅记录面尾参数，游戏内不缩短",
                "仅支持 Malody 的 2D 直轨布局",
                "仅接收 osu!mania，输出 .msz 和 .msp",
                "保留版本，生成新副本。请至少开启一项调整"
            };
            Text("RouteHint").Text = hints[target.SelectedIndex];
            bool hasV = routes.Any(r => r.HasSim);
            bool hasCut = routes.Any(r => r.HasCut);
            Show("JudgeGroup",routes.Any(r => r.HasJudge));
            Show("Cut",hasCut);
            Show("CutRow",hasCut && On("Cut"));
            Show("Sim",hasV);
            Show("HitBar",hasV);
            Show("Native",routes.Any(r => r.HasNative));
            Show("StockRow",routes.Any(r => r.HasStock));
            Show("ThicknessRow",routes.Any(r => r.HasThickness));
            Show("More",Visible("Native") || Visible("ThicknessRow") || Visible("StockRow"));
            if (!Visible("More")) { Show("Advanced",false); Btn("More").Content = "高级设置"; }
            string judgeTag = "";
            if (hasV && On("Sim") && simulation.ShowJudge6)
            {
                if (!string.IsNullOrWhiteSpace(simulation.JudgeSourcePath))
                    judgeTag = "   ·   自定义 6 档判定";
                else if (simulation.HasExplicitJudgeOverride)
                    judgeTag = "   ·   6 档判定(" + simulation.JudgePreset + ")";
                else
                    judgeTag = "   ·   6 档判定";
            }
            Text("TweakHint").Text = hasV && On("Sim") ? "仅写入 V 皮肤   ·   " + simulation.ModeDisplayName +
                "   ·   OD " + Num(simulation.Od) + (On("HitBar") ? "   ·   含判定条" : "") + judgeTag :
                hasV && On("HitBar") ? "仅写入 V 皮肤   ·   独立实时判定条（Malody 判定）" :
                hasV ? "计分显示与实时判定条仅适用于 Malody V 输出" :
                hasCut ? "关闭时沿用皮肤原有设置" : "预览可查看源皮肤的音符与长条";
            Selection();
            bool valid = Validate(out var options,out validation);
            if (pending == 0) pending = available;
            Btn("Run").IsEnabled = available != 0 && valid;
            Btn("Run").Content = available == 0 ? "开始转换" : pending < available
                ? "转换剩余 " + pending + " 项" : anyWritten
                ? "重新转换 " + available + " 项" : "转换 " + available + " 项";
            Btn("Run").ToolTip = validation ?? (count == 0 ? "请先添加皮肤" : available == 0 ? jobs[0].Block : "开始转换    Ctrl + Enter");
            Show("Retry",retry);
            Btn("Retry").IsEnabled = valid;
            Btn("OpenOutput").IsEnabled = Directory.Exists(options.Output);
            Btn("AutoFolder").Foreground = Color(manualPath ? "Dim" : "Mint");
            if (!valid) Status(validation,"Error");
            else if (count == 0) Status("等待添加皮肤");
            else if (available == 0) Status(jobs[0].Block,"Warn");
            else if (available < count) Status("可转换 " + available + " 项，另有 " + (count-available) + " 项将跳过。","Warn");
            else Status("已就绪   ·   共 " + count + " 项，原文件将保留");
        }

        void SetMode(Mode next)
        {
            mode = next;
            foreach(string name in new[]{"ImportBar","Empty","Settings","Location","SelectionBar","HelpButton","Retry"})
                Get<FrameworkElement>(name).IsEnabled = !Busy;
            Btn("Run").IsEnabled = mode != Mode.Reading;
            Btn("Run").Content = IsConverting ? "停止转换" : "开始转换";
            Btn("Run").Tag = Application.Current.FindResource(IsConverting ? "Stop" : "Arrow");
            if (IsConverting) Btn("Run").ToolTip = "完成当前皮肤后停止，不中断写入";
            foreach(var job in jobs) job.CanRemove = !Busy;
            Show("Progress",IsConverting);
        }

        public void Stop(bool close)
        {
            if (!IsConverting) return;
            stopRequested = true;
            closeRequested |= close;
            Btn("Run").IsEnabled = false;
            Status(closeRequested ? "当前皮肤写入完成后将退出。" : "正在完成当前皮肤，随后停止。","Warn");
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
            if (Busy || page != Page.Queue) return;
            if (!manualPath) DefaultPath();
            if (!Validate(out var options,out string error)) { Status(error,"Error"); return; }
            var batch = Pending(retry);
            if (batch.Length == 0) { Refresh(); return; }
            foreach(var j in batch) j.Reset();
            stopRequested = closeRequested = false;
            SetMode(Mode.Writing);
            Show("Retry",false);
            var progress = new ScaleTransform(0,1);
            Get<FrameworkElement>("ProgressFill").RenderTransform = progress;
            Append((retry ? "重试" : "转换") + "   " + DateTime.Now.ToString("HH:mm:ss") + "   ·   " + target.Text +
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
                    Status("正在转换  " + (done+1) + " / " + batch.Length + "    " + job.Name,"Lilac");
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
                    catch(Exception ex)
                    {
                        job.Failure = ex.GetBaseException().Message;
                        details.AppendLine("失败  " + job.Name + "   " + job.Failure);
                    }
                    finally
                    {
                        job.Running = false;
                        if (job.Failure != null) failures++;
                        job.Notify();
                        progress.ScaleX = ++done/(double)batch.Length;
                        Append(details.ToString().TrimEnd());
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
                    (stopped ? "   ·   剩余 " + (batch.Length-done) + " 项" : "");
                Append(summary + "\n");
                Status(summary, failures > 0 || stopped || skipped > 0 ? "Warn" : "Mint");
                if (closeRequested) Owner?.Close();
            }
        }

        public async Task Preview()
        {
            if (Busy || page != Page.Queue) return;
            if (!Program.TryAspect(aspect.Text,out double ratio)) { Status("请先填写有效的屏幕比例。","Error"); return; }
            var item = FocusJob;
            double cut = 60;
            if (On("Cut") && Visible("Cut") && !BatchSettings.Number(Box("CutValue").Text,0,300,out cut))
            { Status("面尾缩短应为 0 到 300 像素。","Error"); return; }
            var sim = simulation.Clone();
            sim.Enabled = On("Sim");
            sim.ShowHitBar = On("HitBar");
            string stock = Box("Stock").Text.Trim().Trim('"');
            SetMode(Mode.Reading);
            Status("正在读取预览素材…","Lilac");
            string problem = null;
            try
            {
                var gradeMode = (JudgeMode)judge.SelectedIndex;
                var source = await Task.Run(() => PreviewData.Load(item, ratio, stock, gradeMode: gradeMode));
                editor = new LayoutEditor(source, item, ratio, stock, sim, On("Cut"), cut,
                    Visible("Sim"), Visible("Cut"), Target == ConvertTarget.LnCutOnly, CloseEditor);
                editor.ShowAspect(aspect.Text);
                Get<Grid>("Editor").Children.Add(editor.Root);
                Navigate(Page.Preview);
            }
            catch (Exception ex)
            {
                editor = null;
                problem = "无法预览   " + ex.GetBaseException().Message;
                Append(problem);
            }
            finally
            {
                SetMode(Mode.Idle);
                Refresh();
                if (problem != null) Status(problem,"Error");
            }
        }

        void CloseEditor(bool apply)
        {
            if (editor == null) return;
            if (apply)
            {
                internalChange = true;
                simulation = editor.Options.Clone();
                Toggle("Sim").IsChecked = simulation.Enabled;
                Toggle("HitBar").IsChecked = simulation.ShowHitBar;
                Toggle("Cut").IsChecked = editor.UseCut;
                Box("CutValue").Text = Num(editor.Cut);
                internalChange = false;
            }
            Get<Grid>("Editor").Children.Clear();
            editor = null;
            Navigate(Page.Queue);
            if (apply) Changed(true);
        }
    }
}
