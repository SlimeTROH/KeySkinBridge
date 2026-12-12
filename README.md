# KeySkinBridge (Malody & osu!mania 皮肤双向转换器)

> **Version**: `2.0.0`  
> **Authors**: **SlimeTROH · Gemini · GPT**  
> **Osu 模拟脚本提供**: **Anson_98**

**KeySkinBridge** 是一款面向 Windows 的单文件、零外部依赖 **Key 模式皮肤双向转换与增强工具**，支持 **Malody 4.x (`.msz`) ↔ Malody V (`.msp`) ↔ osu!mania (`.osk`)** 互转，内置 **投机取巧（面尾缩短 / Percy LN）**、**16:9 实时可视化预览与 HUD 拖拽布局**，以及为 Malody V 打造的 **实时 osu!mania Score v1/v2 判定模拟系统（OsuSim）**。

---

## 核心特性

### 1. 三端双向皮肤转换（3K–10K）
- **Malody 4.x (`.msz`) ↔ Malody V (`.msp`)**
  - 完整支持 2D / 3D / 斜轨 / 扇形 / 多方向触区 / 混合触区 / 补间动画 / 图集 / 九宫格切边与音效双向转换。
  - 修复 4.x → V 平铺面条按住静止、提前松手残余下落问题；支持可选 **V 原生音符模式**（`--native-notes`）。
  - V → 4.x 自动补偿 4.3.7 拉伸面身 Alpha 二次预乘变暗（$\sqrt{\alpha}$ 补偿），游玩帧数对齐原生皮肤。
- **osu!mania (`.osk` / `skin.ini`) → Malody 4.x & Malody V**
  - 完整对齐 `ppy/osu` Legacy Mania 坐标系（`480p / 768p / @2x`）、`HitPosition` 底对齐、`-0` 动画优先、`KeysUnderNotes`、`UpsideDown`、`NoteBodyStyle` 与位图计分/血条/打击音效。
  - 智能解析 40k–100k 超长 Percy LN 贴图：自动提取内嵌圆角/渐变面尾帽并保留原皮自带投机取巧长度。
- **直轨 Malody 4.x / Malody V → osu!mania (`.osk`)**
  - 严格校验纯 2D 垂直直轨（自动拦截 3D 透视 / 斜轨 / 扇形并提示），输出 `Version: 2.7` + `@2x / 1x` 双分辨率 `.osk`。
  - 自动过滤轨道外互动挂件、严格整数布局锁紧判定对齐、消除 `blend=1/2` 特效黑底，内建清晰通用连击与 ACC 位图字体，并提供 4 种判定映射模式（原皮派生 6 档 / 通用清晰 6 档 / 隐藏 300g 等）。

### 2. 投机取巧（面尾缩短 · Percy LN）与同版本调整
- 默认推荐 **`60 px`**（可调 `0–300 px`，基于 720p 基准），未开启覆盖时自动保留原皮自带缩短量，开启时按**绝对像素覆写（绝不叠加）**，完整保留原面尾形状。
- 支持 **同版本投机取巧模式**（`--to lncut`，不转游戏版本，原地调整）：
  - **osu!mania → osu!mania**：无损平移或生成 Percy LN，不破坏原皮其余素材。
  - **Malody V → Malody V**：非侵入式 `LnCutStandalone.lua` + Protobuf 原地修补，零破坏原判定与滚速。

### 3. 16:9 实时预览与可视化布局调整
- 点击主界面 **「实时预览与布局调整…」** 打开交互式 16:9 画布：
  - 拖动滑块实时预览长条缩短前后与读谱空隙变化。
  - 直接用鼠标拖拽 **OSU Score / OSU Acc / MA 彩黄比 / 6 档判定计数** 的屏幕坐标与字号，一键「自动避让原 Acc/Score」。

### 4. Malody V 实时 osu!mania 判定模拟（OsuSim · 原脚本思路提供：Anson_98）
在「转为 Malody V」和「Malody V 同版本模式」下均可开启，与原皮肤原生 Malody Acc/Score 共存：
- **独立实时 Note-Lock 状态机**：绕过 Malody Judge E 窗口裁剪，支持高频纵连防跳键、精确 Note Lock 与长条重接判定，AutoPlay（Marlo）自动回退 `OnHit()` 引擎。
- **全自动识别**：自动检测 Malody V Turbo 尾判开关（`JudgeAtEnd`）、同目录 `.osu` 谱面 `OverallDifficulty` 与倍速 Mod（Dash `1.2x` / Rush `1.5x` / Slow `0.8x` / Turbo 自定义倍速）。
- **完整覆盖四种判定组合**：无尾判 Score v1 / 无尾判 Score v2 / 有尾判 Score v1 / 有尾判 Score v2（无尾判下断条绝不扣 Acc、默认尾判满分；有尾判完全对齐 osu! 官方规则）。详见 [OsuSim 判定逻辑与边界案例规格书](docs/osusim-judgement-spec.md)。
- **丰富 HUD 与零 GC 流畅动画**：
  - 右侧实时显示当前模式（如 `OD8.0 V2 · 尾判关`）及 `彩300 / 300 / 200 / 100 / 50 / MISS` 实时计数与彩黄比（`MA`）。
  - 单开关二选一 **Osu 连击原位替换原连击**（隐藏原连击，防长条按住狂涨连击）。
  - 可选 **6 档判定贴图**，内置 osu!mania 风格浮现弹跳、MISS 重击下坠与平滑淡出动画。
  - **结算页常驻 Osu 成绩卡片**：自然打完谱面进入结算页时，自动在左上角空白区弹出最终 Score / Acc / 最大连击 / MA / 6 档判定卡片（零遮挡原结算 UI，纯 C# 点击即关、重开/下局或 45 秒自动清除，中途退出绝不弹窗，可在皮肤变量关闭）。
  - 全部热路径零 GC 深度优化（改用 Malody 原生编译 `SkinModuleBaseWrap`、活跃长条池过滤与预缓存向量），240 FPS 高密多长条实测零卡顿尖刺。
  - 所有选项自动写入 Malody V 游戏内 **「`// 皮肤变量`」**，进游戏随时开关与调参。

---

## 快速使用

### 图形界面（GUI）
1. 双击运行编译生成的 `outputs/MalodyKeyBridge.exe`（基于 .NET Framework 4.7.2+，单文件绿色运行）。
2. 将 `.msz` / `.msp` / `.osk` / `skin.ini` / `info.asm` 或皮肤文件夹拖入列表。
3. 选择目标格式、投机取巧像素或点击 **「实时预览与布局调整…」** 配置 osu! 模拟 HUD，点击「开始转换」。
4. 随时可点击界面右上角 **「使用说明…」** 查看内置离线说明。

> 如 4.x 皮肤引用了旧游戏自带素材，点击「选择 4.x 资源库」并指向 Malody 4.3.7 目录中的 `skin.dll`。

### 命令行（CLI）

```powershell
# 自动识别（4.x ↔ V；osu!mania → 4.x + V 双版本；省略 --ln-cut 时自动保留原皮自带投机取巧）
.\MalodyKeyBridge.exe --convert --out ".\out" ".\skin.osk"

# osu!mania 转为 Malody 4.x 或 Malody V（绝对像素覆写，不叠加；0 = 取消缩短）
.\MalodyKeyBridge.exe --convert --to 4x --out ".\out" ".\osu_skin_dir"
.\MalodyKeyBridge.exe --convert --to v --ln-cut 60 --out ".\out" ".\skin.osk"

# 直轨 Malody 4.x / V 转为 osu!mania (.osk)，可选判定映射与投机取巧
.\MalodyKeyBridge.exe --convert --to osu --ln-cut 60 --out ".\out" ".\straight.msz"
.\MalodyKeyBridge.exe --convert --to osu --judge universal --out ".\out" ".\straight.msp"

# 同版本投机取巧 / 注入 Malody V 实时 osu! 模拟（不转版本）
.\MalodyKeyBridge.exe --convert --to lncut --ln-cut 60 --osu-sim --osu-od 8.0 --osu-v2 --osu-judge6 --out ".\out" ".\skin.msp"
.\MalodyKeyBridge.exe --convert --to lncut --ln-cut 0 --out ".\out" ".\percy_skin.osk"

# 4.x -> V（可选 --native-notes / --stock）与 V -> 4.x（--reverse 等价于 --to 4x）
.\MalodyKeyBridge.exe --convert --out ".\out" --aspect 16:10 --thickness 100 --stock "C:\Games\Malody-4.3.7" ".\legacy.msz"
.\MalodyKeyBridge.exe --reverse --out ".\out" --aspect 16:9 ".\v_skin.msp"
```

---

## 从源码构建

环境要求：Windows + [.NET SDK](https://dotnet.microsoft.com/)（内置 Roslyn `csc.dll`）+ .NET Framework 4.7.2（系统自带或安装 Developer Pack）。

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

编译产物为单文件 `outputs/MalodyKeyBridge.exe`（自动将 `src/*.lua` 与 `src/Manual.txt` 嵌入资源）。

---

## 项目结构

```text
KeySkinBridge/
├── build.ps1                      # 单文件 EXE 构建脚本
├── src/                           # C# 核心转换器、WinForms GUI 与嵌入式 Lua 适配脚本
│   ├── Program.cs                 # CLI 与主界面
│   ├── PreviewForm.cs             # 16:9 实时预览与交互布局窗体
│   ├── Conversion.cs              # 格式识别与多向转换调度
│   ├── Translate.cs / VFormat.cs  # Malody 4.x -> Malody V 转换与 Protobuf 封装
│   ├── Reverse*.cs                # Malody V -> Malody 4.x 反向转换
│   ├── OsuSkin.cs / OsuToMalody.cs / MalodyToOsu.cs  # osu!mania 双向转换
│   ├── LnCutAdjust.cs / LnCutStandalone.lua          # 同版本投机取巧与零 GC 长条缩短
│   ├── OsuSim.cs / OsuSim.lua     # Malody V 实时 osu!mania 模拟 HUD 与 Note-Lock 引擎
│   └── *.lua                      # Malody V 运行时适配脚本（贴图、计分、动画、清理等）
├── tests/                         # 自动化回归测试套件（Python + xLua）
└── docs/                          # 技术规格书、验收报告与版本发布说明
```

---

## 技术文档与发布记录

- [OsuSim 四模式判定逻辑与边界案例规格书](docs/osusim-judgement-spec.md)
- [2.0.0 发布说明](docs/release-2.0.0.md) · [1.5.2](docs/release-1.5.2.md) · [1.5.1](docs/release-1.5.1.md) · [1.5.0](docs/release-1.5.0.md) · [1.4.0](docs/release-1.4.0.md)
- [兼容性验收](docs/compatibility-audit.md)
- [旧版脚本加载与坐标](docs/legacy-reader.md)
- [经典 Key 内置资源与布局](docs/classic-key.md)
- [斜轨和独立轨道几何](docs/geometry.md)
- [V 皮肤加载及游玩组件](docs/V-RUNTIME.md)

---

## 致谢

- **SlimeTROH** — 项目主导、需求设计、全流程实机测试与发布维护
- **Anson_98** — 提供 Malody V 实时 osu! 模拟核心脚本思路（`OsuJudge.lua` / `MalodyOsuCounter`）及判定边界校验
- **Gemini & GPT** — 核心架构实现、逆向对齐与性能优化
