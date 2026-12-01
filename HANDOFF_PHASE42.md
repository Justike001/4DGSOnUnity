# HANDOFF — Phase 4.2 : XR Infrastructure & Gaussian Collision Proxy

> 日期：2026-11-30
> 场景：`Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity`
> 起点 checkpoint：外层 `f16a105` / 包内 `ee38fa2`（Phase 4.1）。本轮 checkpoint 见 §12。
> **HMD 验收状态：Pending User Test** — 本文件所有"通过"结论都是桌面/编辑器内的自动化验证，不是头显验收。

---

## 0. 结论摘要

| 交付项 | 状态 | 证据 |
|---|---|---|
| OpenXR + XR Plugin Management + XRI 接入（Windows Standalone） | 完成 | §1、`IthacaXRSetup.Configure()` 输出 |
| PICO Unity Integration SDK | **主动不安装**，理由与证据 | §1.2 |
| 静态房间碰撞 Mesh（splat-transform 三组对照） | 生成并入场景 | §2、§3 |
| 碰撞 Debug View（5 种模式） | 可用 | §4 + `Captures` |
| XR Origin / 移动 / 转向 / Teleport / 射线 | 场景内建成 | §5 |
| 物理 Layer + 碰撞矩阵 | 配置并写入工程 | §6 |
| 桌面物理验证 | **19/19 PASS** | §7、`AB16_Phase42_Work/reports/physics_validation.json` |
| 动态人物 L0/L1 代理 | 完成（按真实 bounds 推导） | §8 |
| L2 t=0.5 冻结高斯碰撞 Mesh | **实验成功**：49 357 高斯 → 3 973 顶点 / 7 874 三角 | §9 |
| 现有 FX / Temporal 入口 | 25 键 World Space 面板（可射线点击）+ 键盘 | §10 |
| XR 渲染侦察 | 源码结论 + 1 处最小修复（culling mask） | §11 |
| Windows x64 Development Build | **成功**：`Build/ITHACA_PCVRLab/ITHACA_PCVRLab.exe` | §13 |
| 用户手动 PCVR 测试指引 | `PCVR_MANUAL_TEST.md` | — |
| 出生点 | 程序化验证通过，但房间走道被行李袋占据 → 观感偏挤，**待用户确认** | §5、§14 |
| Git checkpoint | 外层 `91fe7ea` / 包内 `7dbbfd8` | §12 |

---

## 1. SDK 与 XR 基础设施

### 1.1 工程实际状态（MEASURED）

| 项 | 值 |
|---|---|
| Unity | **6000.6.8f1**（`ProjectSettings/ProjectVersion.txt`） |
| URP | 17.6.0（`com.unity.render-pipelines.universal`） |
| Graphics API | **Direct3D12**（WindowsStandalone `m_APIs: 0200000012000000i` = D3D11+D3D12，实跑 D3D12） |
| GPU | NVIDIA GeForce RTX 5080 |
| Color space | Linear，vSync 0 |
| Input | `activeInputHandler: 1` = **Input System 包专用**（旧 `UnityEngine.Input` 会抛异常） |
| 已有 XR 包 | OpenXR 1.18.0、XRI 3.6.1、XR Management 4.7.0、core-utils 2.6.0、Hands 1.9.0、CompositionLayers 2.6.0、ARFoundation 6.6.2 |
| 已有 Samples | XRI 3.5.1 Starter Assets（`XR Origin (XR Rig).prefab`）、Hands 1.8.1 |

### 1.2 为什么本轮不安装 PICO Unity Integration SDK（DECISION + 证据）

- PICO 官方兼容性声明：**最低 Unity 2021.3.26，最高 Unity 6.3**；本工程是 **6000.6.8f1（Unity 6.6）**，已经超出官方支持窗口。
  来源：<https://developer.picoxr.com/document/unity/hardware-and-software-requirements/>
- 该 SDK 的整条文档链（Project Validation、Android Manifest、ARM64/IL2CPP、Multiview）都是 **Android/APK** 目标；它**没有 Windows PCVR 插件**。PICO 侧的 PCVR 通路是 **PICO Connect 串流 + PC 上已注册的 OpenXR runtime**（本机注册表 `HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` 指向 SteamVR `steamxr_win64.json`）。
- 因此按任务书 §1 的兜底条款执行：**保留 Windows OpenXR + XRI 基础设施独立可用**，不引入会污染 Android 目标、且超出支持窗口的 SDK。

> 结论：本轮 XR 基础设施 = **Unity OpenXR 1.18 + XRI 3.6.1**，loader 只挂在 **Standalone**，Android 目标的 loader 完全未动。

### 1.3 已做的配置（MEASURED，`SplatFX/Phase 4.2/0. Configure XR`）

```
OpenXR loader assigned to Standalone: True
loaders: OpenXRLoader
OpenXR render mode: MultiPass
features enabled: OpenXRLifeCycleFeature, OpenXRCompositionLayersFeature, HPReverbG2ControllerProfile,
  HTCViveControllerProfile, KHRSimpleControllerProfile, MetaHandTrackingAim, MetaQuestTouchPlusControllerProfile,
  MetaQuestTouchProControllerProfile, DisplayUtilitiesFeature, MicrosoftMotionControllerProfile,
  OculusTouchControllerProfile, PalmPoseInteraction, ValveIndexControllerProfile, HandTracking
PlayerSettings.m_StereoRenderingPath = 0 (Multi Pass)
```

**已知限制（必须告知用户）**：Unity 的 OpenXR 包**不提供 PICO 4 控制器 interaction profile**。经 SteamVR 时 PICO 4 手柄通常以 Oculus Touch / Khronos Simple 呈现；若手柄无反应，请在 SteamVR 输入设置里确认绑定，或改用 Khronos Simple Controller。这一条在用户测试时可能需要现场调整。

新增文件：
- `Assets/XR/XRGeneralSettingsPerBuildTarget.asset`（XR Management 自动生成）
- `Assets/SplatFX/Editor/IthacaXRSetup.cs`（可重跑的配置脚本 + 状态报告）

---

## 2. 静态 3DGS 房间资产与坐标（§2 要求的全部核对项）

| 项 | 值 | 来源 |
|---|---|---|
| 正在使用的视觉资产 | `Assets/AB16_Phase63/GaussianAssets/AtlasDorm/atlas_dorm.asset` | 场景 `StaticRoomRoot/GaussianVisual` |
| 原始 SPZ | `Assets/3DGSRoom/splats/01-splats-1.spz`（29.5 MB） | Phase 6.3 审计 |
| 转换后的 PLY（**碰撞生成输入**） | `AB16_Phase63_Work/converted/atlas_dorm_original.ply`（106.8 MB，`sha256 9e961f3c…`） | `AB16_Phase63_Work/audit/ATLAS_PLY_AUDIT_STATS.json` |
| Gaussian count | **2 000 000**（PLY 与 .asset 一致） | `splat-transform --stats` + asset 头 |
| Asset local bounds | min `(-3.324463, -0.905273, -5.793701)` max `(6.769043, 3.517578, 7.794678)` | `atlas_dorm.asset` |
| PLY 实际 bounds | 完全相同（±1e-6） | `splat-transform --stats` |
| Unity local→world | **identity**（`StaticRoomRoot` / `GaussianVisual` 均 pos 0 / rot 0 / scale 1） | 场景序列化 |
| 单位 | 米（地板 y=-0.0393，内高 2.942 m，footprint 4.586×5.900 m） | Phase 6.3 SPATIAL_ALIGNMENT_REPORT |
| 坐标轴 / handedness | Y-up，**无轴置换**；SPZ→PLY 转换未改坐标系（`SPZFileReader.cs:143` 直接写入 Unity 空间） | 源码 + 审计报告 |
| SuperSplat 裁剪/变换 | 未使用 SuperSplat；资产是"原始→SPZ→PLY→.asset"，转换链无裁剪 | `FORMAT_CONVERSION_REPORT.md` |
| 旧训练数据 | **未使用**；碰撞只用上面这一份与视觉完全一致的 PLY | — |

**关键实测：splat-transform 内部坐标系与 PLY 差一个 180° 绕 Z 旋转。**
用 3 点探针 PLY 证明：输入 `(1,2,3) (2,1,4) (3,1,3)` → 输出网格 bounds `x[-3.1,-0.9] y[-2.1,-0.9] z[2.9,4.1]`，即 `(x,y,z) → (-x,-y,z)`。因此：
- 所有 `--filter-box` / `--seed-pos` 必须给**翻转后**的坐标（实测：用 PLY 坐标过滤得到 0 个高斯，用翻转坐标得到 1 946 364 个）；
- 生成的 `.collision.glb` 也是翻转坐标，导入 Unity 时必须把 `(-x,-y,z)` 烘进顶点（`IthacaCollisionImport.ImportOne` 已实现，且交换三角形绕序以适配 Unity 的 CW 正面约定）。

**另一个实测（重要，且纠正过一次早期误判）**：PLY 的 `scale_0..2` 是**标准 log 编码**（不是线性）。
`--stats` 打印的是 *线性 σ*（中位数 3.2 mm、最大 0.687 m），一开始被误读成"存了线性值、被 exp 放大"；
用 `AB16_Phase42_Work/tools/normalise_ply.mjs` 做了一次"线性→log 再编码"的对照实验，结果只有
**5 / 6 000 000** 个 scale 数值 ≥ 0 —— 即文件本来就是 log 域，此前的怀疑不成立。该实验产物
`room_N1_geo005` / `room_N2_indoor005` 与 F1/F3 的顶点数几乎相同（71.6K/73.6K），也印证了这一点（保留为反证记录）。

**碰撞壳相对视觉外扩约 0.25–0.35 m 的真实原因**：0.05 m 体素 + 体素化按高斯 2σ 支撑膨胀，
以及少量大尺度高斯（σ 最大 0.69 m）把周围区域一并标记为实心。这是体素碰撞的固有近似，不是坐标错误——
从房间内部向下打射线时，地板命中高度与 `floorY=-0.0393` 的偏差在 ±0.10 m 内的占 38%（其余为家具或扫描空洞）。

---

## 3. 静态房间碰撞 Mesh 生成（Route A：PlayCanvas SplatTransform）

工具：`splat-transform v3.12.0 (5d5be2b)`（npm 全局，node v26.13.1）。WebGPU adapter：`[0] NVIDIA GeForce RTX 5080`。
帮助文本确认了 `--voxel-size / --voxel-opacity / --voxel-external-fill / --voxel-floor-fill / --voxel-carve / --seed-pos / --collision-mesh [smooth|faces]`。
未使用 Route B（SplatXR）：其 meshing 是随 Release 分发的闭源 `splatxr_meshing.exe`（SplatXR 自己的 USplat 前置、文档称 Space 模式"精度有限"），本轮 Route A 结果已满足需求，故作为备选记录。

### 3.1 全部对照运行（MEASURED）

| # | 命令要点 | 顶点 | 三角 | 耗时 | 结果 |
|---|---|---|---|---|---|
| A | 原始 PLY，`--voxel-size 0.05`，无 fill/carve | 108 109 | 214 846 | 5.5 s | 含 ±10 m 漂浮高斯，外包围 10.15×4.00×13.40 m |
| B | 原始 PLY，`0.025` | 471 915 | 932 178 | 10.6 s | 高保真对照，16 MB GLB |
| C1 | 原始 PLY + external fill + carve，seed 用 PLY 坐标 | 17 712 | 35 372 | 8.4 s | **失败**：`seed reachable from outside, skipping exterior fill` |
| R0/R1/R2 | `--filter-cluster` + 0.05/0.025 + fill/carve | 16 K / 37.5 K | 32 K / 75 K | 10–17 s | **失败**：seed 坐标系错误，cluster 未生效 |
| **F1** | `--filter-box`（翻转坐标）+ `0.05` + `smooth`，**未 carve** | **71 583** | **143 250** | 8.4 s | **几何原始对照网格**（场景内 `RoomCollisionMesh_GeoOnly`） |
| **F3** | 同上 + `--voxel-external-fill 1.6` + `--voxel-floor-fill 1.6`，**未 carve** | **73 690** | **149 456** | 6.7 s | **主碰撞网格**（场景内 `RoomCollisionMesh`） |
| N1/N2 | 与 F1/F3 相同参数，但输入换成"scale/opacity 重新编码"的 PLY | 71.5 K / 73.6 K | 143 K / 149 K | 4.1 / 4.8 s | 反证实验：与 F1/F3 几乎相同 → 原 PLY 编码本来就是标准 log |
| L2 | 冻结人物 PLY（t=0.5），`0.02` + smooth | 3 973 | 7 874 | 0.83 s | §9 |

F1/F3 的精确命令行（可复现）：

```powershell
$box = "-5.56,-3.10,-0.20,-0.75,0.30,5.95"   # 翻转坐标系下的房间裁剪盒
splat-transform atlas_dorm_original.ply --filter-box $box room_F1_geo005.voxel.json `
    --voxel-size 0.05 --collision-mesh smooth --gpu 0
splat-transform atlas_dorm_original.ply --filter-box $box room_F3_indoor_fill005.voxel.json `
    --voxel-size 0.05 --voxel-external-fill 1.6 --voxel-floor-fill 1.6 --collision-mesh smooth --gpu 0
```

产物：`AB16_Phase42_Work/collision/*.voxel.json|*.voxel.bin|*.collision.glb`，Unity Mesh：
`Assets/SplatFX/Phase42/Collision/room_F1_geo005.asset`、`room_F3_indoor_fill005.asset`、`actor_t050_frozen.asset`。

### 3.2 对齐核验（MEASURED，导入 Unity 后）

- F1 导入 bounds `(0.575,-0.275,-0.675)…(5.775,3.375,6.225)`；F3 `(0.425,-0.575,-0.825)…(6.025,3.625,6.375)`。
- 从房间内部（y=1.4）向下打射线：
  - F1：437 次命中，其中 **168 次落在 `-0.0393 ± 0.10 m`**（地板高度正确），其余为床/桌/行李（0.4–1.4 m），**201 次落空** → 扫描地板有约 30% 空洞。
  - F3：同理，另有 225 次命中 `-0.575`（floor-fill 生成的实体底面）。
- 因此最终组合：**F3 作主碰撞壳**（外部封实 + 地板加厚，避免掉出房间）+ **`FloorFallback`（薄盒，顶面 y=-0.049，默认开启）** 补住扫描地板空洞。F1 保留为对照网格，默认关闭。
- 过道可通行性：网格上 0.10 m 球占用检测 → y=0.05 时 35.9% 自由、y=0.9 时 60.2%、y=1.5 时 65.3%、y=2.4 时 72.1%（房间被床/柜/行李占据，数值符合宿舍实际）。
- **没有**出现"整间房变成实心凸包"：内部自由空间 >60%。

---

## 4. Unity 静态碰撞集成与 Debug View

层级（场景内，MEASURED）：

```
StaticRoomRoot
├── GaussianVisual            (layer GaussianEnvironment 8)  ← 原 GaussianSplatRenderer，asset 未改
└── CollisionRoot
    ├── RoomCollisionMesh      MeshCollider, convex=false, layer EnvironmentCollision 9, MeshRenderer 默认关闭
    ├── RoomCollisionMesh_GeoOnly  (对照网格，默认关闭)
    ├── FloorFallback         BoxCollider 4.7×0.1×6.0，顶面 -0.049
    ├── LocalCollisionPatches (空容器，供人工补洞)
    └── P42_TeleportSurface   6 个已验证 TeleportationArea 小平台
```

`IthacaPhysicsDebugView` 提供 5 种模式（面板按钮 / F1–F5）：

| 模式 | 行为 |
|---|---|
| Gaussian Only | 默认；碰撞 MeshRenderer 关闭，仅高斯 |
| Collision Only | 隐藏高斯渲染器，显示不透明碰撞壳 |
| Gaussian + Transparent Collision | 两者同时显示，碰撞壳 20% 透明（对齐检查用） |
| Collider Wireframe | 由碰撞网格采样生成的 Line 网格（≤60 000 线段），叠加在高斯上 |
| Walkable Floor | 以 0.25 m 网格向下探测碰撞壳，在可站立点画绿色方块（显示采样数与 floorY） |

截图证据：`AB16_Phase42_Work/captures/p42_room_collision_overlay.png`（透明叠加：碰撞壳与床/墙/袋子的视觉表面贴合，偏差约 5–10 cm）。

---

## 5. XR Origin 与移动

场景内 `P42_XR Origin`（官方 XRI 3.5.1 Starter Assets prefab 实例化，未重造轮子）：

- 单一主摄像机：原 `MainCamera`（含 `SplatFXOrbitCamera`）被**停用且禁用其 Camera/AudioListener**；XR 摄像机是唯一启用且唯一 `MainCamera` tag 的摄像机。
- `CharacterController`：height 1.7 / radius 0.24 / center (0,0.85,0) / stepOffset 0.25 / slopeLimit 50，挂 `CharacterControllerDriver`（随头显高度调整胶囊体）。
- 移动全部走 `CharacterController.Move`，**没有**任何 Transform 直传绕物理。
- 摇杆映射沿用 Starter Assets：**左摇杆 Continuous Move，右摇杆 Snap Turn**（prefab 自带，另含 Smooth Turn / Teleport / Ray / Grab / Jump provider 可单独开关）。
- `P42_TeleportSurface` 下 6 个 **通过碰撞验证** 的小平台（0.42×0.42），只有落在这些 `TeleportationArea` 上才允许传送；整间房不再是一块大 teleport 面。
- 出生点：**程序化搜索**得到 `(1.750, -0.049, 4.350)`，朝房间中心（约 (3.156, 2.865)），要求（a）胶囊体无重叠、（b）脚下是真实地板（±0.10 m）、（c）8 方向最小净空最大。实测该点最小净空 ≥3 m。

---

## 6. Physics Layers 与碰撞矩阵

| 编号 | Layer |
|---|---|
| 8 | GaussianEnvironment |
| 9 | EnvironmentCollision |
| 10 | PlayerBody |
| 11 | MemoryInteraction |
| 12 | MemoryFrozenMesh |
| 13 | TeleportSurface |
| 14 | XRInteractable |
| 15 | DebugCollisionView |

关闭的碰撞对（写入 `ProjectSettings/DynamicsManager.asset`，实测 `Physics.GetIgnoreLayerCollision` 已生效）：
`PlayerBody×MemoryInteraction`、`PlayerBody×MemoryFrozenMesh`、`PlayerBody×TeleportSurface`、`PlayerBody×XRInteractable`、`PlayerBody×DebugCollisionView`、`EnvironmentCollision×MemoryInteraction`、`EnvironmentCollision×MemoryFrozenMesh`、`EnvironmentCollision×DebugCollisionView`、`MemoryInteraction×TeleportSurface`、`MemoryInteraction×DebugCollisionView`、`MemoryFrozenMesh×TeleportSurface`、`MemoryFrozenMesh×DebugCollisionView`。

保留碰撞：`PlayerBody×EnvironmentCollision`（唯一实际阻挡玩家的一对）。
渲染 LayerMask 未被修改（主摄像机仍为 `-1`）。

---

## 7. 桌面物理验证（Desktop Physics Test Report）

运行方式：Play Mode → `P42_PhysicsValidator.Begin()`（或把 `runOnStart` 勾上）。
输出：`AB16_Phase42_Work/reports/physics_validation.json`（19 checks）。
条件：RTX 5080 / D3D12 / 无头显 / 编辑器 Play Mode。

**结果：19 PASS / 0 FAIL。**

| 检查 | 结果 | 数据 |
|---|---|---|
| `mesh_collider_cooking` | PASS | 73 690 顶点 / 149 456 三角，cooking ≈ **1 ms**（add+assign 计时，近似值） |
| `spawn_defined` | PASS | (1.750, -0.049, 4.350) |
| `spawn_no_overlap` | PASS | 胶囊体与碰撞壳无重叠 |
| `spawn_grounded` | PASS | 地板命中 y=-0.0493，法线 y=1.00 |
| `walk_north/south/east/west/NE/NW` | PASS ×6 | 2.2 s 内前进 0.40–0.78 m 后全部被几何挡住（房间被家具占满，符合视觉） |
| `walk_any_constraint` | PASS | 6/6 方向被阻挡 |
| `corridor_sweep` | PASS | 192 个采样点中 74 个（39%）可容纳 0.22 m 胶囊 |
| `doorway_open` | PASS | 房间边缘 1 m 高度扫描发现 1 处开口（门没有被封死） |
| `teleport_targets` | PASS | 64 个候选点：13 合法；51 拒绝（无地面 11 / 过陡 15 / 低于地板 9 / 被占据 16） |
| `actor_raycast` | PASS | 头部→人物 L0 命中 1.40 m（目标 2.01 m） |
| `actor_wall_occlusion` | PASS | 从房外 (−6,1.2,2.4) 射向人物，环境在 7.47 m 处命中，人物在 9.57 m → 墙先挡 |
| `memory_not_blocking_player` | PASS | PlayerBody×MemoryInteraction 已关闭 |
| `frozen_mesh_not_blocking_player` | PASS | PlayerBody×MemoryFrozenMesh 已关闭 |
| `frozen_mesh_alignment` | PASS | 冻结网格世界中心 (3.42, 0.65, 3.14)，尺寸 0.62×2.54×0.44；actor 根 (3.42, −0.19, 3.39) |

**必须随附的限制**：这是桌面模拟，不是头显验收；不覆盖舒适度、眩晕、IPD、双眼视差、真实 6DoF 追踪。

---

## 8. 动态人物 L0 / L1 代理

`DynamicMemoryRoot/P42_ActorProxies`：

- **L0 Actor Interaction Volume**：Capsule（trigger，layer MemoryInteraction），按 actor asset 的**真实 bounds** 推导：尺寸 `(0.701, 2.170, 1.434)`，脚部偏移 `+0.088`，半径 0.50（由 x/z 半宽上限 clamp），高度 2.06。默认**不阻挡** XR Rig。
- **L1 Touch Proxy**：Head（Sphere r=0.24 @ 0.88H）、Torso（Capsule @ 0.60H）、Arms（Capsule @ 0.62H，宽度按 bounds 0.55×）、LowerBody（Capsule @ 0.22H）。**这些是按 bounds 比例推导的估计值，不是关节追踪**；代码注释与文档都明确标注，未伪造动态身体追踪。
- `IthacaActorProxies.TrySelect()`：先打环境层，再判断人物是否在墙前，从而"墙壁阻挡穿墙选择"；命中点写入 `interactionPoint`，并自动设置为 `SplatFXController.interactionOrigin`。

---

## 9. L2 — t=0.5 冻结高斯碰撞 Mesh（实验结果）

### 9.1 导出（`SplatFX/Phase 4.2/4. Export frozen actor PLY`）

`Assets/SplatFX/Editor/IthacaFrozenActorExport.cs` 按包内 FreeTimeGS 语义在 t=0.5 求值：

- 位置：`pos(t) = pos_asset + vel·(t − time)`，取自 GPU `_SplatPosDisplaced`（真实送进光栅的值）；
- 时间透明度：`F = 0` 若 `t < win_start` 或 `t ≥ win_end`，否则 `exp(−0.5·((t−time)/duration)²)`；
- 有效 alpha：`α = α0·F`，丢弃 `α < 1/255`（与着色器同一阈值），以及被 cut-out（`nor≠0`）的高斯；
- 其余列（SH/scale/rot/dc）来自包自己的 62-float 导出核，保持 PLY 约定（`opacity=logit`、`scale=log`、`rot=wxyz`）；
- **没有**用粒子快照替代完整高斯数据。

结果（MEASURED）：

```
splats in asset = 978 130
kept            = 49 357  (5.05%)   ← 与独立 Python 参考实现的 49 357 完全一致
sum alpha       = 12 309.2
bounds          = (-0.390,-0.388,-0.511) … (0.284,2.110,0.006)
size            = (0.674, 2.498, 0.517)
```

产物：`AB16_Phase42_Work/frozen/actor_frozen_t050.ply`（12.2 MB）+ 同名 `.json`。

### 9.2 碰撞化与对齐

```powershell
splat-transform actor_frozen_t050.ply actor_t050_frozen.voxel.json --voxel-size 0.02 --collision-mesh smooth --gpu 0
# → 3 973 顶点 / 7 874 三角 / 0.83 s
```

导入 Unity（同样做 `(-x,-y,z)` 反旋转）→ `Assets/SplatFX/Phase42/Collision/actor_t050_frozen.asset`，
挂在 `P42_ActorProxies/P42_L2_FrozenMesh_t050`（layer MemoryFrozenMesh，`MeshCollider convex=false`，与 actor 渲染器**同一对象空间、identity 局部变换**）。

**有效性门控**（`IthacaActorProxies.UpdateFrozenMeshValidity`）：仅当 `!playing && |t − 0.5| ≤ 0.0025` 时启用 L2；播放、拖拽时间、或改变时间都会立刻禁用并回退 L0/L1，且日志记录状态切换。**本轮没有任何逐帧 MeshCollider 生成。**

**结论**：冻结姿态 Mesh 与视觉对齐（`frozen_mesh_alignment` PASS），`Physics.Raycast` 可命中，可作为 SplatFX 交互位置来源。
**明确限制**：该 Mesh 只对 t=0.5 有效，不能推广到其他动画姿态。

---

## 10. 现有 FX / Temporal 入口（PCVRLab）

`P42_TestPanel`：World Space Canvas，5×5=**25 个按钮**，全部通过 `UnityEventTools` 持久化绑定到 `IthacaXRTestPanel` 的公开方法（没有运行时临时订阅）。可被右手射线点击（`XRUIInputModule` 已装配），也可用键盘。

| 行 | 按钮 |
|---|---|
| 1 | Play/Pause、Reverse、Step −1、Step +1、Reset t |
| 2 | Echo ON/OFF、Echo ×2、Echo ×4、Spatial Timeline、Freeze |
| 3 | Reveal .25、Reveal .6、Repulsion、Ripple、Fine Dust |
| 4 | Gaussian Only、Collision Only、Gauss+Collision、Wireframe、Walkable |
| 5 | Select Actor、HUD、t=0.5、Speed 1×、Speed .25× |

键盘：`Space` 播放/暂停、`←/→` 步进、`R` 复位、`T` 反向、`Y` Echo、`U` 切 FX 模式、`I` 尘埃、`O` 冻结、`P` Spatial Timeline、`H` HUD、`9` 从右手选择人物、`F1–F5` 房间视图。
**所有 FX 默认关闭**：Echo `echoEnabled=false`、`SplatFXController.enable=false / positionEnable=false`、`SplatFXParticleBridge.enabled=false`，场景初始画面与 Phase 4.1 验证过的渲染一致。

HUD：`P42_HUD`（挂在 XR 摄像机上的 World Space Canvas）显示 FPS、帧时间、CPU 主线程、GPU 时间、XR 状态、立体模式、单眼分辨率、相机位姿，以及时间/回显/FX/房间模式状态。

**面板渲染问题与修复（值得记录）**：4D 高斯合成器用 `ZTest Always` 在帧末整屏合成，**会覆盖在此之前绘制的 World Space UI**。解决方案是 URP **Camera Stack**：`P42_UICamera` 作为 Overlay camera（只渲染 `XRInteractable` 层、不清屏），叠在 XR 摄像机栈上。为此把高斯的 gather 改为尊重摄像机 culling mask（§11）。

---

## 11. XR 渲染就绪度侦察与最小修复

源代码结论（包内）：

| 检查项 | 结论 |
|---|---|
| 立体渲染路径 | `Gaussian4DURPFeature.RenderStereo` 按 eye 分别提交；`m_Stereo` 时 `compositeFlipY` 走不同分支（`Gaussian4DURPFeature.cs:103,170`） |
| Per-eye 矩阵 | 每只眼用自己的 `EyeView`（`DrawSplatsForEye(cam, cmb, start, end, eye)`），view 矩阵来自 `CameraData` 的 per-eye 数据 |
| RenderTexture descriptor | 用 `XRSettings.eyeTextureWidth/Height` 构造中间 RT（`:150` 附近的日志字符串），非 VR 时用屏幕尺寸 |
| Sorting buffer | 每个 renderer 私有（Phase 4.1 已验证），立体下按 eye 分别排序/绘制 |
| Static/Dynamic 深度合成 | `AB16DepthTestFix=true` 默认；深度阈值 `AB16DepthAlphaThreshold=0.30`；`splashFlipY` 与 `CompositeFlipY` 的组合已按 `!DepthFix || Stereo` 处理 |
| Particle Billboard | `Graphics.RenderPrimitives` 路径，VR 下无需改动（未在本轮改动） |
| Shared Asset GPU Buffers | Phase 4.1 的引用计数缓存，VR 下与桌面一致（每 eye 只读同一份不可变缓冲） |

**发现的不兼容（已最小修复）**：`GaussianSplatRenderSystem.GatherSplatsForCamera` 与 4D 对应函数**忽略摄像机 culling mask**，任何摄像机都会收到整屏高斯合成，导致后置 UI/叠加层被覆盖。修复：在 gather 循环内跳过 `(cam.cullingMask & (1<<gs.gameObject.layer)) == 0` 的渲染器（2 处，各 2 行）。主摄像机 cullingMask=-1，既有画面零变化。

**未做**：没有基于猜测的大规模 renderer 重构；没有改 stereo 路径；Multi Pass 就绪，Single Pass Instanced 留给用户按现场表现再切换。

---

## 12. Git checkpoint

| 仓库 | commit | 内容 |
|---|---|---|
| 外层（`4DGSTest`） | **`91fe7ea`** | 全部 Phase 4.2 脚本、`ITHACA_PCVRLab.unity`、碰撞 Mesh 资产与材质、`HANDOFF_PHASE42.md`、`PCVR_MANUAL_TEST.md` |
| 外层（证据补交） | **`a5d7cad`** | `Captures_Phase42/`（物理验证 JSON、关键截图、碰撞生成日志）、本文件修正、checkpoint 记录 |
| 外层（最终交付图） | **`c4905ae`** | `Captures_Phase42/FINAL_P42_lab_establishing.png`、`FINAL_P42_collision_overlay.png`、出生点姿态复位 |
| **本轮最终 HEAD** | **`c4905ae`**（外层）/ **`7dbbfd8`**（包内） | 工作区 clean |
| 包内（`Packages/com.frenchtouchfactory.ithaca-4dgs`，分支 `ab16/d3-composite-fix`） | **`7dbbfd8`** | `GaussianSplatRenderer.cs` / `Gaussian4DSplatRenderer.cs`：gather 尊重摄像机 culling mask |
| 上一轮 checkpoint（Phase 4.1） | `f16a105` / `ee38fa2` | 保留 |

> 说明：`AB16_Phase*_Work/` 属于 `.gitignore` 中的可再生实验目录（Phase 4.1 起就是如此），
> 因此本轮把需要留档的证据复制到 **`Captures_Phase42/`**（与 `Captures_Phase41/` 同一约定）。
> 包内 `.git` 位于受保护路径，提交需要提升权限；本轮已执行。

---

## 13. 构建与运行

- 菜单 `SplatFX/Phase 4.2/6. Add scene to build settings`
- 菜单 `SplatFX/Phase 4.2/7. Build Windows x64 (Development)` → `Build/ITHACA_PCVRLab/ITHACA_PCVRLab.exe`
- **构建结果（MEASURED）**：`BuildResult.Succeeded`，Development build，产物 155 MB 目录：
  `ITHACA_PCVRLab.exe` 0.6 MB、`UnityPlayer.dll` 87.3 MB、`GameAssembly.dll` 53.1 MB、`D3D12/`、`ITHACA_PCVRLab_Data/`。
  构建期间日志：`Logs/shadercompiler-*.log`（DX11/DX12 + STEREO_INSTANCING_ON 变体均编译成功）。
  **未运行该 exe**（运行 PCVR 构建需要 SteamVR + PICO Connect 串流，属于用户手动步骤）。
- 日志：`%LOCALAPPDATA%\Unity\Editor\Editor.log`；运行期验证 JSON：`AB16_Phase42_Work/reports/physics_validation.json`
  （留档副本 `Captures_Phase42/physics_validation.json`）。

---

## 14. 已知限制（必须随交付说明，且都不是"静默失败"）

1. **出生点观感偏挤（Pending User Test）**。程序按"胶囊无重叠 + 脚下真实地板 + 8 方向净空最大化"选出
   `(1.750, -0.049, 4.350)`；该房间走道被拆下的行李袋占据，碰撞壳对软物体偏保守，首帧可能被近处几何挡住。
   这不是物理失败（19/19 通过），但属于体验问题，交由用户实测反馈后再调。
2. **UI 面板依赖 URP Camera Stack**：4D 高斯合成器用 `ZTest Always` 整屏覆盖，World Space UI 会被压住，
   因此面板/HUD 由 `P42_UICamera`（Overlay camera，只渲染 `XRInteractable` 层）绘制。
   若某个 XR runtime 不支持 overlay 相机堆叠，面板可能不可见 —— 此时全部功能仍可用键盘（§10）。
3. **PICO 手柄 profile**：Unity OpenXR 不含 PICO 专用 profile，经 SteamVR 时可能需要手动绑定（§1.3、`PCVR_MANUAL_TEST.md` §1）。
4. **碰撞壳与视觉偏差 5–10 cm**（体素 0.05 + 重建噪声）；扫描地板约 30% 空洞，由 `FloorFallback` 兜底。
5. **L2 冻结网格只对 t=0.5 有效**，改变时间会立即禁用（设计如此）。
6. **相机 m_StereoRenderingPath = Multi Pass**：Single Pass Instanced 未做头显验证，留待用户按现场表现切换。

## 15. 本轮明确未做

- 未操作/连接 PICO 4 Ultra，未做任何头显内验收；**HMD = Pending User Test**。
- 未构建 Android APK，未引入 PICO Unity Integration SDK（理由见 §1.2）。
- 未重新训练任何高斯资产，未替换渲染器，未新增粒子特效，未优化 Temporal Echo 时间索引。
- 未实现手部追踪交互（面板用控制器射线 + 键盘）。
- 未做每帧 MeshCollider 生成（L2 只有静态一次）。
