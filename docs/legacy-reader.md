# Malody 4.3.7 Windows：Key 皮肤源格式核对记录

样本程序：`malody.exe`（x86，映像基址 0x400000，SHA-256 `d0cf9ecb493f3fdbd1e3ce48cbfad06ef816d19931ab0c51d9e9655f5eb63ce3`）。下列是这个 Windows 版本的 VA；其他 4.x 小版本、Android 和 iOS 的地址不相同。此文件区分旧版能读取的内容与转换器能重建的行为。未将原程序或素材编入 EXE。

| 检查路径 | 二进制证据 | 转换行为及边界 |
| --- | --- | --- |
| Key 入口 | 0x5AF8AB 从谱面取键数，格式化 `script-key-%dK.mui`。0x5AF917 交给加载器，0x5A96E0 检查入口是否可用。0x49251F–0x492525 允许 .mc 的 4K–10K。0x47F2E9–0x47F2F9 在旧版 osu!mania 路径允许 3K–10K。 | 3K–10K 分别输出，文件名大小写不敏感，支持子目录。通用 `key.mui` 可由轨道定义推断键数。 |
| 读脚本 / 指令 | 0x510da0 打开，0x50d5c0 读行，0x50ddae 用 64 位基数 131 哈希分派，再比较实参 | 原生命令：`if endif unit version apply angle define texpack del include includex best cool good miss wipe`。拼错的 `@verison` 不能算版本声明。可见提示未映射指令。与原生 Windows 4.3.7 一致，跳过分支时只找下一个 @endif，不是嵌套栈；@else 不是其指令 |
| 平台与宽高比 | 0x50d3e0：windows 为真；ios、mac、android、touch 为假；phone / phonex 读取运行时标志；0x50d55a–0x50d573 以浮点宽除高，严格 greater 比较，`<r` 是其反面，故 **包含相等** | Windows 桌面配置；按所选源宽高比计算；裸数字和 `>r` 均严格大于。pc/desktop 与 nK 条件是兼容扩展 |
| include | 0x50e6c6 切分可选的首个条件；0x50e786 / 0x50e7a1 递归进入；0x50e7d9 给匹配的 includex 设置当前文件退出标志，下一次 0x50dac5 检查 | `@includex other.mui` 和 `@includex <1.6 other.mui` 都支持；只退出当前文件。文件缺失执行剩余可用定义并报告；不会伪造缺失脚本 |
| 定义、运算与坐标 | 0x50e340 在声明时按 Y 轴求值并保存 float；0x50b6b0 扫描 `%/x/w/{...}/+/-`，其中 w 是屏宽/1280；0x50f7a7–0x50f818 在**读取该行**时取目标位置/尺寸；缺少同编号项时退回父名称上未编号项 | 捕获定义、单位、父基准、引用节点当时的位置；固定像素和百分比在归一化前求值。保持 text 中的游戏动态占位符。乘除和括号属工具扩展；不模拟非法字符串的逐字符容错 |
| 分组 / 删除 | 0x50e84a 遇到 `+group` 更换组名；0x50bb90 创建或复用节点；0x50de48 从注册表及绘制列表移除 @del 对象；0x510aab 为多个对象累计位置及尺寸，0x510b22 是 tag/zindex 增量；0x510bb0 是 rotate/opacity 增量（先截断上一项） | 节点范围、离散列表、组名、$ 步长、@del。组名不是一张新图片；游戏其他模式动态实例化组的行为不能算 Key 绘制已支持 |
| parent 与装饰实例 | 0x510553–0x510644 记录父节点并以其尺寸求后续百分比。0x50BC65 为未指定组名的下划线节点分配默认组。0x5AABEE 逐个实例化默认装饰，0x50AA0E 要求被引用的父节点已存在 | 还原父锚点、旋转、局部坐标和同层创建顺序。支持有效的平面父子关联，另有 xLua 测试覆盖移动、缩放、显隐、重试和重复初始化。动态 3D 投影与裁剪仍有偏差 |
| 属性 | 0x50ef20–0x50f079 识别 action/hover/leave/press/release/motion；0x50f4a5–0x51091d 的普通属性分派见下表 | 读取时保留属性并不等于 V 逐项支持；详见其他转换记录 |
| 判定音 | 0x50df31 判断本地文件存在，0x50df76–0x50e05d 按判定绑定文件，0x50e250 识别 apply soundend | 提供已存在的 best/cool/good/miss/wipe 音频路径及 soundend 标志给输出器 |
| BMS 背景动画 | Key 在 0x5AAD2F 查找 `bga`。0x5AAD4F–0x5AAD54 只接受类型 2（`ChartBMS` 的 0x483990）。0x5AAD6F 读取尺寸，0x5AADA6 应用节点样式，0x5AAE0F 将谱面里的动画列表交给 BGAPlayer。 | 本机 V 在 0x98C614–0x98C738 将 BMS 分层事件写入解析器的私有列表 `ish.zsq`，在 0x990B1A–0x990C49 换算时间和排序。用两个 BMS 图层做原生解析检查时，列表里有两条事件，返回的游玩谱面没有该列表，BGA 和视频元数据也为空。转换会提示 `bga` 布局无法迁移。普通谱面背景与皮肤的视频模块各有独立路径。 |
| 无 Key MUI 的原生皮肤 | ModeLayerKey 按键数查配色、按轨宽重复长条纹理，并独立创建判定、按住和命中特效 | 详见 [经典 Key 原生路径与验证](classic-key.md) |

BMS 无界面复查使用一个 120 BPM 夹具，声明 `#BMP01 base.png`、`#BMP02 overlay.png`，以 `#00104:0100`、`#00107:0002` 分别触发基础层和叠加层，并加入 `#WAV01 sound.wav` 和 `#00111:0100` 等普通键音事件。按 `tests/verify-player-parser.py` 的方式初始化本机 IL2CPP，只替代 Unity 日志的内部调用，并在测试进程内设置 `cgp.show_bga=true`。调用 Framework 程序集的 `Malody.Chart.isf.CreateFromFilePath` 与 `Parse(false)` 后，`ish.zsq` 含类型 1、2 的两条记录，文件名分别为 `base.png` 与 `overlay.png`。同次解析返回一份 Key 谱面。该对象的字段无 `BGAItem` 列表，`GetSpecialMeta` 的 `BGAV4=6`、`Video=7`、`BGA=9` 均返回空串。

普通属性名称（以局部指令点和通往对应参数处理分支的哈希比较确认）：align, lang, tex, fix, pos, tag, etag, file, flip, size, part, rect, show, skew, text, type, anchor, count, array, blend, color, frame, fsize, react, zindex, parent, rotate, toggle, opacity, padding, interval。事件绑定另行分派。

### 安装目录与素材路径

4.3.7 在 0x5E0D67 选择可写的 `skin/` 目录，在 0x5E0D78 解压 .msz。游玩时 0x5C0325–0x5C033F 从选中的皮肤目录读取入口，0x5C036A–0x5C0388 检查共享的 `skin/` 内的同名入口，0x5C03F9 回退到资源库。0x510DD3–0x510DE4 优先检查磁盘文件。0x50E771–0x50E786 以当前脚本目录拼接包含路径。素材读取函数 0x50B9B0 先查询不带目录及带目录的图集帧，再尝试对应的独立贴图。

转换器接受单个已安装皮肤目录，将其内的完整相对路径与压缩包路径同等处理。共享资源请使用旧安装目录内可用的皮肤目录或 `skin.dll`。独立皮肤包的作用域以它自己的目录为界。

选中皮肤的资源预加载从 0x4FF550 开始。0x4FF72F–0x4FF835 仅枚举皮肤目录的根层文件。0x4FF89A–0x4FF99D 先注册图集，0x4FFA95–0x4FFB3C 再注册独立贴图。这里允许后注册的同名资源覆盖旧项。1.3.11 转换时让根层散图优先于同名图集帧，子目录素材仍可按显式图集或相对路径查找。

### Key 谱面的滑击音符

4.3.7 的 MC 读取路径在 0x4B5625 读谱面音符的 `type`。Key 在 0x4B5737 进入读取 `column` 的分支，0x4B5A35–0x4B5A3A 将 `type=5` 写成 `HitObjectKey` 的 `0x2000` 标记，保存谱面时在 0x496358–0x4963B2 写回 `type=5`。Key 皮肤的 `touch type=4` 在 0x5AAF3C–0x5AAF50 选择 `JudgeLogicLiveTriangle`。其 0x53767B–0x53768F 识别该标记，在对应的输入分支拒绝触发。绘制方面，0x5AC4CC 将音符标记交给 `KeyNoteSpriteFactory`，0x4F323B 仅按 `0x80` 区分点按和长按贴图。

V 的 `ParserMC.CreateNote` 对 MC Key 在 RVA 0x9916B9–0x9916BC 转到 0x991ADA。0x991B16–0x991B74 创建 `NoteKey`，复制 `column` 并按有效的 `endbeat` 设置长按。旧版 `type=5` 经过这条路径只产生普通点按或长按。V 的 Cube 专用音符另走 RVA 0x992B50 的 `MakeNoteCube`，用谱面 `dir` 选择滑击。Key 皮肤转换保留现有 V 谱面的音符类型与判定。舞立方皮肤可以迁移轨道和触区，旧 Key 谱面的滑击判定由 V 的谱面导入能力决定。所提供的舞立方皮肤包没有原谱面。

`touch type=10` 命中多个触区时，0x5371E0 从已激活队列为每轨取第一个候选。普通音符须尚未处理，长按须尚未处理尾部。0x5AC422–0x5AC436 在音符头时间不超过当前谱面时间加 160 ms，或进入滚动可见范围时将其纳入队列。0x537D15–0x537D1B 按候选音符头的时间选最早一轨，同一时刻优先选择编号较小的触区。各轨都无候选时，交给第一个触区处理。手指移动到不同触区集合时，旧版先处理离开的集合，再处理新集合。转换脚本在没有活动手指时参照 V 的音符时间、显示对象和判定状态为下一次触摸排序。按住期间沿用当前顺序，滑动和同帧多指事件由 V 处理。

### 编号动作与条件事件

4.3.7 使用两条独立的绑定路径。

- `action`、`action1` 使用编号 0，`action2` 使用编号 1。0x50EED4–0x50EEF4 处理后缀，0x50F23D 写入属性。0x508C9F–0x508CAC 将动作注册到 0x6E1C10 所读取的编号表。扫描 EXE 的代码节 `0x401000–0x76D3D6`，按相对位移搜索并用反汇编确认了 40 个直接调用点，未发现跳转或地址引用。太鼓的 0x5BDBF9 和 0x5BE58F 属于 `ModeLayerTaiko` 的游玩回调，其他调用点涉及编辑器、选曲和商店。Key 在 0x5ABAC9 初始化松开动作，在 0x5AD887 和 0x5AD8DD 分别调用按下和松开入口。这两个入口从独立的输入动作槽取动作。
- `event` 在 0x50EFA9 按最后一个逗号切分。右侧查找动画，左侧交给 0x5139F0 解析 `miss`、`combo`、`score`、`hp`，可带整数比较、`once` 和 `end`。0x50F3BB 将绑定存入元件偏移 `+0x14` 的列表。0x513789–0x51381E 通过 0x513ED0 复制该列表，0x513255 开始清理列表。Key 构建的 0x5AB1BF 通过 0x511960 进入清理。普通节点装配 0x508AF0 只读取偏移 `+0x0C` 的动作表。条件比较函数 0x513850 在 EXE 中只有一个地址引用，即 `UISEventCondInt` 虚表 0x7AE460 的槽 `+4`。检查 `ModeLayerKeyUIS` 的构建（0x5A9A00）、开局（0x5AB2D0）、更新、判定和输入（0x5ACF20–0x5AE1A0），其中相同虚表偏移的调用属于组件初始化、引用计数释放、采样和输入分发。

在上述 Windows 4.3.7 Key 游玩路径中未找到触发这两种绑定的调用。转换器保留实际使用的游玩动画，并在日志里指出这两种声明。所查看的玩家 Key 样本均未声明条件事件。

动画名字分派 0x50c064–0x50c6ed：size、sx、s、m、f、h、r、w、mx、my、fade、sy、tag、etag、hide、move、show、skewy、movey、skew、tint、movex、scale、skewo、skewx、scalex、width、height、rotate、scaley、skewxo、skewyo。时间参数的终点、repeat、填充、插值由同一函数的后半段读入；不能从名字相同推断两个版本的动画时序完全相同。

复查来源：4.3.7 自带 skin.dll 的 SHA-256 是 `37ba2f9e5f620b148a53b2f20c7f7bde69b7a22b48e3b7a67df8618bcb704849`，它是资源容器（Scorpio），不是 .NET 或 PE 动态库。文件名按 SHA-1 索引。在其内置 MUI 中可以看到 @del、嵌套数值定义、+group、parent 和有条件 includex。测试时可从用户自己的安装中取 play-key-0.plist/png 与 layout-basic.json 形成一个临时输入，不需要分发那些文件。

运行 `tests/legacy-reader.ps1 [MSZ路径 ...]` 可检查分支边界、include 后续语句、文件作用域、变量和节点快照、父锚点、分组步长及相对音频路径。1.3.33 对 44 个键数组合按 4:3、16:10、16:9 完成 **132 次源端解析检查**。

1.3.33 优先选择上层皮肤目录中的标准 `script-key-%dK.mui`。同级独立目录含同一键数入口时报告冲突，不根据 ZIP 顺序猜测。独立入口、通用脚本按键数选择的分支、旧版原生布局分别处理错误，保留可成功导出的其他键数。
