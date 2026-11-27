# HANDOFF — SplatFX Phase 3.5（Particle Liberation / GPU Bridge）

> 交接时间：2026-11-27
> 承接：HANDOFF_SplatFX_ParticleMorph.md（Phase 3）
> **状态：未完成。** 数据桥的架构与代码已就位，但独立粒子在自动化验证中数量解析为 0，**视觉上未能确认粒子出现**。本文如实记录阻塞点。

---

## 0. 结论速览

| 项目 | 状态 |
|---|---|
| Git checkpoint（§1） | **完成**（外层 `e5ce5f2` → 本轮提交见下） |
| 保留 ParticleLab / E1–E3 / F1–F4 / Reveal | **是**（ParticleLab 场景未动） |
| 不改 Dorm Integration | **是**（该场景磁盘文件仍未修改） |
| 新建 SplatFX_ParticleBridgeLab 场景 | **已建立**（含 Bridge 组件与面板入口） |
| **真实时间模型侦察** | **完成，且是关键发现**（§2） |
| VFX Graph 可行性 | **明确阻塞**：包未安装（§3） |
| GPU Snapshot 数据桥 | **代码完成，未跑通**（§4 阻塞点） |
| 独立粒子渲染 | **未确认可见**（§5） |
| E4 / E5 / E6 | **未验证** |
| 视觉质量 | **不做任何判定** |

---

## 1. 关键侦察：本资产真实的 4D 时间模型（**本轮最重要的产出**）

直接从 GPU 时间缓冲解码（`m_GpuTemporalDummy`，7,825,040 = 8 × 978,130 floats），**不是从高斯数量推断**：

```
FreeTimeGS，每高斯 8 floats = { time, dur, vel.xyz, w0, w1, pad }
  time   ∈ [-0.0144, 1.0261]
  dur    平均 0.0092   （极小）
  w0/w1  = ±1e30      （即 INERTE / 不生效）
```

`CSCalcViewData` 的求值：
```
dt = currentTime - time
marginal_t = exp(-0.5 * (dt/dur)^2)      // dur ≈ 0.0092 s
alpha = base_opacity * marginal_t        // 低于 1/255 即被剔除
```

**结论**：
- `w0/w1` 那个"时间有效窗口"判断在本资产里**完全不起作用**。
- 真正决定可见性的是**高斯时间核**：`|currentTime - time| ≲ 2·dur ≈ 0.018 s`。
- 序列共 121 帧、总时长 1 s，即**帧间隔 ≈ 0.0083 s ≈ dur**。

所以**每个高斯只在约 ±2 帧内可见**，任意时刻只有约 5–13% 的高斯存活。这就是：
1. 为什么原生特效"依附于时间有效窗口"——它重读高斯，2 帧后那些高斯就没了；
2. 为什么 Phase 3 的 `w2_w100` 看起来像模糊团块——它其实是多个不同时刻点云叠加的残影。

**这条结论直接论证了本轮架构（Snapshot + 独立粒子）的必要性。**

---

## 2. VFX Graph 可行性（§3 的 Stop Gate 判定）

**明确阻塞，且是双重阻塞：**

1. **包未安装。** `Packages/manifest.json` 与 `packages-lock.json` 中都没有 `com.unity.visualeffectgraph`（已核实：`manifest contient visualeffectgraph : False`）。
2. 即便安装，**VFX Graph 资产无法用脚本创建**：`.vfx` 是序列化的节点图（节点 GUID + slot 连线 + 编译产物），Unity 没有提供程序化构建 API。在本环境（无手工编辑 UI）中无法产出可用的 graph。

→ 因此按任务书允许的 fallback 走 **独立 ComputeShader 粒子模拟**。
→ 数据桥的设计对 VFX Graph 是**兼容的**：桥的产物就是 `GraphicsBuffer`（位置/颜色/id），若将来装上 VFX Graph，只需用 `VFXBinderBase` + `SetGraphicsBuffer` 消费同一个缓冲，**桥本身不用改**。

---

## 3. 已实现的架构（代码就位）

| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Resources/SplatFXSnapshot.compute` | 3 个 kernel：`CSResetSnapshot` / `CSCountAlive` / `CSSampleSnapshot`。读 `_SplatPosDisplaced`（时间求值后的位置）+ `_SplatViewData`（存活标志 + SH 颜色 + alpha），写入独立 `SnapEntry{pos, alpha, rgb, id}` 缓冲（32 B/条）。ID = 高斯索引（稳定）。 |
| `Assets/SplatFX/Resources/SplatFXParticleSim.compute` | `CSSpawnFromSnapshot`（一次性、脱离高斯）、`CSSimulate`（Liberate / Extract / Reassemble 三模式）、`CSKillAll`。粒子 64 B：pos/size/vel/life/target/lifeMax/rgb/seed。 |
| `Assets/SplatFX/Shaders/SplatFXParticleDraw.shader` | 加法混合 billboard（6 顶点 × N 实例），高斯衰减，`ZTest LEqual`（保留场景遮挡），无需排序。 |
| `Assets/SplatFX/Runtime/SplatFXParticleBridge.cs` | 缓冲管理、两阶段 emit、模拟、`Graphics.RenderPrimitives` 绘制、`Pump()` 手动步进。 |
| `Assets/SplatFX/Scenes/SplatFX_ParticleBridgeLab.unity` | 新场景（由 ParticleLab 另存），已挂 Bridge，面板已加 Bridge 区。 |
| `SplatFXLabPanel.cs` | 新增 Bridge 区：2k/10k/30k/50k 档位、大小、alpha gain、lifetime、颜色模式、Emit/Extract/Reassemble/Clear、重力/阻力/湍流/吸引力/重组速度/风向、显示活动粒子数。 |

设计要点（都已在代码里）：
- **两阶段 emit**：阶段 1 在渲染 CommandBuffer 里只做"计数"；阶段 2 在 Update 里读回 8 字节计数器、算采样比、dispatch 采样 + spawn。这样**避免了两个 kernel 对同一 UAV 的读后写依赖**（实测该依赖在本环境不可靠）。
- **每次 emit 只 2 次极小 readback**（8 字节 + 4 字节），**不是每帧、不是全量**，符合任务书要求。
- 粒子一旦 spawn 即**不再读任何高斯数据**，因此时间轴播放/暂停/跳转都不会影响它们（架构上满足验收点 1、2）。

---

## 4. 当前阻塞点（精确）

自动化测试结果：`ActiveParticleCount = 0`。逐层排查后定位到：

```
_kResetSnap=0  _kCountAlive=1  _kSample=2  _kSpawn=0  _kSimulate=1  _kKillAll=2   （kernel 索引均有效）
_lastViewData=True  _lastPosDisplaced=True  _lastSplatCount=978130
counters alive = 1048576000  (idx1 = 1084555264)      <-- 垃圾值
sampleCounter = 0
```

`1048576000 = 0x3E800000`，`1084555264 = 0x40A40000` —— 这两者都是**浮点位模式**（0.25f / 5.125f），不是计数。

即：**`CSResetSnapshot` 与 `CSCountAlive` 对 `_snapshotCounters` 的写入没有落到缓冲里**，缓冲里是未初始化/别名数据。于是：
`ratio = clamp01(10000×1.15 / 1048576000) ≈ 1.1e-5` → 几乎零接受 → `sampleCounter = 0` → `n = 0` → 不 spawn。

### 已排除
- 两个 compute shader **编译 0 message**（`SplatFXSnapshot` / `SplatFXParticleSim`）。
- Shader `SplatFX/ParticleDraw` 找到且 `isSupported`，0 message。
- 三个 kernel 索引都有效（曾因 OnEnable 时 shader 仍坏导致 `-1`，已改为**惰性解析** `EnsureKernels()` 并修复）。
- Buffers 已创建（`_snapshot` 10000×32、`_snapshotCounters` 2×4、`_sampleCounter` 1×4、`_particles` 10000×64）。
- `_lastViewData` / `_lastPosDisplaced` 均已捕获，`_lastSplatCount = 978130`。
- 之前用 `float[]` 读 32/64 字节 stride 的缓冲是**无效读法**（已改用 `[StructLayout(Sequential)]` 结构体），所以早期"位置是垃圾"的结论是**读法错误**，不代表快照内容错。

### 下一步最可能的修法（按优先级）
1. **不要用 `SetComputeBufferParam` 绑定 `_snapshotCounters` 到两个不同 kernel 再跨 kernel 读写**。最稳的做法是把它拆成两个独立缓冲：`_countOut`（只由 count kernel 写）与 `_sampleOut`（只由 sample kernel 写），并在**不同命令流**里使用（count 在渲染内，sample 在 Update 内立即 dispatch）。当前代码已经做到"不同命令流"，但**仍共用一个缓冲**，怀疑 Unity 对同一 `GraphicsBuffer` 的 UAV 状态在两条命令流之间未切干净。
2. 或者彻底不用 GPU 计数器：用**上一帧缓存到 CPU 的 alive 计数**（`CSCountAlive` 的结果每帧最后一次渲染后读一次 4 字节）来算 ratio，sample kernel 只用 `_SampleCounter` 做 append。
3. 若仍不行，用最小验证：一个 kernel 只做 `_bufOut[0] = 42`，另一个 `_bufIn[0]` 读回，确认本环境 compute UAV 的跨命令流可见性。**这一步没做，是当前最大的未知。**

---

## 5. 未能验证的东西（诚实清单）

- 独立粒子是否**在屏幕上可见**（`Graphics.RenderPrimitives` + 加法 billboard 路径一次都没成功出图）。
- 粒子是否**真正脱离**原始人物（架构上脱离，但没看到画面）。
- 时间轴推进后已释放粒子是否不被回收（**未验证**）。
- E4 Memory Extraction / E5 Liberation / E6 Reconstruction 的视觉与数值（**均未验证**）。
- 粒子与静态 3DGS 的遮挡/合成/排序（**未验证**）。
- 不同粒子档位的 CPU/GPU 开销、显存（**未测**）。

显存的理论占用可直接算（已实现的部分）：
| 档位 | snapshot (32B) | particles (64B) | 合计 |
|---|---|---|---|
| 2 000 | 64 KB | 128 KB | **192 KB** |
| 10 000 | 320 KB | 640 KB | **960 KB** |
| 30 000 | 960 KB | 1.92 MB | **2.88 MB** |
| 50 000 | 1.6 MB | 3.2 MB | **4.8 MB** |

（每个 O(N) compute pass 的成本参照 Phase 2 实测：978k 高斯 ≈ 0.12 ms。）

---

## 6. Git

- 外层仓库：`e5ce5f2`（Phase 3 handoff）→ 本轮提交包含 Phase 3.5 代码与场景。
- 包内仓库：`afe15ed`（与 Phase 2 源码一致，**本轮未改包**）。
- `AB16_Phase63/Scenes/AB16_Dorm_Integration.unity` **磁盘文件仍未修改**（mtime 2026-11-23 16:00）。

## 7. 环境坑位（本轮新增）

| 坑 | 现象 | 对策 |
|---|---|---|
| `GetData<T>` 与 stride 不匹配 | 结构体 stride 32/64 的缓冲用 `float[]` 读会得到**看似垃圾的数据** | 必须用 `[StructLayout(Sequential)]` 且大小完全一致的结构体 |
| `OnEnable` 里解析 kernel | 若当时 shader 未编译/坏，索引永久为 -1 | 惰性解析（已修） |
| 跨 dispatch 的 UAV 读后写 | 同缓冲被 kernel A 写、kernel B 读，B 读到未初始化值 | 拆缓冲 / 分命令流 + CPU 中转（当前仍未彻底解决） |
| 内嵌包不重编译 | 仍在（见 Phase 3 报告） | 不改包 |
