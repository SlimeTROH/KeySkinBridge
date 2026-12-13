using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace KeySkin
{
    internal sealed class EnvironmentIssue
    {
        public string Name { get; }
        public string Detail { get; }
        public string DownloadUrl { get; }
        public EnvironmentIssue(string name, string detail, string downloadUrl)
        {
            Name = name;
            Detail = detail;
            DownloadUrl = downloadUrl;
        }
    }

    internal sealed class EnvironmentReport
    {
        public int? NetRelease { get; set; }
        public string NetVersionLabel { get; set; }
        public bool HasSevenZipSupport { get; set; }
        public string SevenZipBackend { get; set; }
        public List<EnvironmentIssue> Missing { get; } = new List<EnvironmentIssue>();
        public bool IsOk => Missing.Count == 0;
        public string PrimaryDownloadUrl =>
            Missing.Count > 0 ? Missing[0].DownloadUrl : EnvironmentCheck.DotNetDownloadUrl;
    }

    // Pure mscorlib + Win32 environment check: must NOT statically reference WPF, Forms,
    // System.Drawing, System.IO.Compression, or .NET 4.7.2-only APIs so it can run safely
    // even on older .NET 4.0-4.7.1 or stripped Windows installations and show a native dialog.
    internal static class EnvironmentCheck
    {
        internal const int RequiredNetRelease = 461808; // .NET Framework 4.7.2
        internal const string DotNetDownloadUrl = "https://dotnet.microsoft.com/zh-cn/download/dotnet-framework/net48";
        internal const string DirectXDownloadUrl = "https://www.microsoft.com/zh-cn/download/details.aspx?id=35";

        const uint MbYesNo = 0x00000004;
        const uint MbOk = 0x00000000;
        const uint MbIconWarning = 0x00000030;
        const uint MbIconError = 0x00000010;
        const uint MbSetForeground = 0x00010000;
        const int IdYes = 6;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string fileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FreeLibrary(IntPtr module);

        internal static string FormatNetVersion(int? release)
        {
            if (!release.HasValue) return "未检测到 .NET Framework 4.5+";
            int r = release.Value;
            if (r >= 533320) return ".NET Framework 4.8.1";
            if (r >= 528040) return ".NET Framework 4.8";
            if (r >= 461808) return ".NET Framework 4.7.2";
            if (r >= 461308) return ".NET Framework 4.7.1";
            if (r >= 460798) return ".NET Framework 4.7";
            if (r >= 394802) return ".NET Framework 4.6.2";
            if (r >= 394254) return ".NET Framework 4.6.1";
            if (r >= 393295) return ".NET Framework 4.6";
            if (r >= 379893) return ".NET Framework 4.5.2";
            if (r >= 378675) return ".NET Framework 4.5.1";
            if (r >= 378389) return ".NET Framework 4.5";
            return ".NET Framework 4.0（Release " + r + "）";
        }

        internal static int? ReadNetReleaseFromRegistry()
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32)
                    .OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    if (key != null)
                    {
                        var val = key.GetValue("Release");
                        if (val is int iv) return iv;
                        if (val != null && int.TryParse(val.ToString(), out int parsed)) return parsed;
                    }
                }
            }
            catch { }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    if (key != null)
                    {
                        var val = key.GetValue("Release");
                        if (val is int iv) return iv;
                        if (val != null && int.TryParse(val.ToString(), out int parsed)) return parsed;
                    }
                }
            }
            catch { }
            return null;
        }

        static bool TryLoadAssembly(string fullName, out string reason)
        {
            try
            {
                var asm = Assembly.Load(fullName);
                reason = asm != null ? null : "程序集加载返回空";
                return asm != null;
            }
            catch (Exception ex)
            {
                reason = ex.GetBaseException().Message;
                return false;
            }
        }

        static bool TryLoadNativeDll(string dllName)
        {
            try
            {
                IntPtr h = LoadLibraryW(dllName);
                if (h == IntPtr.Zero) return false;
                FreeLibrary(h);
                return true;
            }
            catch { return false; }
        }

        static bool ProbeGdiPlus(out string reason)
        {
            try
            {
                var asm = Assembly.Load("System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");
                var bmpType = asm.GetType("System.Drawing.Bitmap", true);
                using (var bmp = (IDisposable)Activator.CreateInstance(bmpType, new object[] { 1, 1 }))
                {
                    if (bmp == null) { reason = "无法初始化 GDI+ 位图"; return false; }
                }
                reason = null;
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.GetBaseException().Message;
                return false;
            }
        }

        internal static EnvironmentReport Evaluate(
            bool requireGui,
            int? releaseOverride = null,
            bool useReleaseOverride = false,
            Func<string, bool> assemblyProbeOverride = null,
            Func<bool> gdiProbeOverride = null,
            Func<string, bool> nativeDllProbeOverride = null)
        {
            var report = new EnvironmentReport();
            int? rel = useReleaseOverride ? releaseOverride : ReadNetReleaseFromRegistry();
            report.NetRelease = rel;
            report.NetVersionLabel = FormatNetVersion(rel);

            // 1. .NET Framework 4.7.2+ (Release >= 461808)
            if (!rel.HasValue || rel.Value < RequiredNetRelease)
            {
                report.Missing.Add(new EnvironmentIssue(
                    ".NET Framework 4.7.2 或更高版本",
                    "当前环境：" + report.NetVersionLabel + "（需要 4.7.2+，推荐直接安装微软官方 .NET Framework 4.8 运行库）",
                    DotNetDownloadUrl));
            }

            // 2. Core runtime assemblies (Zip & JSON)
            var coreAssemblies = new[]
            {
                new[] { "System.IO.Compression", "System.IO.Compression, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" },
                new[] { "System.IO.Compression.FileSystem", "System.IO.Compression.FileSystem, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" },
                new[] { "System.Web.Extensions", "System.Web.Extensions, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" }
            };
            var missingCore = new List<string>();
            foreach (var item in coreAssemblies)
            {
                bool ok = assemblyProbeOverride != null
                    ? assemblyProbeOverride(item[0])
                    : TryLoadAssembly(item[1], out _);
                if (!ok) missingCore.Add(item[0]);
            }
            if (missingCore.Count > 0)
            {
                report.Missing.Add(new EnvironmentIssue(
                    ".NET 核心运行库组件缺失",
                    "缺少：" + string.Join("、", missingCore) + "（完整安装或修复 .NET Framework 4.8 即可补齐）",
                    DotNetDownloadUrl));
            }

            // 3. GDI+ image processing (System.Drawing + gdiplus.dll)
            string gdiErr = null;
            bool gdiOk = gdiProbeOverride != null ? gdiProbeOverride() : ProbeGdiPlus(out gdiErr);
            if (!gdiOk)
            {
                report.Missing.Add(new EnvironmentIssue(
                    "GDI+ 图像处理组件（System.Drawing / gdiplus.dll）",
                    string.IsNullOrWhiteSpace(gdiErr) ? "无法初始化图像编码引擎" : gdiErr,
                    DotNetDownloadUrl));
            }

            // 4. WPF desktop UI & DirectX shader compiler (GUI mode only)
            if (requireGui)
            {
                var wpfAssemblies = new[]
                {
                    new[] { "WindowsBase", "WindowsBase, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" },
                    new[] { "PresentationCore", "PresentationCore, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" },
                    new[] { "PresentationFramework", "PresentationFramework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" },
                    new[] { "System.Xaml", "System.Xaml, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" },
                    new[] { "System.Windows.Forms", "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" }
                };
                var missingWpf = new List<string>();
                foreach (var item in wpfAssemblies)
                {
                    bool ok = assemblyProbeOverride != null
                        ? assemblyProbeOverride(item[0])
                        : TryLoadAssembly(item[1], out _);
                    if (!ok) missingWpf.Add(item[0]);
                }
                if (missingWpf.Count > 0)
                {
                    report.Missing.Add(new EnvironmentIssue(
                        "WPF 桌面界面运行库组件缺失",
                        "缺少：" + string.Join("、", missingWpf) + "（请安装/修复 .NET Framework 4.8）",
                        DotNetDownloadUrl));
                }

                bool d3dOk = nativeDllProbeOverride != null
                    ? nativeDllProbeOverride("d3dcompiler_47.dll")
                    : TryLoadNativeDll("d3dcompiler_47.dll");
                if (!d3dOk)
                {
                    report.Missing.Add(new EnvironmentIssue(
                        "DirectX 图形组件（d3dcompiler_47.dll）",
                        "Windows 7 / 精简系统缺少 WPF 硬件渲染所需的 DirectX 组件（d3dcompiler_47.dll）",
                        DirectXDownloadUrl));
                }
            }

            // 5. Optional 7z decoder check (informational only; never blocks startup)
            string sysDir = Environment.SystemDirectory ?? "";
            if (File.Exists(Path.Combine(sysDir, "archiveint.dll")))
            {
                report.HasSevenZipSupport = true;
                report.SevenZipBackend = "Windows 内置 libarchive (archiveint.dll)";
            }
            else if (File.Exists(Path.Combine(sysDir, "tar.exe")))
            {
                report.HasSevenZipSupport = true;
                report.SevenZipBackend = "Windows 内置 bsdtar (tar.exe)";
            }
            else
            {
                report.HasSevenZipSupport = false;
                report.SevenZipBackend = "未检测到（普通 .zip/.msz/.msp/.osk 不受影响，仅 7z 皮肤包需手动解压）";
            }

            return report;
        }

        internal static string BuildPromptMessage(EnvironmentReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine("检测到当前电脑缺少运行 KeySkinBridge 所需的系统环境：");
            sb.AppendLine();
            for (int i = 0; i < report.Missing.Count; i++)
            {
                var item = report.Missing[i];
                sb.Append(i + 1).Append(". ").AppendLine(item.Name);
                sb.Append("   ").AppendLine(item.Detail);
            }
            sb.AppendLine();
            sb.AppendLine("官方下载地址：");
            sb.AppendLine(report.PrimaryDownloadUrl);
            if (report.Missing.Count > 1)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { report.PrimaryDownloadUrl };
                foreach (var item in report.Missing)
                {
                    if (seen.Add(item.DownloadUrl)) sb.AppendLine(item.DownloadUrl);
                }
            }
            sb.AppendLine();
            sb.Append("是否立即打开浏览器前往官方页面下载安装？");
            return sb.ToString();
        }

        internal static string FormatOsVersion()
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        string prod = key.GetValue("ProductName") as string ?? "";
                        string buildStr = key.GetValue("CurrentBuildNumber") as string ?? key.GetValue("CurrentBuild") as string ?? "";
                        string disp = key.GetValue("DisplayVersion") as string ?? key.GetValue("ReleaseId") as string ?? "";
                        if (int.TryParse(buildStr, out int build) && build >= 22000 && prod.Contains("Windows 10"))
                            prod = prod.Replace("Windows 10", "Windows 11");
                        if (!string.IsNullOrWhiteSpace(prod))
                        {
                            string ver = prod.Trim();
                            if (!string.IsNullOrWhiteSpace(disp)) ver += " " + disp.Trim();
                            if (!string.IsNullOrWhiteSpace(buildStr)) ver += " (Build " + buildStr.Trim() + ")";
                            return ver + (Environment.Is64BitOperatingSystem ? " 64位" : " 32位");
                        }
                    }
                }
            }
            catch { }
            return Environment.OSVersion + (Environment.Is64BitOperatingSystem ? " (64位)" : " (32位)");
        }

        internal static string BuildDiagnosticSummary(EnvironmentReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine("KeySkinBridge 运行环境诊断");
            sb.AppendLine("----------------------------------------");
            sb.AppendLine("操作系统：" + FormatOsVersion());
            sb.AppendLine(".NET 版本：" + report.NetVersionLabel + (report.NetRelease.HasValue ? " (Release " + report.NetRelease.Value + ")" : ""));
            sb.AppendLine("7z 皮肤支持 [可选]：" + report.SevenZipBackend);
            if (report.IsOk)
            {
                sb.AppendLine("检测结果：全部必需环境就绪，可正常运行。");
            }
            else
            {
                sb.AppendLine("检测结果：缺少以下必需环境：");
                foreach (var item in report.Missing)
                {
                    sb.AppendLine("  × " + item.Name + " — " + item.Detail);
                    sb.AppendLine("    官方下载：" + item.DownloadUrl);
                }
            }
            return sb.ToString().TrimEnd();
        }

        static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                MessageBoxW(IntPtr.Zero,
                    "无法自动启动浏览器，请手动复制以下官方地址下载安装：\n\n" + url,
                    "KeySkinBridge - 运行环境检测",
                    MbOk | MbIconWarning | MbSetForeground);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool EnsureRuntime(bool isCli)
        {
            var report = Evaluate(!isCli);
            if (report.IsOk) return true;

            if (isCli)
            {
                Console.Error.WriteLine(BuildDiagnosticSummary(report));
                return false;
            }

            int res = MessageBoxW(IntPtr.Zero,
                BuildPromptMessage(report),
                "KeySkinBridge - 缺少运行环境",
                MbYesNo | MbIconWarning | MbSetForeground);
            if (res == IdYes)
            {
                var opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in report.Missing)
                {
                    if (opened.Add(item.DownloadUrl)) OpenUrl(item.DownloadUrl);
                }
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void HandleStartupFailure(Exception ex, bool isCli)
        {
            var root = ex.GetBaseException();
            string msg = root.Message ?? ex.Message ?? "未知启动错误";
            string lower = (root.GetType().FullName + " " + msg).ToLowerInvariant();
            bool isDirectX = lower.Contains("d3d") || lower.Contains("directx") || lower.Contains("wpfgfx") || lower.Contains("milcore");
            bool isEnvError = isDirectX
                || root is DllNotFoundException
                || root is FileNotFoundException
                || root is BadImageFormatException
                || root is TypeLoadException
                || root is MissingMethodException
                || root is COMException
                || ex is TypeInitializationException;

            string url = isDirectX ? DirectXDownloadUrl : DotNetDownloadUrl;
            if (isCli)
            {
                Console.Error.WriteLine("启动失败：" + msg);
                if (isEnvError) Console.Error.WriteLine("可能缺少运行环境，请前往官方页面下载修复：" + url);
                return;
            }

            if (isEnvError)
            {
                string body = "KeySkinBridge 启动时检测到运行环境缺失或损坏：\n\n"
                    + msg + "\n\n"
                    + (isDirectX
                        ? "建议安装/修复 DirectX 运行库（含 D3DCompiler_47.dll）或更新显卡驱动：\n"
                        : "建议下载安装微软官方 .NET Framework 4.8 运行库进行修复：\n")
                    + url + "\n\n是否立即打开浏览器前往官方页面下载？";
                int res = MessageBoxW(IntPtr.Zero, body, "KeySkinBridge - 运行环境异常", MbYesNo | MbIconError | MbSetForeground);
                if (res == IdYes) OpenUrl(url);
            }
            else
            {
                MessageBoxW(IntPtr.Zero, "KeySkinBridge 启动失败：\n\n" + msg, "KeySkinBridge", MbOk | MbIconError | MbSetForeground);
            }
        }
    }
}
