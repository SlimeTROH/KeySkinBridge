using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KeySkin
{
    internal sealed class SkinPreviewData : IDisposable
    {
        public string Title = "示例 4K 皮肤（未选文件时显示默认预览）";
        public string FormatLabel = "默认预览";
        public int Keys = 4;
        public double TrackLeftPct = 34.0;
        public double TrackRightPct = 66.0;
        public double JudgeYPct = 14.0;
        public double NoteHeight720 = 46.0;
        public Color LaneBg = Color.FromArgb(240, 12, 14, 18);
        public double DetectedLnCutPx;

        public bool HasOrigScore = true;
        public double OrigScoreX = 97.5, OrigScoreY = 93.5, OrigScoreSize = 4.2;
        public bool HasOrigAcc = true;
        public double OrigAccX = 50.0, OrigAccY = 95.5, OrigAccSize = 3.2;

        public Bitmap[] TapSprites;
        public Bitmap[] HeadSprites;
        public Bitmap[] BodySprites;
        public Bitmap[] TailSprites;
        public Bitmap[] KeySprites;

        public bool FoundSavedOsuSim;
        public OsuSimOptions SavedOsuSim;

        public void Dispose()
        {
            DisposeArr(TapSprites);
            DisposeArr(HeadSprites);
            DisposeArr(BodySprites);
            DisposeArr(TailSprites);
            DisposeArr(KeySprites);
        }

        static void DisposeArr(Bitmap[] arr)
        {
            if (arr == null) return;
            var seen = new HashSet<Bitmap>();
            foreach (var b in arr)
                if (b != null && seen.Add(b)) b.Dispose();
        }

        static Bitmap TryDecode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var ms = new MemoryStream(bytes, false))
                using (var raw = Image.FromStream(ms, false, false))
                {
                    // Guard against ultra-tall 100000px Percy PNGs when previewing raw body
                    int w = Math.Max(1, Math.Min(256, raw.Width));
                    int h = Math.Max(1, Math.Min(256, raw.Height));
                    if (raw.Height > 1200)
                    {
                        var bmp = new Bitmap(w, h);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            int srcH = Math.Min(raw.Height, Math.Max(16, raw.Width * 2));
                            g.DrawImage(raw, new Rectangle(0, 0, w, h), new Rectangle(0, raw.Height - srcH, raw.Width, srcH), GraphicsUnit.Pixel);
                        }
                        return bmp;
                    }
                    var copy = new Bitmap(raw.Width, raw.Height);
                    using (var g = Graphics.FromImage(copy)) g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                    return copy;
                }
            }
            catch { return null; }
        }

        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

        public static SkinPreviewData Load(string inputPath, double aspect, string stockPath)
        {
            var data = new SkinPreviewData();
            if (string.IsNullOrWhiteSpace(inputPath) || (!File.Exists(inputPath) && !Directory.Exists(inputPath)))
                return data;
            try
            {
                var fmt = Conversion.DetectFormat(inputPath);
                if (fmt == SkinFormat.Malody4) LoadMalody4(inputPath, aspect, stockPath, data);
                else if (fmt == SkinFormat.MalodyV) LoadMalodyV(inputPath, data);
                else LoadOsu(inputPath, data);
            }
            catch (Exception ex)
            {
                data.Title = Path.GetFileName(inputPath) + "（部分解析失败：" + ex.Message + "）";
            }
            return data;
        }

        static void LoadMalody4(string input, double aspect, string stockPath, SkinPreviewData d)
        {
            d.FormatLabel = "Malody 4.x";
            using (var ar = new Archive(input, stockPath))
            {
                var modes = ar.EntryPoints(aspect);
                if (modes.Count == 0) return;
                int k = modes.ContainsKey(4) ? 4 : modes.Keys.First();
                var doc = new Mui(ar, modes[k], k, aspect);
                d.Keys = Math.Max(1, Math.Min(10, k));
                d.Title = Path.GetFileName(input) + " [" + k + "K]";
                d.DetectedLnCutPx = doc.DeclaredLnCutPx;
                d.TapSprites = new Bitmap[d.Keys];
                d.HeadSprites = new Bitmap[d.Keys];
                d.BodySprites = new Bitmap[d.Keys];
                d.TailSprites = new Bitmap[d.Keys];
                d.KeySprites = new Bitmap[d.Keys];

                double minL = double.MaxValue, maxR = double.MinValue, sumY = 0, sumH = 0; int cnt = 0;
                using (var imgs = new Images(ar, doc))
                {
                    var cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
                    Bitmap GetPic(Picture pic)
                    {
                        if (pic == null) return null;
                        if (cache.TryGetValue(pic.File, out var b)) return b;
                        return cache[pic.File] = TryDecode(pic.Bytes);
                    }
                    for (int i = 0; i < d.Keys; i++)
                    {
                        if (doc.Parts.TryGetValue("note-" + (i + 1), out var p))
                        {
                            double nx = doc.Coord(p, "pos2", true);
                            double ny = doc.Coord(p, "pos2", false);
                            double nw = doc.Coord(p, "size2", true);
                            if (nw <= 0) nw = doc.Coord(p, "size", true);
                            double nh = doc.Coord(p, "size2", false);
                            if (nh <= 0) nh = doc.Coord(p, "size", false);
                            if (nw > 1) { minL = Math.Min(minL, nx - nw * 0.5); maxR = Math.Max(maxR, nx + nw * 0.5); }
                            if (ny > 0) { sumY += ny; sumH += nh > 1 ? nh : 44; cnt++; }
                            d.TapSprites[i] = GetPic(imgs.Texture(p, "tex"));
                            d.HeadSprites[i] = GetPic(imgs.Texture(p, "tex5")) ?? d.TapSprites[i];
                            d.BodySprites[i] = GetPic(imgs.Texture(p, "tex2"));
                            d.TailSprites[i] = GetPic(imgs.Texture(p, "tex3"));
                        }
                        if (doc.Parts.TryGetValue("key-" + (i + 1), out var kp))
                            d.KeySprites[i] = GetPic(imgs.Texture(kp, "tex"));
                    }
                }
                if (cnt > 0 && maxR > minL)
                {
                    d.TrackLeftPct = Clamp(minL / doc.SourceWidth * 100.0, 5, 48);
                    d.TrackRightPct = Clamp(maxR / doc.SourceWidth * 100.0, 52, 95);
                    d.JudgeYPct = Clamp((sumY / cnt) / Mui.Height * 100.0, 6, 40);
                    d.NoteHeight720 = Clamp(sumH / cnt, 16, 110);
                }
                if (doc.Parts.TryGetValue("score-score", out var sp))
                {
                    d.HasOrigScore = true;
                    d.OrigScoreX = Clamp(doc.Coord(sp, "pos", true) / doc.SourceWidth * 100.0, 2, 99);
                    d.OrigScoreY = Clamp(doc.Coord(sp, "pos", false) / Mui.Height * 100.0, 2, 99);
                    d.OrigScoreSize = Clamp(doc.Coord(sp, "fsize", false, 24) / Mui.Height * 100.0, 1.8, 9.0);
                }
                if (doc.Parts.TryGetValue("score-acc", out var ap))
                {
                    d.HasOrigAcc = true;
                    d.OrigAccX = Clamp(doc.Coord(ap, "pos", true) / doc.SourceWidth * 100.0, 2, 99);
                    d.OrigAccY = Clamp(doc.Coord(ap, "pos", false) / Mui.Height * 100.0, 2, 99);
                    d.OrigAccSize = Clamp(doc.Coord(ap, "fsize", false, 18) / Mui.Height * 100.0, 1.6, 8.0);
                }
            }
        }

        static void LoadMalodyV(string input, SkinPreviewData d)
        {
            d.FormatLabel = "Malody V";
            string src = input;
            if (File.Exists(src) && Path.GetFileName(src).Equals("info.asm", StringComparison.OrdinalIgnoreCase))
                src = Path.GetDirectoryName(src);
            using (var ar = new Archive(src, null, utf8Names: true))
            {
                string asmPath = ar.Names.Where(n => Path.GetFileName(n).Equals("info.asm", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n.Count(c => c == '/')).FirstOrDefault();
                if (asmPath == null) return;
                string rootDir = Archive.Dir(asmPath);
                byte[] asm = ar.Read(asmPath, 16 << 20);
                var skin = new VMsg(asm);
                var meta = skin.M(1);
                var km = meta.M(7);
                int k = Math.Max(1, Math.Min(10, km.I(4, 4)));
                d.Keys = k;
                string t = meta.S(1);
                d.Title = (string.IsNullOrWhiteSpace(t) ? Path.GetFileName(input) : t) + " [" + k + "K]";
                double scale = km.N(5, 1.0);
                if (scale <= 0.1 || scale > 4.0) scale = 1.0;
                double halfW = Clamp(k * 4.2 * scale, 10, 42);
                d.TrackLeftPct = 50.0 - halfW;
                d.TrackRightPct = 50.0 + halfW;
                int jpos = km.I(8);
                if (jpos > 0 && jpos < 100) d.JudgeYPct = Clamp(jpos, 6, 40);

                // Read existing Lua lnCutPx
                string scriptRel = meta.S(23);
                if (!string.IsNullOrEmpty(scriptRel))
                {
                    string sp = Archive.Resolve(rootDir, scriptRel);
                    if (ar.HasOwn(sp))
                    {
                        var m = Regex.Match(ar.Text(sp), @"(?m)^\s*local\s+lnCutPx\s*=\s*([0-9]+(?:\.[0-9]+)?)");
                        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double c))
                            d.DetectedLnCutPx = Clamp(c, 0, 300);
                    }
                }

                // Read existing KeyBridge OsuSim settings if previously injected
                var saved = new OsuSimOptions();
                if (OsuSim.TryReadFromVAsm(asm, saved, out double varCut))
                {
                    saved.Enabled = true;
                    d.FoundSavedOsuSim = true;
                    d.SavedOsuSim = saved;
                    if (varCut >= 0) d.DetectedLnCutPx = varCut;
                }

                d.TapSprites = new Bitmap[k];
                d.HeadSprites = new Bitmap[k];
                d.BodySprites = new Bitmap[k];
                d.TailSprites = new Bitmap[k];
                d.KeySprites = new Bitmap[k];
                var cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
                Bitmap LoadImg(string rel)
                {
                    if (string.IsNullOrEmpty(rel)) return null;
                    if (cache.TryGetValue(rel, out var b)) return b;
                    string ap = Archive.Resolve(rootDir, rel);
                    if (!ar.HasOwn(ap)) return null;
                    return cache[rel] = TryDecode(ar.Read(ap, 16 << 20));
                }

                foreach (var mod in skin.All(3))
                {
                    int usage = mod.I(1);
                    int kind = mod.I(2);
                    string name = mod.M(3).S(3) ?? "";
                    if (name.StartsWith("kb_osu_", StringComparison.Ordinal)) continue;

                    if (usage == 1)
                    {
                        int lane = mod.M(4).I(3); // 1..k (0 = all)
                        var im = mod.M(7);
                        if (kind == 7) // Tap
                        {
                            var b = LoadImg(im.S(1));
                            if (b != null)
                            {
                                if (lane >= 1 && lane <= k) d.TapSprites[lane - 1] = b;
                                else for (int i = 0; i < k; i++) if (d.TapSprites[i] == null) d.TapSprites[i] = b;
                            }
                        }
                        else if (kind == 6) // Hold (field 9 contains repeated image msgs: 0=head, 1=body, 2=tail)
                        {
                            var parts = mod.M(9).All(1).ToList();
                            Bitmap bh = parts.Count > 0 ? LoadImg(parts[0].S(1)) : null;
                            Bitmap bb = parts.Count > 1 ? LoadImg(parts[1].S(1)) : null;
                            Bitmap bt = parts.Count > 2 ? LoadImg(parts[2].S(1)) : null;
                            if (lane >= 1 && lane <= k)
                            {
                                if (bh != null) d.HeadSprites[lane - 1] = bh;
                                if (bb != null) d.BodySprites[lane - 1] = bb;
                                if (bt != null) d.TailSprites[lane - 1] = bt;
                            }
                            else
                            {
                                for (int i = 0; i < k; i++)
                                {
                                    if (bh != null && d.HeadSprites[i] == null) d.HeadSprites[i] = bh;
                                    if (bb != null && d.BodySprites[i] == null) d.BodySprites[i] = bb;
                                    if (bt != null && d.TailSprites[i] == null) d.TailSprites[i] = bt;
                                }
                            }
                        }
                    }
                    else if (kind == 5003 || kind == 5001)
                    {
                        var lay = mod.M(6);
                        if (lay.I(6) == 0) continue;
                        string tok = kind == 5003 ? mod.M(10).S(2) : mod.M(8).S(1);
                        int bind = kind == 5003 ? mod.M(10).I(1) : 0;
                        double x = Clamp(lay.Has(4) ? (lay.N(4) + lay.N(11) / 19.2) : (lay.Has(11) ? lay.N(11) : 50.0), 2, 99);
                        double y = Clamp(lay.Has(5) ? (lay.N(5) + lay.N(12) / 10.8) : (lay.Has(12) ? lay.N(12) : 50.0), 2, 99);
                        double fs = Clamp(kind == 5003 ? mod.M(10).N(3, 4.0) : mod.M(8).N(4, 3.5), 1.8, 9.0);
                        if (bind == 1 || (tok != null && tok.IndexOf("{score}", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            d.HasOrigScore = true; d.OrigScoreX = x; d.OrigScoreY = y; d.OrigScoreSize = fs;
                        }
                        else if (bind == 3 || (tok != null && tok.IndexOf("{acc}", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            d.HasOrigAcc = true; d.OrigAccX = x; d.OrigAccY = y; d.OrigAccSize = fs;
                        }
                    }
                }
                for (int i = 0; i < k; i++)
                    if (d.HeadSprites[i] == null) d.HeadSprites[i] = d.TapSprites[i];
            }
        }

        static void LoadOsu(string input, SkinPreviewData d)
        {
            d.FormatLabel = "osu!mania";
            string src = input;
            if (File.Exists(src) && Path.GetFileName(src).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))
                src = Path.GetDirectoryName(src);
            using (var ar = new Archive(src, null, utf8Names: true))
            {
                var osu = new OsuSkin(ar, Path.GetFileNameWithoutExtension(src));
                if (osu.Mania.Count == 0) return;
                int k = osu.Mania.ContainsKey(4) ? 4 : osu.Mania.Keys.First();
                var m = osu.Mania[k];
                d.Keys = Math.Max(1, Math.Min(10, k));
                d.Title = osu.Name + " [" + k + "K]";
                double totalW720 = m.ColumnWidth.Sum() * OsuSkin.Unit480To720;
                double halfW = Clamp(totalW720 / 1280.0 * 50.0, 10, 44);
                d.TrackLeftPct = 50.0 - halfW;
                d.TrackRightPct = 50.0 + halfW;
                double hitY720 = (480.0 - m.HitPosition) * OsuSkin.Unit480To720;
                d.JudgeYPct = Clamp(hitY720 / 720.0 * 100.0, 6, 40);
                d.HasOrigScore = true; d.OrigScoreX = 98.5; d.OrigScoreY = 95.5; d.OrigScoreSize = 4.2;
                d.HasOrigAcc = true; d.OrigAccX = 98.5; d.OrigAccY = 89.0; d.OrigAccSize = 3.2;

                d.TapSprites = new Bitmap[d.Keys];
                d.HeadSprites = new Bitmap[d.Keys];
                d.BodySprites = new Bitmap[d.Keys];
                d.TailSprites = new Bitmap[d.Keys];
                d.KeySprites = new Bitmap[d.Keys];
                double sumH = 0; int cntH = 0;
                for (int i = 0; i < d.Keys; i++)
                {
                    string sym = m.FallbackSymbol(i);
                    double colW720 = m.ColumnWidth[i] * OsuSkin.Unit480To720;
                    var tapSp = osu.ResolveAnimation(m.GetImage("NoteImage" + i), "mania-note" + sym, allowAnim: false).First;
                    var headSp = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "H"), "mania-note" + sym + "H", allowAnim: false).First ?? tapSp;
                    var bodySp = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "L"), "mania-note" + sym + "L", allowAnim: false, allowUltraTall: true).First;
                    var tailSp = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "T"), "mania-note" + sym + "T", allowAnim: false).First;
                    var keySp = osu.ResolveAnimation(m.GetImage("KeyImage" + i), "mania-key" + sym, allowAnim: false).First;

                    if (tapSp != null)
                    {
                        d.TapSprites[i] = TryDecode(tapSp.PngBytes);
                        if (tapSp.DisplayWidth > 0)
                        {
                            sumH += colW720 * (tapSp.DisplayHeight / tapSp.DisplayWidth);
                            cntH++;
                        }
                    }
                    if (headSp != null) d.HeadSprites[i] = TryDecode(headSp.PngBytes);
                    if (bodySp != null)
                    {
                        byte[] bodyBytes = (bodySp.NormalizedUltraTall && m.EffectiveNoteBodyStyle(osu.Version) != 0 && bodySp.TiledTopBodyPngBytes != null)
                            ? bodySp.TiledTopBodyPngBytes : bodySp.PngBytes;
                        d.BodySprites[i] = TryDecode(bodyBytes);
                        if (bodySp.NormalizedUltraTall && bodySp.PercyTopTransparentPx > 0 && bodySp.RawWidth > 0)
                        {
                            double cut = Clamp(bodySp.PercyTopTransparentPx * (colW720 / bodySp.RawWidth), 0, 300);
                            if (cut > d.DetectedLnCutPx) d.DetectedLnCutPx = cut;
                        }
                    }
                    if (tailSp != null && !tailSp.IsTransparent) d.TailSprites[i] = TryDecode(tailSp.PngBytes);
                    else if (bodySp != null && bodySp.BakedTailCapPngBytes != null) d.TailSprites[i] = TryDecode(bodySp.BakedTailCapPngBytes);
                    if (keySp != null) d.KeySprites[i] = TryDecode(keySp.PngBytes);
                }
                if (cntH > 0) d.NoteHeight720 = Clamp(sumH / cntH, 16, 110);
            }
        }
    }

    internal sealed class PreviewForm : Form
    {
        readonly SkinPreviewData skinData;
        readonly OsuSimOptions simOpts;
        readonly PreviewCanvas canvas;

        readonly CheckBox chkLnCut = new CheckBox { Text = "启用 / 覆盖投机取巧（面尾缩短）", AutoSize = true };
        readonly TrackBar trkLnCut = new TrackBar { Minimum = 0, Maximum = 300, TickFrequency = 30, LargeChange = 20, SmallChange = 5, Dock = DockStyle.Fill };
        readonly NumericUpDown numLnCut = new NumericUpDown { Minimum = 0, Maximum = 300, Increment = 5 };
        readonly Label lblDetectedCut = new Label { AutoSize = true, ForeColor = Color.FromArgb(46, 108, 120) };

        readonly CheckBox chkSimEnable = new CheckBox { Text = "开启 Malody V 实时 osu! 模拟（同步原 Acc/Score + 变量）", AutoSize = true, Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold) };
        readonly NumericUpDown numOd = new NumericUpDown { Minimum = 0, Maximum = 10, DecimalPlaces = 1, Increment = 0.5M };
        readonly CheckBox chkAutoOsuOd = new CheckBox { Text = "打 .osu 谱自动读 OD", AutoSize = true };
        readonly CheckBox chkScoreV2 = new CheckBox { Text = "Score v2", AutoSize = true };
        readonly CheckBox chkShowRatio = new CheckBox { Text = "显示彩黄比 (MA)", AutoSize = true };
        readonly CheckBox chkShowJudgeCnt = new CheckBox { Text = "显示各判定计数 (彩300~Miss)", AutoSize = true };
        readonly CheckBox chkJudge6 = new CheckBox { Text = "默认开 6 档判定 (保留原动画)", AutoSize = true };
        readonly CheckBox chkReplaceCombo = new CheckBox { Text = "Osu 连击替换原连击（隐藏原连击，防长条乱涨）", AutoSize = true };
        readonly CheckBox chkResultCard = new CheckBox { Text = "结算页保留 Osu 成绩卡片（点卡片即关）", AutoSize = true };

        readonly NumericUpDown numScoreX = MakePctBox(), numScoreY = MakePctBox(), numScoreSz = MakeSizeBox();
        readonly NumericUpDown numAccX = MakePctBox(), numAccY = MakePctBox(), numAccSz = MakeSizeBox();
        readonly NumericUpDown numRatioX = MakePctBox(), numRatioY = MakePctBox(), numRatioSz = MakeSizeBox();
        readonly NumericUpDown numJcntX = MakePctBox(), numJcntY = MakePctBox(), numJcntSz = MakeSizeBox();
        readonly Label lblDragHint = new Label { AutoSize = true, ForeColor = Color.FromArgb(75, 95, 102) };
        readonly float dpiScale = 1f;

        bool syncing;
        public bool LnCutEnabled => chkLnCut.Checked;
        public double LnCutPx => (double)numLnCut.Value;
        public OsuSimOptions ResultOsuSim => simOpts.Clone();

        int Dp(int px) => (int)Math.Round(px * dpiScale);
        Padding DpPad(int l, int t, int r, int b) => new Padding(Dp(l), Dp(t), Dp(r), Dp(b));

        static NumericUpDown MakePctBox() => new NumericUpDown { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 0.5M };
        static NumericUpDown MakeSizeBox() => new NumericUpDown { Minimum = 1, Maximum = 14, DecimalPlaces = 1, Increment = 0.2M };

        public PreviewForm(string skinPath, double aspect, string stockPath, bool lnCutChecked, double lnCutPx, bool forceLnCut, OsuSimOptions initialSim)
        {
            using (var g = CreateGraphics()) dpiScale = Math.Max(1f, g.DpiX / 96f);
            skinData = SkinPreviewData.Load(skinPath, aspect, stockPath);
            simOpts = (initialSim ?? new OsuSimOptions()).Clone();
            if (skinData.FoundSavedOsuSim && (initialSim == null || !initialSim.Enabled))
            {
                // Keep caller's enabled flag, only prefill saved coords if caller hasn't customized
                simOpts.ScoreX = skinData.SavedOsuSim.ScoreX; simOpts.ScoreY = skinData.SavedOsuSim.ScoreY; simOpts.ScoreFontSize = skinData.SavedOsuSim.ScoreFontSize;
                simOpts.AccX = skinData.SavedOsuSim.AccX; simOpts.AccY = skinData.SavedOsuSim.AccY; simOpts.AccFontSize = skinData.SavedOsuSim.AccFontSize;
                simOpts.RatioX = skinData.SavedOsuSim.RatioX; simOpts.RatioY = skinData.SavedOsuSim.RatioY; simOpts.RatioFontSize = skinData.SavedOsuSim.RatioFontSize;
                simOpts.JudgeCntX = skinData.SavedOsuSim.JudgeCntX; simOpts.JudgeCntY = skinData.SavedOsuSim.JudgeCntY; simOpts.JudgeCntFontSize = skinData.SavedOsuSim.JudgeCntFontSize;
            }

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "实时预览与布局调整  —  " + skinData.Title;
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(245, 248, 249);
            ForeColor = Color.FromArgb(27, 37, 48);
            var wa = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(Dp(1180), wa.Width - 50), Math.Min(Dp(680), wa.Height - 50));
            MinimumSize = new Size(Math.Min(Dp(980), wa.Width - 50), Math.Min(Dp(560), wa.Height - 50));
            StartPosition = FormStartPosition.CenterParent;

            int rightColW = Dp(428);
            int innerW = Dp(384);
            numLnCut.Width = Dp(64);
            numOd.Width = Dp(60);
            trkLnCut.Height = Dp(28);
            foreach (var b in new[] { numScoreX, numScoreY, numAccX, numAccY, numRatioX, numRatioY, numJcntX, numJcntY }) b.Width = Dp(60);
            foreach (var b in new[] { numScoreSz, numAccSz, numRatioSz, numJcntSz }) b.Width = Dp(56);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = DpPad(12, 10, 12, 10) };
            root.SuspendLayout();
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, rightColW));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            // Left: Live 16:9 interactive canvas
            var leftBox = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = DpPad(0, 0, 10, 0) };
            leftBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            leftBox.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            leftBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lblDragHint.Text = "提示：直接用鼠标在左侧 16:9 画布里拖动「OSU 分数 / 准度 / 彩黄比 / 判定计数」调整位置；拖动右侧滑块实时预览投机取巧长度。";
            lblDragHint.Dock = DockStyle.Top;
            lblDragHint.Margin = DpPad(2, 0, 2, 6);
            leftBox.SizeChanged += (s, e) => lblDragHint.MaximumSize = new Size(Math.Max(Dp(260), leftBox.ClientSize.Width - Dp(6)), 0);
            leftBox.Controls.Add(lblDragHint, 0, 0);

            canvas = new PreviewCanvas(skinData, simOpts);
            canvas.Dock = DockStyle.Fill;
            canvas.OverlayDragged += OnCanvasDragged;
            leftBox.Controls.Add(canvas, 0, 1);
            root.Controls.Add(leftBox, 0, 0);

            // Right: Scrollable controls panel
            var right = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.White,
                Padding = DpPad(12, 8, 12, 8),
                BorderStyle = BorderStyle.FixedSingle
            };
            right.SuspendLayout();
            root.Controls.Add(right, 1, 0);

            // --- Section 1: LN Cut ---
            right.Controls.Add(SectionHeader("一、投机取巧实时预览（720p px · V 与 osu!）"));
            chkLnCut.Checked = forceLnCut || lnCutChecked;
            chkLnCut.Enabled = !forceLnCut;
            chkLnCut.Margin = DpPad(2, 2, 2, 2);
            right.Controls.Add(chkLnCut);

            double initCut = lnCutChecked || forceLnCut ? lnCutPx : (skinData.DetectedLnCutPx > 0.5 ? skinData.DetectedLnCutPx : lnCutPx);
            numLnCut.Value = (decimal)Math.Max(0, Math.Min(300, Math.Round(initCut)));
            trkLnCut.Value = (int)numLnCut.Value;

            var sliderRow = new TableLayoutPanel { Width = innerW, Height = Dp(34), ColumnCount = 3, RowCount = 1, Margin = DpPad(0, 2, 0, 2) };
            sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            numLnCut.Anchor = AnchorStyles.Left; numLnCut.Margin = DpPad(4, 2, 2, 2);
            sliderRow.Controls.Add(trkLnCut, 0, 0);
            sliderRow.Controls.Add(numLnCut, 1, 0);
            sliderRow.Controls.Add(new Label { Text = "px", AutoSize = true, Anchor = AnchorStyles.Left, Margin = DpPad(3, 2, 0, 2) }, 2, 0);
            right.Controls.Add(sliderRow);

            var presetRow = new FlowLayoutPanel { Width = innerW, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = DpPad(0, 0, 0, 4) };
            foreach (var p in new[] { Tuple.Create(0, "0 取消"), Tuple.Create(40, "40 轻度"), Tuple.Create(60, "60 推荐"), Tuple.Create(80, "80 偏重"), Tuple.Create(110, "110 重度") })
            {
                var b = SmallBtn(p.Item2);
                int val = p.Item1;
                b.Click += (s, e) => { chkLnCut.Checked = true; numLnCut.Value = val; };
                presetRow.Controls.Add(b);
            }
            right.Controls.Add(presetRow);

            lblDetectedCut.Text = skinData.DetectedLnCutPx > 0.5
                ? string.Format(CultureInfo.InvariantCulture, "当前皮肤 [{0}] 原自带投机取巧：约 {1:0.#} px", skinData.FormatLabel, skinData.DetectedLnCutPx)
                : string.Format("当前皮肤 [{0}] 原未设投机取巧（0 px）", skinData.FormatLabel);
            lblDetectedCut.MaximumSize = new Size(innerW, 0);
            lblDetectedCut.Margin = DpPad(2, 0, 2, 8);
            right.Controls.Add(lblDetectedCut);

            // --- Section 2: Osu Sim ---
            right.Controls.Add(SectionHeader("二、Malody V 实时 osu! 模拟（原脚本：Anson_98）"));
            chkSimEnable.Checked = simOpts.Enabled;
            chkSimEnable.Margin = DpPad(2, 2, 2, 2);
            right.Controls.Add(chkSimEnable);

            var odRow = new FlowLayoutPanel { Width = innerW, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = DpPad(0, 3, 0, 2) };
            odRow.Controls.Add(new Label { Text = "默认 OD", AutoSize = true, Anchor = AnchorStyles.Left, Margin = DpPad(2, 2, 4, 2) });
            numOd.Value = (decimal)Math.Max(0, Math.Min(10, Math.Round(simOpts.Od, 1)));
            numOd.Anchor = AnchorStyles.Left; numOd.Margin = DpPad(0, 2, 10, 2);
            odRow.Controls.Add(numOd);
            chkAutoOsuOd.Checked = simOpts.UseOsuOd;
            chkAutoOsuOd.Anchor = AnchorStyles.Left; chkAutoOsuOd.Margin = DpPad(0, 2, 0, 2);
            odRow.Controls.Add(chkAutoOsuOd);
            right.Controls.Add(odRow);

            var modeRow = new FlowLayoutPanel { Width = innerW, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = DpPad(0, 1, 0, 2) };
            chkScoreV2.Checked = simOpts.ScoreV2; chkScoreV2.Anchor = AnchorStyles.Left; chkScoreV2.Margin = DpPad(2, 2, 12, 2);
            chkShowRatio.Checked = simOpts.ShowRatio; chkShowRatio.Anchor = AnchorStyles.Left; chkShowRatio.Margin = DpPad(0, 2, 0, 2);
            modeRow.Controls.Add(chkScoreV2);
            modeRow.Controls.Add(chkShowRatio);
            right.Controls.Add(modeRow);

            right.Controls.Add(new Label
            {
                Text = "尾判自动识别：未开 Turbo 尾判默认尾判满分、断条不减 Acc；开启 Turbo 尾判自动对齐 osu! 官方规则（含独立 note lock）。",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                ForeColor = Color.FromArgb(46, 108, 120),
                Margin = DpPad(2, 2, 2, 2)
            });

            chkShowJudgeCnt.Checked = simOpts.ShowJudgeCounts;
            chkShowJudgeCnt.Margin = DpPad(2, 2, 2, 2);
            right.Controls.Add(chkShowJudgeCnt);

            chkJudge6.Checked = simOpts.ShowJudge6;
            chkJudge6.Margin = DpPad(2, 2, 2, 2);
            right.Controls.Add(chkJudge6);

            chkReplaceCombo.Checked = simOpts.ReplaceNativeCombo;
            chkReplaceCombo.Margin = DpPad(2, 2, 2, 2);
            right.Controls.Add(chkReplaceCombo);

            chkResultCard.Checked = simOpts.ShowResultCard;
            chkResultCard.Margin = DpPad(2, 2, 2, 3);
            right.Controls.Add(chkResultCard);

            right.Controls.Add(new Label
            {
                Text = "以上参数均自动写入游戏内「// 皮肤变量」，进 Malody V 后可随时改。",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                ForeColor = Color.FromArgb(88, 108, 114),
                Margin = DpPad(2, 0, 2, 6)
            });

            // --- Section 3: Coordinates ---
            right.Controls.Add(SectionHeader("三、osu! HUD 位置与字号（也可直接鼠标拖动）"));
            right.Controls.Add(CoordRow("OSU Score", Color.FromArgb(180, 128, 10), numScoreX, numScoreY, numScoreSz, innerW));
            right.Controls.Add(CoordRow("OSU Acc", Color.FromArgb(16, 124, 152), numAccX, numAccY, numAccSz, innerW));
            right.Controls.Add(CoordRow("MA 彩黄比", Color.FromArgb(34, 132, 76), numRatioX, numRatioY, numRatioSz, innerW));
            right.Controls.Add(CoordRow("判定计数", Color.FromArgb(88, 92, 186), numJcntX, numJcntY, numJcntSz, innerW));

            var posBtnRow = new FlowLayoutPanel { Width = innerW, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = DpPad(0, 6, 0, 2) };
            var btnAvoid = SmallBtn("自动避让原 Acc/Score");
            var btnReset = SmallBtn("恢复默认位置");
            btnAvoid.Click += (s, e) => AutoAvoidOriginalHud();
            btnReset.Click += (s, e) => ResetDefaultPositions();
            posBtnRow.Controls.Add(btnAvoid);
            posBtnRow.Controls.Add(btnReset);
            right.Controls.Add(posBtnRow);

            // Bottom OK / Cancel bar
            var foot = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = DpPad(0, 8, 0, 0) };
            var btnCancel = new Button { Text = "取消", Width = Dp(90), Height = Dp(32), DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = Color.White, Margin = DpPad(6, 0, 0, 0) };
            var btnOk = new Button { Text = "应用设置", Width = Dp(108), Height = Dp(32), DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(26, 95, 108), ForeColor = Color.White, Margin = Padding.Empty };
            btnOk.FlatAppearance.BorderColor = btnOk.BackColor;
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(182, 195, 197);
            foot.Controls.Add(btnCancel);
            foot.Controls.Add(btnOk);
            root.Controls.Add(foot, 0, 1);
            root.SetColumnSpan(foot, 2);
            AcceptButton = btnOk;
            CancelButton = btnCancel;

            WireEvents();
            SyncControlsFromModel();
            RefreshCanvas();
            FormClosed += (s, e) => skinData.Dispose();
            right.ResumeLayout(true);
            root.ResumeLayout(true);
            ResumeLayout(true);
        }

        Label SectionHeader(string text) => new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(22, 78, 90),
            Margin = DpPad(0, 6, 0, 4)
        };

        Button SmallBtn(string text)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = DpPad(5, 1, 5, 1), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(247, 250, 250), Margin = DpPad(0, 2, 4, 2) };
            b.FlatAppearance.BorderColor = Color.FromArgb(182, 195, 197);
            return b;
        }

        Control CoordRow(string label, Color swatch, NumericUpDown xBox, NumericUpDown yBox, NumericUpDown szBox, int innerW)
        {
            var p = new TableLayoutPanel { Width = innerW, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 7, RowCount = 1, Margin = DpPad(0, 2, 0, 2) };
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dp(84)));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dp(64)));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dp(64)));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            xBox.Anchor = AnchorStyles.Left; xBox.Margin = DpPad(2, 2, 2, 2);
            yBox.Anchor = AnchorStyles.Left; yBox.Margin = DpPad(2, 2, 2, 2);
            szBox.Anchor = AnchorStyles.Left; szBox.Margin = DpPad(2, 2, 0, 2);

            p.Controls.Add(new Label { Text = "■ " + label, ForeColor = swatch, Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold), AutoSize = true, Anchor = AnchorStyles.Left, Margin = DpPad(0, 2, 2, 2) }, 0, 0);
            p.Controls.Add(new Label { Text = "X%", AutoSize = true, Anchor = AnchorStyles.Left, Margin = DpPad(2, 2, 1, 2) }, 1, 0);
            p.Controls.Add(xBox, 2, 0);
            p.Controls.Add(new Label { Text = "Y%", AutoSize = true, Anchor = AnchorStyles.Left, Margin = DpPad(4, 2, 1, 2) }, 3, 0);
            p.Controls.Add(yBox, 4, 0);
            p.Controls.Add(new Label { Text = "字号", AutoSize = true, Anchor = AnchorStyles.Left, Margin = DpPad(4, 2, 1, 2) }, 5, 0);
            p.Controls.Add(szBox, 6, 0);
            return p;
        }

        void WireEvents()
        {
            trkLnCut.Scroll += (s, e) =>
            {
                if (syncing) return;
                syncing = true;
                if (chkLnCut.Enabled) chkLnCut.Checked = true;
                numLnCut.Value = trkLnCut.Value;
                syncing = false;
                RefreshCanvas();
            };
            numLnCut.ValueChanged += (s, e) =>
            {
                if (syncing) return;
                syncing = true;
                trkLnCut.Value = (int)numLnCut.Value;
                syncing = false;
                RefreshCanvas();
            };
            chkLnCut.CheckedChanged += (s, e) => RefreshCanvas();

            EventHandler simChanged = (s, e) =>
            {
                if (syncing) return;
                simOpts.Enabled = chkSimEnable.Checked;
                simOpts.Od = (double)numOd.Value;
                simOpts.UseOsuOd = chkAutoOsuOd.Checked;
                simOpts.ScoreV2 = chkScoreV2.Checked;
                simOpts.ShowRatio = chkShowRatio.Checked;
                simOpts.ShowJudgeCounts = chkShowJudgeCnt.Checked;
                simOpts.ShowJudge6 = chkJudge6.Checked;
                simOpts.ReplaceNativeCombo = chkReplaceCombo.Checked;
                simOpts.ShowResultCard = chkResultCard.Checked;
                simOpts.ScoreX = (double)numScoreX.Value;
                simOpts.ScoreY = (double)numScoreY.Value;
                simOpts.ScoreFontSize = (double)numScoreSz.Value;
                simOpts.AccX = (double)numAccX.Value;
                simOpts.AccY = (double)numAccY.Value;
                simOpts.AccFontSize = (double)numAccSz.Value;
                simOpts.RatioX = (double)numRatioX.Value;
                simOpts.RatioY = (double)numRatioY.Value;
                simOpts.RatioFontSize = (double)numRatioSz.Value;
                simOpts.JudgeCntX = (double)numJcntX.Value;
                simOpts.JudgeCntY = (double)numJcntY.Value;
                simOpts.JudgeCntFontSize = (double)numJcntSz.Value;
                UpdateSimEnableState();
                RefreshCanvas();
            };
            chkSimEnable.CheckedChanged += simChanged;
            numOd.ValueChanged += simChanged;
            chkAutoOsuOd.CheckedChanged += simChanged;
            chkScoreV2.CheckedChanged += simChanged;
            chkShowRatio.CheckedChanged += simChanged;
            chkShowJudgeCnt.CheckedChanged += simChanged;
            chkJudge6.CheckedChanged += simChanged;
            chkReplaceCombo.CheckedChanged += simChanged;
            chkResultCard.CheckedChanged += simChanged;
            foreach (var box in new[] { numScoreX, numScoreY, numScoreSz, numAccX, numAccY, numAccSz, numRatioX, numRatioY, numRatioSz, numJcntX, numJcntY, numJcntSz })
                box.ValueChanged += simChanged;
        }

        void SyncControlsFromModel()
        {
            syncing = true;
            numScoreX.Value = (decimal)Math.Round(simOpts.ScoreX, 1);
            numScoreY.Value = (decimal)Math.Round(simOpts.ScoreY, 1);
            numScoreSz.Value = (decimal)Math.Round(simOpts.ScoreFontSize, 1);
            numAccX.Value = (decimal)Math.Round(simOpts.AccX, 1);
            numAccY.Value = (decimal)Math.Round(simOpts.AccY, 1);
            numAccSz.Value = (decimal)Math.Round(simOpts.AccFontSize, 1);
            numRatioX.Value = (decimal)Math.Round(simOpts.RatioX, 1);
            numRatioY.Value = (decimal)Math.Round(simOpts.RatioY, 1);
            numRatioSz.Value = (decimal)Math.Round(simOpts.RatioFontSize, 1);
            numJcntX.Value = (decimal)Math.Round(simOpts.JudgeCntX, 1);
            numJcntY.Value = (decimal)Math.Round(simOpts.JudgeCntY, 1);
            numJcntSz.Value = (decimal)Math.Round(simOpts.JudgeCntFontSize, 1);
            UpdateSimEnableState();
            syncing = false;
        }

        void UpdateSimEnableState()
        {
            bool on = chkSimEnable.Checked;
            numOd.Enabled = chkAutoOsuOd.Enabled = chkScoreV2.Enabled = chkShowRatio.Enabled = chkShowJudgeCnt.Enabled = chkJudge6.Enabled = chkReplaceCombo.Enabled = chkResultCard.Enabled = on;
            numScoreX.Enabled = numScoreY.Enabled = numScoreSz.Enabled = on;
            numAccX.Enabled = numAccY.Enabled = numAccSz.Enabled = on;
            numRatioX.Enabled = numRatioY.Enabled = numRatioSz.Enabled = on && chkShowRatio.Checked;
            numJcntX.Enabled = numJcntY.Enabled = numJcntSz.Enabled = on && chkShowJudgeCnt.Checked;
        }

        void OnCanvasDragged()
        {
            SyncControlsFromModel();
            RefreshCanvas();
        }

        void AutoAvoidOriginalHud()
        {
            chkSimEnable.Checked = true;
            // Place cleanly right below whichever original HUD sits on the right side (or upper-right if right side is clear)
            double lowestRightY = 92.0;
            if (skinData.HasOrigScore && skinData.OrigScoreX > 65)
                lowestRightY = Math.Min(lowestRightY, skinData.OrigScoreY - Math.Max(6.5, skinData.OrigScoreSize * 1.55));
            if (skinData.HasOrigAcc && skinData.OrigAccX > 65)
                lowestRightY = Math.Min(lowestRightY, skinData.OrigAccY - Math.Max(6.0, skinData.OrigAccSize * 1.6));
            double baseY = Math.Max(42.0, Math.Min(84.0, lowestRightY));
            simOpts.ScoreX = 96.5; simOpts.ScoreY = Math.Round(baseY, 1);
            simOpts.AccX   = 96.5; simOpts.AccY   = Math.Round(baseY - 6.8, 1);
            simOpts.RatioX = 96.5; simOpts.RatioY = Math.Round(baseY - 12.5, 1);
            simOpts.JudgeCntX = 95.0; simOpts.JudgeCntY = Math.Round(Math.Max(26.0, baseY - 18.8), 1);
            SyncControlsFromModel();
            RefreshCanvas();
        }

        void ResetDefaultPositions()
        {
            var def = new OsuSimOptions();
            simOpts.ScoreX = def.ScoreX; simOpts.ScoreY = def.ScoreY; simOpts.ScoreFontSize = def.ScoreFontSize;
            simOpts.AccX = def.AccX; simOpts.AccY = def.AccY; simOpts.AccFontSize = def.AccFontSize;
            simOpts.RatioX = def.RatioX; simOpts.RatioY = def.RatioY; simOpts.RatioFontSize = def.RatioFontSize;
            simOpts.JudgeCntX = def.JudgeCntX; simOpts.JudgeCntY = def.JudgeCntY; simOpts.JudgeCntFontSize = def.JudgeCntFontSize;
            SyncControlsFromModel();
            RefreshCanvas();
        }

        void RefreshCanvas()
        {
            double effCut = chkLnCut.Checked ? (double)numLnCut.Value : skinData.DetectedLnCutPx;
            canvas.PreviewLnCutPx = effCut;
            canvas.Invalidate();
        }
    }

    internal sealed class PreviewCanvas : Control
    {
        readonly SkinPreviewData skin;
        readonly OsuSimOptions opts;
        public double PreviewLnCutPx;
        public event Action OverlayDragged;

        RectangleF stageRect;
        RectangleF[] dragRects = new RectangleF[4]; // 0=score, 1=acc, 2=ratio, 3=judge counts
        int activeDrag = -1;
        int hoverIdx = -1;
        PointF dragOffset;

        public PreviewCanvas(SkinPreviewData skinData, OsuSimOptions simOptions)
        {
            skin = skinData;
            opts = simOptions;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(20, 24, 30);
            Cursor = Cursors.Default;
        }

        RectangleF ComputeStageRect()
        {
            float pad = 10f;
            float availW = Math.Max(100, Width - pad * 2);
            float availH = Math.Max(60, Height - pad * 2);
            float w = availW, h = w * 9f / 16f;
            if (h > availH) { h = availH; w = h * 16f / 9f; }
            return new RectangleF((Width - w) * 0.5f, (Height - h) * 0.5f, w, h);
        }

        PointF PctToScreen(double xPct, double yPct)
        {
            float sx = stageRect.Left + (float)(xPct / 100.0) * stageRect.Width;
            float sy = stageRect.Bottom - (float)(yPct / 100.0) * stageRect.Height;
            return new PointF(sx, sy);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            stageRect = ComputeStageRect();
            float scale720 = stageRect.Height / 720f;

            // 1. Stage background + border
            using (var bg = new LinearGradientBrush(stageRect, Color.FromArgb(14, 18, 26), Color.FromArgb(8, 10, 16), 90f))
                g.FillRectangle(bg, stageRect);
            using (var gridPen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f))
            {
                for (int p = 10; p < 100; p += 10)
                {
                    float gx = stageRect.Left + stageRect.Width * p / 100f;
                    float gy = stageRect.Top + stageRect.Height * p / 100f;
                    g.DrawLine(gridPen, gx, stageRect.Top, gx, stageRect.Bottom);
                    g.DrawLine(gridPen, stageRect.Left, gy, stageRect.Right, gy);
                }
            }
            using (var border = new Pen(Color.FromArgb(80, 120, 140), 1.2f))
                g.DrawRectangle(border, stageRect.X, stageRect.Y, stageRect.Width, stageRect.Height);

            // 2. Track & lanes
            float trackL = stageRect.Left + (float)(skin.TrackLeftPct / 100.0) * stageRect.Width;
            float trackR = stageRect.Left + (float)(skin.TrackRightPct / 100.0) * stageRect.Width;
            float trackW = Math.Max(40f, trackR - trackL);
            int k = Math.Max(1, skin.Keys);
            float laneW = trackW / k;
            float hitY = stageRect.Bottom - (float)(skin.JudgeYPct / 100.0) * stageRect.Height;
            float noteH = Math.Max(10f, (float)skin.NoteHeight720 * scale720);

            using (var tb = new SolidBrush(skin.LaneBg))
                g.FillRectangle(tb, trackL, stageRect.Top, trackW, stageRect.Height);
            using (var lp = new Pen(Color.FromArgb(45, 255, 255, 255), 1f))
            {
                for (int i = 0; i <= k; i++)
                {
                    float x = trackL + i * laneW;
                    g.DrawLine(lp, x, stageRect.Top, x, stageRect.Bottom);
                }
            }

            // Receptors / keys at judgement line
            for (int i = 0; i < k; i++)
            {
                float lx = trackL + i * laneW;
                var keyBmp = skin.KeySprites != null && i < skin.KeySprites.Length ? skin.KeySprites[i] : null;
                if (keyBmp != null)
                {
                    float kh = Math.Min(stageRect.Bottom - hitY + noteH * 0.5f, laneW * keyBmp.Height / Math.Max(1f, keyBmp.Width));
                    g.DrawImage(keyBmp, new RectangleF(lx, hitY - noteH * 0.4f, laneW, Math.Max(noteH, kh)));
                }
                else
                {
                    using (var rp = new Pen(Color.FromArgb(120, 210, 225, 235), 1.4f))
                        g.DrawRectangle(rp, lx + 2, hitY - noteH * 0.5f, laneW - 4, noteH);
                }
            }
            using (var jp = new Pen(Color.FromArgb(200, 255, 92, 92), 2f))
                g.DrawLine(jp, trackL, hitY, trackR, hitY);

            // 3. Live Sample Notes + LN Cut Preview
            float cutScreen = (float)(PreviewLnCutPx * scale720);
            DrawSampleHold(g, 0, trackL, laneW, hitY - 125f * scale720, 275f * scale720, noteH, cutScreen, showAnnot: true);
            if (k >= 2)
            {
                // Medium hold + tap note closely above its true tail so user sees the read-gap open up in real time!
                float medHeadY = hitY - 95f * scale720;
                float medLen = 175f * scale720;
                DrawSampleHold(g, 1, trackL, laneW, medHeadY, medLen, noteH, cutScreen, showAnnot: false);
                DrawSampleTap(g, 1, trackL, laneW, medHeadY - medLen - 55f * scale720, noteH);
            }
            if (k >= 3)
            {
                // Short 80px hold showing safe clamping (never eats its own head!)
                DrawSampleHold(g, 2, trackL, laneW, hitY - 190f * scale720, 80f * scale720, noteH, cutScreen, showAnnot: false);
            }
            if (k >= 4)
            {
                DrawSampleTap(g, 3, trackL, laneW, hitY - 115f * scale720, noteH);
                DrawSampleTap(g, 3, trackL, laneW, hitY - 310f * scale720, noteH);
            }

            // 4. Original Skin Malody/osu! Score & Acc Badges
            if (skin.HasOrigScore)
                DrawOriginalBadge(g, "00984500", "原Score", skin.OrigScoreX, skin.OrigScoreY, skin.OrigScoreSize, scale720);
            if (skin.HasOrigAcc)
                DrawOriginalBadge(g, "99.42%", "原Acc", skin.OrigAccX, skin.OrigAccY, skin.OrigAccSize, scale720);

            // 5. Draggable Osu Sim Overlays (combo is exclusive: either native Malody combo or in-place Osu combo)
            for (int i = 0; i < 4; i++) dragRects[i] = RectangleF.Empty;
            if (opts.Enabled)
            {
                dragRects[0] = DrawOsuOverlay(g, 0, "OSU 00982410", Color.FromArgb(255, 217, 102), opts.ScoreX, opts.ScoreY, opts.ScoreFontSize);
                dragRects[1] = DrawOsuOverlay(g, 1, "OSU 99.38%", Color.FromArgb(124, 232, 255), opts.AccX, opts.AccY, opts.AccFontSize);
                if (opts.ReplaceNativeCombo)
                    DrawCenterBadge(g, "366", "Osu替换连击", 50.0, 76.0, 5.0);
                else
                    DrawOriginalBadge(g, "366", "原皮肤连击", 50.0, 76.0, 4.6, scale720);
                if (opts.ShowRatio)
                    dragRects[2] = DrawOsuOverlay(g, 2, "MA 12.40", Color.FromArgb(181, 242, 201), opts.RatioX, opts.RatioY, opts.RatioFontSize);
                if (opts.ShowJudgeCounts)
                    dragRects[3] = DrawJudgeCountOverlay(g, 3, opts);

                // Alignment snap guide line while dragging
                if (activeDrag >= 0)
                {
                    double ax = activeDrag == 0 ? opts.ScoreX : activeDrag == 1 ? opts.AccX : activeDrag == 2 ? opts.RatioX : opts.JudgeCntX;
                    double ay = activeDrag == 0 ? opts.ScoreY : activeDrag == 1 ? opts.AccY : activeDrag == 2 ? opts.RatioY : opts.JudgeCntY;
                    var pt = PctToScreen(ax, ay);
                    using (var gp = new Pen(Color.FromArgb(130, 124, 232, 255), 1f) { DashStyle = DashStyle.Dot })
                    {
                        g.DrawLine(gp, pt.X, stageRect.Top, pt.X, stageRect.Bottom);
                        g.DrawLine(gp, stageRect.Left, pt.Y, stageRect.Right, pt.Y);
                    }
                }
            }

            // Footer badge on canvas
            string hudInfo = string.Format(CultureInfo.InvariantCulture,
                "16:9 实时预览  ·  {0}K  ·  投机取巧: {1:0.#} px{2}",
                k, PreviewLnCutPx, opts.Enabled ? ("  ·  Osu模拟: OD " + opts.Od.ToString("0.0", CultureInfo.InvariantCulture) + (opts.ScoreV2 ? " v2" : " v1")) : "");
            float footEm = Math.Max(11f, stageRect.Height * 0.023f);
            using (var bf = new Font("Microsoft YaHei UI", footEm, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var bb = new SolidBrush(Color.FromArgb(170, 12, 16, 22)))
            using (var tb = new SolidBrush(Color.FromArgb(215, 230, 236)))
            {
                var sz = g.MeasureString(hudInfo, bf);
                var r = new RectangleF(stageRect.Left + 8, stageRect.Bottom - sz.Height - 8, sz.Width + 10, sz.Height + 4);
                g.FillRectangle(bb, r);
                g.DrawString(hudInfo, bf, tb, r.X + 5, r.Y + 2);
            }
        }

        void DrawSampleTap(Graphics g, int lane, float trackL, float laneW, float centerY, float noteH)
        {
            if (centerY < stageRect.Top + 6) return;
            float x = trackL + lane * laneW;
            var bmp = skin.TapSprites != null && lane < skin.TapSprites.Length ? skin.TapSprites[lane] : null;
            if (bmp != null)
                g.DrawImage(bmp, new RectangleF(x, centerY - noteH * 0.5f, laneW, noteH));
            else
            {
                Color c = (lane == 0 || lane == skin.Keys - 1) ? Color.FromArgb(225, 232, 240) : Color.FromArgb(92, 188, 255);
                using (var b = new SolidBrush(c))
                    g.FillRectangle(b, x + 2, centerY - noteH * 0.5f, laneW - 4, noteH);
            }
        }

        void DrawSampleHold(Graphics g, int lane, float trackL, float laneW, float headY, float trueLen, float noteH, float cutPx, bool showAnnot)
        {
            float x = trackL + lane * laneW;
            float trueTailY = headY - trueLen;
            float visLen = Math.Max(0f, trueLen - cutPx);
            float visTailY = headY - visLen;

            // Ghost outline of original true release tail when LN cut is active
            if (cutPx > 1f)
            {
                using (var gb = new SolidBrush(Color.FromArgb(35, 255, 160, 70)))
                    g.FillRectangle(gb, x + 3, trueTailY, laneW - 6, Math.Min(trueLen, cutPx));
                using (var gp = new Pen(Color.FromArgb(190, 255, 185, 80), 1.3f) { DashStyle = DashStyle.Dash })
                    g.DrawRectangle(gp, x + 3, trueTailY, laneW - 6, Math.Min(trueLen, cutPx));
            }

            // Visible hold body
            if (visLen > 1f)
            {
                var bodyBmp = skin.BodySprites != null && lane < skin.BodySprites.Length ? skin.BodySprites[lane] : null;
                if (bodyBmp != null)
                    g.DrawImage(bodyBmp, new RectangleF(x, visTailY, laneW, visLen));
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(165, 130, 200, 235)))
                        g.FillRectangle(b, x + 4, visTailY, laneW - 8, visLen);
                }
                // Preserved tail cap on shortened tail!
                var tailBmp = skin.TailSprites != null && lane < skin.TailSprites.Length ? skin.TailSprites[lane] : null;
                if (tailBmp != null)
                    g.DrawImage(tailBmp, new RectangleF(x, visTailY - noteH * 0.5f, laneW, noteH));
                else
                {
                    using (var tb = new SolidBrush(Color.FromArgb(220, 175, 225, 250)))
                        g.FillPie(tb, x + 4, visTailY - noteH * 0.35f, laneW - 8, noteH * 0.7f, 180, 180);
                }
            }

            // Hold head on top (always intact even on short holds!)
            var headBmp = skin.HeadSprites != null && lane < skin.HeadSprites.Length ? skin.HeadSprites[lane] : null;
            if (headBmp != null)
                g.DrawImage(headBmp, new RectangleF(x, headY - noteH * 0.5f, laneW, noteH));
            else
                DrawSampleTap(g, lane, trackL, laneW, headY, noteH);

            if (showAnnot && cutPx > 4f)
            {
                float bx = x - 6;
                float annEm = Math.Max(11f, stageRect.Height * 0.022f);
                using (var pen = new Pen(Color.FromArgb(230, 255, 195, 90), 1.4f))
                using (var font = new Font("Microsoft YaHei UI", annEm, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(Color.FromArgb(255, 210, 110)))
                {
                    float yBot = Math.Min(headY, trueTailY + cutPx);
                    g.DrawLine(pen, bx, trueTailY, bx, yBot);
                    g.DrawLine(pen, bx - 4, trueTailY, bx + 2, trueTailY);
                    g.DrawLine(pen, bx - 4, yBot, bx + 2, yBot);
                    string lbl = string.Format(CultureInfo.InvariantCulture, "缩短 {0:0.#}px", PreviewLnCutPx);
                    var sz = g.MeasureString(lbl, font);
                    g.DrawString(lbl, font, brush, Math.Max(stageRect.Left + 4, bx - sz.Width - 6), (trueTailY + yBot - sz.Height) * 0.5f);
                }
            }
        }

        void DrawOriginalBadge(Graphics g, string sample, string tag, double xPct, double yPct, double fontPct, float scale720)
        {
            var pt = PctToScreen(xPct, yPct);
            float em = Math.Max(10f, (float)(fontPct / 100.0 * stageRect.Height * 0.72));
            float tagEm = Math.Max(10f, stageRect.Height * 0.020f);
            using (var f = new Font("Consolas", em, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tf = new Font("Microsoft YaHei UI", tagEm, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(sample, f);
                var tsz = g.MeasureString(tag, tf);
                float left = xPct > 65 ? pt.X - sz.Width : (xPct < 35 ? pt.X : pt.X - sz.Width * 0.5f);
                var rect = new RectangleF(left - 4, pt.Y - sz.Height * 0.5f - 2, sz.Width + 8, sz.Height + 4);
                using (var bg = new SolidBrush(Color.FromArgb(110, 45, 52, 64)))
                using (var pen = new Pen(Color.FromArgb(140, 160, 175, 190), 1f) { DashStyle = DashStyle.Dash })
                using (var txt = new SolidBrush(Color.FromArgb(200, 220, 232)))
                using (var tagB = new SolidBrush(Color.FromArgb(165, 185, 200)))
                {
                    g.FillRectangle(bg, rect);
                    g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                    g.DrawString(sample, f, txt, rect.X + 4, rect.Y + 2);
                    float tagY = rect.Y - tsz.Height - 1;
                    if (tagY < stageRect.Top + 2) tagY = rect.Bottom + 1;
                    g.DrawString(tag, tf, tagB, rect.X, tagY);
                }
            }
        }

        void DrawCenterBadge(Graphics g, string sample, string tag, double xPct, double yPct, double fontPct)
        {
            var pt = PctToScreen(xPct, yPct);
            float em = Math.Max(11f, (float)(fontPct / 100.0 * stageRect.Height * 0.78));
            float tagEm = Math.Max(9.5f, stageRect.Height * 0.019f);
            using (var f = new Font("Consolas", em, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tf = new Font("Microsoft YaHei UI", tagEm, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(sample, f);
                var tsz = g.MeasureString(tag, tf);
                var rect = new RectangleF(pt.X - sz.Width * 0.5f - 6, pt.Y - sz.Height * 0.5f - 2, sz.Width + 12, sz.Height + 4);
                using (var bg = new SolidBrush(Color.FromArgb(115, 18, 28, 36)))
                using (var pen = new Pen(Color.FromArgb(170, 255, 255, 255), 1.1f) { DashStyle = DashStyle.Dash })
                using (var br = new SolidBrush(Color.White))
                using (var tb = new SolidBrush(Color.FromArgb(185, 225, 238)))
                {
                    g.FillRectangle(bg, rect);
                    g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                    g.DrawString(sample, f, br, pt.X - sz.Width * 0.5f, pt.Y - sz.Height * 0.5f);
                    g.DrawString(tag, tf, tb, pt.X - tsz.Width * 0.5f, rect.Top - tsz.Height - 1);
                }
            }
        }

        RectangleF DrawOsuOverlay(Graphics g, int idx, string sample, Color color, double xPct, double yPct, double fontPct)
        {
            var pt = PctToScreen(xPct, yPct);
            float em = Math.Max(9f, (float)(fontPct / 100.0 * stageRect.Height * 0.76));
            using (var f = new Font("Consolas", em, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(sample, f);
                // Pivot = 5 (MiddleRight): right edge sits at pt.X, vertical center at pt.Y
                var rect = new RectangleF(pt.X - sz.Width - 4, pt.Y - sz.Height * 0.5f - 2, sz.Width + 8, sz.Height + 4);
                bool hl = activeDrag == idx || hoverIdx == idx;
                using (var bg = new SolidBrush(Color.FromArgb(hl ? 165 : 105, 18, 28, 36)))
                using (var pen = new Pen(hl ? Color.White : Color.FromArgb(190, color), hl ? 1.8f : 1.1f))
                using (var br = new SolidBrush(color))
                {
                    g.FillRectangle(bg, rect);
                    g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                    g.DrawString(sample, f, br, rect.X + 4, rect.Y + 2);
                }
                return rect;
            }
        }

        RectangleF DrawJudgeCountOverlay(Graphics g, int idx, OsuSimOptions o)
        {
            double jfs = Math.Max(1.0, Math.Min(12.0, o.JudgeCntFontSize));
            double jStep = Math.Max(2.2, jfs * 1.38);
            string hdr = string.Format(CultureInfo.InvariantCulture, "OD{0:0.0} {1} · 尾判关", o.Od, o.ScoreV2 ? "V2" : "V1");
            string[] lines = { hdr, "彩300 312", "300 48", "200 5", "100 1", "50 0", "MISS 0" };
            Color[] colors =
            {
                Color.FromArgb(184, 208, 216),
                Color.FromArgb(132, 245, 255),
                Color.FromArgb(255, 217, 102),
                Color.FromArgb(102, 217, 255),
                Color.FromArgb(124, 255, 155),
                Color.FromArgb(214, 150, 255),
                Color.FromArgb(255, 112, 112),
            };
            float em = Math.Max(8f, (float)(jfs / 100.0 * stageRect.Height * 0.76));
            float hdrEm = Math.Max(7.5f, em * 0.88f);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            var pts = new PointF[lines.Length];
            var szs = new SizeF[lines.Length];
            using (var f = new Font("Consolas", em, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var hf = new Font("Microsoft YaHei UI", hdrEm, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    double yPct = Math.Max(1.0, Math.Min(99.0, o.JudgeCntY - jStep * i));
                    pts[i] = PctToScreen(o.JudgeCntX, yPct);
                    szs[i] = g.MeasureString(lines[i], i == 0 ? hf : f);
                    float lx = pts[i].X - szs[i].Width;
                    float ty = pts[i].Y - szs[i].Height * 0.5f;
                    minX = Math.Min(minX, lx);
                    minY = Math.Min(minY, ty);
                    maxX = Math.Max(maxX, pts[i].X);
                    maxY = Math.Max(maxY, ty + szs[i].Height);
                }
                var rect = new RectangleF(minX - 5, minY - 3, (maxX - minX) + 10, (maxY - minY) + 6);
                bool hl = activeDrag == idx || hoverIdx == idx;
                using (var bg = new SolidBrush(Color.FromArgb(hl ? 165 : 100, 18, 28, 36)))
                using (var pen = new Pen(hl ? Color.White : Color.FromArgb(150, 140, 165, 225), hl ? 1.8f : 1.0f))
                {
                    g.FillRectangle(bg, rect);
                    g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                }
                for (int i = 0; i < lines.Length; i++)
                {
                    using (var br = new SolidBrush(colors[i]))
                        g.DrawString(lines[i], i == 0 ? hf : f, br, pts[i].X - szs[i].Width, pts[i].Y - szs[i].Height * 0.5f);
                }
                return rect;
            }
        }

        int HitTestOverlay(Point p)
        {
            if (!opts.Enabled) return -1;
            for (int i = 3; i >= 0; i--)
                if (!dragRects[i].IsEmpty && dragRects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = HitTestOverlay(e.Location);
            if (hit >= 0)
            {
                activeDrag = hit;
                double curX = hit == 0 ? opts.ScoreX : hit == 1 ? opts.AccX : hit == 2 ? opts.RatioX : opts.JudgeCntX;
                double curY = hit == 0 ? opts.ScoreY : hit == 1 ? opts.AccY : hit == 2 ? opts.RatioY : opts.JudgeCntY;
                var anchor = PctToScreen(curX, curY);
                dragOffset = new PointF(anchor.X - e.X, anchor.Y - e.Y);
                Capture = true;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (activeDrag >= 0 && stageRect.Width > 10 && stageRect.Height > 10)
            {
                float ax = e.X + dragOffset.X;
                float ay = e.Y + dragOffset.Y;
                double xPct = Math.Max(0, Math.Min(100, Math.Round((ax - stageRect.Left) / stageRect.Width * 100.0, 1)));
                double yPct = Math.Max(0, Math.Min(100, Math.Round((stageRect.Bottom - ay) / stageRect.Height * 100.0, 1)));

                // Gentle X-snap to sibling overlays within 1.2% so Score / Acc / Ratio / JudgeCnt align cleanly!
                double[] sibX = { opts.ScoreX, opts.AccX, opts.RatioX, opts.JudgeCntX };
                for (int i = 0; i < 4; i++)
                {
                    if (i == activeDrag) continue;
                    if (Math.Abs(xPct - sibX[i]) <= 1.2) { xPct = sibX[i]; break; }
                }

                if (activeDrag == 0) { opts.ScoreX = xPct; opts.ScoreY = yPct; }
                else if (activeDrag == 1) { opts.AccX = xPct; opts.AccY = yPct; }
                else if (activeDrag == 2) { opts.RatioX = xPct; opts.RatioY = yPct; }
                else { opts.JudgeCntX = xPct; opts.JudgeCntY = yPct; }
                OverlayDragged?.Invoke();
                return;
            }
            int h = HitTestOverlay(e.Location);
            if (h != hoverIdx)
            {
                hoverIdx = h;
                Cursor = h >= 0 ? Cursors.SizeAll : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (activeDrag >= 0)
            {
                activeDrag = -1;
                Capture = false;
                Invalidate();
            }
        }
    }
}
