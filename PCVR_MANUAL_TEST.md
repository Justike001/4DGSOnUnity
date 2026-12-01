# ITHACA — PCVR 手动测试指引（Phase 4.2 / 4.2.1）

> 本文件是**给你（用户）亲自戴头显测试**用的。Agent 没有操作 PICO 4 Ultra、没有连接 PICO Connect、
> 没有做任何头显内验收。**HMD 验收状态：Pending User Verification。**
>
> **Phase 4.2.1 重要更新**：用实际 CharacterController 参数重测后，房间**没有连续通行路径**
> （详见 `HANDOFF_PHASE421.md` §2）。当前场景保证的是：安全出生、原地环视、口袋内小范围移动、
> 以及 4 个已验证落点之间的传送。默认碰撞模式已改为 **Hybrid**（自动体素网格在房间内几乎无法站立）。

---

## 0. 一分钟摘要

- 场景：`Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity`
- 构建：`Build/ITHACA_PCVRLab_P421/ITHACA_PCVRLab.exe`（4.2.1，Development）
      上一版保留在 `Build/ITHACA_PCVRLab/`（4.2）
- 物理验证（桌面）：见 `HANDOFF_PHASE421.md` §2/§3；Play Mode 冒烟测试：出生胶囊 free、4/4 传送点 valid、碰撞切换互斥
- 你会看到：宿舍 3DGS 房间 + 4DGS 人物 + 世界空间面板（30 按钮 + 常驻 HIDE/SHOW UI）+ 头顶 HUD
- **预期移动范围很小**：出生口袋约 0.9×0.9 m，这是本次重建数据的上限，不是 bug

---

## 1. 启动前检查（PC 侧）

1. **OpenXR runtime**：本机注册表当前指向 **SteamVR**（`HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` →
   `D:\Steam\steamapps\common\SteamVR\steamxr_win64.json`）。先启动 SteamVR，再启动 Unity 场景/构建。
2. **PICO Connect**：在头显端启动串流，等待画面进入 SteamVR 的虚拟空间。
3. **手柄**：Unity 的 OpenXR 包**没有 PICO 专用 interaction profile**。若手柄完全无输入：
   - 在 SteamVR 设置 → 控制器 → 管理控制器绑定，确认应用（ITHACA_PCVRLab 或 Unity）使用了可用的绑定；
   - 或在 `Project Settings → XR Plug-in Management → OpenXR` 里只保留 **Khronos Simple Controller** 再试。
   这是运行时绑定问题，不是场景问题。
4. **图形 API**：工程固定 D3D11+D3D12，实跑 D3D12；立体模式当前为 **Multi Pass**（Unity 文档中桌面 XR 的
   保守路径）。如果头显内出现单眼/错位，先切到 **Single Pass Instanced**
   （`Project Settings → XR Plug-in Management → OpenXR → Render Mode`）再测。

---

## 2. 启动方式

**A. 编辑器 Play Mode（推荐先做）**
1. 打开 `Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity`
2. Play
3. 若头显已连接并初始化，画面会进入 VR；未连接时是桌面模拟（可用键盘鼠标）

**B. 独立构建**
1. 启动 SteamVR → 启动 PICO Connect 串流
2. 运行 `Build/ITHACA_PCVRLab/ITHACA_PCVRLab.exe`

---

## 3. 按顺序测试（与 §11 的清单一致）

| # | 测什么 | 怎么判断通过 | 记录 |
|---|---|---|---|
| 1 | XR Origin 与手柄输入 | 头部转动视角跟随；左手摇杆前后左右移动；右手摇杆切角（Snap Turn） | 通过 / 不通过 |
| 2 | 静态宿舍双眼显示 | 房间稳定、双眼无重影、无单眼黑屏 | |
| 3 | 地面站立、移动与墙壁碰撞 | 不穿墙、不掉出地面、走到床边被挡住 | |
| 4 | 4DGS 人物双眼显示 | 人物（举手的男生）立体、无撕裂 | |
| 5 | 人物与静态房间遮挡 | 走到人物背后，人物应被床/墙正确遮挡 | |
| 6 | Raycast 与 Ripple | 右手射线指人物 → 按面板 `Select Actor`；再按 `Ripple` 看扰动 | |
| 7 | 时间冻结与拖拽 | `Play/Pause`、`Step ±1`、`Reset t`；`Freeze` 后环绕观察 | |
| 8 | Temporal Echo | `Echo ON/OFF`、`Echo ×2` / `×4`（默认 2，最多 4），`Spatial Timeline` | |
| 9 | Fine Dust | `Fine Dust` 开关 | |

**面板按钮**（30 个 + 1 个常驻折叠键，右手射线点击；也可以用键盘，见第 5 节）：

- 第一行：`Play/Pause` `Reverse` `Step -1` `Step +1` `Reset t`
- 第二行：`Echo ON/OFF` `Echo x2` `Echo x4` `Spatial Timeline` `Freeze`
- 第三行：`Reveal .25` `Reveal .6` `Repulsion` `Ripple` `Fine Dust`
- 第四行：`Gaussian Only` `Collision Only` `Gauss+Collision` `Wireframe` `Walkable`
- 第五行：`Select Actor` `HUD` `t=0.5` `Speed 1x` `Speed .25x`
- 第六行：`Reset Spawn` `Collision: Auto` `Collision: Hybrid` `Hide UI` `Panel`
- 右下角常驻：`HIDE / SHOW UI`（面板折叠后仍然可点，用来恢复）

> `Collision: Auto` 是**对照**：切过去后你会几乎无法站立（自动体素网格在房间内只剩 13 个可站立格）。
> 这不是场景坏了，是 Phase 4.2.1 要证明的结论。测完请切回 `Collision: Hybrid`。

---

## 4. 需要重点确认的三件事（本轮新增）

1. **碰撞Debug View（第四行按钮）**
   - `Gaussian Only`：应该和 Phase 4.1 完全一致（默认）
   - `Collision Only`：只剩碰撞壳（灰蓝色），房间应当有地板、墙、床、桌
   - `Gauss+Collision`：碰撞壳半透明叠在高斯上，**观察碰撞是否与视觉贴合**（重点看地板高度、床沿、门洞）
   - `Wireframe`：粉色线框，用来判断有没有多余的漂浮碰撞块
   - `Walkable`：绿色小块 = 程序判定的可行走地面，**如果大面积缺失说明扫描地板空洞**
2. **L2 冻结人物网格**
   - 按 `t=0.5` → 人物停在 t=0.5 并且 L2 碰撞 Mesh 启用（HUD 会显示 `L2 on`）
   - 再按任意时间按钮/播放 → L2 立刻关闭（HUD 显示 `L2 off`），这是设计行为，不是 bug
   - `Select Actor` 用右手射线选人物，HUD 会显示命中信息
3. **性能读数**（HUD）
   - FPS、帧时间、CPU 主线程、GPU 时间、XR 状态、单眼分辨率
   - 用 `Echo ×4` 观察帧率变化（Phase 4.1 实测：每多 1 个切片约 +1.4 ms GPU，有房间时）

---

## 5. 键盘对照（桌面不做头显时）

| 键 | 作用 | 键 | 作用 |
|---|---|---|---|
| W/A/S/D | 移动（走 CharacterController） | Shift | 加速 |
| 右键拖动 | 视角 | Q / E | 左右转 30° |
| Space | 播放/暂停 | ← / → | 单帧步进 |
| R | 时间归零 | T | 反向 |
| Y | Echo 开关 | U | 切换 FX 模式 |
| I | 尘埃 | O | 冻结 |
| P | Spatial Timeline | H | HUD 开关 |
| 9 | 从右手选择人物 | F1–F5 | 房间视图模式 |
| **F6** | **隐藏/恢复面板** | **F7** | **碰撞切到 Auto（对照用）** |
| **F8** | **碰撞切到 Hybrid（默认）** | **F9** | **Reset Spawn** |

> 桌面输入与 XR 输入**互斥**：检测到 XR 设备激活时 `IthacaDesktopLocomotion` 自动关闭。

---

## 6. 已知限制（请测试时留意）

1. **房间没有连续通行路径（本轮实测结论）**。房间底面 18.3 m²，用实际控制器（1.70 m / 0.24 m / skin 0.02）
   只有 **117 个 0.15 m 格**可站立（2.6 m²），分成 19 个互不相连的口袋，最大 0.9 m²。
   出生点 `(3.09, −0.039, 0.34)` 就在最大口袋里。**这是重建数据的真实情况**，不是碰撞配置错误：
   Hybrid 碰撞完全由"看得见的高斯"拟合而来，仍然只剩这些空间。
2. **运行时胶囊会被 XRI 改写**：没有头显时 `CharacterControllerDriver` 把胶囊高度改成 1.36 m（摄像机高度）；
   戴头显后随你的身高变化。静态分析用的是 1.70 m（保守）。因此实机可站立面积可能**略大于**报告值。
3. **Hybrid 盒体是 0.05 m 量化**，边界有 ±2.5 cm 台阶误差；贴近床/袋时可能看到轻微视觉穿插。
4. **空气墙没有完全消除**：Hybrid 仍有约 68 格"阻挡但视觉为空"（量化 + 视觉透明阈值造成），
   自动网格是 125–128 格。
5. **传送落点只有 4 个**（对应 4 个最大口袋），没有任意点传送。
6. **UI 面板可见性依赖 URP Camera Stack**（`P42_UICamera` overlay）。若头显内看不到面板，请用键盘（第 5 节）。
7. **PICO 手柄 profile** 见第 1 节第 3 条。

---

## 7. 出问题时请提供

1. 哪一步、按了哪个按钮、头的朝向大致如何；
2. `%LOCALAPPDATA%\Unity\Editor\Editor.log`（编辑器）或构建目录下 `Player.log`；
3. 如果方便，截图 Game 视图（Unity 里）或串流画面；
4. HUD 上的 FPS / GPU ms 读数。

这些信息足够定位到具体层（输入层 / 追踪层 / 渲染层 / 物理层）。
