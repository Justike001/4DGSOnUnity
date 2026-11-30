# HANDOFF — Phase 4.1 : Temporal Interaction & Multi-Time Rendering

> 日期：2026-11-30
> 场景：`Assets/SplatFX/Scenes/SplatFX_TemporalLab.unity`
> 起点 checkpoint：`ef16f10`（Phase 3）。本轮新增 checkpoint 见 §11。

---

## 0. 结论

| 交付项 | 状态 | 证据 |
|---|---|---|
| **同一资产的两个独立时间点同时显示** | **PASS** | §4（哈希互换测试，图像 `FINAL_T6_two_instances_t020_t080.png`） |
| **可操作的时间控制**（Play/Pause/Reverse/Scrub/0.1–2×/Loop/Clamp/Reset） | **已实现并实测** | §3 |
| **真实三维 Temporal Echo**（1–4 切片、衰减、Tint、Spatial Offset） | **PASS** | §5（切片姿态与单人同刻逐位相同 3/3） |
| **实测性能与内存** | **已测**（10 种配置 × 140 帧） | §7、`Captures_Phase41/perf_phase41.csv` |
| **Phase 3 遗留遮挡测试** | **PASS**（两方向均正确） | §2（前 2534 px / 跨界 253 px / 后 0 px） |
| **Git checkpoint** | 已提交 | §11 |

**没有回到 Gaussian Snapshot 路线**：T6 用同一资产的多个真实 Renderer 直接通过，无需快照方案。

---

## 1. 源码侦察（§2 的七个问题，逐条按实际代码回答）

| 问题 | 实际答案（源码位置） |
|---|---|
| 时间参数如何传递 | `Gaussian4DPlayer.SetCurrentTime()` 写 `renderer.m_TemporalCurrentTime` → `Gaussian4DSplatRenderer.CalcViewData()` 在 **dispatch 前**用 `SetComputeFloatParam("_SplatCurrentTime")` 推给 CS（`Gaussian4DSplatRenderer.cs:885`）。**每个 renderer 自己 dispatch 一次**，不是全局 uniform。 |
| normalized time 与实际时长 | FreeTimeGS：`t∈[0,1]`，`f_dt = t - f_time`，位移 `f_vel*f_dt`，时间透明度 `exp(-0.5*(f_dt/f_dur)^2)`。源片 121 帧 / 60.1757 fps；本工程用 **endpoint 约定** `t = frame/(n-1)`，真实时长 `(n-1)/fps = 1.994 s`，故 1× 时 `dt_normalized/dt_sec = 60.1757/120`。 |
| 求值参数是全局还是 per-renderer | **per-renderer**：`m_TemporalCurrentTime` 是实例字段；CS 参数在每次 `CalcViewData` dispatch 前重设（代码注释明确指出"共享 CS 的全局状态会被另一个对象覆盖"，所以 dispatch 前要 re-push）。 |
| 不可变资产数据 | `m_GpuPosData / m_GpuOtherData / m_GpuSHData / m_GpuColorData / m_GpuChunks`：只被读（`ByteAddressBuffer`），只整体替换，不在原地写。 |
| 每 renderer 的运行时工作缓冲 | `m_GpuView`(978k×40B)、`m_GpuSortKeys`、`m_GpuSortDistances`、`m_GpuPosDisplaced`、`m_FrameCounter`、`m_Sorter`。 |
| 多 renderer 是否互相覆盖 | 时间/排序/投影**不共享**：每个 renderer 独立 `SortPoints` + `CalcViewData` + 自己的 MPB 与 order buffer。唯一共享的是 `Gaussian4DSplatRenderSystem` 的**绘制顺序表**（按 `m_RenderOrder` 降序、再按相机距离）与中间 RT。 |
| URP Feature 如何合成多个 | `Gaussian4DURPFeature` 一次 pass 里：`GatherSplatsForCamera` → 按 `m_SRGBBlending` 分组 → 每组把**所有** renderer 画进**同一张**中间 RT → 每组 blit 一次。所以多实例天然共存，但**跨实例的透明合成顺序 = renderer 顺序，不是逐 gaussian 深度顺序**（见 §9）。 |

补充实测结论（不是从类名推断）：
- `m_RenderOrder` 确实会改变绘制顺序：读 `Gaussian4DSplatRenderSystem.m_ActiveSplats`，`A=1,B=0 → [A,B]`；`A=0,B=1 → [B,A]`；相等时按相机距离。
- 时间上完全相同的数据 → GPU 位置缓冲逐位相同（§3），证明求值是 `t` 的纯函数。

---

## 2. Phase 3 收尾：粒子 vs 静态 3DGS 遮挡（§1）

**方法**：Play Mode（`Graphics.RenderPrimitives` 只在真实帧提交）。同一相机、同一帧、30 000 粒子，每个距离做 **A/B 差分**：同一帧先带粒子截屏、再 `Clear()` 粒子截屏，逐像素比较。差分像素数就是"真正被画出来的粒子"，排除"飞出画面/太暗看不见"的误判。

| 粒子沿视线距离 | 遮挡关系 | 可见粒子像素 / 294 668 |
|---|---|---|
| 1.176 m | 在静态表面前方 | **2 534** |
| 1.607 m | 横跨遮挡边界 | **253** |
| 2.195 m | 在静态表面后方 | **0** |

对照（4D 角色本身 vs 静态房间，RT 差分扫描）：1.177 m → 1219 px，1.373 m → 174，1.569 m → 163，1.765 m → 16，**≥1.961 m → 0**。

**结论：遮挡正常，两个方向都正确**（粒子被 3DGS 遮挡；粒子在前方时正常覆盖；跨界时部分遮挡）。Phase 3 遗留的 "遮挡未实测" 关闭，**不构成 Demo Integration Blocker**。

**记录**：遮挡体是实验室场景里人物正前方的静态 3DGS 表面（门/墙）。任务原文举例为"前景袋子"；同一套深度写入机制（`GaussianSplatDepthWrite` + `AB16DepthAlphaThreshold=0.30`），换任何静态表面行为一致。脚本：`Assets/SplatFX/Runtime/SplatOcclusionDriver.cs`。

---

## 3. T5 — 时间控制

**实现**：`Assets/SplatFX/Runtime/SplatTemporalActor.cs`。一个 actor = 一个 renderer + 一条自己的时钟，**不使用** `Gaussian4DPlayer`（避免两个时钟争 `m_TemporalCurrentTime`）。

- Play / Pause（**保留当前时间**，不是重新开始）/ TogglePlay
- Reverse（`reverse` 标志，越过 0 继续倒放）
- Timeline scrub（`SetTime` 立即推给 renderer）
- Speed 预设 0.1 / 0.25 / 0.5 / 1 / 2 ×
- Loop / Clamp（Clamp 到边界自动暂停）
- Reset（回到 `resetTime`）
- 步进：`StepFrames(n)` / `StepSeconds(s)`

**验证**（读 GPU `_SplatPosDisplaced`，即真正送进光栅的物体空间位置，FNV-1a 指纹）：

```
t=0.37 直接跳转 : 93b70fdb01b531a0
t=0.37 逐帧推进 : 93b70fdb01b531a0   ← 与直接跳转逐位相同
t=0.37 倒放到达 : 93b70fdb01b531a0   ← 与正放逐位相同
t=0.80 (对照)   : 0ce492bc29d1ec8e   ← 不同时刻确实不同
冻结 t 后环绕相机: 0ce492bc... -> 0ce492bc...  姿态不变
t=0 : 1d7cdded783c4fd6   t=1 : beac8a66fe742928   (两端不同)
```

**结论**：倒放与正放在同一时间点呈现**逐位相同**的姿态；暂停后可自由环绕；慢动作只是改变 dt，采样仍由 t 唯一决定，无额外采样误差。

---

## 4. T6 — 独立时间实例

**实现**：同一个 `GaussianSplatAsset` 上挂两个 `Gaussian4DSplatRenderer` + 两个 `SplatTemporalActor`（Actor A / Actor B）。B 可独立设置时间、世界位置、透明度、Tint。

**验证（哈希互换，最有说服力的一条）**：

```
A@0.20 : 468cb6f1251dc6c0     B@0.80 : 0ce492bc29d1ec8e
A@0.80 : 0ce492bc29d1ec8e     B@0.20 : 468cb6f1251dc6c0
→ A@0.20 == 交换前的 B@0.20 : True
→ B@0.80 == 交换前的 A@0.80 : True
→ A@0.20 != A@0.80          : True
→ A@0.20 单独 vs A@0.20 且 B 同时激活 : True（B 的存在不改变 A 的姿态）
→ view / order buffer 私有 : True, True      → _SplatPos 共享 : True
```

**共享策略（§4 要求）**：
- 共享（不可变）：位置 / other / SH / 颜色纹理 / chunks（`GaussianSplatGpuAssetCache`，引用计数），以及 `_SplatTemporal` 数据缓冲（按 TextAsset 引用计数）。
- 不共享（可写工作缓冲）：`_SplatViewData`、`_SplatSortKeys`、`_SplatSortDistances`、`_SplatPosDisplaced`、当前时间。已验证对象身份不同。
- 优化开关 `m_ShareAssetGpuBuffers` 默认 **false**，只在本轮实验室的实例上打开；老内容零行为变化。
- **实测代价**：共享后每多一个实例 ≈ **+64 MB** 显存；不共享则 ≈ +295 MB（资产 209 + 时间 30 + 工作 56）。5 实例时节省约 0.92 GB。

**交换渲染顺序**：`m_RenderOrder` 生效（画序 A/B 可互换，见 §1）。注意 RT 差分截图里顺序变化不可见，因为 `cam.Render()` 不会重跑 `OnCameraPreCull`，活动列表沿用上一真实帧的顺序；**画序结论来自直接读渲染系统的活动列表**，不是像素猜测。

---

## 5. T7 — Temporal Echo

**实现**：`Assets/SplatFX/Runtime/SplatTemporalEcho.cs`。以主 actor 的当前时间为基准，实例化 1–4 个**完整 renderer 副本**，各自冻结在 `t - (i+1)*interval`。没有屏幕截图、没有 motion blur、没有 billboard。

参数：Echo Enabled / Count(0–4) / Time Interval / Opacity Decay / Original Color↔Tint / Spatial Offset / Loop↔Clamp Boundary。另有 `paused`（冻结全部切片）与 `FreezeAll()`。

**验证**（切片姿态 vs "单人单独摆到同一时刻"的姿态，逐位比较）：

```
source A t=0.500  948cb55e887e5ac0
tranche 0: t=0.4500  切片=3a97025e0174f597  单人同刻=3a97025e0174f597  IDENTIQUE
tranche 1: t=0.4000  切片=e14d09c9a14bffe6  单人同刻=e14d09c9a14bffe6  IDENTIQUE
tranche 2: t=0.3500  切片=5bec2a16fb2de325  单人同刻=5bec2a16fb2de325  IDENTIQUE
3/3 符合
scrub A 0.30 → 0.60 : 切片0 时间 0.2500 → 0.5500，姿态随之改变
opacité décroissante 0.60 / 0.36 / 0.22    teintes distinctes
```

即：**每个切片就是"把人物单独摆到那个时刻"的真实高斯几何**，不是近似。

图像：
- `FINAL_T7_echo_overlap_4.png` — 4 切片叠加（offset 0，残留重影）
- `FINAL_T7_spatial_timeline_4.png` — 5 个人物沿 X 排开（Spatial Timeline）

---

## 6. Temporal Lab（§6）

`Assets/SplatFX/Scenes/SplatFX_TemporalLab.unity`，由 `SplatFX/Temporal Lab/1. Construire la scene` **生成**（源：Phase 3 实验室，去掉粒子件，保留轨道相机、房间、光照/后处理），可重复重建。

面板（IMGUI，Game View 内手动操作；所有按钮都有同名公开方法，便于脚本与测量）：
Single / A/B / Echo / Timeline 四种模式；Play / Pause / Reset t / 方向；时间滑条 + 帧号；速度 5 档；Loop / Clamp；**Freeze Snapshot**（冻结全部实例，之后可自由环绕）；A/B 独立时间、B 透明度、并排间距；Echo Count / Interval / Opacity Decay / Tint / Spatial Offset / 边界模式；Show Room；Cadrer A / A+B；实时读数（GPU/CPU ms、实例数、显存、状态）。

> **Freeze Snapshot 的语义**：把所有实例冻结在当前时刻（时间冻结），**不是**把当前帧烘焙成静态数据快照。

---

## 7. 性能与内存实测（§7）

条件：RTX 5080 / D3D12 / Game View 724×407 / Play Mode / 时间冻结（每帧工作量相同）/ 每配置 140 帧平均，前 40 帧预热。原始数据：`Captures_Phase41/perf_phase41.csv`。

| 配置 | 实例 | GPU ms | CPU ms | main ms | render ms | 驱动显存 MB |
|---|---|---|---|---|---|---|
| 1 实例，无房间 | 1 | 3.536 | 7.298 | 2.590 | 2.373 | 1512.6 |
| 2 实例，无房间 | 2 | 3.755 | 7.192 | 2.512 | 2.398 | 1576.8 |
| 3 切片，无房间 | 3 | 4.363 | 8.819 | 2.768 | 2.797 | 1640.9 |
| **5 切片，无房间** | 5 | **7.145** | 14.316 | 2.899 | 2.924 | 1768.5 |
| 5 切片叠加，无房间 | 5 | 7.182 | 14.353 | 2.921 | 2.829 | 1766.9 |
| 1 实例，有房间 | 1 | 3.970 | 8.085 | 2.656 | 2.520 | 2071.5 |
| 2 实例，有房间 | 2 | 5.490 | 11.152 | 2.624 | 2.633 | 2135.3 |
| 3 切片，有房间 | 3 | 6.906 | 14.010 | 2.850 | 2.877 | 2199.2 |
| **5 切片，有房间** | 5 | **9.703** | 19.604 | 3.065 | 3.035 | 2326.8 |
| 5 切片叠加，有房间 | 5 | 9.711 | 19.612 | 3.045 | 3.015 | 2326.8 |

派生结论：
- **每个额外切片的 GPU 成本**：无房间 ≈ **+0.90 ms**（1→5 共 +3.61 ms）；有房间 ≈ **+1.43 ms**（+5.73 ms）。
- **CPU 成本**：无房间 +1.75 ms/切片；有房间 +2.88 ms/切片。主线程基本不变（2.5–3.1 ms），增量主要在渲染线程/GPU。
- **显存**：每实例 **+64 MB**（共享生效）；房间本身 **+559 MB**。5 实例 + 房间 = 2 327 MB。
- **并排 vs 叠加**：差异 < 1%（7.145 vs 7.182；9.703 vs 9.711）→ Spatial Offset 不产生额外成本。
- **时间求值与排序开销**：`CSCalcViewData` 固定遍历**全部 978 130 个**高斯（FreeTimeGS 时间窗决定可见的只有几千个），所以每切片成本与"可见高斯数"无关，而与资产规模成正比。这是下一步最值得优化的点（见 §9）。

---

## 8. 画质

- 共享 vs 不共享 buffer 的渲染结果 **逐位相同**（同一 PNG 的 SHA-256 一致），证明共享路径不是近似。
- Tint = 白色时是乘 1，不改变任何像素（同上，逐位相同）。
- 观察到人物头部呈近乎纯黑：这是**资产数据**（SH 颜色接近 0），不是管线问题——用红色 Tint 时身体变红而头部仍为黑（0×红=0），且与共享/深度修正开关无关。**未修改**。

---

## 9. 明确的渲染限制（必须随交付说明）

1. **跨切片的透明合成顺序**：每个 renderer 独立排序自己的高斯，但所有 renderer 画进**同一张**中间 RT，合成顺序 = renderer 顺序（`m_RenderOrder` 降序 → 相机距离），**不是逐 gaussian 的全局深度顺序**。切片**互相穿插**时，交界处的 alpha 合成顺序在物理上不唯一（这是任何"多 pass 体积互相穿插"的固有限制，不是 bug）。实测：offset=0 且时间相邻（姿态几乎重合）时结果稳定；姿态差异大且体积互相穿插时不能保证。
2. **每切片成本与资产规模成正比**，与当前可见高斯数无关（§7）。原因是 `CSCalcViewData` 与 `CSCalcDistances` 固定遍历 978 130 个高斯。可行优化（**本轮未做**）：按时间窗做索引压缩/间接绘制，把每帧 dispatch 限制到活跃集合。
3. **深度代理**：4D 高斯向相机深度写入，alpha 阈值 0.30（`AB16DepthAlphaThreshold`）；多切片的深度写入共用同一目标（Max 混合）。相机的深度只在修正模式（`AB16DepthTestFix=true`，默认）下可用。
4. **Echo 切片是运行时对象**（`HideFlags.DontSave`），不写进场景文件；重新进入会按参数重建。重建一个切片要分配约 56 MB 工作缓冲，会有一次卡顿（实验室可接受）。
5. **相机 RT 截图路径**（`cam.Render()`）不会重跑 `OnCameraPreCull`，因此它不能用来验证"绘制顺序"；Play Mode 真实帧可以。粒子（`RenderPrimitives`）同理，只能 Play Mode 验证。
6. 画面最终由用户在 **Game View** 判定；本文所有图像来自 `cam.Render()` 到 RenderTexture 再读回，与 Game View 路径在 `compositeFlipY` 上不同（RT 目标时 `isActiveTargetBackBuffer=false`）。

---

## 10. 对包 `com.frenchtouchfactory.ithaca-4dgs` 的修改（全部记录在 manifest）

`Assets/SplatFX/PackagePatches/ithaca-4dgs-patch.json` + `upstream/*.mirror`（SHA-256 + 锚点，7 条锚点全部 present）：

1. `Runtime/Gaussian4DSplatRenderer.cs`
   - `m_ShareAssetGpuBuffers`（默认 false）+ `GaussianSplatGpuAssetCache`（引用计数）：共享不可变资产缓冲。
   - `m_TemporalBufferExternal`：外部（共享）时间缓冲不由 renderer 释放。
   - `m_Tint` + `_SplatTint` MPB 写入：per-renderer 颜色。
   - `GetGpuMemory()` / `SharesAssetGpuBuffers`：显存计量。
   - 编辑操作（`EditSetSplatCount` / `EditCopySplatsInto`）在共享实例上**拒绝执行并报错**，避免破坏其他实例。
2. `Shaders/RenderGaussianSplats.shader`：`_SplatTint`（`w>0.5` 才应用），未绑定时保持原样（3D 路径不受影响）。

包内仓库提交见 §11。**FreeTimeGS 时间核未做任何修改**。

---

## 11. Git checkpoint

| 仓库 | commit | 内容 |
|---|---|---|
| 外层（`4DGSTest`） | **`f16a105`** | 全部新脚本、`SplatFX_TemporalLab.unity`、manifest、镜像、本文件、`Captures_Phase41/` 证据图与 `perf_phase41.csv` |
| 包内（`Packages/com.frenchtouchfactory.ithaca-4dgs`，分支 `ab16/d3-composite-fix`） | **`ee38fa2`** | `Gaussian4DSplatRenderer.cs` + `RenderGaussianSplats.shader`（共享缓冲 / per-renderer tint / 外部时间缓冲） |
| 上一轮 checkpoint（Phase 3） | `ef16f10` | 保留 |

> 包内仓库位于 `.git` 受保护路径下，提交需要提升权限（本轮已执行）。

---

## 12. 如何复现

1. 打开 `SplatFX_TemporalLab`（或用菜单重建）。
2. Game View 用 16:9；Play Mode 用于连续播放与 perf。
3. 面板：`Single` → 拖动时间轴看姿态；`A/B` → 两个独立时间并排；`Echo`（Count 3–4，Interval 0.12，Decay 0.75）→ 残影；`Timeline` → 沿 X 排开的时间切片。
4. 验证脚本：`SplatFX/Temporal Lab/10..15` 菜单（T5 确定性 / T6 独立性 / T7 Echo / 显存 / 遮挡扫描）。

## 13. 本轮明确未做

局部时间扭曲、动态粒子重组、XR 手部交互、Gaussian Snapshot 烘焙路线（T6 已通过，不需要）、自动截图系统修复。
