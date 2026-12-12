-- MalodyKeyBridge Osu!mania Real-Time Accuracy, Score & 6-Tier Judge Simulator for Malody V.
-- Inspired by Anson_98's OsuJudge.lua & MalodyOsuCounter (note lock state machine), rewritten cleanly with:
--   1. Native Malody V in-game "// 皮肤变量" (type=98) auto-injected (zero manual setup)
--   2. Automatic Turbo Mode Tail-Judge (JudgeAtEnd) detection (no manual toggle mismatch)
--   3. Non-tail-judge rule: LN tail defaults to full marks PF & early release NEVER reduces Acc/Score
--   4. Independent real-time osu!mania Note-Lock state machine (O(1) per frame, zero GC, never clipped by Malody Judge E)
--      with seamless OnHit() fallback for AutoPlay (Marlo)
--   5. Animation-preserving optional 6-tier osu! judgement sprite swap
do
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

    local function build_windows(od, is_v2)
        -- Official osu!wiki & ppy/osu ManiaHitWindows.cs: max hit errors are truncated (floor),
        -- hit errors are rounded to nearest integer (effectively floor(w) + 0.5ms boundary).
        local pf_raw = is_v2 and ((od <= 5) and (22.4 - 0.6 * od) or (24.9 - 1.1 * od)) or 16
        return {
            perfect = floor(pf_raw),
            great   = floor(64  - 3 * od),
            good    = floor(97  - 3 * od),
            ok      = floor(127 - 3 * od),
            meh     = floor(151 - 3 * od),
            miss    = floor(188 - 3 * od),
        }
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
            local s = data:match("%[Difficulty%][^%[]-OverallDifficulty%s*:%s*([%d%.]+)")
            local v = s and tonumber(s) or nil
            return v and clamp(round1(v), 0, 10) or nil
        end)
        return ok and od or nil
    end

    -- Detect Turbo Mode JudgeAtEnd + AutoPlay (Marlo) + post-mod note list ONCE at Init().
    -- Zero reflection happens during gameplay Update/OnInput/OnHit!
    local function inspect_play_context(expected_notes)
        local is_turbo_tail, is_auto, notes = false, false, nil
        pcall(function()
            if not CS or not xlua then return end
            xlua.load_assembly("Assembly-CSharp")
            xlua.load_assembly("UnityEngine.CoreModule")
            local flags = CS.System.Reflection.BindingFlags.__CastFrom(52)
            local cp = CS.UnityEngine.Object.FindObjectOfType(typeof(CS.Malody.Play.ChartPlayer))
            if not cp or cp:Equals(nil) then return end

            -- 1. Check SourcePlayInfo for AutoPlay (PlayByType == Marlo) & Turbo JudgeAtEnd
            local spi = cp.SourcePlayInfo
            if spi then
                local flds = spi:GetType():GetFields(flags)
                for i = 0, flds.Length - 1 do
                    local fl = flds[i]
                    local ft = fl.FieldType
                    if ft and ft.Name == "PlayByType" then
                        local v = fl:GetValue(spi)
                        if tostring(v):find("Marlo") then is_auto = true end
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
            if is_auto then return end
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
        return is_turbo_tail, is_auto, notes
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
    local has_tail_judge = false
    local current_od = 8.0
    local use_independent_engine = false
    local speed_factor = 1.0
    local notes_count = 1
    local key_count = 4
    local W = build_windows(8.0, false)
    local W_OKP = -(W.ok + 1)
    local acc_weights = { 300, 300, 200, 100, 50, 0 }

    local jcnt_labels = { "彩300", "300", "200", "100", "50", "MISS" }
    local node_score, node_acc, node_combo, node_ratio, node_jcnt_hdr
    local node_jcnt = {}
    local last_score_txt, last_acc_txt, last_combo_txt, last_ratio_txt = nil, nil, nil, nil
    local saved_x = {}
    local hud_dirty, combo_dirty = false, false
    local jcnt_dirty = { false, false, false, false, false, false }
    local last_hud_flush_ms = -1e9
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
    local obj_spans = {}          -- [idx] -> list of { s, e, seq }
    local obj_tail_due = {}       -- [idx] -> true if non-tail-judge auto-tail deadline already passed before late head judgement
    local press_seq = 0
    local last_clock = nil
    -- Pre-sorted deadlines array: O(1) amortized check per frame!
    local dl_time, dl_kind, dl_idx = {}, {}, {}
    local dl_ptr, dl_len = 1, 0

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

    local function flush_hud(force)
        if not active then return end
        if combo_dirty and use_osu_combo and node_combo then
            combo_dirty = false
            local s = tostring(osu_combo)
            if s ~= last_combo_txt then last_combo_txt = s; node_combo.Text = s end
        end
        if not hud_dirty then return end
        local now_ms = now_real_ms()
        if (not force) and (now_ms - last_hud_flush_ms < 32) then return end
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

    local function rehide_native_combos()
        for _, hc in ipairs(hidden_combos) do
            pcall(function()
                if hc.mod and not hc.mod:Equals(nil) then
                    hc.mod.Alpha = 0
                    hc.mod.X = -5000
                end
            end)
        end
    end

    local function restore_hidden_combos()
        for _, hc in ipairs(hidden_combos) do
            pcall(function()
                if hc.mod and not hc.mod:Equals(nil) then
                    hc.mod.X = hc.origX
                    hc.mod.Alpha = hc.origAlpha
                end
            end)
        end
        hidden_combos = {}
    end

    -- Zero-GC transform & alpha update using compiled SkinModuleBaseWrap (plain floats, NO Vector3/Color boxing!)
    local function apply_judge_mod(sc, dy_pct, al)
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
    end

    -- Minimal onPreCull sprite guard: runs ONLY on 1 camera (watch_cam) and ONLY enforces sprite + FPS hold!
    local function precull_judge_sprite(cam)
        if not active or not use_osu_judge6 or #native_judges == 0 then return end
        if watch_cam and cam ~= watch_cam then return end
        local sp = last_osu_jr and judge_sprites[last_osu_jr]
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

    -- Zero-GC animation driver called once per frame from Update() using Game:Time() + compiled SkinModuleBaseWrap!
    local function tick_visual_anim()
        if not active then return end
        local t_now = nil
        if use_osu_judge6 and #native_judges > 0 and judge_anim_active and last_osu_jr then
            t_now = now_real_ms()
            local dt = (t_now - judge_anim_t0_ms) * 0.001
            if dt < 0 then dt = 0 end
            local dur = (last_osu_jr == 6) and 0.420 or 0.400
            if dt >= dur then
                apply_judge_mod(1.0, 0.0, 0.0)
                judge_anim_active = false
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
            if not t_now then t_now = now_real_ms() end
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
        if not active or not use_osu_judge6 or #native_judges == 0 then return end
        judge_anim_t0_ms = now_real_ms()
        judge_anim_active = true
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
        tick_visual_anim()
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
            return (Game:Time() >= last_note_end_ms - 500) or (total_j >= notes_count)
        end
        return notes_count > 0 and total_j >= notes_count * 0.95
    end

    local function spawn_result_card()
        if not CS or not active or not show_result_card then return end
        if not is_natural_finish() then return end
        if use_independent_engine and dl_ptr <= dl_len then
            local prev_j6 = use_osu_judge6
            use_osu_judge6 = false
            local end_t = max(Game:Time(), last_note_end_ms + (W.miss * 1.5 + 250) * speed_factor)
            pcall(ind_advance, end_t)
            use_osu_judge6 = prev_j6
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

        pcall(function()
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

            local rootGo = U.GameObject("KeyBridge_OsuResultOverlay")
            U.Object.DontDestroyOnLoad(rootGo)
            local cv = rootGo:AddComponent(cvType)
            if rmType then cv.renderMode = CS.System.Enum.ToObject(rmType, 0) end
            cv.sortingOrder = 9999
            local sc = rootGo:AddComponent(scalerType)
            if smType then sc.uiScaleMode = CS.System.Enum.ToObject(smType, 1) end
            sc.referenceResolution = U.Vector2(1920, 1080)
            sc.matchWidthOrHeight = 1.0
            rootGo:AddComponent(rayType)

            -- Top-left open band below LIKE/DISLIKE/DONATE and above Rank diamond: zero overlap with native SceneResult UI!
            local borderGo = U.GameObject("CardBorder")
            borderGo.transform:SetParent(rootGo.transform, false)
            local borderImg = borderGo:AddComponent(imgType)
            borderImg.color = U.Color(0.32, 0.78, 0.90, 0.62)
            local brt = borderGo:GetComponent(typeof(U.RectTransform))
            brt.anchorMin = U.Vector2(0, 1); brt.anchorMax = U.Vector2(0, 1); brt.pivot = U.Vector2(0, 1)
            brt.anchoredPosition = U.Vector2(24, -108)
            brt.sizeDelta = U.Vector2(530, 198)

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

            local modeStr = fmt("OD%.1f %s · %s", current_od, is_score_v2 and "V2" or "V1", has_tail_judge and "尾判开" or "尾判关")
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
                "<size=34><color=#FFD966><b>%08d</b></color></size>   <size=28><color=#7CE8FF><b>%.2f%%</b></color></size>\n" ..
                "<size=20><color=#FFFFFF>MAX COMBO %d</color>    <color=#B5F2C9>%s</color></size>\n" ..
                "<size=19><color=#84F5FF>彩300 %d</color>   <color=#FFD966>300 %d</color>   <color=#66D9FF>200 %d</color>\n" ..
                "<color=#7CFF9B>100 %d</color>     <color=#D696FF>50 %d</color>     <color=#FF7070>MISS %d</color></size>\n" ..
                "<size=15><color=#8099A8>点击卡片关闭 · 重开/下局或 45 秒后自动消失</color></size>",
                modeStr, floor(score_num + 0.5), last_acc_val * 100,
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

            U.Object.Destroy(rootGo, 45.0)
        end)
    end

    local function detach_visual_hooks()
        set_precull_listener(nil, false)
        watch_cam = nil
        cached_tmp_font = nil
        restore_hidden_combos()
        judge_anim_active = false
        combo_anim_active = false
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
        if not CS or not xlua then return end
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

            -- 2. Optional 6-tier osu! judgement sprite swap + zero-GC pop-in/fade animation
            if use_osu_judge6 then
                local runtime = nil
                pcall(function() runtime = CS.Malody.Scene.Play.Skin.SkinRuntime.instance end)
                local loaded = 0
                for i = 1, 6 do
                    local jm = Module:Find("kb_osu_j" .. i)
                    local sp = nil
                    if jm then
                        jm.X = -5000
                        sp = extract_sprite_from_module(jm)
                    end
                    if not sp and runtime then
                        pcall(function() sp = runtime:GetSprite("kb_osu_j" .. i .. ".png", false) end)
                    end
                    if sp then judge_sprites[i] = sp; loaded = loaded + 1 end
                end
                if loaded > 0 then
                    pcall(function()
                        local eye = CS.UnityEngine.GameObject.Find("RootPlay/Camera")
                        if eye then watch_cam = eye:GetComponent(typeof(CS.UnityEngine.Camera)) end
                    end)
                    local mfType = nil
                    pcall(function() mfType = typeof(CS.Malody.Scene.Play.Skin.Module.SkinRuntimeMultiFrame) end)
                    if not mfType then
                        pcall(function() mfType = typeof(CS.Malody.Scene.Play.Skin.SkinRuntimeMultiFrame) end)
                    end
                    local imgType = typeof(CS.UnityEngine.UI.Image)
                    local srType = typeof(CS.UnityEngine.SpriteRenderer)
                    local seen = {}
                    local function register_go(go, mfComp)
                        if not go then return end
                        local id = go:GetInstanceID()
                        if seen[id] then return end
                        seen[id] = true
                        local uiImg = go:GetComponentInChildren(imgType, true)
                        local sr = go:GetComponentInChildren(srType, true)
                        local player, origFps, targetFps = nil, nil, nil
                        local modObj, origSX, origSY, origY, origAlpha, baseAlpha = nil, 1, 1, 50, 100, 100
                        if mfComp then
                            pcall(function()
                                origSX = mfComp.ScaleX
                                origSY = mfComp.ScaleY
                                origY  = mfComp.Y
                                origAlpha = mfComp.Alpha
                                if type(origSX) == "number" and type(origY) == "number" then
                                    modObj = mfComp
                                    if origSX == 0 then origSX = 1 end
                                    if origSY == 0 then origSY = 1 end
                                    baseAlpha = (origAlpha and origAlpha > 5) and origAlpha or 100
                                end
                            end)
                            pcall(function()
                                local t = mfComp:GetType()
                                local pf = t:GetField("framePlayer", flags)
                                player = pf and pf:GetValue(mfComp) or nil
                                if player then
                                    local frames, fps = 0, 0
                                    local modField = t:GetField("oka", flags)
                                    local modData = modField and modField:GetValue(mfComp) or nil
                                    if modData then
                                        local js = tostring(modData)
                                        frames = tonumber(js:match('"frames"%s*:%s*(%d+)')) or 0
                                        fps    = tonumber(js:match('"fps"%s*:%s*([%d%.]+)')) or 0
                                    end
                                    -- Hold active >= 480ms so our smooth 400-420ms pop-in + fade-out completes cleanly before HideOnStop
                                    if frames > 0 and fps > 0 and (frames / fps) < 0.48 then
                                        origFps = fps
                                        targetFps = frames / 0.48
                                    end
                                end
                            end)
                        end
                        if uiImg then
                            uiImg.preserveAspect = true
                            native_judges[#native_judges + 1] = {
                                go = uiImg.gameObject, uiImg = uiImg, origSprite = uiImg.sprite,
                                mod = modObj, origSX = origSX, origSY = origSY, origY = origY,
                                origAlpha = origAlpha, baseAlpha = baseAlpha,
                                lsc = -1, ldy = -999, lal = -1,
                                player = player, origFps = origFps, targetFps = targetFps
                            }
                        elseif sr then
                            native_judges[#native_judges + 1] = {
                                go = sr.gameObject, sr = sr, origSprite = sr.sprite,
                                mod = modObj, origSX = origSX, origSY = origSY, origY = origY,
                                origAlpha = origAlpha, baseAlpha = baseAlpha,
                                lsc = -1, ldy = -999, lal = -1,
                                player = player, origFps = origFps, targetFps = targetFps
                            }
                        end
                    end
                    if mfType then
                        local allMf = CS.UnityEngine.Object.FindObjectsOfType(mfType, true)
                        if allMf then
                            for i = 0, allMf.Length - 1 do
                                if allMf[i] then register_go(allMf[i].gameObject, allMf[i]) end
                            end
                        end
                    end
                    if #native_judges == 0 then
                        for _, jname in ipairs({ "judge", "judge-1", "judge-2", "judge-3", "judge-4" }) do
                            local m = Module:Find(jname)
                            if m and m.gameObject then register_go(m.gameObject, m) end
                        end
                    end
                end
            end

            if #native_judges > 0 then
                set_precull_listener(precull_judge_sprite, true)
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

    -- Pure offset judgement (positive offset = early, in real ms)
    -- Official osu!wiki & ManiaHitWindows.cs: hit error rounded to nearest ms (<= floor(w) <=> abs(off) < floor(w) + 0.5)
    local function judge_offset_independent(offset, is_hold_head, is_v2, scale)
        local s = scale or 1.0
        local a = floor(abs(offset) + 0.5)
        local outer = floor(W.miss * s)
        if a > outer then return nil end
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
        local a = floor(abs(offset) + 0.5)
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
        -- Official osu!wiki (HitCircleManiaLong.cs#L235-L296):
        -- combined = |head_err| + |tail_err| (rounded integer ms)
        local a_head = floor(abs(head_off) + 0.5)
        local a_tail = floor(abs(tail_off) + 0.5)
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

    local function apply_grade(jr, is_auto_tail)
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
            if tail_early_bad then next_c = 1 end
            set_osu_combo(next_c, not use_independent_engine)
            perfect_osu_combo = perfect_osu_combo + 1
            combo_coeff = combo_coeff + calc_combo_coeff(osu_combo, jr)
            local denom = (max_combo_coeff > 0) and max_combo_coeff or 1
            local combo_score = 200000 * combo_coeff / denom
            local acc_score = 800000 * (acc_val ^ (2 + 2 * acc_val)) * (perfect_osu_combo / max(1, notes_count))
            score_num = combo_score + acc_score
        else
            set_osu_combo((jr >= 1 and jr <= 5) and (osu_combo + 1) or 0, not use_independent_engine)
            local denom = max(1, notes_count)
            local base_score = (500000 / denom) * (hit_score_v1_value[jr] / 320)
            bonus = max(0, min(bonus + hit_bonus_step[jr], 100))
            local bonus_score = (500000 / denom) * (hit_bonus_value[jr] * sqrt(bonus) / 320)
            score_num = score_num + base_score + bonus_score
        end

        hud_dirty = true
        if not use_independent_engine then
            flush_hud(true)
        end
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
        local sp = obj_spans[idx]
        if not sp then sp = {}; obj_spans[idx] = sp end
        sp[#sp + 1] = { s = obj_active_t[idx], e = time_ms, seq = seq }
        obj_active_seq[idx] = nil
        obj_active_t[idx] = nil
        local col = chart_notes[idx].col
        if active_holds[col] then active_holds[col][idx] = nil end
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
        obj_finished[idx] = true
        ind_update_prefix(n.col)

        if not has_tail_judge then
            -- Tail judge OFF: head already scored when judged; never penalize on finish/release!
            return
        end

        if is_score_v2 then
            -- Score v2 + Tail judge ON: judge tail at 1.5x window (official DrawableHoldNoteTail.cs)
            -- Late MEH / holding past end+1.5*OK -> MISS (release_off_real == nil).
            -- If head was missed or hold was broken & regripped mid-body, cap max tail result to MEH (5).
            local tjr = 6
            if not forced_miss and release_off_real ~= nil then
                tjr = judge_offset_independent(release_off_real, false, true, 1.5) or 6
                local sp = obj_spans[idx]
                local last_seg = (sp and #sp > 0) and sp[#sp] or nil
                local broke_or_missed = (obj_head_jr[idx] == 6) or (not last_seg) or (last_seg.seq ~= obj_head_seq[idx])
                if broke_or_missed and tjr < 5 then
                    tjr = 5
                end
                if tjr == 5 then tail_early_bad = true end
            end
            apply_grade(tjr, false)
        else
            -- Score v1 + Tail judge ON: official osu!wiki (HitCircleManiaLong.cs#L235-L296)
            -- combined head+tail error; holding continuously past end+OK evaluates with tail_err = W.ok+1
            -- (e.g. accurate head + overhold -> GOOD/OK, poor head -> MEH); regrip or missed head caps at MEH (5).
            local fjr
            if forced_miss then
                fjr = 6
            else
                local left = n.en - W.meh * speed_factor
                local right = n.en + W.ok * speed_factor
                local contact = nil
                local sp = obj_spans[idx]
                if sp then
                    for i = 1, #sp do
                        local seg = sp[i]
                        if seg.e >= left and seg.s <= right then contact = seg; break end
                    end
                end
                if not contact then
                    fjr = 6
                elseif obj_head_jr[idx] == 6 or contact.seq ~= obj_head_seq[idx] then
                    fjr = 5
                else
                    local eff_tail_off = (release_off_real ~= nil) and release_off_real or W_OKP
                    fjr = judge_v1_ln(obj_head_off[idx] or 0, eff_tail_off, true)
                end
            end
            apply_grade(fjr, false)
        end
    end

    local function ind_judge_head(idx, jr, seq, off_real)
        if obj_head_jr[idx] ~= nil then return end
        local n = chart_notes[idx]
        obj_head_jr[idx] = jr
        obj_head_off[idx] = off_real or W_OKP
        obj_head_seq[idx] = seq
        if not n.hold then
            obj_finished[idx] = true
            ind_update_prefix(n.col)
            apply_grade(jr, false)
        elseif not has_tail_judge then
            -- Tail judge OFF: finish LN head immediately; in Score v2 schedule auto-tail at n.en (kind==2 deadline)
            -- so LN head gives +1 combo on press, 0 mid-hold ticks, and +1 auto full-marks tail when LN ends!
            obj_finished[idx] = true
            ind_update_prefix(n.col)
            apply_grade(jr, false)
            if obj_tail_due[idx] and is_score_v2 and COUNT_LN_TAIL_AS_NOTE then
                obj_tail_due[idx] = nil
                apply_grade((jr <= 5) and 1 or 6, true)
            end
        else
            -- Tail judge ON: Score v2 scores head now; Score v1 waits for tail finish
            if is_score_v2 then
                apply_grade(jr, false)
            else
                trigger_judge_anim(jr)
                set_osu_combo((jr <= 5) and (osu_combo + 1) or 0)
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

    local function ind_advance(now_ms)
        if not use_independent_engine then return end
        last_clock = now_ms
        while dl_ptr <= dl_len and dl_time[dl_ptr] < now_ms do
            local kind = dl_kind[dl_ptr]
            local idx = dl_idx[dl_ptr]
            local dl = dl_time[dl_ptr]
            dl_ptr = dl_ptr + 1
            if kind == 0 then
                if obj_head_jr[idx] == nil then
                    ind_judge_head(idx, 6, nil, W_OKP)
                end
            elseif kind == 2 then
                -- Non-tail-judge Score v2 auto-tail at n.en: full-marks PF if head was hit, MISS if head was missed.
                -- For ultra-short LNs (n.en < n.st + ok_song), defer until head is judged/expired.
                local hjr = obj_head_jr[idx]
                if hjr ~= nil then
                    apply_grade((hjr <= 5) and 1 or 6, true)
                else
                    obj_tail_due[idx] = true
                end
            else
                if not obj_finished[idx] then
                    ind_finish_hold(idx, dl + 1, false, nil)
                end
            end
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
        -- Start from first_unfinished[col] (O(1) amortized) so dense jacks never skip a still-hittable late note
        local start_pos = first_unfinished[col] or 1
        local nlen = #lane
        for pos = start_pos, nlen do
            local idx = lane[pos]
            if not obj_finished[idx] then
                local n = chart_notes[idx]
                local off_real = (n.st - now_ms) / speed_factor
                if off_real > W.miss then break end
                if n.hold and has_tail_judge then
                    obj_active_seq[idx] = seq
                    obj_active_t[idx] = now_ms
                    if not active_holds[col] then active_holds[col] = {} end
                    active_holds[col][idx] = true
                    if obj_head_jr[idx] ~= nil then
                        -- Regrip on already-judged hold may propagate to later head
                        goto continue_press
                    end
                end
                local jr = judge_offset_independent(off_real, n.hold, is_score_v2, 1.0)
                if not jr then break end
                ind_judge_head(idx, jr, seq, off_real)
                if jr ~= 6 then ind_note_lock(col, pos, now_ms) end
                break
            end
            ::continue_press::
        end
    end

    local function ind_release(col, now_ms)
        phys_down[col] = false
        if not has_tail_judge then return end
        local ah = active_holds[col]
        if not ah then return end
        local n = 0
        for idx in pairs(ah) do n = n + 1; rel_tmp[n] = idx end
        for i = 1, n do
            local idx = rel_tmp[i]
            rel_tmp[i] = nil
            ind_close_span(idx, now_ms)
            local tail = chart_notes[idx].en
            local rel_off = (tail - now_ms) / speed_factor
            local early_lim = is_score_v2 and (W.miss * 1.5) or W.meh
            local late_lim  = is_score_v2 and (W.ok * 1.5)   or W.ok
            if rel_off <= early_lim and (-rel_off) <= late_lim then
                ind_finish_hold(idx, now_ms, false, rel_off)
            elseif rel_off > early_lim then
                -- Official osu!mania: releasing mid-body breaks combo immediately (even before tail arrives)
                set_osu_combo(0)
            end
        end
    end

    local function build_independent_tables()
        lanes_idx, lanes_st, first_unfinished, phys_down, active_holds = {}, {}, {}, {}, {}
        obj_head_jr, obj_head_off, obj_head_seq, obj_finished = {}, {}, {}, {}
        obj_active_seq, obj_active_t, obj_spans, obj_tail_due = {}, {}, {}, {}
        press_seq = 0
        last_clock = nil
        dl_time, dl_kind, dl_idx = {}, {}, {}
        dl_ptr, dl_len = 1, 0
        last_note_end_ms = 0
        if not chart_notes or #chart_notes == 0 then return end

        local dls = {}
        local ok_song = W.ok * speed_factor
        local tail_ok_song = (is_score_v2 and (W.ok * 1.5) or W.ok) * speed_factor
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
            dls[#dls + 1] = { t = n.st + ok_song, k = 0, i = i }
            if n.hold then
                if has_tail_judge then
                    dls[#dls + 1] = { t = n.en + tail_ok_song, k = 1, i = i }
                elseif is_score_v2 and COUNT_LN_TAIL_AS_NOTE then
                    dls[#dls + 1] = { t = n.en, k = 2, i = i }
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
            if a.t ~= b.t then return a.t < b.t end
            if a.k ~= b.k then return a.k < b.k end
            return a.i < b.i
        end)
        dl_len = #dls
        for i = 1, dl_len do
            dl_time[i], dl_kind[i], dl_idx[i] = dls[i].t, dls[i].k, dls[i].i
        end
    end

    local function set_node_visible(key, node, visible)
        if not node then return end
        if saved_x[key] == nil then saved_x[key] = node.X end
        node.X = visible and saved_x[key] or -5000
    end

    local function update_jcnt_header()
        if node_jcnt_hdr and active and show_jcnt then
            node_jcnt_hdr.Text = fmt("OD%.1f %s · %s",
                current_od, is_score_v2 and "V2" or "V1", has_tail_judge and "尾判开" or "尾判关")
        end
    end

    local function reset_state()
        for i = 1, 6 do counts[i] = 0; jcnt_dirty[i] = false end
        score_num = 0
        bonus = 100
        last_acc_val = 1.0
        hud_dirty, combo_dirty = false, false
        last_hud_flush_ms = -1e9
        max_osu_combo = 0
        set_osu_combo(0, true)
        perfect_osu_combo = 0
        combo_coeff = 0
        last_osu_jr = nil
        judge_anim_active = false
        combo_anim_active = false
        if #native_judges > 0 then apply_judge_mod(1.0, 0.0, 0.0) end
        if use_osu_combo and node_combo then
            combo_last_sc = combo_base_scale
            node_combo.ScaleX = combo_base_scale
            node_combo.ScaleY = combo_base_scale
        end
        local baseN = (chart_notes and #chart_notes > 0) and #chart_notes or (tonumber(Game:ChartInfo("Note")) or 1)
        if is_score_v2 and use_independent_engine and COUNT_LN_TAIL_AS_NOTE and chart_notes then
            local ln_cnt = 0
            for i = 1, #chart_notes do
                if chart_notes[i].hold then ln_cnt = ln_cnt + 1 end
            end
            baseN = #chart_notes + ln_cnt
        end
        notes_count = (baseN >= 1) and baseN or 1
        max_combo_coeff = max_combo_coeff_at(notes_count)
        ln_state = {}
        for i = 1, max(1, key_count) do ln_state[i] = { 0, 0, false, false } end
        input_type = 0
        tail_early_bad = false
        if use_independent_engine then build_independent_tables() else last_note_end_ms = 0 end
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
        destroy_result_card()
        node_score = Module:Find("kb_osu_score")
        node_acc   = Module:Find("kb_osu_acc")
        node_combo = Module:Find("kb_osu_combo")
        node_ratio = Module:Find("kb_osu_ratio")
        node_jcnt_hdr = Module:Find("kb_osu_c0")
        node_jcnt = {}
        for i = 1, 6 do node_jcnt[i] = Module:Find("kb_osu_c" .. i) end

        for i = 1, 6 do
            local jm = Module:Find("kb_osu_j" .. i)
            if jm then jm.X = -5000 end
        end

        active = get_bool_var("Osu 实时显示 (Acc/Score)", true)
        show_ratio = get_bool_var("显示彩黄比 (PF:GR)", true)
        show_jcnt = get_bool_var_any("显示 Osu 判定计数 (彩300~Miss)", "显示 Osu 判定计数 (MAX~Miss)", true)
        use_osu_combo = get_bool_var_any("Osu 连击替换原连击 (隐藏原连击)", "Osu 连击原地替换原连击 (隐藏原连击)", true)
        use_osu_judge6 = get_bool_var("Osu 6档判定显示 (保留原动画)", false)
        show_result_card = get_bool_var("结算页保留 Osu 成绩卡片", true)
        set_node_visible("score", node_score, active)
        set_node_visible("acc",   node_acc,   active)
        set_node_visible("combo", node_combo, active and use_osu_combo)
        set_node_visible("ratio", node_ratio, active and show_ratio)
        set_node_visible("jcnt0", node_jcnt_hdr, active and show_jcnt)
        for i = 1, 6 do set_node_visible("jcnt" .. i, node_jcnt[i], active and show_jcnt) end
        if not active then
            detach_visual_hooks()
            return
        end

        local od = tonumber(get_str_var("Osu OD (0.0-10.0)", "8.0")) or 8.0
        od = clamp(round1(od), 0, 10)
        if get_bool_var("自动读取 .osu 谱面 OD", true) then
            local chart_od = read_osu_chart_od()
            if chart_od then od = chart_od end
        end
        current_od = od

        is_score_v2 = get_bool_var("Osu Score v2", false)
        acc_weights = is_score_v2 and { 305, 300, 200, 100, 50, 0 } or { 300, 300, 200, 100, 50, 0 }
        W = build_windows(od, is_score_v2)
        W_OKP = -(W.ok + 1)

        local okMod, modBits = pcall(function() return Game:PlayMeta("mod") end)
        speed_factor = calc_speed_factor(okMod and modBits or 0)
        if speed_factor == 1.0 then
            local okSpd, metaSpd = pcall(function() return Game:PlayMeta("speed") end)
            if okSpd and type(metaSpd) == "number" and metaSpd > 0.1 and metaSpd <= 4.0 then
                speed_factor = metaSpd
            end
        end
        key_count = tonumber(Game:ChartInfo("Key")) or 4
        local chartN = tonumber(Game:ChartInfo("Note")) or 0

        local detected_tail, is_auto, loaded_notes = inspect_play_context(chartN)
        has_tail_judge = detected_tail
        chart_notes = loaded_notes
        use_independent_engine = (not is_auto) and (chart_notes ~= nil) and (#chart_notes > 0)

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
            local off = (e:Offset() or 0) / speed_factor
            local jr = judge_from_hit_event(r, off, nt, is_score_v2, 1.0)
            if jr then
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
        local off = (e:Offset() or 0) / speed_factor
        local jr
        if nt == 1 then
            jr = judge_from_hit_event(r, off, nt, is_score_v2, 1.0)
        elseif nt == 2 then
            local eff_it = (input_type == 0) and ((lane[1] == 0) and 1 or 3) or input_type
            if is_score_v2 then
                if eff_it == 1 and r >= 1 and r <= 3 then
                    jr = judge_from_hit_event(r, off, nt, true, 1.0)
                    ln_state[hitx] = { 1, 0, false, false }
                elseif eff_it == 1 and r == 4 then
                    if lane[1] == 1 then
                        jr = 6; ln_state[hitx] = { 0, 0, false, false }
                        if COUNT_LN_TAIL_AS_NOTE then notes_count = notes_count + 1; max_combo_coeff = max_combo_coeff_at(notes_count) end
                    else
                        jr = judge_from_hit_event(r, off, nt, true, 1.0)
                        ln_state[hitx] = { 1, 0, false, false }
                    end
                elseif eff_it == 3 and r >= 1 and r <= 3 then
                    jr = judge_from_hit_event(r, off, nt, true, 1.5)
                    if jr == 5 then tail_early_bad = true end
                    ln_state[hitx] = { 0, 0, false, false }
                    if COUNT_LN_TAIL_AS_NOTE then notes_count = notes_count + 1; max_combo_coeff = max_combo_coeff_at(notes_count) end
                elseif eff_it == 3 and r == 4 then
                    if lane[1] == 0 then
                        jr = 6; ln_state[hitx] = { 1, 0, false, false }
                    else
                        jr = judge_from_hit_event(r, off, nt, true, 1.5)
                        if jr == 5 then tail_early_bad = true end
                        ln_state[hitx] = { 0, 0, false, false }
                        if COUNT_LN_TAIL_AS_NOTE then notes_count = notes_count + 1; max_combo_coeff = max_combo_coeff_at(notes_count) end
                    end
                end
            else
                if eff_it == 1 and r >= 1 and r <= 3 then
                    local head_jr = judge_from_hit_event(r, off, nt, false, 1.0)
                    if head_jr then trigger_judge_anim(head_jr) end
                    if off > W.miss then ln_state[hitx] = { 1, W_OKP, true, false }
                    elseif -off > W.ok then ln_state[hitx] = { 1, W_OKP, false, false }
                    else ln_state[hitx] = { 1, off, false, true } end
                    if head_jr and head_jr <= 5 then set_osu_combo(osu_combo + 1)
                    elseif head_jr == 6 and (not ln_state[hitx][3]) then set_osu_combo(0) end
                elseif eff_it == 1 and r == 4 then
                    if lane[1] == 1 then
                        jr = judge_v1_ln(lane[2], W_OKP, lane[4]); ln_state[hitx] = { 0, 0, false, false }
                    else
                        local head_jr = judge_from_hit_event(r, off, nt, false, 1.0)
                        if head_jr then trigger_judge_anim(head_jr) end
                        if off < 0 then ln_state[hitx] = { 1, W_OKP, false, false }
                        elseif off > W.miss then ln_state[hitx] = { 1, W_OKP, true, false }
                        else ln_state[hitx] = { 1, off, false, true } end
                        if head_jr and head_jr <= 5 then set_osu_combo(osu_combo + 1)
                        elseif head_jr == 6 and (not ln_state[hitx][3]) then set_osu_combo(0) end
                    end
                elseif eff_it == 3 and r >= 1 and r <= 3 then
                    jr = judge_v1_ln(lane[2], (-off > W.ok) and W_OKP or off, true)
                    ln_state[hitx] = { 0, 0, false, false }
                elseif eff_it == 3 and r == 4 then
                    if lane[1] == 0 then
                        trigger_judge_anim(6); set_osu_combo(0); ln_state[hitx] = { 1, W_OKP, false, false }
                    else
                        jr = judge_v1_ln(lane[2], (off < 0) and W_OKP or off, (off >= 0) or lane[4])
                        ln_state[hitx] = { 0, 0, false, false }
                    end
                end
            end
        end
        if jr then apply_grade(jr, false) end
    end

    function Init(...)
        if prevInit then prevInit(...) end
        local ok, err = pcall(init_sim)
        if not ok then Game:Log("KeyBridge OsuSim Init: " .. tostring(err)) end
    end

    function OnRetry(...)
        if prevRetry then prevRetry(...) end
        destroy_result_card()
        if active then
            pcall(reset_state)
            if use_osu_combo then rehide_native_combos() end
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
                local now_ms = Game:Time()
                ind_advance(now_ms)
                if typ == 1 then ind_press(col, now_ms)
                elseif typ == 3 then ind_release(col, now_ms) end
            end
        end
    end

    function Update(...)
        if prevUpdate then prevUpdate(...) end
        if not active then return end
        if use_independent_engine and dl_ptr <= dl_len then
            ind_advance(Game:Time())
        end
        if combo_dirty or hud_dirty then flush_hud(false) end
        if judge_anim_active or combo_anim_active then tick_visual_anim() end
    end

    function OnHit(...)
        if prevHit then prevHit(...) end
        if not active then return end
        if not use_independent_engine then
            local ok, err = pcall(handle_hit_fallback)
            if not ok then Game:Log("KeyBridge OsuSim Hit: " .. tostring(err)) end
        end
    end

    function OnFinish(...)
        pcall(spawn_result_card)
        active = false
        use_independent_engine = false
        detach_visual_hooks()
        node_score, node_acc, node_combo, node_ratio, node_jcnt_hdr = nil, nil, nil, nil, nil
        node_jcnt = {}
        saved_x, ln_state, chart_notes = {}, {}, nil
        lanes_idx, lanes_st, active_holds, obj_spans = {}, {}, {}, {}
        dl_time, dl_kind, dl_idx = {}, {}, {}
        if prevFinish then return prevFinish(...) end
    end
end
