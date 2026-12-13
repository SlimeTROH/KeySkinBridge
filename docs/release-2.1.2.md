# KeySkinBridge v2.1.2 更新说明

## 1. 高密面条段性能与 GC 专项深度优化（2D 轨道 & 3D 斜轨全线生效）
- **根因彻底清除**：修复高密长条密集实例化期间 `NoteBehavior` 与 `LanePaths` 对象池数量短暂不同步导致的慢路径退化（此前会关闭未来音符剔除、单帧重算上百根屏幕外音符并触发大量 C# 托管装箱与频繁 Full GC 停顿）。
- **xLua 零分配改造**：
  - `LanePaths.lua`：新增 `notePool.sync` 按需同步、解除 `base/scale` 强绑定、音符生成时一次性缓存 `displayY / hs / holdStartMs / holdEndMs` 并仅在进入判定线附近时才读取 `cpx.headY`；复用 `Vector2/Vector3` 实例消除 106~120B/次托管堆分配；修复 `endSprite` 对 `lnCutPx` 隐藏/截断面尾和 `Simple` 模式精灵的每帧重算；修复对象池回收复用时的 `unpark` 残留；`refreshCamera` 矩阵检查预热后节流。
  - `HoldQuads.lua` / `ProjectedCaps.lua` / `HoldTiles.lua`：按音符实例缓存贴图/材质/`sortingLayerID`/`sortingOrder`；`body.color` 仅在生成与判定线附近采样；3D 斜轨 Mesh 改用一次性静态 `Bounds` 移除每帧 `RecalculateBounds()`；复用向量写入顶点/UV 与变换。
  - `NoteBehavior.lua` / `DotGauges.lua` / `SceneCleanup.lua`：缓存对象池与子节点引用、血条 `fillAmount` 增加变化阈值防止 280fps 下每帧重建 Canvas、调轻增量 GC 步进。
  - `OsuSim.lua`：实时判定条改为 60Hz 批量刷新（`flush_hit_bar`），多押瞬间不再在 `OnInput` 内遍历写入 80 个刻度 `CanvasGroup.alpha`。
- **实机隔离端对比压测**：
  - 6K 高密长条压测（同屏 60 根并发面条）：最大帧尖峰 `67.11ms → 17.30ms`（稳锁 60fps），5 秒 Full GC `20 次 → 6 次`（纯脚本 GC 降 88%），`LanePaths` 均值 `4.05ms → 0.90ms`（快 4.5×）、峰值 `45.66ms → 2.48ms`（降 18.4×），Lua 内存波动 `3425KB → 610KB`（降 82%）。
  - 3D 斜轨 `RhythmMaster-4K` 高密 4K 长条压测：Full GC `8 次 → 2 次`（降 75%），Lua 内存波动 `5615KB → 966KB`（降 83%），截屏核对与优化前像素级一致。

## 2. osu!mania Score v2 (stable) 与 osu!lazer 面尾 50 封顶差异精细对齐
- **`osu! std v2 (stable)`**：对齐实测行为，仅在**长条按住后中途松手断条（Hold Break）**时将面尾封顶压至 `50 (MEH)`；若面头完全漏过或打进早 MISS 窗后一路按住不断并在面尾精准抬手，面尾仍可正常获得 **`彩300 (MAX)`**。
- **`osu!lazer`**：严格保持与官方 `ppy/osu` `DrawableHoldNoteTail.cs:65`（`!HoldNote.Head.IsHit || HoldNote.Body.HasHoldBreak`）一致，漏头/早 MISS 头或中途断条均将面尾封顶压至 `50 (MEH)`。
- 同步更新 `docs/osusim-judgement-spec.md` 与 19 项 xLua 单元测试。
