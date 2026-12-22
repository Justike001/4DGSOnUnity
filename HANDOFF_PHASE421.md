# HANDOFF — Phase 4.2.1 : Collision & Navigation Refinement

> 日期：2026-12-01
> 场景：`Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity`
> 起点 checkpoint：外层 `c4905ae` / 包内 `7dbbfd8`（Phase 4.2）。本轮 checkpoint 见 §8。
> **HMD 状态：Pending User Verification** —— 本轮没有操作头显、没有启动串流、没有做任何头显内结论。

---

## 0. 结论（先说最重要的）

1. **Phase 4.2 的 "19/19 PASS" 度量确实错了**。它证明"碰撞存在"，但没有证明"房间可导航"。用实际
   CharacterController 参数重测后：房间内部（18.3 m² 的**旋转**房间底面）只有 **13 个 0.15 m 格子**
   能让 1.70 m / 0.24 m 胶囊站立，最大连通块 **0.2 m²**，**没有任何连续通路**。
2. **自动体素碰撞壳（A/B/C 三种变体）在此场景下不可用于导航**，三者结果几乎相同（13/14/13 可站立格）。
3. **Hybrid 碰撞（本轮新增）把可站立面积提高到 8 倍**（117 格 / 2.6 m²，最大连通块 0.9 m²），
   但仍**不存在连续通路**：房间被两张上下铺、书桌、衣柜以及铺满地面的行李袋占据。
4. 按任务书允许的结论：**如实报告"路径不存在"**，不穿过可见家具伪造可通行性。交付的是
   "能安全站立、能原地环视、可通过传送在 4 个已验证落点之间移动"的场景，而不是一条走廊。

---

## 1. 修正后的验收标准（§1）

### 1.1 实际控制器参数（MEASURED）

| 参数 | 值 | 来源 |
|---|---|---|
| Height | 1.70 m | `P42_XR Origin` 上的 CharacterController |
| Radius | **0.24 m** | 同上（Phase 4.2 的过道扫描误用了 0.22 m） |
| Skin Width | 0.02 m | 同上 |
| Step Offset | 0.25 m | 同上 |
| Slope Limit | 50° | 同上 |
| Center | (0, 0.85, 0) | 同上 |
| 静止胶囊（世界） | bottom −0.049 / top 1.651（脚在地板 −0.039） | 计算 |
| **运行期实测** | Play Mode 下 `height=1.36144` | **CharacterControllerDriver 按摄像机高度改写胶囊**（无头显时摄像机在 1.361 m）。有头显时会随实际身高变化，这是 XRI 的设计，不是 bug |

> 因此任何静态导航分析都必须**另行**用 1.70 m 胶囊，不能直接读运行期的 1.36 m。

### 1.2 三处矛盾的排查结果

| 矛盾 | 排查 | 结论 |
|---|---|---|
| "出生点最小净空 ≥3 m" vs "六个方向只能移动 0.40–0.78 m" | 净空用的是**胸口高度（y=1.0）的 SphereCast**，看不见膝盖以下的行李袋/床沿；行走测试用的是**整只胶囊** | **净空指标无效**，行走测试才是对的。本轮改用整只胶囊的连通性判定（`CanStep`：胶囊扫掠 + 台阶/坡度规则） |
| 碰撞壳"外扩 25–35 cm" vs "5–10 cm" | 25–35 cm 来自**包围盒**对比（含 4 体素对齐 + 填充），5–10 cm 来自**表面射线**对比 | 两者都对但答的不是同一个问题：**表面偏差 ~5–10 cm**，**包围盒大 ~0.3 m**。二者都**不是**过道被封的原因 |
| 过道扫描 radius=0.22 vs 实际 0.24 | 复算：0.22 会高估可通行性 | 本轮所有数字统一用 **0.24** |

**关键更正**：过道被封不是体素膨胀造成的，而是**房间里真的有东西**——两张上下铺、书桌、衣柜，
以及铺满地面的行李袋（视觉上可见，见 `Captures_Phase42/FINAL_P42_collision_overlay.png`）。
Hybrid 碰撞壳（直接由可见高斯拟合）仍然只留下 2.6 m² 可站立面积，这就是独立证据。

---

## 2. Walkable Connectivity（§2）

工具：`Assets/SplatFX/Editor/IthacaNavAnalysis.cs`（菜单 `SplatFX/Phase 4.2.1/1..4`）。
产物：

- `AB16_Phase42_Work/nav/navmap_{A_F3,B_F1,C_ExtFill,Hybrid}.png` —— 俯视导航图
- `AB16_Phase42_Work/nav/navgrid_*.json` —— 每格数据

**图例（PNG）**

| 颜色 | 含义 |
|---|---|
| 绿色 | 从出生点可达的可站立格 |
| 黄色 | 可站立但不可达（被障碍隔开的小口袋） |
| 橙色 | 阻挡且**视觉上确实有几何**（真实家具/行李） |
| 品红 | 阻挡但**视觉上是空的**（体素/盒子的"空气墙"） |
| 白色圆点 | 出生点 |
| 蓝色圆点 | 传送落点 |
| 红色圆点 | 4DGS 人物位置 |
| 灰度底图 | 0.05–1.90 m 高度带的高斯密度（视觉家具边界） |

**俯视图为什么不用相机渲染**：房间有天花板，从上方渲染只能看到屋顶；因此底图由 PLY 高斯密度直接生成，
这也正好是"视觉家具边界"的定义。

**"房间内部"如何界定**：重建房间是**旋转**的，AABB 四角是空的（看上去可站立，其实在房间外）。
本轮用高斯结构做 PCA 估计房间的**有向矩形**（1%–99% 分位），只有落在该矩形内的格子才参与统计。
这一步是 Phase 4.2 分析里最大的错误来源（当时把 AABB 角落当成了"最开阔的出生点"）。

### 2.1 结果

| 指标 | 数值 |
|---|---|
| 房间有向底面内的格子 | **815**（18.3 m²） |
| 可站立格（Hybrid） | **117**（2.6 m²，9.4%） |
| 连通块数量 | 19 |
| 最大连通块 | **38 格 = 0.9 m²** |
| 最大 4 个口袋 | 0.85 m² @ (3.09, 0.34)；0.58 m² @ (1.25, 1.03)；0.56 m² @ (4.36, 4.21)；0.27 m² @ (3.06, 5.58) |
| 从出生点到人物 / 门口 / 远角 | **均无路径**（BFS 无解） |
| 连续移动测试（真实 CharacterController 走 BFS 路径） | 无路径，故未产生位移 |

**结论**：房间没有连续通行路径。这不是"没有测"，而是**测了、并如实报告为不存在**。
玩家能做的：站立、原地环视、小范围挪动（口袋内），以及通过 4 个传送落点在口袋之间跳转。

---

## 3. Collision A/B/C 对照（§3）

同一套 815 格、同一个 1.70/0.24 控制器、同一份 PLY 视觉密度；只切换碰撞体：

| 变体 | 碰撞体 | 可站立格 | 最大连通块 | 到人物路径 | 空气墙格数 |
|---|---|---|---|---|---|
| **A** | F3（external fill + floor fill），Phase 4.2 交付版 | **13**（1.0%） | 10 格 = 0.2 m² | 无 | 128 |
| **B** | F1 GeoOnly + FloorFallback | **14**（1.1%） | 10 格 = 0.2 m² | 无 | 125 |
| **C** | 仅 external fill + FloorFallback（新生成 `room_C2_extfill005`） | **13**（1.0%） | 10 格 = 0.2 m² | 无 | 128 |
| **Hybrid** | 可见高斯拟合的盒体复合碰撞（本轮新增） | **117**（9.4%） | 38 格 = 0.9 m² | 无 | 68 |

- 三种自动网格**几乎等价**：floor-fill 对可站立面积的贡献为 0（C 与 A 完全同值），说明"挡路的不是填充"。
- 空气墙（阻挡但视觉为空）在自动网格里约 125–128 格（占房间底面 15%），在 Hybrid 里降到 68 格
  —— 后者主要来自 0.05 m 盒体量化与视觉透明阈值，不是整体性空气墙。
- **F3 保留**（`RoomCollisionMesh`，A 变体），未被删除；Hybrid 是新增的默认集合，两者互斥切换。

---

## 4. Hybrid Collision Fallback（§4）

工具：`Assets/SplatFX/Editor/IthacaHybridCollision.cs`（`BuildInto`，由场景构建器调用，不破坏可重跑性）。

**构造方式（全部来自源 PLY，不使用碰撞网格）**

1. 0.05 m 栅格，统计 0.05–1.90 m 带内、`opacity ≥ 0.10` 的高斯；达到 10 颗/格的格子视为"占用"。
2. 4 个高度带：0.15–0.45 / 0.45–0.90 / 0.90–1.35 / 1.35–1.90 m，各格按该格高斯的 min/max y 判定占用。
3. 每带做**贪心矩形合并**，每个矩形一个 `BoxCollider`（`BoxInset=0.03 m` 内缩，避免玩家被自身填充推开）。
4. 另加地板板（顶面 = 地板面）与天花板板（2.95 m，防止从屋顶缺口飞出）。

产物：**1359 个 BoxCollider + Floor + Ceiling**，挂在 `StaticRoomRoot/CollisionRoot/HybridCollision`。

**切换（互斥，绝不重叠）**

`IthacaCollisionModeSwitch`：
- `AutoMesh`：`RoomCollisionMesh` 开、`HybridCollision` 关、`FloorFallback` 开
- `Hybrid`：`HybridCollision` 开、`RoomCollisionMesh` 关、`FloorFallback` 关

启动时按 `mode` 应用；面板按钮 `Collision: Auto` / `Collision: Hybrid`、键盘 `F7` / `F8`。
**默认 = Hybrid**（自动网格在房间内只剩 13 格，已不可用于站立）。

> 为什么不用"只保留行李袋的局部网格"：拟合结果显示障碍物彼此相连（床架—袋子—衣柜），
> 局部网格与整块网格没有区别；盒体方案才把"视觉上为空"的地方让出来。

---

## 5. User Test Readiness（§5）

| 要求 | 状态 | 证据 |
|---|---|---|
| 默认 Gaussian Only | ✅ | `debugView.mode = GaussianOnly`，碰撞 MeshRenderer 默认关闭 |
| Debug Mesh 默认隐藏 | ✅ | `RoomCollisionMesh` / `HybridCollision` 的渲染器不启用；`Wireframe` 需手动切换 |
| UI 明显隐藏/恢复 | ✅ | 常驻 `HIDE / SHOW UI` 按钮（不被折叠），`Rows` 容器收起，`F6` 亦可 |
| 安全出生点 | ✅ | `(3.090, −0.039, 0.340)`，最大口袋中心；Play Mode 实测 `spawn capsule free = True` |
| Reset Spawn | ✅ | `IthacaPlayerSafety.ResetSpawn()`，面板 `Reset Spawn` 按钮 / `F9`；实测 `spawn reset ... (capsule free)` |
| 连续通行路径 | ❌ **如实报告不存在**（见 §2.1） | BFS 无解 + 真实控制器走不通 |
| 传送到达后不重叠 | ✅ | `IthacaPlayerSafety` 每 0.25 s 检测胶囊重叠并沿接触法线脱困；`ValidateTeleportTarget` 逐个验证落点：**4/4 valid** |
| 保留 L0/L1/L2 代理 | ✅ | `P42_ActorProxies` 未改动；L2 冻结网格仍在 |

**传送落点**：4 个验证过的口袋中心（3.09,0.34）(1.25,1.03) (4.36,4.21) (3.06,5.58)。
整块 TeleportationArea 已删除——只有这些 0.42 m 小平台允许传送，避免落进家具。

---

## 6. 本轮新增/修改的文件

| 文件 | 作用 |
|---|---|
| `Assets/SplatFX/Editor/IthacaNavAnalysis.cs` | 导航连通性分析 + 俯视图合成（A/B/C/Hybrid 四变体） |
| `Assets/SplatFX/Editor/IthacaHybridCollision.cs` | Hybrid 盒体复合碰撞生成（`BuildInto`） |
| `Assets/SplatFX/Runtime/IthacaCollisionModeSwitch.cs` | Auto/Hybrid 互斥切换 |
| `Assets/SplatFX/Runtime/IthacaPlayerSafety.cs` | Reset Spawn + 传送后重叠检测/脱困 |
| `Assets/SplatFX/Runtime/IthacaXRTestPanel.cs` | 新增 `ResetSpawn` / `SetCollisionMode` / `TogglePanel`，键盘 F6–F9 |
| `Assets/SplatFX/Editor/IthacaPCVRLabBuilder.cs` | 默认 Hybrid、口袋出生点、4 个验证传送点、第 6 行按钮 + 折叠按钮、玩家安全组件 |
| `Assets/SplatFX/Phase42/Collision/room_C2_extfill005.asset` | C 变体网格（对照用） |

---

## 7. 已知限制

1. **没有连续通行路径**（最重要）。房间被家具与行李袋占满；1.70 m × 0.48 m 的胶囊只能站进 4 个口袋。
   如果实机发现某处可以走而分析判定不能，请记录位置，下一轮据此重拟合（可能是视觉透明/低密度物件被盒体吸收）。
2. **运行时胶囊高度由 CharacterControllerDriver 决定**（无头显时 1.36 m，有头显时随身高）。静态分析用
   1.70 m，属于保守估计；实机可站立面积可能略大于本报告。
3. **Hybrid 盒体是 0.05 m 量化**，边界有 ±2.5 cm 台阶式误差；家具与地板接触处可能轻微穿透视觉。
4. **Hybrid 1359 个 BoxCollider** 的 PhysX 静态开销未在本轮量化（静态盒体，预期可忽略）。
5. **空气墙没有被完全消除**（68 格）：来自量化与视觉透明阈值，不是整体性错误。
6. 传送落点只有 4 个，覆盖房间四个方向的口袋；没有做"任意点传送"。

---

## 8. Git checkpoint

| 仓库 | commit |
|---|---|
| 外层（`4DGSTest`） | **`125f8af`** — 全部 Phase 4.2.1 代码、`ITHACA_PCVRLab.unity`、`Captures_Phase421/`、本文件、`PCVR_MANUAL_TEST.md` 更新 |
| 包内（`com.frenchtouchfactory.ithaca-4dgs`） | **未修改**（本轮不动 Gaussian Renderer），仍为 `7dbbfd8` |
| 构建 | `Build/ITHACA_PCVRLab_P421/`（4.2.1，2026-12-01 16:59）；`Build/ITHACA_PCVRLab/`（4.2，2026-11-30 19:10）**保留** |

---

## 9. 用户测试要点（与 `PCVR_MANUAL_TEST.md` 一致）

1. 戴上头显先确认**能站立**（出生点已验证无重叠）。
2. 原地环视：房间、家具、行李袋应正常。
3. 尝试小范围移动：预期只能在一个 ~0.9×0.9 m 的口袋内挪动，**这是当前重建数据的上限**。
4. 用右手射线点传送平台，确认落到另外 3 个口袋后不会卡进家具（`IthacaPlayerSafety` 会自动脱困并记录日志）。
5. 面板 `HIDE / SHOW UI` 必须能隐藏与恢复。
6. 切换 `Collision: Auto` 后应明显感到无法站立（这是对照，不是 bug），测完切回 `Collision: Hybrid`。

---

## 10. 更新（2026-12-22）：移除地面行李袋碰撞壳

按用户要求，默认 Hybrid 碰撞不再为铺在地面的行李袋生成碰撞壳，其余家具/墙体/地板/天花板保持不变。

- **实现**：`IthacaHybridCollision.cs` 增加 `FloorBagMaxTop = 1.35 m`。占用栅格中，可见几何最高点低于该值的格子（`ymax < 1.35 m`）视为地面行李袋/杂物，4 个高度带全部跳过；高于该值的格子（上下铺、书桌/衣柜、墙）仍按原逻辑生成盒体。
- **重生成**：新增菜单 `SplatFX/Phase 4.2.1/6. Rebuild hybrid collision in all room scenes`，并已对 `ITHACA_PCVRLab`、`ITHACA_DormMemory`、`ITHACA_SpatialAlbum`、`ITHACA_AlbumPortal` 四个场景重新生成并保存。
  - 地面杂物剔除格子：**2427**；盒体总数：**1359 → 1036**（+ Floor + Ceiling 不变）。
  - `IthacaCollisionModeSwitch.hybridSet` 引用保留；`ITHACA_SpatialAlbum` 已恢复为工程当前打开场景。
- **重跑导航（Hybrid，1.70 m / 0.24 m 胶囊）**：可站立格 **117 → 354**（房间内部 815 格，28.5%）；最大连通块 **38 → 283 格 = 6.4 m²**；`walk actor` / `walk door` / `walk far_corner` 全部 **arrived=True**（此前无路径）。`navgrid_Hybrid.json` / `navmap_Hybrid.png` 已更新至 `AB16_Phase42_Work/nav/`。
- 首次进入的出生口袋（3.09, 0.34）与远角口袋仍被**未改动的**高大家具/墙体隔开，传送平台 4 处保持不变；`Collision: Auto` 的整块 voxel mesh 未改（仍为旧对照）。
- 未改动高斯资产、场景视觉、UI、透传与包内代码。
