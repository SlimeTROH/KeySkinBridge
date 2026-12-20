using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KeySkin
{
    internal static class SkinGuide
    {
        // Shared by renamed and upgraded EXEs. Never write beside the executable.
        internal static void ShowOnce(Window owner)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            ShowOnce(local, () => Show(owner));
        }

        internal static void ShowOnce(string local, Action display)
        {
            string marker = string.IsNullOrEmpty(local) ? null :
                Path.Combine(local, "KeySkinBridge", "malody-v-guide.seen");
            if (File.Exists(marker)) return;

            display();
            if (marker == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker));
                using (File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is SecurityException)
            {
                // A read-only profile must still be able to use the converter.
            }
        }

        internal static Window CreateDialog(Window owner)
        {
            var content = DesktopApp.View<Grid>("SkinGuide.xaml");
            var area = SystemParameters.WorkArea;
            var dialog = new Window
            {
                Title = "KeySkinBridge   ·   Malody V 皮肤选项",
                Owner = owner,
                Content = content,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                Width = Math.Min(492, area.Width),
                MaxHeight = area.Height,
                SizeToContent = SizeToContent.Height,
                Background = (Brush)Application.Current.Resources["Panel"]
            };
            DesktopApp.UseDarkTitleBar(dialog);
            var done = (Button)content.FindName("Done");
            done.Click += (s, e) => dialog.Close();
            dialog.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); }
            };
            return dialog;
        }

        internal static void Show(Window owner) => CreateDialog(owner).ShowDialog();
    }
}
