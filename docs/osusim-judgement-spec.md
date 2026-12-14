# Malody V 实时 osu!mania 判定模拟（OsuSim）完整规格说明书（v2.1.2）

- **对应源码**：`src/OsuSim.lua`（内嵌注入到 Malody V 皮肤脚本）、`src/OsuSim.cs`、`src/LnCutStandalone.lua`、`src/LnCutAdjust.cs`
- **逻辑来源**：基于 **Anson_98** 的 `OsuJudge.lua` 与 `MalodyOsuCounter`（独立 Note-Lock 状态机）思路重构，并结合 osu!wiki 与 `ppy/osu`（`ManiaHitWindows.cs`、`OrderedHitPolicy.cs`、`DrawableHoldNoteTail.cs`、`HitCircleManiaLong.cs`、`ManiaScoreProcessor.cs`、`ManiaDifficultyCalculator.cs`）官方源码规则实现
- **文档目的**：完整记录当前版本下 **三种计分规则（`Score v1` / `Score v2` / `osu!lazer`）× 尾判开关（`尾判关` / `尾判开`）** 的判定窗口、计分/Acc/连击算法、状态机流转、Malody 各类偏移联动、80 格队列判定条、独立 6 档判定、永久结算卡片及 PC/Android/iOS 三端兼容机制。

---

## 一、总体架构与模式检测

### 1.1 双引擎路由（`Init` 自动选择）

在 `Init()` 阶段一次性通过反射检查 `ChartPlayer.SourcePlayInfo` 与 `ChartPlayer.Processor`（游玩期间零反射、零 GC）：

| 引擎 | 触发条件 | 原理 |
|---|---|---|
| **独立 Note-Lock 状态机**（主力） | 人类游玩 / 回放（`PlayByType` 非 `Marlo`）且成功读取到应用 Mod 后的完整音符队列 `chart_notes` | 完全绕开 Malody Judge E 窗口裁剪：按 `OnInput(press/release)` + `Update(Game:Time())` 独立完成每轨音符匹配（`OrderedHitPolicy`）、Note Lock、长条按压段追踪与超时过期（`O(1)` 均摊）。 |
| **`OnHit()` 回退引擎**（兜底） | AutoPlay（`Marlo`，不触发 `OnInput`）或极端情况下未能读取谱面音符列表 | 消费 Malody `Game:HitEvent()` 的 `(JudgeResult, Offset, NoteType, HitX)` 与逐轨 `ln_state` 推导 osu! 判定。 |
| **独立 Malody 判定条模式**（`barOnly`） | 皮肤变量 `Osu 实时显示 = false` 且 `显示实时判定条 = true` | 不启动 Osu 计分/连击/判定图/结算卡；自动读取游戏 `JudgeLevel`（A–E）与倍速，按 Malody 原生 3 档色带（`BEST / COOL / GOOD`）在顶层 Canvas 实时显示打击偏移。 |

> **说明**：下文第 3～6 节默认以人类实际游玩走的主力**独立 Note-Lock 状态机**为准，并在第 7、8 节注明 `OnHit()` 回退引擎的对应行为与差异。

### 1.2 自动检测项

1. **尾判开关 (`has_tail_judge`)**：
   - 开局 `Init()` 自动读取 `ChartPlayer.SourcePlayInfo` 中 Turbo 配置对象的 `JudgeAtEnd` 布尔字段（同时支持字段名匹配与 `4 Bool + 2 Single + 1 Int32` 结构特征匹配，IL2CPP 混淆构建亦可识别，无需手动切换皮肤变量）。
   - `OnHit()` 回退引擎还会做动态兜底：若收到 `JudgeResult == 6`（长条持续判定）或人类抬手（`input_type == 3`）触发了 `NoteType == 2` 的 `1~3` 判定，会自动将 `has_tail_judge` 置为 `true` 并刷新右上角状态标识。
2. **OD 来源 (`current_od`)**：
   - 默认取皮肤变量 `Osu OD (0.0-10.0)`（四舍五入保留 1 位小数，限幅 `[0.0, 10.0]`，默认 `8.0`）。
   - 若开启 `自动读取 .osu 谱面 OD`，会尝试按 `Artist - Title (Creator) [Version].osu` 读取 `[Difficulty]` 下的 `OverallDifficulty` 覆盖默认 OD，并同样做**四舍五入保留 1 位小数 + 限幅 `[0.0, 10.0]`**（`< 0.0` 强制钳位为 `0.0`，`> 10.0` 强制钳位为 `10.0`；仅非数字/解析失败时回退到默认 OD）。
3. **倍速 Mod / Turbo 两位小数精确倍速 (`speed_factor`)**：
   - 优先直接读取 `Game:PlayMeta("speed")`（经 Malody V 实机验证，该纯官方 API 直接返回引擎实际生效的浮点倍速 `SourcePlayInfo.tzx`）：
     - 自动支持 **Turbo 自定义两位小数精确倍速**（如 `0.83x`、`1.15x`、`1.37x` 等 `(0.1, 4.0]` 任意倍率），并且与 Malody V 引擎完全一致——**开启 Turbo 时自动覆盖常规 Rush/Dash/Slow Mod 位**（即使勾选了 Rush，Turbo 设为 `1.00x` 或 `1.37x` 仍严格按 Turbo 生效）；
     - 未开 Turbo 时自动返回常规倍速 Mod（Rush `1.5x` / Dash `1.2x` / Slow `0.8x` / 默认 `1.0x`）；
     - 对读取值做 `round4`（`floor(spd * 10000 + 0.5) / 10000`）剥离 C# `Single` 转 Lua `Double` 的精度尾差（如 `1.15f = 1.149999976... → 1.15`）。
   - 仅当旧环境 `PlayMeta("speed")` 不可用或超出 `(0.1, 4.0]` 时，才回退解析 `Game:PlayMeta("mod")` 位掩码（`bit 32` Rush → `1.5`、`bit 16` Dash → `1.2`、`bit 256` Slow → `0.8`）。
   - **时间换算原则（对齐 `osu!lazer` `ManiaHitWindows.cs:148-163`）**：Malody 的 `Game:Time()`、音符 `st / en` 和 `Offset()` 均以**谱面时间（song ms）**计量；脚本直接按 lazer 官方公式在谱面时间上构建判定窗：
     - 谱面时间判定窗：`W = floor(raw_window * speed_factor + 1e-6) + 0.5`（**先乘倍速再向下取整 `+ 0.5`**，`+1e-6` 消除 IEEE-754 浮点如 `100 * 1.15 = 114.99999999999999` 的 `-1ms` 误截断）
     - 打击偏移：`off_song = note_time_ms - now_ms`（**正数 = 早打 Early，负数 = 晚打 Late**），直接连续浮点比较 `|off_song| <= W`
     - 过期截止时刻（谱面时间）：`deadline = target_ms + W.ok`（与判定窗严格同边界，彻底消除 `0.5ms` 临界缝隙）
4. **Malody V 五时钟架构、偏移联动与 3 击时钟自校准 (`mob.clockBias`)**：
   - **打击/全局偏移（`hit_dis`）与单谱面偏移（`ChartOffset`）**：经反编译核实，Malody V 内部维护五条时钟（`AudioTime`、`ChartTime`、`JudgeTime = Game:Time()`、`DisplayTime`、`DisplayY`），其中 `hit_dis` 与 `ChartOffset` 已直接折叠进 `Game:Time()`（`JudgeTime`），OsuSim 独立状态机天然继承，无需单独重调偏移。
   - **3 击零反射时钟自校准（`mob.clockBias`）**：当独立引擎运行时，每次按下记录原始 `raw_press_t = Game:Time()`，收到对应 `OnHit` 非 MISS 命中时计算 `cal_t = e:NoteTime() - e:Offset()` 与 `sample = cal_t - raw_press_t`。该公式数学上严格分离了「玩家自身早晚打习惯」与「Malody 底层判定时钟偏差」：
     - 若无额外偏移（即使玩家刻意每键晚打 50ms），`cal_t = NoteTime - (-50) = raw_press_t`，`sample = 0`，绝不误偏移；
     - 若特定平台（如部分移动端音频延迟路径）存在固定时钟差，连续 3 击采样极差 `<= 6ms` 且中位数 `|med| >= 5ms` 时自动锁定 `mob.clockBias = med`，后续 `now_song = Game:Time() + mob.clockBias` 实现 `0ms` 对齐（`OnRetry` 保留已锁定偏移，`Init` 新局重置）。
   - **图像偏移（`Config_GraphOffset` / 视觉偏移）**：按 Malody V 原生机制仅平移 `DisplayTime` / `DisplayY`（音符视觉位置），不改变判定时钟 `Game:Time()` 与判定窗口，与 Malody V 原生判定完全同步；投机取巧（脚本版与九宫格零脚本版）均直接跟随音符渲染位置生效。

---

## 二、通用基础规则

### 2.1 6 档判定窗口（`build_windows`）

对齐 `ppy/osu` `ManiaHitWindows.cs:148-163`：先将各档原始窗口乘以倍速 `speed_factor`，再做 `floor(...) + 0.5`（单位：谱面时间 song ms）：

| 档位 (`jr`) | 名称 | Score v1 原始窗口 `raw` (ms) | Score v2 / osu!lazer 原始窗口 `raw` (ms) | OD 8.0 `1.0x` (v1 / v2·lazer) | OD 10.0 `1.0x` (v1 / v2·lazer) | OD 10.0 `1.5x` Rush (v2·lazer song ms) |
|---|---|---|---|---|---|---|
| `1` | 彩300 (MAX / PF) | `16` | `OD <= 5`: `22.4 - 0.6*OD`<br>`OD > 5`: `24.9 - 1.1*OD` | `16.5` / `16.5` (`floor(16.1)+0.5`) | `16.5` / `13.5` (`floor(13.9)+0.5`) | `20.5` (`floor(13.9*1.5)+0.5`) |
| `2` | 300 (GR) | `64 - 3*OD` | 同左 | `40.5` | `34.5` | `51.5` |
| `3` | 200 (GD) | `97 - 3*OD` | 同左 | `73.5` | `67.5` | `101.5` |
| `4` | 100 (OK) | `127 - 3*OD` | 同左 | `103.5` | `97.5` | `145.5` |
| `5` | 50 (MEH) | `151 - 3*OD` | 同左 | `127.5` | `121.5` | `181.5` |
| `6` | MISS | `188 - 3*OD` | 同左 | `164.5` | `158.5` | `237.5` |

### 2.2 连续浮点判定函数（`judge_offset_independent`）

给定谱面时间偏移 `offset`（正早负晚，song ms）、是否长条头 `is_hold_head`、是否 v2/lazer `is_v2`、窗口倍率 `scale`（通常 `1.0`，Score v2 / lazer 尾判为 `1.5`）：

1. 取连续绝对误差：`a = |offset|`（与 `HitWindows.ResultFor` 一致，不做二次四舍五入）。
2. 若 `a > W.miss * scale` → 返回 `nil`（未进窗口，忽略按压）。
3. 有效窗口：
   - `pf = W.perfect * scale * (1.2 若为 Score v1 长条头，否则 1.0)`
   - `gr = W.great   * scale * (1.1 若为 Score v1 长条头，否则 1.0)`
4. 顺序匹配（`<=`）：
   - `a <= pf` → `1`（彩300）
   - `a <= gr` → `2`（300）
   - `a <= W.good * scale` → `3`（200）
   - `a <= W.ok * scale` → `4`（100）
   - 若 `offset > 0`（早打）：
     - `a <= W.meh * scale` → `5`（50）
     - 否则（`W.meh * scale < a <= W.miss * scale`）→ `6`（早 MISS）
   - 若 `offset <= 0`（晚打且超出 `W.ok * scale`）→ 返回 `nil`（**无晚 50**；独立引擎因 `deadline` 严格等于 `W.ok * scale`，超时音符会先于按键被 `ind_advance` 过期判 MISS；Score v2 / lazer 尾判外层用 `or 6` 收口为尾 MISS）。

### 2.3 三种计分规则（`Score v1` / `Score v2` / `osu!lazer`）公式对比（`apply_grade`）

每次结算一个判定单位 `jr ∈ {1..6}` 时，`counts[jr] += 1`，总已结算数 `T = sum(counts)`：

| 指标 | Score v1 (stable) | Score v2 (stable) | osu!lazer（Classic 100 万封顶） |
|---|---|---|---|
| **皮肤变量 / CLI** | `v1` / `--osu-mode v1` | `v2` / `--osu-mode v2` | `lazer` / `--osu-mode lazer` |
| **Acc 权重 `acc_weights`** | `{300, 300, 200, 100, 50, 0}`<br>（彩300 与黄300 权重相同） | `{305, 300, 200, 100, 50, 0}`<br>（黄300 拉低 Acc：300/305 ≈ 98.36%） | `{305, 300, 200, 100, 50, 0}`<br>（同 Score v2） |
| **总物量 `N`** | `#chart_notes`（Tap = 1，LN = 1） | 独立引擎 `#chart_notes + ln_cnt`（Tap = 1，LN = 2） | 同 Score v2（Tap = 1，LN = 2） |
| **连击更新 `osu_combo`** | 单键 `jr ∈ [1,5]` → `combo + 1`，`jr == 6` → `0`<br>**长条 (LN)**：对齐 `osu!stable`（`1 + floor((End-Start)/100)`），面头命中 `+1`，按住期间每 **100ms** 谱面时间持续 `+1`（中途断条清 `0`，重接按住继续每 100ms `+1`；若断条/早打重接按住 `<100ms` 且尾区判 50 则补 `+1` 变为 `1`） | `jr ∈ [1,5]` → `combo + 1`，`jr == 6` → `0`（LN 仅面头 `+1` + 面尾 `+1`，无 100ms 持续涨连击）<br>**特例**：有尾判 `tail_early_bad == true` 时重置为 **`1`** | `jr ∈ [1,5]` → `combo + 1`，`jr == 6` → `0`（LN 仅面头 `+1` + 面尾 `+1`，无 100ms 持续涨连击）<br>**无** `tail_early_bad` 重置为 `1` 的怪癖 |
| **Score 计分公式** | `base = (500000 / N) * (v1_val[jr] / 320)`<br>`v1_val = {320, 300, 200, 100, 50, 0}`<br>`bonus = clamp(bonus + step[jr], 0, 100)`（初始 100）<br>`step = {+2, +1, -8, -24, -44, -100}`<br>`bonus_sc = (500000 / N) * (b_val[jr] * sqrt(bonus) / 320)`<br>`b_val = {32, 32, 16, 8, 4, 0}`<br>`score += base + bonus_sc`（全彩 300 = 1,000,000） | `w(c) = 0.5` (`c<=1`), `log4(c)` (`2<=c<=400`), `log4(400)` (`c>400`)<br>`combo_coeff += v2_val[jr] * w(osu_combo)`<br>`200000 * combo_coeff / max_combo_coeff + 800000 * Acc^(2+2*Acc) * (P/N)` | `min(1000000, 150000 * combo_coeff / max_combo_coeff + 850000 * Acc^(2+2*Acc) * (P/N))`<br>（**含倍速 Mod 亦严格封顶 1,000,000**） |

### 2.4 单轨按压匹配与 Note Lock 机制（`ind_press` / `ind_note_lock`）

1. **每次输入事件前先推进时钟**：`OnInput` 先调用 `ind_advance(now_ms)`，确保所有截止时刻 `< now_ms` 的过期事件先于本次按压/抬手结算。
2. **防重入**：`phys_down[col]` 为真时忽略重复 keydown；松手置 `false`。
3. **按官方 `OrderedHitPolicy` 定位候选物件**：对齐 `ppy/osu` `OrderedHitPolicy.cs:34-38`（*“前一个物件的窗口不可延伸到下一个物件的 StartTime 之后”*），从 `start_pos = max(1, bisect_right(lanes_st[col], now_ms) - 1)` 起扫描：
   - 计算 `off_song = n.st - now_ms`。
   - 若 `off_song > W.miss`（还未进入早 MISS 窗）→ 直接 `break`（空按不扣分、不断连）。
   - 若该物件是未完成长条：先按 `ppy/osu` `DrawableHoldNote.cs:319-323` 检查 **`now_ms <= n.en + W.ok`**（在 Score v2 / Lazer 的 1.5x 尾判晚宽容区 `(n.en + W.ok, n.en + 1.5*W.ok]` 内禁止新开始按住或补按，直接跳过）；满足条件则记录本次按压段 `obj_active_seq / obj_active_t` 并加入 `active_holds[col]`。若它的面头已判定过（`obj_head_jr[idx] ~= nil`，属于**长条漏头补按/中途重接**），执行 `goto continue_press`，允许这次按下继续向后匹配后续物件（与 osu!mania 一致）。
   - 否则调用 `judge_offset_independent(off_song, n.hold, is_score_v2, 1.0)` 得出 `jr`：
     - 若 `jr ~= 6`（非早 MISS），**先**触发 `ind_note_lock(col, pos, now_ms)`：将当前轨上位于 `pos` 之前、尚未完成且 `prev.en < target.st` 的物件强制判 MISS（Tap 判 MISS，未完成 LN 以 `forced_miss = true` 结束），**再**调用 `ind_judge_head(idx, jr, seq, off_song)` 结算当前音符（保证先破连再加本次命中连击、且判定图不被旧 MISS 覆盖）。
     - 命中一个物件面头后 `break`（单次按下最多判定一个新面头）。

---

## 三、模式一：无尾判 + Score v1

**适用场景**：Malody V 普通模式 / 未开启 Turbo 尾判（`has_tail_judge = false`），皮肤变量 `Osu 计分规则 = v1`。

### 3.1 计算规则

- **总物量 `N`**：`#chart_notes`（单键 1，长条 1）。
- **单键 (Tap)**：
  - 按下命中 → `judge_offset_independent(off_song, false, false, 1.0)` → 立即 `apply_grade(jr)`，标记 `obj_finished = true`。
  - 过期未按（`now_ms > n.st + W.ok`，`kind == 0`）→ 判 `MISS (6)`，立即 `apply_grade(6)`，标记完成。
- **长条 (LN)**（防止完全不管面尾，要求按住进入最低及格尾判区间 **`[n.en - W.meh, n.en + W.ok]`** 才按满判尾结算）：
  - **面头阶段 (`ind_judge_head`)**：按下命中 → `judge_offset_independent(off_song, true, false, 1.0)`（采用 Score v1 长条头倍率 `1.2x PF / 1.1x GR`），**暂不写 `counts[]`/Acc/Score、也不弹面头判定图**（对齐 `osu!stable` Score v1，整根长条只在最终结算时弹出唯一 1 次判定图），仅判定条打点并更新连击（`jr <= 5` → `combo + 1`，`jr == 6` → `combo = 0`）；同时按住期间每 **100ms** 谱面时间触发一次 Hold Tick 使 `combo + 1`（上限至 `n.en`，单根完整长条共贡献 `1 + floor((n.en - n.st) / 100)` 连击）。
  - **按住进入最低尾判区间 `[n.en - W.meh, n.en + W.ok]`**（包含投机取巧在区间内提前松手，或一路死按经过 `n.en` 在 `kind == 2` 立即结算，**无过按惩罚**）：
    - 连续按住不断且面头非 MISS（`obj_head_jr <= 5` 且 `contact.seq == obj_head_seq`）→ **尾差按 `0` 满判**，`fjr = judge_v1_ln(head_off, 0, true)`（等于面头档位，**此时弹出整根长条唯一的 1 次最终判定图**，且不再额外 `+1` 连击）。
    - **面头早打落入 `(W.meh, W.miss]`**（`obj_head_jr == 6`）、或漏头（含在 `(n.st + W.ok, n.en + W.ok]` 补按）、或中途断条重接（`contact.seq ~= obj_head_seq`），只要未被 Note Lock 且在 `[n.en - W.meh, n.en + W.ok]` 内有按住接触 → **直接判 `50 (MEH)` 并弹出该唯一判定图**（重接/早打后继续按住期间每 100ms 持续涨连击；若该段按住 `< 100ms` 未触发 tick，则尾区判 50 时补 `+1`）。
  - **提前松手太多（`now_ms < n.en - W.meh`）**：抬手瞬间立刻断连 `combo = 0`（**此时不弹判定图**），若后续未重接进 `[n.en - W.meh, n.en + W.ok]`，到 `n.en + W.ok`（`kind == 1`）或被同轨后续音符 Note Lock 时结算并弹出 **`MISS (6)`**。
  - **超短面条安全结算**：若 `n.en < n.st + W.ok` 且玩家在 `n.en` 之后才晚打命中面头（`now_ms ∈ [n.en, n.st + W.ok]`，数学上必满足 `now_ms < n.en + W.ok`），`kind == 2` 会先置 `obj_tail_due = true` 延迟，晚打面头命中瞬间即视为已在尾区内按住并立刻满判结算，无漏判/误判。

### 3.2 边界案例（以 OD 8.0, 1.0x 为例：`W.ok=103.5, W.meh=127.5, W.miss=164.5`）

| 边界场景 | 实际表现 |
|---|---|
| **1. 投机取巧微早松（距尾 `<= 127.5ms`，如 60px/120px 缩短）** | 落在 `[n.en - W.meh, n.en + W.ok]` 内，抬手即结算为尾差 `0` 满判，**不扣 Acc、不断连**。 |
| **2. 提前松手太多（距尾 `> 127.5ms`，如按一下就松）且不重接** | 抬手瞬间断连 `combo = 0`；无尾区按压接触，到期判 **`MISS (6)`**，防止白嫖长条。 |
| **3. 提前松手太多后中途重接并按进 `[n.en - 127.5, n.en + 103.5]`** | 断条瞬间破连归 `0`；重接按住期间每 100ms 持续 `+1` 连击（若重接按住 `<100ms` 则尾区判 50 时补 `+1` 变为 `1`），因 `contact.seq ~= obj_head_seq` **直接判 `50 (MEH)`**。 |
| **4. 长条一直死按不松（超过 `n.en + 103.5ms`）** | 面头命中 `+1` 后每 100ms 持续涨连击；到达 `n.en` 时 `kind == 2` 见仍在按住已立刻满判结束并停止涨连击，**无任何过按惩罚**，且绝不阻挡同轨后续音符。 |
| **5. 长条面头早打在 `+140ms`（落入 `(W.meh, W.miss]`）** | 面头瞬时判早 `MISS`（`combo = 0`）；若继续按住进入 `[n.en - 127.5, n.en + 103.5]`，按住经过本体期间每 100ms 涨连击，最终**直接判 `50 (MEH)`**；若在 `n.en - 127.5` 前就松手且不重接，最终判 **`MISS (6)`**。 |
| **6. 超短面条 `[1000, 1020]` 晚打在 `1080ms`（已过 `n.en`）** | `1020ms` 经过 `kind==2` 时因 `obj_head_jr == nil` 记下 `obj_tail_due = true`；`1080ms` 晚打命中面头（`-80ms` → 100）瞬间因已在尾区 `[892.5, 1123.5]` 内直接满判结算 **`100 (OK)`**，连击仅 **`+1`**（`20ms < 100ms`，无多余 `+1`）。若此时 `1075ms` 处同轨已有新音符 B，按 `OrderedHitPolicy` 会先 Note Lock 判 A `MISS`（归 `0`），再命中 B 彩300（`combo = 1`）。 |
| **7. 高频纵连（200 BPM 1/4 = 75ms 间隔）** | 音符 A 在 `5000ms`，音符 B 在 `5075ms`。玩家 `5080ms` 按下：按 `OrderedHitPolicy.cs`（`time < next.StartTime`），因 `5080 >= 5075`，A 的可打击窗口已被 B 截断；本次按下先触发 Note Lock 将未打的 A 强制判 **MISS**（归 `0`），再命中 **B**（`-5ms` → 彩300，连击变为 `1`）。 |
| **8. 全谱 100 个单键 + 50 个 500ms 长条，全彩 300** | 最终总判定数 `150`，`Combo = 100 + 50 × (1 + 5) = 400`（对齐 `osu!stable`），`Acc = 100.00%`，`Score = 1,000,000`。 |

---

## 四、模式二：无尾判 + Score v2 / osu!lazer

**适用场景**：Malody V 普通模式 / 未开启 Turbo 尾判（`has_tail_judge = false`），皮肤变量 `Osu 计分规则 = v2` 或 `lazer`。

### 4.1 计算规则

- **总物量 `N`**：
  - 独立状态机：`#chart_notes + ln_cnt`（单键 = 1，长条 = **2**，即面头 1 + 面尾 1）。
  - `OnHit()` 回退引擎：从 `ChartInfo("Note")` 起步，每打中一个 LN 动态将 `notes_count + 1` 并重算 `max_combo_coeff`。
- **单键 (Tap)**：
  - 按下命中 → `judge_offset_independent(off_song, false, true, 1.0)` → 立即 `apply_grade(jr)`。
  - 过期未按（`now_ms > n.st + W.ok`）→ 判 `MISS (6)`。
- **长条 (LN)**（要求按住进入 `1.5x` 最低及格尾判区间 **`[n.en - 1.5*W.meh, n.en + 1.5*W.ok]`** 才给满判尾 `彩300`）：
  - **面头判定**：按下命中 → `judge_offset_independent(off_song, true, true, 1.0)`（**无 1.2x/1.1x 加成**，与单键完全同窗）→ 立即 `apply_grade(jr, false)`（计第 1 判定、更新 Acc/Score/Combo）。
  - **按住进入 `[n.en - 1.5*W.meh, n.en + 1.5*W.ok]`**（含投机取巧在区间内早松、一直死按经过 `n.en` 在 `kind == 2` 立即结算、或超短面晚打命中）：
    - **无断条持续按进尾区**（`osu!lazer` 要求面头已命中且未断条；`Score v2 (stable)` 只要中途未松手断过条，即使漏头或早打 MISS 头后一路按到底）→ 静默给满分尾判 **`彩300 (1)`**（`is_auto_tail = true`，不覆盖屏幕判定图），**死按不松绝无过按惩罚**。
    - **触发封顶 50 的条件**：`Score v2 (stable)` 仅在**中途松手断条重接（`v1tk.broke == true`）**时面尾封顶判 **`50 (MEH)`**；`osu!lazer` 则在**漏头/早打 MISS 头或断条重接**时面尾均封顶判 **`50 (MEH)`**。
  - **提前松手落在 `(1.5*W.meh, 1.5*W.miss]`（尾早 MISS 窗）**：立即锁死面尾为 **`MISS (6)`**（不可再重接，与 Score v2 / Lazer 一致）。
  - **更早中途断条（`rel_off > 1.5*W.miss`）**：立刻断连 `combo = 0`，保持可重接直至 `n.en + 1.5*W.ok`（`kind == 1`）；未重接进尾区则判尾 **`MISS (6)`**，重接进尾区则判尾 **`50 (MEH)`**。

### 4.2 边界案例（以 OD 8.0, 1.0x 为例：`1.5*W.meh=191.25, 1.5*W.miss=246.75, 1.5*W.ok=155.25`）

| 边界场景 | 实际表现 |
|---|---|
| **1. 投机取巧早松（距尾 `<= 191.25ms`）或一直死按过 `n.en`** | 在最低尾判区间内或按住经过 `n.en`，立即结算满分尾判 **`彩300`**（头 +1 尾 +1 共 `+2` 连击），**无过按惩罚、无长条乱涨连击**。 |
| **2. 距尾 `+210ms` 早松（落入 `(191.25, 246.75]`）** | 落入尾早 MISS 区，立即锁死面尾 **`MISS (6)`**、断连且不可重接。 |
| **3. 距尾 `+400ms` 早松（`> 246.75ms`）且不重接 / 重接** | 抬手瞬间断连 `combo = 0`；不重接到 `n.en + 155.25` 判尾 **`MISS (6)`**；中途重接进尾区判尾 **`50 (MEH)`**。 |
| **4. 超短面条 `[1000, 1020]` 晚打面头在 `1080ms`** | `1020ms` 记下 `obj_tail_due = true`；`1080ms` 面头判 `100 (OK)` 后，因已在尾区 `[828.75, 1175.25]` 内立刻补发满分尾判 **`彩300`**，不漏判、不误判 MISS。 |
| **5. 超短面条 `[1000, 1020]` 完全不按** | `1103.5ms` 面头超时判 **`MISS`**；`1175.25ms` 面尾超时无按压接触再判 **`MISS`**（共 2 MISS）。 |
| **6. 漏了面头（或头早打 MISS）后按住一路不断进尾区** | 面头先判 **`MISS`**（`combo = 0`），因中途未松手断过条：<br>• **`Score v2 (stable)`**：无断条不触发封顶，面尾仍给满分 **`彩300`**；<br>• **`osu!lazer`**：因 `!Head.IsHit` 触发封顶，面尾判 **`50 (MEH)`**。 |
| **7. 面头 `+17ms` 且按住进尾区** | 面头判 `300`（`17 > 16.5`，Acc 降至 `300/305`），进尾区/过 `n.en` 后补发满分尾判 `彩300`，Acc 回升至 `99.18%`。 |
| **8. 全谱 100 单键 + 50 长条，全彩 300** | 最终总判定数 `100 + 50*2 = 200`，`Combo = 200`，`Acc = 100.00%`，`Score = 1,000,000`（`osu!lazer` 开倍速 Mod 亦严格封顶 1,000,000）。 |

---

## 开启尾判时的判定条

长条的面头和有效松手会分别留下刻度。Score v1 在松手时结算整根长条，Score v2 和 lazer 头尾分别结算。后两者的松手判定窗为普通窗口的 1.5 倍，判定条按该窗口归一化。自动补尾、没有实际松手时间的超时结算不补画正中刻度。单开判定条时只使用 V 上报的 BEST、COOL 和 GOOD 事件。

## 五、模式三：有尾判 + Score v1

**适用场景**：Malody V 开启 Turbo 尾判（`JudgeAtEnd = true`，自动识别 `has_tail_judge = true`），皮肤变量 `Osu 计分规则 = v1`。

### 5.1 计算规则

完全对齐 osu!wiki（`HitCircleManiaLong.cs#L235-L296`）的**头尾联合单次计分**模型：

- **总物量 `N`**：`#chart_notes`（单键 = 1，长条 = **1**；长条头尾合并只算 1 次 Acc/Score 判定）。
- **单键 (Tap)**：同模式一（标准 v1 窗口，立即结算）。
- **长条 (LN) 全生命周期**：
  1. **面头阶段 (`ind_judge_head`)**：
     - 按下命中 → `judge_offset_independent(off_song, true, false, 1.0)`（`1.2x PF / 1.1x GR`）。
     - **不调用 `apply_grade`、也不弹面头判定图**（对齐 `osu!stable` Score v1，整根长条仅在最终结算时弹出唯一 1 次判定图），仅记录 `obj_head_jr / obj_head_off / obj_head_seq`、判定条打点、更新连击（`jr <= 5` → `combo + 1`，`jr == 6` → `combo = 0`）。
     - 若面头超时未按（`now_ms > n.st + W.ok`，`kind == 0`）：记录 `obj_head_jr = 6`，`obj_head_off = -(W.ok + 1)`，`obj_head_seq = nil`，连击清 `0`；**长条保持未完成**（允许玩家中途补按重接）。
  2. **按压段记录 & 中途断条 (`ind_press` / `ind_release`)**：
     - 每次按下处于未完成 LN 的有效期内，记录按压区间 `{s = start_ms, e = end_ms, seq = press_seq}` 到 `obj_spans[idx]`。
     - **抬手时 (`ind_release`)**：
       - 计算 `rel_off = n.en - now_ms`（正早负晚，song ms）。
       - 若 `rel_off <= W.meh` 且 `-rel_off <= W.ok`（落在面尾判定窗 `[n.en - W.meh, n.en + W.ok]` 内）→ 立即调用 `ind_finish_hold(idx, now_ms, false, rel_off)` 结束长条并结算最终判定！
       - 若 `rel_off > W.meh`（早于面尾 50 窗即中途松手）→ **立即断连 `set_osu_combo(0)`**，但不结束长条，玩家仍可重接。
  3. **长条最终结算 (`ind_finish_hold`)**：
     - 触发途径：① 面尾窗内抬手；② 超时未松（`kind == 1`，`now_ms > n.en + W.ok`，此时 `release_off_real = nil`）；③ 被同轨后续音符 Note Lock 强制结束（`forced_miss = true`）。
     - 结算优先级：
       1. 若 `forced_miss == true` → 最终判 **`MISS (6)`**。
       2. 在 `obj_spans[idx]` 中查找是否至少有一段按压区间与 `[n.en - W.meh, n.en + W.ok]` 有交集（`contact`）：无任何接触 → 判 **`MISS (6)`**。
       3. 若面头漏了/早打 MISS（`obj_head_jr == 6`）或接触段不是面头那一次连续按压（`contact.seq ~= obj_head_seq`，即**中途松手又重接**）→ **直接判 `50 (MEH)`**！
       4. 若**从面头一路连续按住不断**：
          - 取有效尾差：`eff_tail_off = release_off_real`（窗内松手），或 `-(W.ok + 1)`（**一直死按超过 `n.en + W.ok`**）。
          - 代入联合判定公式 `judge_v1_ln(head_off, eff_tail_off, true)`（连续绝对值 `a_head = |head_off|`, `a_tail = |tail_off|`, `comb = a_head + a_tail`）：
            - 若 `tail_off > W.meh` → `6`（MISS）
            - 若 `a_head <= 1.2 * W.perfect` 且 `comb <= 2.4 * W.perfect` → **`1`（彩300）**
            - 若 `a_head <= 1.1 * W.great`   且 `comb <= 2.2 * W.great`   → **`2`（300）**
            - 若 `a_head <= W.good`          且 `comb <= 2 * W.good`      → **`3`（200）**
            - 若 `a_head <= W.ok`            且 `comb <= 2 * W.ok`        → **`4`（100）**
            - 否则（按住过）→ **`5`（50）**
     - 调用 `apply_grade(fjr, false, skip_inc)`：计入 `counts` / Acc / Score；连击由面头 `+1` 与按住期间每 100ms 持续 `+1`（`1 + floor((en-st)/100)`）驱动，仅在断条/漏头后短按 `<100ms` 判 50 时补 `+1`，`fjr == 6` 时归 `0`。

### 5.2 边界案例（以 OD 8.0, 1.0x 为例：`PF=16.5, GR=40.5, GD=73.5, OK=103.5, MEH=127.5, MISS=164.5`）

| 边界场景 | 推算与实际结果 |
|---|---|
| **1. 头极准（+2ms）+ 尾较偏（+36ms）** | `a_head=2 <= 19.8`, `comb = 38 <= 39.6` → 依然拿 **彩300**！（体现了 v1 头尾误差互补） |
| **2. 头偏（+20ms）+ 尾极准（0ms）** | `a_head=20 > 19.8`，尽管 `comb=20 <= 39.6`，但 `a_head` 先超限 → 降为 **300**（`20 <= 44.55` 且 `20 <= 89.1`）。 |
| **3. 一直死按不松（超过 `n.en + 103.5ms`）** | `kind == 1` 触发，`eff_tail_off = -104.5`（`a_tail = 104.5`）：<br>• 头准 `|head| <= 42.5ms`：`comb <= 147.0 = 2*73.5` → 判 **200 (GOOD)**<br>• 头一般 `42.5 < |head| <= 102.5ms`：`comb <= 207.0 = 2*103.5` → 判 **100 (OK)**<br>• 头极偏 `|head| > 102.5ms`（如 `103ms` 或早 50）→ 判 **50 (MEH)**<br>不会判 MISS，不会断连！（已获 Anson_98 确认正确） |
| **4. 接住面头（combo +1），中途早松（距尾 250ms > 127.5ms），不再重接** | 抬手瞬间 `rel_off=250 > 127.5` → 立刻断连 `combo = 0`；到 `n.en + 103.5ms` 无尾部接触段（`contact == nil`）→ 判 **MISS (6)**。 |
| **5. 接住面头，中途早松（距尾 250ms），之后重接并按到面尾松开** | 早松瞬间 `combo = 0`；重接按住期间每 100ms 持续 `+1`（`<100ms` 则尾区补 `+1`），面尾松开命中 `contact.seq ~= obj_head_seq` → **直接判 `50 (MEH)`**。 |
| **6. 漏了面头（不按），中途补按并一直按住过面尾** | 面头超时 `obj_head_jr = 6, combo = 0`；中途补按按住期间每 100ms 持续 `+1`（`<100ms` 则尾区补 `+1`），面尾松开或超时有接触段且 `obj_head_jr == 6` → **直接判 `50 (MEH)`**。 |
| **7. 面头准打（0ms），尾早松在 +120ms（`<= W.meh=127.5`）** | 落入面尾窗直接结束：`a_head=0, a_tail=120, comb=120 <= 147.0` → 判 **200 (GOOD)**，**不断连**（`combo` 继续 `+1`）。 |
| **8. 中途早松后直接按下一个同轨音符 B（`A.en < B.st`）** | 命中 B（非早 MISS）时触发 `ind_note_lock`，以 `forced_miss = true` 结束尚未过期的 A → A 判 **MISS**。 |

---

## 六、模式四：有尾判 + Score v2 / osu!lazer

**适用场景**：Malody V 开启 Turbo 尾判（`JudgeAtEnd = true`，自动识别 `has_tail_judge = true`），皮肤变量 `Osu 计分规则 = v2` 或 `lazer`。

### 6.1 计算规则

对齐 osu!mania Score v2 / Lazer（`DrawableHoldNoteTail.cs`）的**头尾独立二次计分 + 尾判 1.5 倍窗**模型：

- **总物量 `N`**：`#chart_notes + ln_cnt`（单键 = 1，长条 = **2**；面头与面尾各自独立记入 `counts[]`、Acc、Score 与 Combo）。
- **单键 (Tap)**：标准 v2 / lazer 窗口（OD 8 彩300 为 `16.5ms`，OD 10 彩300 为 `13.5ms`），立即结算。
- **长条 (LN) 全生命周期**：
  1. **面头阶段 (`ind_judge_head`)**：
     - 按下命中 → `judge_offset_independent(off_song, true, true, 1.0)`（**无 1.2x/1.1x 加成**，严格同单键窗口）→ **立即调用 `apply_grade(jr, false)`**（计第 1 个判定、更新 Acc/Score/Combo）。
     - 面头超时未按（`now_ms > n.st + W.ok`，`kind == 0`）→ 立即调用 `apply_grade(6, false)`（计面头 `MISS`，连击归 `0`）；长条仍未结束，允许中途补按重接。
  2. **面尾抬手判定 (`ind_release`)**：
     - 尾判放大系数 **`scale = 1.5`**，有效窗范围：
       - 早松结束上限：`early_lim = W.miss * 1.5`
       - 晚松结束上限：`late_lim  = W.ok * 1.5`
     - 若 `rel_off <= early_lim` 且 `-rel_off <= late_lim` → 调用 `ind_finish_hold(idx, now_ms, false, rel_off)` 立即结束长条并结算面尾！
     - 若 `rel_off > early_lim`（早于 `1.5 * W.miss` 中途松手）→ **立即断连 `set_osu_combo(0)`**，长条保留未结束状态，允许重接。
  3. **面尾最终结算 (`ind_finish_hold`)**：
     - 触发途径：① 尾判窗内松手；② **一直死按超过 `n.en + 1.5 * W.ok`**（`kind == 1`，`release_off_real = nil`）；③ Note Lock 强制结束（`forced_miss = true`）。
     - 结算逻辑：
       - 若 `forced_miss == true` 或 `release_off_real == nil`（**死按超时未松**）→ `tjr = 6`（**直接判尾 MISS**，与 Score v1 完全不同！）。
       - 若窗内松手：
         1. `tjr = judge_offset_independent(release_off_real, false, true, 1.5) or 6`
         2. **面尾封顶 50 检查（`Score v2 (stable)` vs `osu!lazer` 差异）**：
            - **`Score v2 (stable)`**：仅当中途松手断过条（`v1tk.broke == true`，即曾在距尾 `> 1.5*W.miss` 处松开过）且 `tjr < 5` 时，封顶压到 **`tjr = 5`（50 / MEH）**；若只是**漏了面头**或**头打在早 MISS 窗**，随后按住一路不断到面尾并精准松手，面尾仍可正常拿到 **`彩300 (1)`**（已获真机实测确认）。
            - **`osu!lazer`**：严格对齐官方 `DrawableHoldNoteTail.cs:65`（`!HoldNote.Head.IsHit || HoldNote.Body.HasHoldBreak`），凡是漏头/头早打 MISS 或中途松手断条，只要 `tjr < 5` 均封顶压到 **`tjr = 5`（50 / MEH）**。
         3. **Score v2 (stable) vs osu!lazer 连击差异**：
            - **`Score v2 (stable)`**：若最终 `tjr == 5`，置 `tail_early_bad = true` → 在 `apply_grade(5)` 中将连击**强制重置为 `1`**；
            - **`osu!lazer`**：**不**置 `tail_early_bad`，按正常 `combo + 1` 处理。
       - 调用 `apply_grade(tjr, false)`（计第 2 个判定，更新 Acc/Score/Combo）。

### 6.2 边界案例（以 OD 8.0, 1.0x 为例）

OD 8.0 `1.0x` 下 Score v2 / Lazer 面尾 `1.5x` 实际连续窗口（song ms；严格对齐 `ppy/osu` `DrawableHoldNoteTail.cs:56` 的 `timeOffset / 1.5 <= WindowFor(result)`，即先 `+0.5` 再 `*1.5`）：
- **彩300**：`<= 24.75ms`（`16.5 * 1.5`）
- **300**：`<= 60.75ms`（`40.5 * 1.5`）
- **200**：`<= 110.25ms`（`73.5 * 1.5`）
- **100**：`<= 155.25ms`（`103.5 * 1.5`）
- **50（仅早松）**：`+155.25ms ~ +191.25ms`（`127.5 * 1.5`）
- **早 MISS（仅早松）**：`+191.25ms ~ +246.75ms`（`164.5 * 1.5`）
- **晚超时 MISS**：超过 `-155.25ms`（死按不松直接 MISS，无晚 50）

| 边界场景 | 推算与实际结果 |
|---|---|
| **1. 一直死按不松（超过 `n.en + 155.25ms`）** | `kind == 1` 触发，`release_off_real = nil` → 判 **尾 MISS (6)**，连击归 `0`（即使面头打了彩300，面尾仍独立吃 MISS）。 |
| **2. 连续按住且当前连击 100，尾判早松在 +170ms（早 50）** | `155.25 < 170 <= 191.25` → `tjr = 5`：<br>• **stable Score v2**：`tail_early_bad = true`，连击从 `100` 重置为 **`1`**；<br>• **osu!lazer**：连击正常 `+1` 变为 **`101`**。 |
| **3. 连续按住，尾判早松在 +210ms（落在 `(191.25, 246.75]` 早 MISS 区）** | `210 <= early_lim (246.75)` → 立即结束长条并判 **尾 MISS (6)**，连击归 `0`，且**不可再重接**（已获 Anson_98 确认正确）。 |
| **4. 连续按住，中途早松在 +300ms（`> 246.75ms`），之后重接并在 0ms 松开** | +300ms 时 `rel_off > 246.75` → 立刻断连 `combo = 0` 并记为断条（`v1tk.broke = true`）；重接后 0ms 松开在 `Score v2 (stable)` 与 `osu!lazer` 下均封顶为 **50 (MEH)**，连击变为 `1`。 |
| **5. 漏了面头（或头打在早 MISS 窗）后按住一路不断，并在 0ms 精准松开** | 面头先吃 1 个 **MISS**（`combo = 0`），因中途未松手断过条：<br>• **`Score v2 (stable)`**：面尾正常拿到 **彩300 (1)**（整根长条贡献 1 MISS + 1 彩300，已实测对齐）；<br>• **`osu!lazer`**：因 `!Head.IsHit` 触发官方封顶 → 面尾判 **50 (MEH)**（整根长条贡献 1 MISS + 1 个 50）。 |
| **6. 漏了面头，且完全不按** | 面头超时吃 1 个 **MISS**；到 `n.en + 155.25ms` 面尾超时再吃 1 个 **MISS**（整根长条共 2 MISS）。 |
| **7. 面头 +17ms，面尾 +24ms（连续按住）** | 面头无加成：`17 > 16.5` → 判 **300**；面尾 1.5x：`24 <= 24.75` → 判 **彩300**。头尾互不干扰。 |
| **8. 面头 0ms，面尾晚松 -155ms vs -156ms** | `-155ms`（`<= 155.25`）→ 判 **100 (OK)**，连击 `+1`；`-156ms` → 晚于 `deadline (n.en + 155.25)`，`kind == 1` 已先触发判 **MISS**。 |

---

## 七、横向速查对比表

| 维度 | 无尾判 v1 | 无尾判 v2 / lazer | 有尾判 v1 | 有尾判 v2 / lazer |
|---|---|---|---|---|
| **总物量 `N`** | `Tap + LN` | `Tap + 2*LN` | `Tap + LN` | `Tap + 2*LN` |
| **Acc 权重（彩300:300）** | `300 : 300` | `305 : 300` | `300 : 300` | `305 : 300` |
| **Score 构成** | `500k base + 500k bonus` | v2: `200k+800k`<br>lazer: `150k+850k`（100w封顶） | `500k base + 500k bonus` | v2: `200k+800k`<br>lazer: `150k+850k`（100w封顶） |
| **LN 面头窗口** | `1.2x PF / 1.1x GR` | 标准 v2（无加成） | `1.2x PF / 1.1x GR` | 标准 v2（无加成） |
| **LN 面头是否计入 counts/Acc/Score** | 否（不弹图，只改连击+100ms tick；尾区/到期统一结算并唯一弹 1 次判定图） | 是（第 1 次结算并弹头图） | 否（不弹图，只改连击+100ms tick；最终结算唯一弹 1 次判定图） | 是（第 1 次结算并弹头图） |
| **LN 最低尾区要求 / 中途早松** | 需按进 `[en-MEH, en+OK]` 才按尾差 0 满判；更早松手断连，不重接判 MISS | 需按进 `[en-1.5*MEH, en+1.5*OK]` 才给满判彩300；进 `(1.5*MEH, 1.5*MISS]` 直接锁尾 MISS；更早断连不重接判 MISS | 立刻断连 `combo=0`，可重接 | 超 `1.5*MISS` 立刻 `combo=0` 可重接；进 `(1.5*MEH, 1.5*MISS]` 直接锁尾 MISS |
| **LN 中途断条重接进尾区** | 直接判 **50**（重接每 100ms 涨连击，`<100ms` 补 `+1`） | 面尾封顶判 **50** | 直接判 **50**（重接每 100ms 涨连击，`<100ms` 补 `+1`） | 封顶判 **50**（stable v2 重置 `combo=1`，lazer 正常 `+1`；落早 MISS/超时仍判 MISS） |
| **LN 漏头 / 头早打 MISS 后一路按住不断进尾区** | 直接判 **50**（本体每 100ms 涨连击，`<100ms` 补 `+1`） | **stable v2**：给满判 **彩300**<br>**lazer**：封顶判 **50** | 直接判 **50**（本体每 100ms 涨连击，`<100ms` 补 `+1`） | **stable v2**：正常按尾差判（精准可拿 **彩300**）<br>**lazer**：`!Head.IsHit` 封顶判 **50** |
| **LN 一直死按不松超时** | 到 `n.en` 立即按尾差 0 满判（无过按惩罚） | 到 `n.en` 立即给满判彩300（无过按惩罚） | 按 `tail_err = -(OK+1)` 代入联合公式（头准给 200/100，最差 50，不断连） | 直接判 **尾 MISS**（`combo=0`） |
| **LN 尾判早 50 连击表现** | 不断连（保留按住期间 100ms tick） | 正常 `+1` | 不断连（保留按住期间 100ms tick） | stable v2 **`tail_early_bad` 重置 `combo = 1`**；lazer 正常 `+1` |
| **全接一根 LN 连击增量** | `1 + floor((en-st)/100)`（每 100ms tick，对齐 stable） | `+2`（头 +1，尾满判 +1） | `1 + floor((en-st)/100)`（每 100ms tick，对齐 stable） | `+2`（头 +1，尾 +1） |
| **单键/LN 漏打不按计 MISS 数** | 1 MISS | Tap 1 / LN 2 MISS | 1 MISS | Tap 1 / LN 2 MISS |

---

## 八、全部核对结论与边界清单

以下 11 点汇总了逐行审计 `src/OsuSim.lua`、对照 `ppy/osu` 官方源码、结合真机实测并与原作者 **Anson_98** 核对确认的全部结论：

1. **【已确认】有尾判 Score v2 / Lazer 早松落入 `(1.5*W.meh, 1.5*W.miss]` 立即锁死尾 MISS**
   - 原作者 **Anson_98** 已确认：落入该区间松手应**立刻判尾 MISS 且不可重接**，当前实现正确。
2. **【已确认】无尾判 Score v1 / v2 / Lazer 最低尾判区间防白嫖 + v1 早打 `(W.meh, W.miss]` 保底 50 + 超短面保护**
   - 无尾判模式要求按住进入最低及格尾区（v1 为 `[n.en - W.meh, n.en + W.ok]`，v2 / lazer 为 `[n.en - 1.5*W.meh, n.en + 1.5*W.ok]`）才按满判尾结算；提前松手过多未重接判 **MISS**；死按过 `n.en` 或超短面晚打命中仍立即满判无惩罚。
   - 无尾判 v1 下，LN 面头早打 `(W.meh, W.miss]` 若在 `[n.en - W.meh, n.en + W.ok]` 内有按住接触，最终判 **`50 (MEH)`**；否则判 **`MISS (6)`**。
3. **【已确认】有尾判 Score v1 死按不松超过 `n.en + W.ok` 的替代尾差 `W_OKP = -(W.ok + 1)`**
   - 原作者 **Anson_98** 已确认：死按超时将尾差视为 `W.ok + 1` 代入 `a_head + a_tail` 联合判定（OD 8 头准给 200、不破连）是正确的。
4. **【已对齐】高频纵连按压归属（`ppy/osu` `OrderedHitPolicy.cs:34-38`）**
   - 已对齐官方源码 `time < next.StartTime`：采用 `start_pos = max(1, bisect_right(lanes_st[col], now_ms) - 1)`，当 A 在 `5000ms`、B 在 `5075ms` 时，`5080ms` 按下分配给 **B** 并触发 Note Lock 强制判 **A MISS**。
5. **【已消除】倍速取整顺序与外边界 `0.5ms` 浮点截断缝隙**
   - 统一采用 `osu!lazer` `ManiaHitWindows.cs:148-163` 的「先乘倍速再 `floor(...) + 0.5`」与连续浮点 `|offset_song| <= W`，并与 `deadline = target_ms + W.ok` 严格同边界，零 `0.5ms` 临界缝隙。
6. **【已对齐】`Score v2 (stable)` vs `osu!lazer` 漏头/早 MISS 头/断条面尾封顶 50 与 `tail_early_bad` 差异**
   - **`Score v2 (stable)`**（经真机实测确认）：**仅在长条按住后中途松手断条（`v1tk.broke == true`）**时才将面尾封顶压至 `50 (MEH)`；若只是漏了面头或头打在早 MISS 窗，随后按住一路不断并在面尾精准抬手，面尾仍可正常获得 **`彩300 (MAX)`**。此外，stable Score v2 下尾判得 50 时置 `tail_early_bad = true` 将连击重置为 `1`。
   - **`osu!lazer`**：严格对齐官方 `ppy/osu` `DrawableHoldNoteTail.cs:65`（`bool hasComboBreak = !HoldNote.Head.IsHit || HoldNote.Body.HasHoldBreak;`），漏头、头早打 MISS 与中途断条均将面尾封顶压至 `50 (MEH)`，且无 `tail_early_bad` 重置为 `1` 的怪癖。
7. **【已确认】Score v2 / Lazer 计分公式指数项 `acc ^ (2 + 2 * acc)`**
   - 已核对确认并直接比对 `ppy/osu` `ManiaScoreProcessor.cs:31`：`c_cap * combo_coeff / max_combo_coeff + a_cap * (acc ^ (2 + 2 * acc)) * (P / N)`（`stable v2`: `200k + 800k`，`osu!lazer`: `150k + 850k` 且 Classic 硬封顶 `1,000,000`）。
8. **【已对齐】Score v1 长条按住每 100ms 持续涨连击、单一弹窗时机 & `DrawableHoldNote` 晚窗禁按**
   - Score v1 对齐 `osu!stable` / `ManiaDifficultyCalculator.cs`（`1 + floor((End-Start)/100)`），面头命中 `+1` 后按住期间每 100ms 持续 `+1`；按下面头或中途早松**不弹判定图**，仅在整根长条最终完成时弹出唯一 1 次判定图（Score v2 / osu!lazer 保持「面头 `+1` 弹头图 + 面尾 `+1` 弹尾图」）。
   - 对齐 `ppy/osu` `DrawableHoldNote.cs:319-323`：允许在 `(n.st + W.ok, n.en + W.ok]` 内漏头补按，但禁止在 Score v2 / Lazer 的 `1.5x` 尾判晚宽容区 `(n.en + W.ok, n.en + 1.5*W.ok]` 内新开始按住。
   - `ind_press` 先触发 `ind_note_lock` 判漏同轨前序跳过音符，再结算当前命中音符，确保连击与判定图严格保序。
9. **【已升级】Malody 偏移联动、3 击时钟自校准与三端纯官方 API 兜底**
   - 全局打击偏移（`hit_dis`）与单谱面偏移自动生效，并具备 3 击无偏差时钟自校准；图像偏移按原生机制仅平移视觉落点。
   - 6 档判定、连击替换与判定条全面支持无 `CS` 纯官方 API 回退路径，PC / Android / iOS 均可平稳运行。
10. **【已优化】高密面条段 xLua 零分配与 60Hz 判定条批量刷新**
    - 每个输入只写当前刻度。新输入后的批量刷新间隔至少 16 ms，仅淡出时至少 33 ms。最后一条刻度过期后停止刷新。
    - 配套转换器运行时脚本（`LanePaths.lua` / `HoldQuads.lua` / `ProjectedCaps.lua` / `HoldTiles.lua` / `NoteBehavior.lua` / `DotGauges.lua`）全面完成零装箱改造与对象池按需同步（`notePool.sync`），彻底消除 2D/3D 斜轨高密长条段的频繁 Full GC 停顿。
11. **【已知兜底差异】AutoPlay（`Marlo`）与无 `CS` 回退路径**
    - 当 `PlayByType == Marlo`（不触发 `OnInput`）或极端沙箱无法读取谱面音符列表时自动走 `OnHit()` 回退引擎；有 `CS` 的人类正常游玩全部走独立 Note-Lock 状态机。

---

## 九、皮肤内可调变量、视觉组件与性能机制

### 9.1 游戏内「// 皮肤变量」清单

| 游戏内「// 皮肤变量」 | 默认值 | 说明 |
|---|---|---|
| `Osu 实时显示 (Acc/Score)` | `true`（单开判定条时为 `false`） | Osu 模拟总开关；关闭且开启「显示实时判定条」时自动进入独立 Malody 3 档判定条模式 |
| `Osu OD (0.0-10.0)` | `8.0` | 未命中 `.osu` 文件时的默认 OD |
| `自动读取 .osu 谱面 OD` | `true` | 优先解析同谱面 `.osu` 的 `OverallDifficulty` |
| `Osu 计分规则 (v1/v2/lazer)` | `v1` | 切换 `Score v1` / `Score v2 (200k+800k)` / `osu!lazer (150k+850k, 100万封顶)`（兼容旧皮肤 `Osu Score v2` 开关） |
| `显示彩黄比 (PF:GR)` | `true` | 显示 `MA x.xx`（`彩300 / 300`） |
| `显示 Osu 判定计数 (彩300~Miss)` | `true` | 右侧实时显示当前模式（如 `OD8.0 Lazer · 尾判关`）及 6 档计数 |
| `Osu 连击替换原连击 (隐藏原连击)` | `true` | 开启时 `Init()` 隐藏原连击并原位显示精确 Osu 连击；关闭时保留原连击 |
| `Osu 6档判定显示 (保留原动画)` | `false` | 精准隐藏原皮 `Usage=7 / Kind=4800 / judge*`（绝不误碰 `press-*` 按键光效），直接驱动等比尺寸（`6.8%` 屏高）的独立 `kb_osu_j1..6` 模块做弹入/砸落动画（125Hz 节流、零 `Camera.onPreCull` 负担），内置 6 套判定图预设（`default / otya / laba / plumbum / cowson / genshin`）且支持导入任意 `.osk` / 皮肤目录替换 |
| `结算页保留 Osu 成绩卡片` | `true` | 自然完曲进入结算页时在左上角**常驻显示** Osu 成绩卡片（顶部附带曲名与谱面难度名 `[Version]`）；纯 C# 点击卡片关闭，或重开/开始下一局时自动清除，中途退出绝不弹出 |
| `显示实时判定条 (Hit Error Bar)` | 随配置 | 保留最近 80 次命中，每条刻度全亮 1.2 秒后线性淡出 2.8 秒。按实际时间计时，容量满时覆盖最早的命中。菱形表示仍在队列中的有效偏差均值。开启 osu! 计分用五档 OD 色带，单开则用 Malody 三档色带。 |
| `实时判定条缩放 (%, 40-250)` | `100` | 实时调整判定条显示缩放百分比（`40%`–`250%`） |
| `投机取巧缩短 (px, 0=关闭)` | 转换设定 | 重写为零分配热路径（每帧仅 2 次纯 double `CalculateDeltaY` 采样 + 预分配常量 `Vector2`，千帧游玩零 `>=8ms` 卡顿）；面尾判定区内提前松手即消，远离判定区仍下落并兼容中途重接 |

### 9.2 三端（PC / Android / iOS）能力与回退对照

| 功能模块 | PC / 支持 `CS` 环境 | 纯官方 API 移动端回退（`CS` 不可用或被 IL2CPP 裁剪） |
|---|---|---|
| **Score / Acc / Ratio / 6 档计数** | 独立 Note-Lock 状态机 + 3 击偏移自校准 | `OnHit()` 回退引擎 + 纯官方 `Module.Text` 刷新 |
| **Osu 连击原地替换** | `FindObjectsOfType` + `Module:Find` 精准对齐隐藏原连击 | 纯 `Module:Find` 隐藏原连击并按原坐标对齐 |
| **6 档 Osu 判定图 + 动画** | 统一独立 `kb_osu_j1..6` 模块动画（三端完全一致） | 同左（仅依赖 `.X / .Y / .ScaleX / .ScaleY / .Alpha`） |
| **实时判定条（Hit Error Bar）** | 80 格独立 `ScreenSpaceOverlay` 顶层 Canvas（5 色/3 色彩色竖线） | 80 格双锚点自适应 FIFO 队列（`kb_hb_bg/r/avg/t1..80`）+ 滑动均值白菱形 |
| **结算页常驻卡片** | 独立 `DontDestroyOnLoad` Canvas，纯 C# 点击关闭 | 无 `CS` 时自动静默跳过，不报错 |
| **投机取巧（LN 缩短）** | `LnCutStandalone.lua` / `LanePaths.lua` 零分配热路径 | 支持**九宫格零脚本原生缩短**（`ModuleParamImage.Slice` 按轨道逻辑宽 1:1 烘焙，零 Lua 零 CPU，三端原生生效） |

### 9.3 自动化验证覆盖

- **xLua 单元测试（`test_osusim_xlua.py`，19 项全绿）**：覆盖 `Score v1 / v2 / lazer`、有无尾判全组合、倍速取整、Turbo 两位小数精确倍速防截断、超短面条、`OrderedHitPolicy` 高频纵连、v1 长条 100ms 连击 tick 与单一弹窗时机、`DrawableHoldNote` `1.5x` 晚窗禁按、**`Score v2 (stable)` vs `osu!lazer` 漏头/早打 MISS 头/中途断条面尾封顶差异**、独立 Malody 判定条、纯 `CS = nil, xlua = nil` 移动端沙箱全流程、`hit_dis` 3 击自动校准防误触发校验，以及 `.osu` 负数/超限/多位小数 OD 钳位解析。
- **CLI 与生命周期验证（`tests/verify-osusim-end.py`）**：验证 CLI 参数、重注入保留、最后一音 MISS 结算、中途退出不弹卡片及清理完整性。
- **桌面 UI 与回环验证（`tests/DesktopCheck.cs`）**：验证 6 档判定图预设/导入预览、独立判定条、运行环境检测与同版本调整无损回环。
- **隔离 Malody V 实拍与压测**：验证 6K 并发 60 根高密长条压测（`maxDt 67.11ms → 17.30ms` 稳锁 60fps、Full GC `20 → 6`、Lua 波动 `3425KB → 610KB`、`LanePaths` 均值 `4.05ms → 0.90ms`）、3D 斜轨 `RhythmMaster-4K` 高密 4K 长条压测（Full GC `8 → 2`、Lua 波动 `5615KB → 966KB`）、240-LN 45° 3D 原生缩短零卡顿基准（`112.79ms → 5.15ms`），以及 16:9（`1920×1080`）与 4:3（`1440×1080`）双分辨率截屏对齐。
