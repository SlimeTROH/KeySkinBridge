using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KeySkin
{
    // Same-version in-place LN tail shortening ("投机取巧模式") for engines with glitch-free support:
    // osu!mania (.osk) -> .osk | Malody V (.msp) -> .msp.
    // Preserves every original asset/layout/audio and never stacks on top of existing cuts.
    internal static partial class LnCutAdjust
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        const string StandaloneMarkerBegin = "-- [KeyBridge-LnCut-Standalone-Begin]";
        const string StandaloneMarkerEnd = "-- [KeyBridge-LnCut-Standalone-End]";

        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));
        static string Num(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        static string StripLnSuffix(string text)
            => Regex.Replace((text ?? "").Trim(), @"\s*\((?:LN-[0-9]+(?:\.[0-9]+)?px(?:\s*·\s*(?:OsuSim|HitBar))?|OsuSim|HitBar)\)\s*$", "", RegexOptions.IgnoreCase).Trim();
        static string ApplyLnSuffix(string text, double cut, bool osuSim = false, bool hitBarOnly = false)
        {
            string b = StripLnSuffix(text);
            if (b.Length == 0) b = "Key Skin";
            string tag = osuSim ? "OsuSim" : hitBarOnly ? "HitBar" : null;
            if (tag != null && cut <= 0.5) return b + " (" + tag + ")";
            if (tag != null) return b + " (LN-" + Num(cut) + "px · " + tag + ")";
            return b + " (LN-" + Num(cut) + "px)";
        }
        static string CleanFileName(string raw, string fallback)
        {
            string s = Regex.Replace(raw ?? "", @"[\x00-\x1f<>:""/\\|?*]+", "_").Trim(' ', '.');
            if (s.Length > 84) s = s.Substring(0, 84).TrimEnd();
            if (s.Length == 0) s = fallback;
            if (Regex.IsMatch(s, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)) s = "_" + s;
            return s;
        }
        static string ReadEmbeddedLua(string name) => Skin.ReadScript(name);
        static string ResolveSourcePath(string input)
        {
            string full = Path.GetFullPath(input);
            string fname = Path.GetFileName(full);
            if (File.Exists(full) && (fname.Equals("skin.ini", StringComparison.OrdinalIgnoreCase) ||
                fname.Equals("info.asm", StringComparison.OrdinalIgnoreCase)))
                return Path.GetDirectoryName(full);
            return full;
        }

        public static Conversion.Result Adjust(string input, string output, Action<string> log,
            double? targetCutPx, double aspect = 16d / 9, string stockPath = null, OsuSimOptions osuSim = null, int? hands=null, TopCover cover=null, TrackLayout tracks=null)
        {
            double cut = Clamp(targetCutPx ?? 60, 0, 300);
            var format = Conversion.DetectFormat(input);
            switch (format)
            {
                case SkinFormat.OsuMania: return AdjustOsu(input, output, log, cut,tracks,aspect,targetCutPx.HasValue || tracks==null);
                case SkinFormat.MalodyV:  return AdjustMalodyV(input, output, log, !targetCutPx.HasValue && (hands.HasValue || tracks!=null || cover!=null || osuSim?.HasAnyOutput == true) ? (double?)null : cut, osuSim, aspect, hands, cover,tracks);
                default:
                    throw new InvalidDataException("Malody 4.x（4.3.7）引擎底层不支持无副作用的固定像素面尾缩短（裁剪拉伸会导致半空出现与变形，固定面尾黑遮罩会在高密短面条下遮挡面头与下方音符）；同版本投机取巧调整仅支持 osu!mania（.osk）与 Malody V（.msp）。如需在 Malody 中使用投机取巧，请选择「转为 Malody V」。");
            }
        }

        // =========================================================================
        // 1. osu!mania -> osu!mania (.osk)
        // =========================================================================
        static Conversion.Result AdjustOsu(string input, string output, Action<string> log, double targetCut,TrackLayout tracks,double aspect,bool editCut)
        {
            string sourcePath = ResolveSourcePath(input);
            string outDir = Path.GetFullPath(output);
            Directory.CreateDirectory(outDir);
            string fallbackName = Directory.Exists(sourcePath)
                ? Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(sourcePath);

            var result = new Conversion.Result();
            using (var archive = new Archive(sourcePath, null, utf8Names: true))
            {
                var osu = new OsuSkin(archive, fallbackName);
                if (osu.Mania.Count == 0)
                    throw new InvalidDataException("未在 osu! 皮肤中找到可用的 mania 键数配置或素材。");

                string rootPrefix = osu.RootDir.Length == 0 ? "" : osu.RootDir + "/";
                string iniArchivePath = OsuSkin.FindSkinIni(archive);
                string iniText = iniArchivePath != null ? archive.Text(iniArchivePath) : "";

                var overrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                var sectionUpdates = new Dictionary<int, Dictionary<string, string>>();
                var warnings = new List<string>();
                var percyMetaCache = new Dictionary<string, Tuple<int, int, int, int>>(StringComparer.OrdinalIgnoreCase);
                var shiftedPngCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                double maxDetectedCut = 0;
                bool anyTailPreserved = false;
                bool needBlank = false;

                foreach (var kv in osu.Mania)
                {
                    int k = kv.Key;
                    var m = kv.Value;
                    var secMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    bool anyChangedInSec = false;
                    bool secStyle1 = false;

                    if(tracks!=null)
                    {
                        tracks.Osu(m,aspect,secMap);
                        sectionUpdates[k]=secMap;
                    }
                    if(!editCut) continue;
                    for (int i = 0; i < k; i++)
                    {
                        string sym = m.FallbackSymbol(i);
                        double laneW720 = Math.Max(4.0, m.ColumnWidth[i] * 1.5);
                        var bodyAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "L"), "mania-note" + sym + "L", allowAnim: true, allowUltraTall: true);
                        var bodySp = bodyAnim.First;
                        if (bodySp == null || string.IsNullOrEmpty(bodySp.SourcePath)) continue;

                        byte[] rawBodyBytes = archive.Read(bodySp.SourcePath);
                        bool isUltraTallPercy = false;
                        double laneDetected = 0;
                        int rawW = bodySp.RawWidth > 0 ? bodySp.RawWidth : bodySp.PixelWidth;
                        int rawH = 0, topOpaque = 0, botOpaque = -1;

                        if (!percyMetaCache.TryGetValue(bodySp.SourcePath, out var metaInfo))
                        {
                            using (var ms = new MemoryStream(rawBodyBytes))
                            using (var rawBmp = new Bitmap(ms))
                            using (var argb = OsuSkin.CloneArgb(rawBmp))
                            {
                                int w0 = argb.Width, h0 = argb.Height, t0 = -1, b0 = -1;
                                if (h0 >= 2048) ScanVerticalBounds(argb, out t0, out b0);
                                metaInfo = Tuple.Create(w0, h0, t0, b0);
                                percyMetaCache[bodySp.SourcePath] = metaInfo;
                            }
                        }
                        rawW = metaInfo.Item1; rawH = metaInfo.Item2; topOpaque = metaInfo.Item3; botOpaque = metaInfo.Item4;
                        if (rawH >= 2048 && topOpaque >= 0 && botOpaque >= topOpaque)
                        {
                            isUltraTallPercy = true;
                            laneDetected = topOpaque * (laneW720 / Math.Max(1.0, rawW));
                            if (laneDetected > maxDetectedCut) maxDetectedCut = laneDetected;
                        }

                        var tapAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i), "mania-note" + sym, allowAnim: true);
                        var headAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "H"), "mania-note" + sym + "H", allowAnim: true);
                        var tailAnim = osu.ResolveAnimation(m.GetImage("NoteImage" + i + "T"), "mania-note" + sym + "T", allowAnim: true);
                        OsuSprite tapSp = tapAnim.First;
                        OsuSprite headSp = headAnim.IsEmpty && !headAnim.ExplicitMissing ? tapSp : headAnim.First;
                        OsuSprite tailSp = tailAnim.IsEmpty && !tailAnim.ExplicitMissing ? (headSp ?? tapSp) : tailAnim.First;
                        bool tailVisible = tailSp != null && !tailAnim.ExplicitMissing && !tailSp.IsTransparent;

                        byte[] tailCapBytes = null;
                        double capH720 = 0;
                        if (tailVisible && !isUltraTallPercy)
                        {
                            bool flipTail = m.FlipWhenUpsideDown("NoteFlipWhenUpsideDown" + i + "T", true) ==
                                            m.FlipWhenUpsideDown("NoteFlipWhenUpsideDown" + i + "L", true);
                            tailCapBytes = flipTail ? OsuSkin.FlipVerticalPng(tailSp.PngBytes) : tailSp.PngBytes;
                            capH720 = Clamp(m.EffectiveNoteHeightRefWidth * 1.5 * (tailSp.PixelHeight / (double)Math.Max(1, tailSp.PixelWidth)), 4, 360);
                        }

                        if (isUltraTallPercy)
                        {
                            // Losslessly re-shift existing ultra-tall Percy LN (keeps baked fade/cap/border intact!)
                            string cacheKey = bodySp.SourcePath + "|" + Math.Round(laneW720, 2).ToString(CultureInfo.InvariantCulture);
                            if (!shiftedPngCache.TryGetValue(cacheKey, out var shifted))
                            {
                                shifted = ReshiftOsuPercyPng(rawBodyBytes, topOpaque, botOpaque, targetCut, laneW720);
                                shiftedPngCache[cacheKey] = shifted;
                            }
                            string relBase = "kb_lncut/" + k + "k/note" + i + "L";
                            overrides[relBase + ".png"] = shifted;
                            secMap["NoteImage" + i + "L"] = relBase;
                            if (tailVisible && targetCut > 0.5)
                            {
                                secMap["NoteImage" + i + "T"] = "_blank";
                                needBlank = true;
                            }
                            anyChangedInSec = true;
                            secStyle1 = true;
                            anyTailPreserved = true;
                        }
                        else if (targetCut > 0.5)
                        {
                            bool tiledSrc = m.EffectiveNoteBodyStyle(osu.Version) != 0;
                            byte[] percyPng = MalodyToOsu.BuildOsuPercyBodyPng(rawBodyBytes, tailCapBytes, targetCut, laneW720, capH720, tiledSrc);
                            string relBase = "kb_lncut/" + k + "k/note" + i + "L";
                            overrides[relBase + ".png"] = percyPng;
                            secMap["NoteImage" + i + "L"] = relBase;
                            secMap["NoteImage" + i + "T"] = "_blank";
                            needBlank = true;
                            anyChangedInSec = true;
                            secStyle1 = true;
                            if (tailCapBytes != null) anyTailPreserved = true;
                        }
                    }

                    if (anyChangedInSec)
                    {
                        if (secStyle1) secMap["NoteBodyStyle"] = "1";
                        sectionUpdates[k] = secMap;
                    }
                }

                if (needBlank) overrides["_blank.png"] = OsuSkin.MakeTransparentPng();

                string newTitle = (editCut?ApplyLnSuffix(osu.Name, targetCut):osu.Name)+(tracks==null?"":" ["+tracks.Label+"]");
                string patchedIni = PatchOsuSkinIni(iniText, newTitle, osu.Author, sectionUpdates);
                overrides["skin.ini"] = Utf8.GetBytes(patchedIni);

                string stem = CleanFileName(newTitle, CleanFileName(fallbackName, "OsuSkin") + " (LN-" + Num(targetCut) + "px)");
                string tmp = Path.Combine(outDir, ".keyskin-lncut-osu-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string rawName in archive.Names)
                        {
                            if (rootPrefix.Length > 0 && !rawName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                            string rel = rawName.Substring(rootPrefix.Length);
                            if (rel.Length == 0 || !written.Add(rel)) continue;
                            if (overrides.TryGetValue(rel, out var rep))
                            {
                                var lvl = rel.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                                Conversion.Write(zip, rel, rep, lvl);
                            }
                            else
                            {
                                using (var dst = zip.CreateEntry(rel, CompressionLevel.NoCompression).Open())
                                    archive.CopyTo(rawName, dst);
                            }
                        }
                        foreach (var kv in overrides)
                        {
                            if (!written.Add(kv.Key)) continue;
                            var lvl = kv.Key.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                            Conversion.Write(zip, kv.Key, kv.Value, lvl);
                        }
                    }

                    // Self-verify generated .osk
                    using (var chk = new Archive(tmp, null, utf8Names: true))
                    {
                        var parsed = new OsuSkin(chk, stem);
                        foreach (int k in sectionUpdates.Keys)
                            if (!parsed.Mania.ContainsKey(k))
                                throw new InvalidDataException("调整后的 .osk 缺少 " + k + "K 段落校验失败。");
                    }

                    string target = Conversion.Commit(tmp, outDir, stem, ".osk");
                    result.Files.Add(target);
                    log(Program.InputName(sourcePath) + "   ·   osu!mania 同版本投机取巧调整   ·   " + string.Join(" / ", osu.Mania.Keys.Select(k => k + "K")));
                    if (!editCut) log("     · "+tracks.Label+"，保留原面尾设置。");
                    else if (maxDetectedCut > 0.5)
                        log("     · 检测到原皮肤自带投机取巧（约 " + Num(maxDetectedCut) + " px），已按绝对值调整为 " + Num(targetCut) + " px（未叠加）。");
                    else if (targetCut > 0.5)
                        log("     · 已生成 Percy LN（精确缩短面尾 " + Num(targetCut) + " px" + (anyTailPreserved ? "，已保留面尾形状" : "") + "）。");
                    else
                        log("     · 原皮肤无投机取巧，保持 0 px 无缩短。");
                    foreach (var w in warnings) log("     · " + w);
                    log("  已生成  " + Path.GetFileName(target));
                    return result;
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }

        static void ScanVerticalBounds(Bitmap bmp, out int topOpaque, out int botOpaque)
        {
            int w = bmp.Width, h = bmp.Height;
            topOpaque = -1; botOpaque = -1;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[w * 4];
                int exactLimit = Math.Min(h, 4096);
                for (int y = 0; y < exactLimit; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int i = 3; i < row.Length; i += 4)
                        if (row[i] > 4) { topOpaque = y; break; }
                    if (topOpaque >= 0) break;
                }
                int step = Math.Max(1, h / 500);
                if (topOpaque < 0)
                {
                    for (int y = exactLimit; y < h; y += step)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (int i = 3; i < row.Length; i += 4)
                            if (row[i] > 4) { topOpaque = y; break; }
                        if (topOpaque >= 0) break;
                    }
                    if (topOpaque >= 0)
                    {
                        for (int y = Math.Max(exactLimit, topOpaque - step); y < topOpaque; y++)
                        {
                            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                            for (int i = 3; i < row.Length; i += 4)
                                if (row[i] > 4) { topOpaque = y; break; }
                            if (topOpaque >= 0 && topOpaque == y) break;
                        }
                    }
                }
                if (topOpaque < 0) return;

                for (int y = h - 1; y >= topOpaque; y -= step)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int i = 3; i < row.Length; i += 4)
                        if (row[i] > 4) { botOpaque = y; break; }
                    if (botOpaque >= 0) break;
                }
                if (botOpaque < topOpaque) botOpaque = topOpaque;
                for (int y = Math.Min(h - 1, botOpaque + step); y > botOpaque; y--)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int i = 3; i < row.Length; i += 4)
                        if (row[i] > 4) { botOpaque = y; break; }
                    if (botOpaque == y) break;
                }
            }
            finally { bmp.UnlockBits(data); }
        }

        // Re-shift an already ultra-tall Percy LN body without losing baked tail cap / color fade.
        static byte[] ReshiftOsuPercyPng(byte[] rawBodyBytes, int topOpaque, int botOpaque, double targetCut720, double laneW720)
        {
            using (var ms = new MemoryStream(rawBodyBytes))
            using (var raw = new Bitmap(ms))
            using (var src = OsuSkin.CloneArgb(raw))
            {
                int srcW = src.Width, srcH = src.Height;
                int outW = srcW <= 256 ? srcW : 128;
                double scale = outW / (double)Math.Max(1, srcW);
                double pxPer720 = outW / Math.Max(1.0, laneW720);
                int newTopGap = targetCut720 > 0.5 ? (int)Clamp(Math.Round(targetCut720 * pxPer720), 1, 2500) : 0;
                int outH = Math.Min(16000, Math.Max(10000, newTopGap + 8000));

                int opaqueH = Math.Max(1, botOpaque - topOpaque + 1);
                using (var dst = new Bitmap(outW, outH, PixelFormat.Format32bppArgb))
                {
                    if (outW == srcW)
                    {
                        // Fast 1:1 row copy preserving every exact pixel of baked cap & fade
                        var sData = src.LockBits(new Rectangle(0, 0, srcW, srcH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        var dData = dst.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            byte[] zeroRow = new byte[outW * 4];
                            for (int y = 0; y < newTopGap && y < outH; y++)
                                Marshal.Copy(zeroRow, 0, IntPtr.Add(dData.Scan0, y * dData.Stride), zeroRow.Length);

                            byte[] row = new byte[outW * 4];
                            int copyH = Math.Min(opaqueH, outH - newTopGap);
                            for (int dy = 0; dy < copyH; dy++)
                            {
                                Marshal.Copy(IntPtr.Add(sData.Scan0, (topOpaque + dy) * sData.Stride), row, 0, row.Length);
                                Marshal.Copy(row, 0, IntPtr.Add(dData.Scan0, (newTopGap + dy) * dData.Stride), row.Length);
                            }
                            // If source opaque region was shorter than outH - newTopGap, extend bottom strip seamlessly
                            if (newTopGap + copyH < outH)
                            {
                                int extRow = Math.Max(topOpaque, botOpaque - 4);
                                Marshal.Copy(IntPtr.Add(sData.Scan0, extRow * sData.Stride), row, 0, row.Length);
                                for (int y = newTopGap + copyH; y < outH; y++)
                                    Marshal.Copy(row, 0, IntPtr.Add(dData.Scan0, y * dData.Stride), row.Length);
                            }
                        }
                        finally { src.UnlockBits(sData); dst.UnlockBits(dData); }
                    }
                    else
                    {
                        int scaledH = Math.Max(1, (int)Math.Round(opaqueH * scale));
                        int drawH = Math.Min(scaledH, outH - newTopGap);
                        int srcCropH = Math.Min(opaqueH, (int)Math.Ceiling(drawH / scale));
                        using (var g = Graphics.FromImage(dst))
                        {
                            g.Clear(Color.Transparent);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, new Rectangle(0, newTopGap, outW, drawH),
                                new Rectangle(0, topOpaque, srcW, srcCropH), GraphicsUnit.Pixel);
                            if (newTopGap + drawH < outH)
                            {
                                int tailBand = Math.Min(8, srcCropH);
                                g.DrawImage(src, new Rectangle(0, newTopGap + drawH, outW, outH - (newTopGap + drawH)),
                                    new Rectangle(0, Math.Max(topOpaque, topOpaque + srcCropH - tailBand), srcW, tailBand), GraphicsUnit.Pixel);
                            }
                        }
                    }
                    return Images.Encode(dst);
                }
            }
        }

        static string PatchOsuSkinIni(string iniText, string newName, string author, Dictionary<int, Dictionary<string, string>> sectionUpdates)
        {
            if (string.IsNullOrWhiteSpace(iniText))
            {
                var sb = new StringBuilder();
                sb.AppendLine("[General]");
                sb.AppendLine("Name: " + newName);
                sb.AppendLine("Author: " + (string.IsNullOrWhiteSpace(author) ? "Unknown" : author));
                sb.AppendLine("Version: 2.7");
                sb.AppendLine();
                foreach (var kv in sectionUpdates.OrderBy(x => x.Key))
                {
                    sb.AppendLine("[Mania]");
                    sb.AppendLine("Keys: " + kv.Key);
                    foreach (var p in kv.Value) sb.AppendLine(p.Key + ": " + p.Value);
                    sb.AppendLine();
                }
                return sb.ToString();
            }

            string nl = iniText.Contains("\r\n") ? "\r\n" : "\n";
            var lines = Regex.Split(iniText, @"\r\n?|\n").ToList();
            var output = new List<string>(lines.Count + 64);
            var touchedKeys = new HashSet<int>();
            bool hasGeneralName = false;
            int generalHeaderIdx = -1;

            int i = 0;
            while (i < lines.Count)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    string secName = trimmed.Substring(1, trimmed.Length - 2).Trim();
                    int blockStart = i;
                    int blockEnd = i + 1;
                    while (blockEnd < lines.Count)
                    {
                        string nt = lines[blockEnd].Trim();
                        if (nt.StartsWith("[") && nt.EndsWith("]")) break;
                        blockEnd++;
                    }

                    if (secName.Equals("General", StringComparison.OrdinalIgnoreCase))
                    {
                        generalHeaderIdx = output.Count;
                        output.Add(lines[blockStart]);
                        for (int j = blockStart + 1; j < blockEnd; j++)
                        {
                            string l = lines[j];
                            if (Regex.IsMatch(l, @"^\s*Name\s*:", RegexOptions.IgnoreCase))
                            {
                                output.Add("Name: " + newName);
                                hasGeneralName = true;
                            }
                            else output.Add(l);
                        }
                        if (!hasGeneralName) { output.Insert(generalHeaderIdx + 1, "Name: " + newName); hasGeneralName = true; }
                    }
                    else if (secName.Equals("Mania", StringComparison.OrdinalIgnoreCase))
                    {
                        int keys = -1;
                        for (int j = blockStart + 1; j < blockEnd; j++)
                        {
                            var km = Regex.Match(lines[j], @"^\s*Keys\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                            if (km.Success && int.TryParse(km.Groups[1].Value, out int kv)) { keys = kv; break; }
                        }
                        if (keys > 0 && sectionUpdates.TryGetValue(keys, out var patch))
                        {
                            touchedKeys.Add(keys);
                            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            output.Add(lines[blockStart]);
                            for (int j = blockStart + 1; j < blockEnd; j++)
                            {
                                string l = lines[j];
                                var kvMatch = Regex.Match(l, @"^\s*([A-Za-z0-9_]+)\s*:");
                                if (kvMatch.Success)
                                {
                                    string key = kvMatch.Groups[1].Value;
                                    // Drop per-column NoteBodyStyle{i} when overriding NoteBodyStyle: 1
                                    if (patch.ContainsKey("NoteBodyStyle") && Regex.IsMatch(key, @"^NoteBodyStyle\d+$", RegexOptions.IgnoreCase))
                                        continue;
                                    if (patch.TryGetValue(key, out string newVal))
                                    {
                                        if (emitted.Add(key)) output.Add(key + ": " + newVal);
                                        continue;
                                    }
                                }
                                output.Add(l);
                            }
                            // Insert any missing keys before trailing blank lines of this section
                            int insertPos = output.Count;
                            while (insertPos > 0 && string.IsNullOrWhiteSpace(output[insertPos - 1])) insertPos--;
                            var missing = patch.Where(kv => !emitted.Contains(kv.Key)).Select(kv => kv.Key + ": " + kv.Value).ToList();
                            output.InsertRange(insertPos, missing);
                        }
                        else
                        {
                            for (int j = blockStart; j < blockEnd; j++) output.Add(lines[j]);
                        }
                    }
                    else
                    {
                        for (int j = blockStart; j < blockEnd; j++) output.Add(lines[j]);
                    }
                    i = blockEnd;
                }
                else
                {
                    output.Add(lines[i]);
                    i++;
                }
            }

            if (!hasGeneralName)
            {
                output.Insert(0, "[General]");
                output.Insert(1, "Name: " + newName);
                output.Insert(2, "");
            }
            foreach (var kv in sectionUpdates.OrderBy(x => x.Key))
            {
                if (touchedKeys.Contains(kv.Key)) continue;
                output.Add("");
                output.Add("[Mania]");
                output.Add("Keys: " + kv.Key);
                foreach (var p in kv.Value) output.Add(p.Key + ": " + p.Value);
            }
            return string.Join(nl, output);
        }

        // =========================================================================
        // 2. Malody V -> Malody V (.msp)
        // =========================================================================
        static Conversion.Result AdjustMalodyV(string input, string output, Action<string> log, double? requestedCut, OsuSimOptions osuSim, double aspect, int? hands, TopCover cover, TrackLayout tracks)
        {
            string sourcePath = ResolveSourcePath(input);
            string outDir = Path.GetFullPath(output);
            Directory.CreateDirectory(outDir);
            string fallbackName = Directory.Exists(sourcePath)
                ? Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(sourcePath);

            var result = new Conversion.Result();
            using (var archive = new Archive(sourcePath, null, utf8Names: true))
            {
                var entries = archive.VEntries();
                if (entries.Length == 0) throw new InvalidDataException("缺少 Malody V 的 info.asm 文件。");
                var groups = archive.VFilesByRoot(entries);
                foreach (string entry in entries)
                {
                    string label = Program.InputName(sourcePath) + (entries.Length>1 ? " / " + entry : "");
                    try
                    {
                        AdjustVEntry(archive, entry, groups[Archive.Dir(entry)], label, fallbackName,
                            outDir, log, requestedCut, osuSim, aspect, result, hands, cover,tracks);
                    }
                    catch (Exception ex) when (entries.Length>1 && !(ex is OutOfMemoryException))
                    {
                        result.Failed++;
                        log("  失败  "+label+"　"+ex.Message);
                    }
                }
            }
            return result;
        }

        static void AdjustVEntry(Archive archive, string asmPath, List<string> files, string entryLabel,
            string fallbackName, string outDir, Action<string> log, double? requestedCut,
            OsuSimOptions osuSim, double aspect, Conversion.Result result, int? hands, TopCover cover, TrackLayout tracks)
        {
            bool osuSimOn = osuSim != null && osuSim.HasAnyOutput;
            string rootDir = Archive.Dir(asmPath);
            string rootPrefix = rootDir.Length == 0 ? "" : rootDir + "/";
            byte[] asmBytes = archive.Read(asmPath, 16 << 20);
            var skin = new VMsg(asmBytes);
            var meta = skin.M(1);
            int keys = archive.VKeyCount(asmPath,meta);
            string oldTitle = meta.S(1);
            if (string.IsNullOrWhiteSpace(oldTitle)) oldTitle = fallbackName;
            string creator = meta.S(3);
            if (string.IsNullOrWhiteSpace(creator)) creator = "KeyBridge";

            string existingScriptRel = meta.S(23);
            string existingScriptArchive = !string.IsNullOrEmpty(existingScriptRel)
                ? Archive.Resolve(rootDir, existingScriptRel) : null;
            string existingLua = "";
            if (existingScriptArchive != null)
            {
                if (!archive.HasOwn(existingScriptArchive))
                    log("     · "+entryLabel+" 缺少原脚本 "+existingScriptRel+"，仅写入本次调整。");
                else if (!files.Contains(existingScriptArchive, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("脚本属于其他皮肤入口："+existingScriptRel);
                else existingLua = archive.Text(existingScriptArchive);
            }

            bool priorHands=SmallHands.ReadViewport(existingLua,out int oldPct,out double oldAspect);
            double viewAspect=priorHands && !hands.HasValue ? oldAspect : aspect;
            if(priorHands)
            {
                hands=hands??oldPct;
                existingLua=SmallHands.Remove(existingLua);
            }
            double detectedCut = 0;
            var cutMatch = Regex.Match(existingLua, @"(?m)^([ \t]*local[ \t]+lnCutPx[ \t]*=[ \t]*)([0-9]+(?:\.[0-9]+)?)([ \t]*)\r?$");
            if (cutMatch.Success && double.TryParse(cutMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sc))
                detectedCut = Clamp(sc, 0, 300);

            bool hasSim = existingLua.Contains(OsuSim.LuaMarkerBegin);
            if (hasSim && !existingLua.Contains(OsuSim.LuaMarkerEnd))
                throw new InvalidDataException("原脚本的 OsuSim 区块不完整，已停止以保护原内容。");
            var priorSim = new OsuSimOptions();
            if (hasSim && OsuSim.TryReadFromVAsm(skin, priorSim, out double savedCut) && savedCut >= 0)
                detectedCut = savedCut;
            double targetCut = requestedCut ?? detectedCut;
            bool simFull = osuSimOn ? osuSim.Enabled : hasSim && priorSim.Enabled;
            bool barOnly = !simFull && (osuSimOn ? osuSim.ShowHitBar : hasSim && priorSim.ShowHitBar);
            string newTitle = !requestedCut.HasValue && !osuSimOn ? oldTitle :
                ApplyLnSuffix(hands.HasValue ? SmallHands.Title(oldTitle,100) : oldTitle,targetCut,simFull,barOnly);
            newTitle=SmallHands.Title(newTitle,hands);
            if(cover!=null) newTitle=cover.Tag(newTitle);
            bool isLegacyBridgeWithoutLnCut = existingLua.Contains("local legacyBodies =") && !cutMatch.Success;
            if (isLegacyBridgeWithoutLnCut && (requestedCut.HasValue || osuSimOn))
                throw new InvalidDataException("检测到旧版（v1.5.x 及以前）转换生成的 Malody V 皮肤，不含 lnCutPx 参数；请使用原 4.x / osu! 皮肤重新转换。");

            string finalScriptRel = !string.IsNullOrEmpty(existingScriptRel) ? existingScriptRel : Skin.ScriptName;
            string baseLua = osuSimOn ? StripBlock(existingLua, OsuSim.LuaMarkerBegin, OsuSim.LuaMarkerEnd) : existingLua;
            var limits = baseLua.Contains("local function minimumSpan(path,t)") ? new ShortHolds() :
                ShortHolds.FromPackage(archive,rootDir,skin,keys,baseLua);
            bool hasBehavior = baseLua.Contains(BridgeRendererUpgrade.BehaviorMarker);
            if (cutMatch.Success || hasBehavior)
            {
                string updated = BridgeRendererUpgrade.UpgradeNoteTiming(baseLua,keys,limits);
                if (updated != baseLua) log("     · 已更新长条滚动和提前松手的显示逻辑，保留原素材和判定。");
                baseLua = updated;
            }
            if (osuSimOn)
            {
                baseLua = UpdateBridgeCleanup(baseLua, keys);
                string upgraded = BridgeRendererUpgrade.Upgrade(baseLua,keys,limits);
                if (upgraded != baseLua) log("     · 已更新旧版转换器的直轨绘制脚本，保留原轨道参数和素材。");
                baseLua = upgraded;
            }
            string finalLua;
            bool enableScript = targetCut > 0.5 || osuSimOn || !string.IsNullOrEmpty(existingScriptRel);

            if((hands.HasValue || cover!=null || tracks!=null) && !requestedCut.HasValue && !osuSimOn) finalLua=baseLua;
            else if (cutMatch.Success)
            {
                finalLua = Regex.Replace(baseLua,
                    @"(?m)^([ \t]*local[ \t]+lnCutPx[ \t]*=[ \t]*)[0-9]+(?:\.[0-9]+)?([ \t]*\r?)$",
                    "${1}" + targetCut.ToString("0.##", CultureInfo.InvariantCulture) + "${2}");
            }
            else if (targetCut > 0.5 || osuSimOn)
            {
                // Keep the shared scene lifecycle and in-game LN cut variable.
                string cleanOrig = StripBlock(baseLua, StandaloneMarkerBegin, StandaloneMarkerEnd).TrimEnd();
                string block = BuildStandaloneVLua(targetCut, keys, limits, !hasBehavior);
                finalLua = cleanOrig.Length > 0 ? (cleanOrig + "\n\n" + block) : block;
            }
            else
            {
                finalLua = StripBlock(baseLua, StandaloneMarkerBegin, StandaloneMarkerEnd);
            }

            List<Module> extraMods = null;
            Dictionary<string, byte[]> extraAssets = null;
            if (osuSimOn)
            {
                var savedGrades = hasSim && !osuSim.HasExplicitJudgeOverride
                    ? OsuSim.SavedGrades(archive,rootDir,skin) : null;
                var grades = OsuSim.ResolveGrades(osuSim,savedGrades,keys,JudgeMode.AutoDerive,log);
                asmBytes = PrepareJudges(asmBytes,hasSim,grades,Mui.Height*aspect);
                skin = new VMsg(asmBytes);
                var panels = skin.All(3).Where(m => m.I(1) == (int)Usage.Judge).ToList();
                var names = panels.Select(m => m.M(3).S(3)).ToList();
                double cx=50,cy=45;
                if (panels.Count==1) OsuSim.JudgeCenter(panels[0],aspect,out cx,out cy);
                extraAssets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                var fitted=osuSim.AutoLayout?HudLayout.FromV(skin,viewAspect).Fit(osuSim,tracks??SavedTrack(baseLua)):osuSim;
                extraMods = OsuSim.BuildModules(fitted,targetCut,grades,extraAssets,Mui.Height*viewAspect,
                    cx,cy);
                bool needsFallback = panels.Count == 0 && !skin.Ints(2).Contains(8) && osuSim.Enabled;
                if (needsFallback)
                {
                    extraMods.Add(OsuSim.FallbackJudge(grades,Mui.Height*aspect));
                    names.Add("kb_native_judge");
                }
                int simStart = existingLua.IndexOf(OsuSim.LuaMarkerBegin,StringComparison.Ordinal);
                bool priorFallback = simStart >= 0 && names.Contains("kb_native_judge") &&
                    existingLua.IndexOf("name='kb_native_judge'",simStart,StringComparison.Ordinal) >= 0;
                string simBlock = OsuSim.BuildLuaBlock(names,extraMods,needsFallback || priorFallback);
                // Insert OsuSim BEFORE SceneCleanup (or StandaloneBlock which ends with SceneCleanup)
                // so SceneCleanup always wraps OsuSim's OnFinish and unsubscribes Camera.onPreCull on exit!
                const string cleanupAnchor = "-- Ordinary Key skips the skin OnFinish binding.";
                int anchorIdx = finalLua.IndexOf(StandaloneMarkerBegin, StringComparison.Ordinal);
                if (anchorIdx < 0) anchorIdx = finalLua.IndexOf(cleanupAnchor, StringComparison.Ordinal);
                if (anchorIdx >= 0)
                {
                    string before = finalLua.Substring(0, anchorIdx).TrimEnd();
                    string after = finalLua.Substring(anchorIdx);
                    finalLua = before.Length > 0 ? (before + "\n\n" + simBlock + "\n" + after) : (simBlock + "\n" + after);
                }
                else
                {
                    finalLua = finalLua.TrimEnd().Length > 0 ? (finalLua.TrimEnd() + "\n\n" + simBlock) : simBlock;
                }
            }

            if(hands<100) enableScript=true;
            if(priorHands && hands==100 && string.IsNullOrWhiteSpace(finalLua)) enableScript=false;
            if(tracks!=null)
            {
                enableScript=true;
                newTitle=Regex.Replace(newTitle,@"\s*\[轨心 [0-9.]+% · 轨宽 [0-9.]+%\]","")+" ["+tracks.Label+"]";
                asmBytes=PlaceTracks(asmBytes,ref finalLua,tracks,viewAspect,keys);
            }
            int existingFeature = meta.I(25, 1);
            if(priorHands && !enableScript) existingFeature &= ~2;
            int newFeature = enableScript ? (existingFeature | 2) : existingFeature;
            if (osuSimOn) newFeature |= 6;
            byte[] patchedAsm = PatchInfoAsm(asmBytes, newTitle, enableScript ? finalScriptRel : null, newFeature, extraMods, creator, hasSim && !osuSimOn ? (double?)targetCut : null);

            // Self-verify patched protobuf
            if(cover!=null) patchedAsm=WithCover(patchedAsm,cover);
            var verifyMsg = new VMsg(patchedAsm);
            // Include the newly inserted six-grade sprites and mobile error bar
            // in the design-width table, even for an originally scriptless MSP.
            if(hands<100) finalLua=SmallHands.Install(finalLua,verifyMsg,hands.Value,viewAspect,keys);
            if (verifyMsg.M(1).S(1) != newTitle)
                throw new InvalidDataException("修补 info.asm 标题校验失败。");

            var overrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            overrides["info.asm"] = patchedAsm;
            if(cover!=null && cover.Opacity>0) overrides[TopCover.File]=cover.Texture();
            if (enableScript) overrides[Archive.Resolve("",finalScriptRel)] = Utf8.GetBytes(finalLua);
            if (extraAssets != null)
                foreach (var kv in extraAssets) overrides[kv.Key] = kv.Value;

            string jsonArchive = Archive.Resolve(rootDir, "info.json");
            if (archive.HasOwn(jsonArchive))
            {
                try
                {
                    var ser = new JavaScriptSerializer();
                    var dict = ser.Deserialize<Dictionary<string, object>>(archive.Text(jsonArchive)) ?? new Dictionary<string, object>();
                    dict["title"] = newTitle;
                    dict["feature"] = newFeature;
                    overrides["info.json"] = Utf8.GetBytes(ser.Serialize(dict));
                }
                catch { }
            }

            string stem = CleanFileName(newTitle, CleanFileName(fallbackName, "MalodyVSkin") + " (LN-" + Num(targetCut) + "px)");
            string tmp = Path.Combine(outDir, ".keyskin-lncut-v-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var retained = osuSimOn && hasSim ? Encoding.ASCII.GetString(patchedAsm) : null;
                    foreach (string rawName in files)
                    {
                        string rel = rawName.Substring(rootPrefix.Length);
                        if (rel.Length == 0 || !written.Add(rel)) continue;
                        if(cover?.Opacity==0 && rel==TopCover.File) continue;
                        if(priorHands && !enableScript && rel.Equals(existingScriptRel,StringComparison.OrdinalIgnoreCase)) continue;
                        if (retained!=null && !overrides.ContainsKey(rel) &&
                            Regex.IsMatch(rel,@"^kb_osu_j[1-6]-[0-9]+\.png$",RegexOptions.IgnoreCase) &&
                            retained.IndexOf(rel,StringComparison.OrdinalIgnoreCase)<0 &&
                            finalLua.IndexOf(rel,StringComparison.OrdinalIgnoreCase)<0) continue;
                        if (overrides.TryGetValue(rel, out var rep))
                            Conversion.Write(zip, rel, rep, rel.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                        else
                        {
                            using (var dst = zip.CreateEntry(rel, CompressionLevel.NoCompression).Open())
                                archive.CopyTo(rawName, dst);
                        }
                    }
                    foreach (var kv in overrides)
                    {
                        if (!written.Add(kv.Key)) continue;
                        Conversion.Write(zip, kv.Key, kv.Value, kv.Key.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || kv.Key.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                    }
                }

                string target = Conversion.Commit(tmp, outDir, stem, ".msp");
                result.Files.Add(target);
                log(entryLabel + "   ·   Malody V 同版本调整" + (keys > 0 ? "   ·   " + keys + "K" : ""));
                if (!requestedCut.HasValue)
                    log("     · 沿用面尾缩短 " + Num(targetCut) + " px。");
                else if (detectedCut > 0.5)
                    log("     · 检测到原皮肤已设投机取巧（" + Num(detectedCut) + " px），已按绝对值更新为 " + Num(targetCut) + " px（未叠加）。");
                else if (targetCut > 0.5)
                    log("     · 已设置面尾缩短 " + Num(targetCut) + " px，仅改变长条显示。");
                else
                    log("     · 面尾缩短已设为 0 px（无缩短）。");
                if (osuSimOn)
                    log("     · 已注入 Malody V 实时 osu! 模拟（" + osuSim.SummaryText() + "，自动识别 Turbo 尾判并已写入游戏内皮肤变量）。");
                log("  已生成  " + Path.GetFileName(target));
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        // Update only exact KeyBridge cleanup code, never an author's GC calls.
        static string UpdateBridgeCleanup(string script, int keys)
        {
            const string marker = "-- Ordinary Key skips the skin OnFinish binding.";
            int start = script.LastIndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return script;
            string tail = script.Substring(start);
            string nl = tail.Contains("\r\n") ? "\r\n" : "\n";
            string prefix = "                gcTick=gcTick+1" + nl + "                ";
            string[] old = {
                prefix + "if gcTick>=8 then gcTick=0; collectgarbage('step',16) end",
                prefix + "if gcTick>=16 then gcTick=0; collectgarbage('step',8) end",
                "                collectgarbage('step',12)"
            };
            string updated = "                " + Skin.CleanupStep(keys);
            foreach (string body in old)
            {
                int i = tail.IndexOf(nl + body + nl, StringComparison.Ordinal);
                if (i < 0 || body == updated) continue;
                i += nl.Length;
                return script.Substring(0,start+i) + updated + tail.Substring(i+body.Length);
            }
            return script;
        }

        static string BuildStandaloneVLua(double cutPx, int keys, ShortHolds limits, bool addBehavior)
        {
            var sb = new StringBuilder();
            sb.AppendLine(StandaloneMarkerBegin);
            sb.AppendLine("do");
            sb.AppendLine(ReadEmbeddedLua("UnityListeners.lua"));
            sb.AppendLine(limits.Apply(ReadEmbeddedLua("LnCutStandalone.lua"))
                .Replace("LN_CUT_PX", cutPx.ToString("0.##", CultureInfo.InvariantCulture)));
            if(addBehavior) sb.AppendLine(BridgeRendererUpgrade.NativeHoldBehavior(keys));
            sb.AppendLine(Skin.SceneCleanup(keys));
            sb.AppendLine("end");
            sb.AppendLine(StandaloneMarkerEnd);
            return sb.ToString();
        }

        static string StripBlock(string text, string beginMarker, string endMarker)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int start = text.IndexOf(beginMarker, StringComparison.Ordinal);
            if (start < 0) return text;
            int end = text.IndexOf(endMarker, start, StringComparison.Ordinal);
            if (end < 0) throw new InvalidDataException("脚本区块缺少结束标识 " + endMarker);
            int after = end + endMarker.Length;
            while (after < text.Length && (text[after] == '\r' || text[after] == '\n')) after++;
            return text.Substring(0, start) + text.Substring(after);
        }

        // Preserve user modules, IDs and unknown fields while giving every
        // judge an unambiguous Module:Find target. Refresh only our fallback.
        static byte[] PrepareJudges(byte[] input,bool hasSim,OsuAnim[] grades,double width)
        {
            var modules=new VMsg(input).All(3).ToArray();
            var used=new HashSet<string>(modules.Select(m=>m.M(3).S(3)),StringComparer.OrdinalIgnoreCase);
            var taken=new HashSet<string>(modules.Where(m=>m.I(1)!=(int)Usage.Judge)
                .Select(m=>m.M(3).S(3)),StringComparer.OrdinalIgnoreCase);
            int serial=0,index=0;
            using (var output=new MemoryStream())
            {
                foreach (var field in ReadProtoRawFields(input,0,input.Length))
                {
                    var mod=field.Id==3 && field.Wire==2 ? modules[index++] : null;
                    if (mod==null || mod.I(1)!=(int)Usage.Judge)
                    { output.Write(input,field.RawStart,field.RawLength); continue; }
                    string name=mod.M(3).S(3);
                    bool fallback=hasSim && name=="kb_native_judge" &&
                        mod.M(9).All(1).Select(g=>g.S(1)).SequenceEqual(
                            new[]{"kb_osu_j1.png","kb_osu_j3.png","kb_osu_j4.png","kb_osu_j6.png"});
                    bool rename=string.IsNullOrWhiteSpace(name) || OsuSim.ReservedName(name) || !taken.Add(name);
                    if (!rename && !fallback)
                    { output.Write(input,field.RawStart,field.RawLength); continue; }
                    var bytes=new byte[field.PayloadLength];
                    Buffer.BlockCopy(input,field.PayloadOffset,bytes,0,bytes.Length);
                    if (rename)
                    {
                        do { name="kb_orig_judge_"+(++serial).ToString(CultureInfo.InvariantCulture); }
                        while (!used.Add(name));
                        bytes=ReplaceBlob(bytes,3,meta=>ReplaceBlob(meta,3,_=>Utf8.GetBytes(name)));
                    }
                    if (fallback)
                        bytes=ReplaceBlob(bytes,9,_=>OsuSim.FallbackJudge(grades,width).Content.ToArray());
                    WriteBlob(output,3,bytes);
                }
                return output.ToArray();
            }
        }

        // Non-destructively patch Meta (field 1) and optionally replace/append KeyBridge OsuSim modules (field 3).
        static byte[] PatchInfoAsm(byte[] asmBytes, string newTitle, string scriptName, int newFeature, List<Module> extraModules = null, string creator = "KeyBridge", double? keepSimCut = null)
        {
            var topFields = ReadProtoRawFields(asmBytes, 0, asmBytes.Length);
            bool stripManaged = extraModules != null;
            using (var ms = new MemoryStream())
            {
                bool patchedMeta = false;
                int existingModules = 0;
                foreach (var f in topFields)
                {
                    if (f.Id == 1 && f.Wire == 2 && !patchedMeta)
                    {
                        patchedMeta = true;
                        byte[] newMeta = PatchMetaMessage(asmBytes, f.PayloadOffset, f.PayloadLength, newTitle, scriptName, newFeature);
                        WriteVarint(ms, (1UL << 3) | 2UL);
                        WriteVarint(ms, (ulong)newMeta.Length);
                        ms.Write(newMeta, 0, newMeta.Length);
                    }
                    else if (f.Id == 3 && f.Wire == 2)
                    {
                        var name = (stripManaged || keepSimCut.HasValue)
                            ? OsuSim.ManagedName(asmBytes, f.PayloadOffset, f.PayloadLength) : null;
                        if (stripManaged && name != null) continue;
                        existingModules++;
                        // An LN-only pass must keep the original HUD and its custom assets.
                        // Change just the string value in ScriptVar, preserving IDs, layout and unknown fields.
                        if (keepSimCut.HasValue && name == OsuSim.VarLnCut)
                        {
                            var bytes = new byte[f.PayloadLength];
                            Buffer.BlockCopy(asmBytes, f.PayloadOffset, bytes, 0, bytes.Length);
                            var val = Utf8.GetBytes(keepSimCut.Value.ToString("0.##", CultureInfo.InvariantCulture));
                            WriteBlob(ms, 3, ReplaceBlob(bytes, 12, v => ReplaceBlob(v, 2, _ => val)));
                            continue;
                        }
                        ms.Write(asmBytes, f.RawStart, f.RawLength);
                    }
                    else
                    {
                        ms.Write(asmBytes, f.RawStart, f.RawLength);
                    }
                }
                if (!patchedMeta) throw new InvalidDataException("info.asm 缺少 SkinMeta (field 1)。");
                if (extraModules != null && extraModules.Count > 0)
                {
                    var skin = new VMsg(asmBytes);
                    if (!skin.Ints(2).Contains(8) && (extraModules.Any(m => m.Usage == Usage.Judge) ||
                        skin.All(3).Any(m => m.I(1) == (int)Usage.Judge)))
                        WriteBlob(ms, 2, new byte[]{ 8 });
                    int order = existingModules + 50;
                    int idBase = 1765000000;
                    for (int i = 0; i < extraModules.Count; i++)
                    {
                        byte[] payload = extraModules[i].Write(order + i, idBase + i, creator).ToArray();
                        WriteVarint(ms, (3UL << 3) | 2UL);
                        WriteVarint(ms, (ulong)payload.Length);
                        ms.Write(payload, 0, payload.Length);
                    }
                }
                return ms.ToArray();
            }
        }

        static void WriteBlob(Stream stream, int id, byte[] data)
        {
            WriteVarint(stream, ((ulong)id << 3) | 2UL);
            WriteVarint(stream, (ulong)data.Length);
            stream.Write(data, 0, data.Length);
        }

        static byte[] ReplaceBlob(byte[] data, int id, Func<byte[],byte[]> transform)
        {
            using (var output = new MemoryStream())
            {
                bool seen = false;
                foreach (var f in ReadProtoRawFields(data, 0, data.Length))
                {
                    if (f.Id != id || f.Wire != 2) { output.Write(data, f.RawStart, f.RawLength); continue; }
                    var content = new byte[f.PayloadLength];
                    Buffer.BlockCopy(data, f.PayloadOffset, content, 0, f.PayloadLength);
                    WriteBlob(output, id, transform(content));
                    seen = true;
                }
                if (!seen) WriteBlob(output, id, transform(new byte[0]));
                return output.ToArray();
            }
        }

        static byte[] PatchMetaMessage(byte[] buf, int offset, int length, string newTitle, string scriptName, int newFeature)
        {
            var fields = ReadProtoRawFields(buf, offset, length);
            using (var ms = new MemoryStream())
            {
                foreach (var f in fields)
                {
                    if (f.Id == 1 || f.Id == 23 || f.Id == 25) continue;
                    ms.Write(buf, f.RawStart, f.RawLength);
                }
                WriteStringField(ms, 1, newTitle);
                if (!string.IsNullOrEmpty(scriptName)) WriteStringField(ms, 23, scriptName);
                if (newFeature != 0)
                {
                    WriteVarint(ms, (25UL << 3) | 0UL);
                    WriteVarint(ms, unchecked((ulong)(long)newFeature));
                }
                return ms.ToArray();
            }
        }

        struct RawProtoField { public int Id, Wire, RawStart, RawLength, PayloadOffset, PayloadLength; }

        static List<RawProtoField> ReadProtoRawFields(byte[] buf, int start, int length)
        {
            var list = new List<RawProtoField>();
            int pos = start, end = start + length;
            while (pos < end)
            {
                int rawStart = pos;
                ulong tag = ReadVarint(buf, ref pos, end);
                int id = (int)(tag >> 3);
                int wire = (int)(tag & 7);
                int pOff = pos, pLen = 0;
                switch (wire)
                {
                    case 0: ReadVarint(buf, ref pos, end); pLen = pos - pOff; break;
                    case 1: pLen = 8; pos += 8; break;
                    case 2:
                        ulong sz = ReadVarint(buf, ref pos, end);
                        pOff = pos; pLen = (int)sz; pos += pLen; break;
                    case 5: pLen = 4; pos += 4; break;
                    default: throw new InvalidDataException("info.asm Protobuf 线型无效。");
                }
                if (pos > end) throw new InvalidDataException("info.asm Protobuf 数据越界。");
                list.Add(new RawProtoField { Id = id, Wire = wire, RawStart = rawStart, RawLength = pos - rawStart, PayloadOffset = pOff, PayloadLength = pLen });
            }
            return list;
        }

        static ulong ReadVarint(byte[] buf, ref int pos, int end)
        {
            ulong res = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (pos >= end) throw new InvalidDataException("info.asm Varint 截断。");
                byte b = buf[pos++];
                res |= (ulong)(b & 127) << shift;
                if (b < 128) return res;
            }
            throw new InvalidDataException("info.asm Varint 溢出。");
        }

        static void WriteVarint(Stream s, ulong v)
        {
            while (v >= 128) { s.WriteByte((byte)((v & 127) | 128)); v >>= 7; }
            s.WriteByte((byte)v);
        }

        static void WriteStringField(Stream s, int fieldId, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            byte[] b = Utf8.GetBytes(text);
            WriteVarint(s, ((ulong)fieldId << 3) | 2UL);
            WriteVarint(s, (ulong)b.Length);
            s.Write(b, 0, b.Length);
        }
    }
}
