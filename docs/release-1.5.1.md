# 1.5.1 发布说明

1.5.1 聚焦修复实测反馈的 **Malody 4.x / Malody V → osu!mania（`.osk`）** 四项核心兼容性与视觉体验缺陷，所有修复均在 `src/MalodyToOsu.cs` 中按通用几何、像素混合与 `osu!stable` 规格实现（无任何按皮肤名/作者硬编码），并同步保留 1x/2x 双分辨率支持与全部 1.5.0 六向转换能力。

---

## 一、四项实测修复

1. **过滤轨道外的 Malody 专属交互挂件（解决 Rurudo 等皮肤按下轨道时上方出现被分割小人的问题）**
   - 新增 `IsValidOnLaneKey`、`IsValidOnLanePress`、`IsValidOnLaneHit` 轨道归属与尺寸合法性校验：若 Malody 皮肤的 `key-i` / `press-i` / `hit-i` 位于轨道外侧（如 `Rurudo 4K VI` 中位于右上角 `1280,610` 的 Bongo Cat 桌面互动小人）或尺寸超出合理范围，自动略去并在日志提示，不再强行拉进 osu!mania 轨道导致截断显示。
   - 同步拦截超大越界轨道平面装饰（`> 2.5×720`）。
2. **修复按键 / 光效与音符实际判定位置错位（解决 Arrow 按键落在判定下方及 Miku 打击光效偏下问题）**
   - 修正 `skin.ini` `[Mania]` 段落所有整数布局字段（`ColumnStart`、`ColumnWidth`、`ColumnSpacing`、`ColumnLineWidth`、`WidthForNoteHeightScale`、`HitPosition`、`LightPosition`、`ScorePosition`、`ComboPosition`、`LightingNWidth`、`LightingLWidth`）全部输出**严格整数**，彻底解决 `osu!stable` 因解析小数失败而静默回退到默认 `HitPosition: 402` 导致按键完全落在判定线下方的根因。
   - 按整数化后的精确判定线偏移量（`hitSnapDelta720`）同步锁紧 `KeyImage` 与 `StageLight` 边距（实测 `Nahida` 误差 `0.0`，`Mango233` 误差 `-1.0`，`Arrow` 音符与键帽底边误差 `< 1px` 与 Malody 4.3.7 保持一致）。
   - 新增 `PlaceCenteredHitFrame` 垂直补偿画布：针对 Malody 中底边锚定向上延伸的打击特效（如 `Hatsune Miku` `anchor=7, pos.y=0`），在 osu! 中心锚定的 `LightingN`/`LightingL` 中精确居中至 `HitPosition`，防止下半截掉出屏幕。
3. **消除 `blend=1/2` 判定图与打击光效黑底（解决 Dynamix 等皮肤判定与特效黑框问题）**
   - 新增 `HasDarkOpaqueCorners` 与 `ConvertBlackBgToAlpha`（非预乘亮色转直通 Alpha 并扣除四角暗色底噪），对 Malody 中使用 `blend=1`（加法）/ `blend=2`（滤色）或带有不透明暗底的 `judge-1`、`press-i`、`hit-i`、`hitl-i` 及装饰图层自动去黑底，在 osu! 常规 Alpha 槽位下保留完整霓虹发光且四角 `Alpha = 0`。
4. **统一通用高对比连击与 ACC 位图字体（解决部分转出皮肤缺失连击与准确度显示）**
   - 新增 `ExportUniversalOsuFonts`：不再脆弱地依赖源皮肤可能缺失或低透明度的 Malody 内置字体，统一为每份 `.osk` 导出完整 25 张高对比带深色描边与柔和阴影的 `@2x` + `1x` 通用字体（`score-0..9`、`score-dot`、`score-comma`、`score-percent`、`score-x`、`combo-0..9`、`combo-x`），配合整数 `ScorePosition`/`ComboPosition` 确保连击、分数与 `100.00%` ACC 在任意背景下清晰可读。
   - 同步为全部导出精灵补齐 `1x` SD 与 `@2x` HD 双版本，确保 `osu!stable` 小于 800p 窗口模式与高分屏均可正常加载。

---

## 二、验证结果

- **6 套真实 Malody 皮肤转 osu! 逐项核查**：`Malody Arrow Ver2`、`Hatsune Miku bar skin (4–7K)`、`Dynamix Key Ver1 (4–7K)`、`Nahida 纳西妲`、`Rurudo 4K VI`、`Mango233 4K Skin` 全部重新导出并逐项核验：
  - 全部键位 `[Mania]` 整数字段零小数点；
  - `Rurudo` `KeyImage0..3` 干净输出 `_blank`，侧栏静态角色保留且轨道内零截断小人；
  - `Dynamix` 判定（`PERFECT`/`Miss`）与打击光效、`Hatsune Miku` 按压与打击光效、`Rurudo` 打击光效目视检查零黑底（全部模式黑底扫描 `0`）；
  - 6 套皮肤的 25 张 `@2x` + `1x` 通用字体全部完整且基线对齐。
- **自动化回归测试**：
  - `tests/verify-osu.py`：**8/8 组全部通过**（新增第 7 组专门覆盖轨道外小人过滤、整数 `HitPosition`/`LightPosition`、`blend=1/2` 黑底消除、上偏 `LightingN` 居中对齐、缺失源字体时的通用 HUD 字体，以及 26/26 本地真实皮肤全量验证）。
  - `tests/verify-reverse.py` 及 4.x → V 正向回归测试全部通过，零回归。
