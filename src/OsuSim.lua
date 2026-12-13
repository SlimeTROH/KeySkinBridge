-- MalodyKeyBridge Osu!mania Real-Time Accuracy, Score & 6-Tier Judge Simulator for Malody V.
-- Inspired by Anson_98's OsuJudge.lua & MalodyOsuCounter (note lock state machine), rewritten cleanly with:
--   1. Native Malody V in-game "// 皮肤变量" (type=98) auto-injected (zero manual setup)
--   2. Automatic Turbo Mode Tail-Judge (JudgeAtEnd) detection (no manual toggle mismatch)
--   3. Track release and regrip inside each hold's tail window.
--   4. Independent real-time osu!mania Note-Lock state machine
--      with seamless OnHit() fallback for AutoPlay (Marlo)
--   5. Animation-preserving optional 6-tier osu! judgement sprite swap
-- Shared only inside this script chunk. Older embedded SceneCleanup versions
-- don't signal the finish reason, so keep a conservative fallback for them.
local keyBridgeResultGate = {}
-- Put the engine in its own Lua function. A plain 'do' still shares Lua's
-- 200-local budget with HoldTiles, LanePaths and the source skin script.
local function installKeyBridgeOsuSim()
    local abs, fmt, max, min, sqrt, log, floor = math.abs, string.format, math.max, math.min, math.sqrt, math.log, math.floor
    local LOG4 = log(4)
    local LOG_400_BASE4 = log(400) / LOG4
    local COUNT_LN_TAIL_AS_NOTE = true

    local prevInit, prevRetry, prevInput, prevUpdate, prevHit, prevFinish = Init, OnRetry, OnInput, Update, OnHit, OnFinish

    local S400 = { [1] = 0.5 }
    do
        local acc = 0.5
        for k = 2, 400 do
            acc = acc + log(k) / LOG4
            S400[k] = acc
        end
    end
    local function max_combo_coeff_at(N)
        if not N or N < 1 then return 0 end
        if N <= 400 then return 300 * S400[N] end
        return 300 * (S400[400] + (N - 400) * LOG_400_BASE4)
    end

    local function round1(x) return floor(x * 10 + 0.5) / 10 end
    local function clamp(x, lo, hi) return (x < lo) and lo or ((x > hi) and hi or x) end

    local function build_windows(od, is_v2, spd)
        -- Official ppy/osu ManiaHitWindows.cs:148-163 & HitWindows.cs:ResultFor:
        -- Multiply raw window by speed_factor first, then floor + 0.5 (song ms),
        -- and compare |offset_song| <= W[tier] directly (continuous floating-point).
        -- Add 1e-6 before floor to eliminate float32/double artifacts (e.g. 100 * 1.15 = 114.99999999999999).
        local s = spd or 1.0
        local pf_raw = is_v2 and ((od <= 5) and (22.4 - 0.6 * od) or (24.9 - 1.1 * od)) or 16
        return {
            perfect = floor(pf_raw         * s + 1e-6) + 0.5,
            great   = floor((64  - 3 * od) * s + 1e-6) + 0.5,
            good    = floor((97  - 3 * od) * s + 1e-6) + 0.5,
            ok      = floor((127 - 3 * od) * s + 1e-6) + 0.5,
            meh     = floor((151 - 3 * od) * s + 1e-6) + 0.5,
            miss    = floor((188 - 3 * od) * s + 1e-6) + 0.5,
        }
    end

    local function build_malody_windows(lvl, spd)
        -- Malody V Key Mode Judge A-E windows (real ms: Judge C = 36/76/110, offset A:+20 B:+10 C:0 D:-8 E:-16),
        -- scaled to song ms so they align directly with Game:HitEvent():Offset().
        local s = spd or 1.0
        local d = 0
        if lvl ~= nil then
            local str = tostring(lvl):upper()
            local ch = str:match("^([A-E])%f[%A]") or str:match("JUDGE[_%-]?([A-E])") or str:match("([A-E])$")
            if ch == "A" then d = 20
            elseif ch == "B" then d = 10
            elseif ch == "C" then d = 0
            elseif ch == "D" then d = -8
            elseif ch == "E" then d = -16
            else
                local num = tonumber(str:match("^(-?%d+)"))
                if num == 0 then d = 20
                elseif num == 1 then d = 10
                elseif num == 2 then d = 0
                elseif num == 3 then d = -8
                elseif num == 4 then d = -16 end
            end
        end
        return (36 + d) * s, (76 + d) * s, (110 + d) * s
    end

    local function calc_speed_factor(mod_bits)
        if not mod_bits then return 1.0 end
        if (mod_bits & 32)  ~= 0 then return 1.5 end
        if (mod_bits & 16)  ~= 0 then return 1.2 end
        if (mod_bits & 256) ~= 0 then return 0.8 end
        return 1.0
    end

    local function sanitize_filename(name)
        return (name or ""):gsub('[\\/:*?"<>|]', "_"):gsub("^[%.%s]+", ""):gsub("[%.%s]+$", "")
    end

    local function read_osu_chart_od()
        local ok, od = pcall(function()
            local raw = fmt("%s - %s (%s) [%s].osu",
                Game:ChartInfo("Artist") or "", Game:ChartInfo("Title") or "",
                Game:ChartInfo("Creator") or "", Game:ChartInfo("Version") or "")
            local data = Game:ReadFile(sanitize_filename(raw))
            if not data then return nil end
            local s = data:match("%[Difficulty%][^%[]-OverallDifficulty%s*:%s*([%+%-]?[%d%.]+)")
            local v = s and tonumber(s) or nil
            return v and clamp(round1(v), 0, 10) or nil
        end)
        return ok and od or nil
    end

    -- Detect Turbo Mode JudgeAtEnd + AutoPlay (Marlo) + JudgeLevel + post-mod note list ONCE at Init().
    -- Zero reflection happens during gameplay Update/OnInput/OnHit!
    local function inspect_play_context(expected_notes, skip_notes)
        local is_turbo_tail, is_auto, notes, judge_lvl = false, false, nil, nil
        pcall(function()
            if not CS or not xlua then return end
            xlua.load_assembly("Assembly-CSharp")
            xlua.load_assembly("UnityEngine.CoreModule")
            local flags = CS.System.Reflection.BindingFlags.__CastFrom(52)
            local cp = CS.UnityEngine.Object.FindObjectOfType(typeof(CS.Malody.Play.ChartPlayer))
            if not cp or cp:Equals(nil) then return end

            -- 1. Check SourcePlayInfo for AutoPlay (PlayByType == Marlo), JudgeLevel (A-E) & Turbo JudgeAtEnd
            local spi = cp.SourcePlayInfo
            if spi then
                local flds = spi:GetType():GetFields(flags)
                for i = 0, flds.Length - 1 do
                    local fl = flds[i]
                    local ft = fl.FieldType
                    if ft and ft.Name == "PlayByType" then
                        local v = fl:GetValue(spi)
                        if tostring(v):find("Marlo") then is_auto = true end
                    elseif ft and (ft.Name == "JudgeLevel" or (ft.IsEnum and fl.Name:lower():find("judge"))) then
                        judge_lvl = tostring(fl:GetValue(spi))
                    elseif ft and ft.Namespace == "Malody.Play" and not ft.IsEnum and not ft.IsPrimitive then
                        local subFlds = ft:GetFields(flags)
                        local nBool, nSingle, nInt = 0, 0, 0
                        local firstBool, namedBool = nil, nil
                        for j = 0, subFlds.Length - 1 do
                            local sf = subFlds[j]
                            local tn = sf.FieldType.Name
                            if tn == "Boolean" then
                                nBool = nBool + 1
                                if not firstBool then firstBool = sf end
                                if sf.Name:lower():find("judgeatend") or sf.Name:lower():find("judgeend") then namedBool = sf end
                            elseif tn == "Single" then nSingle = nSingle + 1
                            elseif tn == "Int32" then nInt = nInt + 1 end
                        end
                        if namedBool or (nBool == 4 and nSingle == 2 and nInt == 1) then
                            local turboObj = fl:GetValue(spi)
                            if turboObj ~= nil then
                                local target = namedBool or firstBool
                                if target and target:GetValue(turboObj) == true then is_turbo_tail = true end
                            end
                        end
                    end
                end
            end

            -- 2. For human/replay play, read post-mod note list ONCE from Processor's carrier queue
            if is_auto or skip_notes then return end
            local proc = cp.Processor
            if not proc then return end
            local t = proc:GetType()
            local queue = nil
            local cnt_best, fallback_q = 0, nil
            while t and t.Name ~= "Object" and not queue do
                local fs = t:GetFields(flags)
                for i = 0, fs.Length - 1 do
                    local f = fs[i]
                    if f.FieldType.Name:find("QueueList") then
                        local okv, q = pcall(function() return f:GetValue(proc) end)
                        if okv and q then
                            local okc, cnt = pcall(function() return q.Count end)
                            if okc and cnt and cnt > 0 then
                                local ok0, item0 = pcall(function() return q[0] end)
                                if ok0 and item0 and item0.syd ~= nil and item0.syf ~= nil then
                                    if expected_notes <= 1 or cnt == expected_notes then
                                        queue = q
                                        break
                                    elseif cnt > cnt_best then
                                        cnt_best = cnt
                                        fallback_q = q
                                    end
                                end
                            end
                        end
                    end
                end
                t = t.BaseType
            end
            if not queue then queue = fallback_q end
            if not queue then return end

            local cnt = queue.Count
            local item0 = queue[0]
            -- Resolve start_ms / end_ms getters on carrier (fast-path ikf/ikk, fallback to syd.Offset/end.Offset)
            local has_ik = pcall(function() return item0.ikf and item0.ikk end) and (type(item0.ikf) == "number")
            local list = {}
            for i = 0, cnt - 1 do
                local c = queue[i]
                local lane = (c.syf or 0) + 1
                local st, en
                if has_ik then
                    st, en = c.ikf, c.ikk
                else
                    local nd = c.syd
                    st = nd and nd.start and nd.start.Offset or 0
                    en = (nd and nd.IsHold and nd["end"]) and nd["end"].Offset or st
                end
                local is_hold = (en > st + 0.5)
                list[i + 1] = { st = st, en = is_hold and en or st, col = lane, hold = is_hold }
            end
            if #list > 0 then notes = list end
        end)
        return is_turbo_tail, is_auto, notes, judge_lvl
    end

    local function get_bool_var(name, fallback)
        local ok, v = pcall(function() return Module:GetBool(name) end)
        if ok and v ~= nil then return v end
        return fallback
    end

    local function get_bool_var_any(name1, name2, fallback)
        local v = get_bool_var(name1, nil)
        if v ~= nil then return v end
        if name2 then
            v = get_bool_var(name2, nil)
            if v ~= nil then return v end
        end
        return fallback
    end

    local function get_str_var(name, fallback)
        local ok, v = pcall(function() return Module:GetString(name) end)
        if ok and v ~= nil and v ~= "" then return v end
        return fallback
    end

    local hit_score_v1_value = { 320, 300, 200, 100, 50, 0 }
    local hit_bonus_value    = {  32,  32,  16,   8,  4, 0 }
    local hit_bonus_step     = {   2,   1,  -8, -24, -44, -100 }
    local hit_score_v2_value = { 300, 300, 200, 100, 50, 0 }

    -- Runtime state
    local active = false
    local show_ratio = true
    local show_jcnt = true
    local use_osu_combo = true
    local use_osu_judge6 = false
    local show_result_card = true
    local is_score_v2 = false
    local is_lazer = false
    local has_tail_judge = false
    local current_od = 8.0
    local use_independent_engine = false
    local speed_factor = 1.0
    local notes_count = 1
    local key_count = 4
    local W = build_windows(8.0, false, 1.0)
    local W_OKP = -(W.ok + 1.0)
    local acc_weights = { 300, 300, 200, 100, 50, 0 }

    local jcnt_labels = { "彩300", "300", "200", "100", "50", "MISS" }
    local node_score, node_acc, node_combo, node_ratio, node_jcnt_hdr, node_hitbar
    local node_jcnt = {}
    -- All real-time Hit Error Bar state kept inside ONE local table (1 local slot, zero gameplay GC)
    local hb = {
        show = true, barOnly = false, malodyMode = false,
        xPct = 50.0, yPct = 28.0, scalePct = 100.0, bakedScale = 100.0,
        mBest = 36.0, mCool = 76.0, mGood = 110.0, halfSpan = 127.5,
        rootGo = nil, ticks = nil, head = 1, activeCount = 0,
        posVec = nil, avgVec = nil, alphaLut = nil, gradeCol = nil,
        avgRt = nil, avgCg = nil, normSum = 0.0, avgCount = 0, hasAvg = false,
        dirty = false, lastFlush = -1e9, lastIdx = 0,
        modMode = false, mBg = nil, mR = nil, mAvg = nil, mTicks = nil,
        mBgX = 0, mBgY = 0, mRX = 0, mRY = 0, mHalfW = 160.0, mAvgDy = 13.5, mRelSc = 1.0, mAlphaLut = nil
    }
    local last_score_txt, last_acc_txt, last_combo_txt, last_ratio_txt = nil, nil, nil, nil
    local saved_x = {}
    local hud_dirty, combo_dirty = false, false
    local jcnt_dirty = { false, false, false, false, false, false }
    local last_hud_flush_ms = -1e9
    local last_anim_ms = -1e9
    local last_precull_ms = -1e9
    local judge_sprite_dirty = false
    local last_acc_val = 1.0

    -- Self-contained Camera callback subscription (never depends on external local cameraListener)
    local cam_cb_dispatch, cam_cb_active = nil, false
    local watch_cam = nil
    local function set_precull_listener(cb, add)
        local ok = pcall(function()
            local cam = CS.UnityEngine.Camera
            if add then
                if cam_cb_active then return end
                cam_cb_dispatch = cb
                local managed = cam.CameraCallback(cam_cb_dispatch)
                local prev = cam.onPreCull
                local res = CS.System.Delegate.Combine(prev, managed)
                cam.onPreCull = res
                cam_cb_active = true
                if xlua and xlua.release then
                    if prev and res then xlua.release(res) end
                    xlua.release(managed)
                end
            else
                if not cam_cb_active or not cam_cb_dispatch then return end
                local managed = cam.CameraCallback(cam_cb_dispatch)
                local prev = cam.onPreCull
                cam.onPreCull = CS.System.Delegate.Remove(prev, managed)
                cam_cb_active = false
                cam_cb_dispatch = nil
                if xlua and xlua.release then xlua.release(managed) end
            end
        end)
        return ok
    end

    -- Zero-GC 6-tier judge pop-in/fade animation (using compiled SkinModuleBaseWrap) + exclusive in-place combo
    local judge_sprites = {}
    local native_judges = {}
    local hidden_combos = {}
    local last_osu_jr = nil
    local judge_anim_t0_ms = 0
    local judge_anim_active = false
    local combo_base_scale = 1.0
    local combo_anim_t0_ms = 0
    local combo_anim_active = false
    local combo_last_sc = -1
    local rel_tmp = {}
    local v1tk = { nxt = {}, seg = {}, broke = {}, held = 0, nextDue = math.huge }
    local mob = {
        judgeMode = false, jMods = {}, jOrigX = 0, jOrigY = 0, jHasOrig = false,
        jX = 0, jY = 0, curJr = nil, lsc = -1, ldy = -999, lal = -1,
        hiddenJudges = {},
        -- Auto-calibrated Malody audio offset (hit_dis) delta for independent engine:
        -- sample = (e:NoteTime() - e:Offset()) - raw_press_time -> isolates true Malody offset without player bias!
        clockBias = 0, biasLocked = false, biasSamples = {}, pressRaw = {}
    }

    local function now_real_ms()
        return Game:Time() / speed_factor
    end

    -- Score / Acc state
    local counts = { 0, 0, 0, 0, 0, 0 }
    local score_num = 0
    local bonus = 100
    local osu_combo = 0
    local max_osu_combo = 0
    local perfect_osu_combo = 0
    local combo_coeff = 0
    local max_combo_coeff = 1
    local tail_early_bad = false
    local last_note_end_ms = 0
    local cached_tmp_font = nil

    -- Fallback OnHit LN state
    local ln_state = {}
    local input_type = 0

    -- Independent Note-Lock state machine (ported from Anson_98's MalodyOsuCounter engine.py)
    local chart_notes = nil       -- raw chart note list from Init
    local lanes_idx = {}          -- [col] -> { note_idx, ... }
    local lanes_st = {}           -- [col] -> { start_ms, ... }
    local first_unfinished = {}   -- [col] -> 1-based cursor
    local phys_down = {}          -- [col] -> bool
    local active_holds = {}       -- [col] -> { [idx] = true }
    local obj_head_jr = {}        -- [idx] -> 1..6 or nil
    local obj_head_off = {}       -- [idx] -> real-ms offset
    local obj_head_seq = {}       -- [idx] -> press sequence id
    local obj_finished = {}       -- [idx] -> bool
    local obj_active_seq = {}     -- [idx] -> current press sequence id or nil
    local obj_active_t = {}       -- [idx] -> current press start time_ms
    local obj_contact = {}        -- [idx] -> chosen sequence within the tail window
    local obj_tail_due = {}       -- [idx] -> true if non-tail-judge auto-tail deadline already passed before late head judgement
    local press_seq = 0
    -- Pre-sorted deadlines array: O(1) amortized check per frame!
    local dl_time, dl_kind, dl_idx = {}, {}, {}
    local dl_ptr, dl_len = 1, 0
    local indexed_notes,indexed_holds

    local function ensure_lane(lane)
        local st = ln_state[lane]
        if not st then st = { 0, 0, false, false }; ln_state[lane] = st end
        return st
    end

    local function extract_sprite_from_module(mod)
        if not mod then return nil end
        local ok, sp = pcall(function()
            local go = mod.gameObject
            if not go then return nil end
            local img = go:GetComponentInChildren(typeof(CS.UnityEngine.UI.Image), true)
            if img and img.sprite then return img.sprite end
            local sr = go:GetComponentInChildren(typeof(CS.UnityEngine.SpriteRenderer), true)
            if sr and sr.sprite then return sr.sprite end
            return nil
        end)
        return ok and sp or nil
    end

    local function set_osu_combo(val, immediate)
        local prev = osu_combo
        osu_combo = val
        if val > max_osu_combo then max_osu_combo = val end
        if active and use_osu_combo and node_combo then
            if immediate then
                local s = tostring(val)
                if s ~= last_combo_txt then last_combo_txt = s; node_combo.Text = s end
                combo_dirty = false
            else
                combo_dirty = true
            end
            if val > prev and val > 0 then
                combo_anim_t0_ms = now_real_ms()
                combo_anim_active = true
            elseif val == 0 and combo_anim_active then
                combo_anim_active = false
                if combo_last_sc ~= combo_base_scale then
                    combo_last_sc = combo_base_scale
                    node_combo.ScaleX = combo_base_scale
                    node_combo.ScaleY = combo_base_scale
                end
            end
        end
    end

    local function flush_hud(force, now_ms)
        if not active then return end
        if combo_dirty and use_osu_combo and node_combo then
            combo_dirty = false
            local s = tostring(osu_combo)
            if s ~= last_combo_txt then last_combo_txt = s; node_combo.Text = s end
        end
        if not hud_dirty then return end
        if not now_ms then now_ms = now_real_ms() end
        if (not force) and now_ms>=last_hud_flush_ms and (now_ms - last_hud_flush_ms < 50) then return end
        last_hud_flush_ms = now_ms
        hud_dirty = false
        if node_acc then
            local s = fmt("OSU %.2f%%", last_acc_val * 100)
            if s ~= last_acc_txt then last_acc_txt = s; node_acc.Text = s end
        end
        if node_score then
            local s = fmt("OSU %08d", floor(score_num + 0.5))
            if s ~= last_score_txt then last_score_txt = s; node_score.Text = s end
        end
        if node_ratio and show_ratio then
            local gr = counts[2]
            local s = (gr > 0) and fmt("MA %.2f", counts[1] / gr) or "MA inf"
            if s ~= last_ratio_txt then last_ratio_txt = s; node_ratio.Text = s end
        end
        if show_jcnt then
            for i = 1, 6 do
                if jcnt_dirty[i] then
                    jcnt_dirty[i] = false
                    local nd = node_jcnt[i]
                    if nd then nd.Text = jcnt_labels[i] .. " " .. counts[i] end
                end
            end
        end
    end

    local function mod_alive(m)
        if not m then return false end
        if m.Equals then
            local ok, isNil = pcall(function() return m:Equals(nil) end)
            if ok and isNil then return false end
        end
        return true
    end

    local function rehide_native_combos()
        for _, hc in ipairs(hidden_combos) do
            pcall(function()
                if mod_alive(hc.mod) then
                    hc.mod.Alpha = 0
                    hc.mod.X = -5000
                end
            end)
        end
        for _, hj in ipairs(mob.hiddenJudges) do
            pcall(function()
                if mod_alive(hj.mod) then
                    hj.mod.Alpha = 0
                    hj.mod.X = -5000
                end
            end)
        end
    end

    local function restore_hidden_combos()
        for _, hc in ipairs(hidden_combos) do
            pcall(function()
                if mod_alive(hc.mod) then
                    hc.mod.X = hc.origX
                    hc.mod.Alpha = hc.origAlpha
                end
            end)
        end
        hidden_combos = {}
    end

    -- Zero-GC transform & alpha update using compiled SkinModuleBaseWrap (plain floats, NO Vector3/Color boxing!)
    local function apply_judge_mod(sc, dy_pct, al)
        if #native_judges > 0 then
            for idx = 1, #native_judges do
                local nj = native_judges[idx]
                local m = nj.mod
                if m then
                    if abs(sc - nj.lsc) > 0.002 then
                        nj.lsc = sc
                        m.ScaleX = nj.origSX * sc
                        m.ScaleY = nj.origSY * sc
                    end
                    if abs(dy_pct - nj.ldy) > 0.15 then
                        nj.ldy = dy_pct
                        m.Y = nj.origY + dy_pct
                    end
                    local a100 = nj.baseAlpha * al
                    if abs(a100 - nj.lal) > 0.4 then
                        nj.lal = a100
                        m.Alpha = a100
                    end
                end
            end
        elseif mob.judgeMode and mob.curJr then
            local m = mob.jMods[mob.curJr]
            if m then
                if abs(sc - mob.lsc) > 0.002 then
                    mob.lsc = sc
                    m.ScaleX = sc
                    m.ScaleY = sc
                end
                if abs(dy_pct - mob.ldy) > 0.15 then
                    mob.ldy = dy_pct
                    m.Y = mob.jY + dy_pct
                end
                local a100 = 100.0 * al
                if abs(a100 - mob.lal) > 0.4 or a100 <= 0.1 then
                    mob.lal = a100
                    m.Alpha = a100
                    if a100 <= 0.1 then m.X = -5000 end
                end
            end
        end
    end

    -- Minimal onPreCull sprite guard: runs ONLY on 1 camera (watch_cam), throttled to ~60Hz after hit frame
    -- so 1000+ FPS unlimited gameplay does not invoke xLua Image.sprite reflection thousands of times/sec!
    local function precull_judge_sprite(cam)
        if not active or not use_osu_judge6 or #native_judges == 0 then return end
        if watch_cam and cam ~= watch_cam then return end
        if not judge_anim_active and not judge_sprite_dirty then return end
        local sp = last_osu_jr and judge_sprites[last_osu_jr]
        if not judge_sprite_dirty then
            local tnow = now_real_ms()
            if tnow >= last_precull_ms and tnow - last_precull_ms < 16 then return end
            last_precull_ms = tnow
        else
            judge_sprite_dirty = false
            last_precull_ms = now_real_ms()
        end
        if judge_anim_active and sp then
            for idx = 1, #native_judges do
                local nj = native_judges[idx]
                local pl = nj.player
                if nj.targetFps and pl and pl.IsPlaying and pl.FPS > nj.targetFps + 0.05 then
                    pl.FPS = nj.targetFps
                    pl:Play()
                end
                if nj.uiImg then
                    if nj.uiImg.sprite ~= sp then nj.uiImg.sprite = sp end
                elseif nj.sr then
                    if nj.sr.sprite ~= sp then nj.sr.sprite = sp end
                end
            end
        elseif last_osu_jr then
            -- Suppress stray delayed Malody native judge flashes after our osu! animation already faded to 0
            for idx = 1, #native_judges do
                local nj = native_judges[idx]
                local m = nj.mod
                if m and nj.lal > 0.1 then
                    nj.lal = 0
                    m.Alpha = 0
                end
            end
        end
    end

    -- Zero-GC animation driver throttled to ~125Hz (8ms) so 1000+ FPS gameplay never rebuilds Foreground Canvas every frame!
    local function tick_visual_anim(t_now, force)
        if not active then return end
        if not t_now then t_now = now_real_ms() end
        if (not force) and t_now >= last_anim_ms and (t_now - last_anim_ms < 8) then return end
        last_anim_ms = t_now
        if use_osu_judge6 and (#native_judges > 0 or mob.judgeMode) and judge_anim_active and last_osu_jr then
            local dt = (t_now - judge_anim_t0_ms) * 0.001
            if dt < 0 then dt = 0 end
            local dur = (last_osu_jr == 6) and 0.420 or 0.400
            if dt >= dur then
                apply_judge_mod(1.0, 0.0, 0.0)
                judge_anim_active = false
                judge_sprite_dirty = true
            elseif last_osu_jr == 6 then
                -- Classic osu!mania MISS: punchy slam 1.58 -> 1.00 + gravity drop (-3.0% screen H) + smooth fade-out
                local sc
                if dt < 0.130 then
                    local u = dt / 0.130
                    local e = 1.0 - (1.0 - u) * (1.0 - u)
                    sc = 1.58 - 0.58 * e
                else
                    sc = 1.0
                end
                local ua = dt / dur
                local dy_px = -34.0 * ua * ua
                local al = 1.0
                if dt > 0.240 then
                    local uf = (dt - 0.240) / (dur - 0.240)
                    al = (1.0 - uf) ^ 1.8
                end
                apply_judge_mod(sc, dy_px, al)
            else
                -- Classic osu!mania HIT pop-in: arcade bounce-in + upward float + crisp hold + smooth dissolve
                local peak = (last_osu_jr == 1) and 1.34 or ((last_osu_jr == 2) and 1.26 or 1.20)
                local sc, dy_px, al
                if dt < 0.055 then
                    local u = dt / 0.055
                    local e = 1.0 - (1.0 - u) * (1.0 - u)
                    sc = 0.62 + (peak - 0.62) * e
                    dy_px = -15.0 + 21.0 * e
                    al = (dt < 0.038) and (0.15 + 0.85 * (dt / 0.038)) or 1.0
                elseif dt < 0.155 then
                    local u = (dt - 0.055) / 0.100
                    local e = 1.0 - (1.0 - u) * (1.0 - u)
                    sc = peak + (1.0 - peak) * e
                    dy_px = 6.0 * (1.0 - e)
                    al = 1.0
                elseif dt < 0.250 then
                    sc, dy_px, al = 1.0, 0.0, 1.0
                else
                    local u = (dt - 0.250) / (dur - 0.250)
                    sc = 1.0 - 0.10 * u
                    dy_px = 5.0 * u
                    al = (1.0 - u) ^ 1.8
                end
                apply_judge_mod(sc, dy_px, al)
            end
        end

        if use_osu_combo and combo_anim_active and node_combo then
            local dt = (t_now - combo_anim_t0_ms) * 0.001
            if dt < 0 then dt = 0 end
            if dt >= 0.110 then
                if combo_last_sc ~= combo_base_scale then
                    combo_last_sc = combo_base_scale
                    node_combo.ScaleX = combo_base_scale
                    node_combo.ScaleY = combo_base_scale
                end
                combo_anim_active = false
            else
                local u = dt / 0.110
                local e = 1.0 - (1.0 - u) * (1.0 - u)
                local sc = combo_base_scale * (1.22 - 0.22 * e)
                if abs(sc - combo_last_sc) > 0.003 then
                    combo_last_sc = sc
                    node_combo.ScaleX = sc
                    node_combo.ScaleY = sc
                end
            end
        end
    end

    local function trigger_judge_anim(jr)
        last_osu_jr = jr
        if not active or not use_osu_judge6 or (#native_judges == 0 and not mob.judgeMode) then return end
        judge_anim_t0_ms = now_real_ms()
        judge_anim_active = true
        judge_sprite_dirty = true
        if #native_judges > 0 then
            local sp = judge_sprites[jr]
            for idx = 1, #native_judges do
                local nj = native_judges[idx]
                if nj.go and not nj.go.activeSelf then nj.go:SetActive(true) end
                if nj.uiImg then
                    if not nj.uiImg.enabled then nj.uiImg.enabled = true end
                    if sp and nj.uiImg.sprite ~= sp then nj.uiImg.sprite = sp end
                elseif nj.sr then
                    if not nj.sr.enabled then nj.sr.enabled = true end
                    if sp and nj.sr.sprite ~= sp then nj.sr.sprite = sp end
                end
                local pl = nj.player
                if pl then
                    if nj.targetFps then pl.FPS = nj.targetFps end
                    pl:Play()
                end
            end
        elseif mob.judgeMode then
            if mob.curJr and mob.curJr ~= jr then
                local pm = mob.jMods[mob.curJr]
                if pm then pm.Alpha = 0; pm.X = -5000 end
            end
            mob.curJr = jr
            mob.lsc = -1; mob.ldy = -999; mob.lal = -1
            local jm = mob.jMods[jr]
            if jm then
                jm.X = mob.jX
                jm.Y = mob.jY
            end
        end
        tick_visual_anim(judge_anim_t0_ms, true)
    end

    local function get_cs_type(fullName)
        if not CS then return nil end
        local t = CS.System.Type.GetType(fullName)
        if t then return t end
        local asms = CS.System.AppDomain.CurrentDomain:GetAssemblies()
        local shortName = fullName:match("^([^,]+)")
        for i = 0, asms.Length - 1 do
            local tt = asms[i]:GetType(shortName)
            if tt then return tt end
        end
        return nil
    end

    local function destroy_result_card()
        if not CS then return end
        pcall(function()
            local old = CS.UnityEngine.GameObject.Find("KeyBridge_OsuResultOverlay")
            if old and not old:Equals(nil) then
                CS.UnityEngine.Object.Destroy(old)
            end
        end)
    end

    local function is_natural_finish()
        if keyBridgeResultGate.chart ~= nil then return keyBridgeResultGate.chart end
        local cp_finished = nil
        if CS then
            pcall(function()
                local cpType = typeof(CS.Malody.Play.ChartPlayer)
                local cp = cpType and CS.UnityEngine.Object.FindObjectOfType(cpType)
                if cp and not cp:Equals(nil) then
                    local flags = CS.System.Reflection.BindingFlags.__CastFrom(60)
                    local m = cpType:GetMethod("get_IsFinished", flags)
                    if m then
                        cp_finished = m:Invoke(cp, CS.System.Reflection.BindingFlags.__CastFrom(0), nil, nil, nil)
                    end
                end
            end)
        end
        if cp_finished ~= nil then return cp_finished == true end
        local total_j = counts[1] + counts[2] + counts[3] + counts[4] + counts[5] + counts[6]
        if use_independent_engine and last_note_end_ms > 0 then
            return (Game:Time() >= last_note_end_ms) or (total_j >= notes_count)
        end
        return notes_count > 0 and total_j >= notes_count
    end

    -- Forward reference: the result callback must use the same engine as OnUpdate.
    local ind_advance
    local function spawn_result_card()
        if not CS or not active or not show_result_card then return end
        if not is_natural_finish() then return end
        if use_independent_engine and dl_ptr <= dl_len then
            local prev_j6 = use_osu_judge6
            use_osu_judge6 = false
            local end_t = max(Game:Time(), last_note_end_ms + W.miss * 1.5 + 250 * speed_factor)
            local ok, err = pcall(ind_advance, end_t)
            use_osu_judge6 = prev_j6
            if not ok then Game:Log("KeyBridge final judgement: " .. tostring(err)); return end
        end
        local total_j = counts[1] + counts[2] + counts[3] + counts[4] + counts[5] + counts[6]
        if total_j <= 0 then return end

        local font = cached_tmp_font
        if (not font) and node_score and node_score.gameObject then
            pcall(function()
                local tmpType = get_cs_type("TMPro.TMP_Text, Unity.TextMeshPro")
                local st = tmpType and node_score.gameObject:GetComponentInChildren(tmpType, true)
                if st then font = st.font end
            end)
        end
        if not font then return end

        local rootGo
        local ok, err = pcall(function()
            local U = CS.UnityEngine
            local flags = CS.System.Reflection.BindingFlags.__CastFrom(52)
            local cvType = get_cs_type("UnityEngine.Canvas, UnityEngine.UIModule")
            local rmType = get_cs_type("UnityEngine.RenderMode, UnityEngine.UIModule")
            local scalerType = get_cs_type("UnityEngine.UI.CanvasScaler, UnityEngine.UI")
            local smType = get_cs_type("UnityEngine.UI.CanvasScaler+ScaleMode, UnityEngine.UI")
            local rayType = get_cs_type("UnityEngine.UI.GraphicRaycaster, UnityEngine.UI")
            local imgType = get_cs_type("UnityEngine.UI.Image, UnityEngine.UI")
            local btnType = get_cs_type("UnityEngine.UI.Button, UnityEngine.UI")
            local tmpUGUI = get_cs_type("TMPro.TextMeshProUGUI, Unity.TextMeshPro")
            if not (cvType and scalerType and rayType and imgType and btnType and tmpUGUI) then return end

            destroy_result_card()

            rootGo = U.GameObject("KeyBridge_OsuResultOverlay")
            U.Object.DontDestroyOnLoad(rootGo)
            local cv = rootGo:AddComponent(cvType)
            if rmType then cv.renderMode = CS.System.Enum.ToObject(rmType, 0) end
            cv.sortingOrder = 9999
            local sc = rootGo:AddComponent(scalerType)
            if smType then sc.uiScaleMode = CS.System.Enum.ToObject(smType, 1) end
            sc.referenceResolution = U.Vector2(1920, 1080)
            sc.matchWidthOrHeight = 1.0
            rootGo:AddComponent(rayType)

            local title_str, ver_str = "", ""
            pcall(function()
                if Game and Game.ChartInfo then
                    title_str = tostring(Game:ChartInfo("Title") or "")
                    ver_str   = tostring(Game:ChartInfo("Version") or "")
                end
            end)
            local function clean_tmp(s, maxc)
                s = (s or ""):gsub("[\r\n]+", " "):gsub("<", "＜"):gsub(">", "＞"):gsub("^%s+", ""):gsub("%s+$", "")
                if utf8 and utf8.len and utf8.offset then
                    local n = utf8.len(s)
                    if n and n > maxc then
                        local pos = utf8.offset(s, maxc)
                        if pos then s = s:sub(1, pos - 1) .. "…" end
                    end
                elseif #s > maxc * 3 then
                    s = s:sub(1, maxc * 3) .. "…"
                end
                return s
            end
            title_str = clean_tmp(title_str, 28)
            ver_str   = clean_tmp(ver_str, 22)
            local chart_line = ""
            if title_str ~= "" and ver_str ~= "" then
                chart_line = fmt("<size=17><color=#E8F6FF><b>%s</b></color>  <color=#A6C8D9>[%s]</color></size>\n", title_str, ver_str)
            elseif title_str ~= "" then
                chart_line = fmt("<size=17><color=#E8F6FF><b>%s</b></color></size>\n", title_str)
            elseif ver_str ~= "" then
                chart_line = fmt("<size=17><color=#A6C8D9>[%s]</color></size>\n", ver_str)
            end

            -- Top-left open band below LIKE/DISLIKE/DONATE and above Rank diamond: zero overlap with native SceneResult UI!
            local borderGo = U.GameObject("CardBorder")
            borderGo.transform:SetParent(rootGo.transform, false)
            local borderImg = borderGo:AddComponent(imgType)
            borderImg.color = U.Color(0.32, 0.78, 0.90, 0.62)
            local brt = borderGo:GetComponent(typeof(U.RectTransform))
            brt.anchorMin = U.Vector2(0, 1); brt.anchorMax = U.Vector2(0, 1); brt.pivot = U.Vector2(0, 1)
            brt.anchoredPosition = U.Vector2(24, -108)
            brt.sizeDelta = U.Vector2(560, (chart_line ~= "") and 228 or 202)

            local cardGo = U.GameObject("Card")
            cardGo.transform:SetParent(borderGo.transform, false)
            local bg = cardGo:AddComponent(imgType)
            bg.color = U.Color(0.05, 0.08, 0.12, 0.90)
            local rt = cardGo:GetComponent(typeof(U.RectTransform))
            rt.anchorMin = U.Vector2(0, 0); rt.anchorMax = U.Vector2(1, 1)
            rt.offsetMin = U.Vector2(2, 2); rt.offsetMax = U.Vector2(-2, -2)

            -- Pure C# PersistentCall on Button.onClick -> rootGo.SetActive(false): zero Lua delegates, safe after LuaEnv.Dispose()!
            local btn = cardGo:AddComponent(btnType)
            btn.targetGraphic = bg
            local ev = btn.onClick
            local evBase = typeof(U.Events.UnityEventBase)
            local pcg = evBase:GetField("m_PersistentCalls", flags):GetValue(ev)
            local listObj = pcg:GetType():GetField("m_Calls", flags):GetValue(pcg)
            local pcType = listObj:GetType():GetGenericArguments()[0]
            local pc = CS.System.Activator.CreateInstance(pcType)
            pcType:GetField("m_Target", flags):SetValue(pc, rootGo)
            local asmF = pcType:GetField("m_TargetAssemblyTypeName", flags)
            if asmF then asmF:SetValue(pc, rootGo:GetType().AssemblyQualifiedName) end
            pcType:GetField("m_MethodName", flags):SetValue(pc, "SetActive")
            local modeF = pcType:GetField("m_Mode", flags)
            modeF:SetValue(pc, CS.System.Enum.Parse(modeF.FieldType, "Bool"))
            local argsObj = pcType:GetField("m_Arguments", flags):GetValue(pc)
            argsObj:GetType():GetField("m_BoolArgument", flags):SetValue(argsObj, false)
            local csF = pcType:GetField("m_CallState", flags)
            csF:SetValue(pc, CS.System.Enum.Parse(csF.FieldType, "RuntimeOnly"))
            listObj:Add(pc)
            evBase:GetField("m_CallsDirty", flags):SetValue(ev, true)

            local modeStr = fmt("OD%.1f %s · %s", current_od, is_lazer and "Lazer" or (is_score_v2 and "V2" or "V1"), has_tail_judge and "尾判开" or "尾判关")
            local maStr = (counts[2] > 0) and fmt("MA %.2f", counts[1] / counts[2]) or "MA inf"

            local tGo = U.GameObject("BodyText")
            tGo.transform:SetParent(cardGo.transform, false)
            local tt = tGo:AddComponent(tmpUGUI)
            tt.font = font
            tt.fontSize = 20
            tt.lineSpacing = 4
            tt.richText = true
            tt.raycastTarget = false
            tt.text = fmt(
                "<size=20><color=#8CE8FF><b>OSU!MANIA 结算</b></color>  <color=#9BB6C4>%s</color></size>\n" ..
                "%s" ..
                "<size=34><color=#FFD966><b>%08d</b></color></size>   <size=28><color=#7CE8FF><b>%.2f%%</b></color></size>\n" ..
                "<size=20><color=#FFFFFF>MAX COMBO %d</color>    <color=#B5F2C9>%s</color></size>\n" ..
                "<size=19><color=#84F5FF>彩300 %d</color>   <color=#FFD966>300 %d</color>   <color=#66D9FF>200 %d</color>\n" ..
                "<color=#7CFF9B>100 %d</color>     <color=#D696FF>50 %d</color>     <color=#FF7070>MISS %d</color></size>\n" ..
                "<size=15><color=#8099A8>点击卡片关闭 · 重开或开始下局时自动清除</color></size>",
                modeStr, chart_line, floor(score_num + 0.5), last_acc_val * 100,
                max_osu_combo, maStr,
                counts[1], counts[2], counts[3],
                counts[4], counts[5], counts[6]
            )
            local trt = tGo:GetComponent(typeof(U.RectTransform))
            trt.anchorMin = U.Vector2(0, 0); trt.anchorMax = U.Vector2(1, 1)
            trt.offsetMin = U.Vector2(16, 10); trt.offsetMax = U.Vector2(-16, -10)

            -- Top-right subtle dismiss glyph ("×")
            local xGo = U.GameObject("CloseGlyph")
            xGo.transform:SetParent(cardGo.transform, false)
            local xt = xGo:AddComponent(tmpUGUI)
            xt.font = font
            xt.fontSize = 24
            xt.richText = true
            xt.raycastTarget = false
            xt.text = "<color=#8FA9B8>×</color>"
            local xrt = xGo:GetComponent(typeof(U.RectTransform))
            xrt.anchorMin = U.Vector2(1, 1); xrt.anchorMax = U.Vector2(1, 1); xrt.pivot = U.Vector2(1, 1)
            xrt.anchoredPosition = U.Vector2(-12, -6)
            xrt.sizeDelta = U.Vector2(24, 28)
        end)
        if not ok then
            if rootGo then pcall(function() CS.UnityEngine.Object.Destroy(rootGo) end) end
            Game:Log("KeyBridge result overlay: " .. tostring(err))
        end
    end

    local function destroy_hit_bar()
        if hb.rootGo then
            local go = hb.rootGo
            hb.rootGo = nil
            pcall(function()
                if CS and not go:Equals(nil) then CS.UnityEngine.Object.Destroy(go) end
            end)
        end
        if CS then
            pcall(function()
                local old = CS.UnityEngine.GameObject.Find("KeyBridge_OsuHitBar")
                if old and not old:Equals(nil) then CS.UnityEngine.Object.Destroy(old) end
            end)
        end
        hb.modMode = false
        pcall(function()
            if hb.mBg  then hb.mBg.Alpha  = 0; hb.mBg.X  = -5000 end
            if hb.mR   then hb.mR.Alpha   = 0; hb.mR.X   = -5000 end
            if hb.mAvg then hb.mAvg.Alpha = 0; hb.mAvg.X = -5000 end
            if hb.mTicks then
                for i = 1, #hb.mTicks do
                    local t = hb.mTicks[i]
                    t.alive = false; t.la = 0; t.norm = 0; t.inAvg = false
                    if t.mod then t.mod.Alpha = 0; t.mod.X = -5000 end
                end
            end
        end)
        hb.ticks, hb.posVec, hb.avgVec, hb.alphaLut, hb.gradeCol = nil, nil, nil, nil, nil
        hb.avgRt, hb.avgCg, hb.lastMean = nil, nil, nil
        hb.head, hb.activeCount, hb.normSum, hb.avgCount, hb.hasAvg = 1, 0, 0.0, 0, false
        hb.dirty, hb.lastFlush, hb.lastIdx = false, -1e9, 0
    end

    local function reset_hit_bar()
        hb.lastMean=nil
        hb.head, hb.activeCount, hb.normSum, hb.avgCount, hb.hasAvg = 1, 0, 0.0, 0, false
        hb.dirty, hb.lastFlush, hb.lastIdx = false, -1e9, 0
        if hb.ticks then
            for i = 1, #hb.ticks do
                local t = hb.ticks[i]
                t.alive = false
                t.la = 0
                t.norm = 0
                t.inAvg = false
                if t.cg then t.cg.alpha = 0 end
            end
        end
        if hb.avgCg then hb.avgCg.alpha = 0 end
        if hb.modMode then
            if hb.mTicks then
                for i = 1, #hb.mTicks do
                    local t = hb.mTicks[i]
                    t.alive = false; t.la = 0; t.norm = 0; t.inAvg = false
                    t.lastX=nil
                    if t.mod then t.mod.Alpha = 0; t.mod.X = -5000 end
                end
            end
            if hb.mAvg then hb.mAvg.Alpha = 0; hb.mAvg.X = -5000 end
        end
    end

    local function setup_hit_bar()
        destroy_hit_bar()
        if (not active and not hb.barOnly) or not hb.show then return end
        if CS then
        local rootGo
        local ok, err = pcall(function()
            local U = CS.UnityEngine
            local cvType     = get_cs_type("UnityEngine.Canvas, UnityEngine.UIModule")
            local rmType     = get_cs_type("UnityEngine.RenderMode, UnityEngine.UIModule")
            local scalerType = get_cs_type("UnityEngine.UI.CanvasScaler, UnityEngine.UI")
            local smType     = get_cs_type("UnityEngine.UI.CanvasScaler+ScaleMode, UnityEngine.UI")
            local imgType    = get_cs_type("UnityEngine.UI.Image, UnityEngine.UI")
            local cgType     = get_cs_type("UnityEngine.CanvasGroup, UnityEngine.UIModule")
            if not (cvType and scalerType and imgType and cgType) then return end

            -- Dedicated ScreenSpaceOverlay Canvas (isolated from Skin Foreground Canvas -> zero main-Canvas rebuilds,
            -- never culled by Camera.cullingMask=3584, never occluded by 3D tilted tracks or BGA, auto-destroyed with Play scene!)
            rootGo = U.GameObject("KeyBridge_OsuHitBar")
            local cv = rootGo:AddComponent(cvType)
            if rmType then cv.renderMode = CS.System.Enum.ToObject(rmType, 0) end
            cv.sortingOrder = 50
            local scaler = rootGo:AddComponent(scalerType)
            if smType then scaler.uiScaleMode = CS.System.Enum.ToObject(smType, 1) end
            scaler.referenceResolution = U.Vector2(1920, 1080)
            scaler.matchWidthOrHeight = 1.0

            local barGo = U.GameObject("BarRoot")
            local rrt = barGo:AddComponent(typeof(U.RectTransform))
            rrt:SetParent(rootGo.transform, false)
            local ax, ay = clamp(hb.xPct, 0, 100) * 0.01, clamp(hb.yPct, 0, 100) * 0.01
            local sc = clamp(hb.scalePct, 40, 250) * 0.01
            rrt.anchorMin = U.Vector2(ax, ay)
            rrt.anchorMax = U.Vector2(ax, ay)
            rrt.pivot = U.Vector2(0.5, 0.5)
            rrt.anchoredPosition = U.Vector2(0, 0)
            rrt.sizeDelta = U.Vector2(348, 32)
            rrt.localScale = U.Vector3(sc, sc, 1)

            local rcg = barGo:AddComponent(cgType)
            rcg.blocksRaycasts = false
            rcg.interactable = false

            local function add_rect(name, parent, w, h, x, y, col)
                local go = U.GameObject(name)
                local img = go:AddComponent(imgType)
                img.color = col
                img.raycastTarget = false
                local rt = go:GetComponent(typeof(U.RectTransform))
                rt:SetParent(parent, false)
                rt.anchorMin = U.Vector2(0.5, 0.5)
                rt.anchorMax = U.Vector2(0.5, 0.5)
                rt.pivot = U.Vector2(0.5, 0.5)
                rt.anchoredPosition = U.Vector2(x, y)
                rt.sizeDelta = U.Vector2(w, h)
                return go, rt, img
            end

            -- Sleek translucent capsule backdrop + crisp border (darker backdrop lets clustered ticks glow)
            add_rect("Border", barGo.transform, 348, 32, 0, 0, U.Color(0.55, 0.91, 1.0, 0.36))
            add_rect("Bg",     barGo.transform, 344, 28, 0, 0, U.Color(0.02, 0.04, 0.08, 0.76))

            -- Proportional color zones: 3-tier Malody Judge A-E (standalone) or 5-tier osu! OD (with OsuSim)
            -- Slim 5px strip with restrained alpha so overlapping vertical hit ticks pop cleanly above, below & across it!
            local barW, stripH = 320.0, 5.0
            local halfSpan
            if hb.malodyMode then
                halfSpan = max(1.0, hb.mGood)
                add_rect("ZoneGood", barGo.transform, barW,                               stripH, 0, 0, U.Color(0.32, 0.82, 0.46, 0.62))
                add_rect("ZoneCool", barGo.transform, barW * min(1, hb.mCool / halfSpan), stripH, 0, 0, U.Color(0.95, 0.78, 0.28, 0.68))
                add_rect("ZoneBest", barGo.transform, barW * min(1, hb.mBest / halfSpan), stripH, 0, 0, U.Color(0.34, 0.86, 0.98, 0.76))
                hb.gradeCol = {
                    U.Color(0.68, 0.97, 1.00, 1.0), -- 1: BEST (bright luminous cyan)
                    U.Color(1.00, 0.90, 0.48, 1.0), -- 2: COOL (bright gold)
                    U.Color(0.54, 0.96, 0.64, 1.0), -- 3: GOOD (bright mint)
                    U.Color(1.00, 0.48, 0.48, 1.0), -- 4: MISS
                }
            else
                halfSpan = max(1.0, W.meh)
                add_rect("Zone50",  barGo.transform, barW,                              stripH, 0, 0, U.Color(0.86, 0.44, 0.24, 0.58))
                add_rect("Zone100", barGo.transform, barW * min(1, W.ok / halfSpan),    stripH, 0, 0, U.Color(0.94, 0.74, 0.24, 0.64))
                add_rect("Zone200", barGo.transform, barW * min(1, W.good / halfSpan),  stripH, 0, 0, U.Color(0.30, 0.84, 0.44, 0.68))
                add_rect("Zone300", barGo.transform, barW * min(1, W.great / halfSpan), stripH, 0, 0, U.Color(0.20, 0.68, 0.98, 0.72))
                add_rect("ZonePF",  barGo.transform, barW * min(1, W.perfect / halfSpan), stripH, 0, 0, U.Color(0.46, 0.92, 1.00, 0.78))
                hb.gradeCol = {
                    U.Color(0.76, 0.99, 1.00, 1.0), -- 1: 彩300 (luminous ice-cyan)
                    U.Color(0.42, 0.84, 1.00, 1.0), -- 2: 300 (bright sky-blue)
                    U.Color(0.50, 0.96, 0.62, 1.0), -- 3: 200 (bright green)
                    U.Color(1.00, 0.86, 0.38, 1.0), -- 4: 100 (bright yellow)
                    U.Color(1.00, 0.60, 0.38, 1.0), -- 5: 50 (bright orange)
                    U.Color(1.00, 0.40, 0.40, 1.0), -- 6: MISS
                }
            end
            hb.halfSpan = halfSpan

            -- RectTransform copies Vector2 by value. Reuse two boxed vectors
            -- instead of allocating 642 lookup entries each time a song loads.
            hb.posVec = U.Vector2(0, 0)
            hb.avgVec = U.Vector2(0, 12.5)

            -- Pre-baked rank-decay opacity curve for an 80-hit FIFO queue (osu!-style density clustering):
            -- Rank 0 (latest hit) flashes bright; older ticks stay semi-transparent and naturally stack brighter where hits cluster!
            local Q_CAP = 80
            local alphaLut = { [0] = 0.86, [1] = 0.62, [2] = 0.48 }
            for r = 3, Q_CAP - 1 do
                local u = 1.0 - (r - 3) / (Q_CAP - 4)
                alphaLut[r] = 0.06 + 0.34 * (u ^ 1.4)
            end
            hb.alphaLut = alphaLut

            -- Pre-allocated 80-hit FIFO ring buffer (tall 2.4x20 needles; uses float CanvasGroup.alpha -> ZERO Color boxing!)
            local ticks = {}
            for i = 1, Q_CAP do
                local tgo, trt, timg = add_rect("T" .. i, barGo.transform, 2.4, 20, 0, 0, hb.gradeCol[1])
                local tcg = tgo:AddComponent(cgType)
                tcg.alpha = 0
                tcg.blocksRaycasts = false
                ticks[i] = { rt = trt, img = timg, cg = tcg, alive = false, la = 0, norm = 0, inAvg = false }
            end
            hb.ticks = ticks

            -- Crisp center 0ms reference notch on top of ticks
            add_rect("Center", barGo.transform, 2.2, 24, 0, 0, U.Color(1, 1, 1, 0.92))

            -- Sleek rotated white diamond rolling-average indicator above bar
            local ago, art = add_rect("Avg", barGo.transform, 7.5, 7.5, 0, 12.5, U.Color(1, 1, 1, 0.98))
            art.localRotation = U.Quaternion.Euler(0, 0, 45)
            local acg = ago:AddComponent(cgType)
            acg.alpha = 0
            acg.blocksRaycasts = false
            hb.avgRt = art
            hb.avgCg = acg
            hb.rootGo = rootGo
        end)
        if not ok then
            if rootGo then pcall(function() CS.UnityEngine.Object.Destroy(rootGo) end) end
            Game:Log("KeyBridge HitBar: " .. tostring(err))
        end
        end

        -- Pure official-API mobile fallback (iOS / Android when CS Canvas is unavailable or IL2CPP-stripped):
        -- Drives kb_hb_bg + 20 FIFO kb_hb_t1..20 needles + kb_hb_avg diamond using only SkinModuleBase.X/Y/Scale/Alpha!
        if (not hb.rootGo) and hb.mBg and hb.mTicks and #hb.mTicks > 0 then
            hb.modMode = true
            hb.halfSpan = hb.malodyMode and max(1.0, hb.mGood) or max(1.0, W.meh)
            local relSc = clamp(hb.scalePct, 40, 250) / max(1.0, hb.bakedScale or 100.0)
            hb.mRelSc = relSc
            hb.mBg.X = hb.mBgX
            hb.mBg.Y = hb.mBgY
            hb.mBg.ScaleX = relSc
            hb.mBg.ScaleY = relSc
            hb.mBg.Alpha = 100
            local rawHalf = abs((hb.mRX or hb.mBgX) - hb.mBgX)
            hb.mHalfW = (rawHalf >= 2.0) and (rawHalf * relSc) or (160.0 * clamp(hb.scalePct, 40, 250) * 0.01)
            local rawDy = (hb.mRY or hb.mBgY) - hb.mBgY
            hb.mAvgDy = (abs(rawDy) >= 1.0) and (rawDy * relSc) or (13.5 * clamp(hb.scalePct, 40, 250) * 0.01)
            local mcap = #hb.mTicks
            local aLut = { [0] = 90, [1] = 68, [2] = 54 }
            for r = 3, mcap - 1 do
                local u = (mcap > 4) and (1.0 - (r - 3) / (mcap - 4)) or 0
                aLut[r] = 10 + 34 * (u ^ 1.3)
            end
            hb.mAlphaLut = aLut
            for i = 1, mcap do
                local t = hb.mTicks[i]
                t.alive = false; t.la = 0; t.norm = 0; t.inAvg = false
                if t.mod then
                    t.mod.ScaleX = relSc
                    t.mod.ScaleY = relSc
                    t.mod.Alpha = 0
                    t.mod.X = -5000
                end
            end
            if hb.mAvg then
                hb.mAvg.ScaleX = relSc
                hb.mAvg.ScaleY = relSc
                hb.mAvg.Y = hb.mBgY + hb.mAvgDy
                hb.mAvg.Alpha = 0
                hb.mAvg.X = -5000
            end
        end
    end

    local function flush_hit_bar(now_ms, force)
        if not hb.dirty then return end
        if (not force) and now_ms and now_ms>=hb.lastFlush and (now_ms - hb.lastFlush) < 16.0 then return end
        hb.dirty = false
        if now_ms then hb.lastFlush = now_ms end
        local idx = hb.lastIdx
        local ticks = hb.ticks
        if hb.rootGo and ticks and idx > 0 then
            local cap = #ticks
            local aLut = hb.alphaLut
            local cnt = hb.activeCount
            local p = idx
            for r = 0, cnt - 1 do
                if r > 0 then
                    local tk = ticks[p]
                    local a = aLut[r]
                    if abs(a - tk.la) >= 0.035 then
                        tk.la = a
                        tk.cg.alpha = a
                    end
                end
                p = p - 1
                if p < 1 then p = cap end
            end
            if hb.avgCount > 0 then
                if not hb.hasAvg then
                    hb.hasAvg = true
                    if hb.avgCg then hb.avgCg.alpha = 0.95 end
                end
                local ai = floor((hb.normSum / hb.avgCount) * 160 + 0.5)
                if ai < -160 then ai = -160 elseif ai > 160 then ai = 160 end
                if hb.avgRt and hb.lastMean~=ai then
                    hb.avgVec.x=ai
                    hb.avgRt.anchoredPosition=hb.avgVec
                    hb.lastMean=ai
                end
            elseif hb.hasAvg then
                hb.hasAvg=false
                if hb.avgCg then hb.avgCg.alpha=0 end
            end
        elseif hb.modMode and hb.mTicks and #hb.mTicks > 0 and idx > 0 then
            local mticks = hb.mTicks
            local cap = #mticks
            local aLut = hb.mAlphaLut
            local cnt = hb.activeCount
            local p = idx
            for r = 0, cnt - 1 do
                if r > 0 then
                    local tk = mticks[p]
                    local a = aLut[r]
                    if tk.mod and abs(a - tk.la) >= 3.5 then
                        tk.la = a
                        tk.mod.Alpha = a
                    end
                end
                p = p - 1
                if p < 1 then p = cap end
            end
            if hb.avgCount > 0 and hb.mAvg then
                local meanNorm = clamp(hb.normSum / hb.avgCount, -1.0, 1.0)
                if hb.lastMean~=meanNorm then
                    hb.mAvg.X = hb.mBgX + meanNorm * hb.mHalfW
                    hb.lastMean=meanNorm
                end
                if not hb.hasAvg then
                    hb.hasAvg = true
                    hb.mAvg.Alpha = 95
                end
            elseif hb.hasAvg and hb.mAvg then
                hb.hasAvg=false
                hb.mAvg.Alpha=0
            end
        end
    end

    local function push_hit_bar(off_song, jr)
        if not off_song or not jr or jr < 1 then return end
        local halfSpan = hb.halfSpan or max(1.0, W.meh)
        -- Convention: positive offset (Early) = LEFT (-), negative offset (Late) = RIGHT (+)
        local norm = clamp(-off_song / halfSpan, -1.0, 1.0)
        local maxAvgGrade = hb.malodyMode and 3 or 5
        local ticks = hb.ticks
        if hb.rootGo and ticks and hb.gradeCol and hb.gradeCol[jr] then
            local bi = floor(norm * 160 + 0.5)
            if bi < -160 then bi = -160 elseif bi > 160 then bi = 160 end

            local cap = #ticks
            local idx = hb.head
            hb.head = (idx % cap) + 1
            local t = ticks[idx]
            if t.alive then
                -- Evict oldest slot's contribution from exact FIFO rolling mean
                if t.inAvg then
                    hb.normSum = hb.normSum - t.norm
                    hb.avgCount = hb.avgCount - 1
                end
            else
                t.alive = true
                hb.activeCount = hb.activeCount + 1
            end
            if t.lastX~=bi then
                hb.posVec.x=bi
                t.rt.anchoredPosition=hb.posVec
                t.lastX=bi
            end
            if t.lastGrade~=jr then t.img.color=hb.gradeCol[jr]; t.lastGrade=jr end
            t.la = 1.0
            t.cg.alpha = 1.0

            if jr <= maxAvgGrade then
                t.norm = norm
                t.inAvg = true
                hb.normSum = hb.normSum + norm
                hb.avgCount = hb.avgCount + 1
            else
                t.norm = 0
                t.inAvg = false
            end
            hb.lastIdx = idx
            hb.dirty = true
        elseif hb.modMode and hb.mTicks and #hb.mTicks > 0 then
            local mticks = hb.mTicks
            local cap = #mticks
            local idx = hb.head
            hb.head = (idx % cap) + 1
            local t = mticks[idx]
            if t.alive then
                if t.inAvg then
                    hb.normSum = hb.normSum - t.norm
                    hb.avgCount = hb.avgCount - 1
                end
            else
                t.alive = true
                hb.activeCount = hb.activeCount + 1
            end
            if t.mod then
                if t.lastX==nil then t.mod.Y=hb.mBgY end
                if t.lastX~=norm then t.mod.X=hb.mBgX+norm*hb.mHalfW; t.lastX=norm end
                t.la = 100
                t.mod.Alpha = 100
            end
            if jr <= maxAvgGrade then
                t.norm = norm
                t.inAvg = true
                hb.normSum = hb.normSum + norm
                hb.avgCount = hb.avgCount + 1
            else
                t.norm = 0
                t.inAvg = false
            end
            hb.lastIdx = idx
            hb.dirty = true
        end
    end

    local function detach_visual_hooks()
        set_precull_listener(nil, false)
        watch_cam = nil
        cached_tmp_font = nil
        destroy_hit_bar()
        restore_hidden_combos()
        for _, hj in ipairs(mob.hiddenJudges) do
            pcall(function()
                if mod_alive(hj.mod) then
                    hj.mod.X = hj.origX
                    hj.mod.Alpha = hj.origAlpha
                end
            end)
        end
        mob.hiddenJudges = {}
        mob.judgeMode = false
        mob.curJr = nil
        for i = 1, 6 do
            local jm = mob.jMods[i]
            if jm then pcall(function() jm.Alpha = 0; jm.X = -5000 end) end
        end
        judge_anim_active = false
        combo_anim_active = false
        last_anim_ms = -1e9
        last_precull_ms = -1e9
        judge_sprite_dirty = false
        for _, nj in ipairs(native_judges) do
            pcall(function()
                if nj.player and not nj.player:Equals(nil) and nj.origFps and nj.origFps > 0 then
                    nj.player.FPS = nj.origFps
                end
                if nj.mod and not nj.mod:Equals(nil) then
                    nj.mod.ScaleX = nj.origSX
                    nj.mod.ScaleY = nj.origSY
                    nj.mod.Y = nj.origY
                    nj.mod.Alpha = nj.origAlpha
                end
                if nj.uiImg and not nj.uiImg:Equals(nil) and nj.origSprite then
                    nj.uiImg.sprite = nj.origSprite
                end
                if nj.sr and not nj.sr:Equals(nil) and nj.origSprite then
                    nj.sr.sprite = nj.origSprite
                end
            end)
        end
        native_judges = {}
        judge_sprites = {}
        last_osu_jr = nil
    end

    local function setup_visual_hooks()
        detach_visual_hooks()
        if CS and xlua then
        pcall(function()
            xlua.load_assembly("Assembly-CSharp")
            xlua.load_assembly("UnityEngine.CoreModule")
            xlua.load_assembly("UnityEngine.UI")
            local flags = CS.System.Reflection.BindingFlags.__CastFrom(52)

            -- 1. Exclusive in-place native combo replacement: hide original Malody combo once at Init()
            --    and place kb_osu_combo at its exact visual center (zero per-frame overhead, zero fighting!)
            if use_osu_combo and node_combo then
                local seenC = {}
                local found = {}
                local function add_combo(m)
                    if not m or not m.gameObject then return end
                    local id = m.gameObject:GetInstanceID()
                    if seenC[id] then return end
                    seenC[id] = true
                    found[#found + 1] = m
                end
                for _, tname in ipairs({ "SkinRuntimeNumber", "SkinRuntimeText" }) do
                    pcall(function()
                        local ct = typeof(CS.Malody.Scene.Play.Skin.Module[tname])
                        if ct then
                            local arr = CS.UnityEngine.Object.FindObjectsOfType(ct, true)
                            if arr then
                                for i = 0, arr.Length - 1 do
                                    local item = arr[i]
                                    if item then
                                        local f = item:GetType():GetField("oka", flags)
                                        local ov = f and f:GetValue(item)
                                        local js = ov and tostring(ov) or ""
                                        if js:lower():find("{combo}", 1, true) and not js:find("kb_osu_", 1, true) then
                                            add_combo(item)
                                        end
                                    end
                                end
                            end
                        end
                    end)
                end
                if #found == 0 then
                    for _, cname in ipairs({ "score-combo", "combo", "Combo", "malody_combo" }) do
                        local m = Module:Find(cname)
                        if m then add_combo(m); break end
                    end
                end
                local targetScale = 1.0
                if #found > 0 then
                    pcall(function() CS.UnityEngine.Canvas.ForceUpdateCanvases() end)
                    local primary = found[1]
                    for i = 1, #found do
                        local okv, vis = pcall(function() return found[i].Alpha > 0 and found[i].X > -100 end)
                        if okv and vis then primary = found[i]; break end
                    end
                    local origRt = primary.gameObject.transform
                    local dstRt = node_combo.gameObject and node_combo.gameObject.transform
                    if origRt and dstRt then
                        -- Prefer child UIDynamicNumber bounds when available (exact visual center & displayHeight)
                        local numRt, dispH = nil, nil
                        pcall(function()
                            xlua.load_assembly("Framework")
                            local numComp = primary.gameObject:GetComponentInChildren(typeof(CS.Malody.UI.UIDynamicNumber), true)
                            if numComp then
                                numRt = numComp.transform
                                dispH = numComp.displayHeight
                            end
                        end)
                        local refRt = numRt or origRt
                        local worldCenter = refRt.position
                        pcall(function()
                            local r = refRt.rect
                            if r and (r.width > 0.5 or r.height > 0.5) then
                                worldCenter = refRt:TransformPoint(CS.UnityEngine.Vector3(r.center.x, r.center.y, 0))
                            elseif origRt ~= refRt then
                                local r2 = origRt.rect
                                if r2 and (r2.width > 0.5 or r2.height > 0.5) then
                                    worldCenter = origRt:TransformPoint(CS.UnityEngine.Vector3(r2.center.x, r2.center.y, 0))
                                end
                            end
                        end)
                        -- Match native combo visual height cleanly (via UIDynamicNumber displayHeight or oka JSON size)
                        local matched = false
                        pcall(function()
                            if dispH and dispH > 8 and dstRt.parent then
                                local canvasH = dstRt.parent.rect.height
                                if canvasH and canvasH > 100 then
                                    local pct = (dispH / canvasH) * 100.0
                                    if pct >= 2.0 and pct <= 15.0 then
                                        targetScale = clamp(pct / 5.2, 0.65, 1.8)
                                        matched = true
                                    end
                                end
                            end
                        end)
                        if not matched then
                            pcall(function()
                                local f = primary:GetType():GetField("oka", flags)
                                local ov = f and f:GetValue(primary)
                                local js = ov and tostring(ov) or ""
                                local fsz = tonumber(js:match('"size"%s*:%s*([%d%.]+)') or js:match('"fsize"%s*:%s*([%d%.]+)') or js:match('"fontSize"%s*:%s*([%d%.]+)'))
                                if fsz and fsz >= 2.0 and fsz <= 15.0 then
                                    targetScale = clamp(fsz / 5.2, 0.65, 1.8)
                                end
                            end)
                        end
                        dstRt.position = worldCenter
                    end
                    for i = 1, #found do
                        local m = found[i]
                        hidden_combos[#hidden_combos + 1] = { mod = m, origX = m.X, origAlpha = m.Alpha }
                        m.Alpha = 0
                        m.X = -5000
                    end
                end
                combo_base_scale = targetScale
                combo_last_sc = targetScale
                node_combo.ScaleX = targetScale
                node_combo.ScaleY = targetScale
                last_combo_txt = nil
                set_osu_combo(osu_combo, true)
            end

            -- 2. Optional 6-tier osu! judgement: hide ONLY real native judge modules (Usage=7 / Kind=4800 / judge*)
            --    and NEVER touch SkinRuntimeMultiFrame press lights (press-1..4)!
            --    Always drive our dedicated aspect-correct kb_osu_j1..6 nodes directly (identical on PC/Android/iOS,
            --    zero padded-RectTransform bloat, zero 38-frame framePlayer fighting, zero Camera.onPreCull cost!).
            if use_osu_judge6 then
                local hasMobJ = false
                for i = 1, 6 do if mob.jMods[i] then hasMobJ = true; break end end
                if hasMobJ then
                    local seenJ = {}
                    local gotNativePos = false
                    mob.jX, mob.jY = mob.jOrigX, mob.jOrigY
                    local function hide_judge_mod(m)
                        if not m then return end
                        local id = nil
                        pcall(function() if m.gameObject then id = m.gameObject:GetInstanceID() end end)
                        if id and seenJ[id] then return end
                        if id then seenJ[id] = true end
                        local ox, oy, oa = m.X, m.Y, m.Alpha
                        if (not gotNativePos) and type(ox) == "number" and ox > -1000 and type(oy) == "number" then
                            mob.jX, mob.jY = ox, oy
                            gotNativePos = true
                        end
                        mob.hiddenJudges[#mob.hiddenJudges + 1] = { mod = m, origX = ox or 0, origAlpha = oa or 100 }
                        m.Alpha = 0
                        m.X = -5000
                    end
                    local mfType = nil
                    pcall(function() mfType = typeof(CS.Malody.Scene.Play.Skin.Module.SkinRuntimeMultiFrame) end)
                    if not mfType then
                        pcall(function() mfType = typeof(CS.Malody.Scene.Play.Skin.SkinRuntimeMultiFrame) end)
                    end
                    if mfType then
                        local allMf = CS.UnityEngine.Object.FindObjectsOfType(mfType, true)
                        if allMf then
                            for i = 0, allMf.Length - 1 do
                                local item = allMf[i]
                                if item then
                                    local isJudge = false
                                    pcall(function()
                                        local f = item:GetType():GetField("oka", flags)
                                        local ov = f and f:GetValue(item)
                                        local js = ov and tostring(ov) or ""
                                        -- Strictly Usage=7 (Judge) or Type=4800 (Judgment); never Usage=99 press lights!
                                        if js:find('"usage"%s*:%s*7%f[%D]') or js:find('"type"%s*:%s*4800%f[%D]') or js:find('"Usage"%s*:%s*7%f[%D]') then
                                            isJudge = true
                                        end
                                    end)
                                    if isJudge then hide_judge_mod(item) end
                                end
                            end
                        end
                    end
                    for _, jname in ipairs({ "judge", "Judge", "judge-1", "judge-2", "judge-3", "judge-4" }) do
                        local m = Module:Find(jname)
                        if m then hide_judge_mod(m) end
                    end
                    mob.judgeMode = true
                    mob.curJr = nil
                end
            end

            -- 3. Cache TMP font once at Init() for zero-overhead Result Card creation on OnFinish()
            if show_result_card and node_score and node_score.gameObject then
                pcall(function()
                    local tmpType = get_cs_type("TMPro.TMP_Text, Unity.TextMeshPro")
                    local st = tmpType and node_score.gameObject:GetComponentInChildren(tmpType, true)
                    if st then cached_tmp_font = st.font end
                end)
            end
        end)
        end

        -- Pure official-API fallbacks (iOS / Android when CS is nil or IL2CPP-stripped):
        -- 1b. Combo hide & alignment using only Module:Find + .X/.Y/.Alpha
        if use_osu_combo and node_combo and #hidden_combos == 0 then
            pcall(function()
                for _, cname in ipairs({ "score-combo", "combo", "Combo", "malody_combo", "COMBO" }) do
                    local m = Module:Find(cname)
                    if m then
                        local ox, oy, oa = m.X, m.Y, m.Alpha
                        if type(ox) == "number" and ox > -1000 and type(oy) == "number" then
                            node_combo.X = ox
                            node_combo.Y = oy
                        end
                        hidden_combos[#hidden_combos + 1] = { mod = m, origX = ox or 0, origAlpha = oa or 100 }
                        m.Alpha = 0
                        m.X = -5000
                        break
                    end
                end
                combo_base_scale = 1.0
                combo_last_sc = 1.0
                node_combo.ScaleX = 1.0
                node_combo.ScaleY = 1.0
                last_combo_txt = nil
                set_osu_combo(osu_combo, true)
            end)
        end

        -- 2b. Pure official-API 6-tier osu! judgement fallback (drives kb_osu_j1..6 directly without CS.*)
        if use_osu_judge6 and #native_judges == 0 and not mob.judgeMode then
            local hasMobJ = false
            for i = 1, 6 do if mob.jMods[i] then hasMobJ = true; break end end
            if hasMobJ then
                pcall(function()
                    mob.jX, mob.jY = mob.jOrigX, mob.jOrigY
                    local gotNativePos = false
                    for _, jname in ipairs({ "judge", "Judge", "judge-1", "judge-2", "judge-3", "judge-4" }) do
                        local m = Module:Find(jname)
                        if m then
                            local ox, oy, oa = m.X, m.Y, m.Alpha
                            if (not gotNativePos) and type(ox) == "number" and ox > -1000 and type(oy) == "number" then
                                mob.jX, mob.jY = ox, oy
                                gotNativePos = true
                            end
                            mob.hiddenJudges[#mob.hiddenJudges + 1] = { mod = m, origX = ox or 0, origAlpha = oa or 100 }
                            m.Alpha = 0
                            m.X = -5000
                        end
                    end
                    mob.judgeMode = true
                    mob.curJr = nil
                end)
            end
        end

        -- 4. Build Hit Error Bar (CS ScreenSpaceOverlay on PC; pure official-API 20-tick fallback on iOS/Android)
        setup_hit_bar()
    end

    -- Pure offset judgement (positive offset = early, in song ms)
    -- Official ppy/osu ManiaHitWindows.cs & DrawableHoldNoteTail.cs:
    -- W[tier] = floor(raw * speed_factor) + 0.5 (song ms); tail lenience divides offset by 1.5 (== W * 1.5).
    local function judge_offset_independent(offset, is_hold_head, is_v2, scale)
        local s = scale or 1.0
        local a = abs(offset)
        if a > W.miss * s then return nil end
        local pf = W.perfect * s * ((not is_v2 and is_hold_head) and 1.2 or 1.0)
        local gr = W.great * s   * ((not is_v2 and is_hold_head) and 1.1 or 1.0)
        if a <= pf then return 1 end
        if a <= gr then return 2 end
        if a <= W.good * s then return 3 end
        if a <= W.ok * s then return 4 end
        if offset > 0 then
            if a <= W.meh * s then return 5 end
            return 6
        end
        return nil -- late beyond OK already expired via deadline (late MEH impossible)
    end

    local function judge_from_hit_event(hit_res, offset, note_type, is_v2, scale)
        local s = scale or 1.0
        local a = abs(offset)
        local P, G, D, O, M, X = W.perfect * s, W.great * s, W.good * s, W.ok * s, W.meh * s, W.miss * s
        if hit_res >= 1 and hit_res <= 3 then
            if a <= P then return 1 end
            if a <= P * 1.2 and (not is_v2) and note_type == 2 then return 1 end
            if a <= G then return 2 end
            if a <= G * 1.1 and (not is_v2) and note_type == 2 then return 2 end
            if a <= D then return 3 end
            if a <= O then return 4 end
            if a <= M and offset > 0 then return 5 end
            if a <= X and (not is_v2) and note_type == 2 then return 5 end
            return 6
        end
        if hit_res == 4 and offset > 0 then
            if a <= G then return 2 end
            if a <= G * 1.1 and (not is_v2) and note_type == 2 then return 2 end
            if a <= D then return 3 end
            if a <= O then return 4 end
            if a <= M then return 5 end
            if a <= X and (not is_v2) and note_type == 2 then return 5 end
            return 6
        end
        if hit_res == 4 and offset < 0 then return 6 end
        return nil
    end

    local function judge_v1_ln(head_off, tail_off, is_pressed)
        -- Official osu!wiki (HitCircleManiaLong.cs#L235-L296) with lazer song-time windows:
        -- combined = |head_err_song| + |tail_err_song|
        local a_head = abs(head_off)
        local a_tail = abs(tail_off)
        if tail_off > W.meh then return 6 end
        local comb = a_head + a_tail
        if a_head <= W.perfect * 1.2 and comb <= W.perfect * 2.4 then return 1 end
        if a_head <= W.great * 1.1   and comb <= W.great * 2.2   then return 2 end
        if a_head <= W.good          and comb <= W.good * 2      then return 3 end
        if a_head <= W.ok            and comb <= W.ok * 2        then return 4 end
        if not is_pressed then return 6 end
        return 5
    end

    local function calc_combo_coeff(combo, jr)
        local base = hit_score_v2_value[jr]
        if combo <= 1   then return base * 0.5 end
        if combo <= 400 then return base * (log(combo) / LOG4) end
        return base * LOG_400_BASE4
    end

    local function apply_grade(jr, is_auto_tail, skip_v1_combo_inc)
        counts[jr] = counts[jr] + 1
        if not is_auto_tail then
            trigger_judge_anim(jr)
        end
        jcnt_dirty[jr] = true
        local total, weighted = 0, 0
        for i = 1, 6 do
            local c = counts[i]
            total = total + c
            weighted = weighted + c * acc_weights[i]
        end
        local acc_val = (total > 0) and (weighted / (total * acc_weights[1])) or 1.0
        last_acc_val = acc_val

        if is_score_v2 then
            local next_c = (jr >= 1 and jr <= 5) and (osu_combo + 1) or 0
            if tail_early_bad and (not is_lazer) then next_c = 1 end
            set_osu_combo(next_c, false)
            perfect_osu_combo = perfect_osu_combo + 1
            combo_coeff = combo_coeff + calc_combo_coeff(osu_combo, jr)
            local denom = (max_combo_coeff > 0) and max_combo_coeff or 1
            -- Score v2 (stable): 200k combo + 800k acc; osu!lazer (classic 1,000,000 cap): 150k combo + 850k acc
            local c_cap = is_lazer and 150000 or 200000
            local a_cap = is_lazer and 850000 or 800000
            local combo_score = c_cap * combo_coeff / denom
            local acc_score = a_cap * (acc_val ^ (2 + 2 * acc_val)) * (perfect_osu_combo / max(1, notes_count))
            score_num = min(1000000, combo_score + acc_score)
        else
            if jr == 6 then
                set_osu_combo(0, false)
            elseif not skip_v1_combo_inc then
                set_osu_combo(osu_combo + 1, false)
            end
            local denom = max(1, notes_count)
            local base_score = (500000 / denom) * (hit_score_v1_value[jr] / 320)
            bonus = max(0, min(bonus + hit_bonus_step[jr], 100))
            local bonus_score = (500000 / denom) * (hit_bonus_value[jr] * sqrt(bonus) / 320)
            score_num = score_num + base_score + bonus_score
        end

        hud_dirty = true
        tail_early_bad = false
    end

    -- =========================================================================
    -- Independent Osu!mania Real-Time Note-Lock State Machine (from engine.py)
    -- =========================================================================
    local function ind_update_prefix(col)
        local lane = lanes_idx[col]
        if not lane then return end
        local pos = first_unfinished[col] or 1
        local n = #lane
        while pos <= n and obj_finished[lane[pos]] do pos = pos + 1 end
        first_unfinished[col] = pos
    end

    local function ind_close_span(idx, time_ms)
        local seq = obj_active_seq[idx]
        if not seq then return end
        -- Only the winning contact sequence is needed. Tail-off uses the last
        -- overlapping span, v1 tail-on the first; lazer tail-on tests the last press.
        local note = chart_notes[idx]
        if has_tail_judge and is_score_v2 then
            if is_lazer then obj_contact[idx] = seq end
        elseif not has_tail_judge or not obj_contact[idx] then
            local factor = is_score_v2 and 1.5 or 1
            if time_ms >= note.en-W.meh*factor and obj_active_t[idx] <= note.en+W.ok*factor then
                obj_contact[idx] = seq
            end
        end
        obj_active_seq[idx] = nil
        obj_active_t[idx] = nil
        v1tk.nxt[idx] = nil
        local col = chart_notes[idx].col
        if active_holds[col] and active_holds[col][idx] then
            active_holds[col][idx] = nil
            v1tk.held = max(0, v1tk.held - 1)
        end
    end

    local function ind_tick_v1_holds(up_to_ms)
        if is_score_v2 or v1tk.held <= 0 or up_to_ms < v1tk.nextDue then return end
        local due = math.huge
        local nxt, seg = v1tk.nxt, v1tk.seg
        for _, ah in pairs(active_holds) do
            for idx in pairs(ah) do
                local nt = nxt[idx]
                if nt then
                    local en = chart_notes[idx].en
                    local lim = (up_to_ms < en) and up_to_ms or en
                    if nt <= lim then
                        local gained = floor((lim - nt) / 100) + 1
                        nxt[idx] = nt + gained * 100
                        seg[idx] = (seg[idx] or 0) + gained
                        set_osu_combo(osu_combo + gained)
                    end
                    if nxt[idx] <= en and nxt[idx] < due then due = nxt[idx] end
                end
            end
        end
        v1tk.nextDue = due
    end

    local function ind_finish_hold(idx, time_ms, forced_miss, release_off_real)
        if obj_finished[idx] then return end
        local n = chart_notes[idx]
        if obj_head_jr[idx] == nil then
            obj_head_jr[idx] = 6
            obj_head_off[idx] = W_OKP
            if is_score_v2 then apply_grade(6, false) end
        end
        ind_close_span(idx, time_ms)
        local contact = obj_contact[idx]
        obj_contact[idx] = nil
        obj_finished[idx] = true
        obj_tail_due[idx] = nil
        ind_update_prefix(n.col)

        if not has_tail_judge then
            -- Tail judge OFF: must hold into minimum passing tail window to earn full marks!
            -- Score v1: [n.en - W.meh, n.en + W.ok]; Score v2 / Lazer: [n.en - 1.5*W.meh, n.en + 1.5*W.ok].
            -- Dropping before tail window without regrip -> MISS;
            -- v1 early head (W.meh, W.miss] (or missed head / regrip) held into tail window -> 50 (MEH).
            if forced_miss then contact = nil end
            if is_score_v2 then
                local tjr
                if not contact then
                    tjr = 6
                elseif is_lazer and (obj_head_jr[idx] == 6 or v1tk.broke[idx] or contact ~= obj_head_seq[idx]) then
                    tjr = 5
                elseif (not is_lazer) and v1tk.broke[idx] then
                    tjr = 5
                else
                    tjr = 1
                end
                apply_grade(tjr, tjr == 1)
            else
                local fjr
                if not contact then
                    fjr = 6
                elseif obj_head_jr[idx] == 6 or contact ~= obj_head_seq[idx] then
                    fjr = 5
                else
                    fjr = judge_v1_ln(obj_head_off[idx] or 0, 0, true)
                end
                local seg_ticks = v1tk.seg[idx] or 0
                v1tk.seg[idx] = nil
                local skip_inc = (fjr <= 5) and (
                    (obj_head_jr[idx] ~= nil and obj_head_jr[idx] <= 5 and contact and contact == obj_head_seq[idx])
                    or (seg_ticks > 0)
                )
                -- osu!stable Score v1: emit the single LN judgement sprite upon completion
                apply_grade(fjr, false, skip_inc)
            end
            return
        end

        if is_score_v2 then
            -- Score v2 / Lazer + Tail judge ON: judge tail at 1.5x window.
            -- Late MEH / holding past end+1.5*OK -> MISS (release_off_real == nil).
            -- osu!lazer (DrawableHoldNoteTail.cs:65): !Head.IsHit || Body.HasHoldBreak caps tail to MEH (5).
            -- osu!stable Score v2: ONLY a mid-body release (Hold Break) caps tail to MEH (5);
            -- missing/early-missing head then holding cleanly to tail still earns up to MAX (1)!
            local tjr = 6
            if not forced_miss and release_off_real ~= nil then
                tjr = judge_offset_independent(release_off_real, false, true, 1.5) or 6
                local cap_meh
                if is_lazer then
                    cap_meh = (obj_head_jr[idx] == 6) or v1tk.broke[idx] or (not contact) or (contact ~= obj_head_seq[idx])
                else
                    cap_meh = (v1tk.broke[idx] == true)
                end
                if cap_meh and tjr < 5 then
                    tjr = 5
                end
                if tjr == 5 and (not is_lazer) then tail_early_bad = true end
                if tjr <= 5 then push_hit_bar(release_off_real / 1.5, tjr) end
            end
            apply_grade(tjr, false)
        else
            -- Score v1 + Tail judge ON: official osu!wiki (HitCircleManiaLong.cs#L235-L296)
            -- combined head+tail error; holding continuously past end+OK evaluates with tail_err = W.ok+1
            -- (e.g. accurate head + overhold -> GOOD/OK, poor head -> MEH); regrip or missed head yields MEH (5).
            local fjr
            if forced_miss then
                fjr = 6
            else
                if not contact then
                    fjr = 6
                elseif obj_head_jr[idx] == 6 or contact ~= obj_head_seq[idx] then
                    fjr = 5
                else
                    local eff_tail_off = (release_off_real ~= nil) and release_off_real or W_OKP
                    fjr = judge_v1_ln(obj_head_off[idx] or 0, eff_tail_off, true)
                    if release_off_real ~= nil and fjr <= 5 then push_hit_bar(release_off_real, fjr) end
                end
            end
            local seg_ticks = v1tk.seg[idx] or 0
            v1tk.seg[idx] = nil
            local skip_inc = (fjr <= 5) and (
                (obj_head_jr[idx] ~= nil and obj_head_jr[idx] <= 5 and contact and contact == obj_head_seq[idx])
                or (seg_ticks > 0)
            )
            apply_grade(fjr, false, skip_inc)
        end
    end

    local function ind_judge_head(idx, jr, seq, off_real)
        if obj_head_jr[idx] ~= nil then return end
        local n = chart_notes[idx]
        obj_head_jr[idx] = jr
        obj_head_off[idx] = off_real or W_OKP
        obj_head_seq[idx] = seq
        if seq ~= nil and jr <= 5 and off_real ~= nil then
            push_hit_bar(off_real, jr)
        end
        if not n.hold then
            obj_finished[idx] = true
            ind_update_prefix(n.col)
            apply_grade(jr, false)
        else
            -- LN head: Score v2/Lazer scores & pops head now; Score v1 updates combo only and pops ONE final judgement when LN completes
            if is_score_v2 then
                apply_grade(jr, false)
            else
                set_osu_combo((jr <= 5) and (osu_combo + 1) or 0)
            end
            -- Non-tail-judge ultra-short LN pressed late (now_ms >= n.en): already holding inside tail window!
            if (not has_tail_judge) and obj_tail_due[idx] and obj_active_seq[idx] ~= nil then
                obj_tail_due[idx] = nil
                ind_finish_hold(idx, obj_active_t[idx] or n.en, false, 0)
            end
        end
    end

    local function ind_note_lock(col, target_pos, time_ms)
        local lane = lanes_idx[col]
        local target_st = chart_notes[lane[target_pos]].st
        local pos = first_unfinished[col] or 1
        for p = pos, target_pos - 1 do
            local idx = lane[p]
            local n = chart_notes[idx]
            if n.en >= target_st then break end
            if not obj_finished[idx] then
                if n.hold then ind_finish_hold(idx, time_ms, true, nil)
                else ind_judge_head(idx, 6, nil, W_OKP) end
            end
        end
    end

    ind_advance = function(now_ms)
        if not use_independent_engine then return end
        while dl_ptr <= dl_len and dl_time[dl_ptr] < now_ms do
            local kind = dl_kind[dl_ptr]
            local idx = dl_idx[dl_ptr]
            local dl = dl_time[dl_ptr]
            dl_ptr = dl_ptr + 1
            if (not is_score_v2) and v1tk.held > 0 then
                ind_tick_v1_holds(dl)
            end
            if kind == 0 then
                if obj_head_jr[idx] == nil then
                    ind_judge_head(idx, 6, nil, W_OKP)
                end
            elseif kind == 2 then
                -- Non-tail-judge tail-pass check at n.en:
                -- Actively held right through n.en (with judged head) -> settle immediately (zero overhold penalty);
                -- ultra-short LN not yet pressed or early drop -> defer to late press / release / kind==1 expiry.
                if not obj_finished[idx] then
                    if obj_head_jr[idx] ~= nil and obj_active_seq[idx] ~= nil then
                        ind_finish_hold(idx, dl, false, 0)
                    else
                        obj_tail_due[idx] = true
                    end
                end
            else
                if not obj_finished[idx] then
                    ind_finish_hold(idx, dl + 1, false, nil)
                end
            end
        end
        if (not is_score_v2) and v1tk.held > 0 then
            ind_tick_v1_holds(now_ms)
        end
    end

    local function bisect_right(arr, val)
        local lo, hi = 1, #arr + 1
        while lo < hi do
            local mid = floor((lo + hi) * 0.5)
            if val < arr[mid] then hi = mid else lo = mid + 1 end
        end
        return lo
    end

    local function ind_press(col, now_ms)
        if phys_down[col] then return end
        phys_down[col] = true
        press_seq = press_seq + 1
        local seq = press_seq
        local lane = lanes_idx[col]
        if not lane then return end
        -- Official ppy/osu OrderedHitPolicy.cs:34-38: once now_ms >= next.StartTime, earlier note is no longer hittable!
        local start_pos = max(1, bisect_right(lanes_st[col], now_ms) - 1)
        local nlen = #lane
        for pos = start_pos, nlen do
            local idx = lane[pos]
            if not obj_finished[idx] then
                local n = chart_notes[idx]
                local off_song = n.st - now_ms
                if off_song > W.miss then break end
                if n.hold then
                    -- Official ppy/osu DrawableHoldNote.cs:319-323:
                    -- A hold cannot be started/regripped inside the 1.5x tail late-lenience zone (now_ms > n.en + W.ok).
                    if now_ms > n.en + W.ok then
                        goto continue_press
                    end
                    if not active_holds[col] then active_holds[col] = {} end
                    if not active_holds[col][idx] then
                        active_holds[col][idx] = true
                        v1tk.held = v1tk.held + 1
                    end
                    obj_active_seq[idx] = seq
                    obj_active_t[idx] = now_ms
                    if not is_score_v2 then
                        v1tk.nxt[idx] = max(now_ms, n.st) + 100
                        v1tk.nextDue = min(v1tk.nextDue, v1tk.nxt[idx])
                        v1tk.seg[idx] = 0
                    end
                    if obj_head_jr[idx] ~= nil then
                        -- Regrip on already-judged hold may propagate to later head
                        goto continue_press
                    end
                end
                local jr = judge_offset_independent(off_song, n.hold, is_score_v2, 1.0)
                if not jr then break end
                -- Settle any skipped earlier same-lane notes FIRST so their MISS breaks combo before this hit awards +1!
                if jr ~= 6 then ind_note_lock(col, pos, now_ms) end
                ind_judge_head(idx, jr, seq, off_song)
                break
            end
            ::continue_press::
        end
    end

    local function ind_release(col, now_ms)
        phys_down[col] = false
        local ah = active_holds[col]
        if not ah then return end
        local n = 0
        for idx in pairs(ah) do n = n + 1; rel_tmp[n] = idx end
        for i = 1, n do
            local idx = rel_tmp[i]
            rel_tmp[i] = nil
            ind_close_span(idx, now_ms)
            local tail = chart_notes[idx].en
            local rel_off = tail - now_ms
            local early_lim = is_score_v2 and (W.miss * 1.5) or W.meh
            local late_lim  = is_score_v2 and (W.ok * 1.5)   or W.ok
            if rel_off <= early_lim and (-rel_off) <= late_lim then
                if (not has_tail_judge) and is_score_v2 and rel_off > W.meh * 1.5 then
                    -- Non-tail-judge v2/lazer: released in (1.5*W.meh, 1.5*W.miss] early-MISS window -> lock tail MISS
                    ind_finish_hold(idx, now_ms, true, nil)
                else
                    ind_finish_hold(idx, now_ms, false, rel_off)
                end
            elseif rel_off > early_lim then
                -- Official osu!mania: releasing far mid-body breaks combo immediately (still regrippable before tail)
                v1tk.broke[idx] = true
                set_osu_combo(0)
            end
        end
    end

    local function build_independent_tables()
        first_unfinished, phys_down, active_holds = {}, {}, {}
        obj_head_jr, obj_head_off, obj_head_seq, obj_finished = {}, {}, {}, {}
        obj_active_seq, obj_active_t, obj_contact, obj_tail_due = {}, {}, {}, {}
        v1tk.nxt, v1tk.seg, v1tk.broke, v1tk.held = {}, {}, {}, 0
        press_seq = 0
        v1tk.nextDue = math.huge
        -- Retry reuses the immutable per-chart order and deadlines. Only
        -- input/hold state changes between attempts with this same chart.
        if chart_notes and indexed_notes == chart_notes then
            dl_ptr = 1
            for col in pairs(lanes_idx) do first_unfinished[col]=1; active_holds[col]={} end
            return
        end
        indexed_notes = nil
        indexed_holds = 0
        lanes_idx, lanes_st = {}, {}
        dl_time, dl_kind, dl_idx = {}, {}, {}
        dl_ptr, dl_len = 1, 0
        last_note_end_ms = 0
        if not chart_notes or #chart_notes == 0 then return end

        -- One sortable integer per deadline instead of a temporary table
        -- per head, tail and automatic tail (up to three per long note).
        local dls, times = {}, {}
        local stride = #chart_notes+1
        local ok_song = W.ok
        local tail_ok_song = is_score_v2 and (W.ok * 1.5) or W.ok
        for i = 1, #chart_notes do
            local n = chart_notes[i]
            if n.en > last_note_end_ms then last_note_end_ms = n.en end
            local col = n.col
            if not lanes_idx[col] then
                lanes_idx[col] = {}
                lanes_st[col] = {}
                first_unfinished[col] = 1
                active_holds[col] = {}
            end
            local li = lanes_idx[col]
            local ls = lanes_st[col]
            li[#li + 1] = i
            ls[#ls + 1] = n.st
            dls[#dls + 1], times[i] = i, n.st + ok_song
            if n.hold then
                indexed_holds = indexed_holds + 1
                dls[#dls + 1], times[stride+i] = stride+i, n.en + tail_ok_song
                if not has_tail_judge then
                    dls[#dls + 1], times[2*stride+i] = 2*stride+i, n.en
                end
            end
        end
        -- Ensure per-lane notes are sorted by start_ms
        for col, li in pairs(lanes_idx) do
            if #li > 1 then
                table.sort(li, function(a, b) return chart_notes[a].st < chart_notes[b].st end)
                local ls = lanes_st[col]
                for p = 1, #li do ls[p] = chart_notes[li[p]].st end
            end
        end
        table.sort(dls, function(a, b)
            local ta,tb=times[a],times[b]
            if ta~=tb then return ta<tb end
            return a<b  -- kind, then original note index
        end)
        dl_len = #dls
        dl_idx = dls
        for i = 1, dl_len do
            local code = dls[i]
            dl_time[i], dl_kind[i], dl_idx[i] = times[code], floor(code/stride), code%stride
        end
        indexed_notes = chart_notes
    end

    local function set_node_visible(key, node, visible)
        if not node then return end
        if saved_x[key] == nil then saved_x[key] = node.X end
        node.X = visible and saved_x[key] or -5000
    end

    local function update_jcnt_header()
        if node_jcnt_hdr and active and show_jcnt then
            node_jcnt_hdr.Text = fmt("OD%.1f %s · %s",
                current_od, is_lazer and "Lazer" or (is_score_v2 and "V2" or "V1"), has_tail_judge and "尾判开" or "尾判关")
        end
    end

    -- Shared hold-release dismiss query for LnCutStandalone.lua & LanePaths.lua:
    -- Returns true when an LN release is inside the judgeable tail window (hide lingering tail immediately),
    -- or false when released far mid-body (keep LN visible & falling so player can regrip!).
    -- When regrip_only=true, returns true ONLY if independent tail-judge engine has already finished this LN.
    local function query_hold_dismiss(col, st_ms, en_ms, now_ms, regrip_only)
        if not active then return nil end
        if use_independent_engine then
            local lane = lanes_idx[col]
            if lane then
                local p0 = max(1, (first_unfinished[col] or 1) - 4)
                local p1 = min(#lane, (first_unfinished[col] or 1) + 6)
                for p = p0, p1 do
                    local idx = lane[p]
                    local n = chart_notes[idx]
                    if n and n.hold and abs(n.st - st_ms) < 8 and abs(n.en - en_ms) < 8 then
                        return obj_finished[idx] == true
                    end
                end
            end
            if regrip_only then return false end
            local early_lim = is_score_v2 and (W.miss * 1.5) or W.meh
            return (en_ms - now_ms) <= early_lim
        end
        if regrip_only then return false end
        return (en_ms - now_ms) <= (is_score_v2 and (W.miss * 1.5) or W.meh)
    end

    local function reset_state()
        for i = 1, 6 do counts[i] = 0; jcnt_dirty[i] = false end
        score_num = 0
        bonus = 100
        last_acc_val = 1.0
        hud_dirty, combo_dirty = false, false
        last_hud_flush_ms = -1e9
        last_anim_ms = -1e9
        last_precull_ms = -1e9
        judge_sprite_dirty = false
        max_osu_combo = 0
        set_osu_combo(0, true)
        reset_hit_bar()
        perfect_osu_combo = 0
        combo_coeff = 0
        last_osu_jr = nil
        judge_anim_active = false
        combo_anim_active = false
        last_anim_ms = -1e9
        last_precull_ms = -1e9
        judge_sprite_dirty = false
        mob.pressRaw = {}
        if #native_judges > 0 or mob.judgeMode then apply_judge_mod(1.0, 0.0, 0.0) end
        if mob.judgeMode then
            mob.curJr = nil
            for i = 1, 6 do
                local jm = mob.jMods[i]
                if jm then jm.Alpha = 0; jm.X = -5000 end
            end
        end
        if use_osu_combo and node_combo then
            combo_last_sc = combo_base_scale
            node_combo.ScaleX = combo_base_scale
            node_combo.ScaleY = combo_base_scale
        end
        if use_independent_engine then build_independent_tables() else last_note_end_ms = 0 end
        local baseN = (chart_notes and #chart_notes > 0) and #chart_notes or (tonumber(Game:ChartInfo("Note")) or 1)
        if is_score_v2 and use_independent_engine and COUNT_LN_TAIL_AS_NOTE and chart_notes then
            baseN = #chart_notes + indexed_holds
        end
        notes_count = (baseN >= 1) and baseN or 1
        max_combo_coeff = max_combo_coeff_at(notes_count)
        ln_state = {}
        for i = 1, max(1, key_count) do ln_state[i] = { 0, 0, false, false } end
        input_type = 0
        tail_early_bad = false
        last_score_txt, last_acc_txt, last_combo_txt, last_ratio_txt = nil, nil, nil, nil
        if active then
            if node_score then last_score_txt = "OSU 00000000"; node_score.Text = last_score_txt end
            if node_acc   then last_acc_txt   = "OSU 100.00%";  node_acc.Text   = last_acc_txt end
            if node_combo and use_osu_combo then
                last_combo_txt = "0"
                node_combo.Text = "0"
            end
            if node_ratio and show_ratio then last_ratio_txt = "MA inf"; node_ratio.Text = last_ratio_txt end
            if show_jcnt then
                update_jcnt_header()
                for i = 1, 6 do
                    if node_jcnt[i] then node_jcnt[i].Text = jcnt_labels[i] .. " 0" end
                end
            end
        end
    end

    local function init_sim()
        if xlua and xlua.load_assembly then
            pcall(xlua.load_assembly, "UnityEngine.CoreModule")
            pcall(xlua.load_assembly, "UnityEngine.UI")
            pcall(xlua.load_assembly, "UnityEngine.UIModule")
        end
        destroy_result_card()
        node_score = Module:Find("kb_osu_score")
        node_acc   = Module:Find("kb_osu_acc")
        node_combo = Module:Find("kb_osu_combo")
        node_ratio = Module:Find("kb_osu_ratio")
        node_jcnt_hdr = Module:Find("kb_osu_c0")
        node_hitbar = Module:Find("kb_osu_hitbar")
        node_jcnt = {}
        for i = 1, 6 do node_jcnt[i] = Module:Find("kb_osu_c" .. i) end

        mob.clockBias = 0
        mob.biasLocked = false
        mob.biasSamples = {}
        mob.pressRaw = {}
        mob.jMods = {}
        mob.jHasOrig = false
        for i = 1, 6 do
            local jm = Module:Find("kb_osu_j" .. i)
            if jm then
                mob.jMods[i] = jm
                if not mob.jHasOrig then
                    local okp, jx, jy = pcall(function() return jm.X, jm.Y end)
                    if okp and type(jx) == "number" and jx > -1000 and type(jy) == "number" then
                        mob.jOrigX, mob.jOrigY, mob.jHasOrig = jx, jy, true
                    end
                end
                jm.Alpha = 0
                jm.X = -5000
            end
        end

        -- Capture pure official-API mobile HitBar fallback modules BEFORE hiding them offscreen
        hb.mBg  = Module:Find("kb_hb_bg")
        hb.mR   = Module:Find("kb_hb_r")
        hb.mAvg = Module:Find("kb_hb_avg")
        hb.mTicks = {}
        if hb.mBg then
            pcall(function()
                if type(hb.mBg.X) == "number" and hb.mBg.X > -1000 then
                    hb.mBgX, hb.mBgY = hb.mBg.X, hb.mBg.Y
                end
                hb.mBg.Alpha = 0; hb.mBg.X = -5000
            end)
        end
        if hb.mR then
            pcall(function()
                if type(hb.mR.X) == "number" and hb.mR.X > -1000 then
                    hb.mRX, hb.mRY = hb.mR.X, hb.mR.Y
                end
                hb.mR.Alpha = 0; hb.mR.X = -5000
            end)
        end
        if hb.mAvg then
            pcall(function() hb.mAvg.Alpha = 0; hb.mAvg.X = -5000 end)
        end
        for i = 1, 20 do
            local tm = Module:Find("kb_hb_t" .. i)
            if tm then
                pcall(function() tm.Alpha = 0; tm.X = -5000 end)
                hb.mTicks[#hb.mTicks + 1] = { mod = tm, alive = false, la = 0, norm = 0, inAvg = false }
            end
        end

        active = get_bool_var("Osu 实时显示 (Acc/Score)", true)
        show_ratio = get_bool_var("显示彩黄比 (PF:GR)", true)
        show_jcnt = get_bool_var_any("显示 Osu 判定计数 (彩300~Miss)", "显示 Osu 判定计数 (MAX~Miss)", true)
        use_osu_combo = get_bool_var_any("Osu 连击替换原连击 (隐藏原连击)", "Osu 连击原地替换原连击 (隐藏原连击)", true)
        use_osu_judge6 = get_bool_var("Osu 6档判定显示 (保留原动画)", false)
        show_result_card = get_bool_var("结算页保留 Osu 成绩卡片", true)
        hb.show = get_bool_var("显示实时判定条 (Hit Error Bar)", true)
        hb.scalePct = clamp(tonumber(get_str_var("实时判定条缩放 (%, 40-250)", "100")) or 100, 40, 250)
        hb.bakedScale = hb.scalePct
        hb.xPct, hb.yPct = 50.0, 28.0
        if node_hitbar then
            pcall(function()
                node_hitbar.Alpha = 0
                local parsed = false
                local function parse_xy(s)
                    if type(s) ~= "string" then return false end
                    local sx, sy, ss = s:match("^%s*([%d%.]+)%s*,%s*([%d%.]+)%s*,?%s*([%d%.]*)")
                    local nx, ny = tonumber(sx), tonumber(sy)
                    if nx and ny then
                        hb.xPct, hb.yPct = clamp(nx, 0, 100), clamp(ny, 0, 100)
                        local ns = tonumber(ss)
                        if ns and ns >= 40 and ns <= 250 then hb.bakedScale = ns end
                        return true
                    end
                    return false
                end
                -- 1. Prefer exact "xPct,yPct" tag stored in kb_osu_hitbar's Text / TMP_Text (immune to pixel-space X/Y!)
                local okT, rawT = pcall(function() return node_hitbar.Text end)
                if okT then parsed = parse_xy(rawT) end
                if (not parsed) and CS and node_hitbar.gameObject then
                    pcall(function()
                        local tmpType = get_cs_type("TMPro.TMP_Text, Unity.TextMeshPro")
                        local st = tmpType and node_hitbar.gameObject:GetComponentInChildren(tmpType, true)
                        if st then parsed = parse_xy(st.text) end
                    end)
                end
                -- 2. Fallback for older skins: read normalized 0..100 % from oka JSON (never pixel SkinModuleBase.X/Y!)
                if (not parsed) and CS then
                    pcall(function()
                        local flags = CS.System.Reflection.BindingFlags.__CastFrom(52)
                        local f = node_hitbar:GetType():GetField("oka", flags)
                        local ov = f and f:GetValue(node_hitbar)
                        local js = ov and tostring(ov) or ""
                        local sx = tonumber(js:match('"x"%s*:%s*([%-%d%.]+)'))
                        local sy = tonumber(js:match('"y"%s*:%s*([%-%d%.]+)'))
                        if sx and sy then
                            hb.xPct, hb.yPct = clamp(sx, 0, 100), clamp(sy, 0, 100)
                        end
                    end)
                end
                node_hitbar.X = -5000
            end)
        end
        hb.barOnly = (not active) and hb.show
        hb.malodyMode = hb.barOnly
        set_node_visible("score", node_score, active)
        set_node_visible("acc",   node_acc,   active)
        set_node_visible("combo", node_combo, active and use_osu_combo)
        set_node_visible("ratio", node_ratio, active and show_ratio)
        set_node_visible("jcnt0", node_jcnt_hdr, active and show_jcnt)
        for i = 1, 6 do set_node_visible("jcnt" .. i, node_jcnt[i], active and show_jcnt) end
        if (not active) and (not hb.show) then
            _kbOsuHoldInfo = nil
            detach_visual_hooks()
            return
        end

        -- Malody V Game:PlayMeta("speed") directly returns SourcePlayInfo's effective float playback rate:
        -- 1.5/1.2/0.8 for Rush/Dash/Slow, or exact 2-decimal Turbo speed (which overrides Rush/Dash/Slow).
        -- Round to 4 decimals to strip C# Single->Lua Double noise (e.g. 1.15f = 1.1499999761581).
        local okSpd, metaSpd = pcall(function() return Game:PlayMeta("speed") end)
        if okSpd and type(metaSpd) == "number" and metaSpd > 0.1 and metaSpd <= 4.0 then
            speed_factor = floor(metaSpd * 10000 + 0.5) / 10000
        else
            local okMod, modBits = pcall(function() return Game:PlayMeta("mod") end)
            speed_factor = calc_speed_factor(okMod and modBits or 0)
        end

        if hb.barOnly then
            -- Standalone Malody Hit Error Bar mode (OsuSim OFF): leave native HUD/combo/judge untouched
            _kbOsuHoldInfo = nil
            use_independent_engine = false
            local _, _, _, judge_lvl = inspect_play_context(0, true)
            if not judge_lvl then
                local okJ, metaJ = pcall(function() return Game:PlayMeta("judge") end)
                if okJ and metaJ ~= nil then judge_lvl = metaJ end
            end
            hb.mBest, hb.mCool, hb.mGood = build_malody_windows(judge_lvl, speed_factor)
            hb.halfSpan = max(1.0, hb.mGood)
            detach_visual_hooks()
            setup_hit_bar()
            return
        end

        local od = tonumber(get_str_var("Osu OD (0.0-10.0)", "8.0")) or 8.0
        od = clamp(round1(od), 0, 10)
        if get_bool_var("自动读取 .osu 谱面 OD", true) then
            local chart_od = read_osu_chart_od()
            if chart_od then od = chart_od end
        end
        current_od = od

        local raw_mode = get_str_var("Osu 计分规则 (v1/v2/lazer)", nil)
        if raw_mode ~= nil then
            local ml = raw_mode:lower():gsub("%s+", "")
            if ml == "lazer" or ml == "osulazer" or ml == "osu!lazer" or ml == "l" then
                is_score_v2, is_lazer = true, true
            elseif ml == "v2" or ml == "2" or ml == "stdv2" or ml == "scorev2" or ml == "sv2" or ml == "osustdv2" then
                is_score_v2, is_lazer = true, false
            else
                is_score_v2, is_lazer = false, false
            end
        else
            is_score_v2 = get_bool_var("Osu Score v2", false)
            is_lazer = false
        end
        acc_weights = is_score_v2 and { 305, 300, 200, 100, 50, 0 } or { 300, 300, 200, 100, 50, 0 }
        W = build_windows(od, is_score_v2, speed_factor)
        W_OKP = -(W.ok + 1.0)
        key_count = tonumber(Game:ChartInfo("Key")) or 4
        local chartN = tonumber(Game:ChartInfo("Note")) or 0

        local detected_tail, is_auto, loaded_notes = inspect_play_context(chartN)
        has_tail_judge = detected_tail
        chart_notes = loaded_notes
        use_independent_engine = (not is_auto) and (chart_notes ~= nil) and (#chart_notes > 0)

        _kbOsuHoldInfo = query_hold_dismiss
        reset_state()
        setup_visual_hooks()
    end

    -- Fallback OnHit engine (used automatically for AutoPlay / Marlo where OnInput never fires)
    local function handle_hit_fallback()
        if not active or use_independent_engine then return end
        local e = Game:HitEvent()
        if not e then return end
        local r = e:JudgeResult()
        local hitx = e:HitX() or 1
        local nt = e:NoteType()

        if (not has_tail_judge) and (r == 6 or (nt == 2 and input_type == 3 and r >= 1 and r <= 3)) then
            has_tail_judge = true
            update_jcnt_header()
        end

        if not has_tail_judge then
            if r == 8 or r < 1 or r > 4 then return end
            local off = e:Offset() or 0
            local jr = judge_from_hit_event(r, off, nt, is_score_v2, 1.0)
            if jr then
                if jr <= 5 then push_hit_bar(off, jr) end
                apply_grade(jr, false)
                if nt == 2 and is_score_v2 and jr <= 5 and COUNT_LN_TAIL_AS_NOTE then
                    notes_count = notes_count + 1
                    max_combo_coeff = max_combo_coeff_at(notes_count)
                    apply_grade(1, true)
                end
            end
            return
        end

        local lane = ensure_lane(hitx)
        if r == 6 and (not is_score_v2) then
            if not lane[3] then set_osu_combo(osu_combo + 1); lane[4] = true end
            return
        end
        if r < 1 or r > 4 then return end
        local off = e:Offset() or 0
        local jr
        if nt == 1 then
            jr = judge_from_hit_event(r, off, nt, is_score_v2, 1.0)
        elseif nt == 2 then
            local eff_it = (input_type == 0) and ((lane[1] == 0) and 1 or 3) or input_type
            if is_score_v2 then
                if eff_it == 1 and r >= 1 and r <= 3 then
                    jr = judge_from_hit_event(r, off, nt, true, 1.0)
                    lane[1],lane[2],lane[3],lane[4] = 1, 0, false, false
                elseif eff_it == 1 and r == 4 then
                    if lane[1] == 1 then
                        jr = 6; lane[1],lane[2],lane[3],lane[4] = 0, 0, false, false
                        if COUNT_LN_TAIL_AS_NOTE then notes_count = notes_count + 1; max_combo_coeff = max_combo_coeff_at(notes_count) end
                    else
                        jr = judge_from_hit_event(r, off, nt, true, 1.0)
                        lane[1],lane[2],lane[3],lane[4] = 1, 0, false, false
                    end
                elseif eff_it == 3 and r >= 1 and r <= 3 then
                    jr = judge_from_hit_event(r, off, nt, true, 1.5)
                    if jr == 5 and (not is_lazer) then tail_early_bad = true end
                    lane[1],lane[2],lane[3],lane[4] = 0, 0, false, false
                    if COUNT_LN_TAIL_AS_NOTE then notes_count = notes_count + 1; max_combo_coeff = max_combo_coeff_at(notes_count) end
                elseif eff_it == 3 and r == 4 then
                    if lane[1] == 0 then
                        jr = 6; lane[1],lane[2],lane[3],lane[4] = 1, 0, false, false
                    else
                        jr = judge_from_hit_event(r, off, nt, true, 1.5)
                        if jr == 5 and (not is_lazer) then tail_early_bad = true end
                        lane[1],lane[2],lane[3],lane[4] = 0, 0, false, false
                        if COUNT_LN_TAIL_AS_NOTE then notes_count = notes_count + 1; max_combo_coeff = max_combo_coeff_at(notes_count) end
                    end
                end
            else
                if eff_it == 1 and r >= 1 and r <= 3 then
                    local head_jr = judge_from_hit_event(r, off, nt, false, 1.0)
                    if off > W.miss then lane[1],lane[2],lane[3],lane[4] = 1, W_OKP, true, false
                    elseif -off > W.ok then lane[1],lane[2],lane[3],lane[4] = 1, W_OKP, false, false
                    else lane[1],lane[2],lane[3],lane[4] = 1, off, false, true end
                    if head_jr and head_jr <= 5 then set_osu_combo(osu_combo + 1)
                    elseif head_jr == 6 and (not ln_state[hitx][3]) then set_osu_combo(0) end
                elseif eff_it == 1 and r == 4 then
                    if lane[1] == 1 then
                        jr = judge_v1_ln(lane[2], W_OKP, lane[4]); lane[1],lane[2],lane[3],lane[4] = 0, 0, false, false
                    else
                        local head_jr = judge_from_hit_event(r, off, nt, false, 1.0)
                        if off < 0 then lane[1],lane[2],lane[3],lane[4] = 1, W_OKP, false, false
                        elseif off > W.miss then lane[1],lane[2],lane[3],lane[4] = 1, W_OKP, true, false
                        else lane[1],lane[2],lane[3],lane[4] = 1, off, false, true end
                        if head_jr and head_jr <= 5 then set_osu_combo(osu_combo + 1)
                        elseif head_jr == 6 and (not ln_state[hitx][3]) then set_osu_combo(0) end
                    end
                elseif eff_it == 3 and r >= 1 and r <= 3 then
                    jr = judge_v1_ln(lane[2], (-off > W.ok) and W_OKP or off, true)
                    lane[1],lane[2],lane[3],lane[4] = 0, 0, false, false
                elseif eff_it == 3 and r == 4 then
                    if lane[1] == 0 then
                        set_osu_combo(0); lane[1],lane[2],lane[3],lane[4] = 1, W_OKP, false, false
                    else
                        jr = judge_v1_ln(lane[2], (off < 0) and W_OKP or off, (off >= 0) or lane[4])
                        lane[1],lane[2],lane[3],lane[4] = 0, 0, false, false
                    end
                end
            end
        end
        if jr then
            if jr <= 5 then push_hit_bar(off, jr) end
            apply_grade(jr, false)
        end
    end

    function Init(...)
        if prevInit then
            local okp, errp = pcall(prevInit, ...)
            if not okp then Game:Log("KeyBridge prevInit: " .. tostring(errp)) end
        end
        local ok, err = pcall(init_sim)
        if not ok then Game:Log("KeyBridge OsuSim Init: " .. tostring(err)) end
    end

    function OnRetry(...)
        if prevRetry then pcall(prevRetry, ...) end
        destroy_result_card()
        if active then
            pcall(reset_state)
            if use_osu_combo or mob.judgeMode then rehide_native_combos() end
        elseif hb.barOnly then
            pcall(reset_hit_bar)
        end
    end

    function OnInput(...)
        if prevInput then prevInput(...) end
        if not active then return end
        local i = Game:InputEvent()
        if not i then return end
        local typ = i:Type()
        input_type = typ
        if use_independent_engine then
            local col = i:HitX()
            if col and col >= 1 then
                local raw_ms = Game:Time()
                if typ == 1 then mob.pressRaw[col] = raw_ms end
                local now_ms = raw_ms + mob.clockBias
                ind_advance(now_ms)
                if typ == 1 then ind_press(col, now_ms)
                elseif typ == 3 then ind_release(col, now_ms) end
            end
        end
    end

    function Update(...)
        if prevUpdate then prevUpdate(...) end
        if not active then
            if hb.barOnly and hb.dirty then flush_hit_bar(now_real_ms(), false) end
            return
        end
        if not (use_independent_engine and dl_ptr <= dl_len) and not (combo_dirty or hud_dirty or hb.dirty or judge_anim_active or combo_anim_active) then return end
        local raw_ms = Game:Time()
        local now_song = raw_ms + mob.clockBias
        -- Animation origins use the raw clock. Applying audio correction
        -- to animation age can skip the entrance or freeze it for 260 ms.
        local now_real = raw_ms / speed_factor
        if use_independent_engine and dl_ptr <= dl_len then
            ind_advance(now_song)
        end
        if combo_dirty or hud_dirty then flush_hud(false, now_real) end
        if hb.dirty then flush_hit_bar(now_real, false) end
        if judge_anim_active or combo_anim_active then tick_visual_anim(now_real, false) end
    end

    function OnHit(...)
        if prevHit then prevHit(...) end
        if active then
            if use_osu_judge6 then judge_sprite_dirty = true end
            if use_independent_engine and not mob.biasLocked then
                -- Auto-calibrate Malody's global Audio Offset (hit_dis) once from 3 consistent hits:
                -- cal_t = NoteTime - Offset isolates true Malody offset without being fooled by player early/late bias!
                pcall(function()
                    local e = Game:HitEvent()
                    if e then
                        local r = e:JudgeResult()
                        local hx = e:HitX()
                        if r and r >= 1 and r <= 3 and hx and mob.pressRaw[hx] then
                            local nt_ms = e.NoteTime and e:NoteTime() or nil
                            local off_ms = e:Offset()
                            local cal_t = (nt_ms and off_ms) and (nt_ms - off_ms) or (e.Time and e:Time() or nil)
                            if cal_t then
                                local sample = cal_t - mob.pressRaw[hx]
                                if abs(sample) <= 260 then
                                    local bs = mob.biasSamples
                                    bs[#bs + 1] = sample
                                    if #bs >= 3 then
                                        local a, b, c = bs[#bs - 2], bs[#bs - 1], bs[#bs]
                                        local lo, hi = min(a, min(b, c)), max(a, max(b, c))
                                        if (hi - lo) <= 6.0 then
                                            local med = (a + b + c) - lo - hi
                                            mob.clockBias = (abs(med) >= 5.0) and med or 0
                                            mob.biasLocked = true
                                        elseif #bs >= 12 then
                                            mob.biasLocked = true
                                        end
                                    end
                                end
                            end
                        end
                    end
                end)
            elseif not use_independent_engine then
                local ok, err = pcall(handle_hit_fallback)
                if not ok then Game:Log("KeyBridge OsuSim Hit: " .. tostring(err)) end
            end
        elseif hb.barOnly then
            local e = Game:HitEvent()
            if e then
                local r = e:JudgeResult()
                if r and r >= 1 and r <= 3 then
                    push_hit_bar(e:Offset() or 0, r)
                end
            end
        end
    end

    function OnFinish(...)
        pcall(spawn_result_card)
        active = false
        hb.barOnly = false
        hb.malodyMode = false
        use_independent_engine = false
        _kbOsuHoldInfo = nil
        detach_visual_hooks()
        node_score, node_acc, node_combo, node_ratio, node_jcnt_hdr, node_hitbar = nil, nil, nil, nil, nil, nil
        node_jcnt = {}
        mob.clockBias = 0
        mob.biasLocked = false
        mob.biasSamples = {}
        mob.pressRaw = {}
        mob.jMods = {}
        hb.mBg, hb.mR, hb.mAvg, hb.mTicks = nil, nil, nil, nil
        saved_x, ln_state, chart_notes, indexed_notes = {}, {}, nil, nil
        obj_head_jr, obj_head_off, obj_head_seq, obj_finished = {}, {}, {}, {}
        obj_active_seq, obj_active_t, obj_tail_due, first_unfinished, phys_down = {}, {}, {}, {}, {}
        v1tk.nxt, v1tk.seg, v1tk.broke, v1tk.held = {}, {}, {}, 0
        lanes_idx, lanes_st, active_holds, obj_contact = {}, {}, {}, {}
        dl_time, dl_kind, dl_idx = {}, {}, {}
        if prevFinish then return prevFinish(...) end
    end
end
installKeyBridgeOsuSim()
