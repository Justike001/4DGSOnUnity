# HANDOFF — SplatFX Phase 1.5 / Phase 2（4DGS 高斯位置交互）

> 交接时间：2026-11-26
> 承接文档：`HANDOFF_SplatFX_RadialReveal.md`
> 本文只记录**本轮实际执行并测量过**的内容；未验证的推断会明确标注为 UNVERIFIED。

---

## 0. 结论速览

| 项目 | 状态 | 证据 |
|---|---|---|
| Phase 1.5 死区（dead tail） | **已修复：20% → 0%** | progress 扫描，见 §3 |
| 真实动态播放下的验证 | **已做**（此前固定在 t=0） | 7 个时间点，见 §3.2 |
| FX 关闭 == 原始 baseline | **逐字节一致**（maxAbsDiff = 0） | §3.3 |
| Progress=1 不裁切肢体 | **逐字节一致**，7 个时间点全 0 | §3.2 |
| Phase 2 位置修改可行性 | **通过，未触发 Stop Gate** | §4.3 |
| 投影参与正确性 | **精确（非近似）**：GPU 探针 maxRelErr = **0** | §4.3 |
| 排序参与正确性 | **是**：位移写入 `_SplatPosDisplaced`（深度键来源） | §4.4 |
| 误差累积 | **零**：6 次连续渲染后位移漂移 = 0.000E+000 | §5.2 |
| 关闭后回到原始轨迹 | **精确**：max\|return − pristine\| = 0.00E+000 | §5.2 |
| 四种模式 | **全部实现并数值验证** | §5 |
| Playground 场景 | **已创建**，面板/手/轨道相机可用 | §6 |
| 性能 | 每趟 O(N) ≈ **0.12 ms**；全开 +0.2 ms（基准 5.4 ms） | §7 |
| 版本控制 | **项目无任何 VCS**（无 `.git`，`git` 不在 PATH）→ 已建立镜像+清单+漂移校验 | §8 |

---

## 1. External Implementation Recon

已读源码（非 README）：`keijiro/SplatVFX`、`splatxr/SplatXR`。

### 1.1 结论表

| | SplatXR | SplatVFX |
|---|---|---|
| 许可证 | **MIT**（© 2026 PSI Lab）；6 个 shader 另含 **GaussianSplats3D MIT**（© 2023 Mark Kellogg），需**同时**保留两份声明 | **Unlicense**（公有领域，无需署名） |
| 商业闭源可用 | 可以（附两段 MIT 声明） | 可以 |
| 渲染方式 | CPU 重建 `Mesh`（4 顶点/高斯，`SetUVs(1..6)`），1 Hz CPU `Array.Sort` | VFX Graph，1 粒子/高斯 |
| 数据布局 | CSV 文本，13 float/行 | `.splat` 32 B/记录（无 SH、无时间维） |
| 特效 | Disintegrate / RadialReveal / Genie / DigitalRain / Pulse | **无任何特效**（纯查看器） |
| 时间维 | 无 | 无 |

### 1.2 关键代码位置

- `SplatXR/.../Effects/Shaders/SplatEffect_Disintegrate.shader` → `disintegrate()`：
  - per-splat 随机种子 = **世界坐标哈希** `frac(sin(pos*123.456)*123.456)`
  - `tt = smoothstep(0,1,(sin(2πt + π·ŷ)+1)/2)`，`ŷ=(pos.y+5)/10`（**硬编码 ±5**）
  - 同时改**位置**（抖动 + 绕自身 Y 旋转）和 **alpha**
  - 缺陷：`tt` 是正弦，**永远不会完全溶解**（t=1 时 y=±5 处仍是 50%）
- `SplatEffect_DigitalRain.shader` → `splatRain()`：
  - 两级 stagger：`delay = lerp(columnRand, splatRand, jitter)·stagger`（列级 + 点级，**本仓库最有价值的设计**）
  - **屏幕空间锥体补丁**：`a,b,d += streak²·(J·dir)(J·dir)ᵀ` —— 在雅可比**之后**做秩 1 更新，数学上正确地沿世界方向拉长高斯
- `SplatEffect_RadialReveal.shader` → `radialGrow()`：`centerPoint=(0,0,0)`、`maxDistance=10` 均硬编码；只改 alpha 与均匀缩放，**不动中心**
- `SplatVFX/SplatData.cs`、`InitializeSplat.vfxblock`、`ProjectSplat.vfxblock`：3 个 `GraphicsBuffer` + `VFXBinderBase`，EWA 投影在 VFX Graph 内部完成

### 1.3 可移植性矩阵

| 技术 | 判定 |
|---|---|
| DigitalRain 的两级 stagger | **可原样移植** |
| 屏幕空间锥体秩 1 补丁 | **可原样移植**（后续 Scale/Color Modifier 阶段用） |
| "位移中心后重算雅可比、3D 协方差不变" | **可原样移植**——本轮已用等价论证实现（§4.3） |
| `lerp(displaced, original, weight)` 回位模式 | **可原样移植**（天然无累积） |
| Disintegrate 的 sin 位置哈希 | **需改造**：世界坐标哈希会让噪声随物体移动而"游动"，应改整数哈希（索引/静止姿态） |
| SplatXR 的 CPU Mesh + 1 Hz 排序 | **必须重做**：约 328 B/高斯，1 M 高斯 ≈ 328 MB 且每次重排重新上传 |
| SplatXR「每个特效一份完整 shader 拷贝」 | **必须重做**：6 份 ~95% 相同的 EWA 代码，无法维护 |
| SplatXR `TEXCOORD1..6` 属性契约 | **必须重做**：绑定 Mesh，与 `DrawProcedural` + `GraphicsBuffer` 不兼容 |
| SplatXR X 翻转 / 协方差改符号技巧 | **禁止照搬**：GaussianSplats3D 遗留坐标系修补，会悄悄镜像协方差 |
| SplatVFX 的 VFX Graph 管线 | **必须重做**：它**就是**主渲染器，会接管排序/拓扑/顶点着色器；且无法表达 FreeTimeGS 的时间有效窗口与自定义排序键 |

### 1.4 最重要的一条结论（与文献/直觉相反）

两个仓库都把中心位移放在**深度排序之后**（SplatXR 在顶点着色器里），所以它们的排序对位移后的几何是错的。侦察建议「把位移做成一个纯函数，同时从 `CalcDistances` 和 `CalcViewData` 调用」。本轮**没有**走这条路，而是找到了 ithaca 已有的等价通道（`_SplatPosDisplaced`），效果相同且**包内只需 1 个已有钩子**，见 §4.3。

---

## 2. 本轮新增功能总览

`SplatFXController` 现在按**固定顺序**执行三趟（单一钩子订阅，顺序不受脚本执行顺序影响）：

```
CSCalcViewData  （引擎：时间求值 + 投影 + 椭圆 + SH）
   ↓
① CSPositionField      位置修改（F1..F4），写回位移后的对象空间位置 + 精确修正 clip 位置
   ↓
② CSMeasureCoverage → CSResetHistogram → CSBuildHistogram → CSResolveRadius   覆盖测量（CDF）
   ↓
③ CSRadialReveal       径向揭示（读取 ② 解出的半径）
   ↓
DrawProcedural
```

顺序的理由：②③ 都读 `_SplatPosDisplaced`，所以必须在 ① 之后，这样测量和遮罩作用于**实际绘制出来的几何**，而不是原始几何。

---

## 3. Phase 1.5 — 关闭 Radial Reveal（结论：完成）

### 3.1 死区根因（实测，非推测）

`t=0.5` 实测（直接读 GPU 缓冲）：

| 量 | 值 |
|---|---|
| 包围盒半径（`boundsMargin=1.15`） | **1.5493 m** |
| 实际 `dmin` | 0.0094 m |
| 实际 `dmax` | **1.3895 m** |
| 存活高斯（`pos.w > 0`） | 49 357 / 978 130 |

即半径比真实范围大 ~11%，且**线性按距离映射**时，少数孤立远端高斯（离群点）独占了大段 progress。这就是 0.72 的来源，**不是某个资产的特例**。

### 3.2 修复方案：GPU 距离 CDF（无硬编码）

`SplatFXCoverage.compute`：

1. `CSMeasureCoverage` — 逐高斯算到中心的距离，`InterlockedMin/Max` 得 `dmin/dmax`，只统计**存活**高斯。
2. `CSBuildHistogram` — 256 个距离分箱。
3. `CSResolveRadius`（1 线程）— 沿 CDF 找到 `progress × total` 所在箱并做箱内插值，得到半径。

于是 **progress 直接等于"已揭示高斯比例"**，与资产、姿态、离群点无关。
`progress=0` 特判为 `dmin − softness`（保证全遮），`progress=1` 为 `dmax`（保证全显）。

每帧重算（`MeasuredPerFrame`），测量与渲染在**同一条 CommandBuffer**内，所以 `progress=1` 永远覆盖当前姿态，播放中也不会裁切。

> 曾尝试过"在整个动画周期上累积 max"，实测**更差**：死区 20% → 11%（累积让半径变大）。逐帧 CDF 才是正解，且它本身就覆盖了整个周期（每帧重新评估）。

### 3.3 实测结果（812×389，t=0.5）

| progress | CDF（新）pixels>2 | 包围盒（旧）pixels>2 |
|---|---|---|
| 0.00 | 5767 | 5767 |
| 0.10 | 4830 | 4960 |
| 0.20 | 4111 | 3470 |
| 0.30 | 3472 | 2337 |
| 0.40 | 2892 | 1229 |
| 0.50 | 2373 | 743 |
| 0.60 | 1792 | 369 |
| 0.70 | 1267 | **0** |
| 0.80 | 944 | 0 |
| 0.90 | 658 | 0 |
| 0.95 | 401 | 0 |
| 1.00 | **0** | 0 |
| **死区** | **0 %** | **20 %** |

CDF 曲线**单调递减且全程可见**（每 10% progress 仍有 250–950 像素变化）。

### 3.4 动态播放验证（此前从未做过）

`progress=1` vs `enable=false`，逐时间点：

| t | 0.00 | 0.15 | 0.30 | 0.50 | 0.70 | 0.85 | 1.00 |
|---|---|---|---|---|---|---|---|
| maxAbsDiff | **0** | **0** | **0** | **0** | **0** | **0** | **0** |

即**任何姿态**下 `progress=1` 都与原始渲染逐字节一致 → 动态四肢不会被误裁切。

### 3.5 关闭 == 零开销

| 对比 | maxAbsDiff |
|---|---|
| `enable=false` vs 组件整体 `enabled=false` | **0** |
| 重新启用后 vs 之前 | **0** |

`enable=false` 时**不发送任何 dispatch**，包内代码只剩一个 `?.Invoke` 判空。

---

## 4. Phase 2 — 侦察与注入点（Stop Gate：未触发）

### 4.1 实际 GPU 调度顺序（已确认）

`Gaussian4DSplatRenderer.RenderSplatObject()` 每个 splat 对象、每个相机：

```
SortPoints()               // 帧 N
  ├─ CSCalcDistances       读 _SplatPosDisplaced（帧 N-1 的值），写 _SplatSortDistances
  └─ GpuSorting.Dispatch   radix sort → _SplatSortKeys
mpb.SetBuffer(...)         绑定 _SplatSortKeys / _SplatViewData
CalcViewData()             写 _SplatPosDisplaced（原始对象空间）与 _SplatViewData
  └─ CSCalcViewData        时间求值 → 中心 → O2W → SH → 投影 → 椭圆
SplatFXHook.afterViewData4D   ← 唯一注入点
DrawProcedural()           顶点着色器读 _SplatSortKeys[i] → _SplatViewData[idx]
```

关键事实：

- `_SplatViewData.pos` 是**裁剪空间**位置（`UNITY_MATRIX_VP * worldPos`），`pos.w <= 0` 表示被裁掉。
- `_SplatViewData` 的椭圆（`axis1/axis2`）已在 `CSCalcViewData` 内由**原始位置**的雅可比算好。
- `_SplatPosDisplaced[idx] = splat.pos` 在 `Splat4DUtilities.compute:352` **无条件**写入，是**对象空间、时间求值后**的位置，且是 `CSCalcDistances` 的**深度键来源**。

### 4.2 注入位置是否适用？

**适用**，但必须理解它的两个非显然性质：

1. 钩子在 `CalcViewData` **之后** → 视图数据已按原始位置生成。所以只改 `_SplatPosDisplaced` 不会让画面动；必须同时修正 `_SplatViewData`。
2. `CSCalcDistances` 读的是 `_SplatPosDisplaced` 的**上一帧**值（引擎自带的一帧滞后，`_PosDisplacedReady` 机制）。因此在钩子里把**位移后**的位置写回该缓冲，下一帧的排序键就是位移后几何的——**没有引入任何新的滞后**，用的是引擎自己的约定。

### 4.3 投影修正为什么是精确的（已验证，非近似）

投影对世界位置是**线性**的，因此

```
clip(p + d) == clip(p) + M · d        （M = 投影矩阵的线性部分）
```

只要求 `M` 与 `CSCalcViewData` 用的是同一个。于是：

- `_SplatPosDisplaced[idx] ← qObj`（位移后对象空间位置）→ **排序**正确
- `_SplatViewData[idx].pos += M·(O2W·(qObj − p))` → **投影/深度**精确
- 像素尺寸自动正确：顶点着色器计算 `axis * pos.w`，`w` 已被更新，所以"移近变大、移远变小"无需额外处理

**验证手段**（`SplatFXDiagnostics.compute` + `CSProbeClip`）：从 `_SplatPosDisplaced` 用 `UNITY_MATRIX_VP` 重算裁剪位置，与 `CSCalcViewData` 写入的值逐点比较：

```
samples=49357   maxRelErr=0   over1e-3=0   firstBadIdx=none
```

**maxRelErr = 0**，即该等式在真实 GPU 上是**精确成立**的，不是近似。

> ⚠️ 第一次探针得到 `maxRelErr=2.94`（100% 样本失败）。原因是探针用 `ComputeShader.Dispatch` 在**渲染上下文之外**立即执行，此时 `unity_MatrixVP` 是过期的全局值。`UNITY_MATRIX_VP` 只在**同一条渲染 CommandBuffer 内**正确。探针因此改为"武装 → 在渲染中 dispatch → 事后读 16 字节"。这一条对本项目任何后续 compute 效果都是硬约束。

### 4.4 明确未做的事

- **没有**修改屏幕空间 `view-data` 的 XY 来伪造三维运动——写入的是真实对象空间位移经精确投影后的 4 维裁剪增量（含 `w`/深度）。
- **没有**复制整份 EWA/投影着色器。
- **没有**触碰排序算法、渲染顺序、draw call 数量。
- **没有**新增每帧 CPU readback（探针是手动触发的诊断，16 字节）。
- **没有**修改 immutable 源数据；`_SplatPosDisplaced` 每帧由 `CSCalcViewData` 从资产重写。

### 4.5 已知的、有意的近似

`CSCalcViewData` 用原始位置算的 2D 椭圆雅可比与 SH 视线方向，位移后**不重算**。因为：

- 纯平移**不改变 3D 协方差**（数学上正确）；
- 像素尺寸随 `w` 自动正确；
- 只剩椭圆形状的二阶形变，位移 0.2 m、视距 2.5 m 时可忽略。

若要完全精确，需在位移后重算雅可比——那要求包内 `CSCalcViewData` 开放位置覆盖（见 §10）。

---

## 5. Phase 2 — 四种空间场（F1–F4）

`SplatFXPositionField.compute` / kernel `CSPositionField`。全部**无状态**：只依赖"当前时刻原始位置 + 参数"，因此结构上不可能累积误差。

### 5.1 模式

| 模式 | 位移方向 | 幅度 |
|---|---|---|
| **F1 Repulsion** | `normalize(p − origin)` | `strength · f` |
| **F2 Attraction** | `−normalize(p − origin)` | `strength · f` |
| **F3 Ripple** | 径向 | `strength · f · exp(−½u²) · life`，`u = (d − speed·t)/width`（可多壳，用 `rippleWavelength`） |
| **F4 Vortex** | 绕轴 Rodrigues 旋转 | 角度 `= (strength/radius)·f`，位移 `= \|v⊥\|·2sin(θ/2)` |

径向衰减：`f = saturate(1 − d/radius)^falloff`。所有模式对 `d > radius` **严格零影响**。

回位曲线：`recoveryTime` 秒内把幅度线性拉回 0；`0` = 立即。`EffectiveBlend` 直接由状态求得，**不依赖 Update 调用顺序**。

### 5.2 数值验证（`t=0.5`，radius 0.6，strength 0.15，falloff 2）

读取渲染后的 `_SplatPosDisplaced` 与原始逐点比较：

| 模式 | 位移高斯数 | max\|Δ\| | 方向正确 | 方向错误 | 超出半径被移动 |
|---|---|---|---|---|---|
| F1 Repulsion | 34 327 | 0.1453 m | 34 327 | **0** | **0** |
| F2 Attraction | 34 329 | 0.1453 m | 34 329 | **0** | **0** |
| F4 Vortex | 33 951 | 0.0222 m | 33 951 | **0** | **0** |
| F3 Ripple | 33 899 | 0.0343 m | 33 899 | **0** | **0** |

- 方向判据：F1 `dot(dir, radial) > 0.99`；F2 `< −0.99`；F4 `|dot(dir, cross(axis, radial))| > 0.99`。
- `max|Δ| ≤ strength` ✓
- **误差累积**：固定 effect time，连续 6 次渲染后重读 → 漂移 `0.000E+000 m`
- **回位精确性**：关闭后 `max|return − pristine| = 0.00E+000 m`

### 5.3 视觉

- 差分图（`AB16_Phase72_Work/captures/intermediate/diff_room_f1.png`）：差异**完全限制在人物轮廓内**，房间零差异 → 无飞散圆盘、无异常光晕。
- repulsion 会让薄壳表面散开产生空隙（面片分离），这是几何上正确的，不是排序错误。

---

## 6. Interactive Playground

场景：**`Assets/SplatFX/Scenes/SplatFX_Playground.unity`**

生成方式：把 `AB16_Dorm_Integration` **另存为副本**（`SaveScene(scene, dst, saveAsCopy: true)`），因此**原场景文件在磁盘上未被改动**。随后在副本里加入：

| 对象 | 组件 | 作用 |
|---|---|---|
| `DynamicMemoryRoot` | `SplatFXController` | 三趟效果 |
| `SplatFX_Hand` | `SplatFXHand` | 可拖动三维球（虚拟手掌 / 交互点） |
| `SplatFX_Focus` | — | 轨道相机焦点（胸高） |
| `MainCamera` | `SplatFXOrbitCamera` | 轨道/平移/缩放 |
| `SplatFX_Playground` | `SplatFXPlayground` | IMGUI 控制面板 |

### 6.1 操作

- **左键拖球**：在与相机垂直的平面内移动交互点（右键以外的三维自由移动）
- **拖球时滚轮**：沿视线方向前后移动（深度）
- **右键拖**：环绕；**中键拖**：平移；**滚轮**：缩放
- 面板可切换 F1–F4 / 启停 / Play–Pause / 时间轴 scrub / Radius / Strength / Falloff / 回位时间 / Ripple 参数 / Vortex 轴 / 面板隐藏⇄恢复 / Reset

面板在 Game View 中渲染（已用 backbuffer 截图确认）。参数生效顺序与绘制的对应关系：面板写字段 → 下一帧 dispatch。

### 6.2 本轮修掉的两个真实缺陷

1. **`SplatFXOrbitCamera` yaw 符号错误**：`yaw = atan2(fwd.x, fwd.z)` 少了负号，导致第一次 orbit 会把相机甩到目标**背面 180°**（实测瞬移 6.7 m）。改为 `atan2(−fwd.x, −fwd.z)` 后往返误差 **2.7e-7 m**。
2. **输入系统不匹配**：工程 `activeInputHandler = 1`（只用新版 Input System），`UnityEngine.Input` 会抛 `InvalidOperationException`，导致**整个交互硬件不可用**（面板 OnGUI 直接抛异常、什么都不画）。现全部改为 **`OnGUI` 的 `Event.current` 事件驱动**：不依赖任何输入后端，编辑器与 Play 模式一致，也不需要 `InputSystem` 引用。

---

## 7. Performance（D3D12，812×389，978k 高斯 + 2M 静态房间）

方法：80 次 `cam.Render()` + 末尾 `ReadPixels` 强制 GPU 同步，取两次中的较小值（每次测量前 8 帧预热）。

| 配置 | ms | 增量 |
|---|---|---|
| 已订阅，无任何效果 | 5.378 | 基准 |
| Radial Reveal，包围盒路径（1×O(N)） | 5.495 | +0.117 |
| Radial Reveal，CDF（3×O(N)） | 5.609 | +0.230 |
| Position Field（1×O(N)） | 5.519 | +0.140 |
| Field + Reveal CDF | 5.580 | +0.202 |

→ **单趟 O(N) ≈ 0.12 ms**；全部开启约 **+4% 帧时间**。测量噪声约 ±0.03 ms。

> `AB16Phase72.Tools.BenchmarkFrames` 的 median 值（0.75 ms）**不是 GPU 时间**，它只测命令录制；不要用它判断效果开销。本表用的是同步法。

无新增 CPU readback（每帧 0 次）。

---

## 8. 版本控制（§2.7 的诚实结论）

**项目没有任何版本控制系统**：无 `.git`（本目录与三层父目录均无），`git` 不在 PATH。

因此采取的措施（`Assets/SplatFX/PackagePatches/`）：

| 文件 | 作用 |
|---|---|
| `ithaca-4dgs-patch.json` | 两个被修改的包内文件的 SHA-256、字节数、镜像路径；以及 **3 个必须在位的锚点**（`SplatFXHook.afterViewData4D?.Invoke(` / `FXViewDataBuffer` / `FXPosDisplacedBuffer`），每个都带 `present: true/false` |
| `upstream/SplatFXHook.cs` | 完整镜像（新增文件） |
| `upstream/Gaussian4DSplatRenderer.cs` | 完整镜像（被修改文件） |

菜单 `SplatFX/Paquet/` 提供：重新记录指纹、校验（锚点是否还在 + 镜像是否仍一致）、从镜像恢复。

实测锚点状态：**3/3 present**。

> 这只是一种"没有 VCS 时的可维护替代"，**不能替代真正的版本控制**。建议对 `Assets/` + `Packages/` 初始化 git（排除 `Library/`、`Temp/`）；本轮未做，以免在未征得同意的情况下写入仓库配置。

---

## 9. 复现/验证命令

连接 Unity 后用 `unity_eval`：

```csharp
// ---- Phase 1.5：死区扫描
var c = GameObject.Find("DynamicMemoryRoot").GetComponent<SplatFX.SplatFXController>();
AB16Phase72.Tools.SetHud(false);
AB16Phase72.Tools.FreezeActor(0.5f);
c.enable = false;  AB16Phase72.Tools.CaptureState("off", 812, 389, false);
c.enable = true;   c.coverageSource = SplatFX.SplatFXController.CoverageSource.MeasuredPerFrame;
foreach (var p in new[]{0f,0.5f,0.9f,0.95f,1f}) {
    c.progress = p;
    AB16Phase72.Tools.CaptureState("p" + (int)(p*100), 812, 389, false);
}
AB16Phase72.Tools.ComparePng("AB16_Phase72_Work/captures/off.png",
                             "AB16_Phase72_Work/captures/p100.png", "identity");

// ---- 探针（必须「武装 → 渲染 → 读取」，不能直接 dispatch）
c.ArmProjectionProbe();
AB16Phase72.Tools.CaptureState("probe", 812, 389, false);
return c.ReadProjectionProbe();          // 期望 maxRelErr = 0

// ---- 位置场数值验证（读回 _SplatPosDisplaced 对比）
var rend = GameObject.Find("DynamicMemoryRoot")
             .GetComponent<GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer>();
var buf = typeof(GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer)
            .GetProperty("FXPosDisplacedBuffer",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .GetValue(rend) as GraphicsBuffer;
var a = new Vector3[buf.count]; buf.GetData(a);   // 先取 pristine
c.effectMode = SplatFX.SplatFXController.EffectMode.Repulsion;
c.positionEnable = true; c.recoveryTime = 0f;
AB16Phase72.Tools.CaptureState("f1", 812, 389, false);
var b = new Vector3[buf.count]; buf.GetData(b);   // 再取位移后
```

产物：`AB16_Phase72_Work/captures/*.png`、`AB16_Phase72_Work/logs/*.json`。

主要演示图（本轮生成，可直接打开）：

| 文件 | 内容 |
|---|---|
| `f3_baseline.png` | 静息 |
| `v_f1.png` … `v_f4.png` | F1–F4（current best framing） |
| `f3_f1.png` … `f3_f4.png` | 同上，稍早一版 |
| `intermediate/diff_room_f1.png` | F1 差分（仅人物轮廓内） |
| `pg_gameview2.png` | Game View + 控制面板 |

---

## 10. 下一步（未做，按要求留待 Phase 2 通过后）

1. **决定是否要"椭圆完全精确"**：在位移后重算雅可比/SH 视线方向。需在包内给 `CSCalcViewData` 加一个位置覆盖缓冲 + 一个 `beforeCalcView4D` 钩子，再调用同 kernel 两次。代价 ≈ +1×O(N)，改造量很小但会再动包内 shader（当前实现**完全不碰包内 shader**）。
2. **排序零延迟**（可选）：目前排序键落后一帧，与引擎自身的时间位移滞后一致。要消除需在 `SortPoints` 之前也跑一次位移，会让工作量翻倍。
3. **按侦察建议补强**（都属允许范围之外，本轮禁止提前实现）：DigitalRain 式两级 stagger、屏幕空间锥体秩 1 补丁（用于 Scale/Color Modifier）。
4. 若确认 go：Particle Disintegration → Scale/Color Modifier → Gaussian-to-VFX-Graph Bridge → Stateful motion → Temporal Echo → XR hand tracking。
5. **建议初始化 git**（§8）。

---

## 11. 环境陷阱清单（本轮实测踩到的，建议写进项目文档）

| 陷阱 | 现象 | 对策 |
|---|---|---|
| `activeInputHandler = 1` | `UnityEngine.Input` **抛异常**，OnGUI 直接中断、面板空白 | 用 `Event.current`（本轮已改） |
| `UNITY_MATRIX_VP` 在 compute 中 | 只能在**渲染 CommandBuffer 内**取到正确值；立即 `Dispatch` 读到过期值（实测误差 2.94） | 探针必须"渲染中 dispatch → 事后读" |
| `UNITY_MATRIX_VP` 未声明 | compute 默认不包含 `UnityShaderVariables.cginc`，编译报 undeclared identifier | `#include "UnityCG.cginc"`（包内 `Splat4DUtilities.compute` 同样做法） |
| `[ExecuteAlways]` + `Update` | 编辑器里 `Update` 只在编辑器 tick 时跑，字段改了但本帧渲染可能早于它 | 需要"当场生效"的量不要放在 `Update` 里（`EffectiveBlend` 已改成按需计算） |
| 脚本改动未触发重编译 | 改了 `.cs` 后 `EditorApplication.isCompiling` 仍为 false，eval 仍用旧程序集 | 显式 `AssetDatabase.ImportAsset(path, ForceUpdate)`，再等域重载 |
| 编辑器域重载 | `[ExecuteAlways]` 的 `OnEnable` 会重跑，`GraphicsBuffer`/运行时材质会失效 | 惰性重建 + `HideAndDontSave` 材质按名重建 |
| 沙箱写权限 | agent shell 不能写 `AB16_Phase72_Work/captures/` | 让 Unity 侧写，或用 `%TEMP%` |
| `ComparePng` 坐标 | `bbox_gt2` 是 Unity 纹理坐标（**自下而上**） | `screenY = H − texY` |
| 相机 | 人物在窄过道里，±90° 视角会插进衣柜内部 | 判断三维结构时先把静态房间隐藏（`Tools.SetVisibility(false,true)`） |

---

## 12. 文件索引

### 新增（Assets）
| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Runtime/SplatFXHand.cs` | 可拖动三维交互点（OnGUI 事件驱动） |
| `Assets/SplatFX/Runtime/SplatFXOrbitCamera.cs` | 轨道相机 |
| `Assets/SplatFX/Runtime/SplatFXPlayground.cs` | IMGUI 控制面板 |
| `Assets/SplatFX/Editor/SplatFXTools.cs` | 场景构建 + 包补丁指纹/校验/恢复 |
| `Assets/SplatFX/Resources/SplatFXCoverage.compute` | 距离 min/max + 直方图 + CDF 求半径（5 kernel） |
| `Assets/SplatFX/Resources/SplatFXPositionField.compute` | F1–F4 位置场（1 kernel） |
| `Assets/SplatFX/Resources/SplatFXDiagnostics.compute` | 投影精确性探针（2 kernel） |
| `Assets/SplatFX/Scenes/SplatFX_Playground.unity` | Playground 场景 |

### 修改（Assets，均保留原有序列化字段）
| 文件 | 改动 |
|---|---|
| `Assets/SplatFX/Runtime/SplatFXController.cs` | 新增覆盖测量链、位置场、探针；修正 `progress` 语义；`EffectiveBlend` |
| `Assets/SplatFX/Resources/SplatFXRadialReveal.compute` | 半径改为读取 GPU 解出的 `_FXRadiusOut`；新增 box/CDF 双路径 |

### 未改动
- **包内所有 `.shader` / `.hlsl` / `.compute` 文件本轮均未修改**（仅上一轮已有的 `SplatFXHook.cs` 与 `Gaussian4DSplatRenderer.cs` 两处锚点仍在位）。
- `AB16_Phase63/Scenes/AB16_Dorm_Integration.unity` **磁盘文件未被改动**（Playground 是另存副本）。
- 原 splat 资产、房间/人物资产未改动。
