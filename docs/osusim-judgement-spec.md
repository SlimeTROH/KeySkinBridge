# Malody V 实时 osu!mania 判定模拟（OsuSim）逻辑梳理与边界案例规格书

- **对应源码**：`src/OsuSim.lua`（内嵌注入到 Malody V 皮肤 `script.lua`）、`src/OsuSim.cs`
- **逻辑来源**：基于 **Anson_98** 的 `OsuJudge.lua` 与 `MalodyOsuCounter`（独立 Note-Lock 状态机）思路重构，并结合 osu!wiki 与 `ppy/osu` 判定规则实现
- **文档目的**：完整梳理 **无尾判 Score v1**、**无尾判 Score v2**、**有尾判 Score v1**、**有尾判 Score v2** 四种模式下的判定窗口、计分/Acc/连击算法、状态机流转及所有边界案例，便于逐项核对正确性。

---

## 一、总体架构与模式检测

### 1.1 双引擎路由（`Init` 自动选择）

在 `Init()` 阶段一次性通过反射检查 `ChartPlayer.SourcePlayInfo` 与 `ChartPlayer.Processor`（游玩期间零反射、零 GC）：

| 引擎 | 触发条件 | 原理 |
|---|---|---|
| **独立 Note-Lock 状态机**（主力） | 人类游玩 / 回放（`PlayByType` 非 `Marlo`）且成功读取到应用 Mod 后的完整音符队列 `chart_notes` | 完全绕开 Malody Judge E 窗口裁剪：按 `OnInput(press/release)` + `Update(Game:Time())` 独立完成每轨音符匹配、Note Lock、长条按压段追踪与超时过期（`O(1)` 均摊）。 |
| **`OnHit()` 回退引擎**（兜底） | AutoPlay（`Marlo`，不触发 `OnInput`）或极端情况下未能读取谱面音符列表 | 消费 Malody `Game:HitEvent()` 的 `(JudgeResult, Offset, NoteType, HitX)` 与逐轨 `ln_state` 推导 osu! 判定。 |

> **说明**：下文第 3～6 节默认以人类实际游玩走的主力**独立 Note-Lock 状态机**为准，并在各节及第 7 节注明 `OnHit()` 回退引擎的对应行为与差异。

### 1.2 自动检测项

1. **尾判开关 (`has_tail_judge`)**：
   - 自动读取 `ChartPlayer.SourcePlayInfo` 中 Turbo 配置对象的 `JudgeAtEnd` 布尔字段（无需手动切换皮肤变量）。
   - `OnHit()` 回退引擎还会做动态兜底：若收到 `JudgeResult == 6`（长条持续判定）或人类抬手（`input_type == 3`）触发了 `NoteType == 2` 的 `1~3` 判定，会自动将 `has_tail_judge` 置为 `true`。
2. **OD 来源 (`current_od`)**：
   - 默认取皮肤变量 `Osu OD (0.0-10.0)`（四舍五入保留 1 位小数，限幅 `[0.0, 10.0]`，默认 `8.0`）。
   - 若开启 `自动读取 .osu 谱面 OD`，会尝试按 `Artist - Title (Creator) [Version].osu` 读取 `[Difficulty]` 下的 `OverallDifficulty` 覆盖默认 OD。
3. **倍速 Mod (`speed_factor`)**：
   - 优先读取 `Game:PlayMeta("mod")` 位掩码：
     - `bit 32`（Rush）→ `1.5`
     - `bit 16`（Dash）→ `1.2`
     - `bit 256`（Slow）→ `0.8`
   - 若位掩码未命中倍速（仍为 `1.0`），再读取 `Game:PlayMeta("speed")`（处于 `(0.1, 4.0]` 时采纳，兼容 Turbo 自定义倍速）。
   - **时间换算原则**：Malody 的 `Game:Time()`、音符 `st / en` 和 `Offset()` 均以**谱面时间（song ms）**计量；判定窗口固定在**现实时间（real ms）**，与 osu! DT/HT 一致：
     - 实际判定偏移：`off_real = (note_time_ms - now_ms) / speed_factor`（**正数 = 早打 Early，负数 = 晚打 Late**）
     - 过期截止时刻（谱面时间）：`deadline_song = target_ms + window_real * speed_factor`

---

## 二、通用基础规则

### 2.1 6 档判定窗口（`build_windows`，`OsuSim.lua:34-46`）

所有窗口基准值均做向下取整 `floor()`：

| 档位 (`jr`) | 名称 | Score v1 基准窗口 (ms) | Score v2 基准窗口 (ms) | OD 8.0 (v1 / v2) | OD 10.0 (v1 / v2) |
|---|---|---|---|---|---|
| `1` | 彩300 (MAX / PF) | `16` | `OD <= 5`: `floor(22.4 - 0.6*OD)`<br>`OD > 5`: `floor(24.9 - 1.1*OD)` | `16` / `16` (`floor(16.1)`) | `16` / `13` (`floor(13.9)`) |
| `2` | 300 (GR) | `floor(64 - 3*OD)` | 同左 | `40` | `34` |
| `3` | 200 (GD) | `floor(97 - 3*OD)` | 同左 | `73` | `67` |
| `4` | 100 (OK) | `floor(127 - 3*OD)` | 同左 | `103` | `97` |
| `5` | 50 (MEH) | `floor(151 - 3*OD)` | 同左 | `127` | `121` |
| `6` | MISS | `floor(188 - 3*OD)` | 同左 | `164` | `158` |

### 2.2 偏移取整与单点判定函数（`judge_offset_independent`，`OsuSim.lua:582-598`）

给定实际偏移 `offset`（正早负晚）、是否长条头 `is_hold_head`、是否 v2 `is_v2`、窗口倍率 `scale`（通常 `1.0`，Score v2 尾判为 `1.5`）：

1. 取四舍五入整数绝对误差：`a = floor(|offset| + 0.5)`（等价于 `|offset| < W + 0.5ms` 命中 `<= W`）。
2. 若 `a > floor(W.miss * scale)` → 返回 `nil`（未进窗口，忽略按压）。
3. 有效窗口：
   - `pf = W.perfect * scale * (1.2 若为 Score v1 长条头，否则 1.0)`
   - `gr = W.great   * scale * (1.1 若为 Score v1 长条头，否则 1.0)`
4. 顺序匹配：
   - `a <= pf` → `1`（彩300）
   - `a <= gr` → `2`（300）
   - `a <= W.good * scale` → `3`（200）
   - `a <= W.ok * scale` → `4`（100）
   - 若 `offset > 0`（早打）：
     - `a <= W.meh * scale` → `5`（50）
     - 否则（`W.meh * scale < a <= floor(W.miss * scale)`）→ `6`（早 MISS）
   - 若 `offset <= 0`（晚打且超出 `W.ok * scale`）→ 返回 `nil`（**无晚 50**，超时由截止时刻统一判 MISS）。

### 2.3 Acc、Score 与 Combo 通用计算公式（`apply_grade`，`OsuSim.lua:650-700`）

每次结算一个判定单位 `jr ∈ {1..6}` 时，`counts[jr] += 1`，总已结算数 `T = sum(counts)`：

| 指标 | Score v1 | Score v2 |
|---|---|---|
| **Acc 权重** `acc_weights` | `{300, 300, 200, 100, 50, 0}`<br>`Acc = weighted / (300 * T)`<br>（彩300 与 300 权重相同） | `{305, 300, 200, 100, 50, 0}`<br>`Acc = weighted / (305 * T)`<br>（黄300 会拉低 Acc，300/305 ≈ 98.36%） |
| **总物量** `N` (`notes_count`) | `#chart_notes`<br>（Tap = 1，LN = 1） | 独立引擎：`#chart_notes + ln_cnt`<br>（Tap = 1，LN = 2，头尾各算 1 个单位）<br>回退引擎：`ChartInfo("Note")` 起步，每遇 LN 动态 `+1` |
| **连击更新** `osu_combo` | `jr ∈ [1,5]` → `combo + 1`<br>`jr == 6` → `0` | `jr ∈ [1,5]` → `combo + 1`<br>`jr == 6` → `0`<br>**特例**：若 `tail_early_bad == true` → 强制设为 **`1`**（见模式四） |
| **Score 计分** | `base = (500000 / N) * (v1_val[jr] / 320)`<br>`v1_val = {320, 300, 200, 100, 50, 0}`<br>`bonus = clamp(bonus + step[jr], 0, 100)`（初始 100）<br>`step = {+2, +1, -8, -24, -44, -100}`<br>`bonus_sc = (500000 / N) * (b_val[jr] * sqrt(bonus) / 320)`<br>`b_val = {32, 32, 16, 8, 4, 0}`<br>`score += base + bonus_sc`（全彩 300 = 1,000,000） | `P` = 已结算单位数 (`perfect_osu_combo`)<br>`v2_val = {300, 300, 200, 100, 50, 0}`<br>`w(c) = 0.5` (`c<=1`), `log4(c)` (`2<=c<=400`), `log4(400)` (`c>400`)<br>`combo_coeff += v2_val[jr] * w(osu_combo)`<br>`max_combo_coeff = 300 * sum_{k=1..N} w(k)`<br>`combo_sc = 200000 * combo_coeff / max_combo_coeff`<br>`acc_sc = 800000 * (Acc ^ (2 + 2 * Acc)) * (P / N)`<br>`score = combo_sc + acc_sc`（全彩 300 = 1,000,000） |

### 2.4 单轨按压匹配与 Note Lock 机制（`ind_press` / `ind_note_lock`，`OsuSim.lua:822-909`）

1. **每次输入事件前先推进时钟**：`OnInput` 先调用 `ind_advance(now_ms)`，确保所有截止时刻 `< now_ms` 的过期事件先于本次按压/抬手结算。
2. **防重入**：`phys_down[col]` 为真时忽略重复 keydown；松手置 `false`。
3. **从最早未完成物件扫描**：从 `first_unfinished[col]` 顺序往后遍历该轨音符（确保高频纵连不会跳过前一个仍可晚打的音符）：
   - 计算 `off_real = (n.st - now_ms) / speed_factor`。
   - 若 `off_real > W.miss`（还未进入早 MISS 窗）→ 直接 `break`（空按不扣分、不断连）。
   - 若该物件是**有尾判模式下的长条**：记录本次按压段 `obj_active_seq / obj_active_t` 并加入 `active_holds[col]`。若它的面头已判定过（`obj_head_jr[idx] ~= nil`，属于**长条中途重接**），执行 `goto continue_press`，允许这次按下继续向后匹配后续物件（与 osu!mania 一致）。
   - 否则调用 `judge_offset_independent(off_real, n.hold, is_score_v2, 1.0)` 得出 `jr`：
     - 判定面头 `ind_judge_head(idx, jr, seq, off_real)`。
     - 若 `jr ~= 6`（非早 MISS），触发 `ind_note_lock(col, pos, now_ms)`：将当前轨上位于 `pos` 之前、尚未完成且 `prev.en < target.st` 的物件强制判 MISS（Tap 判 MISS，未完成 LN 以 `forced_miss = true` 结束）。
     - 命中一个物件面头后 `break`（单次按下最多判定一个新面头）。

---

## 三、模式一：无尾判 + Score v1

**适用场景**：Malody V 普通模式 / 未开启 Turbo 尾判（`has_tail_judge = false`），皮肤变量 `Osu Score v2 = false`。

### 3.1 计算规则

- **总物量 `N`**：`#chart_notes`（单键 1，长条 1）。
- **单键 (Tap)**：
  - 按下命中 → `judge_offset_independent(off_real, false, false, 1.0)` → 立即 `apply_grade(jr)`，标记 `obj_finished = true`。
  - 过期未按（`now_ms > n.st + W.ok * speed_factor`，`kind == 0`）→ 判 `MISS (6)`，立即 `apply_grade(6)`，标记完成。
- **长条 (LN)**：
  - **面头判定**：按下命中 → `judge_offset_independent(off_real, true, false, 1.0)`（采用 Score v1 长条头倍率：`pf = 1.2 * W.perfect`，`gr = 1.1 * W.great`）→ **立即 `apply_grade(jr)` 并标记 `obj_finished = true`**。
  - **长条中途与面尾**：**无尾判、不跟踪抬手**（`ind_release` 直接返回）；不会再产生任何额外判定、加连击或扣分。
  - **漏头过期**（`now_ms > n.st + W.ok * speed_factor`）→ 判 `MISS (6)`，立即 `apply_grade(6)`，标记完成。
- **Acc / Score / Combo**：全部走 Score v1 公式；彩300 与黄300 同等 100% Acc，黄300 扣基础分（300/320）与 bonus 增量差异（+1 vs +2）。

### 3.2 边界案例（以 OD 8.0, 1.0x 为例）

| 边界场景 | 实际表现 |
|---|---|
| **1. 长条早松 / 点按即松（断条）** | 面头已结算，抬手完全不处理；**不扣 Acc、不扣分、不断连**（符合「无尾判默认尾判满分」的设计原则）。 |
| **2. 长条一直死按不松** | 面头已结算，超时后无任何尾判事件，**不惩罚**；且因为 `obj_finished = true`，后续同轨音符不受阻挡。 |
| **3. 长条面头打在 ±19ms** | Score v1 长条头 `pf = 16 * 1.2 = 19.2ms`，`floor(19 + 0.5) = 19 <= 19.2` → 判 **彩300**（比单键 ±16ms 宽松，等价于尾差 0ms 代入 v1 联合判定）。 |
| **4. 长条面头打在 ±44ms** | `gr = 40 * 1.1 = 44.0ms`，`44 <= 44.0` → 判 **300**（单键 ±44ms 会判 200）。 |
| **5. 长条面头早打在 +140ms** | 落在 `(W.meh=127, W.miss=164]` 区间 → `judge_offset_independent` 判 **MISS (6)**，断连且记 1 个 MISS（注意：与 `judge_v1_ln(140, 0, true)` 给 50 不同，见第 8 节待审项 #2）。 |
| **6. 晚打在 -103.4ms vs -103.6ms** | `deadline = n.st + 103.0`；在 `now_ms = n.st + 103.0` 之前按下且 `floor(|off|+0.5) <= 103` → 判 **100 (OK)**；超过 `n.st + 103.0` → `kind == 0` 先触发判 **MISS**，**不存在晚 50**。 |
| **7. 高频纵连（如 200 BPM 1/4 = 75ms 间隔）** | 音符 A 在 `5000ms`，音符 B 在 `5075ms`。玩家 `5080ms` 按下：A 尚未过期（`5080 <= 5103`），状态机从 `first_unfinished` 先命中 A（`-80ms` → **100**），不会跳过 A 去打 B。 |
| **8. 全谱 100 个单键 + 50 个长条，全彩 300** | 最终总判定数 `150`，`Combo = 150`，`Acc = 100.00%`，`Score = 1,000,000`。 |

---

## 四、模式二：无尾判 + Score v2

**适用场景**：Malody V 普通模式 / 未开启 Turbo 尾判（`has_tail_judge = false`），皮肤变量 `Osu Score v2 = true`。

### 4.1 计算规则

- **总物量 `N`**：
  - 独立状态机：`#chart_notes + ln_cnt`（单键 = 1，长条 = **2**，即面头 1 + 自动面尾 1）。
  - `OnHit()` 回退引擎：从 `ChartInfo("Note")` 起步，每打中一个 LN 动态将 `notes_count + 1` 并重算 `max_combo_coeff`。
- **单键 (Tap)**：
  - 按下命中 → `judge_offset_independent(off_real, false, true, 1.0)` → 立即 `apply_grade(jr)`。
  - 过期未按（`now_ms > n.st + W.ok * speed_factor`）→ 判 `MISS (6)`。
- **长条 (LN)**：
  - **面头判定**：按下命中 → `judge_offset_independent(off_real, true, true, 1.0)`（**Score v2 面头无 1.2x/1.1x 加成**，与单键完全同窗！）→ 立即 `apply_grade(jr, false)`（计 1 判定、连击 `+1`、弹 6 档判定图），并标记 `obj_finished = true`（不阻挡同轨后续音符）。
  - **中途抬手 / 死按**：`ind_release` 直接返回，**早松/断条/死按均绝不减 Acc、不扣分、不断连**。
  - **定时自动面尾结算（`kind == 2`，触发时刻 `t = n.en`）**：
    - 当谱面时间到达该长条的结束点 `n.en` 时（`ind_advance`，`OsuSim.lua:849-857`）：
      - 若面头已命中（`hjr ∈ [1, 5]`）→ 静默调用 `apply_grade(1, true)`：**自动给满分 `彩300`**（`彩300` 计数 `+1`，连击 `+1`，不覆盖当前屏幕判定图）。
      - 若面头已漏（`hjr == 6`）→ 静默调用 `apply_grade(6, true)`：**自动给面尾 `MISS`**（`MISS` 计数 `+1`，连击清 `0`）。
      - 若面头此时尚未结算（超短面条，见下述边界案例 #3）→ 置延迟标志 `obj_tail_due[idx] = true`，待面头结算瞬间立即补发上述自动面尾。

### 4.2 边界案例（以 OD 8.0, 1.0x 为例）

| 边界场景 | 实际表现 |
|---|---|
| **1. 长条按下瞬间连击变化** | 按下面头时连击 `+1`；按住期间**不会**像 Malody 原生那样源源不断加连击；到达 `n.en` 时自动面尾再 `+1`（整根长条共 `+2` 连击，与 osu! Score v2 总物量对齐）。 |
| **2. 长条早松 / 点按即松** | 抬手被忽略；到 `n.en` 时因面头 `hjr <= 5`，仍自动给满分 `彩300` 与 `+1` 连击，**绝不因断条掉 Acc**。 |
| **3. 超短面条（如长度 30ms，`n.en < n.st + 103ms`）晚打面头** | 假设 LN `[1000, 1030]`，玩家在 `1060ms` 晚打命中面头（`-60ms` → 200）。`1030ms` 经过 `kind==2` 时因 `obj_head_jr == nil` 记下 `obj_tail_due = true`；`1060ms` 面头判 `200` 后立刻补发自动尾判 `彩300`。最终既不漏计也不多计。 |
| **4. 超短面条完全不按** | `1030ms` 记 `obj_tail_due = true`；`1103ms` 面头超时判 `MISS`，立刻补发自动尾判 `MISS`（总计 2 个 MISS，符合 Score v2 一根漏掉的 LN 记 2 MISS）。 |
| **5. 普通长条漏头（不按）** | `n.st + 103ms` 面头超时判 `MISS`（第 1 个 MISS）；到达 `n.en` 时 `kind==2` 见 `hjr == 6` 再补 1 个 `MISS`（第 2 个 MISS）。注意：如果在这期间玩家在其他轨打出了连击，到达 `n.en` 时该漏头长条的自动尾 MISS 会把连击归零。 |
| **6. 长条面头打在 +17ms** | Score v2 面头无 1.2x 加成，`17 > 16` → 判 **300**（黄300），Acc 立刻从 `100.00%` 下降（`300/305`），到 `n.en` 自动尾判给 `彩300` 后回升至 `(300+305)/(2*305) = 99.18%`。 |
| **7. 全谱 100 单键 + 50 长条，全彩 300** | 最终总判定数 `100 + 50*2 = 200`，`Combo = 200`，`Acc = 100.00%`，`Score = 1,000,000`。 |

---

## 五、模式三：有尾判 + Score v1

**适用场景**：Malody V 开启 Turbo 尾判（`JudgeAtEnd = true`，自动识别 `has_tail_judge = true`），皮肤变量 `Osu Score v2 = false`。

### 5.1 计算规则

完全对齐 osu!wiki（`HitCircleManiaLong.cs#L235-L296`）的**头尾联合单次计分**模型：

- **总物量 `N`**：`#chart_notes`（单键 = 1，长条 = **1**；长条头尾合并只算 1 次 Acc/Score 判定）。
- **单键 (Tap)**：同模式一（标准 v1 窗口，立即结算）。
- **长条 (LN) 全生命周期**：
  1. **面头阶段 (`ind_judge_head`，`OsuSim.lua:810-819`)**：
     - 按下命中 → `judge_offset_independent(off_real, true, false, 1.0)`（`1.2x PF / 1.1x GR`）。
     - **不调用 `apply_grade`**（不写入 `counts[]`，不改 Acc/Score），仅：
       - 记录 `obj_head_jr`, `obj_head_off`, `obj_head_seq`
       - 刷新 6 档判定显示图
       - 连击更新：`jr <= 5` → `combo + 1`；`jr == 6` → `combo = 0`
     - 若面头超时未按（`now_ms > n.st + W.ok * speed_factor`，`kind == 0`）：记录 `obj_head_jr = 6`，`obj_head_off = -(W.ok + 1)`，`obj_head_seq = nil`，连击清 `0`；**长条保持未完成**（允许玩家中途补按重接！）。
  2. **按压段记录 & 中途断条 (`ind_press` / `ind_release`)**：
     - 每次按下处于未完成 LN 的有效期内，记录按压区间 `{s = start_ms, e = end_ms, seq = press_seq}` 到 `obj_spans[idx]`。
     - **抬手时 (`ind_release`，`OsuSim.lua:911-933`)**：
       - 计算 `rel_off = (n.en - now_ms) / speed_factor`（正早负晚）。
       - 若 `rel_off <= W.meh` 且 `-rel_off <= W.ok`（落在面尾判定窗 `[n.en - W.meh, n.en + W.ok]` 内）→ 立即调用 `ind_finish_hold(idx, now_ms, false, rel_off)` 结束长条并结算最终判定！
       - 若 `rel_off > W.meh`（早于面尾 50 窗即中途松手）→ **立即断连 `set_osu_combo(0)`**，但不结束长条，玩家仍可重接。
  3. **长条最终结算 (`ind_finish_hold`，`OsuSim.lua:759-787`)**：
     - 触发途径：① 面尾窗内抬手；② 超时未松（`kind == 1`，`now_ms > n.en + W.ok * speed_factor`，此时 `release_off_real = nil`）；③ 被同轨后续音符 Note Lock 强制结束（`forced_miss = true`）。
     - 结算优先级：
       1. 若 `forced_miss == true` → 最终判 **`MISS (6)`**。
       2. 在 `obj_spans[idx]` 中查找是否至少有一段按压区间与 `[n.en - W.meh * spd, n.en + W.ok * spd]` 有交集（`contact`）：
          - 无任何接触（`contact == nil`）→ 判 **`MISS (6)`**。
       3. 若面头漏了（`obj_head_jr == 6`）或最后接触段不是面头那一次连续按压（`contact.seq ~= obj_head_seq`，即**中途松手又重接**）→ **封顶判 `50 (5)`**！
       4. 若**从面头一路连续按住不断**：
          - 取有效尾差：`eff_tail_off = release_off_real`（窗内松手），或 `-(W.ok + 1)`（**一直死按超过 `n.en + W.ok`**）。
          - 代入联合判定公式 `judge_v1_ln(head_off, eff_tail_off, true)`（`OsuSim.lua:628-641`）：
            - `a_head = floor(|head_off| + 0.5)`，`a_tail = floor(|tail_off| + 0.5)`，`comb = a_head + a_tail`
            - 若 `tail_off > W.meh` → `6`（MISS）
            - 若 `a_head <= 1.2 * W.perfect` 且 `comb <= 2.4 * W.perfect` → **`1`（彩300）**
            - 若 `a_head <= 1.1 * W.great`   且 `comb <= 2.2 * W.great`   → **`2`（300）**
            - 若 `a_head <= W.good`          且 `comb <= 2 * W.good`      → **`3`（200）**
            - 若 `a_head <= W.ok`            且 `comb <= 2 * W.ok`        → **`4`（100）**
            - 否则（按住过）→ **`5`（50）**
     - 调用 `apply_grade(fjr, false)`：计入 `counts` / Acc / Score，且 `fjr <= 5` 时连击再 `+1`（整根连续全接的 LN 共给 `+2` 连击：面头 `+1` + 面尾 `+1`），`fjr == 6` 时连击归 `0`。

### 5.2 边界案例（以 OD 8.0, 1.0x 为例：`PF=16, GR=40, GD=73, OK=103, MEH=127, MISS=164`）

| 边界场景 | 推算与实际结果 |
|---|---|
| **1. 头极准（+2ms）+ 尾较偏（+35ms）** | `a_head=2 <= 19.2`, `comb = 2+35 = 37 <= 38.4` → 依然拿 **彩300**！（体现了 v1 头尾误差互补） |
| **2. 头偏（+20ms）+ 尾极准（0ms）** | `a_head=20 > 19.2`，尽管 `comb=20 <= 38.4`，但 `a_head` 先超限 → 降为 **300**（`20 <= 44` 且 `20 <= 88`）。 |
| **3. 一直死按不松（超过 `n.en + 103ms`）** | `kind == 1` 触发，`eff_tail_off = -104`（`a_tail = 104`）：<br>• 头准 `|head| <= 42ms`：`comb <= 146 = 2*73` → 判 **200 (GOOD)**<br>• 头一般 `43 <= |head| <= 102ms`：`comb <= 206 = 2*103` → 判 **100 (OK)**<br>• 头极偏 `|head| == 103ms`（`comb=207`）或早 50（`104..127ms`）→ 判 **50 (MEH)**<br>不会判 MISS，不会断连！ |
| **4. 接住面头（combo +1），中途早松（距尾 250ms > 127ms），不再重接** | 抬手瞬间 `rel_off=250 > 127` → 立刻断连 `combo = 0`；到 `n.en + 103ms` 无尾部接触段（`contact == nil`）→ 判 **MISS (6)**。 |
| **5. 接住面头，中途早松（距尾 250ms），之后重接并按到面尾松开** | 早松瞬间 `combo = 0`；重接产生新 `seq2 ~= obj_head_seq`；面尾松开时命中 `contact.seq ~= obj_head_seq` → 封顶判 **50 (MEH)**，连击变为 `1`。 |
| **6. 漏了面头（不按），中途补按并一直按住过面尾** | 面头超时 `obj_head_jr = 6, combo = 0`；中途补按被 `ind_press` 记入 `obj_spans`；面尾松开或超时有接触段且 `obj_head_jr == 6` → 封顶判 **50 (MEH)**，连击变为 `1`。 |
| **7. 面头准打（0ms），尾早松在 +120ms（`<= W.meh=127`）** | 落入面尾窗直接结束：`a_head=0, a_tail=120, comb=120 <= 146` → 判 **200 (GOOD)**，**不断连**（`combo` 继续 `+1`）。 |
| **8. 中途早松后直接按下一个同轨音符 B（`A.en < B.st`）** | 命中 B（非早 MISS）时触发 `ind_note_lock`，以 `forced_miss = true` 结束尚未过期的 A → A 判 **MISS**。 |

---

## 六、模式四：有尾判 + Score v2

**适用场景**：Malody V 开启 Turbo 尾判（`JudgeAtEnd = true`，自动识别 `has_tail_judge = true`），皮肤变量 `Osu Score v2 = true`。

### 6.1 计算规则

对齐 osu!mania Score v2 / Lazer（`DrawableHoldNoteTail.cs`）的**头尾独立二次计分 + 尾判 1.5 倍窗**模型：

- **总物量 `N`**：`#chart_notes + ln_cnt`（单键 = 1，长条 = **2**；面头与面尾各自独立记入 `counts[]`、Acc、Score 与 Combo）。
- **单键 (Tap)**：标准 Score v2 窗口（OD 8 彩300 为 `16ms`，OD 10 彩300 为 `13ms`），立即结算。
- **长条 (LN) 全生命周期**：
  1. **面头阶段 (`ind_judge_head`，`OsuSim.lua:810-814`)**：
     - 按下命中 → `judge_offset_independent(off_real, true, true, 1.0)`（**无 1.2x/1.1x 加成**，严格同单键窗口）→ **立即调用 `apply_grade(jr, false)`**（计第 1 个判定、更新 Acc/Score/Combo）。
     - 面头超时未按（`now_ms > n.st + W.ok * speed_factor`，`kind == 0`）→ 立即调用 `apply_grade(6, false)`（计面头 `MISS`，连击归 `0`）；长条仍未结束，允许中途补按重接。
  2. **面尾抬手判定 (`ind_release`，`OsuSim.lua:911-933`)**：
     - 尾判放大系数 **`scale = 1.5`**，有效窗范围：
       - 早松结束上限：`early_lim = W.miss * 1.5`
       - 晚松结束上限：`late_lim  = W.ok * 1.5`
     - 若 `rel_off <= early_lim` 且 `-rel_off <= late_lim` → 调用 `ind_finish_hold(idx, now_ms, false, rel_off)` 立即结束长条并结算面尾！
     - 若 `rel_off > early_lim`（早于 `1.5 * W.miss` 中途松手）→ **立即断连 `set_osu_combo(0)`**，长条保留未结束状态，允许重接。
  3. **面尾最终结算 (`ind_finish_hold`，`OsuSim.lua:743-758`)**：
     - 触发途径：① 尾判窗内松手；② **一直死按超过 `n.en + 1.5 * W.ok * speed_factor`**（`kind == 1`，`release_off_real = nil`）；③ Note Lock 强制结束（`forced_miss = true`）。
     - 结算逻辑：
       - 若 `forced_miss == true` 或 `release_off_real == nil`（**死按超时未松**）→ `tjr = 6`（**直接判尾 MISS**，与 Score v1 完全不同！）。
       - 若窗内松手：
         1. `tjr = judge_offset_independent(release_off_real, false, true, 1.5) or 6`
         2. 检查是否断过或漏头：`broke_or_missed = (obj_head_jr == 6) or (not last_seg) or (last_seg.seq ~= obj_head_seq)`。若为真且 `tjr < 5` → **封顶压到 `tjr = 5`（50 / MEH）**。
         3. **Score v2 尾判早 BAD 特殊连击规则**：若最终 `tjr == 5`，置 `tail_early_bad = true` → 在 `apply_grade(5)` 中将连击**强制重置为 `1`**（既不是 `combo + 1`，也不是 `0`！）。
       - 调用 `apply_grade(tjr, false)`（计第 2 个判定，更新 Acc/Score/Combo）。

### 6.2 边界案例（以 OD 8.0, 1.0x 为例）

OD 8.0 下 Score v2 面尾 `1.5x` 实际窗口（经 `a = floor(|rel_off| + 0.5)` 后）：
- **彩300**：`<= 24ms`（`16 * 1.5 = 24.0`）
- **300**：`<= 60ms`（`40 * 1.5 = 60.0`）
- **200**：`<= 109ms`（`73 * 1.5 = 109.5`）
- **100**：`<= 154ms`（`103 * 1.5 = 154.5`）
- **50（仅早松）**：`+155ms ~ +190ms`（`127 * 1.5 = 190.5`）
- **早 MISS（仅早松）**：`+191ms ~ +246ms`（`164 * 1.5 = 246.0`）
- **晚超时 MISS**：超过 `-154.5ms`（死按不松直接 MISS，无晚 50）

| 边界场景 | 推算与实际结果 |
|---|---|
| **1. 一直死按不松（超过 `n.en + 154.5ms`）** | `kind == 1` 触发，`release_off_real = nil` → 判 **尾 MISS (6)**，连击归 `0`（即使面头打了彩300，面尾仍独立吃 MISS）。 |
| **2. 连续按住且当前连击 100，尾判早松在 +170ms（早 50）** | `154.5 < 170 <= 190.5` → `tjr = 5` 且 `tail_early_bad = true` → **记 1 个 50，连击从 100 重置为 `1`**（再打下一个 note 变成 `2`）。 |
| **3. 连续按住，尾判早松在 +210ms（落在 `(190.5, 246]` 早 MISS 区）** | `210 <= early_lim (246)` → 立即结束长条并判 **尾 MISS (6)**，连击归 `0`，且**不可再重接**（详见第 8 节待审项 #1）。 |
| **4. 连续按住，中途早松在 +300ms（`> 246ms`），之后重接并在 0ms 松开** | +300ms 时 `rel_off > 246` → 立刻断连 `combo = 0`，长条保持开放；重接后 `last_seg.seq ~= obj_head_seq` → 0ms 松开虽在 彩300 窗内，但被 `broke_or_missed` 封顶为 **50 (MEH)**，连击变为 `1`。 |
| **5. 漏了面头，中途补按并在 0ms 松开** | 面头超时先吃 1 个 **MISS**（`combo = 0`）；中途补按并在尾窗内松开，`obj_head_jr == 6` 触发封顶 → 面尾判 **50 (MEH)**，连击变为 `1`（整根长条贡献 1 MISS + 1 个 50）。 |
| **6. 漏了面头，且完全不按** | 面头超时吃 1 个 **MISS**；到 `n.en + 154.5ms` 面尾超时再吃 1 个 **MISS**（整根长条共 2 MISS）。 |
| **7. 面头 +17ms，面尾 +24ms（连续按住）** | 面头无加成：`17 > 16` → 判 **300**；面尾 1.5x：`24 <= 24` → 判 **彩300**。头尾互不干扰。 |
| **8. 面头 0ms，面尾晚松 -154ms vs -155ms** | `-154ms`（`<= 154.5`）→ 判 **100 (OK)**，连击 `+1`；`-155ms` → 晚于 `deadline (n.en + 154.5)`，`kind == 1` 已先触发判 **MISS**。 |

---

## 七、四种模式横向速查对比表

| 维度 | 模式一：无尾判 v1 | 模式二：无尾判 v2 | 模式三：有尾判 v1 | 模式四：有尾判 v2 |
|---|---|---|---|---|
| **总物量 `N`** | `Tap + LN` | `Tap + 2*LN` | `Tap + LN` | `Tap + 2*LN` |
| **Acc 权重（彩300:300）** | `300 : 300` | `305 : 300` | `300 : 300` | `305 : 300` |
| **LN 面头窗口** | `1.2x PF / 1.1x GR` | 标准 v2（无加成） | `1.2x PF / 1.1x GR` | 标准 v2（无加成） |
| **LN 面头是否计入 counts/Acc/Score** | 是（唯一结算） | 是（第 1 次结算） | 否（只弹图 + 改连击） | 是（第 1 次结算） |
| **LN 中途早松（断条）** | 忽略（不罚） | 忽略（不罚） | 立刻断连 `combo=0`，可重接 | 超 `1.5*MISS` 立刻 `combo=0` 可重接；进 `(1.5*MEH, 1.5*MISS]` 直接尾 MISS |
| **LN 断条/漏头后重接面尾** | 不适用 | 不适用 | 封顶判 **50**（`combo` 变 1） | 封顶判 **50**（`combo` 变 1） |
| **LN 一直死按不松超时** | 忽略（不罚） | 忽略（到 `n.en` 自动彩300） | 按 `tail_err = -(OK+1)` 代入联合公式（头准给 200/100，最差 50，不断连） | 直接判 **尾 MISS**（`combo=0`） |
| **LN 尾判早 50 连击表现** | 不适用 | 不适用 | 联合判定出 50 时 `combo + 1` | **`tail_early_bad` 强制重置 `combo = 1`** |
| **全接一根 LN 连击增量** | `+1` | `+2`（头 +1，到 `n.en` 自动 +1） | `+2`（头 +1，尾 +1） | `+2`（头 +1，尾 +1） |
| **单键/LN 漏打不按计 MISS 数** | 1 MISS | Tap 1 / LN 2 MISS | 1 MISS | Tap 1 / LN 2 MISS |

---

## 八、重点边界点与已知细微差异清单（供原作者逐项核查）

以下 7 点是逐行审计 `src/OsuSim.lua` 时最值得重点确认的边界设计，均如实列出当前实现，便于核对是否需要调整：

1. **【有尾判 Score v2】早松落入 `(1.5*W.meh, 1.5*W.miss]` 区间是否应立即锁死为尾 MISS？**
   - 代码位置：`OsuSim.lua:924-931` (`early_lim = W.miss * 1.5`)。
   - 当前实现：OD 8 下若在距面尾 `+191ms ~ +246ms` 松手，会直接进入 `ind_finish_hold` 判尾 MISS 并结束该长条，无法再重接；只有早于 `+246ms` 才只断连、允许重接。
   - 请核对：在 osu!mania Score v2（stable / lazer）中，距离面尾 `+191ms ~ +246ms` 松手到底是**立刻判尾 MISS 且不可重接**，还是应该以 `1.5*W.meh` 为早松截止、允许在 `end - 1.5*W.meh` 之前都可重接？

2. **【Score v1（含/不含尾判）】LN 面头早打落入 `(W.meh, W.miss]` 区间判 MISS 还是 50？**
   - 代码位置：`OsuSim.lua:593-595` (`judge_offset_independent`) vs `OsuSim.lua:612` (`judge_from_hit_event`)。
   - 当前实现：独立状态机在 `(W.meh, W.miss]`（OD 8 为 `+128ms ~ +164ms`）统一返回 `6`（MISS）。
     - 在**有尾判 v1** 下：面头判 `6`（断连），但若玩家按住不松直到面尾，`ind_finish_hold` 仍会因为 `contact` 存在且 `obj_head_jr == 6` 给 **50 (MEH)**，最终结算结果反而与 v1 一致；
     - 在**无尾判 v1** 下：面头即唯一结算，因此 `+128ms ~ +164ms` 会直接吃 **MISS**（而 `OsuJudge.lua` 原回退逻辑 `a <= W.miss and not is_v2 and nt == 2` 会判 **50**）。
   - 请核对：无尾判 v1 的 LN 面头早打 `(W.meh, W.miss]` 是保持判 **MISS** 更好，还是对齐 `OsuJudge.lua` 判 **50**？

3. **【有尾判 Score v1】死按不松超过 `n.en + W.ok` 的替代尾差 `W_OKP`**
   - 代码位置：`OsuSim.lua:782` (`eff_tail_off = -(W.ok + 1)`)、`OsuSim.lua:628-641` (`judge_v1_ln`)。
   - 当前实现：连续按住超过 `n.en + W.ok` 时，将尾差视为 `W.ok + 1`（OD 8 为 `104ms`）代入 `a_head + a_tail` 联合判定：
     - OD 8 下 `|head| <= 42ms` → **200 (GOOD)**；`43..102ms` → **100 (OK)**；`>= 103ms` → **50 (MEH)**。
   - 请核对：osu!stable `HitCircleManiaLong.cs` 中过按超时（holding past tail）的联合判定是否正是按 `OK`（或 `OK+1`）计算，以及 OD 8 下头极准死按不松给 `200`（而非 `100` 或 `50`）是否符合官方源码。

4. **【有尾判 Score v2】`tail_early_bad` 在“跨轨续连 + 重接尾判封顶 50”时的连击处理**
   - 代码位置：`OsuSim.lua:752-757`、`OsuSim.lua:672-674`。
   - 当前实现：只要尾判结果 `tjr == 5`（无论是连续按住早松 50，还是漏头/断条后重接被压到 50），都会置 `tail_early_bad = true` 并将连击强制设为 **`1`**。
   - 极端边界：如果玩家漏了轨道 1 的长条头（combo 变 0），随后在轨道 2/3/4 连续打了 5 个单键（combo 涨到 5），同时补按了轨道 1 长条并在面尾松手（封顶判 50），此时 `tail_early_bad = true` 会把连击从 `5` 重置为 `1`（而不是 `6`）。请核对这是否与 osu!mania Score v2 一致。

5. **【所有模式】外边界 `0.5ms` 浮点截断细微差**
   - 代码位置：`OsuSim.lua:890` (`if off_real > W.miss then break end`)、`OsuSim.lua:926` (`if rel_off <= early_lim and (-rel_off) <= late_lim`)、`OsuSim.lua:961,964` (`deadline = n.st + W.ok * spd`)。
   - 当前实现：判定档位内部用 `floor(|off| + 0.5)`（四舍五入），而外边界过滤/截止时刻用未加 `0.5` 的浮点值比较，因此在最外沿（如 `W.ok` 晚边界 `103.0 ~ 103.5ms`、`W.miss` 早边界 `164.0 ~ 164.5ms`）存在 `0.5ms` 的边界差异。是否需要统一给 deadline / 门限加上 `+ 0.5`？

6. **【Score v2 计分公式】指数项 `acc ^ (2 + 2 * acc)`**
   - 代码位置：`OsuSim.lua:678-680`。
   - 当前实现沿用 `OsuJudge.lua` 的公式：`200000 * combo_coeff / max_combo_coeff + 800000 * (acc ^ (2 + 2 * acc)) * (P / N)`（`combo` 权重 `log4(min(c, 400))`，`c=1` 取 `0.5`）。
   - 请核对：该公式与当前 osu!mania Score v2 实战观感/官方实现是否存在需要微调之处。

7. **【无尾判 Score v2 · AutoPlay 回退路径】漏头场景的微小差异**
   - 代码位置：`OsuSim.lua:1126-1130` (`handle_hit_fallback`)。
   - 人类游玩走独立状态机（已预统计所有长条尾，漏头时到 `n.en` 会自动补 1 个尾 MISS）；仅在 AutoPlay（Marlo）等回退路径下，因为 AutoPlay 不会漏头，回退路径只在 `jr <= 5` 时动态追加自动尾判，若极端情况下读谱失败回退到 `OnHit()` 且玩家漏了长条头，则只会记 1 个 MISS 而非 2 个。

---

## 九、附：Malody V 皮肤内可调变量与视觉机制速览

| 游戏内「// 皮肤变量」 | 默认值 | 说明 |
|---|---|---|
| `Osu 实时显示 (Acc/Score)` | `true` | 总开关，关闭后卸载视觉钩子并移出屏幕 |
| `Osu OD (0.0-10.0)` | `8.0` | 未命中 `.osu` 文件时的默认 OD |
| `自动读取 .osu 谱面 OD` | `true` | 优先解析同谱面 `.osu` 的 `OverallDifficulty` |
| `Osu Score v2` | `false` | 切换 Score v1 / Score v2（含 Acc 权重、判定窗与计分公式） |
| `显示彩黄比 (PF:GR)` | `true` | 显示 `MA x.xx`（`彩300 / 300`） |
| `显示 Osu 判定计数 (彩300~Miss)` | `true` | 右侧实时显示当前模式（如 `OD8.0 V2 · 尾判关`）及 6 档计数 |
| `Osu 连击替换原连击 (隐藏原连击)` | `true` | 二选一：开启时 `Init()` 隐藏原连击并原位显示精确 Osu 连击（不随长条按住狂涨）；关闭时保留原连击 |
| `Osu 6档判定显示 (保留原动画)` | `false` | 零 GC 6 档 osu! 判定贴图替换（彩300/300/200/100/50/MISS）+ 经典弹入上浮渐隐 / MISS 砸落动画（`400~420ms`） |
| `结算页保留 Osu 成绩卡片` | `true` | 自然完曲进入结算页时在左上角空白区常驻 Osu 最终成绩卡片（分数 / Acc / 最大连击 / MA / 6 档计数）；纯 C# 点击即关、下局/重开或 45 秒后自动清除，中途退出绝不弹出 |
| `投机取巧缩短 (px, 0=关闭)` | 转换设定 | 实时调 LN 缩短像素，与 Osu 模拟共用同一皮肤变量页 |
