# KeySkinBridge 2.1.1

## 本版核心更新

### 1. 启动前运行环境检测与一键下载引导
- 新增纯原生零依赖前置检测（`EnvironmentCheck.cs`，在 JIT 加载 WPF 之前运行）：自动校验 **`.NET Framework 4.7.2+`**、**核心 ZIP/JSON 库**、**GDI+ 图像处理引擎**、**WPF 桌面组件**及 **`d3dcompiler_47.dll`**。
- 缺少必需环境时弹出原生 Windows 对话框，明确列出缺失项与微软官方下载地址（`.NET Framework 4.8` / `DirectX End-User Runtime`），点击「是」即可自动打开浏览器前往下载；并兜底捕获启动期缺件异常，避免无提示闪退。
- 命令行新增 `--check-env` 诊断开关，输出真实 Windows 版本、.NET Release 号与可选 7z 解码支持状态。

### 2. OsuSim 判定模拟规则精细对齐（对齐 `osu!stable` / `ppy/osu`）
- **Score v1 长条弹窗时机对齐 `osu!stable`**：按下面头与中途提前松手不再提前弹出判定图，统一在整根长条最终结算时弹出唯一 1 次最终判定图；Score v2 / osu!lazer 保持面头与面尾独立弹图不变。
- **Score v2 / osu!lazer 1.5x 尾判晚宽容区禁按**：对齐 `ppy/osu` `DrawableHoldNote.cs:319-323`，保留 `(n.st + W.ok, n.en + W.ok]` 内的漏头补按，禁止在 `now_ms > n.en + W.ok` 的 1.5x 晚宽容区内新开始按住或补按。
- **Turbo 两位小数精确倍速支持**：经 Malody V 实机验证改为优先读取 `Game:PlayMeta("speed")`（与引擎 `SourcePlayInfo.tzx` 一致，开启 Turbo 时自动覆盖常规 Rush/Dash/Slow Mod 位），并通过 `round4` + `floor(raw * s + 1e-6) + 0.5` 消除 C# `Single` / IEEE-754 浮点 `-1ms` 误截断。
- **`.osu` 谱面 OD 负数钳位**：`OverallDifficulty < 0.0` 时强制钳位为 `0.0`（`> 10.0` 钳位 `10.0`，多位小数四舍五入保留 1 位）。
- **Malody V 偏移联动与 3 击时钟自校准**：自动继承全局打击偏移（`hit_dis`）与单谱面偏移（`ChartOffset`），并在特殊音频延迟路径下提供零反射 3 击中位数校准（严格隔离玩家自身早晚打习惯）。

### 3. 三端（PC / Android / iOS）兼容与视觉修复
- **统一独立 6 档判定图（`kb_osu_j1..6`）**：彻底移除误劫持 `press-*` 按键光效与原皮尺寸拉伸问题，内置 6 套判定预设并支持导入任意 `.osk` / 皮肤目录替换，PC / Android / iOS 渲染完全一致。
- **纯官方 API 移动端回退**：无 `CS` 沙箱下完整支持 20 格双锚点自适应 FIFO 判定条、连击原地替换与 6 档判定动画。
- **斜轨与自定义比例修复**：修复 `NativeLayout.lua` / `HoldTiles.lua` 在 4:3 等非 16:9 比例下的横向二次缩放，并保留九宫格 `sprite.border`。

## 验证覆盖
- `xLua` 单元测试 **18/18 全绿**（覆盖三种规则 × 有无尾判、Turbo 两位小数倍速、Score v1 单一弹窗、1.5x 晚窗禁按、`.osu` 负 OD、3 击偏移自校准、纯移动端沙箱）。
- `DesktopCheck.exe` 全量通过（含 6 组运行环境缺失/正常仿真单测、6 档判定图预设预览、独立判定条与同版本无损往返）。
- `tests/verify-osusim-end.py` CLI 校验与 `--check-env` 实测通过。
