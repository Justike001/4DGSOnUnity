# HANDOFF — SplatFX Phase 3（Particle Morph / Materialize / Wind Disintegration）

> 交接时间：2026-11-26
> 承接：`HANDOFF_SplatFX_PositionField.md`（Phase 1.5 / Phase 2）
> 本文只记录**本轮实测**的内容。视觉质量**未经** PASS 判定——最终由你亲自观察。

---

## 0. 结论速览

| 项目 | 状态 | 证据 |
|---|---|---|
| Git 已初始化（§1 要求） | **完成** | 外层仓库 `40d0aa9`，包内仓库 `afe15ed` |
| Phase 2 基线可恢复 | **完成** | 外层 + 包内各有独立 commit；包内 diff 已落盘 |
| Dorm Integration 场景未被覆盖 | **是** | 磁盘文件未修改（`git status` 干净） |
| F1–F4 + Radial Reveal 保留 | **是** | 可与 Particle Morph 组合（§4） |
| **Package 修改** | **最终为 0** | 见 §2（重要发现） |
| E1 Particle Morph | **已实现并验证** | §4 |
| E2 Materialize | **已实现并验证** | §4 |
| E3 Wind Disintegration | **已实现并验证** | §4 |
| SplatFX_ParticleLab 场景 | **已创建** | §5 |
| 可操作面板 | **可用**（Game View 截图确认） | §5 |
| 确定性（无粒子跳动） | **通过**：固定 t 两次渲染 **0 像素差异** | §6 |
| 4D 动态播放保持 | **通过**：t=0.2 vs t=0.8 = 9025 像素差异 | §6 |
| GPU 耗时 | morph **+0.053 ms**，wind **+0.080 ms**（基准 2.26 ms） | §6 |
| 视觉质量 | **待你判定** | §7 |

---

## 1. Safety Checkpoint（§1）

- **Git 已初始化**（`D:\Git\cmd\git.exe`，不在 PATH，用全路径调用）。
  - `D:\VR_UnityProject\4DGSOnUnity\4DGSTest\.git`，1740 个文件，125 MB。
  - `.gitignore` 排除 `Library/ Temp/ Logs/ obj/ *.csproj`、实验产物 `AB16_Phase*_Work/`、以及**派生的大体积 4DGS 载荷**（`*.ply *.spz *_pos.bytes *_oth.bytes *_shs.bytes *_col.bytes *_tmp.bytes`）。这些是导入器生成的 GPU 载荷，源 PLY 才是权威数据；排除后快照保持"源码级"。
  - **注意**：`Packages/com.frenchtouchfactory.ithaca-4dgs` 自带独立 `.git`，外层只记录 gitlink。包的恢复请用**包内**仓库。
- **包内仓库**：`Packages/com.frenchtouchfactory.ithaca-4dgs/.git`
  - `0cdc08e` = Phase 2 验证基线（含 `SplatFXHook.cs` 与 `Gaussian4DSplatRenderer.cs` 的 Phase 2 改动 + 之前 AB16 的渲染开关）
  - `afe15ed` = 恢复为 Phase 2 签名（Phase 3 最终未改包）
  - 落盘的 diff：`SplatFX_package_phase2.diff`（314 行）、`SplatFX_package_phase3_camera.diff`（记录被回退的那次尝试）
- `AB16_Phase63/Scenes/AB16_Dorm_Integration.unity` **磁盘文件未被修改**。
- Playground 场景：`Assets/SplatFX/Scenes/SplatFX_Playground.unity`（Phase 2 产物，保留）。

---

## 2. Rendering Pipeline Recon（§2）— 关键结论

### 2.1 复用现有 EWA projection：**可以，且已复用**

`Shaders/GaussianSplatting.hlsl` 里的 `CalcCovariance2D(worldPos, cov3d0, cov3d1, matrixV, matrixP, screenParams)` 是**纯函数**，只依赖：

- 世界位置（已有：`_SplatPosDisplaced` + `_FXObjectToWorld`）
- 3D 协方差（可由 **`_SplatViewData.axis1/axis2` 反解**，见下）
- `matrixV` = `cam.worldToCameraMatrix * objectToWorld`（CPU 提供）
- `matrixP` = `UNITY_MATRIX_P`（渲染 CommandBuffer 内有效，Phase 2 已证 `UNITY_MATRIX_VP` 同理）
- `screenParams` = `(cam.pixelWidth, cam.pixelHeight, 0, 0)`

**没有跑第二遍完整 `CSCalcViewData`。** 也没有 include 包内 `.hlsl`（那会把 `_SplatPos/_SplatOther/_SplatSH` 声明成 `RWByteAddressBuffer`，必须绑定却不使用）。改为**逐字复制**两个纯函数（`CalcCovariance2D`、`DecomposeCovariance`）到 `SplatFXParticleMorph.compute`，并注明出处与许可证。→ **包内文件零修改**。

### 2.2 为什么"在协方差层"而不是"屏幕空间 XY"

2D 协方差是 3D 协方差经 EWA 的投影：`Σ2D = (JW) Σ3D (JW)ᵀ`。该映射对 `Σ3D` 是**线性**的，因此

```
lerp(Σ2D(A), Σ2D(B)) == Σ2D(lerp(A, B))
```

即：**在两个 2D 协方差之间插值，精确等价于在对应的两个 3D 协方差之间插值**。本轮所有形状/尺度变化都在这个层面完成，再按包内同一公式重新分解成两个轴。

两个恒等式支撑实现：

- 纯各向同性三维缩放 `s` ⟺ `Σ2D × s²` ⟺ **轴 × s**（精确）
- `Σ2D = ½ (v1 v1ᵀ + v2 v2ᵀ)`，其中 `v1 = √(2λ1)·e1`、`v2 = √(2λ2)·e2`（`DecomposeCovariance` 的定义）→ 可**精确反解**原协方差

"粒子"状态 = **半径 `ParticleRadius` 的各向同性 3D 高斯**（`r²·I`）的投影，并在**实际绘制位置**求值（否则大范围散开时像素尺寸会按错误深度计算）。

### 2.3 排序 / 深度

- 位置写入 `_SplatPosDisplaced` → 下一帧 `CSCalcDistances` 用它生成深度键（与引擎自身的时间位移滞后一致，**未引入新滞后**）。
- 当前帧投影用 clip 增量精确修正（Phase 2 已证 `maxRelErr = 0`）。
- 顺序：`field → particles → coverage → reveal`，所以覆盖测量与遮罩都作用于真实绘制几何。

### 2.4 一个必须记录的引擎限制（影响后续所有工作）

**`Packages/` 内嵌包（embedded package）的 C# 改动，Unity 编辑器不会重编译。** 实测：改了 `SplatFXHook.cs` + `Gaussian4DSplatRenderer.cs` 后，`AssetDatabase.Refresh`、`ImportAsset(ForceUpdate)`、`ImportRecursive`、`Client.Resolve()` 全部无效；Bee 的编译列表里只有 `Assembly-CSharp.dll`，`GaussianSplatting4D.dll` 时间戳不变。

→ 因此本轮的**相机**不是从包内传入，而是控制器订阅**公开 API** `RenderPipelineManager.beginCameraRendering` 记录当前相机。副作用是 Scene View 也能拿到正确矩阵。

> 若以后确实需要改包内代码：必须**重启 Unity 编辑器**（或删除 `Library/ScriptAssemblies` 与 `Library/Bee` 后重编译）。这一点已写进 §9 的坑位表。

---

## 3. 实现：一个内核，三种形态

`Assets/SplatFX/Resources/SplatFXParticleMorph.compute`，kernel `CSParticleMorph`，`[numthreads(64,1,1)]`。

| 形态 | `_FXPMForm` | progress=0 | progress=1 |
|---|---|---|---|
| E1 Particle Morph | 0 | 原始高斯（**不写任何字节**，逐字节一致） | 小球形粒子 |
| E2 Materialize | 1 | 散开的粒子 | 原始人物 |
| E3 Wind Disintegration | 2 | 原始人物 | 被风带走的粒子 |

`dev` = "偏离原始状态的程度"（E1/E3 为 `t`，E2 为 `1−t`）。`dev ≤ 1e-6` 时**直接 return，不写任何字节** —— 这是 "progress=0 恢复原始高斯" 的保证方式（不做数值往返）。

### 3.1 稳定随机种子

**只用整数 hash(idx)**（PCG 风格 `FXHash`），**不用世界坐标 hash**。
理由：位置每帧都变（4D 动画），坐标 hash 会让粒子每帧跳动。实测「固定 t 连续两次渲染 = **0 像素差异**」。

两级 stagger 借鉴 SplatXR DigitalRain：`delay = lerp(hash(idx>>7), hash(idx), jitter) * stagger`，其中 `idx>>7` 是"列"级（分组产生连贯团块），`hash(idx)` 是"点"级。刻意**不用**位置量化做列键（那会随动画跳动）。

### 3.2 参数

MorphProgress / ParticleRadius / Isotropy / ParticleDensity / Opacity / CoverageComp / Stagger / ColumnJitter / ColorMode(Original|Tint) / ColorTint /
ScatterMode(Radial|Vertical|Vortex) / ScatterDistance / NoiseStrength / WindDirection / WindScatterDistance / FadeCurve / FadeAmount。

- **Isotropy**：把 `Σ2D` 的**偏部分**（deviatoric）按 `1 − isotropy·dev` 缩放，行列式不变 → 保面积地变圆。
- **Density**：按稳定 hash 丢弃一部分高斯（`alpha = 0`），用来让粒子彼此分开。
- **CoverageComp**：粒子变小后覆盖不足会让身体变半透明（"静默失败"）。按 `alpha' = 1 − (1−alpha)^(areaRatio)` 做能量守恒补偿。
- **FadeAmount 与 FadeCurve 分开**：单纯 `pow(1−dev, curve)` 在 `dev=1` 必然归零，会让"大范围解体"变成"整体消失"（**本轮实测到了这个 bug**，见 §8）。现为 `alpha ×= 1 − FadeAmount·pow(dev, curve)`。

---

## 4. 验证（自动化部分）

| 检查 | 结果 |
|---|---|
| E1 progress=0 vs Original | **maxAbsDiff = 0**（逐字节一致） |
| E1 progress=0.25 / 0.5 / 0.75 / 1.0 | 3727 / 3536 / 3311 / **3260** 差异像素（单调推进） |
| E2 progress=0（全散开） | 21533 差异像素 |
| E2 progress=0.5 | 15132 |
| E3 progress=0.35 / 0.7 / 1.0 | 9972 / 14264 / **17412**（单调推进，且**不消失**） |
| E1 与 F1–F4 组合 | 有效（顺序上粒子在位置场之后，两者叠加） |
| 固定 t 重渲染 | **0 像素**（无粒子跳动 / 无时间依赖随机） |
| t=0.2 vs t=0.8（morph 生效中） | 9025 像素 → 4D 动画仍在播 |
| compute shader 编译 | 0 条 message |

---

## 5. SplatFX_ParticleLab 场景（§5）

`Assets/SplatFX/Scenes/SplatFX_ParticleLab.unity`

由 Playground 场景**另存副本**构建（原场景文件未动），因此天然复用同一个 4DGS 人物与 3DGS 静态房间。

| 对象 | 内容 |
|---|---|
| `SplatFX_LabEnv` | `SplatFXLabGrid`：深灰背景（相机 solid color）+ 26 m 网格地面（程序生成 256×256 网格纹理，青色轴心线） |
| `DynamicMemoryRoot` | `SplatFXController`（含 E1/E2/E3 + F1–F4 + Reveal） |
| `SplatFX_LabPanel` | `SplatFXLabPanel`（IMGUI 面板，`uiScale 0.85`） |
| `SplatFX_Focus` / `SplatFX_Hand` | 轨道相机焦点 / 可拖动三维交互点 |
| `MainCamera` | `SplatFXOrbitCamera`（右键轨道、中键平移、滚轮缩放） |
| `StaticRoomRoot` | **默认关闭**，面板 `Show Room` 可开 |

面板内容：Form 四选一、Effect Progress、Auto（乒乓）+ 方向 + 速度、4D 时间轴 Play/Pause/scrub、
粒子（Rayon / Densité / Isotropie / Opacité / Compensation / Stagger / Jitter）、
颜色（Originale / Teinte + 四色 swatch）、
Dispersion（Scatter Distance / Bruit / Radial-Vertical-Vortex / Wind Distance / Fade Curve / Fondu final / 风向四选一）、
Champ de position F1–F4（可与粒子叠加）、Show Room、Main recentrée / Vue rapprochée、Reset。

**已用 Game View backbuffer 截图确认面板与舞台正常渲染。**

---

## 6. 性能（§8）

D3D12，812×389，978k 高斯，房间关闭，60 次 `cam.Render()` + `ReadPixels` 强制同步，取两次中的小值：

| 配置 | ms | 增量 |
|---|---|---|
| 原始（无任何效果） | 2.259 | — |
| Particle Morph 100% | 2.312 | **+0.053** |
| Wind Disintegration 100% | 2.339 | **+0.080** |

只有**一趟** O(N) 追加（Phase 2 测得单趟 ≈ 0.12 ms；本轮更低因为房间关闭后总帧时间下降）。
无新增 CPU readback。

---

## 7. 视觉观察（供你判断，不构成 PASS）

已生成（`AB16_Phase72_Work/captures/`）：

| 文件 | 内容 |
|---|---|
| `lab_original.png` | 原始高斯（实验室舞台，含面板） |
| `lab_morph50.png` / `lab_morph100.png` | 50% / 100% 粒子化 |
| `lab_mat0.png` / `lab_mat50.png` | 完全散开 / 凝聚 50%（**mat0 的粒子云最直观**） |
| `lab_wind50.png` / `w2_w100.png` | 飞散 50% / 100% |
| `w2_w100.png` | 修复后的 wind 100%（不再是"整体消失"） |

**我观察到（供参考，非结论）**：

- `lab_mat0`（完全散开）能清楚看到**可分辨的粒子**构成人形，颜色（头发/衬衫/裤子）保留 → 这条路最有表现力。
- `lab_morph100` 在默认 `ParticleRadius = 0.045 m` 下**偏不明显**：身体只是变得颗粒感更强。把 Rayon 调到 0.08–0.12 或 Densité 调到 0.2–0.4 才会明显变成"粒子云"。（参数是开放的，面板上可直接试。）
- `wind100` 现在是"散开的粒子云 + 轻微位移"，**位移感偏弱**：默认 `Wind Distance = 0.6 m` 在 4.2 m 视距下不够夸张。建议试 1.5 m。

### 已知视觉缺陷（实测）

1. **大范围散开时排序**：位置写入 `_SplatPosDisplaced` 供**下一帧**排序键，因此散开瞬间有一帧的排序滞后。大距离（1.5 m）下可能看到极短暂的穿插。
2. **椭圆/着色是"近似平移后"的**：位置移动后未重算雅可比与 SH 视线方向。纯平移不改变 3D 协方差（数学上正确），像素尺寸随 `pos.w` 自动正确，但椭圆形状与 SH 方向是原位的结果。散开 1.5 m 时可能有轻微高光方向偏差。
3. **`Density` 是二值丢弃**，快速拖动时会出现整片"闪现"，不是平滑淡出。
4. **Morph 到极小半径时**，`DecomposeCovariance` 的 `lambda2 = max(·, 0.1)` 下限会主导形状，粒子趋向最小 1 px 左右，不会再小。
5. **时间有效窗口**：FreeTimeGS 每帧只有约 5 万 / 97.8 万高斯存活（t=0.45 实测 47775）。这是资产本身的时间稀疏性，**不是**特效 bug；但意味着"粒子数量"随动画时刻变化明显，视觉上会看到粒子密度起伏。

---

## 8. 本轮修掉的真实缺陷

| 缺陷 | 现象 | 修复 |
|---|---|---|
| **包镜像放在 `Assets/` 下**（Phase 2 引入） | Unity 把 `PackagePatches/upstream/Gaussian4DSplatRenderer.cs` 编进 `Assembly-CSharp`，与包内同名类冲突 → **编译全崩**（CS0433） | 镜像改后缀 `.mirror`（不可编译），`SplatFXTools` 同步更新 |
| **内嵌包不重编译** | 改包内 C# 后新签名永远不生效 | 不改包；相机改走 `RenderPipelineManager.beginCameraRendering` |
| **Wind 100% 整体消失** | `pow(1−dev, curve)` 在 dev=1 必为 0 | 拆成 `FadeAmount`（降多少）+ `FadeCurve`（形状） |
| **Wind 整体平移而非散开** | 所有高斯位移量相同 | 每高斯 `travel = 0.35 + 1.15·hash` |
| **`windScatterDistance` 未生效** | 控制器把 `scatterDistance` 传给 E3 | 按形态选择距离 |
| **`_radialKernel` 等为 0 的误读** | — | — |

---

## 9. 环境坑位表（新增）

| 坑 | 现象 | 对策 |
|---|---|---|
| 内嵌包 C# 改动 | 不重编译，Bee 只编 `Assembly-CSharp` | 改公开 API 绕开；或重启编辑器 |
| `Assets/` 下的包源码副本 | CS0433 类型重复（`exists in both`） | 副本必须用不可编译后缀 |
| `git` 不在 PATH | `Get-Command git` 为空 | 用 `D:\Git\cmd\git.exe` 全路径 |
| 沙箱禁止命名管道 | `git.exe` 直接失败（`\\.\pipe\LOCAL\dotnet_*`） | 本轮已切到 danger-full-access |
| 脚本改了没反应 | `isCompiling=False` 但仍是旧程序集 | `AssetDatabase.ImportAsset(path, ForceUpdate)` 再等域重载 |
| 相机取不到 | hook 不传 camera | `RenderPipelineManager.beginCameraRendering` |
| 场景无 `SplatFXController` | `AB16_Dorm_Integration.unity` **磁盘上本来就没有**该组件（Phase 2 是运行时加的） | 回归测试请用 Playground / ParticleLab 场景 |

---

## 10. 文件索引

### 新增
| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Resources/SplatFXParticleMorph.compute` | E1/E2/E3 单内核（协方差层） |
| `Assets/SplatFX/Runtime/SplatFXLabPanel.cs` | 实验室面板 |
| `Assets/SplatFX/Runtime/SplatFXLabGrid.cs` | 舞台：深灰背景 + 程序化网格地面 |
| `Assets/SplatFX/Scenes/SplatFX_ParticleLab.unity` | 交付场景 |

### 修改
| 文件 | 改动 |
|---|---|
| `Assets/SplatFX/Runtime/SplatFXController.cs` | 粒子形态枚举/参数、`DispatchParticleMorph`、`RenderPipelineManager` 相机跟踪 |
| `Assets/SplatFX/Editor/SplatFXTools.cs` | 镜像后缀 `.mirror` |

### Package
**本轮净修改为 0。** 包内仓库当前 `afe15ed` 与 Phase 2 基线 `0cdc08e` 的**源码内容一致**。

---

## 11. 下一步建议

1. **先看 `lab_mat0` / `w2_w100`**，判断"粒子"这条路是否值得继续；morph 的默认半径偏保守，建议面板上把 Rayon 推到 0.1 左右再判断。
2. 若继续：把 `ParticleRadius` 改成 **per-splat**（读 `_SplatOther` 的 scale），粒子大小随高斯尺寸变化会更自然。
3. 若要消除排序滞后：在 `SortPoints` 之前也跑一次位置写入（工作量翻倍）。
4. 若要椭圆完全精确：需在包内给 `CSCalcViewData` 加位置覆盖——**注意 §2.4 的重编译限制，改包后必须重启编辑器**。
5. 仍未实现（按要求）：VFX Graph Bridge、Stateful Physics、Temporal Echo、XR Hand Tracking。
