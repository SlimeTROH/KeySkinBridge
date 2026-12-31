using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

[assembly:AssemblyTitle("Malody & osu!mania 皮肤双向转换器")]
[assembly:AssemblyDescription("Malody 4.x ↔ Malody V ↔ osu!mania（直轨） · 支持投机取巧调整")]
[assembly:AssemblyCompany("SlimeTROH · Gemini · GPT · Anson_98")]
[assembly:AssemblyVersion("2.1.17.0")]
[assembly:AssemblyFileVersion("2.1.17.0")]
namespace KeySkin
{
    internal static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int process);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        static bool TryParseTarget(string text,out ConvertTarget target)
        {
            switch((text??"").Trim().ToLowerInvariant())
            {
                case "auto": target=ConvertTarget.Auto; return true;
                case "v": case "msp": case "malodyv": target=ConvertTarget.MalodyV; return true;
                case "4x": case "4": case "msz": case "malody4": target=ConvertTarget.Malody4; return true;
                case "osu": case "osk": case "mania": case "osumania": target=ConvertTarget.OsuMania; return true;
                case "both": case "malody": target=ConvertTarget.MalodyBoth; return true;
                case "lncut": case "same": case "cut": case "percy": target=ConvertTarget.LnCutOnly; return true;
                default: target=ConvertTarget.Auto; return false;
            }
        }
        static bool TryParseJudgeMode(string text,out JudgeMode mode)
        {
            switch((text??"").Trim().ToLowerInvariant())
            {
                case "auto": case "derive": mode=JudgeMode.AutoDerive; return true;
                case "universal": case "common": mode=JudgeMode.Universal; return true;
                case "hide300g": case "hide": mode=JudgeMode.Hide300g; return true;
                case "universal-hide300g": case "universal-hide": case "uhide": mode=JudgeMode.UniversalHide300g; return true;
                default: mode=JudgeMode.AutoDerive; return false;
            }
        }
        static bool TryParsePosArg(string text, ref double x, ref double y, ref double size, double limit = 18)
        {
            var parts = (text ?? "").Split(',');
            if (parts.Length < 2 || parts.Length > 3) return false;
            if (!double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double px) || double.IsNaN(px) || px < 0 || px > 100) return false;
            if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double py) || double.IsNaN(py) || py < 0 || py > 100) return false;
            if (parts.Length == 3)
            {
                if (!double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ps) || double.IsNaN(ps) || ps < 1 || ps > limit) return false;
                size = ps;
            }
            x = px; y = py;
            return true;
        }
        [STAThread]
        static int Main(string[] args)
        {
            if(args!=null && args.Length>0 && args[0]==UpdateInstall.Command) return UpdateInstall.Apply(args);
            bool isCli = false;
            bool checkEnvOnly = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (a != null && a.StartsWith("--", StringComparison.Ordinal))
                    {
                        isCli = true;
                        if (a == "--check-env") checkEnvOnly = true;
                    }
                }
            }
            if (checkEnvOnly)
            {
                AttachConsole(-1);
                Console.OutputEncoding = new UTF8Encoding(false);
                var rep = EnvironmentCheck.Evaluate(true);
                Console.WriteLine(EnvironmentCheck.BuildDiagnosticSummary(rep));
                return rep.IsOk ? 0 : 3;
            }
            if (isCli)
            {
                AttachConsole(-1);
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            if (!EnvironmentCheck.EnsureRuntime(isCli)) return 3;
            try
            {
                return isCli ? RunCli(args) : RunDesktop(args);
            }
            catch (Exception ex)
            {
                EnvironmentCheck.HandleStartupFailure(ex, isCli);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunDesktop(string[] args)
        {
            SetProcessDPIAware();
            return DesktopApp.Start(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunCli(string[] args)
        {
            if(args.Contains("--help"))
            { Console.WriteLine("MalodyKeyBridge.exe --convert [--to auto|v|4x|osu|both|lncut] [--judge auto|universal|hide300g|universal-hide300g] [--ln-cut 0-300] [--small-hands 40-100] [--track 中心%,总宽%] [--sudden H,W,Fade,Opacity,X,Y] [--no-auto-hud] [--osu-sim] [--hitbar] [--osu-od 0-10] [--osu-mode v1|v2|lazer] [--osu-v2] [--osu-lazer] [--osu-judge6] [--osu-combo] [--malody-judge] [--osu-judge-preset default|otya|laba|plumbum|cowson|genshin] [--osu-judge-source osu皮肤路径] [--osu-no-card] [--osu-no-hitbar] [--osu-hitbar-pos X,Y[,缩放%]] [--osu-jcnt-pos X,Y[,sz]] [--osu-score-pos X,Y[,sz]] [--osu-acc-pos X,Y[,sz]] [--osu-ratio-pos X,Y[,sz]] [--out 输出目录] [--aspect 16:9] [--stock 4.3.7目录或skin.dll] [--thickness 0-100] [--native-notes] [--check-env] 皮肤包或文件夹 [更多输入 ...]\n支持 Malody 4.x (.msz) ↔ Malody V (.msp) ↔ osu!mania (.osk/skin.ini，仅直轨)，同版本面尾缩短与 V 计分注入使用 --to lncut。小手手模式在 --to 4x 或 --to v 下使用 --small-hands 40-100。\n--osu-sim 注入实时 osu! 模拟（支持 v1 / v2 / lazer 三种规则）；--osu-judge-preset / --osu-judge-source 可指定内置预设或任意 osu! 皮肤提取 6 档判定图；--hitbar 可不开 osu! 计分单独注入 Malody 原生 3 档判定实时判定条；--check-env 输出本机运行环境诊断。"); return 0; }
                bool native=args.Contains("--native-notes");
                bool reverse=args.Contains("--reverse");
                bool explicitNoHitBar=false;
                ConvertTarget target=reverse?ConvertTarget.Malody4:ConvertTarget.Auto;
                JudgeMode judgeMode=JudgeMode.AutoDerive;
                double? lnCutPx=null;
                int? hands=null;
                TopCover cover=null;
                TrackLayout tracks=null;
                var osuSim=new OsuSimOptions();
                string output=null,stock=AdjacentStock(); var inputs=new List<string>(); int thickness=native?0:100; double aspect=16d/9;
                for(int i=0;i<args.Length;i++)
                {
                    if(args[i]=="--convert" || args[i]=="--reverse" || args[i]=="--native-notes") continue;
                    if(args[i]=="--track")
                    {
                        if(++i>=args.Length){Console.Error.WriteLine("--track 轨道中心,轨道总宽度，例如 45,40");return 2;}
                        try {tracks=TrackLayout.Parse(args[i]);}
                        catch(ArgumentException ex){Console.Error.WriteLine(ex.Message);return 2;}
                        continue;
                    }
                    if(args[i]=="--sudden")
                    {
                        if(++i>=args.Length) { Console.Error.WriteLine("--sudden 高度[,宽度,渐变,不透明度,水平位置,垂直位置]");return 2; }
                        try { cover=TopCover.Parse(args[i]); }
                        catch(ArgumentException ex) { Console.Error.WriteLine(ex.Message);return 2; }
                        continue;
                    }
                    if(args[i]=="--small-hands")
                    {
                        if(++i>=args.Length || !int.TryParse(args[i],out int pct) || pct<SmallHands.MinimumPercent || pct>100)
                        { Console.Error.WriteLine("--small-hands 需要 40 至 100 的整数。"); return 2; }
                        hands=pct; continue;
                    }
                    if(args[i]=="--no-auto-hud") { osuSim.AutoLayout=false; continue; }
                    if(args[i]=="--osu-sim") { osuSim.Enabled=true; continue; }
                    if(args[i]=="--hitbar" || args[i]=="--osu-hitbar") { osuSim.ShowHitBar=true; continue; }
                    if(args[i]=="--osu-no-card") { osuSim.Enabled=true; osuSim.ShowResultCard=false; continue; }
                    if(args[i]=="--osu-no-hitbar") { explicitNoHitBar=true; osuSim.ShowHitBar=false; continue; }
                    if(args[i]=="--osu-v2") { osuSim.Enabled=true; osuSim.ScoreMode=OsuScoreMode.ScoreV2; continue; }
                    if(args[i]=="--osu-lazer") { osuSim.Enabled=true; osuSim.ScoreMode=OsuScoreMode.Lazer; continue; }
                    if(args[i]=="--osu-mode")
                    {
                        if(++i>=args.Length) { Console.Error.WriteLine("--osu-mode 需要规则名：v1、v2 或 lazer。"); return 2; }
                        string mv=(args[i]??"").Trim().ToLowerInvariant();
                        if(mv!="v1" && mv!="v2" && mv!="lazer" && mv!="stdv1" && mv!="stdv2" && mv!="scorev1" && mv!="scorev2")
                        { Console.Error.WriteLine("--osu-mode 需要规则名：v1、v2 或 lazer。"); return 2; }
                        osuSim.Enabled=true; osuSim.ScoreMode=OsuSimOptions.ParseScoreMode(mv); continue;
                    }
                    if(args[i]=="--osu-hitbar-pos")
                    {
                        osuSim.Pinned|=16;
                        if(++i>=args.Length) { Console.Error.WriteLine("--osu-hitbar-pos 格式为 X,Y 或 X,Y,缩放%(40-250)。"); return 2; }
                        var hp=(args[i]??"").Split(',');
                        if(hp.Length<2 || hp.Length>3 ||
                            !double.TryParse(hp[0],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double hx) || double.IsNaN(hx) || hx<0 || hx>100 ||
                            !double.TryParse(hp[1],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double hy) || double.IsNaN(hy) || hy<0 || hy>100)
                        { Console.Error.WriteLine("--osu-hitbar-pos 格式为 X,Y 或 X,Y,缩放%(40-250)。"); return 2; }
                        if(hp.Length==3)
                        {
                            if(!double.TryParse(hp[2],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double hs) || double.IsNaN(hs) || hs<40 || hs>250)
                            { Console.Error.WriteLine("--osu-hitbar-pos 缩放需在 40 至 250 之间。"); return 2; }
                            osuSim.HitBarScale=hs;
                        }
                        osuSim.ShowHitBar=true; osuSim.HitBarX=hx; osuSim.HitBarY=hy; continue;
                    }
                    if(args[i]=="--osu-combo") { osuSim.Enabled=true; osuSim.ReplaceNativeCombo=true;continue; }
                    if(args[i]=="--malody-judge") { osuSim.Enabled=true;osuSim.ShowMalodyJudge=true;osuSim.ShowJudge6=false;continue; }
                    if(args[i]=="--osu-judge6") { osuSim.Enabled=true; osuSim.ShowJudge6=true;osuSim.ShowMalodyJudge=false; continue; }
                    if(args[i]=="--osu-judge-preset")
                    {
                        if(++i>=args.Length || !OsuSim.IsKnownJudgePreset(args[i]))
                        { Console.Error.WriteLine("--osu-judge-preset 支持：default、otya、laba、plumbum、cowson 或 genshin。"); return 2; }
                        osuSim.Enabled=true; osuSim.ShowJudge6=true; osuSim.ShowMalodyJudge=false; osuSim.JudgePreset=OsuSim.NormalizeJudgePreset(args[i]); continue;
                    }
                    if(args[i]=="--osu-judge-source")
                    {
                        if(++i>=args.Length || string.IsNullOrWhiteSpace(args[i]))
                        { Console.Error.WriteLine("--osu-judge-source 需要指定 osu! 皮肤路径（.osk / 文件夹 / skin.ini）。"); return 2; }
                        if(!osuSim.ImportJudge(args[i],out string jErr))
                        { Console.Error.WriteLine(jErr); return 2; }
                        osuSim.Enabled=true; osuSim.ShowJudge6=true;osuSim.ShowMalodyJudge=false; continue;
                    }
                    if(args[i]=="--osu-od")
                    {
                        if(++i>=args.Length || !double.TryParse(args[i],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double od) || double.IsNaN(od) || od < 0 || od>10)
                        { Console.Error.WriteLine("--osu-od 需要 0 至 10 的数值。"); return 2; }
                        osuSim.Enabled=true; osuSim.Od=od; continue;
                    }
                    if(args[i]=="--osu-score-pos")
                    {
                        osuSim.Pinned|=1;
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.ScoreX,ref osuSim.ScoreY,ref osuSim.ScoreFontSize))
                        { Console.Error.WriteLine("--osu-score-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--osu-acc-pos")
                    {
                        osuSim.Pinned|=2;
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.AccX,ref osuSim.AccY,ref osuSim.AccFontSize))
                        { Console.Error.WriteLine("--osu-acc-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--osu-ratio-pos")
                    {
                        osuSim.Pinned|=4;
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.RatioX,ref osuSim.RatioY,ref osuSim.RatioFontSize))
                        { Console.Error.WriteLine("--osu-ratio-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--osu-jcnt-pos")
                    {
                        osuSim.Pinned|=8;
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.JudgeCntX,ref osuSim.JudgeCntY,ref osuSim.JudgeCntFontSize,12))
                        { Console.Error.WriteLine("--osu-jcnt-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--to")
                    {
                        if(++i>=args.Length || !TryParseTarget(args[i],out target))
                        { Console.Error.WriteLine("--to 需要目标格式：auto、v、4x、osu、both 或 lncut。"); return 2; }
                        continue;
                    }
                    if(args[i]=="--judge")
                    {
                        if(++i>=args.Length || !TryParseJudgeMode(args[i],out judgeMode))
                        { Console.Error.WriteLine("--judge 需要模式：auto、universal、hide300g 或 universal-hide300g。"); return 2; }
                        continue;
                    }
                    if(args[i]=="--ln-cut")
                    {
                        if(++i>=args.Length || !double.TryParse(args[i],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double cut) || double.IsNaN(cut) || cut < 0 || cut>300)
                        { Console.Error.WriteLine("--ln-cut 需要 0 至 300 的像素值（720p 基准）。"); return 2; }
                        lnCutPx=cut; continue;
                    }
                    if(args[i]=="--stock")
                    {
                        if(++i>=args.Length) {Console.Error.WriteLine("--stock 缺少 4.x 资源库路径。"); return 2;}
                        stock=args[i];continue;
                    }
                    if(args[i]=="--aspect")
                    {
                        if(++i>=args.Length || !TryAspect(args[i],out aspect))
                        { Console.Error.WriteLine("--aspect 需要宽:高，例如 16:10 或 1920:1200。"); return 2; }
                        continue;
                    }
                    if(args[i]=="--thickness")
                    {
                        if(++i>=args.Length || !int.TryParse(args[i],out thickness) || thickness<0 || thickness>100)
                        { Console.Error.WriteLine("--thickness 需要 0 至 100 的整数。"); return 2; }
                        continue;
                    }
                    if(args[i]=="--out")
                    {
                        if(++i>=args.Length) { Console.Error.WriteLine("--out 需要输出目录。"); return 2; }
                        output=args[i]; continue;
                    }
                    if(args[i].StartsWith("--")) { Console.Error.WriteLine("未识别选项 "+args[i]); return 2; }
                    inputs.Add(args[i]);
                }
                if(osuSim.Enabled && !explicitNoHitBar) osuSim.ShowHitBar=true;
                if(inputs.Count==0) { Console.Error.WriteLine("请指定 .msz、.msp、.osk、info.asm、skin.ini 或皮肤文件夹。"); return 2; }
                int code=0;
                foreach(var f in inputs)
                {
                    try {
                        var fmt=Conversion.DetectFormat(f);
                        double factor=Conversion.Factor(fmt,target,native,args.Contains("--thickness")?(int?)thickness:null);
                        if(Conversion.Convert(f,output??Conversion.DefaultOutput(f,target,fmt),target,Console.WriteLine,factor,aspect,stock,native,judgeMode,lnCutPx,osuSim.HasAnyOutput?osuSim:null,hands,cover,tracks).Failed>0) code=1;
                    }
                    catch(Exception ex) { Console.Error.WriteLine(InputName(f)+"："+ex.Message); code=1; }
                }
            return code;
        }
        internal static string AdjacentStock()
        {
            var p=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"skin.dll");return File.Exists(p)?p:null;
        }
        internal static string InputName(string path) =>
            Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
        internal static bool TryAspect(string text,out double ratio)
        {
            ratio=0; var parts=text.Split(':'); int w,h;
            if(parts.Length!=2 || !int.TryParse(parts[0],out w) || !int.TryParse(parts[1],out h) || w<=0 || h<=0) return false;
            ratio=(double)w/h; return ratio>=0.25 && ratio<=8;
        }
    }
}
