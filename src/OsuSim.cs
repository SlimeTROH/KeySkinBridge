using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KeySkin
{
    // Settings for Malody V real-time osu!mania Acc / Score / PF:GR Ratio & 6-tier Judge simulation HUD
    // + native Malody V in-game skin variables (type=98).
    internal sealed class OsuSimOptions
    {
        public bool Enabled;
        public double Od = 8.0;
        public bool UseOsuOd = true;
        public bool ScoreV2 = false;
        public bool ShowRatio = true;
        public bool ShowJudgeCounts = true;
        public bool ShowJudge6 = false; // false = keep native 4-tier judge; true = swap native judge sprite to 6-tier osu! sprite while preserving 100% of original animation!
        public bool ReplaceNativeCombo = true; // true = hide native Malody combo and show osu! combo in-place; false = keep native Malody combo untouched
        public bool ShowResultCard = true; // true = show floating osu!mania result card on natural song finish (click to close / auto-clear)

        // Normalized Malody V screen coordinates: X in [0..100] (left->right), Y in [0..100] (bottom->top),
        // FontSize in % of screen height. Pivot = 5 (MiddleRight) for clean right-edge alignment.
        public double ScoreX = 96.5;
        public double ScoreY = 82.0;
        public double ScoreFontSize = 4.6;

        public double AccX = 96.5;
        public double AccY = 75.5;
        public double AccFontSize = 3.8;

        public double RatioX = 96.5;
        public double RatioY = 70.0;
        public double RatioFontSize = 2.5;

        // Real-time 6-tier judgement counter block (top row = mode badge, followed by 彩300/300/200/100/50/MISS)
        public double JudgeCntX = 95.0;
        public double JudgeCntY = 63.5;
        public double JudgeCntFontSize = 2.2;

        public OsuSimOptions Clone() => (OsuSimOptions)MemberwiseClone();

        public string SummaryText()
        {
            if (!Enabled) return "未开启（点击「实时预览与布局调整…」可开启、预览并拖动位置）";
            return string.Format(CultureInfo.InvariantCulture,
                "OD {0:0.#} · {1} · 尾判自动识别{2}{3} · Score({4:0.#}%,{5:0.#}%) Acc({6:0.#}%,{7:0.#}%)",
                Od, ScoreV2 ? "Score v2" : "Score v1",
                ShowJudgeCounts ? " · 判定计数" : "",
                ShowJudge6 ? " · 6档判定" : "",
                ScoreX, ScoreY, AccX, AccY);
        }
    }

    internal static class OsuSim
    {
        public const string VarEnable    = "Osu 实时显示 (Acc/Score)";
        public const string VarOd        = "Osu OD (0.0-10.0)";
        public const string VarUseOsuOd  = "自动读取 .osu 谱面 OD";
        public const string VarScoreV2       = "Osu Score v2";
        public const string VarShowRatio     = "显示彩黄比 (PF:GR)";
        public const string VarShowJudgeCnt  = "显示 Osu 判定计数 (彩300~Miss)";
        public const string VarJudge6        = "Osu 6档判定显示 (保留原动画)";
        public const string VarReplaceCombo  = "Osu 连击替换原连击 (隐藏原连击)";
        public const string VarResultCard    = "结算页保留 Osu 成绩卡片";
        public const string VarLnCut         = "投机取巧缩短 (px, 0=关闭)";

        public const string NodeScore    = "kb_osu_score";
        public const string NodeAcc      = "kb_osu_acc";
        public const string NodeCombo    = "kb_osu_combo";
        public const string NodeRatio    = "kb_osu_ratio";
        public const string NodeJcntHdr  = "kb_osu_c0";

        public const string LuaMarkerBegin = "-- [KeyBridge-OsuSim-Begin]";
        public const string LuaMarkerEnd   = "-- [KeyBridge-OsuSim-End]";

        static readonly string[] GradeKeys = { "300g", "300", "200", "100", "50", "0" };
        internal static readonly string[] JudgeCntLabels = { "彩300", "300", "200", "100", "50", "MISS" };
        internal static readonly string[] JudgeCntColors = { "#84F5FF", "#FFD966", "#66D9FF", "#7CFF9B", "#D696FF", "#FF7070" };

        static readonly HashSet<string> ManagedModuleNames = new HashSet<string>(StringComparer.Ordinal)
        {
            NodeScore, NodeAcc, NodeCombo, NodeRatio,
            "kb_osu_c0", "kb_osu_c1", "kb_osu_c2", "kb_osu_c3", "kb_osu_c4", "kb_osu_c5", "kb_osu_c6",
            "kb_osu_j1", "kb_osu_j2", "kb_osu_j3", "kb_osu_j4", "kb_osu_j5", "kb_osu_j6",
            VarEnable, VarOd, VarUseOsuOd, VarScoreV2, "Osu 尾判模式 (auto/on/off)", "Osu 尾判模式 (开启Turbo尾判时勾选)", VarShowRatio, VarShowJudgeCnt, "显示 Osu 判定计数 (MAX~Miss)", VarJudge6, VarReplaceCombo, "Osu 连击原地替换原连击 (隐藏原连击)", "显示 Osu 连击 (不涨长条连击)", "显示 Osu 连击 (独立显示)", "Osu 连击同步 (防长条乱加连)", VarResultCard, VarLnCut
        };

        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));
        static string Num1(double v) => Clamp(Math.Round(v * 10.0) / 10.0, 0, 10).ToString("0.0", CultureInfo.InvariantCulture);
        static string NumCut(double v) => Clamp(v, 0, 300).ToString("0.##", CultureInfo.InvariantCulture);

        static Module MakeTextNode(string name, string defaultText, string hexColor, double x, double y, double fontSizePct, int z, int pivot = 5, int align = 3)
        {
            return new Module
            {
                Usage = Usage.Custom,
                Kind = Kind.Text,
                Name = name,
                Pivot = pivot,
                X = Clamp(x, 0, 100),
                Y = Clamp(y, 0, 100),
                Alpha = 100,
                Layer = Layer.Foreground,
                Z = z,
                Slot = 8,
                Content = new Pb().Str(1, defaultText).Int(2, align).Str(3, hexColor).Real(4, Clamp(fontSizePct, 1.0, 18.0))
            };
        }

        static Module MakeHiddenSpriteHolder(string name, string fileName, int z)
        {
            // Parked offscreen at X=-500 so Unity preloads its Sprite for animation-preserving swap
            return new Module
            {
                Usage = Usage.Custom,
                Kind = Kind.Image,
                Name = name,
                Pivot = 4,
                X = -500,
                Y = 50,
                Alpha = 0,
                Layer = Layer.Foreground,
                Z = z,
                Slot = 7,
                Content = new Pb().Str(1, fileName).Real(6, 210).Real(7, 64)
            };
        }

        static Module MakeStringVar(string name, string value, int z)
        {
            return new Module
            {
                Usage = Usage.ScriptVar,
                Kind = Kind.VarString,
                Name = name,
                Pivot = 4,
                Alpha = 100,
                Layer = Layer.Foreground,
                Z = z,
                Slot = 12,
                Content = new Pb().Str(2, value ?? "")
            };
        }

        static Module MakeBoolVar(string name, bool value, int z)
        {
            return new Module
            {
                Usage = Usage.ScriptVar,
                Kind = Kind.VarBool,
                Name = name,
                Pivot = 4,
                Alpha = 100,
                Layer = Layer.Foreground,
                Z = z,
                Slot = 12,
                Content = new Pb().Int(3, value ? 1 : 0)
            };
        }

        public static Dictionary<string, byte[]> BuildDefaultJudge6Assets()
        {
            var dict = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 6; i++)
                dict["kb_osu_j" + (i + 1) + ".png"] = MalodyToOsu.RenderUniversalGradePng(GradeKeys[i]);
            return dict;
        }

        public static List<Module> BuildModules(OsuSimOptions opts, double lnCutPx, string[] judge6Files = null)
        {
            var list = new List<Module>(28);
            list.Add(MakeTextNode(NodeScore, "OSU 00000000", "#FFD966", opts.ScoreX, opts.ScoreY, opts.ScoreFontSize, 950));
            list.Add(MakeTextNode(NodeAcc,   "OSU 100.00%",  "#7CE8FF", opts.AccX,   opts.AccY,   opts.AccFontSize,   951));
            // Center-pivoted crisp 5.2% vector text placed in-place at native combo's exact center when ReplaceNativeCombo is ON (hidden offscreen when OFF)
            list.Add(MakeTextNode(NodeCombo, "0",            "#FFFFFF", 50.0,        58.0,        5.2,                952, pivot: 4, align: 2));
            list.Add(MakeTextNode(NodeRatio, "MA inf",       "#B5F2C9", opts.RatioX, opts.RatioY, opts.RatioFontSize, 953));

            // Real-time 6-tier osu! judgement breakdown block (header + 彩300/300/200/100/50/MISS)
            double jfs = Clamp(opts.JudgeCntFontSize, 1.0, 12.0);
            double jStep = Math.Max(2.2, jfs * 1.38);
            string hdrDefault = string.Format(CultureInfo.InvariantCulture, "OD{0:0.0} {1}", opts.Od, opts.ScoreV2 ? "V2" : "V1");
            list.Add(MakeTextNode(NodeJcntHdr, hdrDefault, "#B8D0D8", opts.JudgeCntX, opts.JudgeCntY, Math.Max(1.4, jfs * 0.88), 943));
            for (int i = 0; i < 6; i++)
            {
                double rowY = Clamp(opts.JudgeCntY - jStep * (i + 1), 1.0, 99.0);
                list.Add(MakeTextNode("kb_osu_c" + (i + 1), JudgeCntLabels[i] + " 0", JudgeCntColors[i], opts.JudgeCntX, rowY, jfs, 944 + i));
            }

            if (judge6Files != null && judge6Files.Length == 6)
            {
                for (int i = 0; i < 6; i++)
                    if (!string.IsNullOrEmpty(judge6Files[i]))
                        list.Add(MakeHiddenSpriteHolder("kb_osu_j" + (i + 1), judge6Files[i], 954 + i));
            }

            // Native Malody V in-game "// 皮肤变量" controls (type=98)
            // Tail Judge is auto-detected from Turbo Mode (JudgeAtEnd) at play start — no error-prone manual toggle.
            list.Add(MakeBoolVar(VarEnable,       true,                 960));
            list.Add(MakeStringVar(VarOd,         Num1(opts.Od),        961));
            list.Add(MakeBoolVar(VarUseOsuOd,     opts.UseOsuOd,        962));
            list.Add(MakeBoolVar(VarScoreV2,      opts.ScoreV2,         963));
            list.Add(MakeBoolVar(VarShowRatio,    opts.ShowRatio,       964));
            list.Add(MakeBoolVar(VarShowJudgeCnt, opts.ShowJudgeCounts,    965));
            list.Add(MakeBoolVar(VarReplaceCombo, opts.ReplaceNativeCombo, 966));
            list.Add(MakeBoolVar(VarJudge6,       opts.ShowJudge6,         967));
            list.Add(MakeBoolVar(VarResultCard,   opts.ShowResultCard,     968));
            list.Add(MakeStringVar(VarLnCut,      NumCut(lnCutPx),         969));
            return list;
        }

        // Attach to a Skin being built for Malody V (4.x -> V or osu! -> V).
        // Returns extra PNG files (kb_osu_j1..6.png) to write into the .msp archive.
        public static Dictionary<string, byte[]> AttachToSkin(Skin skin, OsuSimOptions opts, byte[][] customJudge6Pngs = null)
        {
            var extraAssets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (skin == null || opts == null || !opts.Enabled) return extraAssets;
            skin.EnableOsuSim = true;
            skin.Modules.RemoveAll(m => m.Name != null && ManagedModuleNames.Contains(m.Name));
            var files = new string[6];
            for (int i = 0; i < 6; i++)
            {
                string fn = "kb_osu_j" + (i + 1) + ".png";
                files[i] = fn;
                byte[] custom = (customJudge6Pngs != null && i < customJudge6Pngs.Length) ? customJudge6Pngs[i] : null;
                extraAssets[fn] = (custom != null && custom.Length > 0) ? custom : MalodyToOsu.RenderUniversalGradePng(GradeKeys[i]);
            }
            foreach (var m in BuildModules(opts, skin.LnCutPx, files))
                skin.Modules.Add(m);
            return extraAssets;
        }

        public static string ReadEmbeddedLua()
        {
            using (var stream = typeof(Skin).Assembly.GetManifestResourceStream("OsuSim.lua"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public static string BuildLuaBlock()
        {
            return LuaMarkerBegin + "\n" + ReadEmbeddedLua().TrimEnd() + "\n" + LuaMarkerEnd + "\n";
        }

        public static bool IsManagedRawModule(byte[] buf, int offset, int length)
        {
            try
            {
                var slice = new byte[length];
                Buffer.BlockCopy(buf, offset, slice, 0, length);
                var msg = new VMsg(slice);
                string name = msg.M(3).S(3);
                return !string.IsNullOrEmpty(name) && ManagedModuleNames.Contains(name);
            }
            catch { return false; }
        }

        public static bool TryReadFromVAsm(byte[] asmBytes, OsuSimOptions target, out double varLnCut)
        {
            varLnCut = -1;
            if (asmBytes == null || asmBytes.Length == 0 || target == null) return false;
            bool foundAny = false;
            try
            {
                var root = new VMsg(asmBytes);
                foreach (var mod in root.All(3))
                {
                    string name = mod.M(3).S(3);
                    if (string.IsNullOrEmpty(name)) continue;
                    var lay = mod.M(6);
                    var txt = mod.M(8);
                    var sv  = mod.M(12);
                    switch (name)
                    {
                        case NodeScore:
                            foundAny = true;
                            target.ScoreX = Clamp(lay.N(4, target.ScoreX), 0, 100);
                            target.ScoreY = Clamp(lay.N(5, target.ScoreY), 0, 100);
                            if (txt.N(4) > 0.5) target.ScoreFontSize = Clamp(txt.N(4), 1.0, 18.0);
                            break;
                        case NodeAcc:
                            foundAny = true;
                            target.AccX = Clamp(lay.N(4, target.AccX), 0, 100);
                            target.AccY = Clamp(lay.N(5, target.AccY), 0, 100);
                            if (txt.N(4) > 0.5) target.AccFontSize = Clamp(txt.N(4), 1.0, 18.0);
                            break;
                        case NodeRatio:
                            foundAny = true;
                            target.RatioX = Clamp(lay.N(4, target.RatioX), 0, 100);
                            target.RatioY = Clamp(lay.N(5, target.RatioY), 0, 100);
                            if (txt.N(4) > 0.5) target.RatioFontSize = Clamp(txt.N(4), 1.0, 18.0);
                            break;
                        case NodeJcntHdr:
                            foundAny = true;
                            target.JudgeCntX = Clamp(lay.N(4, target.JudgeCntX), 0, 100);
                            target.JudgeCntY = Clamp(lay.N(5, target.JudgeCntY), 0, 100);
                            break;
                        case "kb_osu_c1":
                            foundAny = true;
                            if (txt.N(4) > 0.5) target.JudgeCntFontSize = Clamp(txt.N(4), 1.0, 12.0);
                            break;
                        case VarOd:
                            foundAny = true;
                            if (double.TryParse(sv.S(2), NumberStyles.Float, CultureInfo.InvariantCulture, out double od))
                                target.Od = Clamp(od, 0, 10);
                            break;
                        case VarUseOsuOd:
                            foundAny = true;
                            target.UseOsuOd = sv.I(3) != 0;
                            break;
                        case VarScoreV2:
                            foundAny = true;
                            target.ScoreV2 = sv.I(3) != 0;
                            break;
                        case VarShowRatio:
                            foundAny = true;
                            target.ShowRatio = sv.I(3) != 0;
                            break;
                        case VarShowJudgeCnt:
                            foundAny = true;
                            target.ShowJudgeCounts = sv.I(3) != 0;
                            break;
                        case VarJudge6:
                            foundAny = true;
                            target.ShowJudge6 = sv.I(3) != 0;
                            break;
                        case VarReplaceCombo:
                        case "Osu 连击原地替换原连击 (隐藏原连击)":
                            foundAny = true;
                            target.ReplaceNativeCombo = sv.I(3) != 0;
                            break;
                        case VarResultCard:
                            foundAny = true;
                            target.ShowResultCard = sv.I(3) != 0;
                            break;
                        case VarLnCut:
                            if (double.TryParse(sv.S(2), NumberStyles.Float, CultureInfo.InvariantCulture, out double lc))
                                varLnCut = Clamp(lc, 0, 300);
                            break;
                    }
                }
            }
            catch { }
            return foundAny;
        }
    }
}
