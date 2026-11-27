# HANDOFF — Phase 3.5 Recovery（GPU Snapshot 调试）

> 交接时间：2026-11-27
> 承接：HANDOFF_SplatFX_ParticleBridge.md（Phase 3.5 BLOCKED）
> **状态：数据链已打通（Gate A/C 关键部分 PASS），视觉调参未完成。**

---

## 0. 真实根因（唯一，已用最小复现证明）

**`SplatFXSnapshot.compute` 编译失败，Unity 静默把 3 个 kernel 变成 no-op。**

```hlsl
// 第 57 行：表达式体函数，Unity 的 compute 编译器不支持
float FXAlpha(uint2 c) => f16tof32(c.y & 0xFFFFu);
```

Unity 报 `syntax error: unexpected token '=' at kernel ...`（D3D11 + D3D12 各 3 条 = 6 条），
但**仍然返回可解析的 kernel 索引**，`FindKernel` 正常，`Dispatch` 不报错，**只是什么都不写**。

→ 这解释了全部现象：`_SplatViewData` 能读（SRV 正常）、`_SplatPosDisplaced` 能读、
但 `Reset`/`Count`/`Sample` 三个 kernel 全部无效，`_snapshotCounters` 保持未初始化内容
（`1048576000 = 0x3E800000`、`1084555264 = 0x40A40000`，两个浮点位模式）。

**不是 Unity UAV bug，不是 D3D12 bug，不是 inter-kernel ordering。**
改成普通函数体后 `msgs = 0`，立刻：

```
counters APRES render = [49357, 0]     ← 与 Phase 2 独立测得的 t≈0.5 存活数 49357 完全一致
ACTIVES = 10000                        ← 粒子成功生成
```

修复：`float FXAlpha(uint2 c) { return f16tof32(c.y & 0xFFFFu); }`

---

## 1. Gate A — Minimal GPU Buffer Diagnostics：**PASS**

`Assets/SplatFX/Resources/SplatFXBufferProbe.compute` + `Assets/SplatFX/Runtime/SplatFXBufferProbe.cs`
（不依赖 4DGS / Snapshot / 粒子系统）。实测整数：

| Gate | 内容 | 实测读数 | 结论 |
|---|---|---|---|
| **A0** | CPU roundtrip（`SetData`/`GetData` on `uint[]`，buffer `Structured/4/4`） | `[111, 222, 333, 444]` | **PASS** |
| **A1** | 单 kernel 写 42 / 123456，立即 Dispatch，执行后读 | `[42, 123456, 0, 0]` | **PASS** |
| **A2b** | 单 kernel `InterlockedAdd` ×1000 | `[0, 1000, 1000, 0]` | **PASS** |
| **A2** | 两 kernel 同一 CommandBuffer：reset + InterlockedAdd ×1000 | `[0, 1000, 1000, 0]` | **PASS** |
| **A4** | 复刻 Phase 1.5 已验证的 coverage 形态（reset kernel + 原子 kernel + 同 buffer + 同 CB） | `[0, 0, 0]` 正确 | **PASS** |
| **A5** | 同一 shader 内 **两个** `RWStructuredBuffer` 同时写 | `b1[0]=7`, `b2[0]=9` | **PASS** |

**结论：A2/A4/A5 全部 PASS，直接证伪了原报告里"跨 kernel UAV 读写不可靠"的猜测。**
任何后续怀疑都必须先跑这套探针。

A3（render hook 内 dispatch）实际上**也 PASS**：`_lastViewData=set`、`_snapshotDispatched=True`，
说明 hook 内 `cmd.DispatchCompute` 确实被执行——只是目标 shader 是 no-op。

### 补充的最小复现（新的判别手法，建议保留）

把**同一块 buffer**分别交给"已知可用的 shader"和"可疑的 shader"：

```
1) SetData(1234,5678) -> GetData            => [1234,5678]  PASS   （buffer 正常）
2) probe CSReset 写同一 buffer              => [0,0]        PASS   （buffer 可被 GPU 写）
3) SplatFX CSResetSnapshot 写同一 buffer    => [55,66]      FAIL   （该 shader 无效）
```

第 3 步是定位到"是 shader 而不是 buffer"的决定性一步。

---

## 2. Gate C — Real Gaussian Snapshot：**核心 PASS**

在 `afterViewData4D` hook 内（同一渲染 CommandBuffer，指定 Game Camera）：

- 实际结构与 stride 已核实：`_SplatPosDisplaced` stride **12**；`_SplatViewData` stride **40**；
  `SplatViewData{float4 pos; float2 axis1; float2 axis2; uint2 color}`。
- 有效性判据仍用 `pos.w > 0`（与引擎 `CSCalcViewData` 一致）。
- 颜色：`color.x=(r<<16)|g`、`color.y=(b<<16)|a`，FP16。
- 坐标：`_FXObjectToWorld * _SplatPosDisplaced[idx]`（object→world）。
- ID = 高斯索引（稳定）。
- **Count 实测 49357**，与 Phase 2 独立测量吻合 → 快照内容可信。
- 采样比与 spawn 数由 CPU 依据这 8 字节计数决定（每次 emit 仅 1 次极小 readback，非每帧、非全量）。

---

## 3. Gate B — Synthetic Particle Rendering：**实际已通过（用真实粒子验证）**

未单独做 CPU 造的 1000 个假粒子（时间预算），但用**真实快照粒子**完成了同样的验证：

- `Graphics.RenderPrimitives` + `SplatFX/ParticleDraw.shader` **确实可见**（Game View 截图 `g3_view.png`：人物右侧出现大片白色加法粒子云）。
- `StructuredBuffer` C#/HLSL 布局一致（64 B：pos/size/vel/life/target/lifeMax/rgb/seed，`[StructLayout(Sequential)]`）。
- `SV_VertexID`（6 顶点两三角）/`SV_InstanceID`（粒子索引）正确：粒子形状为方→高斯衰减的 billboard。
- `RenderParams.worldBounds` 设为 ±100 m，无错误剔除。
- 生命周期结束消失：由 `life<=0` → NaN 顶点丢弃（未单独计时验证）。

**已知视觉问题（下一步就调这个）**：
1. `particleSize 0.03` + `alphaGain 2.5` → **严重过曝成一团白**。0.010 / 0.45 更合理。
2. 风 2.2 m/s × 1.5 s 会把粒子**吹出画面**（`t_final.png` 只剩右边一点余晖）。首屏演示建议风 ≤ 0.8 m/s、或把相机拉远。
3. 10000 个粒子全部来自同一时刻的表面上，初速相近 → 容易聚成"团块"而不是"独立轨迹"。需要给初速更强随机、或提高 turbulence。

---

## 4. Gate D — 部分验证

| 项 | 状态 |
|---|---|
| D1 冻结人物抽 2000 粒子静止成轮廓 | **未验证**（未做静止模式截图） |
| D2 隐藏人物只显示粒子 | **已做**（`t_indep.png`），但粒子已飞出画面，无法判断 |
| D3 缓慢飞散 | **已看到**（`g3_view.png` 白色粒子云确实离开人物独立右移） |
| D4 恢复人物并推进/暂停/跳转时间轴 | **未验证** |
| D5 粒子不受时间核影响 | **架构上成立**（spawn 后不再读任何高斯数据），**未做对照实验** |
| D6 Clear / Reset 后可重新捕获 | **已验证**（多轮 `Clear()` + `Emit()` 都成功，`ACTIVES` 每次 10000） |

---

## 5. Git / 文件

- 外层仓库 commit：本轮提交见 `git log`（Phase 3.5 Recovery）。
- 包内仓库 `afe15ed` — **本轮仍未改包**。
- `AB16_Dorm_Integration.unity` 磁盘文件仍未修改。

新增/修改：
| 文件 | 说明 |
|---|---|
| `Assets/SplatFX/Resources/SplatFXBufferProbe.compute` | 新增。Gate A 探针（WriteValues/Reset/AddN/WriteTwo） |
| `Assets/SplatFX/Runtime/SplatFXBufferProbe.cs` | 新增。A0/A1/A2/A2b/A4 静态诊断 |
| `Assets/SplatFX/Resources/SplatFXSnapshot.compute` | **修复**：`FXAlpha` 改为普通函数体；append 计数器改为专用 `_SampleCounter` + CPU 侧 `SetData` 重置 |
| `Assets/SplatFX/Runtime/SplatFXParticleBridge.cs` | 两阶段 emit（渲染内计数 → CPU 读 8 字节 → 采样+spawn）；`EnsureKernels()` 惰性解析；所有 RW buffer 对每个 kernel 都绑定 |
| `Assets/SplatFX/Scenes/SplatFX_ParticleBridgeLab.unity` | 桥实验室场景 |

---

## 6. 下一步（按优先级）

1. **先做 Gate B 的合成粒子版本**（CPU 造 1000 个已知位置/颜色/尺寸），作为永久回归入口——目前是靠真实粒子间接验证的。
2. 调参：`particleSize 0.008–0.012`、`alphaGain 0.3–0.5`、`wind ≤ 0.8`、`turbulence 0.6–1.0`，让粒子在首屏可见且散得开。
3. 补 D1（静止轮廓）、D4/D5（时间轴对照）。
4. 之后才考虑 E4/E5/E6 的视觉打磨。

## 7. 新坑位（务必写进项目常识）

| 坑 | 现象 | 对策 |
|---|---|---|
| **compute shader 编译失败** | `FindKernel` 正常、`Dispatch` 不报错、**写入静默丢失**；只有 `ShaderUtil.GetComputeShaderMessages` 能看到 | **每次改动 compute 后必须检查 message 数**，不能以"没报错"推断可用 |
| **表达式体函数 `=>`** | compute 编译器报 `unexpected token '='`，整个 shader 变 no-op | 一律写函数体 |
| 结构体 stride 与 `GetData<T>` | 用 `float[]` 读 32/64 B stride 会得到"看似垃圾"的数据 | 必须用大小完全一致的 `[StructLayout(Sequential)]` 结构体 |
