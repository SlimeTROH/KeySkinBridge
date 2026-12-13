using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KeySkin
{
    internal sealed class OsuToMalody
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        const double Height720 = 720.0;

        readonly OsuSkin osu;
        readonly double width720;
        readonly double aspect;
        readonly JudgeMode judgeMode;
        readonly bool for4xRuntime;
        readonly double? userLnCutPx;
        internal bool AnyCompensated4xHoldBody;
        internal double DetectedSourceLnCut;
        internal double AppliedLnCut;
        readonly Dictionary<string, byte[]> assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> hashToFile = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> seqCache = new Dictionary<string, string>(StringComparer.Ordinal);
        int assetSerial, seqSerial;
        long totalAssetBytes;

        OsuToMalody(OsuSkin osu, double aspect, JudgeMode judgeMode = JudgeMode.AutoDerive, bool for4xRuntime = true, double? userLnCutPx = null)
        {
            this.osu = osu;
            this.aspect = aspect;
            this.judgeMode = judgeMode;
            this.for4xRuntime = for4xRuntime;
            this.userLnCutPx = userLnCutPx;
            width720 = Height720 * aspect;
        }

        static string Num(double n)
        {
            if (double.IsNaN(n) || double.IsInfinity(n) || Math.Abs(n) > 1e8) return "0";
            return n.ToString("0.####", CultureInfo.InvariantCulture);
        }

        static string Pair(double x, double y) => Num(x) + "," + Num(y);
        static string SafeText(string s) => Regex.Replace(s ?? "", @"[\x00-\x1f\u2028\u2029]+", " ").Trim();

        static string CleanFileName(string raw, string fallback)
        {
            string s = Regex.Replace(SafeText(raw), @"[<>:""/\\|?*]+", "_").Trim(' ', '.');
            if (s.Length > 75) s = s.Substring(0, 75).TrimEnd();
            if (s.Length == 0) s = fallback;
            if (Regex.IsMatch(s, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)) s = "_" + s;
            return s;
        }

        string PutAsset(byte[] bytes, string ext = ".png")
        {
            if (bytes == null || bytes.Length == 0) return null;
            string hash;
            using (var sha = SHA256.Create())
                hash = System.Convert.ToBase64String(sha.ComputeHash(bytes)) + "|" + ext;
            if (hashToFile.TryGetValue(hash, out string existing)) return existing;
            if (assets.Count >= 22000 || (totalAssetBytes += bytes.Length) > 512L * 1024 * 1024)
                throw new InvalidDataException("转换后的素材包体积超出上限。");
            string name = "o" + (++assetSerial) + ext;
            assets.Add(name, bytes);
            hashToFile.Add(hash, name);
            return name;
        }

        string PutRawNamed(string name, byte[] bytes)
        {
            if (!assets.ContainsKey(name))
            {
                if (assets.Count >= 22000 || (totalAssetBytes += bytes.Length) > 512L * 1024 * 1024)
                    throw new InvalidDataException("转换后的素材包体积超出上限。");
                assets.Add(name, bytes);
            }
            return name;
        }

        string TransparentFile() => PutAsset(OsuSkin.MakeTransparentPng(), ".png");

        string PutSequence(IList<byte[]> frames)
        {
            if (frames == null || frames.Count == 0) return null;
            var hashes = new string[frames.Count];
            using (var sha = SHA256.Create())
            {
                for (int i = 0; i < frames.Count; i++)
                    hashes[i] = System.Convert.ToBase64String(sha.ComputeHash(frames[i]));
            }
            string key = string.Join("|", hashes);
            if (seqCache.TryGetValue(key, out string existing)) return existing;
            string prefix = "os" + (++seqSerial);
            for (int i = 0; i < frames.Count; i++)
                PutRawNamed(prefix + "-" + i + ".png", frames[i]);
            return seqCache[key] = prefix + "/0-" + (frames.Count - 1);
        }

        sealed class MuiBuilder
        {
            public readonly StringBuilder Directives = new StringBuilder();
            public readonly StringBuilder Motions = new StringBuilder();
            public readonly StringBuilder Body = new StringBuilder();
            readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public int NodeCount => names.Count;

            public void Directive(string line) => Directives.AppendLine(SafeText(line));
            public void Motion(string name, params string[] lines)
            {
                Motions.Append("motion ").AppendLine(name);
                foreach (string l in lines) Motions.Append("    ").AppendLine(l);
            }
            public void Node(string name, params string[] props)
            {
                if (!names.Add(name)) return;
                Body.AppendLine(name);
                foreach (string raw in props)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    Body.Append("    ").AppendLine(SafeText(raw));
                }
            }
            public string Finish(string author, double declaredLnCut = 0)
            {
                string cutLine = declaredLnCut > 0.5 ? "# KeyBridge-LnCut: " + Num(declaredLnCut) + "\r\n" : "";
                return "# MalodyKeyBridge 2.0.0 (osu!mania -> Malody 4.x)\r\n#Made by " + SafeText(author) +
                       "\r\n" + cutLine + "@version 4.3.7\r\n@unit 720\r\n" + Directives + Motions + Body;
            }
        }

        // Conversion and the desktop preview use the same offsets, image fallbacks,
        // cap padding, upside-down flips and Percy body normalization.
        internal sealed class Columns
        {
            public double[] Widths, Gaps, Lefts, Centers;
            public double StageWidth, Left, Right, Fit, HitBottom, Hit, Reference;
        }

        internal static Columns Layout(OsuSkin osu, OsuManiaSection m, double width720)
        {
            int k = m.Keys;
            // Compute column layout in 720p centered horizontally on screen (matching osu!lazer & Malody native).
            double[] colW = new double[k];
            double[] gapW = new double[Math.Max(0, k - 1)];
            for (int i = 0; i < k; i++)
                colW[i] = Math.Max(8, m.ColumnWidth[i] * OsuSkin.Unit480To720);
            for (int i = 0; i < k - 1; i++)
            {
                double g = Math.Max(0, m.ColumnSpacing[i]);
                if (m.SplitStages && k % 2 == 0 && i == k / 2 - 1) g += Math.Max(0, m.StageSeparation);
                gapW[i] = g * OsuSkin.Unit480To720;
            }
            double stageW = colW.Sum() + gapW.Sum();
            // Keep stage fitting cleanly inside screen width if skin had unusually huge column widths
            double fitScale = stageW > width720 * 0.96 ? (width720 * 0.96) / stageW : 1.0;
            if (fitScale < 0.999)
            {
                for (int i = 0; i < k; i++) colW[i] *= fitScale;
                for (int i = 0; i < k - 1; i++) gapW[i] *= fitScale;
                stageW *= fitScale;
                osu.Warn(k + "K 轨道总宽超出当前窗口宽度，已按比例缩放到屏幕内。");
            }

            double stageLeft = (width720 - stageW) * 0.5;
            double stageRight = stageLeft + stageW;
            double[] laneLeft = new double[k];
            double[] laneCenter = new double[k];
            double curX = stageLeft;
            for (int i = 0; i < k; i++)
            {
                laneLeft[i] = curX;
                laneCenter[i] = curX + colW[i] * 0.5;
                curX += colW[i] + (i < k - 1 ? gapW[i] : 0);
            }

            double hitYFromBottom = (480.0 - m.HitPosition) * OsuSkin.Unit480To720; // 0..360 in 720p
            double hitY = m.UpsideDown ? (Height720 - hitYFromBottom) : hitYFromBottom;
            double refW720 = m.EffectiveNoteHeightRefWidth * OsuSkin.Unit480To720 * fitScale;
            return new Columns { Widths = colW, Gaps = gapW, Lefts = laneLeft, Centers = laneCenter,
                StageWidth = stageW, Left = stageLeft, Right = stageRight, Fit = fitScale,
                HitBottom = hitYFromBottom, Hit = hitY, Reference = refW720 };
        }

        internal sealed class NotePixels
        {
            public byte[] Tap, Head, Tail, Body;
            public bool Tiled;
            public double SourceCut, Height;
        }

        internal static NotePixels LoadNote(OsuSkin osu, OsuManiaSection m, Columns columns, int i, ref bool anyAnimatedNoteWarned)
        {
            int k = m.Keys;
            double[] colW = columns.Widths;
            double refW720 = columns.Reference;
            int bodyStyle = m.EffectiveNoteBodyStyle(osu.Version);
            string sym = m.FallbackSymbol(i);
            var tapAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i), "mania-note" + sym, allowAnim: true);
            var headAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "H"), "mania-note" + sym + "H", allowAnim: true);
            var bodyAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "L"), "mania-note" + sym + "L", allowAnim: true, allowUltraTall: true);
            var tailAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "T"), "mania-note" + sym + "T", allowAnim: true);

            if (!anyAnimatedNoteWarned && (tapAnim.Frames.Count > 1 || headAnim.Frames.Count > 1 || bodyAnim.Frames.Count > 1 || tailAnim.Frames.Count > 1))
            {
                osu.Warn("部分音符/面条为多帧动画，Malody 4.x 与 V 音符槽不支持逐帧动画，已取首帧。");
                anyAnimatedNoteWarned = true;
            }

            OsuSprite tapSp = tapAnim.First;
            OsuSprite headSp = headAnim.IsEmpty && !headAnim.ExplicitMissing ? tapSp : headAnim.First;
            OsuSprite tailSp = tailAnim.IsEmpty && !tailAnim.ExplicitMissing ? (headSp ?? tapSp) : tailAnim.First;
            OsuSprite bodySp = bodyAnim.First;

            byte[] tapBytes = tapSp?.PngBytes;
            int tapW = tapSp?.PixelWidth ?? 128, tapH = tapSp?.PixelHeight ?? 48;
            if (tapBytes == null)
            {
                var fallbackCol = sym == "S" ? new OsuColor(255, 200, 70) : sym == "2" ? new OsuColor(85, 190, 255) : new OsuColor(240, 244, 250);
                tapBytes = OsuSkin.MakeSolidPng(128, 48, fallbackCol);
                tapW = 128; tapH = 48;
                osu.Warn(k + "K 第 " + (i + 1) + " 轨缺少音符贴图，已使用默认色块替代。");
            }

            bool headExplicitBlank = headAnim.ExplicitMissing || (headSp != null && headSp.IsTransparent);
            bool tailExplicitBlank = tailAnim.ExplicitMissing || (tailSp != null && tailSp.IsTransparent);
            bool useBakedTailCap = tailExplicitBlank && bodySp != null && bodySp.BakedTailCapPngBytes != null && bodySp.BakedTailCapHeight > 0;

            double tapH720 = Clamp(refW720 * (tapH / (double)Math.Max(1, tapW)), 2, 360);
            double headH720 = headExplicitBlank ? 0
                : headSp != null ? Clamp(refW720 * (headSp.PixelHeight / (double)Math.Max(1, headSp.PixelWidth)), 1, 360)
                : tapH720;
            double tailH720 = useBakedTailCap
                ? Clamp(colW[i] * (bodySp.BakedTailCapHeight / (double)Math.Max(1, bodySp.RawWidth)), 2, 360)
                : tailExplicitBlank ? 0
                : tailSp != null ? Clamp(refW720 * (tailSp.PixelHeight / (double)Math.Max(1, tailSp.PixelWidth)), 1, 360)
                : tapH720;

            double capH720 = Math.Max(tapH720, Math.Max(headH720, useBakedTailCap ? tailH720 * 2.0 : tailH720));
            double targetAspect = capH720 / Math.Max(1, colW[i]);

            // Apply osu! orientation flips
            bool flipTap = m.UpsideDown && m.FlipWhenUpsideDown("NoteFlipWhenUpsideDown" + i, true);
            bool flipHead = m.UpsideDown && m.FlipWhenUpsideDown("NoteFlipWhenUpsideDown" + i + "H", true);
            // LegacyHoldNoteTailPiece inverts scroll direction: flip in downscroll, unflipped in upscroll!
            bool flipTail = !m.UpsideDown
                ? m.FlipWhenUpsideDown("NoteFlipWhenUpsideDown" + i + "T", true)
                : !m.FlipWhenUpsideDown("NoteFlipWhenUpsideDown" + i + "T", true);

            byte[] finalTap = flipTap ? OsuSkin.FlipVerticalPng(tapBytes) : tapBytes;
            finalTap = OsuSkin.PadVerticalAlign(finalTap, targetAspect, alignBottom: !m.UpsideDown);

            byte[] finalHead;
            if (headExplicitBlank) finalHead = OsuSkin.MakeTransparentPng();
            else if (headSp == null) finalHead = finalTap;
            else
            {
                byte[] hb = flipHead ? OsuSkin.FlipVerticalPng(headSp.PngBytes) : headSp.PngBytes;
                finalHead = OsuSkin.PadVerticalAlign(hb, targetAspect, alignBottom: !m.UpsideDown);
            }

            byte[] finalTail;
            if (useBakedTailCap)
            {
                byte[] tb = m.UpsideDown ? OsuSkin.FlipVerticalPng(bodySp.BakedTailCapPngBytes) : bodySp.BakedTailCapPngBytes;
                finalTail = OsuSkin.PadHalfCapAlign(tb, targetAspect, upperHalf: !m.UpsideDown);
            }
            else if (tailExplicitBlank) finalTail = OsuSkin.MakeTransparentPng();
            else if (tailSp == null) finalTail = finalHead;
            else
            {
                byte[] tb = flipTail ? OsuSkin.FlipVerticalPng(tailSp.PngBytes) : tailSp.PngBytes;
                // Tail sits at the far end of the hold: top-aligned in downscroll, bottom-aligned in upscroll
                finalTail = OsuSkin.PadVerticalAlign(tb, targetAspect, alignBottom: m.UpsideDown);
            }

            byte[] finalBody;
            bool useTiled = false;
            double laneSourceCut = 0;
            if (bodySp == null)
            {
                var fallbackBody = sym == "S" ? new OsuColor(235, 180, 55, 200) : sym == "2" ? new OsuColor(65, 165, 235, 200) : new OsuColor(215, 222, 235, 200);
                finalBody = OsuSkin.MakeSolidPng(128, 64, fallbackBody);
            }
            else
            {
                finalBody = (bodySp.NormalizedUltraTall && bodyStyle != 0 && bodySp.TiledTopBodyPngBytes != null)
                    ? bodySp.TiledTopBodyPngBytes
                    : bodySp.PngBytes;
                if (bodySp.NormalizedUltraTall && bodySp.PercyTopTransparentPx > 0 && bodySp.RawWidth > 0)
                    laneSourceCut = Math.Min(300.0, bodySp.PercyTopTransparentPx * (colW[i] / bodySp.RawWidth));
                // Stretch when style==0, or ultra-tall Percy normalized, or tiny solid strip <=4px tall
                useTiled = bodyStyle != 0 && !bodySp.NormalizedUltraTall && bodySp.PixelHeight > 4 && !bodySp.IsTransparent;
            }
            return new NotePixels { Tap = finalTap, Head = finalHead, Tail = finalTail, Body = finalBody,
                Tiled = useTiled, SourceCut = laneSourceCut, Height = capH720 };
        }

        string BuildKeyScript(OsuManiaSection m, string hitSoundFile, out string coverCandidate)
        {
            coverCandidate = null;
            var ui = new MuiBuilder();
            int k = m.Keys;

            if (!string.IsNullOrEmpty(hitSoundFile))
            {
                ui.Directive("@best " + hitSoundFile);
                ui.Directive("@cool " + hitSoundFile);
                ui.Directive("@good " + hitSoundFile);
            }

            var columns = Layout(osu, m, width720);
            double[] colW = columns.Widths, gapW = columns.Gaps, laneLeft = columns.Lefts, laneCenter = columns.Centers;
            double stageW = columns.StageWidth, stageLeft = columns.Left, stageRight = columns.Right;
            double fitScale = columns.Fit, hitYFromBottom = columns.HitBottom, hitY = columns.Hit;

            // 1. Stage Left / Right borders (z = 1)
            EmitStageEdge(ui, m.GetImage("StageLeft"), "mania-stage-left", stageLeft, isLeft: true);
            EmitStageEdge(ui, m.GetImage("StageRight"), "mania-stage-right", stageRight, isLeft: false);

            // 2. Column Backgrounds & Column Divider Lines (z = 1, 2)
            // Prefix `_trackbg_` ensures Malody V disables its stock cyan default playfield (Disabled 11).
            bool anyColBg = false;
            for (int i = 0; i < k; i++)
            {
                var bgCol = m.GetColour("Colour" + (i + 1), OsuColor.Black);
                int bgOpacity = (int)Math.Round(bgCol.DoubledAlpha() * 100.0);
                if (bgOpacity > 0)
                {
                    anyColBg = true;
                    ui.Node("_trackbg_osu_" + (i + 1),
                        "type=2", "anchor=6", "zindex=1",
                        "pos=" + Pair(laneLeft[i], 0),
                        "size=" + Pair(colW[i], Height720),
                        "color=" + bgCol.HexRgb,
                        "opacity=" + bgOpacity);
                }
            }
            if (!anyColBg)
            {
                ui.Node("_trackbg_osu_0",
                    "type=2", "anchor=6", "zindex=1",
                    "pos=" + Pair(stageLeft, 0),
                    "size=1,1",
                    "color=#000000",
                    "opacity=0");
            }

            var lineCol = m.GetColour("ColourColumnLine", OsuColor.White);
            int lineOpacity = (int)Math.Round(lineCol.DoubledAlpha() * 100.0);
            if (lineOpacity > 0)
            {
                double lineH = Math.Max(0, Height720 - hitYFromBottom);
                double lineY = m.UpsideDown ? 0 : hitYFromBottom;
                for (int i = 0; i <= k; i++)
                {
                    // LegacyStageBackground.cs:100-101: left line for each column + right line for last column (or >=2.4)
                    double lwRaw = i < m.ColumnLineWidth.Length ? m.ColumnLineWidth[i] : 2;
                    if (lwRaw <= 0) continue;
                    if (i > 0 && i < k && osu.Version < 2.4m)
                    {
                        // Pre-2.4 still draws left line of column i (which sits at boundary i)
                    }
                    double lw720 = Math.Max(0.75, lwRaw * 0.740 * OsuSkin.Unit768To720);
                    double lx = i < k ? laneLeft[i] : stageRight;
                    ui.Node("_osu_colline_" + i,
                        "type=2", "anchor=6", "zindex=2",
                        "pos=" + Pair(lx - lw720 * 0.5, lineY),
                        "size=" + Pair(lw720, lineH),
                        "color=" + lineCol.HexRgb,
                        "opacity=" + lineOpacity);
                }
            }

            // 3. StageHint & JudgementLine (z = 3)
            var hintAnim = osu.ResolveAnimation(m.GetImage("StageHint"), "mania-stage-hint", allowAnim: false);
            if (!hintAnim.IsAllTransparent)
            {
                var hs = hintAnim.First;
                byte[] hb = m.UpsideDown ? OsuSkin.FlipVerticalPng(hs.PngBytes) : hs.PngBytes;
                string hf = PutAsset(hb);
                double hintH = Math.Max(1, hs.DisplayHeight * OsuSkin.StageHintScaleY * OsuSkin.Unit768To720);
                ui.Node("_osu_stage_hint",
                    "anchor=4", "zindex=3",
                    "pos=" + Pair(width720 * 0.5, hitY),
                    "size=" + Pair(stageW, hintH),
                    "tex=" + hf);
                coverCandidate = coverCandidate ?? hf;
            }
            if (m.ShowJudgementLine)
            {
                var jlCol = m.GetColour("ColourJudgementLine", OsuColor.White).DisallowZeroAlpha();
                ui.Node("_osu_judge_line",
                    "type=2", "anchor=4", "zindex=3",
                    "pos=" + Pair(width720 * 0.5, hitY),
                    "size=" + Pair(stageW, Math.Max(1.0, OsuSkin.Unit768To720)),
                    "color=" + jlCol.HexRgb,
                    "opacity=90");
            }

            // 4. Measure Barline (z = 9, below notes)
            double barH = m.BarlineHeight * OsuSkin.Unit768To720;
            if (barH > 0.05)
            {
                var barCol = m.GetColour("ColourBarline", OsuColor.White);
                int barAlpha = barCol.A == 0 ? 0 : barCol.A;
                if (barAlpha > 0)
                {
                    string barPng = PutAsset(OsuSkin.MakeSolidPng(16, 4, new OsuColor(barCol.R, barCol.G, barCol.B, (byte)barAlpha)));
                    double startY = m.UpsideDown ? 0 : Height720;
                    ui.Node("bar",
                        "tex=" + barPng, "anchor=4", "zindex=9",
                        "pos=" + Pair(width720 * 0.5, startY),
                        "pos2=" + Pair(width720 * 0.5, hitY),
                        "size=" + Pair(stageW, Math.Max(1.0, barH)),
                        "size2=" + Pair(stageW, Math.Max(1.0, barH)));
                }
            }

            // 5. Notes (note-1..K) + Touch zones
            bool anyAnimatedNoteWarned = false;
            double sectionAppliedLnCut = 0;
            var touchProps = new List<string> { "type=1" };
            for (int i = 0; i < k; i++)
            {
                var note = LoadNote(osu, m, columns, i, ref anyAnimatedNoteWarned);
                byte[] finalTap = note.Tap, finalHead = note.Head, finalTail = note.Tail, finalBody = note.Body;
                bool useTiled = note.Tiled;
                double laneSourceCut = note.SourceCut, capH720 = note.Height;
                if (laneSourceCut > DetectedSourceLnCut) DetectedSourceLnCut = laneSourceCut;
                double effectiveCut = userLnCutPx.HasValue ? Clamp(userLnCutPx.Value, 0, 300) : laneSourceCut;
                if (effectiveCut > AppliedLnCut) AppliedLnCut = effectiveCut;
                if (effectiveCut > sectionAppliedLnCut) sectionAppliedLnCut = effectiveCut;

                if (for4xRuntime && !useTiled && ReverseSkin.Compensate4xHoldBodyAlpha(finalBody, out var fixedBody))
                {
                    finalBody = fixedBody;
                    AnyCompensated4xHoldBody = true;
                }

                // Bottom edge of note aligns with hitY in downscroll -> center = hitY + capH720 / 2
                double nearY = m.UpsideDown ? (hitY - capH720 * 0.5) : (hitY + capH720 * 0.5);
                double farY = m.UpsideDown ? 0 : Height720;

                string texFile = PutAsset(finalTap);
                string tex2File = PutAsset(finalBody);
                string tex5File = PutAsset(finalHead);
                string tex3File = PutAsset(finalTail);
                coverCandidate = coverCandidate ?? texFile;

                var noteProps = new List<string>
                {
                    "anchor=4",
                    "pos=" + Pair(laneCenter[i], farY),
                    "pos2=" + Pair(laneCenter[i], nearY),
                    "size=" + Pair(colW[i], capH720),
                    "size2=" + Pair(colW[i], capH720),
                    "type=" + (useTiled ? "3" : "2"),
                    "toggle=3",
                    "tex=" + texFile,
                    "tex2=" + tex2File,
                    "tex3=" + tex3File
                };
                if (tex5File != texFile) noteProps.Add("tex5=" + tex5File);
                if (!useTiled) noteProps.Add("type2=1");
                ui.Node("note-" + (i + 1), noteProps.ToArray());

                // Touch rect inflates into half of adjacent gaps (Column.cs:203)
                double leftPad = i > 0 ? gapW[i - 1] * 0.5 : 0;
                double rightPad = i < k - 1 ? gapW[i] * 0.5 : 0;
                touchProps.Add("rect" + (i + 1) + "=" + Pair(laneLeft[i] - leftPad, 0) + "," + Pair(colW[i] + leftPad + rightPad, Height720));
            }
            ui.Node("touch", touchProps.ToArray());

            // 6. Keys (key-1..K) — z=5 if KeysUnderNotes, else z=20
            int keyZ = m.KeysUnderNotes ? 5 : 20;
            for (int i = 0; i < k; i++)
            {
                string sym = m.FallbackSymbol(i);
                var upAnim = osu.ResolveAnimation(m.GetImage("KeyImage" + i), "mania-key" + sym, allowAnim: false);
                var dnAnim = osu.ResolveAnimation(m.GetImage("KeyImage" + i + "D"), "mania-key" + sym + "D", allowAnim: false);
                if (upAnim.IsAllTransparent && dnAnim.IsAllTransparent) continue;

                var upSp = upAnim.First;
                var dnSp = dnAnim.First ?? upSp;
                if (upSp == null && dnSp == null) continue;

                double targetDispH = Math.Max(upSp?.DisplayHeight ?? 0, dnSp?.DisplayHeight ?? 0);
                if (targetDispH <= 0.1) continue;
                double keyH720 = targetDispH * OsuSkin.Unit768To720;

                byte[] upBytes = upSp != null ? OsuSkin.PadToDisplayHeight(upSp, targetDispH) : OsuSkin.MakeTransparentPng();
                byte[] dnBytes = dnSp != null ? OsuSkin.PadToDisplayHeight(dnSp, targetDispH) : upBytes;

                bool flipKey = m.UpsideDown && m.FlipWhenUpsideDown("KeyFlipWhenUpsideDown" + i, true);
                if (flipKey)
                {
                    upBytes = OsuSkin.FlipVerticalPng(upBytes);
                    dnBytes = OsuSkin.FlipVerticalPng(dnBytes);
                }

                string upFile = PutAsset(upBytes);
                string dnFile = PutAsset(dnBytes);
                coverCandidate = coverCandidate ?? upFile;

                ui.Node("key-" + (i + 1),
                    "anchor=" + (m.UpsideDown ? "1" : "7"),
                    "zindex=" + keyZ,
                    "pos=" + Pair(laneCenter[i], m.UpsideDown ? Height720 : 0),
                    "size=" + Pair(colW[i], keyH720),
                    "tex=" + upFile,
                    "tex2=" + dnFile);
            }

            // 7. StageLight / Key Press Beams (press-1..K, z = 4)
            var lightAnim = osu.ResolveAnimation(m.GetImage("StageLight"), "mania-stage-light", allowAnim: true);
            if (!lightAnim.IsAllTransparent)
            {
                double lightYFromBottom = (480.0 - m.LightPosition) * OsuSkin.Unit480To720;
                double lightY = m.UpsideDown ? (Height720 - lightYFromBottom) : lightYFromBottom;
                double lightH720 = Math.Max(1, lightAnim.First.DisplayHeight * OsuSkin.Unit768To720);
                int interval = Math.Max(10, (int)Math.Round(1000.0 / Math.Max(1, m.LightFramePerSecond)));

                for (int i = 0; i < k; i++)
                {
                    var tint = m.GetColour("ColourLight" + (i + 1), OsuColor.White).DisallowZeroAlpha();
                    var tintedFrames = new List<byte[]>(lightAnim.Frames.Count);
                    foreach (var f in lightAnim.Frames)
                    {
                        byte[] b = OsuSkin.TintPng(f.PngBytes, tint);
                        if (m.UpsideDown) b = OsuSkin.FlipVerticalPng(b);
                        tintedFrames.Add(b);
                    }
                    var props = new List<string>
                    {
                        "anchor=" + (m.UpsideDown ? "1" : "7"),
                        "zindex=4",
                        "pos=" + Pair(laneCenter[i], lightY),
                        "size=" + Pair(colW[i], lightH720)
                    };
                    if (tintedFrames.Count == 1) props.Add("tex=" + PutAsset(tintedFrames[0]));
                    else
                    {
                        props.Add("frame=" + PutSequence(tintedFrames));
                        props.Add("interval=" + interval);
                    }
                    ui.Node("press-" + (i + 1), props.ToArray());
                }
            }

            // 8. StageBottom foreground (z = 25) — LegacyStageForeground scales 1.6f in 768p = 1.5x in 720p
            var bottomAnim = osu.ResolveAnimation(m.GetImage("StageBottom"), "mania-stage-bottom", allowAnim: true);
            if (!bottomAnim.IsAllTransparent)
            {
                var bs = bottomAnim.First;
                double bw = bs.DisplayWidth * OsuSkin.StableScale * OsuSkin.Unit768To720 * fitScale;
                double bh = bs.DisplayHeight * OsuSkin.StableScale * OsuSkin.Unit768To720 * fitScale;
                var bFrames = bottomAnim.Frames.Select(f => m.UpsideDown ? OsuSkin.FlipVerticalPng(f.PngBytes) : f.PngBytes).ToList();
                var props = new List<string>
                {
                    "anchor=" + (m.UpsideDown ? "1" : "7"),
                    "zindex=25",
                    "pos=" + Pair(width720 * 0.5, m.UpsideDown ? Height720 : 0),
                    "size=" + Pair(bw, bh)
                };
                if (bFrames.Count == 1) props.Add("tex=" + PutAsset(bFrames[0]));
                else
                {
                    props.Add("frame=" + PutSequence(bFrames));
                    props.Add("interval=" + Math.Max(16, osu.AnimationFramerate > 0 ? 1000 / osu.AnimationFramerate : 42));
                }
                ui.Node("_osu_stage_bottom", props.ToArray());
            }

            // 9. Hit Explosions: LightingN (hit-1..K) & LightingL (hitl-1..K), Additive blend=1
            var hitNAnim = osu.ResolveAnimation(m.GetImage("LightingN"), "lightingN", allowAnim: true);
            bool hitMotionAdded = false;
            if (!hitNAnim.IsAllTransparent)
            {
                int nFrames = hitNAnim.Frames.Count;
                int interval = Math.Max(17, (int)Math.Round(170.0 / Math.Max(1, nFrames)));
                string mediaProp = nFrames == 1 ? ("tex=" + PutAsset(hitNAnim.First.PngBytes)) : ("frame=" + PutSequence(hitNAnim.Frames.Select(f => f.PngBytes).ToList()));
                if (nFrames == 1)
                {
                    ui.Motion("osu_hit_flash", "opacity=100,0,180");
                    hitMotionAdded = true;
                }
                for (int i = 0; i < k; i++)
                {
                    double sc = m.ExplosionScale(i, osu.Version) * fitScale;
                    double w = Math.Max(2, hitNAnim.First.DisplayWidth * OsuSkin.Unit768To720 * sc);
                    double h = Math.Max(2, hitNAnim.First.DisplayHeight * OsuSkin.Unit768To720 * sc);
                    ui.Node("hit-" + (i + 1),
                        "anchor=4", "zindex=30", "blend=1",
                        "pos=" + Pair(laneCenter[i], hitY),
                        "size=" + Pair(w, h),
                        mediaProp,
                        nFrames > 1 ? "interval=" + interval : null,
                        hitMotionAdded ? "motion=osu_hit_flash" : null);
                }
            }

            var hitLAnim = osu.ResolveAnimation(m.GetImage("LightingL"), "lightingL", allowAnim: true);
            if (!hitLAnim.IsAllTransparent)
            {
                int lFrames = hitLAnim.Frames.Count;
                int interval = Math.Max(17, (int)Math.Round(170.0 / Math.Max(1, lFrames)));
                string mediaProp = lFrames == 1 ? ("tex=" + PutAsset(hitLAnim.First.PngBytes)) : ("frame=" + PutSequence(hitLAnim.Frames.Select(f => f.PngBytes).ToList()));
                for (int i = 0; i < k; i++)
                {
                    double sc = m.HoldLightScale(i, osu.Version) * fitScale;
                    double w = Math.Max(2, hitLAnim.First.DisplayWidth * OsuSkin.Unit768To720 * sc);
                    double h = Math.Max(2, hitLAnim.First.DisplayHeight * OsuSkin.Unit768To720 * sc);
                    ui.Node("hitl-" + (i + 1),
                        "anchor=4", "zindex=31", "blend=1",
                        "pos=" + Pair(laneCenter[i], hitY),
                        "size=" + Pair(w, h),
                        mediaProp,
                        lFrames > 1 ? "interval=" + interval : null);
                }
            }

            // 10. Judgements (judge-1: osu 6 grades -> Malody 4 grades Best/Cool/Good/Miss)
            EmitJudgements(ui, m);

            // 11. HUD: Combo, Score, Acc, HP, Pause, Skip
            EmitHud(ui, m, stageLeft);

            return ui.Finish(osu.Author, sectionAppliedLnCut);
        }

        void EmitStageEdge(MuiBuilder ui, string customImage, string defaultBase, double edgeX, bool isLeft)
        {
            var anim = osu.ResolveAnimation(customImage, defaultBase, allowAnim: false);
            if (anim.IsAllTransparent) return;
            var sp = anim.First;
            double w = sp.DisplayWidth * OsuSkin.Unit768To720;
            if (w <= 0.5) return;
            string file = PutAsset(sp.PngBytes);
            ui.Node(isLeft ? "_osu_stage_left" : "_osu_stage_right",
                "anchor=" + (isLeft ? "2" : "0"), // TopRight flush with stageLeft, TopLeft flush with stageRight
                "zindex=1",
                "pos=" + Pair(edgeX, Height720),
                "size=" + Pair(w, Height720),
                "tex=" + file);
        }

        void EmitJudgements(MuiBuilder ui, OsuManiaSection m)
        {
            var g300g = osu.ResolveAnimation(m.GetImage("Hit300g"), "mania-hit300g", allowAnim: true);
            var g300  = osu.ResolveAnimation(m.GetImage("Hit300"),  "mania-hit300",  allowAnim: true);
            var g200  = osu.ResolveAnimation(m.GetImage("Hit200"),  "mania-hit200",  allowAnim: true);
            var g100  = osu.ResolveAnimation(m.GetImage("Hit100"),  "mania-hit100",  allowAnim: true);
            var g50   = osu.ResolveAnimation(m.GetImage("Hit50"),   "mania-hit50",   allowAnim: true);
            var g0    = osu.ResolveAnimation(m.GetImage("Hit0"),    "mania-hit0",    allowAnim: true);

            // Best mapping follows JudgeMode:
            // - AutoDerive: preserve Hit300g even if 1x1 transparent (matches pro osu! hidden-300g skins), else Hit300
            // - Universal: prefer visible judgement (fall back to Hit300 if Hit300g is hidden/transparent)
            // - Hide300g / UniversalHide300g: force Best transparent so only Cool/Good/Miss display
            OsuAnim best;
            if (judgeMode == JudgeMode.Hide300g || judgeMode == JudgeMode.UniversalHide300g)
                best = new OsuAnim();
            else if (judgeMode == JudgeMode.Universal)
                best = !g300g.IsAllTransparent ? g300g : (!g300.IsAllTransparent ? g300 : g300g);
            else
                best = (!g300g.IsEmpty || g300g.ExplicitMissing) ? g300g : g300;
            bool coolUsed200 = !g200.IsEmpty;
            OsuAnim cool = coolUsed200 ? g200 : (!g100.IsEmpty ? g100 : g300);
            OsuAnim good = coolUsed200 ? (!g100.IsEmpty ? g100 : g50) : (!g50.IsEmpty ? g50 : g100);
            OsuAnim miss = g0;

            var grades = new[] { best, cool, good, miss };
            double judgeY = m.UpsideDown
                ? Clamp(m.ScorePosition * OsuSkin.Unit480To720, 40, Height720 - 40)
                : Clamp(Height720 - m.ScorePosition * OsuSkin.Unit480To720, 40, Height720 - 40);

            if (grades.All(g => g.IsEmpty))
            {
                ui.Node("judge-1", "type=1", "anchor=4", "pos=" + Pair(width720 * 0.5, judgeY),
                    "size=200,0", "zindex=40", "frame=ui-play-score/0-3");
                return;
            }

            // Compute shared display bounding box across all visible judgement frames so none stretch or distort
            var visibleFrames = grades.SelectMany(g => g.Frames).Where(f => !f.IsTransparent).ToList();
            double maxDispW = visibleFrames.Count > 0 ? visibleFrames.Max(f => f.DisplayWidth) : 16;
            double maxDispH = visibleFrames.Count > 0 ? visibleFrames.Max(f => f.DisplayHeight) : 16;
            double drawW = Math.Max(2, maxDispW * OsuSkin.Unit768To720);
            double drawH = Math.Max(2, maxDispH * OsuSkin.Unit768To720);
            int canvasW = Math.Max(2, Math.Min(1024, (int)Math.Round(maxDispW * 2)));
            int canvasH = Math.Max(2, Math.Min(1024, (int)Math.Round(maxDispH * 2)));

            byte[] blankJudge = null;
            Func<byte[]> getBlankJudge = () =>
            {
                if (blankJudge == null)
                    using (var b = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb))
                        blankJudge = Images.Encode(b);
                return blankJudge;
            };

            Func<OsuSprite, byte[]> placeJudge = sp =>
            {
                if (sp == null || sp.IsTransparent) return getBlankJudge();
                if (sp.PixelWidth == canvasW && sp.PixelHeight == canvasH) return sp.PngBytes;
                int dw = Math.Max(1, (int)Math.Round(canvasW * (sp.DisplayWidth / maxDispW)));
                int dh = Math.Max(1, (int)Math.Round(canvasH * (sp.DisplayHeight / maxDispH)));
                using (var ms = new MemoryStream(sp.PngBytes))
                using (var src = new Bitmap(ms))
                using (var dst = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(src, new Rectangle((canvasW - dw) / 2, (canvasH - dh) / 2, dw, dh), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                    return Images.Encode(dst);
                }
            };

            bool animated = grades.Any(g => g.Frames.Count > 1);
            if (!animated)
            {
                var four = grades.Select(g => placeJudge(g.First)).ToList();
                ui.Node("judge-1",
                    "type=1", "anchor=4", "zindex=40",
                    "pos=" + Pair(width720 * 0.5, judgeY),
                    "size=" + Pair(drawW, drawH),
                    "frame=" + PutSequence(four));
            }
            else
            {
                var props = new List<string>
                {
                    "type=3", "anchor=4", "zindex=40",
                    "pos=" + Pair(width720 * 0.5, judgeY),
                    "size=" + Pair(drawW, drawH),
                    "interval=50"
                };
                for (int i = 0; i < 4; i++)
                {
                    var list = grades[i].Frames.Count > 0
                        ? grades[i].Frames.Select(placeJudge).ToList()
                        : new List<byte[]> { OsuSkin.MakeTransparentPng() };
                    props.Add("frame" + (i == 0 ? "" : (i + 1).ToString(CultureInfo.InvariantCulture)) + "=" + PutSequence(list));
                }
                ui.Node("judge-1", props.ToArray());
            }
        }

        string LoadDigitFont(string prefix, int overlap, bool needAccSymbols, out double fsize720, out double spacing, out bool proportional)
        {
            fsize720 = 32; spacing = 0.85; proportional = false;
            var glyphs = new List<OsuSprite>(needAccSymbols ? 12 : 10);
            for (int d = 0; d < 10; d++)
            {
                var sp = osu.LoadSprite(prefix + "-" + d);
                if (sp == null) return null;
                glyphs.Add(sp);
            }
            if (needAccSymbols)
            {
                // Malody 4.3.7 & V font-number/0-11 slot order: 0..9, 10 = '%', 11 = '.'
                var pct = osu.LoadSprite(prefix + "-percent");
                var dot = osu.LoadSprite(prefix + "-dot");
                if (dot == null || pct == null) return null;
                glyphs.Add(pct);
                glyphs.Add(dot);
            }
            if (glyphs.All(g => g.IsTransparent)) return null;

            double maxDispH = Math.Max(8, glyphs.Max(g => g.DisplayHeight));
            double zeroDispW = Math.Max(4, glyphs[0].DisplayWidth);
            fsize720 = Clamp(maxDispH * OsuSkin.Unit768To720, 10, 140);
            spacing = Clamp(1.0 - overlap / Math.Max(1.0, zeroDispW), 0.25, 1.5);
            proportional = glyphs.Any(g => Math.Abs(g.DisplayWidth - zeroDispW) > 1.0);

            // Normalize digit frames to consistent pixel height so Malody renders digits aligned nicely
            int refPxH = Math.Max(8, Math.Min(256, glyphs.Max(g => g.PixelHeight)));
            var bytes = new List<byte[]>(glyphs.Count);
            foreach (var g in glyphs)
            {
                if (Math.Abs(g.DisplayHeight - maxDispH) < 1.0)
                {
                    bytes.Add(g.PngBytes);
                }
                else
                {
                    int targetW = Math.Max(2, (int)Math.Round(refPxH * (g.DisplayWidth / maxDispH)));
                    int drawH = Math.Max(1, (int)Math.Round(refPxH * (g.DisplayHeight / maxDispH)));
                    using (var ms = new MemoryStream(g.PngBytes))
                    using (var src = new Bitmap(ms))
                    using (var dst = new Bitmap(targetW, refPxH, PixelFormat.Format32bppArgb))
                    using (var gr = Graphics.FromImage(dst))
                    {
                        gr.Clear(Color.Transparent);
                        gr.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        gr.PixelOffsetMode = PixelOffsetMode.Half;
                        gr.DrawImage(src, new Rectangle(0, refPxH - drawH, targetW, drawH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                        bytes.Add(Images.Encode(dst));
                    }
                }
            }
            return PutSequence(bytes);
        }

        string defaultDigits10, defaultDigits12;
        string GetDefaultDigits(bool withAcc)
        {
            if (withAcc && defaultDigits12 != null) return defaultDigits12;
            if (!withAcc && defaultDigits10 != null) return defaultDigits10;
            // Malody 4.3.7 & V score-acc 12-frame order: 0..9, 10 = '%', 11 = '.'
            string[] chars = withAcc
                ? new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "%", "." }
                : new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
            var frames = new List<byte[]>(chars.Length);
            using (var font = new Font("Segoe UI", 42f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                foreach (string ch in chars)
                {
                    int w = ch == "." ? 20 : ch == "%" ? 48 : 38;
                    int h = 56;
                    using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        using (var shadow = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                            g.DrawString(ch, font, shadow, new RectangleF(1.5f, 2f, w, h), sf);
                        g.DrawString(ch, font, Brushes.White, new RectangleF(0, 0, w, h), sf);
                        frames.Add(Images.Encode(bmp));
                    }
                }
            }
            string seq = PutSequence(frames);
            if (withAcc) defaultDigits12 = seq; else defaultDigits10 = seq;
            return seq;
        }

        void EmitHud(MuiBuilder ui, OsuManiaSection m, double stageLeft)
        {
            // Combo counter centered at ComboPosition
            double comboY = m.UpsideDown
                ? Clamp(m.ComboPosition * OsuSkin.Unit480To720, 30, Height720 - 30)
                : Clamp(Height720 - m.ComboPosition * OsuSkin.Unit480To720, 30, Height720 - 30);
            string comboFrame = LoadDigitFont(osu.ComboPrefix, osu.ComboOverlap, false, out double comboSize, out double comboSp, out bool comboProp);
            string scoreFrame = LoadDigitFont(osu.ScorePrefix, osu.ScoreOverlap, false, out double scoreSize, out double scoreSp, out bool scoreProp);
            string accFrame = LoadDigitFont(osu.ScorePrefix, osu.ScoreOverlap, true, out double accSize, out double accSp, out bool accProp);

            if (comboFrame == null && scoreFrame != null)
            {
                comboFrame = scoreFrame; comboSize = scoreSize; comboSp = scoreSp; comboProp = scoreProp;
            }
            if (scoreFrame == null && comboFrame != null)
            {
                scoreFrame = comboFrame; scoreSize = comboSize; scoreSp = comboSp; scoreProp = comboProp;
            }

            ui.Node("score-combo", "anchor=4", "zindex=45",
                "pos=" + Pair(width720 * 0.5, comboY),
                "fsize=" + Num(comboFrame != null ? comboSize : 42),
                "frame=" + (comboFrame ?? GetDefaultDigits(false)),
                "pos2=" + Num(comboFrame != null ? comboSp : 0.82) + "px,0",
                "type=" + (comboFrame != null && comboProp ? "1" : "0"),
                "interval=1");

            // Score (top-right) & Acc (right below score)
            double scoreDrawSize = scoreFrame != null ? Math.Min(scoreSize, 42) : 28;
            ui.Node("score-score", "anchor=2", "zindex=45",
                "pos=100%-12,100%-8",
                "fsize=" + Num(scoreDrawSize),
                "frame=" + (scoreFrame ?? GetDefaultDigits(false)),
                "pos2=" + Num(scoreFrame != null ? scoreSp : 0.78) + "px,0",
                "type=" + (scoreFrame != null && scoreProp ? "1" : "0"),
                "interval=1");

            double accDrawSize = accFrame != null ? Math.Min(accSize * 0.62, 26) : 20;
            ui.Node("score-acc", "anchor=2", "zindex=45",
                "pos=100%-12," + Num(Height720 - scoreDrawSize - 16),
                "fsize=" + Num(accDrawSize),
                "frame=" + (accFrame ?? GetDefaultDigits(true)),
                "pos2=" + Num(accFrame != null ? accSp : 0.78) + "px,0",
                "type=" + (accFrame != null && accProp ? "1" : "1"),
                "interval=1");

            // Health bar (scorebar-bg + scorebar-colour) — matches LegacyHealthDisplay.cs
            // All-mode osu! skins often ship a full-screen 1366x768 osu!standard scorebar-bg (avatar + banner).
            // In osu!mania that standard HUD is never pasted horizontally over top-left; suppress it so it never
            // collides with mania-stage-left, Malody's pause/title, or the playfield on 16:10 screens.
            var sbBg = osu.LoadSprite("scorebar-bg");
            bool isNewStyle = osu.Version >= 2.1m || osu.LoadSprite("scorebar-marker") != null;
            var sbColAnim = osu.ResolveAnimation(null, "scorebar-colour", allowAnim: true);
            bool stdFullScorebarBg = sbBg != null && !sbBg.IsTransparent && (sbBg.DisplayHeight > 180 || sbBg.DisplayWidth > 900);
            if (stdFullScorebarBg)
            {
                if (!sbColAnim.IsAllTransparent && stageLeft > 160)
                {
                    var cf = sbColAnim.First;
                    byte[] trimBytes = OsuSkin.TrimTransparentPng(cf.PngBytes, out int tw, out int th);
                    double maxW = Math.Max(60, Math.Min(260, stageLeft - 118));
                    double dispW = Math.Min(maxW, (tw / cf.ScaleAdjust) * OsuSkin.Unit768To720);
                    double dispH = Clamp(dispW * (th / (double)Math.Max(1, tw)), 6, 12);
                    ui.Node("hp-1", "type=0", "type2=0", "anchor=0", "zindex=49",
                        "pos=" + Pair(104, Height720 - 5),
                        "size=" + Pair(dispW, dispH),
                        "tex=" + PutAsset(trimBytes));
                }
                else
                {
                    ui.Node("hp-1", "type=0", "type2=0", "anchor=0", "zindex=49",
                        "pos=0," + Num(Height720),
                        "size=1,1", "opacity=0",
                        "tex=" + TransparentFile());
                }
            }
            else
            {
                double maxBarW = stageLeft > 140 ? stageLeft - 12 : width720 * 0.4;
                if (sbBg != null && !sbBg.IsTransparent)
                {
                    double bgW = sbBg.DisplayWidth * OsuSkin.Unit768To720;
                    double bgH = sbBg.DisplayHeight * OsuSkin.Unit768To720;
                    if (bgW > maxBarW && maxBarW > 60)
                    {
                        double k = maxBarW / bgW;
                        bgW *= k; bgH *= k;
                    }
                    ui.Node("_osu_scorebar_bg", "anchor=0", "zindex=48",
                        "pos=0," + Num(Height720),
                        "size=" + Pair(bgW, bgH),
                        "tex=" + PutAsset(sbBg.PngBytes));
                }
                if (!sbColAnim.IsAllTransparent)
                {
                    var cf = sbColAnim.First;
                    double fx = (isNewStyle ? 7.5 : 3.0) * OsuSkin.Unit480To720;
                    double fy = Height720 - (isNewStyle ? 7.8 : 10.0) * OsuSkin.Unit480To720;
                    double fw = cf.DisplayWidth * OsuSkin.Unit768To720;
                    double fh = cf.DisplayHeight * OsuSkin.Unit768To720;
                    if (fx + fw > maxBarW && maxBarW > fx + 40)
                    {
                        double k = (maxBarW - fx) / fw;
                        fw *= k; fh *= k;
                    }
                    ui.Node("hp-1", "type=0", "type2=0", "anchor=0", "zindex=49",
                        "pos=" + Pair(fx, fy),
                        "size=" + Pair(fw, fh),
                        "tex=" + PutAsset(cf.PngBytes));
                }
                else if (!sbColAnim.IsEmpty || sbBg != null)
                {
                    // Skin intentionally hid scorebar with 1x1 transparent sprite -> suppress Malody stock HP bar
                    ui.Node("hp-1", "type=0", "type2=0", "anchor=0", "zindex=49",
                        "pos=0," + Num(Height720),
                        "size=1,1", "opacity=0",
                        "tex=" + TransparentFile());
                }
                else
                {
                    string hpBgPng = PutAsset(OsuSkin.MakeSolidPng(16, 8, new OsuColor(20, 24, 30, 180)));
                    string hpFillPng = PutAsset(OsuSkin.MakeSolidPng(16, 8, new OsuColor(105, 225, 255, 235)));
                    double defW = Math.Max(80, Math.Min(256, stageLeft - 118));
                    ui.Node("_hud_hp_bg", "anchor=0", "pos=102," + Num(Height720 - 12), "size=" + Pair(defW + 4, 16), "zindex=48", "tex=" + hpBgPng);
                    ui.Node("hp-1", "type=0", "type2=0", "anchor=0", "pos=104," + Num(Height720 - 14), "size=" + Pair(defW, 12), "zindex=49", "tex=" + hpFillPng);
                }
            }

            // Progress bar (packed white pixel so both 4.x and V have zero missing-asset warnings)
            string whiteBar = PutAsset(OsuSkin.MakeSolidPng(8, 4, new OsuColor(255, 255, 255, 210)));
            ui.Node("progress", "type=0", "type2=0", "anchor=0", "pos=0,100%", "size=100%,3", "zindex=50", "tex=" + whiteBar);

            // Pause button / Skip button (optional; subsample huge >24-frame skip animations to keep skin fast & compact)
            var skipAnim = osu.ResolveAnimation(null, "play-skip", allowAnim: true);
            if (!skipAnim.IsAllTransparent)
            {
                var sf = skipAnim.First;
                double sw = Clamp(sf.DisplayWidth * OsuSkin.Unit768To720, 24, 320);
                double sh = Clamp(sf.DisplayHeight * OsuSkin.Unit768To720, 16, 160);
                var skipFrames = skipAnim.Frames;
                int skipInterval = 50;
                if (skipFrames.Count > 24)
                {
                    var sampled = new List<OsuSprite>(24);
                    for (int si = 0; si < 24; si++)
                        sampled.Add(skipFrames[(int)Math.Round(si * (skipFrames.Count - 1) / 23.0)]);
                    skipInterval = Math.Max(50, Math.Min(500, (int)Math.Round(50.0 * skipFrames.Count / 24.0)));
                    skipFrames = sampled;
                }
                int skipMaxDim = skipFrames.Count > 1 ? 512 : 768;
                ui.Node("skip", "anchor=8", "zindex=55",
                    "pos=100%-8,8",
                    "size=" + Pair(sw, sh),
                    skipFrames.Count == 1
                        ? ("tex=" + PutAsset(OsuSkin.DownscalePngIfLarger(sf.PngBytes, skipMaxDim)))
                        : ("frame=" + PutSequence(skipFrames.Select(f => OsuSkin.DownscalePngIfLarger(f.PngBytes, skipMaxDim)).ToList())),
                    skipFrames.Count > 1 ? ("interval=" + skipInterval) : null);
            }
        }

        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

        string WriteMsz(string outputDir, string stem, List<int> keys, out string savedTempPath, bool keepFinalMsz, Action<string> log)
        {
            var scripts = new Dictionary<int, string>();
            string hitAudioPath = osu.FindAudio("normal-hitnormal", "soft-hitnormal", "drum-hitnormal");
            string hitAudioAsset = null;
            if (hitAudioPath != null)
            {
                string ext = Path.GetExtension(hitAudioPath).ToLowerInvariant();
                if (ext == ".wav" || ext == ".ogg" || ext == ".mp3")
                {
                    try { hitAudioAsset = PutAsset(osu.ReadRaw(hitAudioPath, 32 << 20), ext); }
                    catch (Exception) { osu.Warn("打击音效无法读取，已跳过：" + hitAudioPath); }
                }
            }

            string cover = null;
            foreach (int k in keys)
            {
                string script = BuildKeyScript(osu.Mania[k], hitAudioAsset, out string candidate);
                scripts[k] = script;
                if (cover == null && candidate != null) cover = candidate;
            }
            if (cover == null) cover = TransparentFile();

            string title = SafeText(osu.Name);
            if (title.Length == 0) title = stem;
            string desc = "Converted from osu!mania (" + string.Join("/", keys.Select(k => k + "K")) + ")";
            var previewJson = new JavaScriptSerializer().Serialize(new
            {
                title,
                desc,
                creator = SafeText(osu.Author),
                cover,
                version = 1,
                mode = 0
            });

            Directory.CreateDirectory(outputDir);
            string tmp = Path.Combine(outputDir, ".keyskin-osu-" + Guid.NewGuid().ToString("N") + ".tmp");
            savedTempPath = tmp;
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    Conversion.Write(zip, "preview.json", Utf8.GetBytes(previewJson));
                    foreach (var kv in scripts)
                        Conversion.Write(zip, "script-key-" + kv.Key + "K.mui", Utf8.GetBytes(kv.Value));
                    foreach (var kv in assets)
                        Conversion.Write(zip, kv.Key, kv.Value, CompressionLevel.NoCompression);
                }

                // Self-check every generated .mui via Malody 4.x parser
                using (var check = new Archive(tmp))
                {
                    foreach (int k in keys)
                    {
                        var parsed = new Mui(check, "script-key-" + k + "K.mui", k, aspect);
                        if (!parsed.Parts.ContainsKey("note-1"))
                            throw new InvalidDataException(k + "K 生成的 4.x 皮肤复读失败。");
                    }
                }

                if (!keepFinalMsz) return tmp;

                string target = Conversion.Commit(tmp, outputDir, stem, ".msz");
                savedTempPath = null;
                log("  已生成 4.x  " + Path.GetFileName(target) + "   ·   " + string.Join("/", keys.Select(k => k + "K")) + "，" + assets.Count + " 个素材");
                return target;
            }
            catch
            {
                if (File.Exists(tmp)) File.Delete(tmp);
                savedTempPath = null;
                throw;
            }
        }

        public static Conversion.Result Convert(string input, string output, ConvertTarget target, Action<string> log,
            double compensation = 0, double aspect = 16d / 9, bool nativeNotes = false, JudgeMode judgeMode = JudgeMode.AutoDerive, double? lnCutPx = null, OsuSimOptions osuSim = null)
        {
            string fullInput = Path.GetFullPath(input);
            if (File.Exists(fullInput) && Path.GetFileName(fullInput).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))
                fullInput = Path.GetDirectoryName(fullInput);

            string fallbackName = Directory.Exists(fullInput)
                ? Path.GetFileName(fullInput.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(fullInput);

            var result = new Conversion.Result();
            string outDir = Path.GetFullPath(output);

            using (var archive = new Archive(fullInput, null, true))
            {
                var osu = new OsuSkin(archive, fallbackName);
                var supportedKeys = osu.Mania.Keys.Where(k => k >= 3 && k <= 10).ToList();
                var skippedKeys = osu.Mania.Keys.Where(k => k < 3 || k > 10).ToList();
                if (skippedKeys.Count > 0)
                    osu.Warn("Malody 仅支持 3K–10K，已略过 " + string.Join("/", skippedKeys.Select(k => k + "K")) + " 段落。");
                if (supportedKeys.Count == 0)
                    throw new InvalidDataException("未在 osu!mania 皮肤中找到 3K 至 10K 的 [Mania] 配置或默认 mania 贴图。");

                bool want4x = target == ConvertTarget.Malody4 || target == ConvertTarget.MalodyBoth || target == ConvertTarget.Auto;
                bool wantV  = target == ConvertTarget.MalodyV || target == ConvertTarget.MalodyBoth || target == ConvertTarget.Auto;

                string dirLabel = want4x && wantV ? "osu!mania → 4.x + V" : want4x ? "osu!mania → 4.x" : "osu!mania → V";
                log(Program.InputName(fullInput) + "   ·   " + dirLabel + "   ·   " + string.Join(" / ", supportedKeys.Select(k => k + "K")));

                string stem = CleanFileName(osu.Name, CleanFileName(fallbackName, "osu_mania_skin"));
                var builder = new OsuToMalody(osu, aspect, judgeMode, for4xRuntime: want4x, userLnCutPx: lnCutPx);
                string tempToDelete = null, vTempToDelete = null;
                try
                {
                    string mszPath = builder.WriteMsz(outDir, stem, supportedKeys, out tempToDelete, keepFinalMsz: want4x, log: log);
                    if (want4x) result.Files.Add(mszPath);
                    if (builder.DetectedSourceLnCut > 0.5)
                    {
                        if (!lnCutPx.HasValue)
                            osu.Warn("检测到源皮肤自带投机取巧（面尾缩短约 " + Num(builder.DetectedSourceLnCut) + " px），已自动保留。");
                        else
                            osu.Warn("检测到源皮肤自带投机取巧（约 " + Num(builder.DetectedSourceLnCut) + " px），已按设定调整为 " + Num(builder.AppliedLnCut) + " px（未叠加）。");
                    }
                    if (want4x && builder.AppliedLnCut > 0.5)
                        osu.Warn("Malody 4.x 因引擎底层限制保持完整不变形原长条（已写入 # KeyBridge-LnCut 标记供转 V / osu! 还原）。");
                    if (wantV && builder.AppliedLnCut > 0.5)
                        osu.Warn("Malody V 已启用投机取巧（精确缩短面尾 " + Num(builder.AppliedLnCut) + " px，保留原面尾形状）。");
                    foreach (var w in osu.Warnings) log("     · " + w);

                    if (wantV)
                    {
                        byte[][] judge6Pngs = null;
                        if (osuSim != null && osuSim.HasAnyOutput)
                        {
                            var sec = osu.Mania[supportedKeys.Contains(4) ? 4 : supportedKeys[0]];
                            var gKeys = new[] { "Hit300g", "Hit300", "Hit200", "Hit100", "Hit50", "Hit0" };
                            var gDefs = new[] { "mania-hit300g", "mania-hit300", "mania-hit200", "mania-hit100", "mania-hit50", "mania-hit0" };
                            judge6Pngs = new byte[6][];
                            for (int gi = 0; gi < 6; gi++)
                            {
                                var sp = osu.ResolveAnimation(sec.GetImage(gKeys[gi]), gDefs[gi], allowAnim: false).First;
                                if (sp != null && !sp.IsTransparent) judge6Pngs[gi] = sp.PngBytes;
                            }
                        }
                        string vSourceMsz = mszPath;
                        if (want4x && builder.AnyCompensated4xHoldBody)
                        {
                            var vBuilder = new OsuToMalody(osu, aspect, judgeMode, for4xRuntime: false, userLnCutPx: lnCutPx);
                            vSourceMsz = vBuilder.WriteMsz(outDir, stem, supportedKeys, out vTempToDelete, keepFinalMsz: false, log: _ => { });
                        }
                        var vRes = Conversion.Convert4xToV(vSourceMsz, outDir, msg =>
                        {
                            // Keep V logs compact & avoid echoing internal temp filename
                            if (msg.Contains(".keyskin-osu-")) return;
                            log(msg);
                        }, compensation, aspect, null, nativeNotes, customTitle: osu.Name, customStem: stem, lnCutPx: lnCutPx, osuSim: osuSim, customJudge6Pngs: judge6Pngs);
                        result.Files.AddRange(vRes.Files);
                        result.Failed += vRes.Failed;
                    }
                }
                finally
                {
                    if (tempToDelete != null && File.Exists(tempToDelete))
                        try { File.Delete(tempToDelete); } catch { }
                    if (vTempToDelete != null && File.Exists(vTempToDelete))
                        try { File.Delete(vTempToDelete); } catch { }
                }
            }
            return result;
        }
    }
}
