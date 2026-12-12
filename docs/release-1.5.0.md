# 1.5.0 发布说明

1.5.0 在保留全部 Malody 4.x ↔ Malody V 双向转换能力的基础上，新增 **osu!mania ↔ Malody 4.x（`.msz`）与 Malody V（`.msp`）直轨双向转换**（4 条全新转换链路）。程序仍为 Windows 单文件 EXE（.NET Framework 4.7.2+，零外部 DLL），支持图形界面选择目标格式与命令行 `--to` 参数，并严格对齐 osu!mania、Malody 4.3.7 与 Malody V 三端渲染逻辑。

---

## 一、新增功能与转换路由

现支持三端六向转换（除 Malody 4.x ↔ Malody V 继续支持 2D/3D/斜轨/扇形外，涉及 osu!mania 的链路均按**纯 2D 垂直直轨**严格校验）：

1. **osu!mania（`.osk` / 目录 / `skin.ini`）→ Malody 4.x（`.msz`）**
   - 自动将皮肤中全部 3K–10K `[Mania]` 段落合并输出为一份多键 `.msz`（按 SHA-256 去重素材，跳过 1K/2K/12K–18K 并日志提示）。
2. **osu!mania（`.osk` / 目录 / `skin.ini`）→ Malody V（`.msp`）**
   - 按 3K–10K 拆分为独立 `.msp`，支持 `--native-notes` 选项；自动抑制 V 内置默认青蓝轨道（`Disabled 11`），继承 1.4.0 全部面条滚动与退役修复。
3. **直轨 Malody 4.x（`.msz` / 目录）→ osu!mania（`.osk`）**
   - 严格校验无 `@apply 3d`、无斜轨/扇形偏移、无透视变宽、判定线水平共线且从左到右排列；支持 3K–10K 多键合并进同一份 `Version: 2.7` `.osk`（`@2x` 高清导出）。
4. **直轨 Malody V（`.msp` / 目录 / `info.asm`）→ osu!mania（`.osk`）**
   - 严格校验 `Mode=Key` 且 2D 直轨（倾角 `0°`、无 3D/扇形脚本），复用九宫格烘焙与旋转装饰合成，导出完整 `.osk`。

### 命令行与界面用法

- **图形界面**：新增「目标格式」下拉框，支持「自动识别（4.x↔V · osu!→4.x+V）」「转为 Malody V」「转为 Malody 4.x」「转为 osu!mania（仅直轨）」「转为 Malody 4.x + V 双版本」；支持直接拖入 `.osk` 与 `skin.ini`。
- **命令行**：新增 `--to auto|v|4x|osu|both`（保留全部既有 `--convert`/`--reverse`/`--native-notes`/`--stock`/`--aspect`/`--thickness` 选项 100% 兼容）。

---

## 二、逐项逻辑对齐（对齐官方 `ppy/osu` Legacy Mania 与 Malody 4.3.7 / V）

- **坐标与缩放体系（`OsuSkin.cs`）**：
  - 严格区分 osu! 的 `480p` 布局空间（`ColumnWidth`/`ColumnSpacing`/`HitPosition`/`LightPosition`/`ScorePosition`/`ComboPosition`/`WidthForNoteHeightScale` → 4.x 乘 `1.5`，V 乘 `2.25`）与 `768p` 贴图空间（`STABLE_MAGIC_SCALE_FACTOR = 1.6`，`@2x` 贴图 `ScaleAdjust = 2` → 4.x 乘 `0.9375`）。
  - 严格对齐 `LegacyManiaSkinDecoder` 与 `LegacySkin`：重复 `[Mania] Keys` 段落取首个、`Version < 2.5` 与 `>= 2.5` 在 `NoteBodyStyle`（默认 `0` 拉伸 vs `3` 平铺）和打击光效缩放（`1.0` vs `LightingWidth / 30`）上的差异、动画 `-0` 序列优先于静态同名文件、`skin.ini` 显式缺失路径视为有意留空不回退默认素材、`SpecialStyle`（0/1/2）与奇偶键 `1/2/S` 对称回退，以及 `LegacyColourCompatibility`（`DisallowZeroAlpha` 与 `ApplyWithDoubledAlpha`）。
- **音符、面条与 Percy 超长贴图安全归一化（`OsuToMalody.cs`）**：
  - 音符底边严格对齐 `HitPosition`（`Origin = BottomCentre` → 中心 `hitY + capH/2`）；当单键/长条头/尾高度不一致时，按底对齐（头/单键）与顶对齐（尾）补透明画布，避免 Malody 共享尺寸槽变形；长条尾（`NoteImageNT`）严格按 osu! 倒置规则做垂直翻转双向对称。
  - 自动检测并安全归一化 **Percy 超长面条贴图**（如实测皮肤中的 `138×40000`、`128×40000`、`138×100000`），提取不透明主体核心并切换拉伸模式，避免 OpenGL / Direct3D 显存超限黑屏或崩溃。
  - 支持 `KeysUnderNotes`（`z=5` vs `z=20`）、按键抬起/按下不等高时底对齐防拉伸（如 `GenshinMania` `75×114` vs `116×130`）、`UpsideDown: 1` 上落、`SplitStages` 与 `StageSeparation`、逐轨 `StageLight × ColourLight` 预着色、加法混合 `LightingN`/`LightingL`、`StageLeft`/`StageRight`/`StageBottom`/`StageHint`（含 `0.9×1.6025` 纵比换算）、`JudgementLine` 与 `Barline`。
- **判定、HUD 与音效**：
  - osu! 六档判定（`300g/300/200/100/50/0`）与 Malody 四档（`Best/Cool/Good/Miss`）双向精确映射，保留刻意以 `1×1` 透明 `-0` 隐藏 `300g` 的高阶 mania 皮肤语义。
  - 严格对齐 Malody 4.3.7 与 V 的 `score-acc` 12 帧槽位（`0..9`、**第 10 帧 `%`、第 11 帧 `.`**），兼容超宽透明 `score-percent.png` 偏移技巧；无自定义数字贴图时自动生成清晰白色位图字体；显式透明 `scorebar` 时抑制游戏默认血条框；导出 `normal-hitnormal` / `@best/@cool/@good` 打击音效。
- **直轨 Malody → osu!mania（`MalodyToOsu.cs`）**：
  - 严格拒绝 3D 透视（4.x `@apply 3d`、V `VAngle > 0.5°`）、斜轨/扇形、透视变宽、弧形/阶梯判定线与非 Key 皮肤，并输出明确中文原因。
  - 按 `WidthForNoteHeightScale` 精确烘焙音符宽高比、`NoteImageNT` 垂直翻转对齐、按键底边透明补齐、`StageHint` 逆向抵消 `0.9×1.6025` 纵比、合成带 `rotate` 旋转的左右侧栏装饰，并对缺省元件写入 `_blank.png` 避免 osu! 注入默认贴图。

---

## 三、双客户端实机渲染与帧数验收

### 1. 隔离 Malody 4.3.7 实机渲染与不限帧实测

本机隔离 Windows Malody 4.3.7（隐藏桌面离屏渲染，`fps_unlimit=true`，AutoPlay 模式，逐张目视核对早/中/打击关键帧，全部日志异常与错误均为 0）：

| 皮肤 | 来源链路 | 实测帧数 (FPS) | 平均帧时 (ms) | 验证亮点 |
|---|---|---:|---:|---|
| `Baseline_Arrow` | 原生 4.3.7 基准 | 1996 | 0.50 | 原生 2D 基准 |
| `- # Kuru Skin # -` | osu! → 4.x (4K) | 2095–2107 | 0.47–0.48 | 侧栏立绘、箭头、Percy `128×40000` 归一化、隐藏血条 |
| `GenshinMania-v1.1` | osu! → 4.x (4/6/7/9K) | 2086–2136 | 0.47–0.48 | `KeysUnderNotes: 1`、不等高键帽、中文「完美」判定与绿血条 |
| `otya's Mania 蓝白块 v3` | osu! → 4.x (4–10K) | 2119–2160 | 0.46–0.47 | Percy `138×40000` 归一化、`hit300g-0` 1×1 覆盖隐藏、默认数字 |
| `R Skin v3.1 (Color Fade LN)` | osu! → 4.x (3–10K) | 2108 | 0.47 | 动画面条首帧提取、双色面条、紫红 `StageHint` |
| `Blank mania v0.1` | osu! → 4.x (4–10K) | 2126 | 0.47 | 纯 `@2x` 素材、动画 `LightingN`/`LightingL` |
| `RT_Arrow4x` | 4.x → osu! → 4.x 回环 | 2075 | 0.48 | 轨边框、双红判定线、箭头与平铺箭纹与原生一致 |
| `RT_NahidaV` | V → osu! → 4.x 回环 | 2037–2149 | 0.47–0.49 | 秋千立绘、圆形键槽、底部文字、右侧旋转竖排装饰完整保留 |

### 2. 隔离 Malody V 240 FPS 实机渲染与帧时基准

本机隔离 Windows Malody V（`player-1334`，1920×1080 离屏渲染，目标 240 FPS，全部退出确认 `ENV disposed=true` 且零默认蓝框残留）：

| 皮肤 | 来源链路 | 标准谱提交 p50 (ms) | 密集面条谱提交 p50 (ms) | 帧间隔 p50 (ms) |
|---|---|---:|---:|---:|
| `Nahida（原生 V 基线）` | 原生 V 4K | 0.507 | 0.889 | 4.165–4.166 (240 FPS) |
| `- # Kuru Skin # -` | osu! → V (4K) | 0.710 | 1.250 | 4.165 (240 FPS) |
| `GenshinMania-v1.1` | osu! → V (4K) | 0.701 | 1.395 | 4.165–4.166 (240 FPS) |
| `otya's Mania 蓝白块 v3` | osu! → V (4K) | 0.712 | 1.268 | 4.165–4.166 (240 FPS) |
| `R Skin v3.1 (Color Fade LN)` | osu! → V (4K) | 0.751 | 1.103 | 4.166 (240 FPS) |
| `Blank mania v0.1` | osu! → V (4K) | 0.719 | 1.138 | 4.165–4.166 (240 FPS) |
| `RT_Arrow4x` | 4.x → osu! → V 回环 | 0.753 | 1.262 | 4.165–4.166 (240 FPS) |
| `RT_NahidaV` | V → osu! → V 回环 | 0.748 | 1.076 | 4.166 (240 FPS) |

---

## 四、测试覆盖与已知边界（分项如实统计）

- **真实 osu!mania 皮肤样本**：20 套独立本地 osu!mania 皮肤（覆盖 3K–10K、箭头/圆点/蓝白块/Percy `40000–100000px` LN/双色渐变/纯 `@2x` 等）全部通过 `osu! → 4.x + V` 批量转换，**20/20 零失败**。
- **真实 Malody 4.x & V 转 `.osk` 与直轨拦截**：
  - 4.x 实包（12 套）：6 套直轨（`Dynamix 4–7K`、`Hatsune Miku 4–7K`、`Arrow 4K`、`Mango233 4K`、`Nahida 4K`、`Rurudo 4K`）全部通过导出 `.osk`；6 套 3D/扇形（`RM 37°`、`4K RM Future 51°`、`Cecilia 45°`、`LoveLive 9K 扇形`、`Plus 48°`、`Plus Mini 48°`）全部干净拦截。
  - V 实包（15 套 `.msp`）：8 套直轨全部通过导出 `.osk`；7 套 3D/扇形/阶梯判定线（`DJMAX 24°`、`RM 31°`、`O2jam 33°`、`Cat Walk 10K 阶梯判定线`、扇形夹具）全部干净拦截。
- **自动化测试与全量回归**：
  - `tests/verify-osu.py`：7/7 组全部通过（含 3K–10K 合成全特性、Percy 40k/100k、`-0` 覆盖、重复 `Keys`、尾部翻转对称、`score-acc` 10/11 槽、`UpsideDown`、`--to 4x/v/osu/both`、四向回环 `<1.5px` 几何误差、全部非直轨与同格式拦截、以及 20/20 真实 osu! 样本）。
  - `tests/verify-reverse.py` 与全部既有 4.x → V 正向回归测试套件全部通过，零回归。
- **已知边界**：
  1. osu!mania 仅支持平面 2D 直轨，3D 倾斜、扇形、弧形判定线与多方向 Malody 皮肤无法转为 `.osk`（转换器会明确提示跳过/拒绝原因）；osu!mania 中 1K/2K 及 12K–18K 超出 Malody 3K–10K 范围的键数段落会被自动跳过。
  2. osu!mania 皮肤中的多帧动画音符/面条（如 `mania-note1L-0..11`）在 Malody 4.x/V 音符槽中取首帧静态显示；各轨互不相同的按键光效在导出 `.osk` 时受 osu! 单一 `StageLight` + `ColourLight` 模型限制采用第 1 轨贴图并给出日志提示。
  3. 仅依赖 `E:\osu!\Skins` 等本地皮肤做了静态 `.osk` 解析自检与回环双端实机验证，未自动化启动 osu! 客户端（避免改写用户个人 osu! 配置与皮肤库）。
