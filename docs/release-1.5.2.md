# 1.5.2 发布说明

1.5.2 重点解决两项核心体验问题：**osu!mania（6 档）与 Malody（4 档）判定体系数量不一致导致的判定区分/隐身问题**，以及 **Malody V / osu!mania 转 Malody 4.x 后半透明拉伸面身在 4.3.7 引擎中异常变暗几乎看不见的问题（如 Nahida）**。

---

## 一、四档「判定映射模式」自由切换（方案 C）

针对 osu!mania 6 档（`300g / 300 / 200 / 100 / 50 / Miss`）与 Malody 4 档（`Best / Cool / Good / Miss`）的天然差异，窗口界面新增「**判定映射**」下拉框，命令行新增 `--judge auto|universal|hide300g|universal-hide300g`：

| 模式 | CLI 参数 | Malody → osu!mania（4 档扩充为 6 档） | osu!mania → Malody（6 档映射至 4 档） |
|---|---|---|---|
| **原皮派生 6 档（推荐，默认）** | `auto` | 保留原皮肤字体与美术风格，自适应色相+微缩派生可辨的 `Hit300`（暖金/琥珀 90–92%）与 `Hit50`（深紫/暗橙 90%），保证 6 档全部可区分；若原皮肤刻意将 `Best` 设为透明（如 `Rurudo`、`Mango233`），保留 `Hit300g` 透明并用内置金色 `300` 补齐 `Hit300`，杜绝 300 盲区 | `300g → Best`（保留隐藏 `300g` 习惯）、`200 → Cool`、`100 → Good`、`0 → Miss` |
| **通用清晰 6 档判定** | `universal` | 统一导出高对比渐变描边内置 6 档位图（`MAX / 300 / 200 / 100 / 50 / MISS`，含 `@2x` 与 `1x`） | 若原 `300g` 全透明，自动回退显示 `300 → Best`，四档完整可见 |
| **原皮隐藏 300g** | `hide300g` | 彩 300（`Hit300g`）全透明无遮挡，`Hit300` 及以下 5 档采用原皮及派生贴图清晰提示 | 强制 `Best` 透明，仅显示 `Cool / Good / Miss` |
| **通用清晰判定（隐藏 300g）** | `universal-hide300g` | 彩 300（`Hit300g`）全透明无遮挡，其余 5 档采用内置高对比 `300 / 200 / 100 / 50 / MISS` | 强制 `Best` 透明，仅显示 `Cool / Good / Miss` |

- 当 Malody 源皮肤缺失所有可用判定贴图时（如引用旧版内置贴图且未提供 `skin.dll`），自动回退至内置通用 6 档判定，避免全空判定。

---

## 二、修复 Malody 4.x 拉伸面身（`type=2`）异常变暗问题（如 Nahida 看不见面身）

- **根因定位（已实机验证）**：
  1. Malody 4.3.7（Cocos2d-x 2.x）在加载 PNG 时会预乘 Alpha（`RGB_tex = RGB × α`），普通 `CCSprite`（音符头/尾帽 `tex`/`tex3`）使用 `GL_ONE`，渲染出真实亮度；但 `type=2` 拉伸面身自绘四边形使用了 `GL_SRC_ALPHA`，导致对预乘贴图做二次 Alpha 相乘（最终像素为 **`RGB × α²`**）。
  2. 以 `Nahida` 为例：原面身 `notelc.png` 为 `RGBA(255,255,255,102)`（40% 白），在原生 Malody V 及 4.3.7 尾帽处渲染为清晰的 `RGB(102,102,102)`，但在 4.3.7 拉伸面身处暴跌为 `255 × 0.40² = RGB(41,41,41)`（仅 16% 亮度，与纯黑轨道融为一体几乎看不见）；`Mango233`（`α=128`）也从 `115` 暴跌为 `58`。
  3. 同时 `Nahida` 多张贴图原尺寸为 `2292×2000` / `2133×2000`，超出 4.3.7 安全贴图边长 `2048px`。
- **通用修复（`ReverseSkin.cs`、`ReverseNotes.cs`、`OsuToMalody.cs`）**：
  - 仅在输出面向 Malody 4.3.7 实机运行的 `.msz` 且为 `type=2` 拉伸面身时，自动对半透明像素施加精确逆补偿 **$\alpha' = \sqrt{\alpha}$**（`0` 与 `255` 保持不变），同时将输出给 4.3.7 的超大 PNG 等比限幅至 `≤ 2048px`；面向 Malody V 与 osu!mania 导出时保持原始直通 Alpha 不变。
- **隔离 Malody 4.3.7 实机验证**：
  - 修复后在隔离 Malody 4.3.7 中实测 `Nahida`：`body`、`mid body`、`tail` 三处渲染实测全为 **`RGB(102, 102, 102)`**（与原生 Malody V `102,102,102` 零误差一致、尾帽无缝衔接，不限帧游玩 **1952 FPS**）。

---

## 三、全量回归验证

- `tests/verify-osu.py`：**9/9 组全部通过**（新增第 8 组覆盖四档 `--judge` 双向验证、透明 Best 自动补金 `300`、以及 4.x 拉伸面身 $\sqrt{\alpha}$ 补偿，外加 26/26 本地真实 osu! 皮肤）。
- `tests/verify-reverse.py`（6/6 含 12 份真实 V 包）与全部正向 4.x → V 回归测试（`verify-generic.py`、`verify-sprites.py`、`verify-native-notes.py`）全部通过，零回归。
