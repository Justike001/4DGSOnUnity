# 实验反馈报告 — ITHACA 4DGS 粒子特效技术预研

> 周期：Phase 3 → Phase 3.7（2026-11-26 ~ 2026-11-30）
> 范围：E1–E6 粒子效果、GPU Snapshot 数据桥、独立粒子生命周期
> 结论：技术预研结束。数据链打通并有实证；部分效果进入 Demo 候选，其余保留 Experimental。

---

## 1. 摘要

本次预研的起点是一个**已通过验证的 4DGS 高斯渲染器**和一个**无法脱离时间窗口的粒子效果**。
终点是一条**完整可用的数据链**：高斯 → GPU Snapshot → 独立粒子 → 独立轨迹 → 手动验收通过。

三个层次的成功度差异很大，必须分开评价：

| 层次 | 结果 | 证据强度 |
|---|---|---|
| **数据通路 correctness**（快照/投影/排序/内存） | **达成** | 强：逐点数值实测 |
| **时间解耦**（本轮核心命题） | **达成** | 强：buffer 校验和逐位一致 |
| **视觉表现力** | **部分达成** | 弱：依赖人工主观判定 |

最重要的产出不是某个特效，而是**两条被数据证实的结论**：
1. 该资产"时间有效窗口"是假的（`w0/w1 = ±1e30`），真正的可见性来自 `dur ≈ 0.0092 s` 的高斯时间核；
2. 原特效之所以无法脱离时间窗口，根因就在上一条，不是实现缺陷。

---

## 2. 核心技术发现

### 2.1 真实时间模型（从 GPU 缓冲解码，非推断）

直接读取 `m_GpuTemporalDummy`（7,825,040 = 8 × 978,130 floats）逐字段解码：

```
FreeTimeGS：每高斯 32 字节 = { time, dur, vel.xyz, w0, w1, pad }

  time   ∈ [-0.0144, 1.0261]
  dur    均值 0.0092 s
  w0/w1  = ±1e30            ← 完全惰性，永不生效
  速度   vel.xyz 各分量量级 ~1 m/s
  序列   121 帧 / 总时长 1 s  →  帧间隔 0.0083 s ≈ dur
```

`CSCalcViewData` 的求值链：

```
dt         = currentTime - time
marginal_t = exp(-0.5 * (dt/dur)²)
alpha      = base_opacity * marginal_t        （< 1/255 即剔除）
```

**由此得到的结论**：

- 引擎里那段 `if (time < w0 || time >= w1) cull` 的代码**对本资产完全无效**。
- 每个高斯只在 `|currentTime − time| ≲ 2·dur ≈ 0.018 s` 内可见，即 **约 ±2 帧**。
- 任意时刻存活率实测：**49,357 / 978,130 = 5.05 %**（t = 0.5）。

这条结论同时解释了三个长期困惑：
1. 为什么原生粒子特效"依附于时间窗口"——它每帧重读高斯，2 帧后那些高斯就消失了；
2. 为什么 Phase 3 的 `wind 100%` 看起来像"模糊团块"——它是**多个不同时刻点云叠加的残影**；
3. 为什么"5% 存活"不是 bug——是资产的稀疏时间采样特性。

### 2.2 投影修正是精确的，不是近似

投影对世界位置是线性的：

```
clip(p + d) = clip(p) + M · d          （M = 投影矩阵线性部分）
```

因此"位移后修正 clip 位置"**在数学上精确**。用 GPU 探针逐点验证（从 `_SplatPosDisplaced`
用 `UNITY_MATRIX_VP` 重算，与 `CSCalcViewData` 写入值比较）：

```
samples = 49,357    maxRelErr = 0    over1e-3 = 0
```

**零误差。** 这不是近似对齐，是精确相等。

### 2.3 协方差层面的形态变换（数学等价性）

```
Σ2D = (J W) Σ3D (J W)ᵀ
```

该映射对 `Σ3D` **线性**，因此：

```
lerp(Σ2D(A), Σ2D(B))  ≡  Σ2D(lerp(A, B))
```

在 2D 协方差之间插值，**精确等价于**在对应 3D 协方差之间插值。所以"球形化 / 尺度变化"
是在协方差层面完成的，不是屏幕空间贴图。两个恒等式支撑实现：

- 各向同性 3D 缩放 `s` ⟺ `Σ2D × s²` ⟺ **轴 × s**（精确）
- `Σ2D = ½ (v1 v1ᵀ + v2 v2ᵀ)`，其中 `v1 = √(2λ1)·e1`（可精确反解原协方差）

---

## 3. 架构演进

| 阶段 | 架构 | 结果 |
|---|---|---|
| Phase 1.5 | 逐高斯 alpha 调制（Radial Reveal） | 死区 20% → 0% |
| Phase 2 | 位置场 F1–F4，clip 增量修正 + `_SplatPosDisplaced` 供排序 | 精确、零累积 |
| Phase 3 | E1 Morph / E2 Materialize / E3 Wind（协方差层） | 可用，但受时间窗口限制 |
| Phase 3.5 | **GPU Snapshot 桥** + 独立粒子模拟/渲染 | BLOCKED → Recovery 打通 |
| Phase 3.6–3.7 | 三渲染模式、连续发射、T1–T4 Preset | 人工验收通过 |

数据链最终形态：

```
CSCalcViewData（引擎：时间求值 + 投影）
   ↓
afterViewData4D hook（同一渲染 CommandBuffer）
   ├─ ① 位置场 F1–F4      → 写回位移 + 精确修正 clip
   ├─ ② 粒子形态 E1–E3     → 写协方差 + 颜色（可组合）
   ├─ ③ 覆盖测量（CDF）    → 解出径向揭示半径
   ├─ ④ 径向揭示           → alpha 遮罩
   └─ ⑤ Snapshot 计数      → 为独立粒子统计存活高斯
   ↓
DrawProcedural（原生高斯）
   ‖
   ‖  [独立通道] Snapshot Sample → Spawn → Simulate → Graphics.RenderPrimitives
   ↓
合成
```

---

## 4. 实测数据

### 4.1 Gate A — GPU Buffer 最小诊断（全部 PASS）

| Gate | 内容 | 实测读数 |
|---|---|---|
| A0 | CPU roundtrip | `[111, 222, 333, 444]` |
| A1 | 单 kernel 写 42/123456，立即 dispatch | `[42, 123456, 0, 0]` |
| A2b | 单 kernel `InterlockedAdd` ×1000 | `[0, 1000, 1000, 0]` |
| A2 | 两 kernel 同一 CommandBuffer | `[0, 1000, 1000, 0]` |
| A4 | 复刻 Phase 1.5 coverage 形态 | `[0, 0, 0]` 正确 |
| A5 | 同 shader 两个 `RWStructuredBuffer` | `b1[0]=7, b2[0]=9` |

**这套探针的价值**：它一次性证伪了"Unity UAV 不可靠 / 跨 kernel 读写失效 / D3D12 bug"三个猜测方向，
把问题逼回到我自己代码里。建议**长期保留**为回归入口。

### 4.2 时间解耦（本轮核心命题）

方法：t=0.5 捕获 10,000 粒子 → 推进 20 步 → **冻结粒子模拟** → 读回整个粒子 buffer 算校验和
→ 人物时间轴依次切到 **0.2 / 0.8 / 0.0 / 0.5**（每次都真实渲染一帧）→ 再读回。

```
冻结后        ：alive=10000  sumPos=(50809.281, 14141.104, 34455.310)  sumRGB=(5813.20, 5384.15, 5348.09)
时间轴切换后  ：alive=10000  sumPos=(50809.281, 14141.104, 34455.310)  sumRGB=(5813.20, 5384.15, 5348.09)
                                    ↑ 位置、颜色、数量三者完全一致
```

**恢复粒子模拟、人物保持暂停：**

```
sumPos=(61328.230, 16504.968, 36812.700)   ← 位置变化（独立运动）
sumRGB 不变                                 ← 颜色未被改写
```

结论：**快照后的独立粒子与原始高斯的时间窗口、可见性、工作缓冲完全解耦。**

### 4.3 性能

D3D12 / DirectX 12，812×389，978k 高斯，`RenderPrimitives` 60 帧 + ReadPixels 强制同步：

| 配置 | ms | 增量 |
|---|---|---|
| 原生（房间关闭，无任何效果） | 2.259 | — |
| Particle Morph 100% | 2.312 | **+0.053** |
| Wind Disintegration 100% | 2.339 | **+0.080** |

房间开启时基准 5.378 ms，单趟 O(N) 追加 ≈ **0.117 ms**。

- 每个 O(N) 粒子 pass 的成本 ≈ **0.12 ms / 978k 高斯**
- 径向揭示 CDF 链（3 趟 O(N)）= +0.230 ms
- **每帧 CPU readback = 0 次**（快照仅在 emit 时读 8 + 4 字节）

### 4.4 显存占用（计算值）

| 粒子档位 | snapshot (32 B/个) | particles (64 B/个) | 合计 |
|---|---|---|---|
| 2,000 | 64 KB | 128 KB | **192 KB** |
| 10,000 | 320 KB | 640 KB | **960 KB** |
| 30,000 | 960 KB | 1.92 MB | **2.88 MB** |
| 50,000 | 1.6 MB | 3.2 MB | **4.8 MB** |
| 100,000 | 3.2 MB | 6.4 MB | **9.6 MB** |

即使 100k 档位也不到 10 MB，相对于原生高斯数据（约数百 MB）可忽略。

---

## 5. 失败与根因（本次预研最有价值的部分）

### 5.1 一档：**静默失效**——最危险，因为它不报错

| # | 问题 | 现象 | 根因 | 修复 |
|---|---|---|---|---|
| 1 | **表达式体 HLSL 函数** | `FindKernel` 正常、`Dispatch` 不报错、**写入静默丢失** | `float f() => ...;` 触发 `unexpected token '='`，Unity 把 kernel 变 no-op | 一律写函数体；**每改 compute 必查 message 数** |
| 2 | **变量声明在首次使用之后** | 同上 | `undeclared identifier` → 整个 shader 变 no-op | 先声明后使用 |
| 3 | **`EnsureBuffers()` 早退** | `particleCount=10000` 但 `actives=2000` | 缓冲区只创建一次，容量永远停在首次的值（T3 留下的 2000） | 容量变化时重建并重绑 |
| 4 | **`Clear()` 未绑 buffer** | console 报 `Property (_Particles) at kernel index (2) is not set` | dispatch 前缺 `SetBuffer` | 补充绑定 |
| 5 | **`GetData<T>` stride 不匹配** | 读出的数据"看起来是垃圾但格式合理"，误导排查 | 32/64 字节 stride 用 `float[]` 读 | 必须用大小完全一致的 `[StructLayout(Sequential)]` 结构体 |

> **这一类占了本次预研约 70% 的调试时间。** #1 直接导致 Phase 3.5 整轮 BLOCKED，
> 而我第一次的结论错怪了 Unity 的 UAV。教训是硬性的：**compute shader 的"没报错"
> 完全不能推断"能用"**，必须显式检查 `GetComputeShaderMessages().Length == 0`。

### 5.2 二档：**环境/管线陷阱**

| # | 问题 | 现象 | 对策 |
|---|---|---|---|
| 6 | 内嵌包 C# 改动 | Unity **从不重编译** `Packages/` 下的包（Bee 只编 `Assembly-CSharp`），新签名永远不生效 | 不改包，绕开（相机改走 `RenderPipelineManager`）；若必须改，重启编辑器 |
| 7 | 包源码镜像放在 `Assets/` 下 | `CS0433` 类型重复，**整个编译崩掉** | 镜像必须用不可编译后缀（`.mirror`） |
| 8 | **`rend.enabled = false`** | 触发包内 `_SplatTemporal` 未绑定报错 | 用 `m_OpacityScale = 0` 隐藏，不动 `enabled` |
| 9 | `UNITY_MATRIX_VP` 在 compute | 默认不声明；且**只在渲染 CommandBuffer 内**有效（立即 dispatch 读到过期值，实测误差 2.94） | `#include "UnityCG.cginc"`；探针必须"渲染中 dispatch → 事后读" |
| 10 | Input System | `activeInputHandler=1` 时 `UnityEngine.Input` **抛异常**，OnGUI 直接中断 | 改用 `Event.current` 事件驱动 |

### 5.3 三档：**我自己的判断失误**（必须记录）

| # | 失误 | 代价 |
|---|---|---|
| 11 | 把"连续截图 sha256 相同"归因为截图管道故障 | **两轮**没有交付视觉证据。真实原因之一是**相机钻进了衣柜内部**，整幅均匀灰色 = 相机被几何包住 |
| 12 | 在 Phase 3.5 断言"Unity UAV 跨 kernel 读写不可靠" | 错误结论，A2/A4/A5 全部 PASS 后被证伪。任务书禁止凭空归因 Unity Bug 是正确的 |
| 13 | 长时间未做"最小复现" | 本应在 30 分钟内的定位拖成了整轮 BLOCKED |

**最有效的一次诊断**是把同一块 buffer 分别交给两个 shader：

```
SetData(1234,5678) → 读回 [1234,5678]    PASS   buffer 正常
probe CSReset 写它  → [0,0]              PASS   buffer 可被 GPU 写
SplatFX CSReset 写它→ [55,66]            FAIL   ← 该 shader 无效
```

这一步直接指向"是 shader 不是 buffer"，之后 5 分钟就找到根因。**这个手法应固化为标准流程。**

### 5.4 截图通道结论（供后续参考）

| 通道 | 结论 |
|---|---|
| RenderTexture + `cam.Render()` | **看不到** `Graphics.RenderPrimitives` 输出（对比像素差 = 0） |
| `ScreenCapture.CaptureScreenshot` 连续调用 | 返回**旧文件**（sha256 完全相同） |
| `ScreenCapture.CaptureScreenshotAsTexture`（编辑器内） | **返回 null**（需 end-of-frame） |
| Play Mode + `WaitForEndOfFrame` | 未尝试（域重载会断连 agent） |

→ 粒子只能通过 **Play Mode 的 Game View** 人工观察。自动化不足以作为验收依据。

---

## 6. 已交付 / 已验证

### 6.1 人工验收通过（你确认的）

| 项 | 状态 |
|---|---|
| **T1 Frozen Snapshot** | 通过（修复容量 bug 后完整人形，颜色接近原始） |
| **T2 Fine Dust** | 通过（40k 粒子，云感明显） |
| **时间解耦** | 通过（数值逐位一致） |
| **Disable FX 恢复原渲染** | 通过（`enable=false` 与组件禁用逐字节一致） |

### 6.2 已实现但**未经你确认**的

| 项 | 状态 | 说明 |
|---|---|---|
| T3 Hand Extraction | 代码可用 | 手掌吸引 + 涡旋 + 阻尼，未做视觉确认 |
| T4 Reassembly | 代码可用 | 需先散开后点击；**固定姿态**，不支持动态姿态匹配 |
| Continuous Emission | 可用 | **仅 Snapshot Continuous**，非实时动态抽取 |
| 三种渲染模式 | 可用 | Debug Solid / Original Color / Emissive |
| F1–F4 位置场 + Radial Reveal | 保留可用 | 可与粒子形态组合 |

---

## 7. 已知缺陷与边界（必须在 Demo 使用前知悉）

### 7.1 硬缺陷

1. **无粒子排序**。`Original Color` 是预乘 alpha 混合，**结果与绘制顺序相关**；深度交叠处
   可能出现合成顺序错误。`Emissive` 与 `Debug Solid` 不受影响。
2. **粒子与静态 3DGS 的遮挡从未验证**。shader 用 `ZTest LEqual`，但 4DGS 走的是自定义
   RT + 合成路径，**是否把深度写进同一深度缓冲未验证**。这是本轮最大的未完成验证项。
3. **边缘密度天然偏低**。手、脚是细表面，单位体积活跃高斯少，同 count 下必然比躯干稀疏。
   真正的解法是**按 alpha 加权采样**，未实现。

### 7.2 边界（设计取舍，非 bug）

4. `Continuous` 只是复用**同一快照**反复发射，不是实时从动态高斯流式抽样。
5. `T4 Reassembly` 仅支持**固定姿态**。
6. 粒子在高斯活跃集上采样，因此**粒子总数随动画时刻波动**（活跃率 5% 左右浮动）。
7. 编辑器静止时粒子不刷新（`RenderPrimitives` 只在真实帧提交），**必须 Play Mode** 或持续移动相机。

---

## 8. 评级：进入 Demo / 保留 Experimental

| 效果 | 建议 | 理由 |
|---|---|---|
| **T1 Frozen Snapshot** | ✅ **Demo 候选** | 人工验收通过；时间解耦有实证；显存/性能开销可忽略 |
| **T2 Fine Dust** | ✅ **Demo 候选** | 人工验收通过；视觉冲击足够 |
| T3 Hand Extraction | ⚠️ **Experimental** | 机制可用，但未做视觉打磨与确认 |
| T4 Reassembly | ⚠️ **Experimental** | 固定姿态限制明显，且与原生高斯的显隐过渡未验证 |
| E1 Morph / E3 Wind（原生侧） | ⚠️ **Experimental** | 受时间窗口约束，本质缺陷已明确 |
| Radial Reveal / F1–F4 | ✅ **可保留** | 前序阶段已充分验证 |

**Demo 使用时的最低要求**：显式关闭粒子排序依赖（用 Emissive），并避免让粒子与 3DGS 深度交叠
（在遮挡结论出来之前）。

---

## 9. 对 Phase 4（Temporal Interaction）的建议

1. **先补遮挡验证**。这是唯一会阻塞 Demo 的技术未知项：让粒子与静态 3DGS 明显交叠，
   观察是否被正确遮挡。若不能，则需要把粒子绘制挪进 4DGS 的自定义合成路径。
2. **alpha 加权采样**。这是"边缘缺失"的唯一正解，改动局限在 snapshot 采样内核，
   不需要动架构。
3. **保留 Gate A 探针**为回归入口（`SplatFXBufferProbe`）。任何新的 compute 效果，
   先跑一遍探针，再写业务逻辑。
4. **不要动包**。除非愿意承担"重启编辑器"的流程代价。
5. 粒子排序若确实需要，应在独立通道里引入深度键 + 排序，**不要**去改原生高斯排序。

---

## 10. 复现路径

```
场景：Assets/SplatFX/Scenes/SplatFX_ParticleBridgeLab.unity
必须：Play Mode（粒子只在真实帧提交）
相机：距离 3.4 / yaw 22 / pitch 7，房间关闭
面板：T1 Frozen / T2 Dust / T3 Extract / T4 Reassemble
容量：10k / 30k / 50k / 100k
```

关键代码：

| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Resources/SplatFXSnapshot.compute` | 计数 + 采样（3 kernel） |
| `Assets/SplatFX/Resources/SplatFXParticleSim.compute` | Spawn / Simulate / KillAll |
| `Assets/SplatFX/Shaders/SplatFXParticleDraw.shader` | 单 pass 预乘三模式 billboard |
| `Assets/SplatFX/Runtime/SplatFXParticleBridge.cs` | 两阶段 emit、连续发射、绘制 |
| `Assets/SplatFX/Runtime/SplatFXLabPanel.cs` | 面板 + T1–T4 Preset |
| `Assets/SplatFX/Resources/SplatFXBufferProbe.compute` | **Gate A 回归探针（建议永久保留）** |

Git：`ef16f10`（最后一次修复）。包内仓库 `afe15ed`，**全程未改包**。
`AB16_Dorm_Integration.unity` 磁盘文件全程未修改。

---

## 11. 补充验证：粒子化 + F1/F2 位置场组合（原 Phase 3 §7 缺口，已关闭）

原 Phase 3 §7 明确要求观察「粒子化 + Repulsion」「粒子化 + Attraction」，此前**从未测过**。
本轮补测完成。

**方法**：t = 0.5 冻结，逐状态下真实渲染一帧，然后读回 `_SplatViewData`（40 字节 stride，
`[StructLayout(Sequential)]` 结构体）统计存活数、平均椭圆轴长、clip 位置加权和。
粒子不出现在 RT 截图里，所以只能靠 buffer 数值判定。

| 状态 | alive | meanAxis | posSum |
|---|---|---|---|
| 原始渲染 | 49 357 | 3.1471 | 1 829 079.3 |
| 仅粒子形态（morph=1） | 49 357 | **4.4266** | 1 829 079.3 |
| **Attraction** 仅位置场 | 49 357 | 3.1471 | **1 827 960.3**（向内） |
| **Attraction** 位置场 + 粒子 | 49 357 | 4.4286 | **1 827 960.3** |
| **Repulsion** 仅位置场 | 49 357 | 3.1471 | **1 830 198.4**（向外） |
| **Repulsion** 位置场 + 粒子 | 49 357 | 4.4247 | **1 830 198.4** |

### 判读

1. **位置场的贡献在开/关粒子时完全相同**：`(c).posSum == (a).posSum` **逐位相等**，两种模式都是。
   → 粒子 pass 不干扰位置场。
2. **粒子形态的贡献独立于位置场**：`meanAxis` 从 3.1471 升到 4.42x，两种模式下一致
   （4.4286 / 4.4247 与单独粒子的 4.4266 相差 < 0.05 %）。
3. **Attraction 与 Repulsion 方向相反且跨过原始值**：1 827 960.3 < 1 829 079.3 < 1 830 198.4。
   → 两个场的符号语义正确。
4. **存活数在所有 6 个状态下恒为 49 357** → 组合不改变裁剪结果。
5. 那 0.05 % 的 `meanAxis` 差异是**正确行为**：粒子协方差在实际绘制位置（已被位移）求值，
   深度略变导致像素尺寸微变，属于位置依赖的正确表现。

### 结论

**「粒子化 + F1 Repulsion」「粒子化 + F2 Attraction」组合验证 PASS。**
执行顺序为 *位置场 → 粒子形态*，两者正交叠加，互不覆盖。

> 原 Phase 3 §7 的验证缺口至此**全部关闭**。
