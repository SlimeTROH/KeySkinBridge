using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace KeySkin
{
    internal static class DesktopApp
    {
        public static Stream Resource(string name) =>
            typeof(DesktopApp).Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException("缺少资源 " + name);

        public static T View<T>(string name) where T:class
        {
            using (var stream = Resource(name)) return (T)XamlReader.Load(stream);
        }

        public static Application Create()
        {
            var app = new Application();
            app.Resources = View<ResourceDictionary>("Theme.xaml");
            return app;
        }

        public static int Start(string[] files)
        {
            try
            {
                var app = Create();
                var studio = new Studio();
                var area = SystemParameters.WorkArea;
                var window = new Window
                {
                    Content = studio.Root, Title = "KeySkinBridge v"+UpdateClient.Current+"   ·   Key 皮肤转换器",
                    Background = (Brush)app.Resources["Canvas"], WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Width = Math.Min(1220,area.Width), Height = Math.Min(776,area.Height),
                    MinWidth = Math.Min(900,area.Width), MinHeight = Math.Min(560,area.Height)
                };
                UseDarkTitleBar(window);
                var updates=new UpdateDialog(window,studio);
                async void OnFirstFrame(object sender, EventArgs args)
                {
                    window.ContentRendered -= OnFirstFrame;
                    updates.Start();
                    SkinGuide.ShowOnce(window);
                    if (files.Length != 0) await studio.Add(files);
                }
                window.ContentRendered += OnFirstFrame;
                window.Closing += (s,e) => { if (studio.IsConverting) { e.Cancel = true; studio.Stop(true); } else updates.BeforeClose(); };
                return app.Run(window);
            }
            catch(Exception ex)
            {
                EnvironmentCheck.HandleStartupFailure(ex,false);
                return 1;
            }
        }

        internal static void UseDarkTitleBar(Window window)
        {
            window.SourceInitialized += (s,e) =>
            {
                // Use the native title bar so Snap, system shortcuts and resize remain available.
                try
                {
                    int dark = 1;
                    DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,20,ref dark,4);
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
            };
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        sealed class Owner : Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            public Owner(Window window) { Handle = new WindowInteropHelper(window).Handle; }
        }

        public static string Folder(Window owner, string title, string initial = null)
        {
            using(var picker = new Forms.FolderBrowserDialog { Description = title, ShowNewFolderButton = initial != null })
            {
                if (Directory.Exists(initial)) picker.SelectedPath = initial;
                return picker.ShowDialog(new Owner(owner)) == Forms.DialogResult.OK ? picker.SelectedPath : null;
            }
        }
    }

    internal abstract class Screen
    {
        public Grid Root { get; }
        protected Screen(string file) { Root = DesktopApp.View<Grid>(file); }
        protected T Get<T>(string id) where T:FrameworkElement =>
            Root.FindName(id) as T ?? throw new InvalidDataException("未找到控件 " + id);
        protected Button Btn(string id) => Get<Button>(id);
        protected TextBlock Text(string id) => Get<TextBlock>(id);
        protected TextBox Box(string id) => Get<TextBox>(id);
        protected ComboBox Select(string id) => Get<ComboBox>(id);
        protected CheckBox Toggle(string id) => Get<CheckBox>(id);
        protected bool On(string id) => Toggle(id).IsChecked == true;
        protected bool Visible(string id) => Get<FrameworkElement>(id).Visibility == Visibility.Visible;
        protected void Show(string id, bool visible) =>
            Get<FrameworkElement>(id).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        protected void Click(string id, Action action) => Btn(id).Click += (s,e) => action();
        protected Brush Color(string id) => (Brush)Application.Current.FindResource(id);
        protected static string Num(double n) => n.ToString("0.##",CultureInfo.InvariantCulture);
    }
}
