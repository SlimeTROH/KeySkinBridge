using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace KeySkin
{
    internal enum OsuScoreMode
    {
        ScoreV1 = 0,
        ScoreV2 = 1,
        Lazer   = 2
    }

    // Settings for Malody V real-time osu!mania Acc / Score / PF:GR Ratio, Hit Error Bar & 6-tier Judge simulation HUD
    // + native Malody V in-game skin variables (type=98).
    internal sealed class OsuSimOptions
    {
        public bool Enabled;
        public double Od = 8.0;
        public bool UseOsuOd = true;
        public OsuScoreMode ScoreMode = OsuScoreMode.ScoreV1;
        public bool ShowRatio = true;
        public bool ShowJudgeCounts = true;
        public bool ShowJudge6 = false; // false = keep native 4-tier judge; true = swap native judge sprite to 6-tier osu! sprite while preserving 100% of original animation!
        public bool ReplaceNativeCombo = true; // true = hide native Malody combo and show osu! combo in-place; false = keep native Malody combo untouched
        public bool ShowResultCard = true; // true = show floating osu!mania result card on natural song finish (click to close / auto-clear)
        public bool ShowHitBar = false; // true = show centered osu!-style real-time Hit Error Bar (standalone uses Malody Judge A-E; with OsuSim uses osu! OD)
        public string JudgePreset = "default"; // Built-in 6-tier judge icon preset: default | otya | laba | plumbum | cowson | genshin
        // Snapshot the six imported images with the settings. A multi-K batch and
        // its preview share these immutable PNGs, never a file handle or a global path cache.
        public string JudgeSourcePath { get; private set; } = "";
        internal byte[][] JudgeSource { get; private set; }
        internal string JudgeSourceLabel { get; private set; }
        public void ClearJudge()
        {
            JudgeSourcePath = "";
            JudgeSource = null;
            JudgeSourceLabel = null;
        }
        public bool ImportJudge(string path, out string error)
        {
            if (!OsuSim.TryExtractJudge6FromOsuSkin(path, out var images, out var name, out var count, out error)) return false;
            JudgeSourcePath = Path.GetFullPath(path.Trim());
            JudgeSource = images;
            JudgeSourceLabel = name + "（" + count + "/6 档）";
            return true;
        }
        public bool HasAnyOutput => Enabled || ShowHitBar;
        public bool HasExplicitJudgeOverride =>
            !string.IsNullOrWhiteSpace(JudgeSourcePath) ||
            (!string.IsNullOrEmpty(JudgePreset) && !JudgePreset.Equals("default", StringComparison.OrdinalIgnoreCase));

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

        // Real-time osu!-style Hit Error Bar (center-pivoted, scale in % [40..250])
        public double HitBarX = 50.0;
        public double HitBarY = 28.0;
        public double HitBarScale = 100.0;

        public string ModeDisplayName => ScoreMode == OsuScoreMode.Lazer ? "osu!lazer" : ScoreMode == OsuScoreMode.ScoreV2 ? "Score v2" : "Score v1";
        public string ModeBadge => ScoreMode == OsuScoreMode.Lazer ? "Lazer" : ScoreMode == OsuScoreMode.ScoreV2 ? "V2" : "V1";
        public string ModeVarValue => ScoreMode == OsuScoreMode.Lazer ? "lazer" : ScoreMode == OsuScoreMode.ScoreV2 ? "v2" : "v1";

        public static OsuScoreMode ParseScoreMode(string raw)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "lazer": case "osulazer": case "osu!lazer": case "l": return OsuScoreMode.Lazer;
                case "v2": case "2": case "stdv2": case "scorev2": case "sv2": case "osu stdv2": return OsuScoreMode.ScoreV2;
                default: return OsuScoreMode.ScoreV1;
            }
        }

        public OsuSimOptions Clone() => (OsuSimOptions)MemberwiseClone();

        public string SummaryText()
        {
            if (!HasAnyOutput) return "未开启";
            if (!Enabled)
                return string.Format(CultureInfo.InvariantCulture,
                    "独立实时判定条（Malody 判定 · 缩放 {0:0}% · 位置 {1:0.#}%,{2:0.#}%）",
                    HitBarScale, HitBarX, HitBarY);
            return string.Format(CultureInfo.InvariantCulture,
                "OD {0:0.#} · {1} · 尾判自动识别{2}{3}{4} · Score({5:0.#}%,{6:0.#}%) Acc({7:0.#}%,{8:0.#}%)",
                Od, ModeDisplayName,
                ShowJudgeCounts ? " · 判定计数" : "",
                ShowHitBar ? " · 判定条" : "",
                ShowJudge6 ? " · 6档判定" : "",
                ScoreX, ScoreY, AccX, AccY);
        }
    }

    internal static class OsuSim
    {
        public const string VarEnable        = "Osu 实时显示 (Acc/Score)";
        public const string VarOd            = "Osu OD (0.0-10.0)";
        public const string VarUseOsuOd      = "自动读取 .osu 谱面 OD";
        public const string VarScoreMode     = "Osu 计分规则 (v1/v2/lazer)";
        public const string VarScoreV2       = "Osu Score v2";
        public const string VarShowRatio     = "显示彩黄比 (PF:GR)";
        public const string VarShowJudgeCnt  = "显示 Osu 判定计数 (彩300~Miss)";
        public const string VarJudge6        = "Osu 6档判定显示 (保留原动画)";
        public const string VarReplaceCombo  = "Osu 连击替换原连击 (隐藏原连击)";
        public const string VarResultCard    = "结算页保留 Osu 成绩卡片";
        public const string VarShowHitBar    = "显示实时判定条 (Hit Error Bar)";
        public const string VarHitBarScale   = "实时判定条缩放 (%, 40-250)";
        public const string VarLnCut         = "投机取巧缩短 (px, 0=关闭)";

        public const string NodeScore    = "kb_osu_score";
        public const string NodeAcc      = "kb_osu_acc";
        public const string NodeCombo    = "kb_osu_combo";
        public const string NodeRatio    = "kb_osu_ratio";
        public const string NodeJcntHdr  = "kb_osu_c0";
        public const string NodeHitBar   = "kb_osu_hitbar";

        public const string LuaMarkerBegin = "-- [KeyBridge-OsuSim-Begin]";
        public const string LuaMarkerEnd   = "-- [KeyBridge-OsuSim-End]";

        static readonly string[] GradeKeys = { "300g", "300", "200", "100", "50", "0" };
        static readonly string[] OsuIniGradeKeys = { "Hit300g", "Hit300", "Hit200", "Hit100", "Hit50", "Hit0" };
        static readonly string[] OsuDefGradeNames = { "mania-hit300g", "mania-hit300", "mania-hit200", "mania-hit100", "mania-hit50", "mania-hit0" };
        internal static readonly string[] JudgeCntLabels = { "彩300", "300", "200", "100", "50", "MISS" };
        internal static readonly string[] JudgeCntColors = { "#84F5FF", "#FFD966", "#66D9FF", "#7CFF9B", "#D696FF", "#FF7070" };

        internal sealed class JudgePresetInfo
        {
            public readonly string Id, Name;
            public JudgePresetInfo(string id, string name) { Id = id; Name = name; }
        }

        internal static readonly JudgePresetInfo[] JudgePresets = new[]
        {
            new JudgePresetInfo("default", "内置默认 (数字 300 / 200)"),
            new JudgePresetInfo("otya",    "霓虹虹光 (PERFECT)"),
            new JudgePresetInfo("laba",    "街机霓虹 (FLAWLESS!!)"),
            new JudgePresetInfo("plumbum", "经典 O2Jam (KOOL)"),
            new JudgePresetInfo("cowson",  "颜文字 (>W<)"),
            new JudgePresetInfo("genshin", "星芒中文 (完美)"),
        };

        static readonly Dictionary<string, byte[][]> PresetPngCache = new Dictionary<string, byte[][]>(StringComparer.OrdinalIgnoreCase);

        public static string NormalizeJudgePreset(string id)
        {
            string s = (id ?? "").Trim().ToLowerInvariant();
            foreach (var p in JudgePresets)
                if (p.Id == s) return p.Id;
            return "default";
        }

        public static bool IsKnownJudgePreset(string id)
        {
            string s = (id ?? "").Trim().ToLowerInvariant();
            foreach (var p in JudgePresets)
                if (p.Id == s) return true;
            return false;
        }

        public static byte[][] LoadPresetJudge6Pngs(string presetId)
        {
            string id = NormalizeJudgePreset(presetId);
            lock (PresetPngCache)
            {
                if (PresetPngCache.TryGetValue(id, out var cached)) return cached;
                var imgs = new byte[6][];
                if (id != "default")
                {
                    try
                    {
                        using (var stream = typeof(Skin).Assembly.GetManifestResourceStream("OsuJudgePresets.zip"))
                        {
                            if (stream != null)
                            {
                                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                                {
                                    for (int i = 0; i < 6; i++)
                                    {
                                        var entry = zip.GetEntry(id + "/j" + (i + 1) + ".png");
                                        if (entry == null) continue;
                                        using (var es = entry.Open())
                                        using (var ms = new MemoryStream())
                                        {
                                            es.CopyTo(ms);
                                            imgs[i] = ms.ToArray();
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
                for (int i = 0; i < 6; i++)
                    if (imgs[i] == null || imgs[i].Length == 0)
                        imgs[i] = MalodyToOsu.RenderUniversalGradePng(GradeKeys[i]);
                PresetPngCache[id] = imgs;
                return imgs;
            }
        }

        public static bool TryExtractJudge6FromOsuSkin(string path, out byte[][] pngs, out string skinName, out int foundCount, out string error)
        {
            pngs = new byte[6][];
            skinName = "";
            foundCount = 0;
            error = null;
            if (string.IsNullOrWhiteSpace(path)) { error = "未指定 osu! 皮肤路径。"; return false; }
            try
            {
                string full = Path.GetFullPath(path.Trim());
                if (File.Exists(full) && Path.GetFileName(full).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))
                    full = Path.GetDirectoryName(full);
                if (!File.Exists(full) && !Directory.Exists(full))
                {
                    error = "找不到指定的 osu! 皮肤路径：" + path;
                    return false;
                }
                string fallbackName = Directory.Exists(full)
                    ? Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : Path.GetFileNameWithoutExtension(full);
                using (var archive = new Archive(full, null, true))
                {
                    var osu = new OsuSkin(archive, fallbackName);
                    skinName = string.IsNullOrWhiteSpace(osu.Name) ? fallbackName : osu.Name;
                    pngs = ReadJudges(osu);
                    foundCount = pngs.Count(p => p != null);
                }
                if (foundCount == 0)
                {
                    error = "未在该 osu! 皮肤中找到 mania 判定图（mania-hit300g~0 或 skin.ini Hit300g~0）。";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "读取 osu! 判定图失败：" + ex.Message;
                return false;
            }
        }

        internal static byte[][] ReadJudges(OsuSkin osu)
        {
            var images = new byte[6][];
            if (!osu.Mania.TryGetValue(4, out var sec)) sec = osu.Mania.Values.FirstOrDefault();
            for (int i = 0; i < images.Length; i++)
            {
                var path = sec?.GetImage(OsuIniGradeKeys[i]);
                var sp = osu.ResolveAnimation(path, OsuDefGradeNames[i], allowAnim:false).First;
                if ((sp == null || sp.IsTransparent) && !string.IsNullOrEmpty(path))
                    sp = osu.ResolveAnimation(null, OsuDefGradeNames[i], allowAnim:false).First;
                if (sp != null && !sp.IsTransparent && sp.PngBytes?.Length > 0) images[i] = sp.PngBytes;
            }
            return images;
        }

        public static byte[][] ResolveJudge6Pngs(OsuSimOptions opts, byte[][] sourceSkinPngs = null)
        {
            byte[][] chosen = opts?.JudgeSource;
            byte[][] presetPngs = null;
            bool explicitPreset = opts != null && !string.IsNullOrEmpty(opts.JudgePreset) &&
                !opts.JudgePreset.Equals("default", StringComparison.OrdinalIgnoreCase);

            var result = new byte[6][];
            for (int i = 0; i < 6; i++)
            {
                byte[] b = (chosen != null && i < chosen.Length) ? chosen[i] : null;
                if ((b == null || b.Length == 0) && !explicitPreset && sourceSkinPngs != null && i < sourceSkinPngs.Length)
                    b = sourceSkinPngs[i];
                if (b == null || b.Length == 0)
                {
                    if (presetPngs == null) presetPngs = LoadPresetJudge6Pngs(opts?.JudgePreset);
                    b = presetPngs[i];
                }
                result[i] = b;
            }
            return result;
        }

        public const int MobileHitBarTicks = 20;

        static readonly HashSet<string> ManagedModuleNames = BuildManagedModuleNames();

        static HashSet<string> BuildManagedModuleNames()
        {
            var set = new HashSet<string>(StringComparer.Ordinal)
            {
                NodeScore, NodeAcc, NodeCombo, NodeRatio, NodeHitBar,
                "kb_osu_c0", "kb_osu_c1", "kb_osu_c2", "kb_osu_c3", "kb_osu_c4", "kb_osu_c5", "kb_osu_c6",
                "kb_osu_j1", "kb_osu_j2", "kb_osu_j3", "kb_osu_j4", "kb_osu_j5", "kb_osu_j6",
                "kb_hb_bg", "kb_hb_r", "kb_hb_avg",
                VarEnable, VarOd, VarUseOsuOd, VarScoreMode, VarScoreV2, "Osu 尾判模式 (auto/on/off)", "Osu 尾判模式 (开启Turbo尾判时勾选)", VarShowRatio, VarShowJudgeCnt, "显示 Osu 判定计数 (MAX~Miss)", VarJudge6, VarReplaceCombo, "Osu 连击原地替换原连击 (隐藏原连击)", "显示 Osu 连击 (不涨长条连击)", "显示 Osu 连击 (独立显示)", "Osu 连击同步 (防长条乱加连)", VarResultCard, VarShowHitBar, VarHitBarScale, VarLnCut
            };
            for (int i = 1; i <= MobileHitBarTicks; i++) set.Add("kb_hb_t" + i);
            return set;
        }

        internal static void ReadPngSize(byte[] png, out int w, out int h)
        {
            w = 210; h = 64;
            if (png != null && png.Length >= 24 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47)
            {
                int pw = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
                int ph = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
                if (pw > 0 && ph > 0) { w = pw; h = ph; }
            }
        }

        static byte[] EncodePng(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        static byte[] RenderHitBarStripPng(OsuSimOptions opts)
        {
            const int W = 348, H = 32;
            using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // Sleek translucent capsule backdrop + subtle cyan border
                using (var brBorder = new SolidBrush(Color.FromArgb(92, 140, 232, 255)))
                    g.FillRectangle(brBorder, 0, 0, W, H);
                using (var brBg = new SolidBrush(Color.FromArgb(196, 5, 10, 20)))
                    g.FillRectangle(brBg, 2, 2, W - 4, H - 4);

                // Centered slim 5px proportional color strip (320px wide inside 348px capsule)
                const float barW = 320f, stripY = 13.5f, stripH = 5f, cx = W * 0.5f;
                Action<float, Color> band = (frac, col) =>
                {
                    float bw = Math.Max(2f, barW * Math.Max(0f, Math.Min(1f, frac)));
                    using (var b = new SolidBrush(col))
                        g.FillRectangle(b, cx - bw * 0.5f, stripY, bw, stripH);
                };

                bool malodyOnly = opts != null && !opts.Enabled;
                if (malodyOnly)
                {
                    // Malody Judge C proportions (36 / 76 / 110 ms)
                    band(1.0f,         Color.FromArgb(160,  82, 209, 117)); // GOOD
                    band(76f / 110f,   Color.FromArgb(175, 242, 199,  71)); // COOL
                    band(36f / 110f,   Color.FromArgb(195,  87, 219, 250)); // BEST
                }
                else
                {
                    double od = opts != null ? Clamp(opts.Od, 0, 10) : 8.0;
                    bool isV2 = opts != null && opts.ScoreMode != OsuScoreMode.ScoreV1;
                    double pf = Math.Floor(isV2 ? ((od <= 5) ? (22.4 - 0.6 * od) : (24.9 - 1.1 * od)) : 16.0) + 0.5;
                    double gr = Math.Floor(64.0  - 3.0 * od) + 0.5;
                    double gd = Math.Floor(97.0  - 3.0 * od) + 0.5;
                    double ok = Math.Floor(127.0 - 3.0 * od) + 0.5;
                    double mh = Math.Max(1.0, Math.Floor(151.0 - 3.0 * od) + 0.5);
                    band(1.0f,             Color.FromArgb(150, 219, 112,  61)); // 50
                    band((float)(ok / mh), Color.FromArgb(165, 240, 189,  61)); // 100
                    band((float)(gd / mh), Color.FromArgb(175,  77, 214, 112)); // 200
                    band((float)(gr / mh), Color.FromArgb(185,  51, 173, 250)); // 300
                    band((float)(pf / mh), Color.FromArgb(200, 117, 235, 255)); // 彩300
                }

                // Crisp center 0ms reference notch
                using (var brC = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                    g.FillRectangle(brC, cx - 1.1f, 4f, 2.2f, 24f);

                return EncodePng(bmp);
            }
        }

        static byte[] RenderHitBarTickPng()
        {
            using (var bmp = new Bitmap(6, 22, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                using (var brGlow = new SolidBrush(Color.FromArgb(95, 145, 240, 255)))
                    g.FillRectangle(brGlow, 1, 1, 4, 20);
                using (var brCore = new SolidBrush(Color.FromArgb(255, 224, 252, 255)))
                    g.FillRectangle(brCore, 2, 1, 2, 20);
                return EncodePng(bmp);
            }
        }

        static byte[] RenderHitBarAvgPng()
        {
            using (var bmp = new Bitmap(14, 14, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var pts = new[] { new PointF(7f, 1.5f), new PointF(12.5f, 7f), new PointF(7f, 12.5f), new PointF(1.5f, 7f) };
                using (var br = new SolidBrush(Color.FromArgb(250, 255, 255, 255)))
                    g.FillPolygon(br, pts);
                using (var pen = new Pen(Color.FromArgb(180, 10, 20, 32), 1.2f))
                    g.DrawPolygon(pen, pts);
                return EncodePng(bmp);
            }
        }

        static readonly Lazy<byte[]> TickImage = new Lazy<byte[]>(RenderHitBarTickPng);
        static readonly Lazy<byte[]> AvgImage = new Lazy<byte[]>(RenderHitBarAvgPng);
        public static void AddHitBarFallbackAssets(Dictionary<string, byte[]> assets, OsuSimOptions opts)
        {
            if (assets == null) return;
            assets["kb_hb_strip.png"] = RenderHitBarStripPng(opts);
            assets["kb_hb_tick.png"]  = TickImage.Value;
            assets["kb_hb_avg.png"]   = AvgImage.Value;
        }

        static double Clamp(double v, double lo, double hi) => double.IsNaN(v) ? lo : Math.Max(lo, Math.Min(hi, v));
        static string Num1(double v) => Clamp(Math.Round(v * 10.0) / 10.0, 0, 10).ToString("0.0", CultureInfo.InvariantCulture);
        static string NumCut(double v) => Clamp(v, 0, 300).ToString("0.##", CultureInfo.InvariantCulture);
        static string NumScale(double v) => Clamp(Math.Round(v), 40, 250).ToString("0", CultureInfo.InvariantCulture);

        static Module MakeTextNode(string name, string defaultText, string hexColor, double x, double y, double fontSizePct, int z, int pivot = 5, int align = 3, int alpha = 100)
        {
            return new Module
            {
                Usage = Usage.Custom,
                Kind = Kind.Text,
                Name = name,
                Pivot = pivot,
                X = Clamp(x, 0, 100),
                Y = Clamp(y, 0, 100),
                Alpha = alpha,
                Layer = Layer.Foreground,
                Z = z,
                Slot = 8,
                Content = new Pb().Str(1, defaultText).Int(2, align).Str(3, hexColor).Real(4, Clamp(fontSizePct, 1.0, 18.0))
            };
        }

        static Module MakeImageNode(string name, string fileName, double x, double y, double wPct, double hPct, int z, int alpha = 0)
        {
            return new Module
            {
                Usage = Usage.Custom,
                Kind = Kind.Image,
                Name = name,
                Pivot = 4,
                X = x,
                Y = y,
                Alpha = alpha,
                Layer = Layer.Foreground,
                Z = z,
                Slot = 7,
                Content = new Pb().Str(1, fileName).Real(6, wPct).Real(7, hPct)
            };
        }

        static Module MakeHiddenSpriteHolder(string name, string fileName, int z, int pngW = 210, int pngH = 64)
        {
            // Dedicated aspect-preserving 6-tier judge node (Alpha=0 at start):
            // Driven directly on PC, Android & iOS via SkinModuleBase.X/Y/ScaleX/ScaleY/Alpha (zero native-judge hijacking,
            // zero padded-RectTransform bloat, zero Camera.onPreCull overhead!).
            double hPct = 6.8;
            double aspect = (pngW > 0 && pngH > 0) ? (pngW / (double)pngH) : (210.0 / 64.0);
            double wPct = Clamp(hPct * aspect * (9.0 / 16.0), 3.5, 28.0);
            return MakeImageNode(name, fileName, 50.0, 50.0, wPct, hPct, z, alpha: 0);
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
            return BuildJudge6Assets(null, null);
        }

        public static Dictionary<string, byte[]> BuildJudge6Assets(OsuSimOptions opts, byte[][] sourceSkinPngs = null)
        {
            var dict = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var pngs = ResolveJudge6Pngs(opts, sourceSkinPngs);
            for (int i = 0; i < 6; i++)
                dict["kb_osu_j" + (i + 1) + ".png"] = pngs[i];
            return dict;
        }

        public static List<Module> BuildModules(OsuSimOptions opts, double lnCutPx, string[] judge6Files = null, int[,] judge6Sizes = null)
        {
            var list = new List<Module>(56);
            list.Add(MakeTextNode(NodeScore, "OSU 00000000", "#FFD966", opts.ScoreX, opts.ScoreY, opts.ScoreFontSize, 950));
            list.Add(MakeTextNode(NodeAcc,   "OSU 100.00%",  "#7CE8FF", opts.AccX,   opts.AccY,   opts.AccFontSize,   951));
            // Center-pivoted crisp 5.2% vector text placed in-place at native combo's exact center when ReplaceNativeCombo is ON (hidden offscreen when OFF)
            list.Add(MakeTextNode(NodeCombo, "0",            "#FFFFFF", 50.0,        58.0,        5.2,                952, pivot: 4, align: 2));
            list.Add(MakeTextNode(NodeRatio, "MA inf",       "#B5F2C9", opts.RatioX, opts.RatioY, opts.RatioFontSize, 953));

            // Real-time 6-tier osu! judgement breakdown block (header + 彩300/300/200/100/50/MISS)
            double jfs = Clamp(opts.JudgeCntFontSize, 1.0, 12.0);
            double jStep = Math.Max(2.2, jfs * 1.38);
            string hdrDefault = string.Format(CultureInfo.InvariantCulture, "OD{0:0.0} {1}", opts.Od, opts.ModeBadge);
            list.Add(MakeTextNode(NodeJcntHdr, hdrDefault, "#B8D0D8", opts.JudgeCntX, opts.JudgeCntY, Math.Max(1.4, jfs * 0.88), 943));
            for (int i = 0; i < 6; i++)
            {
                double rowY = Clamp(opts.JudgeCntY - jStep * (i + 1), 1.0, 99.0);
                list.Add(MakeTextNode("kb_osu_c" + (i + 1), JudgeCntLabels[i] + " 0", JudgeCntColors[i], opts.JudgeCntX, rowY, jfs, 944 + i));
            }
            // Invisible center-pivoted anchor storing Hit Error Bar normalized screen coordinates + baked scale ("xPct,yPct,scalePct")
            double hbX = Clamp(opts.HitBarX, 0, 100);
            double hbY = Clamp(opts.HitBarY, 0, 100);
            double hbScPct = Clamp(Math.Round(opts.HitBarScale), 40, 250);
            double hbSc = hbScPct * 0.01;
            string hbPosTag = string.Format(CultureInfo.InvariantCulture, "{0:0.##},{1:0.##},{2:0}", hbX, hbY, hbScPct);
            list.Add(MakeTextNode(NodeHitBar, hbPosTag, "#FFFFFF", hbX, hbY, 2.0, 942, pivot: 4, align: 2, alpha: 0));

            // Pure official-API cross-platform Hit Error Bar fallback modules (Alpha=0 at start):
            // - PC (CS Canvas active): parked at Alpha=0, X=-5000 (zero visual impact, zero CPU cost).
            // - iOS/Android (CS nil/stripped): two-anchor calibration (kb_hb_bg + kb_hb_r) gives resolution-independent
            //   half-width & vertical diamond offset across any phone/tablet aspect ratio!
            double halfSpanPct = (160.0 / 1920.0 * 100.0) * hbSc;
            double calX = (hbX + halfSpanPct <= 99.0) ? (hbX + halfSpanPct) : Math.Max(1.0, hbX - halfSpanPct);
            double calY = Clamp(hbY + 1.25 * hbSc, 1.0, 99.0);
            list.Add(MakeImageNode("kb_hb_bg",  "kb_hb_strip.png", hbX,  hbY,  18.125 * hbSc, 2.963 * hbSc, 918, alpha: 0));
            list.Add(MakeImageNode("kb_hb_r",   "kb_hb_tick.png",  calX, calY, 0.25,          0.25,         919, alpha: 0));
            for (int i = 1; i <= MobileHitBarTicks; i++)
                list.Add(MakeImageNode("kb_hb_t" + i, "kb_hb_tick.png", hbX, hbY, 0.31 * hbSc, 2.04 * hbSc, 919 + i, alpha: 0));
            list.Add(MakeImageNode("kb_hb_avg", "kb_hb_avg.png",   hbX,  calY, 0.73 * hbSc,   1.30 * hbSc,  941, alpha: 0));

            if (judge6Files != null && judge6Files.Length == 6)
            {
                for (int i = 0; i < 6; i++)
                    if (!string.IsNullOrEmpty(judge6Files[i]))
                    {
                        int pw = (judge6Sizes != null && judge6Sizes.GetLength(0) > i) ? judge6Sizes[i, 0] : 210;
                        int ph = (judge6Sizes != null && judge6Sizes.GetLength(0) > i) ? judge6Sizes[i, 1] : 64;
                        list.Add(MakeHiddenSpriteHolder("kb_osu_j" + (i + 1), judge6Files[i], 954 + i, pw, ph));
                    }
            }

            // Native Malody V in-game "// 皮肤变量" controls (type=98)
            // Tail Judge is auto-detected from Turbo Mode (JudgeAtEnd) at play start — no error-prone manual toggle.
            list.Add(MakeBoolVar(VarEnable,       opts.Enabled,            960));
            list.Add(MakeStringVar(VarOd,         Num1(opts.Od),           961));
            list.Add(MakeBoolVar(VarUseOsuOd,     opts.UseOsuOd,           962));
            list.Add(MakeStringVar(VarScoreMode,  opts.ModeVarValue,       963));
            list.Add(MakeBoolVar(VarShowRatio,    opts.ShowRatio,          964));
            list.Add(MakeBoolVar(VarShowJudgeCnt, opts.ShowJudgeCounts,    965));
            list.Add(MakeBoolVar(VarReplaceCombo, opts.ReplaceNativeCombo, 966));
            list.Add(MakeBoolVar(VarJudge6,       opts.ShowJudge6,         967));
            list.Add(MakeBoolVar(VarResultCard,   opts.ShowResultCard,     968));
            list.Add(MakeBoolVar(VarShowHitBar,   opts.ShowHitBar,         969));
            list.Add(MakeStringVar(VarHitBarScale, NumScale(opts.HitBarScale), 970));
            list.Add(MakeStringVar(VarLnCut,      NumCut(lnCutPx),         971));
            return list;
        }

        // Attach to a Skin being built for Malody V (4.x -> V or osu! -> V).
        // Returns extra PNG files (kb_osu_j1..6.png) to write into the .msp archive.
        public static Dictionary<string, byte[]> AttachToSkin(Skin skin, OsuSimOptions opts, byte[][] customJudge6Pngs = null)
        {
            var extraAssets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (skin == null || opts == null || !opts.HasAnyOutput) return extraAssets;
            skin.EnableOsuSim = true;
            skin.Modules.RemoveAll(m => m.Name != null && ManagedModuleNames.Contains(m.Name));
            var files = new string[6];
            var sizes = new int[6, 2];
            var resolved = ResolveJudge6Pngs(opts, customJudge6Pngs);
            for (int i = 0; i < 6; i++)
            {
                string fn = "kb_osu_j" + (i + 1) + ".png";
                files[i] = fn;
                extraAssets[fn] = resolved[i];
                ReadPngSize(resolved[i], out sizes[i, 0], out sizes[i, 1]);
            }
            AddHitBarFallbackAssets(extraAssets, opts);
            foreach (var m in BuildModules(opts, skin.LnCutPx, files, sizes))
                skin.Modules.Add(m);
            return extraAssets;
        }

        public static string ReadEmbeddedLua() => Skin.ReadScript("OsuSim.lua");

        static readonly Lazy<string> SimBlock = new Lazy<string>(() =>
            LuaMarkerBegin + "\n" + ReadEmbeddedLua().TrimEnd() + "\n" + LuaMarkerEnd + "\n");
        public static string BuildLuaBlock() => SimBlock.Value;

        public static string ManagedName(byte[] buf, int offset, int length)
        {
            try
            {
                var msg = new VMsg(buf,offset,length);
                string name = msg.M(3).S(3);
                return ManagedModuleNames.Contains(name) ? name : null;
            }
            catch (InvalidDataException) { return null; }
            catch (System.Text.DecoderFallbackException) { return null; }
        }

        public static bool TryReadFromVAsm(VMsg root, OsuSimOptions target, out double varLnCut)
        {
            varLnCut = -1;
            if (root == null || target == null) return false;
            bool foundAny = false;
            bool enabled = true;
            bool hasModeVar = false;
            bool hasHitBarVar = false;
            try
            {
                foreach (var mod in root.All(3))
                {
                    string name = mod.M(3).S(3);
                    if (!ManagedModuleNames.Contains(name)) continue;
                    var lay = mod.M(6);
                    var txt = mod.M(8);
                    var sv  = mod.M(12);
                    switch (name)
                    {
                        case NodeScore:
                            foundAny = true;
                            target.ScoreX = Clamp(lay.N(4), 0, 100);
                            target.ScoreY = Clamp(lay.N(5), 0, 100);
                            if (txt.N(4) > 0.5) target.ScoreFontSize = Clamp(txt.N(4), 1.0, 18.0);
                            break;
                        case NodeAcc:
                            foundAny = true;
                            target.AccX = Clamp(lay.N(4), 0, 100);
                            target.AccY = Clamp(lay.N(5), 0, 100);
                            if (txt.N(4) > 0.5) target.AccFontSize = Clamp(txt.N(4), 1.0, 18.0);
                            break;
                        case NodeRatio:
                            foundAny = true;
                            target.RatioX = Clamp(lay.N(4), 0, 100);
                            target.RatioY = Clamp(lay.N(5), 0, 100);
                            if (txt.N(4) > 0.5) target.RatioFontSize = Clamp(txt.N(4), 1.0, 18.0);
                            break;
                        case NodeJcntHdr:
                            foundAny = true;
                            target.JudgeCntX = Clamp(lay.N(4), 0, 100);
                            target.JudgeCntY = Clamp(lay.N(5), 0, 100);
                            break;
                        case "kb_osu_c1":
                            foundAny = true;
                            if (txt.N(4) > 0.5) target.JudgeCntFontSize = Clamp(txt.N(4), 1.0, 12.0);
                            break;
                        case NodeHitBar:
                            foundAny = true;
                            target.HitBarX = Clamp(lay.N(4), 0, 100);
                            target.HitBarY = Clamp(lay.N(5), 0, 100);
                            break;
                        case VarEnable:
                            foundAny = true;
                            enabled = sv.I(3) != 0;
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
                        case VarScoreMode:
                            foundAny = true;
                            hasModeVar = true;
                            target.ScoreMode = OsuSimOptions.ParseScoreMode(sv.S(2));
                            break;
                        case VarScoreV2:
                            foundAny = true;
                            if (!hasModeVar) target.ScoreMode = sv.I(3) != 0 ? OsuScoreMode.ScoreV2 : OsuScoreMode.ScoreV1;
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
                        case VarShowHitBar:
                            foundAny = true;
                            hasHitBarVar = true;
                            target.ShowHitBar = sv.I(3) != 0;
                            break;
                        case VarHitBarScale:
                            foundAny = true;
                            if (double.TryParse(sv.S(2), NumberStyles.Float, CultureInfo.InvariantCulture, out double hs))
                                target.HitBarScale = Clamp(hs, 40, 250);
                            break;
                        case VarLnCut:
                            if (double.TryParse(sv.S(2), NumberStyles.Float, CultureInfo.InvariantCulture, out double lc))
                                varLnCut = Clamp(lc, 0, 300);
                            break;
                    }
                }
            }
            catch { }
            target.Enabled = foundAny && enabled;
            if (!hasHitBarVar) target.ShowHitBar = false;
            return foundAny;
        }
    }
}
