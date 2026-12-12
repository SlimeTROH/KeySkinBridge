using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly:AssemblyTitle("Malody & osu!mania 皮肤双向转换器")]
[assembly:AssemblyDescription("Malody 4.x ↔ Malody V ↔ osu!mania（直轨） · 支持投机取巧调整")]
[assembly:AssemblyCompany("SlimeTROH · Gemini · GPT · Anson_98")]
[assembly:AssemblyVersion("2.0.0.0")]
[assembly:AssemblyFileVersion("2.0.0.0")]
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
        static bool TryParsePosArg(string text, ref double x, ref double y, ref double size)
        {
            var parts = (text ?? "").Split(',');
            if (parts.Length < 2 || parts.Length > 3) return false;
            if (!double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double px) || px < 0 || px > 100) return false;
            if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double py) || py < 0 || py > 100) return false;
            if (parts.Length == 3)
            {
                if (!double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ps) || ps < 1 || ps > 18) return false;
                size = ps;
            }
            x = px; y = py;
            return true;
        }
        [STAThread]
        static int Main(string[] args)
        {
            if(args.Any(a=>a=="--convert" || a=="--reverse" || a=="--to" || a=="--judge" || a=="--ln-cut" || a=="--osu-sim" || a=="--help" || a=="--out" || a=="--native-notes"))
            {
                AttachConsole(-1);
                Console.OutputEncoding=new UTF8Encoding(false);
                if(args.Contains("--help"))
                { Console.WriteLine("MalodyKeyBridge.exe --convert [--to auto|v|4x|osu|both|lncut] [--judge auto|universal|hide300g|universal-hide300g] [--ln-cut 0-300] [--osu-sim] [--osu-od 0-10] [--osu-v2] [--osu-judge6] [--osu-score-pos X,Y[,sz]] [--osu-acc-pos X,Y[,sz]] [--osu-ratio-pos X,Y[,sz]] [--out 输出目录] [--aspect 16:9] [--stock 4.3.7目录或skin.dll] [--thickness 0-100] [--native-notes] 皮肤包或文件夹 [更多输入 ...]\n支持 Malody 4.x (.msz) ↔ Malody V (.msp) ↔ osu!mania (.osk/skin.ini，仅直轨)，以及同版本投机取巧/V 实时 osu! 模拟注入（--to lncut，仅 osu!mania 与 Malody V）。\n--osu-sim 为输出 Malody V 皮肤自动注入实时 osu! Acc/Score/彩黄比 同步显示与游戏内「// 皮肤变量」（含自动识别 Turbo 尾判与独立 note lock 状态机）。"); return 0; }
                bool native=args.Contains("--native-notes");
                bool reverse=args.Contains("--reverse");
                ConvertTarget target=reverse?ConvertTarget.Malody4:ConvertTarget.Auto;
                JudgeMode judgeMode=JudgeMode.AutoDerive;
                double? lnCutPx=null;
                var osuSim=new OsuSimOptions();
                string output=null,stock=AdjacentStock(); var inputs=new List<string>(); int thickness=native?0:100; double aspect=16d/9;
                for(int i=0;i<args.Length;i++)
                {
                    if(args[i]=="--convert" || args[i]=="--reverse" || args[i]=="--native-notes") continue;
                    if(args[i]=="--osu-sim") { osuSim.Enabled=true; continue; }
                    if(args[i]=="--osu-v2") { osuSim.Enabled=true; osuSim.ScoreV2=true; continue; }
                    if(args[i]=="--osu-judge6") { osuSim.Enabled=true; osuSim.ShowJudge6=true; continue; }
                    if(args[i]=="--osu-od")
                    {
                        if(++i>=args.Length || !double.TryParse(args[i],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double od) || od<0 || od>10)
                        { Console.Error.WriteLine("--osu-od 需要 0 至 10 的数值。"); return 2; }
                        osuSim.Enabled=true; osuSim.Od=od; continue;
                    }
                    if(args[i]=="--osu-score-pos")
                    {
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.ScoreX,ref osuSim.ScoreY,ref osuSim.ScoreFontSize))
                        { Console.Error.WriteLine("--osu-score-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--osu-acc-pos")
                    {
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.AccX,ref osuSim.AccY,ref osuSim.AccFontSize))
                        { Console.Error.WriteLine("--osu-acc-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--osu-ratio-pos")
                    {
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.RatioX,ref osuSim.RatioY,ref osuSim.RatioFontSize))
                        { Console.Error.WriteLine("--osu-ratio-pos 格式为 X,Y 或 X,Y,字号（0-100）。"); return 2; }
                        osuSim.Enabled=true; continue;
                    }
                    if(args[i]=="--osu-jcnt-pos")
                    {
                        if(++i>=args.Length || !TryParsePosArg(args[i],ref osuSim.JudgeCntX,ref osuSim.JudgeCntY,ref osuSim.JudgeCntFontSize))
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
                        if(++i>=args.Length || !double.TryParse(args[i],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double cut) || cut<0 || cut>300)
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
                if(inputs.Count==0) { Console.Error.WriteLine("请指定 .msz、.msp、.osk、info.asm、skin.ini 或皮肤文件夹。"); return 2; }
                int code=0;
                foreach(var f in inputs)
                {
                    try {
                        var fmt=Conversion.DetectFormat(f);
                        bool zeroDefault=(fmt!=SkinFormat.Malody4 || target==ConvertTarget.OsuMania) && !args.Contains("--thickness");
                        double factor=zeroDefault?0:thickness/100.0;
                        if(Conversion.Convert(f,output??Conversion.DefaultOutput(f,target),target,Console.WriteLine,factor,aspect,stock,native,judgeMode,lnCutPx,osuSim.Enabled?osuSim:null).Failed>0) code=1;
                    }
                    catch(Exception ex) { Console.Error.WriteLine(InputName(f)+"："+ex.Message); code=1; }
                }
                return code;
            }
            SetProcessDPIAware();
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args)); return 0;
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
    internal sealed class MainForm : Form
    {
        readonly ListBox files=new ListBox();
        readonly TextBox folder=new TextBox(), log=new TextBox();
        readonly Button add=new Button(),addFolder=new Button(),remove=new Button(),browse=new Button(),go=new Button(),open=new Button(),helpButton=new Button();
        readonly Label status=new Label();
        readonly ProgressBar bar=new ProgressBar();
        readonly NumericUpDown thickness=new NumericUpDown {Minimum=0,Maximum=100,Value=100,Increment=5};
        readonly ComboBox aspect=new ComboBox {DropDownStyle=ComboBoxStyle.DropDown};
        readonly ComboBox targetBox=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList};
        readonly ComboBox judgeBox=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList};
        readonly Button stockButton=new Button(); string stockPath=Program.AdjacentStock();
        readonly CheckBox nativeNotes=new CheckBox {Text="输出 Malody V 时优先用 V 原生音符（外观和滚动距离可能变化）",AutoSize=true};
        readonly CheckBox lnCutCheck=new CheckBox {Text="投机取巧（面尾缩短）",AutoSize=true};
        readonly NumericUpDown lnCutBox=new NumericUpDown {Minimum=0,Maximum=300,Value=60,Increment=5,Enabled=false};
        readonly CheckBox osuSimCheck=new CheckBox {Text="Malody V 同步显示 osu! 实时 Acc/Score（含游戏内皮肤变量与自动尾判 · 原脚本提供：Anson_98）",AutoSize=true};
        readonly Button previewButton=new Button();
        readonly Label osuSimInfo=new Label {AutoSize=true,ForeColor=Color.FromArgb(62,102,110)};
        OsuSimOptions osuSimOpts=new OsuSimOptions();
        readonly float dpiScale=1f;
        string lastFolder;
        bool running,edited,settingDefault,folderEdited;
        static readonly Color Ink=Color.FromArgb(27,37,48), Accent=Color.FromArgb(26,95,108);
        static readonly ConvertTarget[] TargetChoices={ConvertTarget.Auto,ConvertTarget.MalodyV,ConvertTarget.Malody4,ConvertTarget.OsuMania,ConvertTarget.MalodyBoth,ConvertTarget.LnCutOnly};
        static readonly JudgeMode[] JudgeChoices={JudgeMode.AutoDerive,JudgeMode.Universal,JudgeMode.Hide300g,JudgeMode.UniversalHide300g};
        int Dp(int px)=>(int)Math.Round(px*dpiScale);
        Padding DpPad(int l,int t,int r,int b)=>new Padding(Dp(l),Dp(t),Dp(r),Dp(b));
        public MainForm(string[] args)
        {
            using(var g=CreateGraphics()) dpiScale=Math.Max(1f,g.DpiX/96f);
            SuspendLayout();
            AutoScaleMode=AutoScaleMode.None;
            Text="Malody & osu!mania 皮肤双向转换器"; Font=new Font("Microsoft YaHei UI",9F);
            ForeColor=Ink; BackColor=Color.FromArgb(247,249,249);
            var wa=Screen.FromControl(this).WorkingArea;
            ClientSize=new Size(Math.Min(Dp(830),wa.Width-40),Math.Min(Dp(680),wa.Height-50));
            MinimumSize=new Size(Math.Min(Dp(740),wa.Width-40),Math.Min(Dp(560),wa.Height-50));
            StartPosition=FormStartPosition.CenterScreen;

            thickness.Width=Dp(64);
            aspect.Width=Dp(88);
            targetBox.Width=Dp(245);
            judgeBox.Width=Dp(205);
            lnCutBox.Width=Dp(64);

            var grid=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=DpPad(22,14,22,12),ColumnCount=1,RowCount=15 };
            grid.SuspendLayout();
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int row=0;row<grid.RowCount;row++)
                grid.RowStyles.Add(row==3 || row==13
                    ? new RowStyle(SizeType.Percent,row==3?36:64)
                    : new RowStyle(SizeType.AutoSize));
            Controls.Add(grid);

            var header=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label{Text="Key 皮肤双向转换",AutoSize=true,Font=new Font(Font.FontFamily,20,FontStyle.Bold),Margin=DpPad(2,0,4,2)},0,0);
            header.Controls.Add(new Label{Text="v2.0.0  ·  作者：SlimeTROH · Gemini · GPT  ·  Osu 模拟脚本：Anson_98",AutoSize=true,Anchor=AnchorStyles.Right|AnchorStyles.Bottom,Margin=DpPad(8,0,2,6),ForeColor=Color.FromArgb(88,108,114)},1,0);
            grid.Controls.Add(header,0,0);

            grid.Controls.Add(new Label{Text="Malody 4.x (.msz)  ↔  Malody V (.msp)  ↔  osu!mania (.osk · 仅直轨)   ·   支持同版本投机取巧调整",AutoSize=true,Margin=DpPad(2,0,2,8),ForeColor=Color.FromArgb(71,89,95)},0,1);

            var pick=FlowRow();
            ButtonStyle(add,"添加皮肤包…");ButtonStyle(addFolder,"添加文件夹…");ButtonStyle(remove,"移除选中");
            AddRowItem(pick,add,0,2,6,2);
            AddRowItem(pick,addFolder,0,2,6,2);
            AddRowItem(pick,remove,0,2,10,2);
            AddRowItem(pick,new Label{Text="也可以拖入 .msz / .msp / .osk / skin.ini 或文件夹",AutoSize=true,ForeColor=Color.DimGray},0,2,0,2);
            grid.Controls.Add(pick,0,2);

            files.Dock=DockStyle.Fill; files.IntegralHeight=false; files.HorizontalScrollbar=true; files.SelectionMode=SelectionMode.MultiExtended;
            files.BorderStyle=BorderStyle.FixedSingle; files.MinimumSize=new Size(0,Dp(88)); files.Margin=DpPad(2,4,2,6);
            grid.Controls.Add(files,0,3);

            var targetRow=FlowRow();
            AddRowItem(targetRow,new Label{Text="目标格式",AutoSize=true},2,2,6,2);
            targetBox.Items.AddRange(new object[]{
                "自动识别（4.x↔V · osu!→4.x+V）",
                "转为 Malody V (.msp)",
                "转为 Malody 4.x (.msz)",
                "转为 osu!mania (.osk · 仅直轨)",
                "转为 Malody 4.x + V 双版本",
                "仅调整投机取巧（仅 osu! / Malody V）"
            });
            targetBox.SelectedIndex=0;
            targetBox.SelectedIndexChanged+=(s,e)=>UpdateInput();
            AddRowItem(targetRow,targetBox,0,2,14,2);
            AddRowItem(targetRow,new Label{Text="判定映射",AutoSize=true},0,2,6,2);
            judgeBox.Items.AddRange(new object[]{
                "原皮派生 6 档（推荐）",
                "通用清晰 6 档判定",
                "原皮隐藏 300g",
                "通用清晰判定（隐藏 300g）"
            });
            judgeBox.SelectedIndex=0;
            AddRowItem(targetRow,judgeBox,0,2,0,2);
            grid.Controls.Add(targetRow,0,4);

            grid.Controls.Add(new Label{Text="输出位置",AutoSize=true,Margin=DpPad(2,4,2,2)},0,5);

            var location=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=2,RowCount=1,Dock=DockStyle.Fill,Margin=DpPad(0,0,0,4)};
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            folder.Anchor=AnchorStyles.Left|AnchorStyles.Right; folder.Margin=DpPad(2,3,8,3); ButtonStyle(browse,"更改…"); browse.Anchor=AnchorStyles.Left; browse.Margin=DpPad(0,2,2,2);
            folder.TextChanged+=(s,e)=>{ if(!settingDefault) folderEdited=true; };
            location.Controls.Add(folder,0,0); location.Controls.Add(browse,1,0);
            grid.Controls.Add(location,0,6);

            var projection=FlowRow();
            AddRowItem(projection,new Label {Text="游玩窗口比例",AutoSize=true},2,2,6,2);
            aspect.Items.AddRange(new object[]{"16:9","16:10","4:3","21:9","3:2","5:4","9:16"});aspect.SelectedIndex=0;
            AddRowItem(projection,aspect,0,2,12,2);
            AddRowItem(projection,new Label {Text="V 的 3D 音符厚度补偿",AutoSize=true},0,2,6,2);
            AddRowItem(projection,thickness,0,2,4,2);
            AddRowItem(projection,new Label {Text="%　与游戏内的设置一致",AutoSize=true,ForeColor=Color.DimGray},0,2,0,2);
            grid.Controls.Add(projection,0,7);

            nativeNotes.Margin=DpPad(4,3,3,2);
            grid.Controls.Add(nativeNotes,0,8);

            var lnCutRow=FlowRow();
            AddRowItem(lnCutRow,lnCutCheck,4,2,6,2);
            AddRowItem(lnCutRow,lnCutBox,0,2,4,2);
            AddRowItem(lnCutRow,new Label {Text="px（720p · V 与 osu!）",AutoSize=true,ForeColor=Color.DimGray},0,2,10,2);
            ButtonStyle(previewButton,"实时预览与布局调整…");
            previewButton.ForeColor=Accent; previewButton.FlatAppearance.BorderColor=Accent;
            AddRowItem(lnCutRow,previewButton,0,2,0,2);
            grid.Controls.Add(lnCutRow,0,9);

            var osuSimRow=FlowRow();
            AddRowItem(osuSimRow,osuSimCheck,4,2,4,1);
            grid.Controls.Add(osuSimRow,0,10);

            osuSimInfo.Margin=DpPad(22,0,2,4);
            osuSimInfo.Text=osuSimOpts.SummaryText();
            grid.Controls.Add(osuSimInfo,0,11);

            osuSimCheck.CheckedChanged+=(s,e)=>{ osuSimOpts.Enabled=osuSimCheck.Checked; osuSimInfo.Text=osuSimOpts.SummaryText(); };
            previewButton.Click+=(s,e)=>OpenPreviewDialog();
            lnCutCheck.CheckedChanged+=(s,e)=>{ lnCutBox.Enabled=(lnCutCheck.Checked || SelectedTarget()==ConvertTarget.LnCutOnly) && !running; };
            lnCutBox.ValueChanged+=(s,e)=>{ if(SelectedTarget()==ConvertTarget.LnCutOnly) UpdateInput(); };
            thickness.ValueChanged+=(s,e)=>{ if(!settingDefault) edited=true; };
            nativeNotes.CheckedChanged+=(s,e)=>{
                if(edited) return;
                settingDefault=true;
                thickness.Value=nativeNotes.Checked || OnlyV() || SelectedTarget()==ConvertTarget.OsuMania?0:100;
                settingDefault=false;
            };

            var actions=FlowRow();
            actions.Margin=DpPad(0,2,0,4);
            ButtonStyle(go,"开始转换"); go.ForeColor=Color.White;
            go.EnabledChanged+=(s,e)=>{
                var bg=go.Enabled?Accent:Color.FromArgb(148,176,182);
                go.BackColor=bg; go.FlatAppearance.BorderColor=bg;
            };
            ButtonStyle(open,"打开输出目录");open.Enabled=false;go.Enabled=false;
            go.BackColor=Color.FromArgb(148,176,182); go.FlatAppearance.BorderColor=go.BackColor;
            ButtonStyle(stockButton,stockPath==null?"选择 4.x 资源库（可选）…":"已选 4.x 资源库…");
            ButtonStyle(helpButton,"使用说明…");
            AddRowItem(actions,go,2,2,8,2);
            AddRowItem(actions,open,0,2,8,2);
            AddRowItem(actions,stockButton,0,2,8,2);
            AddRowItem(actions,helpButton,0,2,0,2);
            grid.Controls.Add(actions,0,12);
            helpButton.Click+=(s,e)=>ShowManual();
            stockButton.Click+=(s,e)=>{using(var d=new OpenFileDialog{Title="请选择旧版 Malody 安装目录里的 skin.dll",Filter="Malody 4 资源库|skin.dll"})
              if(d.ShowDialog(this)==DialogResult.OK){stockPath=d.FileName;stockButton.Text="已选 4.x 资源库…";status.Text="资源库："+stockPath;}};

            log.Multiline=true;log.ReadOnly=true;log.WordWrap=false;log.ScrollBars=ScrollBars.Both;log.Dock=DockStyle.Fill;log.BackColor=Color.White;
            log.BorderStyle=BorderStyle.FixedSingle;log.MinimumSize=new Size(0,Dp(108));log.Margin=DpPad(2,2,2,4);
            grid.Controls.Add(log,0,13);

            var foot=new TableLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=DpPad(0,2,0,0)};
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));foot.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,Dp(130)));
            status.AutoSize=true;status.Dock=DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;status.Text="请选择 Malody 4.x、Malody V 或 osu!mania 皮肤。";
            bar.Anchor=AnchorStyles.Left|AnchorStyles.Right;bar.Height=Dp(14);
            foot.Controls.Add(status,0,0);foot.Controls.Add(bar,1,0);
            grid.Controls.Add(foot,0,14);

            add.Click+=(s,e)=>{using(var d=new OpenFileDialog{Title="选择 Malody 或 osu!mania 皮肤",Filter="全部支持的皮肤|*.msz;*.msp;*.osk;*.zip;info.asm;skin.ini|osu!mania|*.osk;skin.ini|Malody V|*.msp;info.asm|Malody 4.x|*.msz|所有文件|*.*",Multiselect=true})if(d.ShowDialog(this)==DialogResult.OK) Add(d.FileNames);};
            addFolder.Click+=(s,e)=>{using(var d=new FolderBrowserDialog{Description="选择一个 Malody 4.x、Malody V 或 osu!mania 皮肤文件夹",ShowNewFolderButton=false})
                if(d.ShowDialog(this)==DialogResult.OK) Add(new[]{d.SelectedPath});};
            remove.Click+=(s,e)=>{foreach(var f in files.SelectedItems.Cast<string>().ToArray()) files.Items.Remove(f);UpdateInput();};
            browse.Click+=(s,e)=>{using(var d=new FolderBrowserDialog{Description="选择皮肤包输出目录",SelectedPath=Directory.Exists(folder.Text)?folder.Text:""})if(d.ShowDialog(this)==DialogResult.OK){folderEdited=true;folder.Text=d.SelectedPath;}};
            go.Click+=async(s,e)=>await Run();
            open.Click+=(s,e)=>{if(Directory.Exists(lastFolder)) Process.Start(new ProcessStartInfo("explorer.exe","\""+lastFolder+"\""){UseShellExecute=true});};
            AllowDrop=true;DragEnter+=(s,e)=>{if(!running && e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
            DragDrop+=(s,e)=>{if(!running)Add((string[])e.Data.GetData(DataFormats.FileDrop));};
            FormClosing+=(s,e)=>{if(running){e.Cancel=true;status.Text="正在写入皮肤包，结束后即可关闭。";}};
            Shown+=(s,e)=>Add(args);
            grid.ResumeLayout(true);
            ResumeLayout(true);
        }
        ConvertTarget SelectedTarget()=>targetBox.SelectedIndex>=0 && targetBox.SelectedIndex<TargetChoices.Length?TargetChoices[targetBox.SelectedIndex]:ConvertTarget.Auto;
        JudgeMode SelectedJudgeMode()=>judgeBox.SelectedIndex>=0 && judgeBox.SelectedIndex<JudgeChoices.Length?JudgeChoices[judgeBox.SelectedIndex]:JudgeMode.AutoDerive;
        bool InvolvesOsu()=>SelectedTarget()==ConvertTarget.OsuMania || files.Items.Count==0 || files.Items.Cast<string>().Any(f=>Conversion.DetectFormat(f)==SkinFormat.OsuMania);
        static FlowLayoutPanel FlowRow()
        {
            return new FlowLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty,Padding=Padding.Empty};
        }
        void AddRowItem(FlowLayoutPanel row,Control ctrl,int l,int t,int r,int b)
        {
            ctrl.Anchor=AnchorStyles.Left;
            ctrl.Margin=DpPad(l,t,r,b);
            row.Controls.Add(ctrl);
        }
        void ButtonStyle(Button b,string caption)
        {
            b.Text=caption;
            b.AutoSize=true;
            b.AutoSizeMode=AutoSizeMode.GrowAndShrink;
            b.Padding=DpPad(8,2,8,2);
            b.FlatStyle=FlatStyle.Flat;
            b.BackColor=Color.White;
            b.FlatAppearance.BorderColor=Color.FromArgb(182,195,197);
        }
        void Add(IEnumerable<string> paths)
        {
            foreach(var f in paths.Where(f=>Directory.Exists(f) || File.Exists(f) &&
                (Path.GetExtension(f).Equals(".msz",StringComparison.OrdinalIgnoreCase)
                ||Path.GetExtension(f).Equals(".zip",StringComparison.OrdinalIgnoreCase)
                ||Path.GetExtension(f).Equals(".msp",StringComparison.OrdinalIgnoreCase)
                ||Path.GetExtension(f).Equals(".osk",StringComparison.OrdinalIgnoreCase)
                ||Path.GetFileName(f).Equals("info.asm",StringComparison.OrdinalIgnoreCase)
                ||Path.GetFileName(f).Equals("skin.ini",StringComparison.OrdinalIgnoreCase))))
                if(!files.Items.Contains(f)) files.Items.Add(f);
            UpdateInput();
        }
        bool OnlyV()=>files.Items.Count>0 && files.Items.Cast<string>().All(f=>Conversion.DetectFormat(f)==SkinFormat.MalodyV);
        void UpdateInput()
        {
            var tgt=SelectedTarget();
            bool onlyV=OnlyV();
            bool toOsu=tgt==ConvertTarget.OsuMania;
            bool lnOnly=tgt==ConvertTarget.LnCutOnly;
            if(!folderEdited && files.Items.Count>0)
            {
                settingDefault=true;
                folder.Text=Conversion.DefaultOutput((string)files.Items[0],tgt);
                settingDefault=false;
            }
            if(lnOnly) lnCutCheck.Checked=true;
            lnCutCheck.Enabled=!lnOnly && !running;
            lnCutBox.Enabled=(lnOnly || lnCutCheck.Checked) && !running;
            nativeNotes.Enabled=!lnOnly && !onlyV && !toOsu && tgt!=ConvertTarget.Malody4;
            judgeBox.Enabled=!lnOnly && InvolvesOsu();
            thickness.Enabled=!lnOnly && !running;
            stockButton.Enabled=!onlyV;
            if(!edited)
            {
                settingDefault=true;
                thickness.Value=lnOnly || onlyV || toOsu || nativeNotes.Checked?0:100;
                settingDefault=false;
            }
            if(files.Items.Count==0) status.Text=lnOnly?"请选择 osu!mania 或 Malody V 皮肤：将保持原版本按 "+lnCutBox.Value+" px 调整投机取巧。":"请选择 Malody 4.x、Malody V 或 osu!mania 皮肤。";
            else if(lnOnly) status.Text="已选择 "+files.Items.Count+" 项，将保持原版本调整投机取巧为 "+lnCutBox.Value+" px（仅 osu! / V，设为 0 可取消缩短）。";
            else if(toOsu) status.Text="已选择 "+files.Items.Count+" 项，将按 2D 直轨校验并导出 osu!mania (.osk)。";
            else if(tgt==ConvertTarget.Malody4) status.Text="已选择 "+files.Items.Count+" 项，将生成 Malody 4.x (.msz)。";
            else if(tgt==ConvertTarget.MalodyV) status.Text="已选择 "+files.Items.Count+" 项，将生成 Malody V (.msp)。";
            else if(tgt==ConvertTarget.MalodyBoth) status.Text="已选择 "+files.Items.Count+" 项，将同时生成 4.x (.msz) 与 V (.msp)。";
            else status.Text="已选择 "+files.Items.Count+" 项"+(onlyV?"，将生成 4.x 的 .msz。":"，按输入格式自动转换。");
            go.Enabled=files.Items.Count>0;
        }
        async Task Run()
        {
            var inputs=files.Items.Cast<string>().ToArray();
            string dest;
            if(!Program.TryAspect(aspect.Text,out var sourceAspect)) { status.Text="窗口比例请填宽:高，例如 16:10。";return; }
            try { dest=Path.GetFullPath(folder.Text.Trim()); }
            catch(Exception ex) { status.Text="输出目录无效。"; log.Text=ex.Message;return; }
            running=true; SetControls(false);log.Clear();bar.Style=ProgressBarStyle.Marquee;status.Text="正在转换…";
            int done=0,failed=0;
            double compensation=(double)thickness.Value/100;
            bool native=nativeNotes.Checked;
            bool useDefaults=!edited;
            var tgt=SelectedTarget();
            var jMode=SelectedJudgeMode();
            double? lnCut=(tgt==ConvertTarget.LnCutOnly || lnCutCheck.Checked)?(double?)lnCutBox.Value:null;
            var simSnapshot=osuSimOpts.Enabled?osuSimOpts.Clone():null;
            var progress=new Progress<string>(s=>log.AppendText(s+Environment.NewLine));
            Action<string> report=((IProgress<string>)progress).Report;
            try
            {
                await Task.Run(()=>{
                    foreach(var file in inputs)
                    {
                        try
                        {
                            var fmt=Conversion.DetectFormat(file);
                            bool zeroDef=useDefaults && (fmt!=SkinFormat.Malody4 || tgt==ConvertTarget.OsuMania);
                            var result=Conversion.Convert(file,dest,tgt,report,zeroDef?0:compensation,sourceAspect,stockPath,native,jMode,lnCut,simSnapshot);
                            done+=result.Files.Count; failed+=result.Failed;
                        }
                        catch(Exception e) { failed++;report("失败  "+Program.InputName(file)+"　"+e.Message); }
                    }
                });
                if(done>0) lastFolder=dest;
                status.Text="生成 "+done+" 个皮肤包"+
                    (failed>0?"，"+failed+" 项失败":"")+"。";
            }
            finally { running=false;SetControls(true);bar.Style=ProgressBarStyle.Blocks;bar.Value=done>0?100:0; }
        }
        void SetControls(bool enabled)
        { var tgt=SelectedTarget();
          bool lnOnly=tgt==ConvertTarget.LnCutOnly;
          add.Enabled=addFolder.Enabled=remove.Enabled=browse.Enabled=folder.Enabled=aspect.Enabled=targetBox.Enabled=go.Enabled=enabled;
          thickness.Enabled=enabled && !lnOnly;
          lnCutCheck.Enabled=enabled && !lnOnly;
          lnCutBox.Enabled=enabled && (lnOnly || lnCutCheck.Checked);
          osuSimCheck.Enabled=enabled && tgt!=ConvertTarget.Malody4 && tgt!=ConvertTarget.OsuMania;
          previewButton.Enabled=enabled;
          judgeBox.Enabled=enabled && !lnOnly && InvolvesOsu();
          stockButton.Enabled=enabled && !OnlyV();
          nativeNotes.Enabled=enabled && !lnOnly && !OnlyV() && tgt!=ConvertTarget.OsuMania && tgt!=ConvertTarget.Malody4;
          open.Enabled=enabled && Directory.Exists(lastFolder); }
        void OpenPreviewDialog()
        {
            string selected = files.SelectedItem as string ?? (files.Items.Count > 0 ? (string)files.Items[0] : null);
            if (!Program.TryAspect(aspect.Text, out double ar)) ar = 16d / 9;
            bool forceLn = SelectedTarget() == ConvertTarget.LnCutOnly;
            using (var dlg = new PreviewForm(selected, ar, stockPath, lnCutCheck.Checked, (double)lnCutBox.Value, forceLn, osuSimOpts))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (!forceLn) lnCutCheck.Checked = dlg.LnCutEnabled;
                    lnCutBox.Value = (decimal)Math.Max(0, Math.Min(300, Math.Round(dlg.LnCutPx)));
                    osuSimOpts = dlg.ResultOsuSim;
                    osuSimCheck.Checked = osuSimOpts.Enabled;
                    osuSimInfo.Text = osuSimOpts.SummaryText();
                    UpdateInput();
                }
            }
        }
        void ShowManual()
        {
            string text;
            using(var stream=typeof(MainForm).Assembly.GetManifestResourceStream("Manual.txt"))
            using(var reader=stream!=null?new StreamReader(stream,Encoding.UTF8):null)
                text=reader!=null?reader.ReadToEnd():"未找到内置说明文档。";
            var wa=Screen.FromControl(this).WorkingArea;
            using(var dlg=new Form{
                AutoScaleMode=AutoScaleMode.None,
                Text="使用说明 — Malody & osu!mania 皮肤双向转换器 v2.0.0",
                Font=Font,ForeColor=Ink,BackColor=BackColor,
                ClientSize=new Size(Math.Min(Dp(760),wa.Width-60),Math.Min(Dp(580),wa.Height-60)),
                MinimumSize=new Size(Dp(560),Dp(420)),
                StartPosition=FormStartPosition.CenterParent,
                ShowInTaskbar=false,KeyPreview=true
            })
            {
                var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=DpPad(16,14,16,12),ColumnCount=1,RowCount=2};
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var box=new TextBox{
                    Multiline=true,ReadOnly=true,WordWrap=true,ScrollBars=ScrollBars.Vertical,
                    Dock=DockStyle.Fill,BackColor=Color.White,ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle,
                    Font=new Font("Microsoft YaHei UI",9.5F),Text=text.Replace("\r\n","\n").Replace("\n",Environment.NewLine)
                };
                box.Select(0,0);
                var barRow=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=DpPad(0,10,0,0)};
                barRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                barRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                barRow.Controls.Add(new Label{Text="作者：SlimeTROH · Gemini · GPT  ·  Osu 模拟脚本提供：Anson_98   ·   按 Esc 可快速关闭",AutoSize=true,Anchor=AnchorStyles.Left|AnchorStyles.Bottom,ForeColor=Color.DimGray,Margin=DpPad(2,0,0,5)},0,0);
                var closeBtn=new Button(); ButtonStyle(closeBtn,"关闭");
                closeBtn.BackColor=Accent; closeBtn.ForeColor=Color.White; closeBtn.FlatAppearance.BorderColor=Accent;
                closeBtn.Click+=(s,e)=>dlg.Close();
                barRow.Controls.Add(closeBtn,1,0);
                layout.Controls.Add(box,0,0);
                layout.Controls.Add(barRow,0,1);
                dlg.Controls.Add(layout);
                dlg.KeyDown+=(s,e)=>{ if(e.KeyCode==Keys.Escape) dlg.Close(); };
                dlg.ShowDialog(this);
            }
        }
    }
}
