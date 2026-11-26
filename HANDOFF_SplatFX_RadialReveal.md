# HANDOFF — SplatFX Radial Reveal（4DGS 非破坏性径向揭示）

> 交接时间：2026-11-26
> 目的：让新一轮会话在不重读旧上下文的情况下，直接接手验证/继续开发。
> 本文件只记录**本次会话中实际执行并测量过**的内容；未验证的推断会明确标注。

---

## 1. 结论速览

| 项目 | 状态 |
|---|---|
| Gate 0（Scene/Game 遮挡一致性） | **通过** |
| Radial Reveal 效果 | **已实现并验证** |
| 包内 shader 是否被覆盖 | **否**（全部 shader 文件 mtime 早于本次会话） |
| 关闭效果后是否逐字节还原 | **是**（maxAbsDiff = 0） |
| 效果是否越界/边缘发亮 | **否**（轮廓外差异像素 = 0，轮廓外增亮 = 0） |
| 完全揭示所需 progress | **≈ 0.72**（不是 0.65） |
| 已知问题 | progress ∈ [0.72, 1.0] 为无效区间（死区） |

---

## 2. 环境与场景

- 工程路径：`D:\VR_UnityProject\4DGSOnUnity\4DGSTest`
- 场景：`AB16_Dorm_Integration`（`Assets/AB16_Phase63/Scenes/AB16_Dorm_Integration.unity`，**已保存**，`isDirty=False`）
- 渲染管线：URP，Quality = Ultra，Graphics API = Direct3D12
- 相机：`MainCamera`，Game 相机，捕获分辨率 **812×389**
- 相机位置：`(1.5758, 1.4107, 0.6098)`，欧拉角 `(6.379, 35.870, 0)`
- 静态房间：`StaticRoomRoot`，asset `atlas_dorm`，**2,000,000** splats
- 动态角色：`DynamicMemoryRoot`，**978,130** splats，`temporalFormat = FreeTimeGS`
- 角色 transform 位置：`(3.417, -0.190, 3.389)`
- **重要**：该捕获环境把时间钉在 `temporalTime = 0.000000`，角色是**静止**的。所有"动态"结论仅对静态姿态成立。

---

## 3. 改动清单（逐文件）

### 3.1 新增 —— 包内扩展点（仅 1 个新文件）

**`Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/SplatFXHook.cs`**（48 行，新增）

纯静态委托，默认 `null`，无订阅者时零行为：

```csharp
public static class SplatFXHook
{
    public delegate void AfterViewDataHandler(
        CommandBuffer cmd,
        Gaussian4DSplatRenderer renderer,
        GraphicsBuffer viewData,
        GraphicsBuffer posDisplaced,
        int splatCount);

    public static AfterViewDataHandler afterViewData4D;   // 默认 null
}
```

### 3.2 修改 —— 包内渲染器（2 处，均为加法）

**`Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs`**

1. **第 230–232 行**：在 `CalcViewData` 之后、`DrawProcedural` 之前插入钩子调用：

```csharp
// SplatFX : modulation de visibilite par gaussienne, entre le calcul de vue
// (position a l'instant courant + alpha) et le dessin. Aucun cout si non utilise.
SplatFXHook.afterViewData4D?.Invoke(cmb, gs, gs.FXViewDataBuffer, gs.FXPosDisplacedBuffer, gs.splatCount);
```

2. **第 415–418 行**：新增两个 `internal` 只读属性，把已有的私有 buffer 暴露给钩子：

```csharp
internal GraphicsBuffer FXViewDataBuffer => m_GpuView;
internal GraphicsBuffer FXPosDisplacedBuffer => m_GpuPosDisplaced;
```

> 说明：`m_GpuView` / `m_GpuPosDisplaced` 是包内**原本就存在**的 buffer，此处只是提供访问器，没有新建或改变任何渲染资源。

### 3.3 新增 —— 效果侧（Assets，不污染包）

**`Assets/SplatFX/Runtime/SplatFXController.cs`**（201 行）

- `[ExecuteAlways]`，`[DisallowMultipleComponent]`，菜单 `SplatFX/SplatFX Controller`
- `OnEnable` 订阅 `SplatFXHook.afterViewData4D`；`OnDisable` 退订
- 只处理 `renderer == target` 的对象，其余 splat 对象保持原样
- 每帧构造一个 `CommandBuffer` 内的 compute dispatch，不改渲染顺序

**`Assets/SplatFX/Resources/SplatFXRadialReveal.compute`**（93 行）

- kernel `CSRadialReveal`，`[numthreads(64,1,1)]`
- 逐高斯点：把 `_SplatPosDisplaced[idx]` 经 `_MatrixObjectToWorld` 变换到世界空间，算到球心距离，得到 mask，写回 alpha
- alpha 在 `color.y` 的低 16 位（FP16）；`color.x = (r<<16)|g`，`color.y = (b<<16)|a`
- 已在上游被剔除的点（`v.pos.w <= 0`）直接跳过
- mask ≤ 0.0005 时把 `v.pos.w = 0`，让 vertex shader 丢弃该点、不写深度

### 3.4 未改动

- **包内所有 `.shader` / `.hlsl` / `.compute` 文件均未修改**。实测 mtime 为 2026/11/18–11/24，早于本次会话（11/26）。
- 原 splat asset、场景中的房间/角色资产未改动。

---

## 4. 工作原理（GPU 注入点）

```
CalcViewData (CSCalcViewData)
   ↓ 写入 _SplatViewData（位置/轴/颜色/alpha）与 _SplatPosDisplaced
SplatFXHook.afterViewData4D  ← 注入点（本效果在此 dispatch）
   ↓
DrawProcedural（顶点着色器读 _SplatViewData）
```

- 注入点在**同一条 CommandBuffer 内**，因此顺序有保证，不改变渲染流程。
- 效果只改 alpha 与 `pos.w`，不增删 draw call，不碰排序。
- 关闭时（`enable=false` 或组件移除）钩子退订，包内代码路径恢复为 `?.Invoke` 空判断。

### 几何约定

- 球心：`target.transform.TransformPoint((boundsMin + boundsMax) * 0.5f)`（世界空间）
- `fullRadius = |TransformVector(boundsMax - boundsMin)| * 0.5 * boundsMargin`
- 实测：`center = (3.35, 0.81, 3.17)`，`fullRadius = 1.5493`（半对角线 1.347 × margin 1.15）
- 渐变带在**半径之外**：`[radius, radius + softness]`。因此 `progress = 1` 时整个身体都在半径内，**身体边缘不会被淡化**。

### 两种模式

| 模式 | 行为 |
|---|---|
| `RevealInside`（默认） | 球内可见，球外擦除 |
| `HideInside` | 球内擦除，球外可见 |

---

## 5. 参数（当前场景实测值）

| 字段 | 当前值 | 说明 |
|---|---|---|
| `enable` | `true` | 关闭即完全还原 |
| `progress` | `1.0` | 0=关闭，1=全开 |
| `mode` | `RevealInside` | — |
| `origin` | `null` | 空则用 asset 包围盒中心 |
| `autoRadius` | `true` | 由包围盒推导 |
| `radius` | `1.0` | 仅 `autoRadius=false` 时生效 |
| `boundsMargin` | `1.15` | 自动半径的余量 |
| `softness` | `0.2` | 渐变带宽度（米） |
| `strength` | `1.0` | 效果强度混合 |

---

## 6. 实验结论（实测数据）

### 6.1 Gate 0 — Scene/Game 遮挡一致性：通过

工具：`AB16Phase72.Tools.AB_Begin / AB_End`（RT 路径 vs Game View 后备缓冲，逐像素比较），HUD 已关闭。

| 指标 | 结果 |
|---|---|
| `maxAbsDiff` | **3 / 765** |
| `differingPixels_gt8` | **0** |
| `differingPixels_gt2` | 1（单像素，坐标 `[333,286]`） |
| 垂直镜像假设 | **排除**（若镜像则有 308,671 像素差异） |

> 结论：Game View 与 RT 路径实质一致，此前的 Scene/Game 遮挡异常已消失。

### 6.2 遮挡质量（CompositionAudit，812×389）

| 指标 | 结果 |
|---|---|
| 轮廓像素 | 6,778 |
| 被遮挡（hidden） | 898（13.25%） |
| 可见（visible） | 5,123（75.58%） |
| 混合（blended） | 757（11.17%） |
| 可见连通块 | 2 |
| 小岛（≤8px） | 1 个，面积 1 px |
| 最大连通块 | 5,122 px |

> 结论：无斑驳碎片，遮挡干净。被遮挡部分主要是前景麻袋挡住的下半身。

### 6.3 逐 progress 揭示曲线（对比 `gate0_nohud_rt.png` 基线，812×389）

| progress | 差异像素 >8 | 状态 |
|---|---|---|
| 0.00 | 6,390 | 角色完全隐藏 |
| 0.25 | 3,383 | 腿+下半身可见，上半身溶解 |
| 0.50 | 827 | 仅头部/手臂区域仍半透明 |
| 0.70 | 7 | 仅头顶残余 |
| **0.72** | **0** | **完全覆盖** |
| 0.75 | 0 | 与基线一致 |
| 1.00 | 0 | 与基线一致 |

补充：`p=0.72` 时 `maxAbsDiff=3`、`pixels_gt8=0`（仅有 1 个像素差异 >2，位于房间区域 `[503,251]`，非角色）。

### 6.4 边缘质量

- **越界检查**：`p = 0.25 / 0.50 / 0.70` 时，角色轮廓包围盒外的差异像素 = **0**。
- **增亮检查**：同一组数据中，轮廓外 `maxBrighten = 0`。
- 轮廓内出现的"变亮"像素，均为"角色被擦除后露出更亮的背景（窗户/墙面）"，属正确合成，不是发光伪影。
- 放大 4× 目视：`p=0.25` 处为柔和颗粒状溶解，无硬边、无亮边。

### 6.5 Play 模式一致性

| 指标 | 结果 |
|---|---|
| `p=1.0` vs 基线 | `maxAbsDiff = 1`，`pixels_gt8 = 0` |
| `p=0.5` | 827 像素差异，bbox 与离线一致 |

### 6.6 关闭还原

`enable=false` 时捕获 vs 基线：`maxAbsDiff = 0`，`meanAbsDiffPerPixel = 0.0000`，**逐字节一致**。

---

## 7. 已知问题与坑

### 7.1 死区（待决策）

`progress ∈ [0.72, 1.0]` 完全无视觉变化。
原因：`fullRadius` 来自包围盒**半对角线**（1.347）× 1.15 = 1.549，而身体离球心最远的真实 splat 约 1.1 m，包围盒角落是空的。
可选修法（未实施）：
- 用实测最大距离/分位数代替半对角线；
- 或在控制器里加 `coverageProgress`，把 `progress` 重映射到 `[0, 0.72]`。

### 7.2 捕获环境时间冻结

`temporalTime = 0.000000`，角色静止。**未验证**动画运行时肢体是否会超出静态包围盒——若超出，`p=1` 时肢体可能被误擦除。

### 7.3 坐标陷阱

`AB16Phase72.Tools.ComparePng` 返回的 `bbox_gt2` 是 **Unity 纹理坐标（自下而上）**，`y=0` 是图像**底行**。
例：`bbox y 240–290` 实际对应屏幕 `y ≈ 98–148`（头顶/手臂），不是腿。不要按屏幕坐标解读。

### 7.4 沙箱写权限

`AB16_Phase72_Work/captures/` 目录对 agent shell **拒绝写入**（`Access denied`），但 Unity 的 `CaptureState` 可以正常写入。
需要做图像裁剪/分析时，输出到 `%TEMP%` 再读，或直接让 Unity 侧出图。

### 7.5 包内改动非零

严格说"非破坏性"是**行为层面**成立（关闭后逐字节还原），但**源码层面**包内有 2 个 C# 文件被改动（1 新增 + 1 修改）。
若要求"包内零改动"，需要换方案（例如纯 `GaussianCutout` 路径），当前实现不满足。

---

## 8. 复现/验证命令

在 Unity 已连接的前提下，用 `unity_eval` 执行：

```csharp
// 1) 关闭 HUD（非破坏性，仅运行时字段）
AB16Phase72.Tools.SetHud(false);

// 2) Gate 0：RT vs Game View
AB16Phase72.Tools.AB_Begin("gate0_check", 812, 389);
// —— 等待一帧后 ——
AB16Phase72.Tools.AB_End("gate0_check");

// 3) 遮挡质量
AB16Phase72.Tools.CompositionAudit("occl_check", 812, 389);

// 4) 逐 progress 采样
var c = GameObject.Find("DynamicMemoryRoot").GetComponent<SplatFX.SplatFXController>();
c.enable = true;
foreach (var p in new[]{0f,0.25f,0.5f,0.72f,1f}) {
    c.progress = p;
    AB16Phase72.Tools.CaptureState("probe_" + (int)(p*100), 812, 389, false);
}

// 5) 关闭还原
c.enable = false;
AB16Phase72.Tools.CaptureState("probe_off", 812, 389, false);
AB16Phase72.Tools.ComparePng("AB16_Phase72_Work/captures/probe_off.png",
                             "AB16_Phase72_Work/captures/gate0_nohud_rt.png", "off_vs_base");
```

产物目录：`AB16_Phase72_Work/captures/`（PNG），`AB16_Phase72_Work/logs/`（JSON verdict）。

---

## 9. 下一步建议

1. **决定死区处理**：重映射 `progress`，或保持现状（接受 `p>0.72` 无效）。
2. **补动画验证**：在时间不冻结的场景里，用真实动画跑一遍 `p=0.5 / 1.0`，确认包围盒是否够用。
3. **若要求包内零改动**：评估 `GaussianCutout` 能否提供软边（当前实现的钩子方案需回退）。
4. **性能**：本次未测 GPU 耗时；若需要，用 `AB16Phase72.Tools` 的帧计时或 `Profiler` 对比开关效果。

---

## 10. 关键文件索引

| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Runtime/SplatFXController.cs` | 控制器（订阅钩子、构造 dispatch、几何推导） |
| `Assets/SplatFX/Resources/SplatFXRadialReveal.compute` | 逐高斯 alpha 调制 kernel |
| `Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/SplatFXHook.cs` | 包内静态扩展点（新增，默认 null） |
| `Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs` | 钩子调用点（L230–232）+ buffer 访问器（L415–418） |
| `Assets/AB16_Phase72/Editor/AB16Phase72Tools.cs` | 测量工具：`SetHud` / `AB_Begin` / `AB_End` / `CaptureState` / `ComparePng` / `CompositionAudit` / `OcclusionVerdict` / `SpeckleMetric` |
