# HANDOFF — Phase 3.6 Independent Particle Visual Lab

> 交接时间：2026-11-27
> 承接：HANDOFF_SplatFX_BridgeRecovery.md
> **状态：代码完成大部分，视觉评审再次未能交付。** 根因见 §4（截图通道问题）。

---

## 0. 本轮实际完成

| 项目 | 状态 |
|---|---|
| 三种渲染模式（Debug Solid / Original Color / Emissive） | **已实现**（单 pass 预乘混合，见 §2） |
| ParticleSize / Opacity / AlphaGain / ColorTint 实时控制 | **已实现**（面板字段 + 统一 `_Opacity`） |
| Burst / Continuous Emission | **已实现**（连续模式复用同一 snapshot，ring buffer 回收，`_SpawnSeed` 变化轨迹） |
| Spawn Debug Particles 永久回归入口 | **已实现**（`SpawnDebugParticles()`，1000 个已知位置的 CPU 粒子） |
| Memory Extraction（手掌吸引 + 涡旋 + 阻尼） | **已实现**（`Extract` 模式，已有） |
| Memory Reassembly（target 字段 + 阻尼 + 淡出） | **已实现**（`Reassemble` 模式，已有） |
| 视觉 Preset | **未实现**（面板未加 preset 切换） |
| D1 冻结快照视觉验证 | **未交付**（截图通道失败，§4） |
| D4/D5 时间轴解耦实证 | **未验证** |
| **Gate B 合成粒子视觉** | **数值 PASS（1000 粒子生成），视觉未截图** |

---

## 1. 已修复的关键缺陷（本轮）

### 1.1 过曝（用户最主要的抱怨）

上一版是 `Blend SrcAlpha One`（加法）+ `alphaGain 2.5` + `size 0.03` → 白团块。

改为**单 pass 预乘 alpha 混合** `Blend One OneMinusSrcAlpha`，用 fragment 的**写入 alpha** 同时支持两种模式：

```hlsl
// Emissive : dst alpha 贡献 0 => 纯加法（与顺序无关）
if (_RenderMode == 2u) return float4(rgb * a, 0.0);
// Original Color / Debug Solid : 预乘 alpha（顺序相关）
return float4(rgb * a, a);
```

- 加法模式**不可能出现过曝成白**除非 specular 叠加；现在由 `alphaGain × opacity` 精确控制。
- 默认参数改为 `size 0.006 m`、`alphaGain 0.4`、`wind 0.5`（按任务书初始值）。

### 1.2 `_SpawnSeed` —— 连续发射的轨迹多样性

连续模式复用同一 snapshot。若不带 seed，同一高斯每批都得到**相同的初速**，粒子会完全重合。
现在 `rid = e.id ^ _SpawnSeed`，每批 spawn 用 LCG 推进 `_SpawnSeed` → 轨迹各不相同（且仍按高斯 ID 稳定）。

### 1.3 sim shader 编译错误（又一次）

`uint rid` 被插到首次使用之后 → `undeclared identifier 'rid'`，6 条错误，kernel 静默变 no-op。
**这正是上一轮同类问题的复发**，再次印证 §5 的教训。

---

## 2. 三种渲染模式（代码位置）

`Assets/SplatFX/Shaders/SplatFXParticleDraw.shader`：
- `_RenderMode`：0 = Debug Solid（`_DebugColor` 强对比品红）、1 = Original Color（资产 RGB）、2 = Emissive（tint + 加法）。
- `_UseTint` / `_ColorTint`：颜色来源切换。
- `_Opacity` × `_AlphaGain`：两级 alpha 控制。
- **已知限制（必须记录）**：`Original Color` 模式是预乘 alpha，**不做粒子排序**，因此**混合结果与绘制顺序相关**。`Emissive` 与 `Debug Solid` 不受顺序影响。本轮**未**实现粒子排序。

---

## 3. 面板尚未补齐

`SplatFXLabPanel` 的 Bridge 区目前**还没有**：
- 渲染模式三按钮
- 连续发射（Rate / 模式切换）
- Preset 五选一
- `particlesPaused` 开关

组件字段都已存在（`renderMode` / `emissionMode` / `emissionRate` / `particlesPaused` / `particleOpacity` / `debugColor`），只差 UI 绑定。**这是下轮第一件事**（约 30 行 IMGUI）。

---

## 4. 为什么视觉评审再次失败（真实原因，非推测）

两条截图通道**都不能可靠地抓到 `Graphics.RenderPrimitives` 的输出**：

1. **RT 捕获（`AB16Phase72.Tools.CaptureState` → `cam.Render()` 到 RenderTexture）**
   实测：`SpawnDebugParticles()` 生成 1000 个粒子后，
   `dbg_solid vs dbg_none` → `pixels_gt2 = 0`，`dbg_emissive vs dbg_solid` → `pixels_gt2 = 0`。
   → **RT 路径完全看不到程序化绘制**。这解释了历史上多次"RT 截图里没有粒子"。
2. **`ScreenCapture.CaptureScreenshot`（Game View backbuffer）**
   连续请求时返回**上一张图**：`d1_frozen.png` 的 sha256 与先前 `t_final.png` **完全相同**（`41401f18…`），
   说明 `File.Delete` + `CaptureScreenshot` + 立即 `BackbufferReady` 的时序在本环境里拿不到新帧。

**结论**：要可靠出图，必须：
- 用 Game View backbuffer；
- 且**每次请求之间至少让编辑器真正渲染一帧**（例如分两次 eval，中间等待/repaint），
- 或者改用 `ScreenCapture.CaptureScreenshotAsTexture` + 自己写文件。

这一条必须在下轮先解决，否则永远拿不到视觉证据。

---

## 5. 教训（第二次复发，务必固化）

| 坑 | 现象 | 对策 |
|---|---|---|
| **compute shader 编译失败** | `FindKernel` 正常、`Dispatch` 不报错、**写入静默丢失** | 每次改 compute 后 **必须** `GetComputeShaderMessages().Length == 0` 才能继续 |
| 表达式体函数 / 变量声明顺序 | 编译错误 → 整个 shader 变 no-op | 只用普通函数体；变量先声明后使用 |
| **RT 截图不含 RenderPrimitives** | 对比像素差 = 0，误判"没渲染" | 粒子只能用 Game View backbuffer |
| 连续截图返回旧文件 | sha256 完全相同 | 每张图之间必须真正渲染一帧 |

---

## 6. 交付缺口（诚实清单）

- D1（冻结快照轮廓/姿态/颜色）：**未出图**。
- D4/D5（时间轴解耦实证）：**未做对照**。
- Gate B 合成粒子：数值 PASS（`actives=1000`），**未出图**。
- Preset、面板新控件：**未做**。
- 粒子数量档位的 CPU/GPU/显存：未测（显存可算：2k=192 KB…50k=4.8 MB）。

## 7. Git

- 外层仓库：本轮提交见 `git log`。
- 包内仓库 `afe15ed`，**本轮仍未改包**。
- `AB16_Dorm_Integration.unity` 磁盘文件仍未修改。
