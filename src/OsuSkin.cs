using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal struct OsuColor
    {
        public byte R, G, B, A;
        public bool HasValue;

        public OsuColor(byte r, byte g, byte b, byte a = 255)
        {
            R = r; G = g; B = b; A = a; HasValue = true;
        }

        public static OsuColor White => new OsuColor(255, 255, 255, 255);
        public static OsuColor Black => new OsuColor(0, 0, 0, 255);

        // LegacyColourCompatibility.DisallowZeroAlpha
        public OsuColor DisallowZeroAlpha() => A == 0 ? new OsuColor(R, G, B, 255) : this;

        // LegacyColourCompatibility.ApplyWithDoubledAlpha
        public double DoubledAlpha()
        {
            if (A == 0) return 0;
            double a = A / 255.0;
            return a * a;
        }

        public int ManiaOpacity => (int)Math.Round(DoubledAlpha() * 100.0);
        public string HexRgb => string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", R, G, B);
        public string IniRgba => A == 255
            ? string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", R, G, B)
            : string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}", R, G, B, A);

        public static bool TryParse(string text, out OsuColor color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Split(',');
            if (parts.Length < 3) return false;
            int[] v = new int[4];
            v[3] = 255;
            for (int i = 0; i < Math.Min(4, parts.Length); i++)
            {
                if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    return false;
                v[i] = Math.Max(0, Math.Min(255, (int)Math.Round(d)));
            }
            color = new OsuColor((byte)v[0], (byte)v[1], (byte)v[2], (byte)v[3]);
            return true;
        }
    }

    internal sealed class OsuSprite
    {
        public string SourcePath;
        public byte[] PngBytes;
        public int PixelWidth, PixelHeight;
        public double ScaleAdjust; // 2.0 for @2x, 1.0 for 1x
        public double DisplayWidth => PixelWidth / ScaleAdjust;   // in osu 768p units
        public double DisplayHeight => PixelHeight / ScaleAdjust; // in osu 768p units
        public bool IsTransparent;
        public bool NormalizedUltraTall;
        public int RawWidth;
        public int PercyTopTransparentPx;
        public byte[] BakedTailCapPngBytes;
        public int BakedTailCapHeight;
        public byte[] TiledTopBodyPngBytes;

        // Some Percy skins cover the normal tail with a solid rectangle in
        // the lane colour. Only classify fully covered, single-colour images.
        // A dark outline, a transparent cutout or any artwork must survive.
        OsuColor? solidTail;
        public bool IsLaneMask(OsuColor lane)
        {
            if (lane.A != 255 || IsTransparent) return false;
            if (!solidTail.HasValue)
            {
                using (var input = new MemoryStream(PngBytes, false))
                using (var bmp = new Bitmap(input))
                    solidTail = SolidRectangle(bmp);
            }
            var c = solidTail.Value;
            return c.HasValue && c.R == lane.R && c.G == lane.G && c.B == lane.B;
        }

        static OsuColor SolidRectangle(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[bmp.Width*4];
                var c = default(OsuColor);
                for (int y=0; y<bmp.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                    if (y==0) c = new OsuColor(row[2],row[1],row[0]);
                    // Permit a uniformly antialiased outer edge, not interior
                    // alpha artwork (black silhouettes can be real tails).
                    bool edgeRow = y==0 || y==bmp.Height-1;
                    for (int p=0; p<row.Length; p+=4)
                        if (row[p+3]==0 || (!edgeRow && p>0 && p+4<row.Length && row[p+3]!=255) ||
                            row[p]!=c.B || row[p+1]!=c.G || row[p+2]!=c.R)
                            return default;
                }
                return c;
            }
            finally { bmp.UnlockBits(data); }
        }
    }

    internal sealed class OsuAnim
    {
        public bool HasMoreFrames;
        public int JudgeFps;
        public bool StableDefault, CompactJudge;
        public readonly List<OsuSprite> Frames = new List<OsuSprite>();
        public bool ExplicitMissing;
        public bool IsEmpty => Frames.Count == 0;
        public bool IsAllTransparent => Frames.Count == 0 || Frames.All(f => f.IsTransparent);
        public OsuSprite First => Frames.Count > 0 ? Frames[0] : null;
    }

    internal sealed class OsuManiaSection
    {
        public readonly int Keys;
        public readonly double[] ColumnWidth;
        public readonly double[] ColumnSpacing;
        public readonly double[] ColumnLineWidth;
        public readonly double[] LightingNWidth;
        public readonly double[] LightingLWidth;
        public readonly Dictionary<string, OsuColor> Colours = new Dictionary<string, OsuColor>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> Flips = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public double ColumnStart = 136;
        public double WidthForNoteHeightScale;
        public double HitPosition = 402;   // 480p from top, clamped [240..480]
        public double LightPosition = 413; // 480p from top
        public double ScorePosition = 300; // 480p from top (judgement Y)
        public double ComboPosition = 111; // 480p from top
        public double BarlineHeight = 1.2; // 768p pixels
        public bool ShowJudgementLine = true;
        public bool KeysUnderNotes;
        public bool UpsideDown;
        public int LightFramePerSecond = 60;
        public int SpecialStyle; // 0=None, 1=Left, 2=Right
        public int? NoteBodyStyle; // null -> version < 2.5 ? 0 (Stretch) : 3 (RepeatBottom)
        public bool SplitStages;
        public double StageSeparation = 40;

        public OsuManiaSection(int keys)
        {
            Keys = keys;
            ColumnWidth = new double[keys];
            ColumnSpacing = new double[Math.Max(0, keys - 1)];
            ColumnLineWidth = new double[keys + 1];
            LightingNWidth = new double[keys];
            LightingLWidth = new double[keys];
            for (int i = 0; i < keys; i++) ColumnWidth[i] = 30;
            for (int i = 0; i <= keys; i++) ColumnLineWidth[i] = 2;
        }

        public double MinimumColumnWidth => ColumnWidth.Length > 0 ? ColumnWidth.Min() : 30;
        public double EffectiveNoteHeightRefWidth => WidthForNoteHeightScale > 0 ? WidthForNoteHeightScale : MinimumColumnWidth;

        public int EffectiveNoteBodyStyle(decimal skinVersion)
            => NoteBodyStyle ?? (skinVersion < 2.5m ? 0 : 3);

        public double ExplosionScale(int col, decimal skinVersion)
        {
            if (skinVersion < 2.5m) return 1.0;
            double w = col >= 0 && col < LightingNWidth.Length && LightingNWidth[col] > 0
                ? LightingNWidth[col] : ColumnWidth[col];
            return w / 30.0;
        }

        public double HoldLightScale(int col, decimal skinVersion)
        {
            if (skinVersion < 2.5m) return 1.0;
            double w = col >= 0 && col < LightingLWidth.Length && LightingLWidth[col] > 0
                ? LightingLWidth[col] : ColumnWidth[col];
            return w / 30.0;
        }

        public OsuColor GetColour(string key, OsuColor fallback)
            => Colours.TryGetValue(key, out var c) && c.HasValue ? c : fallback;

        public string GetImage(string key)
            => Images.TryGetValue(key, out var v) ? v : null;

        public bool FlipWhenUpsideDown(string key, bool defaultFlip = true)
            => Flips.TryGetValue(key, out int v) ? v != 0 : defaultFlip;

        // Matches osu!lazer LegacyManiaColumnElement + osu!stable SpecialStyle
        public string FallbackSymbol(int col)
        {
            if (SpecialStyle == 1 && Keys > 1)
            {
                if (col == 0) return "S";
                int rem = Keys - 1, idx = col - 1;
                int dist = Math.Min(idx, rem - 1 - idx);
                return dist % 2 == 0 ? "1" : "2";
            }
            if (SpecialStyle == 2 && Keys > 1)
            {
                if (col == Keys - 1) return "S";
                int rem = Keys - 1, idx = col;
                int dist = Math.Min(idx, rem - 1 - idx);
                return dist % 2 == 0 ? "1" : "2";
            }
            if (Keys % 2 == 1 && col == Keys / 2) return "S";
            int d = Math.Min(col, Keys - 1 - col);
            return d % 2 == 0 ? "1" : "2";
        }
    }

    internal sealed class OsuSkin
    {
        public const double StableScale = 1.6;        // 480p -> 768p
        public const double Unit480To720 = 1.5;       // 720 / 480
        public const double Unit768To720 = 0.9375;    // 720 / 768
        // Official ppy/osu LegacyManiaJudgementPiece holds hit judgements at 0.70x steady scale.
        // Without this factor (plus an upper bound for mis-tagged 1x artwork), converted judges look ~1.5-2x oversized.
        public const double ManiaJudgeScale = 0.70;
        public const double StageHintScaleY = 0.9 * 1.6025; // LegacyHitTarget.cs:45

        readonly Archive archive;
        readonly string root;
        readonly Dictionary<string, string> fileIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, OsuSprite> spriteCache = new Dictionary<string, OsuSprite>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> warnedSet = new HashSet<string>();

        public readonly List<string> Warnings = new List<string>();
        public readonly SortedDictionary<int, OsuManiaSection> Mania = new SortedDictionary<int, OsuManiaSection>();
        public readonly Dictionary<string, OsuColor> GlobalColours = new Dictionary<string, OsuColor>(StringComparer.OrdinalIgnoreCase);

        public string Name = "";
        public string Author = "";
        public decimal Version = 1.0m;
        public bool VersionSpecified;
        public int AnimationFramerate = -1; // -1 = default (frameCount fps or 60)
        public string ScorePrefix = "score";
        public int ScoreOverlap;
        public string ComboPrefix = "score";
        public int ComboOverlap;
        public bool HasSkinIni;
        public string RootDir => root;
        internal string SourcePath => archive.Filename;
        string judgeDirectory;

        // Hit300 etc. belong to a [Mania] section. osu!standard's hit300
        // and hit300g are unrelated, including in mixed-mode skins.
        internal OsuAnim JudgeAnimation(OsuManiaSection section, string grade)
        {
            string custom = section?.GetImage("Hit" + grade);
            string name = "mania-hit" + grade;
            var anim = ResolveAnimation(custom, name);
            anim.JudgeFps = AnimationFramerate;
            if (!anim.IsEmpty) return anim;
            if (!string.IsNullOrWhiteSpace(custom))
            {
                var stem = Path.GetFileName(NormalizeLookupBase(custom) ?? "");
                if (Regex.IsMatch(stem, @"^_?(?:blank|empty|none|transparent|invisible|hide|null)$", RegexOptions.IgnoreCase))
                {
                    anim.Frames.Add(new OsuSprite { PngBytes=MakeTransparentPng(), IsTransparent=true,
                        PixelWidth=1, PixelHeight=1, ScaleAdjust=1, SourcePath=custom });
                    return anim;
                }
                anim = ResolveAnimation(null, name);
                anim.JudgeFps = AnimationFramerate;
                Warn("找不到判定图 " + custom + "，尝试使用 " + name + "。");
                if (!anim.IsEmpty) return anim;
            }
            // Only infer a folder if the root contains no grades and exactly
            // one directory contains a complete set. Never mix alternate sets.
            if (judgeDirectory == null)
            {
                var folders = fileIndex.Keys.Where(k => Regex.IsMatch(k,
                    @"(?:^|/)mania-hit(300g|300|200|100|50|0)(-0)?(@2x)?\.(png|jpe?g)$",RegexOptions.IgnoreCase))
                    .GroupBy(Archive.Dir,StringComparer.OrdinalIgnoreCase).ToList();
                judgeDirectory = "";
                if (!folders.Any(g => g.Key.Length == 0))
                {
                    var sets = folders.Where(g => g.Select(k => Regex.Match(Path.GetFileName(k),
                        @"^mania-hit(300g|300|200|100|50|0)",RegexOptions.IgnoreCase).Groups[1].Value)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count()==6).ToArray();
                    if (sets.Length == 1)
                    {
                        judgeDirectory=sets[0].Key+"/";
                        Warn("从 " + judgeDirectory + " 读取唯一完整的 mania 判定图组。");
                    }
                }
            }
            if (judgeDirectory.Length > 0)
            {
                anim = ResolveAnimation(null, judgeDirectory + name);
                anim.JudgeFps = AnimationFramerate;
            }
            return anim;
        }

        public void Warn(string msg)
        {
            if (warnedSet.Add(msg) && Warnings.Count < 120) Warnings.Add(msg);
        }

        public OsuSkin(Archive archive, string fallbackName = "")
        {
            this.archive = archive;
            string iniPath = FindSkinIni(archive);
            HasSkinIni = iniPath != null;
            root = iniPath != null ? Archive.Dir(iniPath) : DetectAssetRoot(archive);

            string prefix = root.Length == 0 ? "" : root + "/";
            foreach (string raw in archive.Names)
            {
                if (prefix.Length > 0 && !raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string rel = raw.Substring(prefix.Length);
                if (!fileIndex.ContainsKey(rel)) fileIndex.Add(rel, raw);
            }

            if (iniPath != null) ParseSkinIni(archive.Text(iniPath));
            if (string.IsNullOrWhiteSpace(Name)) Name = fallbackName;

            // If skin.ini had no [Mania] sections (or no skin.ini), detect default mania sprites (e.g. 4K/7K)
            if (Mania.Count == 0 && HasAnyDefaultManiaSprite())
            {
                Mania[4] = new OsuManiaSection(4);
                Warn("skin.ini 未定义 [Mania] 段落，检测到默认 mania 素材，按默认 4K 规则解析。");
            }
        }

        internal static string FindSkinIni(Archive archive)
        {
            var matches = archive.Names
                .Where(n => Path.GetFileName(n).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Count(c => c == '/'))
                .ToList();
            if (matches.Count == 0) return null;
            int minDepth = matches[0].Count(c => c == '/');
            if (matches.Count(m => m.Count(c => c == '/') == minDepth) > 1)
                throw new InvalidDataException("压缩包内存在多个同级 skin.ini，请分别转换对应皮肤目录。");
            return matches[0];
        }

        static string DetectAssetRoot(Archive archive)
        {
            var maniaFile = archive.Names
                .Where(n => Regex.IsMatch(Path.GetFileName(n), @"^mania-(?:note|key)", RegexOptions.IgnoreCase))
                .OrderBy(n => n.Count(c => c == '/'))
                .FirstOrDefault();
            return maniaFile == null ? "" : Archive.Dir(maniaFile);
        }

        bool HasAnyDefaultManiaSprite()
        {
            return fileIndex.Keys.Any(k =>
                Regex.IsMatch(Path.GetFileName(k), @"^mania-(?:note|key)(?:1|2|s)(?:@2x)?\.png$", RegexOptions.IgnoreCase));
        }

        static string StripComment(string line)
        {
            int idx = line.IndexOf("//", StringComparison.Ordinal);
            return idx >= 0 ? line.Substring(0, idx) : line;
        }

        static bool SplitKeyVal(string line, out string key, out string val)
        {
            key = ""; val = "";
            int colon = line.IndexOf(':');
            if (colon <= 0) return false;
            key = line.Substring(0, colon).Trim();
            val = line.Substring(colon + 1).Trim();
            return key.Length > 0;
        }

        void ParseSkinIni(string content)
        {
            string section = "";
            OsuManiaSection currentMania = null;
            bool duplicateMania = false;
            var pendingManiaLines = new List<string>();
            bool comboPrefixSet = false;
            bool comboOverlapSet = false;

            foreach (string rawLine in content.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string line = StripComment(rawLine).Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    currentMania = null;
                    duplicateMania = false;
                    pendingManiaLines.Clear();
                    continue;
                }

                if (!SplitKeyVal(line, out string key, out string val)) continue;

                if (section.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    if (key.Equals("Name", StringComparison.OrdinalIgnoreCase)) Name = val;
                    else if (key.Equals("Author", StringComparison.OrdinalIgnoreCase)) Author = val;
                    else if (key.Equals("Version", StringComparison.OrdinalIgnoreCase))
                    {
                        VersionSpecified = true;
                        if (val.Equals("latest", StringComparison.OrdinalIgnoreCase)) Version = 2.7m;
                        else if (decimal.TryParse(val, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal dec))
                            Version = dec;
                    }
                    else if (key.Equals("AnimationFramerate", StringComparison.OrdinalIgnoreCase) &&
                             int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps))
                    {
                        AnimationFramerate = fps;
                    }
                }
                else if (section.Equals("Fonts", StringComparison.OrdinalIgnoreCase))
                {
                    if (key.Equals("ScorePrefix", StringComparison.OrdinalIgnoreCase)) ScorePrefix = val;
                    else if (key.Equals("ScoreOverlap", StringComparison.OrdinalIgnoreCase) &&
                             int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int so)) ScoreOverlap = so;
                    else if (key.Equals("ComboPrefix", StringComparison.OrdinalIgnoreCase)) { ComboPrefix = val; comboPrefixSet = true; }
                    else if (key.Equals("ComboOverlap", StringComparison.OrdinalIgnoreCase) &&
                             int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int co)) { ComboOverlap = co; comboOverlapSet = true; }
                }
                else if (section.Equals("Colours", StringComparison.OrdinalIgnoreCase))
                {
                    if (OsuColor.TryParse(val, out var col)) GlobalColours[key] = col;
                }
                else if (section.Equals("Mania", StringComparison.OrdinalIgnoreCase))
                {
                    if (key.Equals("Keys", StringComparison.OrdinalIgnoreCase))
                    {
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) && k >= 1 && k <= 18)
                        {
                            // Match LegacyManiaSkinDecoder.cs:47 — first section for a given Keys wins.
                            if (Mania.ContainsKey(k))
                            {
                                duplicateMania = true;
                                currentMania = null;
                                pendingManiaLines.Clear();
                            }
                            else
                            {
                                duplicateMania = false;
                                currentMania = new OsuManiaSection(k);
                                Mania.Add(k, currentMania);
                                foreach (string pending in pendingManiaLines)
                                    ApplyManiaLine(currentMania, pending);
                                pendingManiaLines.Clear();
                            }
                        }
                    }
                    else if (!duplicateMania)
                    {
                        if (currentMania != null) ApplyManiaLine(currentMania, line);
                        else pendingManiaLines.Add(line);
                    }
                }
            }

            if (!comboPrefixSet) ComboPrefix = ScorePrefix;
            if (!comboOverlapSet) ComboOverlap = ScoreOverlap;
        }

        static void ParseFloatArray(string val, double[] target)
        {
            var parts = val.Split(',');
            for (int i = 0; i < parts.Length && i < target.Length; i++)
            {
                if (double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    target[i] = d;
                else
                    target[i] = 0;
            }
        }

        static double ParseFloat(string val, double fallback)
            => double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : fallback;

        static int ParseInt(string val, int fallback)
            => int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

        static void ApplyManiaLine(OsuManiaSection m, string line)
        {
            if (!SplitKeyVal(line, out string key, out string val)) return;
            switch (key)
            {
                case "ColumnStart": m.ColumnStart = ParseFloat(val, m.ColumnStart); break;
                case "ColumnWidth": ParseFloatArray(val, m.ColumnWidth); break;
                case "ColumnSpacing": ParseFloatArray(val, m.ColumnSpacing); break;
                case "ColumnLineWidth": ParseFloatArray(val, m.ColumnLineWidth); break;
                case "LightingNWidth": ParseFloatArray(val, m.LightingNWidth); break;
                case "LightingLWidth": ParseFloatArray(val, m.LightingLWidth); break;
                case "BarlineHeight": m.BarlineHeight = Math.Max(0, ParseFloat(val, m.BarlineHeight)); break;
                case "HitPosition": m.HitPosition = Math.Max(240, Math.Min(480, ParseFloat(val, m.HitPosition))); break;
                case "LightPosition": m.LightPosition = ParseFloat(val, m.LightPosition); break;
                case "ScorePosition": m.ScorePosition = ParseFloat(val, m.ScorePosition); break;
                case "ComboPosition": m.ComboPosition = ParseFloat(val, m.ComboPosition); break;
                case "WidthForNoteHeightScale": m.WidthForNoteHeightScale = Math.Max(0, ParseFloat(val, 0)); break;
                case "JudgementLine": m.ShowJudgementLine = val == "1"; break;
                case "KeysUnderNotes": m.KeysUnderNotes = val == "1"; break;
                case "UpsideDown": m.UpsideDown = val == "1"; break;
                case "SplitStages": m.SplitStages = val == "1"; break;
                case "StageSeparation": m.StageSeparation = ParseFloat(val, m.StageSeparation); break;
                case "SpecialStyle": m.SpecialStyle = ParseInt(val, 0); break;
                case "NoteBodyStyle":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bs)) m.NoteBodyStyle = bs;
                    break;
                case "LightFramePerSecond":
                    int lfps = ParseInt(val, 60);
                    m.LightFramePerSecond = lfps > 0 ? lfps : 24;
                    break;
                default:
                    if (key.StartsWith("Colour", StringComparison.OrdinalIgnoreCase))
                    {
                        if (OsuColor.TryParse(val, out var c)) m.Colours[key] = c;
                    }
                    else if (key.StartsWith("NoteImage", StringComparison.OrdinalIgnoreCase) ||
                             key.StartsWith("KeyImage", StringComparison.OrdinalIgnoreCase) ||
                             key.StartsWith("Hit", StringComparison.OrdinalIgnoreCase) ||
                             key.StartsWith("Stage", StringComparison.OrdinalIgnoreCase) ||
                             key.StartsWith("Lighting", StringComparison.OrdinalIgnoreCase))
                    {
                        m.Images[key] = val;
                    }
                    else if (key.StartsWith("NoteFlipWhenUpsideDown", StringComparison.OrdinalIgnoreCase) ||
                             key.StartsWith("KeyFlipWhenUpsideDown", StringComparison.OrdinalIgnoreCase))
                    {
                        m.Flips[key] = ParseInt(val, 1);
                    }
                    break;
            }
        }

        static string NormalizeLookupBase(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim().Trim('"', '\'').Replace('\\', '/');
            // Match LegacySkin.cs:679 — strip @2x if explicitly written in skin.ini
            s = Regex.Replace(s, @"@2x", "", RegexOptions.IgnoreCase);
            // Strip common image extension if present
            if (Regex.IsMatch(s, @"\.(png|jpg|jpeg)$", RegexOptions.IgnoreCase))
                s = s.Substring(0, s.LastIndexOf('.'));
            s = s.TrimStart('/');
            return s.Length == 0 ? null : s;
        }

        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };

        string FindExactImageFile(string basePath, out double scaleAdjust)
        {
            scaleAdjust = 1.0;
            if (string.IsNullOrEmpty(basePath)) return null;
            foreach (string ext in ImageExtensions)
            {
                string hi = basePath + "@2x" + ext;
                if (fileIndex.TryGetValue(hi, out string archivePath))
                {
                    scaleAdjust = 2.0;
                    return archivePath;
                }
            }
            foreach (string ext in ImageExtensions)
            {
                string lo = basePath + ext;
                if (fileIndex.TryGetValue(lo, out string archivePath))
                {
                    scaleAdjust = 1.0;
                    return archivePath;
                }
            }
            return null;
        }

        public OsuSprite LoadSprite(string basePath, bool allowUltraTall = false)
        {
            string norm = NormalizeLookupBase(basePath);
            if (norm == null) return null;
            string path = FindExactImageFile(norm, out double scale);
            if (path == null) return null;
            return DecodeArchiveImage(path, scale, allowUltraTall);
        }

        public OsuAnim ResolveAnimation(string customValue, string defaultBase, bool allowAnim = true, bool allowUltraTall = false, bool firstOnly = false)
        {
            var anim = new OsuAnim();
            bool hasCustom = !string.IsNullOrWhiteSpace(customValue);
            string basePath = NormalizeLookupBase(hasCustom ? customValue : defaultBase);
            if (basePath == null)
            {
                anim.ExplicitMissing = hasCustom;
                return anim;
            }

            if (allowAnim)
            {
                // osu! ALWAYS prefers animated `-0` over static when `-0` exists (even if 1x1 blank!)
                string frame0 = FindExactImageFile(basePath + "-0", out double s0);
                if (frame0 != null)
                {
                    var sp0 = DecodeArchiveImage(frame0, s0, allowUltraTall);
                    if (sp0 != null) anim.Frames.Add(sp0);
                    for (int i = 1; i < 256; i++)
                    {
                        string fi = FindExactImageFile(basePath + "-" + i.ToString(CultureInfo.InvariantCulture), out double si);
                        if (fi == null) break;
                        // The note slots use one frame. Preserve the first decodable
                        // frame and the warning, without inflating discarded frames.
                        if (firstOnly && !anim.IsEmpty) { anim.HasMoreFrames = true; break; }
                        var spi = DecodeArchiveImage(fi, si, allowUltraTall);
                        if (spi != null) anim.Frames.Add(spi);
                    }
                    return anim;
                }
            }

            string single = FindExactImageFile(basePath, out double sc);
            if (single != null)
            {
                var sp = DecodeArchiveImage(single, sc, allowUltraTall);
                if (sp != null) anim.Frames.Add(sp);
                return anim;
            }

            // Explicit path in skin.ini that does not exist = intentionally blank (do NOT fall back to defaultBase!)
            if (hasCustom) anim.ExplicitMissing = true;
            return anim;
        }

        public string FindAudio(params string[] stems)
        {
            string[] exts = { ".wav", ".ogg", ".mp3" };
            foreach (string stem in stems)
            {
                foreach (string ext in exts)
                {
                    if (fileIndex.TryGetValue(stem + ext, out string full))
                        return full;
                }
            }
            return null;
        }

        public byte[] ReadRaw(string archivePath, int max = 64 << 20) => archive.Read(archivePath, max);

        OsuSprite DecodeArchiveImage(string archivePath, double scaleAdjust, bool allowUltraTall)
        {
            string cacheKey = archivePath + "|" + (allowUltraTall ? "T" : "N") + "|" + scaleAdjust.ToString("R", CultureInfo.InvariantCulture);
            if (spriteCache.TryGetValue(cacheKey, out var cached)) return cached;

            byte[] raw;
            try { raw = archive.Read(archivePath, 96 << 20); }
            catch (Exception) { Warn("无法读取素材：" + archivePath); return null; }

            bool isPng = raw.Length >= 24 && raw[0] == 137 && raw[1] == 80 && raw[2] == 78 && raw[3] == 71;
            int headerW = isPng ? (raw[16] << 24 | raw[17] << 16 | raw[18] << 8 | raw[19]) : 0;
            int headerH = isPng ? (raw[20] << 24 | raw[21] << 16 | raw[22] << 8 | raw[23]) : 0;

            int maxH = allowUltraTall ? 200000 : 65536;
            if (isPng && (headerW < 1 || headerH < 1 || headerW > 16384 || headerH > maxH || (long)headerW * headerH > 40_000_000))
            {
                Warn("跳过尺寸异常的素材：" + archivePath + " (" + headerW + "x" + headerH + ")");
                return null;
            }

            try
            {
                using (var ms = new MemoryStream(raw))
                using (var rawBmp = new Bitmap(ms))
                {
                    int w = rawBmp.Width, h = rawBmp.Height;
                    if (w < 1 || h < 1 || (long)w * h > 40_000_000)
                    {
                        Warn("跳过尺寸异常的素材：" + archivePath);
                        return null;
                    }

                    bool normalizedUltra = false;
                    int percyTopTransparent = 0;
                    byte[] bakedTailCapPng = null;
                    int bakedTailCapH = 0;
                    byte[] tiledTopBodyPng = null;
                    Bitmap work = null;
                    try
                    {
                        if (h > 2048 || w > 4096)
                        {
                            if (allowUltraTall && h > 2048 && w <= 4096)
                            {
                                work = NormalizeUltraTallBody(rawBmp, out percyTopTransparent, out bakedTailCapPng, out bakedTailCapH, out tiledTopBodyPng);
                                normalizedUltra = true;
                                Warn("已自动归一化超长面条贴图（Percy LN）：" + Path.GetFileName(archivePath) + " (" + w + "x" + h + " → " + work.Width + "x" + work.Height + (bakedTailCapH > 0 ? "，已提取 " + bakedTailCapH + "px 圆/异形面尾帽" : "") + ")。");
                            }
                            else
                            {
                                double factor = Math.Min(2048.0 / Math.Max(w, h), 1.0);
                                int nw = Math.Max(1, (int)Math.Round(w * factor));
                                int nh = Math.Max(1, (int)Math.Round(h * factor));
                                work = ResizeBitmap(rawBmp, nw, nh);
                                scaleAdjust *= factor;
                                Warn("超大贴图已安全缩放以兼容游戏显存限制：" + Path.GetFileName(archivePath) + " (" + w + "x" + h + " → " + nw + "x" + nh + ")。");
                            }
                        }
                        else
                        {
                            work = CloneArgb(rawBmp);
                        }

                        bool transparent = IsAllTransparentBitmap(work);
                        byte[] pngBytes = (!normalizedUltra && isPng && work.Width == w && work.Height == h)
                            ? raw : Images.Encode(work);

                        var sp = new OsuSprite
                        {
                            SourcePath = archivePath,
                            PngBytes = pngBytes,
                            PixelWidth = work.Width,
                            PixelHeight = work.Height,
                            ScaleAdjust = scaleAdjust,
                            IsTransparent = transparent,
                            NormalizedUltraTall = normalizedUltra,
                            RawWidth = w,
                            PercyTopTransparentPx = percyTopTransparent,
                            BakedTailCapPngBytes = bakedTailCapPng,
                            BakedTailCapHeight = bakedTailCapH,
                            TiledTopBodyPngBytes = tiledTopBodyPng
                        };
                        spriteCache[cacheKey] = sp;
                        return sp;
                    }
                    finally
                    {
                        work?.Dispose();
                    }
                }
            }
            catch (Exception)
            {
                Warn("无法解码图片：" + archivePath);
                return null;
            }
        }

        // Safely normalize osu! Percy ultra-tall LN textures (e.g. 138x40000 or 108x32037) to GPU-safe <=512px body
        // while recording exact topTransparentPx, extracting any baked rounded/shaped top tail cap at 1:1 resolution,
        // and preserving the un-squashed top body color segment for NoteBodyStyle != 0 (tiled/anchored-from-top) skins.
        static Bitmap NormalizeUltraTallBody(Bitmap src, out int topTransparentPx, out byte[] bakedTailCapPng, out int bakedTailCapH, out byte[] tiledTopBodyPng)
        {
            topTransparentPx = 0;
            bakedTailCapPng = null;
            bakedTailCapH = 0;
            tiledTopBodyPng = null;
            int w = src.Width, h = src.Height;
            var rect = new Rectangle(0, 0, w, h);
            var data = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int topOpaque = -1, botOpaque = -1;
            try
            {
                byte[] row = new byte[w * 4];
                // Exact row-by-row scan at the top first (fast for typical 1..1024px Percy gaps)
                int exactLimit = Math.Min(h, 2048);
                for (int y = 0; y < exactLimit; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    if (RowHasOpaque(row)) { topOpaque = y; break; }
                }
                int step = Math.Max(1, h / 500);
                if (topOpaque < 0)
                {
                    for (int y = exactLimit; y < h; y += step)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        if (RowHasOpaque(row)) { topOpaque = y; break; }
                    }
                    if (topOpaque >= 0)
                    {
                        for (int y = Math.Max(exactLimit, topOpaque - step); y < topOpaque; y++)
                        {
                            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                            if (RowHasOpaque(row)) { topOpaque = y; break; }
                        }
                    }
                }
                if (topOpaque < 0) return new Bitmap(Math.Min(w, 64), 64, PixelFormat.Format32bppArgb);
                topTransparentPx = topOpaque;

                for (int y = h - 1; y >= topOpaque; y -= step)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    if (RowHasOpaque(row)) { botOpaque = y; break; }
                }
                if (botOpaque < topOpaque) botOpaque = topOpaque;
                for (int y = Math.Min(h - 1, botOpaque + step); y > botOpaque; y--)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    if (RowHasOpaque(row)) { botOpaque = y; break; }
                }

                int opaqueH = Math.Max(1, botOpaque - topOpaque + 1);

                // Detect baked rounded/tapered cap at top (e.g. round LN tail baked into 32000px Percy body when NoteImageT is blank)
                int midSpan = 0, midFirstX = -1, midLastX = -1, midLeftA = 0, midRightA = 0;
                foreach (int probeY in new[] {
                    topOpaque + Math.Min(opaqueH / 2, Math.Max(200, w * 3)),
                    topOpaque + opaqueH / 2,
                    topOpaque + Math.Min(opaqueH - 1, Math.Max(400, w * 5))
                })
                {
                    if (probeY >= topOpaque && probeY <= botOpaque)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, probeY * data.Stride), row, 0, row.Length);
                        int sp = RowOpaqueSpan(row, out int fx, out int lx);
                        if (sp > midSpan)
                        {
                            midSpan = sp; midFirstX = fx; midLastX = lx;
                            midLeftA = fx >= 0 ? row[fx * 4 + 3] : 0;
                            midRightA = lx >= 0 ? row[lx * 4 + 3] : 0;
                        }
                    }
                }

                int capH = 0, botCapH = 0;
                int capScan = Math.Min(opaqueH / 3, Math.Min(w * 2, 400));
                if (midSpan >= 12 && capScan >= 8)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, topOpaque * data.Stride), row, 0, row.Length);
                    int firstSpan = RowOpaqueSpan(row);
                    if (firstSpan > 0 && firstSpan <= midSpan * 0.88)
                    {
                        int lastNarrow = -1;
                        int fullStreak = 0;
                        for (int dy = 0; dy < capScan; dy++)
                        {
                            Marshal.Copy(IntPtr.Add(data.Scan0, (topOpaque + dy) * data.Stride), row, 0, row.Length);
                            int sp = RowOpaqueSpan(row);
                            bool edgeTaper = sp < midSpan
                                || (midFirstX >= 0 && Math.Abs(row[midFirstX * 4 + 3] - midLeftA) > 12)
                                || (midLastX >= 0 && Math.Abs(row[midLastX * 4 + 3] - midRightA) > 12);
                            if (edgeTaper)
                            {
                                lastNarrow = dy;
                                fullStreak = 0;
                            }
                            else
                            {
                                fullStreak++;
                                if (fullStreak >= 4) break;
                            }
                        }
                        if (lastNarrow >= 5 && lastNarrow + 2 <= w * 2)
                        {
                            // Include 1 full-width uniform row at the cap base so its shoulders match the body seamlessly.
                            capH = Math.Min(opaqueH / 3, lastNarrow + 2);
                            using (var capBmp = new Bitmap(w, capH, PixelFormat.Format32bppArgb))
                            {
                                var cd = capBmp.LockBits(new Rectangle(0, 0, w, capH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                                try
                                {
                                    for (int dy = 0; dy < capH; dy++)
                                    {
                                        Marshal.Copy(IntPtr.Add(data.Scan0, (topOpaque + dy) * data.Stride), row, 0, row.Length);
                                        Marshal.Copy(row, 0, IntPtr.Add(cd.Scan0, dy * cd.Stride), row.Length);
                                    }
                                }
                                finally { capBmp.UnlockBits(cd); }
                                bakedTailCapPng = Images.Encode(capBmp);
                                bakedTailCapH = capH;
                            }
                        }
                    }

                    // Also strip any symmetric baked bottom cap from the body strip so bottom edges stay clean
                    Marshal.Copy(IntPtr.Add(data.Scan0, botOpaque * data.Stride), row, 0, row.Length);
                    int lastSpan = RowOpaqueSpan(row);
                    if (lastSpan > 0 && lastSpan <= midSpan * 0.88)
                    {
                        int lastNarrow = -1, fullStreak = 0;
                        for (int dy = 0; dy < capScan; dy++)
                        {
                            Marshal.Copy(IntPtr.Add(data.Scan0, (botOpaque - dy) * data.Stride), row, 0, row.Length);
                            int sp = RowOpaqueSpan(row);
                            if (sp < midSpan) { lastNarrow = dy; fullStreak = 0; }
                            else if (++fullStreak >= 4) break;
                        }
                        if (lastNarrow >= 5 && lastNarrow + 2 <= w * 2) botCapH = Math.Min(opaqueH / 3, lastNarrow + 2);
                    }
                }

                int bodyStart = topOpaque + capH;
                int bodyEnd = Math.Max(bodyStart, botOpaque - botCapH);
                int bodySpanH = Math.Max(1, bodyEnd - bodyStart + 1);

                // For NoteBodyStyle != 0 (tiled/anchored from top), osu! displays only the top ~512..1024px below the cap.
                // Capture that un-squashed top segment separately so short LNs keep the exact top color instead of dragging y=32000 color up.
                if (bodySpanH > 1024)
                {
                    int topSegH = Math.Min(bodySpanH, Math.Max(512, w * 8));
                    int topDstH = Math.Min(512, topSegH);
                    using (var topBmp = new Bitmap(w, topDstH, PixelFormat.Format32bppArgb))
                    {
                        var td = topBmp.LockBits(new Rectangle(0, 0, w, topDstH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            for (int dy = 0; dy < topDstH; dy++)
                            {
                                int sy = bodyStart + (int)((long)dy * (topSegH - 1) / Math.Max(1, topDstH - 1));
                                Marshal.Copy(IntPtr.Add(data.Scan0, sy * data.Stride), row, 0, row.Length);
                                Marshal.Copy(row, 0, IntPtr.Add(td.Scan0, dy * td.Stride), row.Length);
                            }
                        }
                        finally { topBmp.UnlockBits(td); }
                        tiledTopBodyPng = Images.Encode(topBmp);
                    }
                }

                int dstH = Math.Min(512, Math.Max(64, bodySpanH));
                var dst = new Bitmap(w, dstH, PixelFormat.Format32bppArgb);
                var dstData = dst.LockBits(new Rectangle(0, 0, w, dstH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int dy = 0; dy < dstH; dy++)
                    {
                        int sy = bodyStart + (int)((long)dy * (bodySpanH - 1) / Math.Max(1, dstH - 1));
                        Marshal.Copy(IntPtr.Add(data.Scan0, sy * data.Stride), row, 0, row.Length);
                        Marshal.Copy(row, 0, IntPtr.Add(dstData.Scan0, dy * dstData.Stride), row.Length);
                    }
                }
                finally { dst.UnlockBits(dstData); }
                return dst;
            }
            finally { src.UnlockBits(data); }
        }

        static bool RowHasOpaque(byte[] row)
        {
            for (int i = 3; i < row.Length; i += 4)
                if (row[i] > 4) return true;
            return false;
        }

        static int RowOpaqueSpan(byte[] row) => RowOpaqueSpan(row, out _, out _);

        static int RowOpaqueSpan(byte[] row, out int first, out int last)
        {
            first = -1; last = -1;
            int w = row.Length / 4;
            for (int x = 0; x < w; x++)
            {
                if (row[x * 4 + 3] > 8)
                {
                    if (first < 0) first = x;
                    last = x;
                }
            }
            return first < 0 ? 0 : (last - first + 1);
        }

        internal static Bitmap CloneArgb(Bitmap src)
        {
            var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(src, 0, 0, src.Width, src.Height);
            }
            return bmp;
        }

        internal static Bitmap ResizeBitmap(Bitmap src, int w, int h)
        {
            var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(src, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            return bmp;
        }

        internal static bool IsAllTransparentBytes(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length == 0) return true;
            try
            {
                using (var ms = new MemoryStream(pngBytes))
                using (var raw = new Bitmap(ms))
                using (var bmp = CloneArgb(raw))
                    return IsAllTransparentBitmap(bmp);
            }
            catch { return true; }
        }

        internal static bool IsAllTransparentBitmap(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[bmp.Width * 4];
                int stepY = bmp.Height > 256 ? Math.Max(1, bmp.Height / 128) : 1;
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int i = 3; i < row.Length; i += 4)
                        if (row[i] > 0) return false;
                }
                return true;
            }
            finally { bmp.UnlockBits(data); }
        }

        internal static byte[] FlipVerticalPng(byte[] pngBytes)
        {
            using (var ms = new MemoryStream(pngBytes))
            using (var raw = new Bitmap(ms))
            using (var bmp = CloneArgb(raw))
            {
                bmp.RotateFlip(RotateFlipType.RotateNoneFlipY);
                return Images.Encode(bmp);
            }
        }

        internal static byte[] TintPng(byte[] pngBytes, OsuColor tint)
        {
            if (tint.R == 255 && tint.G == 255 && tint.B == 255 && tint.A == 255) return pngBytes;
            using (var ms = new MemoryStream(pngBytes))
            using (var raw = new Bitmap(ms))
            using (var bmp = CloneArgb(raw))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] row = new byte[bmp.Width * 4];
                    for (int y = 0; y < bmp.Height; y++)
                    {
                        IntPtr ptr = IntPtr.Add(data.Scan0, y * data.Stride);
                        Marshal.Copy(ptr, row, 0, row.Length);
                        for (int i = 0; i < row.Length; i += 4)
                        {
                            row[i]     = (byte)(row[i]     * tint.B / 255);
                            row[i + 1] = (byte)(row[i + 1] * tint.G / 255);
                            row[i + 2] = (byte)(row[i + 2] * tint.R / 255);
                            row[i + 3] = (byte)(row[i + 3] * tint.A / 255);
                        }
                        Marshal.Copy(row, 0, ptr, row.Length);
                    }
                }
                finally { bmp.UnlockBits(data); }
                return Images.Encode(bmp);
            }
        }

        // Pad a sprite onto a shared target aspect canvas (aligned bottom or top) so
        // Malody 4.x shared-size slots (tap/head/tail or key up/down) never distort.
        internal static byte[] PadVerticalAlign(byte[] pngBytes, double targetAspectHOverW, bool alignBottom, int maxDim = 1024)
        {
            using (var ms = new MemoryStream(pngBytes))
            using (var raw = new Bitmap(ms))
            {
                double curAspect = raw.Height / (double)Math.Max(1, raw.Width);
                if (targetAspectHOverW <= curAspect * 1.005) return pngBytes;

                int w = raw.Width;
                int h = (int)Math.Round(w * targetAspectHOverW);
                double scale = 1.0;
                if (w > maxDim || h > maxDim)
                {
                    scale = Math.Min((double)maxDim / w, (double)maxDim / h);
                    w = Math.Max(1, (int)Math.Round(w * scale));
                    h = Math.Max(1, (int)Math.Round(h * scale));
                }
                int drawH = Math.Max(1, Math.Min(h, (int)Math.Round(raw.Height * scale)));
                int y = alignBottom ? h - drawH : 0;

                using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(raw, new Rectangle(0, y, w, drawH), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
                    return Images.Encode(dst);
                }
            }
        }

        // Pad key up/down pair onto identical display height (bottom-aligned) when heights differ.
        internal static byte[] PadToDisplayHeight(OsuSprite sprite, double targetDisplayH, int maxDim = 1024)
        {
            if (sprite == null || sprite.DisplayHeight >= targetDisplayH * 0.995) return sprite?.PngBytes;
            double ratio = targetDisplayH / Math.Max(0.01, sprite.DisplayHeight);
            int w = sprite.PixelWidth;
            int h = Math.Max(sprite.PixelHeight, (int)Math.Round(sprite.PixelHeight * ratio));
            double scale = 1.0;
            if (w > maxDim || h > maxDim)
            {
                scale = Math.Min((double)maxDim / w, (double)maxDim / h);
                w = Math.Max(1, (int)Math.Round(w * scale));
                h = Math.Max(1, (int)Math.Round(h * scale));
            }
            int drawH = Math.Max(1, Math.Min(h, (int)Math.Round(sprite.PixelHeight * scale)));
            using (var ms = new MemoryStream(sprite.PngBytes))
            using (var raw = new Bitmap(ms))
            using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(raw, new Rectangle(0, h - drawH, w, drawH), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
                return Images.Encode(dst);
            }
        }

        // Place a baked LN tail dome flush on the vertical midline (upper half for downscroll,
        // lower half for upscroll) so its flat base meets the hold body's top edge at Y_tail
        // with zero gap, crisp sub-pixel edge, and zero straight-alpha dark fringe.
        internal static byte[] PadHalfCapAlign(byte[] pngBytes, double targetAspectHOverW, bool upperHalf, int maxDim = 512)
        {
            using (var ms = new MemoryStream(pngBytes))
            using (var raw = new Bitmap(ms))
            {
                int baseW = raw.Width;
                int baseH = Math.Max(raw.Height * 2, (int)Math.Round(baseW * targetAspectHOverW));
                if ((baseH & 1) != 0) baseH++;
                // Supersample small caps up to <=512px so bilinear transition across the midline is <0.4 screen px.
                double scale = 1.0;
                int maxCur = Math.Max(baseW, baseH);
                if (maxCur < 384 && maxCur > 0)
                    scale = Math.Min((double)maxDim / maxCur, Math.Floor((double)maxDim / maxCur));
                if (scale < 1.0) scale = 1.0;
                if (baseW * scale > maxDim || baseH * scale > maxDim)
                    scale = Math.Min((double)maxDim / baseW, (double)maxDim / baseH);

                int w = Math.Max(2, (int)Math.Round(baseW * scale));
                int h = Math.Max(4, (int)Math.Round(baseH * scale));
                if ((h & 1) != 0) h++;
                int midY = h / 2;
                int drawH = Math.Max(1, Math.Min(midY, (int)Math.Round(raw.Height * scale)));
                int y = upperHalf ? (midY - drawH) : midY;

                // Resize raw onto its own tight bitmap with TileFlipXY wrap so bicubic never bleeds black at the base edge.
                using (var scaledCap = new Bitmap(w, drawH, PixelFormat.Format32bppArgb))
                {
                    using (var gc = Graphics.FromImage(scaledCap))
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        gc.CompositingMode = CompositingMode.SourceCopy;
                        gc.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        gc.PixelOffsetMode = PixelOffsetMode.Half;
                        gc.DrawImage(raw, new Rectangle(0, 0, w, drawH), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel, ia);
                    }

                    using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                    {
                        var sd = scaledCap.LockBits(new Rectangle(0, 0, w, drawH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        var dd = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                        try
                        {
                            byte[] buf = new byte[w * h * 4];
                            byte[] row = new byte[w * 4];
                            for (int dy = 0; dy < drawH; dy++)
                            {
                                Marshal.Copy(IntPtr.Add(sd.Scan0, dy * sd.Stride), row, 0, row.Length);
                                Buffer.BlockCopy(row, 0, buf, (y + dy) * w * 4, row.Length);
                            }
                            // Bleed opaque RGB into adjacent alpha==0 pixels (3 passes covers bilinear + mipmap borders)
                            // so GPU straight-alpha filtering never interpolates dome color with (0,0,0) black.
                            BleedTransparentRgb(buf, w, h, passes: 3);
                            for (int dy = 0; dy < h; dy++)
                                Marshal.Copy(buf, dy * w * 4, IntPtr.Add(dd.Scan0, dy * dd.Stride), w * 4);
                        }
                        finally
                        {
                            dst.UnlockBits(dd);
                            scaledCap.UnlockBits(sd);
                        }
                        return Images.Encode(dst);
                    }
                }
            }
        }

        static void BleedTransparentRgb(byte[] buf, int w, int h, int passes)
        {
            byte[] hasRgb = new byte[w * h];
            for (int i = 0; i < w * h; i++)
                if (buf[i * 4 + 3] > 0) hasRgb[i] = 1;

            byte[] next = new byte[buf.Length];
            byte[] nextHas = new byte[hasRgb.Length];
            for (int p = 0; p < passes; p++)
            {
                Buffer.BlockCopy(buf, 0, next, 0, buf.Length);
                Buffer.BlockCopy(hasRgb, 0, nextHas, 0, hasRgb.Length);
                for (int y = 0; y < h; y++)
                {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = rowOff + x;
                        if (hasRgb[idx] != 0) continue;
                        int sb = 0, sg = 0, sr = 0, cnt = 0;
                        for (int oy = -1; oy <= 1; oy++)
                        {
                            int ny = y + oy;
                            if (ny < 0 || ny >= h) continue;
                            int nRow = ny * w;
                            for (int ox = -1; ox <= 1; ox++)
                            {
                                int nx = x + ox;
                                if (nx < 0 || nx >= w) continue;
                                int nIdx = nRow + nx;
                                if (hasRgb[nIdx] != 0)
                                {
                                    int bi = nIdx * 4;
                                    sb += buf[bi]; sg += buf[bi + 1]; sr += buf[bi + 2];
                                    cnt++;
                                }
                            }
                        }
                        if (cnt > 0)
                        {
                            int bi = idx * 4;
                            next[bi] = (byte)(sb / cnt);
                            next[bi + 1] = (byte)(sg / cnt);
                            next[bi + 2] = (byte)(sr / cnt);
                            next[bi + 3] = 0;
                            nextHas[idx] = 1;
                        }
                    }
                }
                Buffer.BlockCopy(next, 0, buf, 0, buf.Length);
                Buffer.BlockCopy(nextHas, 0, hasRgb, 0, hasRgb.Length);
            }
        }

        internal static byte[] DownscalePngIfLarger(byte[] pngBytes, int maxDim)
        {
            if (pngBytes == null || pngBytes.Length == 0 || maxDim <= 0) return pngBytes;
            using (var ms = new MemoryStream(pngBytes))
            using (var raw = new Bitmap(ms))
            {
                if (raw.Width <= maxDim && raw.Height <= maxDim) return pngBytes;
                double s = Math.Min((double)maxDim / raw.Width, (double)maxDim / raw.Height);
                int w = Math.Max(1, (int)Math.Round(raw.Width * s));
                int h = Math.Max(1, (int)Math.Round(raw.Height * s));
                using (var resized = ResizeBitmap(raw, w, h))
                    return Images.Encode(resized);
            }
        }

        internal static byte[] TrimTransparentPng(byte[] pngBytes, out int trimmedW, out int trimmedH)
        {
            trimmedW = 1; trimmedH = 1;
            using (var ms = new MemoryStream(pngBytes))
            using (var raw = new Bitmap(ms))
            using (var bmp = CloneArgb(raw))
            {
                int w = bmp.Width, h = bmp.Height;
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                int minX = w, minY = h, maxX = -1, maxY = -1;
                try
                {
                    byte[] row = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (int x = 0; x < w; x++)
                        {
                            if (row[x * 4 + 3] > 6)
                            {
                                if (x < minX) minX = x;
                                if (x > maxX) maxX = x;
                                if (y < minY) minY = y;
                                if (y > maxY) maxY = y;
                            }
                        }
                    }
                }
                finally { bmp.UnlockBits(data); }
                if (maxX < minX || maxY < minY) return pngBytes;
                trimmedW = maxX - minX + 1;
                trimmedH = maxY - minY + 1;
                if (trimmedW == w && trimmedH == h) return pngBytes;
                using (var dst = new Bitmap(trimmedW, trimmedH, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(dst))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(bmp, new Rectangle(0, 0, trimmedW, trimmedH), minX, minY, trimmedW, trimmedH, GraphicsUnit.Pixel);
                    return Images.Encode(dst);
                }
            }
        }

        internal static byte[] MakeSolidPng(int w, int h, OsuColor color)
        {
            using (var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(color.A, color.R, color.G, color.B));
                return Images.Encode(bmp);
            }
        }

        internal static byte[] MakeTransparentPng()
        {
            using (var bmp = new Bitmap(2, 2, PixelFormat.Format32bppArgb))
                return Images.Encode(bmp);
        }
    }
}
