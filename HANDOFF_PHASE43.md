# HANDOFF — Phase 4.3 : Memory Card → Particles → 4DGS（交互地基）

> 日期：2026-12-17  
> 场景：`Assets/SplatFX/Phase43/Scenes/ITHACA_MemoryCardLab.unity`  
> 资产：视频卡使用 `Assets/Video/4dgs_test_qyh.mp4`；粒子目标是既有 4DGS
> `Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs.asset`  
> **HMD 状态：Pending User Test**。本轮没有操作头显；所有"PASS"均为 Editor Play Mode
> （D3D12，桌面模拟）内的自动化验证。

---

## 0. 结论摘要

| 交付项 | 状态 | 证据 |
|---|---|---|
| 通过 Unity 插件操作当前 Editor 实例 | **可用** | `unity status` ready；`unity command script eval`、scene open、Play Mode start/stop、`capture game_view` 均成功 |
| 当前工程 Play Mode 黑屏/Compute Kernel 报错定位与修复 | **已修复** | 之前 Editor 跑在 D3D11；`SplatUtilities`/`Splat4DUtilities` 需要 DXC/wave ops，D3D11 下所有 kernel 无效（2 000 条 console error、3D/4DGS 全黑）。Windows 图形 API 顺序改为 **D3D12 优先**，Editor 以 `-force-d3d12` 重启后 GPU=Direct3D12，既有 PCVRLab 4DGS 正常出图 |
| 视频卡片（竖版、循环播放、悬浮、可点击） | **已建成并运行** | `SplatFXVideoCard`；probe 空闲帧 `videoReady=true, videoPlaying=true` |
| XR Rig 点击链路 | **代码/UI 配置就绪；硬件扳机待 HMD 验证** | 2 个 `Near-Far Interactor`，`enableUIInteraction=true`，UI Press 绑定存在；uGUI `GraphicRaycaster` 命中卡片（probe 实测）；点击通过指针事件链进入 `OnPointerClick` |
| 卡片消散 → 粒子 → 汇聚到 4DGS | **完整跑通** | 20 000 粒子；`LastSnapshotAlive=49 357`、`LastCardSpawnCount=20 000`；probe **12/12 PASS** |
| 重置 / Replay | **PASS** | probe 中 RESET 回到 Idle；点击 REPLAY 按钮（uGUI 路径）重新触发并再次生成粒子 |
| 旧粒子桥 `Emit()` 路径回归 | **PASS（数值）** | probe 在重置后调用 `bridge.Emit()`，`ActiveParticleCount > 0` |
| Windows x64 Development Build | **构建成功** | `Build/ITHACA_MemoryCardLab/ITHACA_MemoryCardLab.exe`；**未完成独立 exe 的运行验证**（见 §6） |
| 可复现场景构建器 | 完成 | 菜单 `SplatFX/Phase 4.3/1. Build Memory Card Lab` |
| Git checkpoint | **未提交**（本轮未要求 commit） | 工作区改动见 §7 |

---

## 1. 本轮最重要的环境发现（必须先读）

### 1.1 为什么一开始 Play Mode 是黑的

会话开始时 Editor 运行在 **Direct3D 11**（`SystemInfo.graphicsDeviceType = Direct3D11`），
而 ITHACA 的 `SplatUtilities.compute` / `Splat4DUtilities.compute` 使用：

```
#pragma require wavebasic
#pragma require waveballot
#pragma use_dxc
```

在 D3D11 下这两个 compute shader 的所有 kernel 都不可用：
`GetKernelThreadGroupSizes(0..)` 抛 `IndexOutOfRangeException: Invalid kernelIndex ...`，
而 4DGS/3DGS 的 URP gather 会逐相机调用它们 → `GaussianSplatRenderer.SortPoints` 每帧抛错，
渲染管线中止，Game View 只剩 UI/HUD，3D/4DGS 全黑。

这不是 Phase 4.2 场景或 4DGS 资产的问题：同一个场景用 D3D12 启动后，既有 4DGS 角色正常渲染。

### 1.2 已做的修复

- `ProjectSettings/ProjectSettings.asset`：Windows Standalone 图形 API 顺序
  `[Direct3D11, Direct3D12]` → **`[Direct3D12, Direct3D11]`**（`m_APIs: 1200000002000000i`）。
- 以 `-force-d3d12` 重启 Editor（当前 Editor 进程是 D3D12）。之后验证：
  - `SplatUtilities.CalcDistances` kernel 正常（thread group 1024）；
  - `ITHACA_PCVRLab` 的 4DGS 角色可在 D3D12 Play Mode 中正常渲染；
  - 新场景 `ITHACA_MemoryCardLab` 全程无 compute/kernel 错误。

> **注意 1**：如果以后用 Hub 启动 Editor 仍落到 D3D11，请加 `-force-d3d12` 或确认项目
> Graphics API 设置未被改回。独立 Player 默认也会优先选 D3D12。
>
> **注意 2（工作区差异）**：本次会话开始时工作区里 `ProjectSettings.asset` 的
> `preloadedAssets` 被手动清空；在 Play Mode / Build 过程中 Unity XR Management 又把
> `XRGeneralSettingsPerBuildTarget` 与 `OpenXRPackageSettings` 写回。当前
> `ProjectSettings.asset` 相对 HEAD 的差异**只剩图形 API 顺序**（preloadedAssets 与 HEAD
> 一致）。如果这个"清空"是你有意为之，请在 HMD 测试前确认 XR 初始化行为。
>
> **注意 3**：`Packages/manifest.json` / `packages-lock.json` 里的 `com.coplaydev.unity-mcp`
> 是会话开始前已有的用户改动，本轮未动。`Assets/Video/` 也是用户放入的未跟踪目录。

### 1.3 插件可用性说明

- `unity status`：1 个实例（`ITHACA_PCVRLab`/`4DGSTest`，Unity 6000.6.8f1，D3D12，state=ready）。
- DSH 的 `unity_eval` / `unity_list_commands` 包装工具在本次会话中多次返回空 `data`；
  但 `unity command script eval ... --result-only --json`、`unity command capture ...` 等
  **CLI 层 Pipeline 命令稳定可用**，本轮全部操作与验证均通过它完成。
- 插件操作不是只读探测：本轮实际执行了建场景、改 ProjectSettings、Play Mode、截图、
  Build 等写操作。
- Editor 的 Play Mode 会触发域重载，命令后需等待 6–10 秒再连；`editor.playmode stop`
  常返回连接关闭，属正常现象。

---

## 2. 本轮交付的交互（已经跑通的版本）

### 2.1 用户路径

1. 打开 `Assets/SplatFX/Phase43/Scenes/ITHACA_MemoryCardLab.unity`，进入 Play Mode。
2. 初始（**Idle**）：左侧竖版视频卡循环播放 `4dgs_test_qyh.mp4`；4DGS 角色不可见
   （`opacityScale = 0`，但 renderer 保持启用，快照钩子仍工作）；底部状态条显示操作提示。
3. 用 XR Rig 的 Near-Far Interactor 射线（或 poke）指向视频卡并按扳机/捏合
   （鼠标在 Game View 中点击卡片走同一条 uGUI 路径；桌面调试也可用 `Enter` / `Space` / `C`）。
4. 点击后时间线（总 2.05 s，`unscaledDeltaTime`）：
   - `0.00–0.50 s` **CardDissolving**：卡片按噪声阈值消散（自定义 UI 着色器 + 自发光边缘），
     同时下一帧渲染时捕获 4DGS 快照（`captureTime = 0.5`，49 357 个活跃高斯），
     在卡片表面生成 20 000 个带视频颜色的粒子。
   - `0.50–1.35 s` **Converging**：20 000 个粒子沿带延迟、上抛弧线与侧向涡旋的
     Bezier 轨迹飞向 4DGS 的目标高斯位置；每个粒子到达即精确落在目标点上。
   - `1.35–2.05 s` **Revealing**：粒子整体淡出，4DGS 角色在同一捕获时刻
     `t = 0.5` 从 `opacity 0 → 1` 淡入。
   - `2.05 s` **Revealed**：粒子缓冲清空；4DGS 从 `t = 0.5` 开始播放并循环；
     状态条变为 `4DGS LIVE · memory restored`。
5. 底部 `REPLAY` 按钮：回到 Idle、重播视频并立即再次触发整条序列；
   `RESET`（或 `R` 键）：回到 Idle 等待下一次点击。

### 2.2 设计要点（为什么说是"地基"）

- **状态机与视觉解耦**：`SplatFXMemoryCardSequence` 只依赖四个契约：
  `SplatFXVideoCard.Clicked` / `BeginCardTransition` / `SplatTemporalActor` 透明度与时间 /
  `SplatFXParticleBridge` 粒子状态。以后换更漂亮的特效只改实现，不需要改交互协议。
  （目前 Replay/Reset 的事件、键盘、UI 都只是这一层的薄封装。）
- **复用已有粒子桥而不是另起炉灶**：在 `SplatFXParticleBridge` 上新增
  `SimMode.CardConverge = 3` 和 `BeginCardTransition(...)`，原有 Liberate/Extract/Reassemble
  代码路径保持原样；卡片粒子与旧 `Emit()` 共用同一套 snapshot/render/rings。
  旧 `Emit()` 路径在 probe 里数值回归通过。
- **不破坏旧场景/旧资产**：
  - 没有修改 `ITHACA_PCVRLab.unity`、`converted_world_endpoint.ftgs*`、视频源文件、
    `SplatFXSnapshot.compute`、`SplatFXParticleDraw.shader`、`SplatFXController`；
  - 4DGS 角色是**新场景里的渲染器副本**（用 `EditorUtility.CopySerialized` 从 Phase 4.2
    `DynamicMemoryRoot` 的 `Gaussian4DSplatRenderer` 复制），只挂 `SplatTemporalActor`
    一个时间驱动，不挂 `Gaussian4DPlayer` / `AB16EndpointPlayer`，避免抢时间轴。
- **URP Camera Stack 兼容**：4DGS 合成器使用 `ZTest Always` 整帧覆盖，因此卡片/控制条放在
  `XRInteractable`（layer 14）由 `P43_UICamera`（Overlay）绘制，沿用 Phase 4.2 的方案。
  同时修了粒子桥的一个真实问题：`OnBeginCamera` 原来会把 Overlay 相机当作粒子渲染目标，
  导致 `Graphics.RenderPrimitives` 的粒子只提交给 UI Overlay 相机且不可见；现在
  `OnBeginCamera` 跳过 Overlay 相机，`DrawParticles` 兜底到 `Camera.main`。

---

## 3. 场景结构与参数（`ITHACA_MemoryCardLab.unity`）

场景由 `Assets/SplatFX/Editor/IthacaMemoryCardLabBuilder.cs` 从空场景生成，可重复构建：

```
P43_Environment
  └─ StageFloor                Plane 40×40 m @ y=0, layer 9 (EnvironmentCollision)，URP Unlit 深蓝灰
P43_XR Origin                  XRI 3.5.1 Starter Assets 的 "XR Origin (XR Rig).prefab" 实例
  ├─ Camera Offset/Main Camera Camera: SolidColor #020306.., FOV 60, near .05, far 200
  │   └─ P43_UICamera          Overlay 相机，只画 layer 14，挂到 Main Camera 的 Camera Stack
  ├─ Left/Right Near-Far Interactor（enableUIInteraction=true；UI Press 输入绑定已核对）
  ├─ CharacterController h=1.7/r=.24；IthacaDesktopLocomotion（WASD / Q,E / 右键拖动视角）
  └─ 其余 Starter Assets 的 Locomotion 对象
EventSystem                    EventSystem + XRUIInputModule（enableXRInput + enableMouseInput）
P43_MemoryActor                4DGS 渲染器副本；pos (0.58, 0.39, 3.55)，rot Y=180°
  └─ P43_CardParticles         SplatFXParticleBridge（target=上者，20000 粒子，CardConverge）
P43_MemoryCardStage
  ├─ P43_MemoryCard            World-space Canvas 520×925 @ scale 0.001 = 0.52×0.925 m，layer 14
  │   ├─ Poster / Video        竖版 9:16 画面；Video=1280×720 RenderTexture 的裁切 uvRect
  │   ├─ Accent 0..3 / Title / Hint
  │   └─ SplatFXVideoCard      + VideoPlayer（VideoClip=4dgs_test_qyh，loop，无音频）
  ├─ P43_StageControls         Canvas 980×150 @ scale 0.001 = 0.98×0.15 m @ (0, 0.64, 1.40)
  │   └─ Status / BTN_Replay / BTN_Reset；SplatFXStageControls
  └─ P43_MemoryCardSequence    SplatFXMemoryCardSequence
```

关键舞台参数（米，观察者眼高 ≈ 1.361）：

| 对象 | 位置 / 旋转 | 备注 |
|---|---|---|
| 观察者（XR Origin + Camera） | (0, 0, 0)，yaw 0，看向 +Z | 镜头自带 TrackedPoseDriver，可原地站立 |
| 视频卡 | (-0.68, 1.33, 1.45)，identity | 正面法线 = **-forward**（与 Phase 4.2 World Canvas 约定一致） |
| 4DGS 角色根 | (0.58, 0.39, 3.55)，Y=180° | 让角色正面朝向观察者；底部接近 y=0 地面 |
| 状态/控制条 | (0, 0.64, 1.40)，identity | 底部居中，始终可见 |
| 地面 | y=0，layer 9 | 无房间/家具，避免 Phase 4.2 宿舍的遮挡与碰撞干扰 |

4DGS 资产信息：`converted_world_endpoint.ftgs`，978 130 splats，121 帧（endpoint），
时间数据 `converted_world_endpoint.ftgs_tmp.bytes`。初始隐藏，`captureTime = 0.5`。

视频信息（实测 ffprobe）：h264，1920×1080，30 fps，148 帧，4.933 s，带 AAC 音频（本轮静音）。
画面有效内容是居中的 **608×1080 竖版**，两侧为黑边。卡片**不重编码源视频**：
`RawImage.uvRect = (0.341667, 0, 0.316667, 1)` 裁到有效区；编辑期/回退用预裁的
`card_poster.png`（456×810，来自 1.0 s 帧，`npotScale=None` 保持比例）。

### 3.1 粒子桥新增字段/方法

`SplatFXParticleBridge`：

- `SimMode.CardConverge = 3`
- `BeginCardTransition(CardSample[] samples, Vector3 cardCenter, Vector3 cardNormal, int count = -1)`
- 公开字段：`flightDuration` (1.25 s)、`flightDelay` (0.35 s)、`arcHeight` (0.45 m)、
  `swirl` (0.35 m)、`cardScatter` (0.02 m)、`transitionTime`
- 只读诊断：`TransitionActive`、`LastSnapshotAlive`、`LastCardSpawnCount`、`LastCardSpawnSucceeded`
- 内部新增 `CSSpawnFromCard` kernel（`SplatFXParticleSim.compute`）：粒子起点/颜色来自 CPU
  上传到 `_CardSamples` 的 20 000 个采样；目标来自既有 `CSSampleSnapshot` 写出的 `_Snapshot`。
  `p.vel` 在 CardConverge 里复用为"轨迹起点"；**绝不能在模拟中覆盖**（这一点踩过一次坑：
  最初末尾写了 `p.vel = p.target`，第二帧起点变目标，粒子直接瞬移到角色）。
- `CSSimulate` mode 3：`delay = flightDelay * (0.30 + 0.70*seed)`，`u = saturate((transitionTime -
  delay)/flightDuration)`，smootherstep 缓动；中点抬起 + 侧向偏移的二次 Bezier + 两端为零的
  小回环；`u=0` 时粒子在卡片表面，`u=1` 时精确等于 `p.target`。
- `Pump()` 的 `_snapshotDispatched` 分支按 `_cardSpawnPending` 选择 `SpawnCardFromSnapshot()`
  或旧 `SpawnFromSnapshot()`；`Clear()` 现在会取消挂起的 emit/snapshot 状态。
- `OnBeginCamera` 忽略 Overlay 相机（见 §2.2）。

> 兼容性：旧模式 0/1/2 的 shader 逻辑、`CSSpawnFromSnapshot`、`CSKillAll`、渲染 shader 未改；
> `SplatFXParticleSim.compute` 仅新增 kernel/变量，以及把积分条件从
> `_SimMode != 2u && _SimMode != 1u` 等价收窄为 `_SimMode == 0u`（mode 3 自己解析求位置）。

### 3.2 采样细节

- `SplatFXVideoCard.BuildParticleSamples(count)` 在点击瞬间做**一次** CPU readback：
  读 1280×720 RT → 在卡片可见面取 `cols × rows` 抖动网格（约 106×189）→ `Texture2D.GetPixel`。
  颜色做 sRGB→Linear 转换（`c.linear`），否则粒子在 Linear 色彩空间下会发灰发白。
  `position = faceRect.TransformPoint(local)` 得到世界坐标。
- 卡片点击时 `videoReady=true` 用当前视频帧；视频未准备好时自动回退到 poster。
- 粒子颜色是"当前帧卡片像素颜色"，因此消散瞬间能看出卡片的衣服/背景色块延续到粒子云。

---

## 4. 新增/修改文件

### 4.1 新增

| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Runtime/SplatFXVideoCard.cs` | 视频卡：VideoPlayer/RenderTexture/poster、hover、点击事件、消散驱动、粒子采样 |
| `Assets/SplatFX/Runtime/SplatFXMemoryCardSequence.cs` | 状态机：Idle → CardDissolving → Converging → Revealing → Revealed；Reset/Replay、键盘调试 |
| `Assets/SplatFX/Runtime/SplatFXStageControls.cs` | 状态文字 + Replay/Reset 按钮绑定 |
| `Assets/SplatFX/Runtime/SplatFXMemoryCardProbe.cs` | Play Mode 验证探针（不在场景里，按需创建）：uGUI raycast 点击、分阶段截图、JSON 报告、reset/legacy emit/replay 校验 |
| `Assets/SplatFX/Shaders/SplatFXCardDissolve.shader` | 卡片 UI 噪声消散着色器（`SplatFX/UI/CardDissolve`，发光边缘） |
| `Assets/SplatFX/Editor/IthacaMemoryCardLabBuilder.cs` | 场景构建器 + 菜单 + 构建入口 + 编辑期校验 |
| `Assets/SplatFX/Phase43/Art/card_poster.png` | 预裁竖版 poster（456×810） |
| `Assets/SplatFX/Phase43/Generated/VideoCard_RT.renderTexture` | VideoPlayer 目标 RT 资产（1280×720 ARGB32） |
| `Assets/SplatFX/Phase43/Materials/CardDissolve.mat` | 卡片消散材质资产 |
| `Assets/SplatFX/Phase43/Materials/StageFloor.mat` | 舞台地面 URP Unlit 材质 |
| `Assets/SplatFX/Phase43/Scenes/ITHACA_MemoryCardLab.unity` | 生成的可运行场景 |
| `HANDOFF_PHASE43.md` | 本文件 |
| `Captures_Phase43/` | 证据：probe 截图 13 张 + `probe/report.json` + `storyboard.png` + `validation.txt` |

### 4.2 修改

| 文件 | 改动 |
|---|---|
| `Assets/SplatFX/Runtime/SplatFXParticleBridge.cs` | CardConverge 模式、卡片采样缓冲、`BeginCardTransition`、Overlay 相机修复、诊断字段 |
| `Assets/SplatFX/Resources/SplatFXParticleSim.compute` | 新增 `CSSpawnFromCard` kernel、Card 参数与 mode 3 轨迹 |
| `ProjectSettings/ProjectSettings.asset` | Windows Graphics API → D3D12 优先（见 §1.2） |
| `ProjectSettings/EditorBuildSettings.asset` | 把 `ITHACA_MemoryCardLab.unity` 加入 Build Settings 首位（保留 PCVRLab） |

### 4.3 构建产物

`Build/ITHACA_MemoryCardLab/`（Development）：`ITHACA_MemoryCardLab.exe`、
`UnityPlayer.dll`、`GameAssembly.dll`、`ITHACA_MemoryCardLab_Data/`、`D3D12/`。
构建结果 `BuildResult.Succeeded`（通过 `BuildWindows64To` 返回）。

---

## 5. 验证结果（MEASURED，D3D12，Editor Play Mode）

探针调用（Play Mode 内，从命令行 eval）：

```
SplatFX.SplatFXMemoryCardProbe.Begin("D:/VR_UnityProject/4DGSOnUnity/4DGSTest/Captures_Phase43/probe")
```

探针真实流程：等待 1.2 s → 截 Idle → `EventSystem.RaycastAll` 检查卡片命中 →
对命中对象执行 `ExecuteEvents.pointerClickHandler` → 在 0.15/0.32/0.48/0.70/0.95/1.20/
1.40/1.62/1.85 s 截帧并记录状态 → 等待 `Revealed` → 重置 → 调旧 `Emit()` 回归 →
通过 uGUI 射线点击 REPLAY 按钮 → 等第二次 `Revealed` → 写报告。

**结果：`pass = true`，12/12 checks**（`Captures_Phase43/probe/report.json`）：

| check | 结果 | 说明 |
|---|---|---|
| `raycast_hit_card` | PASS | 目标 `P43_MemoryCard`，`GraphicRaycaster`，dist=1.55 |
| `near_far_interactors_present` | PASS | 2 个 Near-Far Interactor，均 `enableUIInteraction=true` |
| `particles_spawned` | PASS | `LastCardSpawnSucceeded=true`，`LastCardSpawnCount=20000` |
| `particle_count_full` | PASS | 20 000 / 20 000 |
| `final_phase_revealed` | PASS | `Revealed` |
| `actor_visible_and_playing` | PASS | `opacity > 0.99`，`playing=true` |
| `card_hidden_after_transition` | PASS | 卡片 GameObject 已隐藏 |
| `particles_cleared_at_end` | PASS | `ActiveParticleCount=0` |
| `reset_ok` | PASS | 回 Idle，actor 隐藏且暂停，卡片可见可点，粒子 0 |
| `legacy_emit_path_ok` | PASS | 旧 `Emit()` 进入 `Liberate` 后仍生成粒子（`ActiveParticleCount>0`） |
| `replay_started` | PASS | 通过 REPLAY 按钮的指针点击重新进入过渡 |
| `replay_spawned_particles` | PASS | 第二次同样生成粒子 |

实测关键数值：

```
GPU                  Direct3D12 / NVIDIA GeForce RTX 5080
Screen               815 x 483 (Game View 截图分辨率，非 16:9)
particleCount        20 000
snapshotAlive        49 357 (t=0.5)
cardSpawnCount       20 000
card samples         20 000
totalDuration        2.05 s (dissolve 0.50 + reveal start 1.35 + reveal 0.70)
reveal start log     particles=20000, snapshotAlive=49357, spawned=20000
revealed log         elapsed=2.05s particlesSpawned=20000 actorPlaying=True
console errors       0
```

截图（`Captures_Phase43/probe/`）：

`01_idle` → `02/03/04 CardDissolving` → `05/06/07 Converging` → `08/09/10 Revealing` →
`11_revealed_settled` → `12_after_reset` → `13_after_replay_revealed`。
概览图：`Captures_Phase43/storyboard.png`。

从截图可以看到（人眼审阅）：

- Idle：竖版视频卡（内容即源视频）、蓝色描边/标题/操作提示、底部 READY 与 REPLAY/RESET 条；
- 0.15–0.32 s：卡片按噪声形状被"啃掉"，边缘泛蓝白高亮；
- 0.48 s：卡片轮廓由 20 000 个带原帧颜色的粒子接替，粒子云向右上方向拉起；
- 0.70–1.20 s：卡片粒子云整体迁向右侧，并逐渐收束为角色轮廓（本阶段云团偏方，是"地基"观感，
  见 §8 的后续美化项）；
- 1.40–1.85 s：粒子轮廓与半透明 4DGS 重合，粒子淡出、原 4DGS 逐渐实心；
- 2.05 s 后：原 4DGS 角色（与视频同一人、同一身衣服、同一举臂姿态）以实体高斯形式显示并开始播放。

---

## 6. 未验证 / 已知限制（必须随交付说明）

1. **没有头显，没有真实的 XR 扳机/手势按压验证**。
   - 已核对：场景里 2 个 `Near-Far Interactor` 的 `m_EnableUIInteraction=true`，
     `m_UIPressInput` 的绑定是 `XRI Left/Right Interaction/UI Press`；
     `EventSystem` 只有 `XRUIInputModule`；卡片与按钮都在 layer 14、带 `GraphicRaycaster`、
     卡片根 Image 是 `raycastTarget`；探针通过 `GraphicRaycaster` 命中卡片并执行点击。
   - 未验证：PICO 4 手柄经 SteamVR/OpenXR 的实际 trigger/pinch 映射、NearFar
     近场 poke 对手指准星的体验、头部运动后的 ray 稳定性。
   - 阶段 4.2 已记录 PICO 控制器需要 SteamVR 绑定（OpenXR 无 PICO profile），这里沿用。
2. **独立 Player 运行未验证**：`Build/ITHACA_MemoryCardLab` 构建成功；但通过本会话 shell 的
   `Start-Process` 启动来 smoke test 时没有观察到 Player 进程/日志输出（工具调用本身挂起，
   已终止后台任务）。**不要把它当成"已实机跑通"**；请手动双击 exe 或在 HMD 环境测试。
3. **探针分辨率 815×483，不是 16:9**：UI 文字偏小；最终画质/舒适度应在头显或 1920×1080
   （或更高）下判定。
4. **粒子渲染未排序**：`OriginalColor` 使用预乘 alpha，交叠处依赖绘制顺序；本场景粒子在黑色
   背景下还行，精细效果需要排序或换 Emissive/加色方案。
5. **遮挡未在本场景验证**：新场景没有房间/家具，只有地面；粒子与真实静态 3DGS 的遮挡
   （Phase 4.2 的 PCVRLab 环境）留给整合阶段。
6. **卡片消散与粒子发射不是逐像素绑定**：点击时一次性生成 20 000 个粒子（其中一部分在
   `flightDelay` 内停在卡片原位），卡片着色器独立按噪声消散；观感上衔接成立，但不是
   "每个被裁掉的像素恰好变成一个粒子"。这是后续美化最值得升级的点之一。
7. **4DGS 目标只在固定 `captureTime=0.5` 采样**：此时活跃高斯 49 357 个，够取 20 000 个；
   若把 `captureTime` 改到活跃数更少的时间，`LastCardSpawnCount` 可能小于 20 000（序列
   仍会继续揭示，不会失败，只是粒子少）。`revealStartTime` 与 bridge 的
   `flightDelay + flightDuration` 也在 builder/sequence 两处分别配置，改动时需同步。
8. **D3D11 不可用**：4DGS/3DGS 的 compute 依赖 D3D12（DXC/wave ops）。项目现在优先 D3D12；
   不要为了兼容性把 D3D11 放回第一顺位。
9. **未集成进 `ITHACA_PCVRLab.unity`**：为不扰动 Phase 4.2.1 已交付的导航/碰撞/面板，
   本轮做成独立的干净实验室场景。整合方法见 §8。
10. **ParticleBridge 的旧 `Replay`/手动步进 API 语义**：`Clear()` 现在会取消挂起的 emit；
    已验证旧 `Emit()` 仍工作，但未在 `SplatFX_ParticleBridgeLab` 里逐按键复测四个 Preset。
11. **`com.coplaydev.unity-mcp` 仍留在 manifest**（会话前用户改动），本轮没有卸载或修改它。

---

## 7. 如何复现 / 操作

### 7.1 在 Editor 里手动测试

1. 打开 `Assets/SplatFX/Phase43/Scenes/ITHACA_MemoryCardLab.unity`。
2. 确认 Editor 以 D3D12 运行（标题栏 `<DX12>` 或 `unity status` 后查
   `SystemInfo.graphicsDeviceType`）；不是的话用 `-force-d3d12` 重启。
3. 进入 Play Mode；Game View 建议切到 16:9 或更大窗口。
4. 桌面鼠标：直接点击左侧视频卡片（Game View 有焦点时 XRUIInputModule 会处理鼠标点击）；
   或按 `Enter`/`Space`/`C` 触发；`R` 重置。
5. 控制条：`REPLAY` / `RESET`。
6. 重建场景（菜单）：`SplatFX/Phase 4.3/1. Build Memory Card Lab`；
   仅校验：`SplatFX/Phase 4.3/5. Validate scene (edit time)`；
   仅注册 Build Settings：`SplatFX/Phase 4.3/3. Add scene to build settings`；
   构建：`SplatFX/Phase 4.3/4. Build Windows x64 (Development)` →
   `Build/ITHACA_MemoryCardLab/`。

### 7.2 自动 Play Mode 探针

进入 Play Mode 后（等 8–10 s 域重载结束）：

```powershell
unity command script eval 'SplatFX.SplatFXMemoryCardProbe.Begin("D:/VR_UnityProject/4DGSOnUnity/4DGSTest/Captures_Phase43/probe"); return "probe started";' --result-only --json
```

约 8–10 s 后读取 `Captures_Phase43/probe/report.json`。
探针只在 Play Mode 临时创建 `P43_CardProbe` 对象，不写入场景。

### 7.3 下次接手的环境检查命令（CLI 层，避免包装工具的 null data）

```powershell
unity status --json
unity command script recompile --json
unity command script eval 'return "gpu=" + UnityEngine.SystemInfo.graphicsDeviceType + " play=" + UnityEditor.EditorApplication.isPlaying + " compiling=" + UnityEditor.EditorApplication.isCompiling;' --result-only --json
unity command editor.playmode start --json   # 然后等 8-10 s
unity command editor.playmode stop --json
unity command console status --json
```

> 当前 Editor 进程：PID 557860（Unity 6000.6.8f1，D3D12）；会话结束时打开的是
> `ITHACA_MemoryCardLab.unity`，未进入 Play Mode、场景无未保存改动。

---

## 8. 给"优雅特效/整合"的下一步（明确交接）

### 8.1 观感美化（高优先级，留给更高级模型）

- **卡片消散**：把当前 26×46 网格 value-noise 换成更细腻的域扭曲 FBM/颗粒化噪声，
  增加径向/扫描进度、色散边缘、Bloom（URP Volume）；让边框/文字比画面晚 100–150 ms 消失。
- **发射节奏**：当前点击即生成全部粒子；可以按噪声阈值把"被裁掉的像素"与"生成粒子"绑定
  （同一 noise field，按吐出进度分批 `CSSpawnFromCard` 或 GPU 端 delay），消掉"整体直接变成
  一片粒子方阵"的过渡感。`SplatFXVideoCard.BuildParticleSamples` 已保留每粒子世界坐标与颜色，
  可以直接加 `dissolveOrder`/`seed` 字段。
- **飞行轨迹**：目前是单段二次 Bezier + 小回环。可加：向心涡旋、噪声流场、磁吸加速、
  到达目标点后短暂停留/闪烁再被 4DGS 接管；按 `captureTime` 的不同身体部位（头/手/躯干）做
  分层到达，观感会更"汇聚成人"。
- **粒子外观**：`SplatFXParticleDraw.shader` 目前是硬边高斯点；可加彩色拖尾、大小随速度变化、
  近处柔化、按 alpha 权重采样（目前均匀网格采样）、颜色从视频色向冷白光过渡等。
- **音频/触觉**：视频带 AAC 音轨本轮静音；可在卡片点击时加一声短音/触觉脉冲，BGM 渐入。
  XRI NearFarInteractor 可挂 `HapticImpulsePlayer` 在点击时给一次轻触觉。
- **构图**：目前 4DGS 角色约占画面高度的 1/2、位于右侧；卡片与角色之间的空域可用于光弧/星尘。
  文字字体目前是 LegacyRuntime（Arial 风格），HMD 中偏小，可换 TMPro/更大字号或图标。

### 8.2 整合进 `ITHACA_PCVRLab.unity`

`ITHACA_PCVRLab` 已有 4DGS 角色（`DynamicMemoryRoot`）、XR Rig、UI overlay 相机与 25 键面板，
但该角色朝向 +Z（从出生点看是背面），且房间家具/碰撞/面板/多时间驱动（`Gaussian4DPlayer`、
`AB16EndpointPlayer`、`SplatTemporalActor`、`SplatFXTemporalEcho`）都在场。建议整合路径：

1. 复用本场景的 `P43_MemoryCardStage` 对象结构，但把 `SplatFXMemoryCardSequence.actor`
   指向 PCVRLab 的 `DynamicMemoryRoot` 的 `SplatTemporalActor`；在触发期间禁用
   `Gaussian4DPlayer` / `AB16EndpointPlayer`（或将其 playing 置 false），避免抢时间轴。
2. 选择观察点：PCVRLab 出生点在 (3.09, -0.039, 0.34)、面向 -X；4DGS 在 (3.417, -0.19, 3.389)，
   正面朝 +Z。若不想把角色转 180°，可把卡片放在角色正面一侧（z≈4.5）并把 XR Rig 传送到
   已验证的北侧口袋 (3.06, 5.58) 面向 -Z；或新建第二个 4DGS 渲染器副本（复制
   `Gaussian4DSplatRenderer` 与 `SplatTemporalActor`）旋转 180° 专供卡片舞台。
3. 把 `SplatFXParticleBridge` 的 Overlay 相机修复一并带入（本轮已改在共享桥代码里）。
4. 注意 PCVRLab 里的 `SplatFXHook.afterViewData4D` 同时被 `P42_FineDust`（disabled）与
   `SplatFXController` 等使用；不要让多个桥对同一 renderer 同时 `_emitPending`。

### 8.3 真实交互验证（HMD）

1. 确认 PICO 4 手柄在 SteamVR 输入绑定里映射了 Trigger/UI Press（Phase 4.2 的已知限制）。
2. 验证 Near-Far 的 far ray 能命中卡片；靠近后 poke 是否也命中；按钮 `REPLAY`/`RESET`
   是否同样可点。
3. 验证站立时无需移动即可同时看到卡片与 4DGS；测试 6DoF 头部偏移时卡片消散与粒子轨迹
   是否仍稳定（当前粒子与卡片均为世界空间，不跟随头部）。

---

## 9. 关键文件索引

| 用途 | 路径 |
|---|---|
| 主场景 | `Assets/SplatFX/Phase43/Scenes/ITHACA_MemoryCardLab.unity` |
| 构建器 | `Assets/SplatFX/Editor/IthacaMemoryCardLabBuilder.cs` |
| 状态机 | `Assets/SplatFX/Runtime/SplatFXMemoryCardSequence.cs` |
| 视频卡 | `Assets/SplatFX/Runtime/SplatFXVideoCard.cs` |
| 控制条 | `Assets/SplatFX/Runtime/SplatFXStageControls.cs` |
| 探针 | `Assets/SplatFX/Runtime/SplatFXMemoryCardProbe.cs` |
| 消散 shader | `Assets/SplatFX/Shaders/SplatFXCardDissolve.shader` |
| 粒子桥（改） | `Assets/SplatFX/Runtime/SplatFXParticleBridge.cs` |
| 粒子 compute（改） | `Assets/SplatFX/Resources/SplatFXParticleSim.compute` |
| 证据 | `Captures_Phase43/storyboard.png`、`Captures_Phase43/probe/`、`Captures_Phase43/validation.txt` |
| 构建 | `Build/ITHACA_MemoryCardLab/ITHACA_MemoryCardLab.exe` |
| 源视频 | `Assets/Video/4dgs_test_qyh.mp4`（未修改） |
| 4DGS 资产 | `Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs.asset`（未修改） |

---

## 10. 改动清单（git status 视角，未提交）

已修改（除用户既有改动外）：

```
Assets/SplatFX/Resources/SplatFXParticleSim.compute
Assets/SplatFX/Runtime/SplatFXParticleBridge.cs
ProjectSettings/EditorBuildSettings.asset
ProjectSettings/ProjectSettings.asset
```

用户既有改动（本轮未主动修改）：

```
Packages/manifest.json          (+ com.coplaydev.unity-mcp)
Packages/packages-lock.json
Assets/Video/                   (4dgs_test_qyh.mp4 + .meta)
Assets/Video.meta
```

新增：

```
Assets/SplatFX/Editor/IthacaMemoryCardLabBuilder.cs (+ .meta)
Assets/SplatFX/Phase43/**       (scene/assets/materials/poster/rt)
Assets/SplatFX/Runtime/SplatFXVideoCard.cs (+ .meta)
Assets/SplatFX/Runtime/SplatFXMemoryCardSequence.cs (+ .meta)
Assets/SplatFX/Runtime/SplatFXStageControls.cs (+ .meta)
Assets/SplatFX/Runtime/SplatFXMemoryCardProbe.cs (+ .meta)
Assets/SplatFX/Shaders/SplatFXCardDissolve.shader (+ .meta)
Captures_Phase43/**
HANDOFF_PHASE43.md
```

> `AB16_Phase43_Work/` 仅剩 Editor 正在占用的 `unity_launch.log`（被 .gitignore 忽略，
> 会话结束/重启 Editor 后可删）。
