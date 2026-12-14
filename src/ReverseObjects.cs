using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal sealed partial class ReverseSkin
    {
        HashSet<string> initHiddenNames, scriptWrittenTexts;
        int objSerial;

        // Statically detect text modules whose `.Text` is assigned by skin Lua
        // (excluding simple empty-text fallbacks like `if Title.Text == "" then Title.Text = ...`).
        HashSet<string> ScriptWrittenTextModules()
        {
            if (scriptWrittenTexts != null) return scriptWrittenTexts;
            scriptWrittenTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(Script) || IsBridge) return scriptWrittenTexts;
            string src = Script.Length > 131072 ? Script.Substring(0, 131072) : Script;
            foreach (Match m in Regex.Matches(src, @"Module\s*:\s*Find\s*\(\s*['""]([^'""\r\n]{1,128})['""]\s*\)\s*\.\s*Text\s*=(?!=)"))
                scriptWrittenTexts.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(src, @"\b([A-Za-z_]\w{0,63})\s*=\s*Module\s*:\s*Find\s*\(\s*['""]([^'""\r\n]{1,128})['""]\s*\)"))
            {
                string varName = m.Groups[1].Value, modName = m.Groups[2].Value;
                foreach (Match assign in Regex.Matches(src, @"\b" + Regex.Escape(varName) + @"\s*\.\s*Text\s*=(?!=)"))
                {
                    int ctxStart = Math.Max(0, assign.Index - 96);
                    string ctx = src.Substring(ctxStart, assign.Index - ctxStart);
                    if (Regex.IsMatch(ctx, @"\bif\s+" + Regex.Escape(varName) + @"\s*\.\s*Text\s*==\s*['""]['""]")) continue;
                    scriptWrittenTexts.Add(modName);
                    break;
                }
            }
            return scriptWrittenTexts;
        }

        // Statically detect modules whose alpha is explicitly zeroed inside Lua Init()
        // (e.g. `var = Module:Find("x") ... var.Alpha = 0`, or array table loops).
        // Never execute Lua; only inspect plain literal bindings inside Init().
        HashSet<string> InitHiddenModules()
        {
            if (initHiddenNames != null) return initHiddenNames;
            initHiddenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(Script) || IsBridge) return initHiddenNames;
            var initMatch = Regex.Match(Script, @"\bfunction\s+Init\s*\([^)]*\)");
            if (!initMatch.Success) return initHiddenNames;
            int start = initMatch.Index;
            var nextFn = Regex.Match(Script.Substring(start + initMatch.Length), @"(?m)^[ \t]*(?:local\s+)?function\s+\w+\s*\(");
            string initBody = nextFn.Success ? Script.Substring(start, initMatch.Length + nextFn.Index) : Script.Substring(start);
            if (initBody.Length > 65536) initBody = initBody.Substring(0, 65536);

            // 1. Direct variable bindings: `v = Module:Find("name")` + `v.Alpha = 0` or `v:SetAlpha(0)`
            foreach (Match m in Regex.Matches(initBody, @"\b([A-Za-z_]\w{0,63})\s*=\s*Module\s*:\s*Find\s*\(\s*['""]([^'""\r\n]{1,128})['""]\s*\)"))
            {
                string varName = m.Groups[1].Value, modName = m.Groups[2].Value;
                if (Regex.IsMatch(initBody, @"\b" + Regex.Escape(varName) + @"\s*(?:\.\s*Alpha\s*=\s*0(?:\.0*)?\b|:\s*SetAlpha\s*\(\s*0(?:\.0*)?\s*\))"))
                    initHiddenNames.Add(modName);
            }
            // 2. Table arrays: `arr = { Module:Find("a"), Module:Find("b"), ... }` + `arr[i].Alpha = 0`
            foreach (Match m in Regex.Matches(initBody, @"\b([A-Za-z_]\w{0,63})\s*=\s*\{([^}]{1,2048})\}"))
            {
                string arrName = m.Groups[1].Value, body = m.Groups[2].Value;
                if (!body.Contains("Module:Find")) continue;
                if (Regex.IsMatch(initBody, @"\b" + Regex.Escape(arrName) + @"\s*\[[^\]\r\n]{1,32}\]\s*(?:\.\s*Alpha\s*=\s*0(?:\.0*)?\b|:\s*SetAlpha\s*\(\s*0(?:\.0*)?\s*\))"))
                {
                    foreach (Match item in Regex.Matches(body, @"Module\s*:\s*Find\s*\(\s*['""]([^'""\r\n]{1,128})['""]\s*\)"))
                        initHiddenNames.Add(item.Groups[1].Value);
                }
            }
            return initHiddenNames;
        }

        static bool HasFadeIn(VMsg m) => m.All(20).Any(a => a.I(1) == 10 && a.N(5) > 0);

        bool IsVisibleStatic(VMsg m)
        {
            if (m.M(6).I(6) == 0 && !HasFadeIn(m)) return false;
            if (InitHiddenModules().Contains(Label(m)) && !HasFadeIn(m)) return false;
            return true;
        }

        static bool SamePlacement(double[] a, double[] b)
            => Math.Abs(a[0] - b[0]) <= 3 && Math.Abs(a[1] - b[1]) <= 3 &&
               Math.Abs(a[2] - b[2]) <= 4 && Math.Abs(a[3] - b[3]) <= 4;

        void WriteObjects()
        {
            SkipUnsupportedObjects();
            WriteBridgeInteractive();
            WriteHitObjects();
            WriteKeyAndPressObjects();
            WritePauseAndSkip();
            WriteStaticDecorations();
        }

        void SkipUnsupportedObjects()
        {
            bool warnedCover = false, warnedSound = false, warnedRes = false, warnedTrig = false, warnedJudgeTier = false;
            foreach (var m in Modules.Where(x => !Taken(x)).ToList())
            {
                int use = m.I(1), type = m.I(2);
                if (use == 98 || (type >= 4700 && type < 4800)) { Take(m); continue; }
                if (use == (int)Usage.Cover)
                {
                    Take(m);
                    if (!warnedCover) { Warn("旧版不支持 V 的轨道遮罩（Cover），已略去以免遮挡轨道。"); warnedCover = true; }
                    continue;
                }
                if (type == 5006)
                {
                    Take(m);
                    if (!warnedSound) { Warn("旧版不支持按连击或自定义事件触发音效，已跳过。"); warnedSound = true; }
                    continue;
                }
                if (type == 4800 || type == 4801 || type == 4900 || type == 4500 || type == 4600 || type <= 100)
                {
                    Take(m);
                    continue;
                }
                if (m.Has(7) && m.M(7).I(2) != 0)
                {
                    Take(m);
                    if (!warnedRes) { Warn("旧版 Key 不支持动态曲绘或玩家头像模块，已跳过。"); warnedRes = true; }
                    continue;
                }
                // Scene condition source 14 is V's Judge Level (A=0..E=4). Keep only default tier (C=2)
                // so conditional mascot/badge variants do not stack on top of each other.
                var judgeConds = m.All(4).Where(c => c.I(1) == 14).ToList();
                if (judgeConds.Count > 0 && !judgeConds.All(c => Compare(c, 2)))
                {
                    Take(m);
                    if (!warnedJudgeTier) { Warn("按判定严格度切换的装饰在旧版仅保留默认档位。"); warnedJudgeTier = true; }
                    continue;
                }
                int tr = Trigger(m), tv = TriggerValue(m);
                if (tr != 0)
                {
                    bool knownKey = tr == 7 && (tv == 1 || tv == 3);
                    bool knownHit = tr == 15 && (tv == 1 || tv == 2 || tv == 4);
                    if (!knownKey && !knownHit)
                    {
                        Take(m);
                        if (!warnedTrig) { Warn("旧版不支持部分 V 事件触发图层（如完曲、准确率或连击触发），已跳过。"); warnedTrig = true; }
                    }
                }
            }
        }

        // Recover KeyBridge's scripted key-cap swaps (KeySprites.lua) and 3-stage
        // hit effects (HitEffects.lua) when round-tripping a forward-converted pack.
        void WriteBridgeInteractive()
        {
            if (!IsBridge || string.IsNullOrEmpty(Script)) return;
            var byName = new Dictionary<string, VMsg>(StringComparer.Ordinal);
            foreach (var m in Modules.Where(x => !Taken(x)))
            {
                string label = Label(m);
                if (label.Length > 0 && !byName.ContainsKey(label)) byName[label] = m;
            }

            // KeySprites.lua: local sprites={[lane]={'key-N','pressed.png',sx,sy,dx,dy}, ...}
            string keyTable = NoteLiteral("sprites");
            if (keyTable.Length > 2 && Script.Contains("KeyBridge key sprites"))
            {
                for (int lane = 1; lane <= Keys; lane++)
                {
                    string row = NoteRow(keyTable, lane);
                    var items = NoteList(row).ToArray();
                    if (items.Length < 2) continue;
                    string modName = UnquoteLua(items[0]);
                    string pressedFile = NoteAlt(items[1]);
                    if (string.IsNullOrEmpty(modName) || !byName.TryGetValue(modName, out var idleMod) || Taken(idleMod)) continue;
                    var im = idleMod.M(7);
                    string idleFile = ImageFile(im);
                    if (string.IsNullOrEmpty(idleFile)) continue;
                    Take(idleMod);
                    var props = Layout(idleMod, im, lane);
                    props.Add("tex=" + idleFile);
                    if (!string.IsNullOrEmpty(pressedFile)) props.Add("tex2=" + pressedFile);
                    Node("key-" + lane, props.ToArray());
                }
            }

            // HitEffects.lua: local effects={[lane]={'hit-N frame','hit-N frame2','hit-N frame3',alpha}, ...}
            string hitTable = NoteLiteral("effects");
            if (hitTable.Length > 2 && Script.Contains("KeyBridge hit effects"))
            {
                for (int lane = 1; lane <= Keys; lane++)
                {
                    string row = NoteRow(hitTable, lane);
                    var items = NoteList(row).ToArray();
                    if (items.Length < 4) continue;
                    var mods = new VMsg[3];
                    for (int s = 0; s < 3; s++)
                    {
                        string name = UnquoteLua(items[s]);
                        if (!string.IsNullOrEmpty(name) && byName.TryGetValue(name, out var found) && !Taken(found))
                            mods[s] = found;
                    }
                    var primary = mods.FirstOrDefault(x => x != null);
                    if (primary == null) continue;
                    foreach (var x in mods) if (x != null) Take(x);
                    var props = Layout(primary, primary.M(7), lane);
                    if (int.TryParse(items[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int alpha) && alpha > 0 && alpha < 100)
                        HudSet(props, "opacity", alpha.ToString(CultureInfo.InvariantCulture));
                    else if (primary.M(6).I(6) == 0) HudSet(props, "opacity", "100");
                    double fps = mods.Where(x => x != null).Select(x => x.M(7).N(4)).FirstOrDefault(f => f > 0);
                    int interval = HudInterval(fps > 0 ? fps : 24);
                    bool anyFrame = false;
                    for (int s = 0; s < 3; s++)
                    {
                        if (mods[s] == null) continue;
                        string spec = Frames(mods[s].M(7));
                        if (string.IsNullOrEmpty(spec)) continue;
                        props.Add((s == 0 ? "frame=" : "frame" + (s + 1) + "=") + spec);
                        anyFrame = true;
                    }
                    if (!anyFrame) continue;
                    if (interval > 0) props.Add("interval=" + interval);
                    Node("hit-" + lane, props.ToArray());
                }
            }
        }

        static string UnquoteLua(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length < 2 || token[0] != '\'' || token[token.Length - 1] != '\'')
                return null;
            var bytes = new List<byte>();
            for (int i = 1; i < token.Length - 1; i++)
            {
                if (token[i] == '\\' && i + 3 < token.Length - 1 && byte.TryParse(token.Substring(i + 1, 3), out byte b))
                { bytes.Add(b); i += 3; }
                else bytes.Add((byte)token[i]);
            }
            return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
        }

        void WriteHitObjects()
        {
            var hits = Modules.Where(x => !Taken(x) && Trigger(x) == 15 && (x.I(2) == 5000 || x.I(2) == 5002) && x.Has(7)).ToList();
            if (hits.Count == 0) return;
            foreach (var m in hits) Take(m);

            bool warnedMulti = false, warnedRates = false;
            for (int lane = 1; lane <= Keys; lane++)
            {
                if (nodeNames.Contains("hit-" + lane)) continue;
                var stageMods = new VMsg[3]; // 0: Hit (1), 1: Hold (2), 2: Release (4)
                int[] values = { 1, 2, 4 };
                for (int s = 0; s < 3; s++)
                {
                    var matching = hits.Where(m => TriggerValue(m) == values[s] && MatchesLane(m, lane)).ToList();
                    if (matching.Count > 1 && !warnedMulti)
                    {
                        Warn("同轨存在多个打击特效图层，旧版每轨保留一组三段打击特效。");
                        warnedMulti = true;
                    }
                    stageMods[s] = matching.FirstOrDefault();
                }
                var primary = stageMods[0] ?? stageMods[1] ?? stageMods[2];
                if (primary == null) continue;
                var props = Layout(primary, primary.M(7), lane);
                int topZ = stageMods.Where(x => x != null).Max(ModuleZ);
                HudSet(props, "zindex", topZ.ToString(CultureInfo.InvariantCulture));
                if (primary.M(6).I(6) == 0) HudSet(props, "opacity", "100");

                bool anyFrames = stageMods.Any(m => m != null && m.I(2) == 5002 && m.M(7).I(3) > 0);
                var rates = stageMods.Where(m => m != null && m.I(2) == 5002 && m.M(7).N(4) > 0)
                    .Select(m => m.M(7).N(4)).Distinct().ToList();
                if (rates.Count > 1 && !warnedRates)
                {
                    Warn("旧版打击特效共用帧间隔，已采用首段动画的帧率。");
                    warnedRates = true;
                }
                bool wroteArt = false;
                for (int s = 0; s < 3; s++)
                {
                    var sm = stageMods[s];
                    if (sm == null) continue;
                    var im = sm.M(7);
                    string suffix = s == 0 ? "" : (s + 1).ToString(CultureInfo.InvariantCulture);
                    if (anyFrames)
                    {
                        string spec = sm.I(2) == 5002 && im.I(3) > 0 ? Frames(im) : FrameGroup(new[] { im });
                        if (string.IsNullOrEmpty(spec)) continue;
                        props.Add("frame" + suffix + "=" + spec);
                        wroteArt = true;
                    }
                    else
                    {
                        string file = ImageFile(im);
                        if (string.IsNullOrEmpty(file)) continue;
                        props.Add("tex" + suffix + "=" + file);
                        wroteArt = true;
                    }
                }
                if (!wroteArt) continue;
                if (anyFrames)
                {
                    int iv = HudInterval(rates.Count > 0 ? rates[0] : 24);
                    if (iv > 0) props.Add("interval=" + iv);
                }
                Node("hit-" + lane, props.ToArray());
            }
        }

        void WriteKeyAndPressObjects()
        {
            var releaseMods = Modules.Where(x => !Taken(x) && Trigger(x) == 7 && TriggerValue(x) == 3).ToList();
            bool warnedRelease = false;
            foreach (var m in releaseMods)
            {
                Take(m);
                if (m.M(6).I(6) > 0 && !warnedRelease)
                {
                    Warn("旧版不支持独立的松键图层，已跳过。");
                    warnedRelease = true;
                }
            }

            var downMods = Modules.Where(x => !Taken(x) && Trigger(x) == 7 && TriggerValue(x) == 1 &&
                (x.I(2) == 5000 || x.I(2) == 5002) && x.Has(7)).ToList();
            if (downMods.Count == 0) return;

            var staticCandidates = Modules.Where(x => !Taken(x) && Trigger(x) == 0 && x.I(1) == 99 &&
                x.I(2) == 5000 && x.Has(7) && IsVisibleStatic(x)).ToList();

            bool warnedExtraDown = false;
            var consumedDown = new HashSet<VMsg>();
            for (int lane = 1; lane <= Keys; lane++)
            {
                var laneDowns = downMods.Where(m => MatchesLane(m, lane)).ToList();
                if (laneDowns.Count == 0) continue;

                // 1. Pair an idle static image + a static (or 1-frame) pressed image at the same
                // layer/position/size into 4.3.7's dedicated `key-N` (tex + tex2).
                VMsg keyPressed = null, keyIdle = null;
                if (!nodeNames.Contains("key-" + lane))
                {
                    foreach (var dm in laneDowns)
                    {
                        var dim = dm.M(7);
                        if (dm.I(2) == 5002 && dim.I(3) > 1) continue;
                        var dbox = Box(dm, dim, lane);
                        int dLayer = ModuleLayer(dm);
                        var match = staticCandidates.FirstOrDefault(sm =>
                        {
                            if (Taken(sm) || ModuleLayer(sm) != dLayer) return false;
                            var sbox = Box(sm, sm.M(7), lane);
                            if (!SamePlacement(sbox, dbox)) return false;
                            // Do not absorb a shared static backdrop (e.g. a mascot canvas)
                            // that multiple pressed lanes overlay at the exact same position.
                            int overlapLanes = Enumerable.Range(1, Keys).Count(l =>
                                downMods.Any(other => MatchesLane(other, l) && ModuleLayer(other) == dLayer &&
                                    SamePlacement(Box(other, other.M(7), l), sbox)));
                            return overlapLanes <= 1;
                        });
                        if (match != null) { keyPressed = dm; keyIdle = match; break; }
                    }
                    if (keyPressed != null && keyIdle != null)
                    {
                        string idleFile = SliceImageFile(keyIdle, keyIdle.M(7), Box(keyIdle, keyIdle.M(7), lane));
                        string pressFile = SliceImageFile(keyPressed, keyPressed.M(7), Box(keyPressed, keyPressed.M(7), lane));
                        if (!string.IsNullOrEmpty(idleFile) && !string.IsNullOrEmpty(pressFile))
                        {
                            Take(keyIdle);
                            consumedDown.Add(keyPressed);
                            var props = Layout(keyIdle, keyIdle.M(7), lane);
                            props.Add("tex=" + idleFile);
                            props.Add("tex2=" + pressFile);
                            Node("key-" + lane, props.ToArray());
                            laneDowns.Remove(keyPressed);
                        }
                    }
                }

                // 2. Remaining pressed modules on this lane: prefer track-layer glow for `press-N`.
                if (laneDowns.Count == 0) continue;
                var ordered = laneDowns.OrderByDescending(m => TrackLayer(ModuleLayer(m))).ToList();
                var beam = ordered[0];
                consumedDown.Add(beam);
                if (!nodeNames.Contains("press-" + lane))
                {
                    EmitPressNode("press-" + lane, beam, lane);
                }
                ordered.RemoveAt(0);

                // 3. If a second static pressed layer remains (e.g. a background mascot paw
                // overlaid on press) and `key-N` is still free, host it as transparent-idle `key-N`.
                if (ordered.Count > 0 && !nodeNames.Contains("key-" + lane))
                {
                    var extra = ordered.FirstOrDefault(m => m.I(2) == 5000 || m.M(7).I(3) <= 1);
                    if (extra != null)
                    {
                        string pressFile = SliceImageFile(extra, extra.M(7), Box(extra, extra.M(7), lane));
                        if (!string.IsNullOrEmpty(pressFile))
                        {
                            consumedDown.Add(extra);
                            var props = Layout(extra, extra.M(7), lane);
                            if (extra.M(6).I(6) == 0) HudSet(props, "opacity", "100");
                            props.Add("tex=" + Transparent());
                            props.Add("tex2=" + pressFile);
                            Node("key-" + lane, props.ToArray());
                            ordered.Remove(extra);
                        }
                    }
                }
                if (ordered.Count > 0 && !warnedExtraDown)
                {
                    Warn("同轨存在多个按下效果，旧版每轨仅保留键帽和按键光各一层。");
                    warnedExtraDown = true;
                }
            }
            foreach (var m in downMods) Take(m);
        }

        void EmitPressNode(string nodeName, VMsg m, int lane)
        {
            var im = m.M(7);
            var props = Layout(m, im, lane);
            if (m.M(6).I(6) == 0) HudSet(props, "opacity", "100");
            bool animated = m.I(2) == 5002 && im.I(3) > 1;
            if (animated)
            {
                string suffix = im.I(5) != 0 ? "+" : (im.I(16) == 0 ? "~" : "");
                string spec = Frames(im, 0, suffix);
                if (string.IsNullOrEmpty(spec)) return;
                props.Add("frame=" + spec);
                int iv = HudInterval(im.N(4, 24));
                if (iv > 0) props.Add("interval=" + iv);
            }
            else
            {
                string file = SliceImageFile(m, im, Box(m, im, lane));
                if (string.IsNullOrEmpty(file)) return;
                props.Add("tex=" + file);
            }
            Node(nodeName, props.ToArray());
        }

        void WritePauseAndSkip()
        {
            bool hasPause = false, hasSkip = false;
            foreach (var m in Modules.Where(x => !Taken(x) && (x.I(1) == 2 || x.I(1) == 3)).ToList())
            {
                Take(m);
                bool isPause = m.I(1) == 2;
                if (isPause ? hasPause : hasSkip)
                {
                    Warn("存在多个 " + (isPause ? "pause" : "skip") + " 按钮，旧版仅保留第一个。");
                    continue;
                }
                string nodeName = isPause ? "pause" : "skip";
                if (nodeNames.Contains(nodeName)) continue;
                if (EmitVisualNode(nodeName, m, false))
                {
                    if (isPause) hasPause = true; else hasSkip = true;
                }
            }
        }

        void WriteStaticDecorations()
        {
            bool warnedHidden = false;
            foreach (var m in Modules.Where(x => !Taken(x)).ToList())
            {
                Take(m);
                if (Trigger(m) != 0) continue;
                int type = m.I(2);
                if (type != 5000 && type != 5002 && type != 5004 && type != 5005) continue;
                if (!IsVisibleStatic(m))
                {
                    if (!string.IsNullOrEmpty(Script) && !warnedHidden)
                    {
                        Warn("已跳过初始透明或由脚本 Init 隐藏的辅助图层。");
                        warnedHidden = true;
                    }
                    continue;
                }
                EmitVisualNode("_kb_obj_" + (++objSerial), m, true);
            }
        }

        bool EmitVisualNode(string nodeName, VMsg m, bool decoration)
        {
            int type = m.I(2);
            var im = m.Has(7) ? m.M(7) : null;
            if (type == 5004)
            {
                var props = Layout(m, im);
                if (!props.Any(p => p.StartsWith("size=", StringComparison.Ordinal))) return false;
                props.Add("type=2");
                props.Add(HudColor(im == null ? "" : im.S(15)) ?? "color=#FFFFFF");
                Node(nodeName, props.ToArray());
                return true;
            }
            if (type == 5005)
            {
                string file = im == null ? null : FileAsset(im.S(1));
                if (string.IsNullOrEmpty(file)) return false;
                var props = Layout(m, im);
                props.Add("type=6");
                props.Add("file=" + file);
                if (im.I(5) != 0) props.Add("toggle=1");
                Node(nodeName, props.ToArray());
                return true;
            }
            if (im == null) return false;
            if (type == 5002 && im.I(3) > 1)
            {
                string suffix = im.I(5) != 0 ? "+" : (im.I(16) == 0 ? "~" : "");
                string spec = Frames(im, 0, suffix);
                if (string.IsNullOrEmpty(spec)) return false;
                var props = Layout(m, im);
                if (decoration) props.Add("type=3");
                props.Add("frame=" + spec);
                int iv = HudInterval(im.N(4, 24));
                if (iv > 0) props.Add("interval=" + iv);
                Node(nodeName, props.ToArray());
                return true;
            }
            string pic = SliceImageFile(m, im, Box(m, im));
            if (string.IsNullOrEmpty(pic)) return false;
            var layout = Layout(m, im);
            if (decoration) layout.Add("type=0");
            layout.Add("tex=" + pic);
            Node(nodeName, layout.ToArray());
            return true;
        }
    }
}
