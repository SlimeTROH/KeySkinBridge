# KeySkinBridge (Malody & osu!mania 皮肤双向转换器)

**[下载最新版 Windows 单文件 EXE](https://github.com/SlimeTROH/KeySkinBridge/releases/latest/download/MalodyKeyBridge.exe)** · [国内下载（CNB）](https://cnb.cool/SlimeTROH/ManiaBridge/-/releases/download/v2.1.17/MalodyKeyBridge.exe) · [完整压缩包和更新说明](https://github.com/SlimeTROH/KeySkinBridge/releases/latest)

> **Version**: `2.1.17`<br>
> **Authors**: **SlimeTROH · Gemini · GPT**  
> **Osu 模拟脚本提供**: **Anson_98**

**KeySkinBridge** 是一款面向 Windows 的单文件、零外部依赖 **Key 模式皮肤双向转换与增强工具**，支持 **Malody 4.x (`.msz`) ↔ Malody V (`.msp`) ↔ osu!mania (`.osk`)** 互转，内置 **投机取巧（面尾缩短 / Percy LN）**、**多比例静态预览与 HUD 拖拽布局**、**实时判定条（Hit Error Bar，支持 osu! 5 色与单开 Malody 3 色）**，以及为 Malody V 打造的 **实时 osu!mania Score v1 / v2 / lazer 判定模拟系统（OsuSim）**。

---

## 2.1.17 · 本机皮肤、直轨布局与更新

- 点击「本机 Malody V 皮肤」直接搜索、批量添加已安装的 Key 皮肤。找不到时可手选游戏目录或 skin 文件夹。默认导出到下载目录下的「Malody V 皮肤」，已指定的输出路径优先。原安装文件保持不变。
- 添加 osu! 计分后，默认隐藏 Malody 和 osu! 判定图，保留 Malody 连击。两套判定图可任选一套开启。普通转换和单开判定条保留原判定。原包已有选项时，可用「读取原布局」沿用之前的选择。
- 在「布局」页开启「调整直轨」，拖中间移动，拖左右边缘调宽，也能输入中心位置和总宽。仅支持平面直轨，按画面宽度的百分比应用到本批各键数。斜轨或异形皮肤请关闭此项。第三方脚本动态控制的装饰和触区可能有差异。
- 工作台默认每次启动检查稳定版，支持增量、完整包回退和保留文件名。命令行转换不检查更新。2.1.16 及更早的版本需要手动下载一次。[发布与镜像配置](docs/automatic-updates.md)

## 2.1.16 Malody V 皮肤选项指南

首次打开转换器时会弹出设置指南。之后可按 F1，点击「Malody V 皮肤选项」再次查看。已读状态按 Windows 用户保存在 `%LOCALAPPDATA%\KeySkinBridge\malody-v-guide.seen`，命令行不会弹窗或写入已读状态。

1. 在 Malody V 中选好皮肤，打开一首键数对应的歌曲，开始游玩后点「暂停」。
2. 在暂停菜单中打开「设置」，找到「皮肤变量」，调整当前皮肤提供的选项。
3. **必须退出歌曲，回到选曲界面后重新进入，设置才会生效。** 只点「继续」不会应用新设置。

## 2.1.15 图片格式兼容

4.x 皮肤中的静态 WebP 图片即使取名为 .png，也能在预览和转换时按实际格式读取。导出到 V 时写入标准 PNG，保留原图透明度。遇到无法解码的图片，运行记录会指出对应文件。读取 WebP 需要 Windows 支持该格式，缺少解码器时可安装「WebP 图像扩展」。已经转换好的包不需要该扩展。

## 2.1.14 提前松手后的长条显示

在转换到 Malody V 的皮肤中，提前松手时，剩下的面身和面尾继续下落。开启「投机取巧」后，照常缩短面尾。显示修复保留原有判定、计分和重接规则。开启 Turbo 尾判后，如果游戏已经判了 Miss，画面上的剩余部分不会让这一判定失效。

请用新版重新导出并导入皮肤。已有转换包可选 V 作为目标，启用面尾缩短并填回原值（未缩短时填 0）。手改过绘制脚本的皮肤建议从原皮重转。

## 2.1.13 长条显示修复

- 转换到 V 的皮肤跟随游戏的动态滚动距离。修复部分 osu!mania 谱面中长条接近判定线时瞬移，以及短条提前命中后过早消失的问题。
- 判定条保留最近 60 次有效命中，越新的越亮。停手保留刻度和均值，新命中挤掉最早记录，重开清空。开启尾判时有效松手也占一个位置。
- **旧皮肤包不会自动更新。** 使用新版重新导出、导入，并在 V 里选中新包。已有转换包可以选 V 为目标，按原配置勾选计分和判定条再导出。已修改过的自定义绘制脚本可能无法自动升级。

## 2.1.12 队列显示修复

导入和转换期间，皮肤队列保持深色背景。已经导出的皮肤无需重转。

## 2.1.11 上隐遮挡

在转换页启用黑色矩形遮挡，适用于 Malody 4.x 和 V，同版本也可调整。可调宽高、下沿渐变、不透明度及位置。命令行用 `--sudden 30,60,25,100,50,0`，依次为高、宽、渐变、不透明度、左右和上下位置的百分比。位置按剩余空间计算，0 表示靠左或靠上。将不透明度设为 0 可移除工具生成的上隐。

## 2.1.10 判定条（历史版本）

时间淡出已在 2.1.13 改为按最近 60 次命中显示。开启 Turbo 尾判后，Score v1 合并头尾计分，Score v2 和 lazer 分开计分。有效松手的偏差会显示在判定条上。仅开启判定条时使用 V 上报的命中事件。

## 2.1.9 游玩画面调整

- **小手手模式**适用于 Malody 4.x 和 V 输出。开启后将设计画面等比放入屏幕，再按 40%–100% 居中缩放，四周补黑。默认 80%。选择相同的源和目标版本也能单独调整。选 100% 可以撤销本工具保留的缩放。
- **自动避开原皮肤 UI** 默认开启。按皮肤和键数分别计算分数、准度、彩黄比、统计与判定条的位置。手动改过的位置会固定。「重新避让」保留字号和判定条大小，重算位置。运行时移动或由第三方脚本生成的元素可能重叠。
- **判定条**在独立计分时优先使用输入事件时间，保留小数位置，刻度带有辉光。自动演奏和本身量化的输入仍会出现重合刻度。
- 命令行可用 `--small-hands 80 --aspect 16:9`。同版本使用 `--to 4x` 或 `--to v`。`--no-auto-hud` 关闭自动避让，`--osu-*-pos` 显式指定的组件保持原位。

V 的缩放需要客户端开放 Unity 脚本接口。4.x 用脚本在常用屏幕比例之间插值，斜轨、动态动画及系统默认控件可能有差异。预览的设备比例只影响画布。

## 核心特性

### 1. 三端双向皮肤转换（3K–10K）
- **Malody 4.x (`.msz`) ↔ Malody V (`.msp`)**
  - 支持 2D / 3D / 斜轨 / 扇形 / 多方向触区 / 混合触区 / 补间动画 / 图集 / 九宫格切边与音效双向转换。
  - 常规直轨自动优先使用 **V 原生音符**。复杂几何、分段贴图等继续使用兼容绘制。勾选高级选项（`--native-notes`）可额外对斜轨尝试原生模式。
  - V → 4.x 自动补偿 4.3.7 拉伸面身 Alpha 二次预乘变暗（$\sqrt{\alpha}$ 补偿）。
- **osu!mania (`.osk` / `skin.ini`) → Malody 4.x & Malody V**
  - 完整对齐 `ppy/osu` Legacy Mania 坐标系（`480p / 768p / @2x`）、`HitPosition` 底对齐、`-0` 动画优先、`KeysUnderNotes`、`UpsideDown`、`NoteBodyStyle` 与位图计分/血条/打击音效。
  - 智能解析 40k–100k 超长 Percy LN 贴图：自动提取内嵌圆角/渐变面尾帽并保留原皮自带投机取巧长度。
- **直轨 Malody 4.x / Malody V → osu!mania (`.osk`)**
  - 严格校验纯 2D 垂直直轨（自动拦截 3D 透视 / 斜轨 / 扇形并提示），输出 `Version: 2.7` + `@2x / 1x` 双分辨率 `.osk`。
  - 自动过滤轨道外互动挂件、严格整数布局锁紧判定对齐、消除 `blend=1/2` 特效黑底，内建清晰通用连击与 ACC 位图字体，并提供 4 种判定映射模式（原皮派生 6 档 / 通用清晰 6 档 / 隐藏 300g 等）。

### 2. 投机取巧（面尾缩短 · Percy LN）与同版本调整
- 默认推荐 **`60 px`**（可调 `0–300 px`，基于 720p 基准），未开启覆盖时自动保留原皮自带缩短量，开启时以设定值替换原缩短量，重复调整不叠加。在 V 中，长条足够长时按设定缩短。缩短量大于零时，按同轨普通音符的可见厚度保留面身和面尾，原条更短时只向面尾方向补足显示长度。面头够厚时仍可缩到仅剩面头。此项只改变显示，按下和松开的判定时间不变。
- 支持 **同版本投机取巧模式**（`--to lncut`，不转游戏版本，生成新副本）：
  - **osu!mania → osu!mania**：无损平移或生成 Percy LN，不破坏原皮其余素材。
  - **Malody V → Malody V**：同版本调整保留原素材、判定和滚速。启用面尾缩短时，提前松手不会额外隐藏整根长条。

### 3. 队列和布局编辑
- 双击所选项可切换预览键数、拖动计分组件和设置面尾缩短。预览使用所选比例和音符首帧，不执行游戏脚本。
- 取消会放弃本次编辑。应用后对队列中所有兼容项生效。支持停止后继续、重试失败项和查看运行记录。

### 4. Malody V 实时 osu!mania 判定模拟（OsuSim · 原脚本思路提供：Anson_98）
在「转为 Malody V」和「Malody V 同版本模式」下均可开启，与原皮肤原生 Malody Acc/Score 共存：
- **独立实时 Note-Lock 状态机**：绕过 Malody Judge E 窗口裁剪，支持高频纵连防跳键、精确 Note Lock 与长条重接判定，AutoPlay（Marlo）自动回退 `OnHit()` 引擎。
- **全自动识别**：自动检测 Malody V Turbo 尾判开关（`JudgeAtEnd`）、同目录 `.osu` 谱面 `OverallDifficulty` 与倍速 Mod（Dash `1.2x` / Rush `1.5x` / Slow `0.8x` / Turbo 自定义倍速）。
- **完整覆盖三种计分规则 × 尾判开关**：**`Score v1`** / **`Score v2`** / **`osu!lazer`**（Classic 100 万封顶，加倍速 Mod 亦不超 100w；倍速判定窗按 lazer 官方「先乘倍速再取整 `+0.5`」）。无尾判下需按住进入最低尾判区间才按满判尾结算（提前松太多判 MISS、过按不罚、超短面安全结算，且 v1 面头早打 `(W.meh, W.miss]` 尾区有按住判 50）；有尾判完全对齐 osu! 官方规则。详见 [OsuSim 判定逻辑与边界案例规格书](docs/osusim-judgement-spec.md)。
- **实时判定条（Hit Error Bar）与计分动画**：
  - 支持可拖动、可缩放（`40%–250%`）的屏幕中央下方实时打击偏移判定条（含 60 次命中记录与移动平均指示标）；**可脱离 osu! 计分独立开启**，未开 osu! 计分时自动切换为 Malody 原生 3 档判定颜色区间（`BEST / COOL / GOOD`，自动适配判定 A–E 与倍速）。
  - 右侧实时显示当前模式（如 `OD8.0 Lazer · 尾判关`）及 `彩300 / 300 / 200 / 100 / 50 / MISS` 实时计数与彩黄比（`MA`）。
  - 单开关二选一 **Osu 连击原位替换原连击**（隐藏原连击，防长条按住狂涨连击）。
  - **六档判定**和四档判定互斥。自动模式按键数读取原皮肤的判定贴图、动画和隐藏设置，缺少的档位用本机 osu!stable 默认图补齐。想让隐藏的彩 300 恢复显示，可选「通用（osu! 默认）」。
  - 便携版 osu! 可设置环境变量 KEYBRIDGE_OSU_DIR 指向安装目录。转换器仅将 osu!gameplay.dll 作为数据文件读取。未找到可用素材时使用内置备用图。转换出的皮肤可独立使用。
  - 自然结束后可显示成绩卡，在「计分选项」中可关闭。
  - 所有选项自动写入 Malody V 游戏内 **「`// 皮肤变量`」**，进游戏随时开关与调参。

---

## 快速使用

### 图形界面（GUI）
1. 运行发布包内的 EXE，或本地构建的 `outputs/MalodyKeyBridge.exe`。需要 .NET Framework 4.7.2+，可用 `--check-env` 诊断。
2. 将 `.msz` / `.msp` / `.osk` / `skin.ini` / `info.asm` 或皮肤文件夹拖入列表。
3. 选择目标格式，按需双击皮肤调整布局和计分选项，点击底部转换按钮。
4. F1 查看离线说明。4.x 原版素材库可在高级设置中指定。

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

# 纯直轨的中心和总宽，各为画面宽度的百分比。此例左边界 10%，右边界 60%。
.\MalodyKeyBridge.exe --convert --to v --track 35,50 --osu-sim --out ".\out" "D:\MalodyV\skin\example"
# --osu-judge6、--malody-judge 选择判定图；--osu-combo 启用 osu! 连击替换。

# 同版本投机取巧 / 注入 Malody V 实时 osu! 模拟或独立 Malody 实时判定条（不转版本）
.\MalodyKeyBridge.exe --convert --to lncut --ln-cut 60 --osu-sim --osu-od 8.0 --osu-mode lazer --osu-judge6 --out ".\out" ".\skin.msp"
.\MalodyKeyBridge.exe --convert --to lncut --hitbar --out ".\out" ".\skin.msp"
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

编译产物为单文件 `outputs/MalodyKeyBridge.exe`（自动将 `src/*.lua`、`src/*.xaml` 与 `src/Manual.txt` 嵌入资源）。

---

## 项目结构

```text
KeySkinBridge/
├── build.ps1                      # 单文件 EXE 构建脚本
├── src/                           # C# 核心转换器、WPF GUI 与嵌入式 Lua 适配脚本
│   ├── Program.cs                 # CLI 与启动入口
│   ├── Studio.cs / Batch.cs        # 桌面队列与转换设置
│   ├── LayoutEditor.cs / Stage.cs / PreviewData.cs  # 预览与布局
│   ├── *.xaml                     # 主界面、编辑页和控件主题
│   ├── Conversion.cs              # 格式识别与多向转换调度
│   ├── Translate.cs / VFormat.cs  # Malody 4.x -> Malody V 转换与 Protobuf 封装
│   ├── Reverse*.cs                # Malody V -> Malody 4.x 反向转换
│   ├── OsuSkin.cs / OsuToMalody.cs / MalodyToOsu.cs  # osu!mania 双向转换
│   ├── LnCutAdjust.cs / LnCutStandalone.lua          # 同版本调整与长条缩短
│   ├── OsuSim.cs / OsuSim.lua     # Malody V 实时 osu!mania 模拟 HUD 与 Note-Lock 引擎
│   └── *.lua                      # Malody V 运行时适配脚本（贴图、计分、动画、清理等）
├── tests/                         # 自动化回归测试套件（Python + xLua）
└── docs/                          # 技术规格书、验收报告与版本发布说明
```

---

## 技术文档与发布记录

- [2.1.17 本机皮肤、直轨布局与增量更新](docs/release-2.1.17.md)
- [2.1.16 Malody V 皮肤选项指南](docs/release-2.1.16.md)
- [2.1.15 图片格式兼容](docs/release-2.1.15.md)
- [2.1.14 提前松手后的长条显示](docs/release-2.1.14.md)
- [2.1.13 长条显示修复](docs/release-2.1.13.md)
- [2.1.12 队列显示修复](docs/release-2.1.12.md)
- [2.1.11 自定义上隐遮挡](docs/release-2.1.11.md)
- [2.1.10 小手手模式、全新工作台与判定条](docs/release-2.1.10.md)
- [2.1.5 圆头、判定与卡顿修复](docs/release-2.1.5.md)
- [2.1.4 皮肤判定与帧耗时探针](docs/judgment-and-frame-probe.md)
- [2.1.3 性能审查、测试结果与升级方式](docs/release-2.1.3.md)
- [2.1.2](docs/release-2.1.2.md) · [2.1.1](docs/release-2.1.1.md)

- [2.1.0 桌面重构与审查记录](docs/release-2.1.0.md)

- [OsuSim 实机回放核验与已知偏差](docs/osusim-replay-validation.md)
- [OsuSim 历史判定规格与边界案例（2.1.2）](docs/osusim-judgement-spec.md)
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
