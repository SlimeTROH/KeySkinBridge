# 1.4.0 发布说明

1.4.0 新增 **Malody V → Malody 4.x（`.msz`）反向转换**，同时修复 4.x → V 长条（面条）按住静止与提前松手继续下落两项核心手感问题。程序仍为 Windows 单文件 EXE（.NET Framework 4.7.2+，零外部 DLL），保留全部 4.x → V 功能、3K–10K 分包与 `--native-notes` 模式。

**4.x → V 用户请从原始 `.msz` 重新转换并导入新的 `.msp`**，以获取更新后的长条渲染与状态脚本。

---

## 一、4.x → V 长条手感修复

1. **按住后平铺面条静止不动**
   - 默认模式（`HoldTiles.lua` / `LanePaths.lua`）：平铺长条改为以**未截断的尾部坐标**（含轨顶外延 `tail[5]`）为锚点自尾向头铺设，松手或按住截头时纹理随音符同步稳定下滚；同时复用增量清尾（`prevQ`）与网格缓存，消除每帧 Lua 表分配。
   - V 原生音符模式（`NativeLayout.lua` / `Images.cs`）：`UISpriteRect::UpdateSpriteSize()` 会重置 `RectTransform.pivot` 和负 `localScale`，现改为构建阶段纵向预翻转平铺条 + 中心轴点 `(0.5, 0.5)` + `localRotation = Quaternion.Euler(180, 0, 0)`，确保平铺纹理朝向正确、无接缝且稳定下滚，且维持零每帧脚本开销。
2. **未完全接完提前一点松手后残余继续下落掉出屏幕**
   - `NoteBehavior.lua`：对所有多段长条保留玩家在 Malody V 中设置的 `hold_adjust`（仅对单图长条使用 `mode.None`），不再在多段长条上把 `cex` 强行改回 `false`，使触发 `Hold_End` 容差区松手的长条立即退役清除；在 `hit()` 增加 `grade == 0` 防护避免读取陈旧状态；当 `hold_adjust ≠ None` 且长条收口（`headRatio >= 1`）时及时隐藏头帽，消除底部残留。

### Malody V 240 FPS 密集谱实测

本机隔离 Windows Malody V（`player-1334`，1920×1080 离屏渲染，目标 240 FPS，63 活动音符密集谱，自动打击；另在 11 组含 `hold_adjust = 1/2/3` 及 2.5 秒超屏长条的专项用例中逐帧截图核验滚动与退役，退出均确认 `ENV disposed=true`）：

| 皮肤 | 模式 | 提交中位数 p50 (ms) | 提交 p95 (ms) | 帧间隔 p50 (ms) |
|---|---|---:|---:|---:|
| Nahida（原生 V 参考） | 原生 V | 0.896 | 1.255 | 4.164 (240 FPS) |
| Arrow（默认平铺，`prevQ` 增量清尾） | 默认模式 | 0.666 | 1.309 | 4.166 (240 FPS) |
| Arrow（`--native-notes`） | V 原生音符 | 0.885 | 1.229 | 4.163 (240 FPS) |
| Rhythm Master（348 精灵斜轨） | 默认模式 | 1.230 | 1.851 | 4.164 (240 FPS) |
| MuseDash（HoldQuads） | 默认模式 | 1.297 | 1.857 | 4.163 (240 FPS) |

---

## 二、V → 4.x（`.msz`）反向转换

直接拖入 Malody V 的 `.msp`、已解压的 V 皮肤目录、`info.asm` 或带外层包装的 `.zip` 即可自动识别方向并输出 4.3.7 可导入的 `.msz`（也支持与 4.x 皮肤混合批处理，命令行可用 `--reverse` 或 `--convert` 指定方向）。

### 逐项逻辑对齐

- **层级与 3D 透视（`ReverseLayout.cs`）**：
  - 屏幕层（Layer 1 / 4）严格落在 `zindex [-500..0]` 与 `[100..900]`，避免误入 4.3.7 的 3D 透视容器（`1..98`）。
  - 轨道层（Layer 2 / 3）按 `1680×20000` 轨道平面线性映射到 4.x 倾斜平面（`zindex 1..9` / `11..98`，音符位于 `z=10`），精确对齐 `ApplyBasicParam`、`ApplyImageSize`、`ApplyFlip` 及 `anchorNote` 按轨定位。
  - **九宫格烘焙（`ModuleImage` 字段 10 `[left, top, right, bottom]`）**：按 `1 贴图像素 = 1 V 布局单位` 预烘焙九宫格贴图并去重缓存（`kb_slice_*.png`，单边上限 2048px），并对超高轨道边栏自动裁剪至可视顶界，消除顶栏文字拉伸残影并完整还原 3D 轨道底部细节，零运行时性能损耗。
  - **基础补间动画（字段 20）**：映射为 4.x `:kb_mN` 动作（淡入淡出、位移、缩放、旋转、颜色、循环/往返与缓动）。
- **音符与轨道（`ReverseNotes.cs`）**：支持 V1（subtype `1/3`）与 V2（subtype `7/6`）单键与长条、2D/3D（修复高倾角如 `51°` 下远端尺寸越界塌陷问题）、小节线 `bar`、触区 `touch`，以及正转 `--native-notes` 往返时长条面身自动回正。
- **判定、计分与 HUD（`ReverseHud.cs`）**：支持 `4800`/`4801` 及单档判定（含静态与动画帧组，统一修复初始 `opacity=0` 导致 4.3.7 判定隐身问题）、快慢指示 `hit-fast`/`hit-slow`、血条 `hp-1..2` 与进度条 `progress`（含竖排旋转条与脚本进度条）、位图计分/连击/准确度/最大连击、谱面元信息文本及 `@best/@cool/@good/@miss` 判定音效；自动过滤脚本 `Init()` 隐藏与 Lua `.Text =` 动态计算的占位文本（保留 `{title}` 等真实谱面变量）。
- **交互与装饰对象（`ReverseObjects.cs`）**：支持三段打击特效 `hit-1..N`（`trigger 15`）、键帽切换与按键光 `key-1..N`/`press-1..N`（`trigger 7`，保护共享底图并兼容桌面宠物叠层）、`pause`/`skip`、静态图/帧动画/色块/视频，以及 KeyBridge 正转包 `KeySprites.lua`/`HitEffects.lua` 往返恢复；安全过滤轨道遮罩 `Cover`（`usage=6`）、`ScriptValue`（`usage=98`）、动态曲绘/头像（`res=1..3`）与判定严格度叠层（`source=14` 仅保留默认档）。

### Malody 4.3.7 真机渲染与不限帧实测

本机隔离 Windows Malody 4.3.7（隐藏桌面离屏渲染，`fps_unlimit=true`，同一 4K 测试谱，所有转换包与原生基准日志一致、游玩零报错）：

| 皮肤 | 类型 | 实测帧数 (FPS) | 平均帧时 (ms) | 说明 |
|---|---|---:|---:|---|
| Native-Arrow | 原生 4.3.7 基准 | 1953 | 0.51 | 原生 2D 基准 |
| Native-RM | 原生 4.3.7 基准 | 2113 | 0.47 | 原生 3D 基准 |
| `[lzx] 4K Rhythm Master Plus` | V → 4.x (3D 48°) | 2015–2135 | 0.47–0.50 | 九宫格血条框、3D 键位与镜像对齐 |
| `[lzx] 4K Rhythm Master Plus (2)` | V → 4.x (3D 48°) | 2101 | 0.48 | 极简无判定变体 + Bongo Cat 交互 |
| `Rurudo 4K VI` | V → 4.x (2D) | 1968–2034 | 0.49–0.51 | 含 Auto 击打特效验证 |
| `4K RM Future` | V → 4.x (3D 51°) | 2014–2078 | 0.48–0.50 | 九宫格顶栏与 3D 边栏、35 帧判定动画 |
| `Nahida key skin [4K]` | V → 4.x (2D) | 2024–2140 | 0.47–0.49 | 竖排旋转血条、圆形音符与 Auto 验收 |
| `Mango233 4K Skin` | V → 4.x (2D) | 1919–1991 | 0.50–0.52 | 竖排旋转血条/进度条、透明 Best 判定 |

同时通过 Win32 `WM_DROPFILES` 在隔离 4.3.7 中实测拖拽 `.msz` 原生导入：`4K RM Future.msz` 全部 224 个文件自动解包至 `skin\4K RM Future` 且 `preview.json` 与 `script-key-4K.mui` 就位。

---

## 三、测试覆盖与已知边界（分项如实统计）

- **独立公开真实 V Key 皮肤**：6 套（均为 4K，见上表），全部通过转换、正向往返复读与 4.3.7 实机截屏/帧数核对。
- **同源历史修订版**：9 份（`Jacky-Lzx-rev-*.msp`），全部通过转换与正向往返复读。
- **KeyBridge 正转往返验证**：21 份 3K–10K 正转皮肤（覆盖默认模式与 `--native-notes`，含 3K–10K 内置验证包、Arrow、RM、MuseDash、Lwy Circles 7K、Cat Walk 10K、Dance Cube 6K、Winter Hex 7K），全部通过反向转 `.msz` 及再次正转往返校验。
- **合成自动化测试（`tests/verify-reverse.py`）**：覆盖 3K–10K 全键数、2D/3D、V1/V2 音符、九宫格、目录/`info.asm`/嵌套 `.zip`、同名编号、混合批处理与坏包隔离、缺失素材降级、7 项安全/异常拦截，外加 4 份真实非 Key/损坏 `.msp`（Catch mode 3、Slide mode 7 ×2、损坏 Protobuf）全部干净拒绝。
- **4.x → V 全量回归**：16 项自动化测试套件全部通过（含 30 份实包 `GameAssembly.dll` 解析与 7 项原生 IL2CPP 运行时验证、40 份经典包与 LoveLive 9K 560 音符验证）。
- **已知边界**：
  1. Malody 4.3.7 不支持 Lua 脚本运行，V 皮肤中由 Lua 实时驱动的逻辑（实时 KPS/NPS、偏移阴影条、倒计时、BPM 闪烁、动态曲绘/头像、轨道遮罩 Cover、连击/完曲触发器及多档严格度切换）无法在 4.3.7 执行，已静态省略或以日志提示。
  2. 当前公开收集到的 6 套独立第三方 V Key 皮肤均为 4K；3K 与 5K–10K 反向路径由 3K–10K 合成夹具与 21 份 3K–10K 正转往返包覆盖，尚未收集到独立第三方 5K–10K 原生 V 皮肤包。
