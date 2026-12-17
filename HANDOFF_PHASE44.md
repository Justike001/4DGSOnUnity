# Phase 4.4 · 宿舍里的回忆

打开 `Assets/SplatFX/Scenes/ITHACA_DormMemory.unity`，以 Direct3D 12 进入 Play Mode。这是 Build Settings 的首场景。旧版 MemoryCardLab 和 PCVRLab 仍可单独打开。之前生成的 Phase 4.3 可执行文件没有更新。

[10 秒桌面演示](Captures_Phase44/DormMemory.mp4) · [本轮验证](Captures_Phase44/report.txt) · [粒子汇聚](Captures_Phase44/06_Converging.png) · [握拳暂停](Captures_Phase44/11_Paused.png)

## 体验

从门口面向宿舍过道，卡片渐显。靠近时卡片变得清晰，待机只显示封面。可以在门口直接选中，也可以走近约 0.8 米再选。卡片在手中静音循环播放，释放后约 2.44 秒形成 4DGS 人物。

| 动作 | 裸手 | 手柄 | 桌面 |
|---|---|---|---|
| 开始播放 | 食指轻碰，或面向卡片捏合 | 射线指向卡片，扣扳机 | 点击卡片或空格 |
| 释放 | 持卡手松开再捏合，或向前抛 | 再扣一次扳机或向前挥动，握稳手柄 | 再按空格 |
| 暂停或继续 | 握拳约 0.2 秒，张开再握拳切换 | 握把键 | 空格 |
| 回到封面 | 暂停后捏合保持约 1.1 秒 | 次按键 | R |

手部追踪依赖 PC OpenXR 运行时提供 XR_EXT_hand_tracking 和手指关节。项目已启用 Standalone Hand Tracking Subsystem。若串流只提供控制器，请使用手柄模式。移动沿用 XR Origin 和桌面 WASD，碰撞调整只覆盖门口短通道。真实头显、双眼画面、串流、控制器绑定和裸手追踪精度仍待设备验证。

## 复现与调节

- 新场景从旧实验室的卡片、XR Rig 和人物出发，复制宿舍的静态高斯和 Hybrid 碰撞。在新场景中关闭与门口短通道重叠的障碍盒，保留地面和周边家具碰撞。菜单 `SplatFX/Phase 4.4/Build Dorm Memory` 重新生成此场景，会替换新场景内的手工调整。
- `DormHandInput.cs` 读取 XR Hands 或手柄数据。在追踪空间计算前挥速度和位移，避免把摇杆移动计为抛出。连续丢失追踪后卡片过渡到视野前方。
- `DormMemory.cs` 负责渐显、持卡、抛出与握拳切换。手势释放有约 0.48 秒的保护期。重新张开后才接受下次捏合或握拳。
- `SplatFXMemoryCardSequence.cs` 与 `SplatFXVideoCard.cs` 通过 waitForTap 开启预览阶段。保持原有 4DGS 资产和 0.5 的归一化捕获时间。视频帧控制粒子颜色，人物从固定快照开始，动作不会逐帧同步。人物腿脚细节受原资产限制。
- `DormMemory.shader` 与 `SplatFXParticleSim.compute` 共用 `MemorySweep.hlsl`。GPU 采样冻结的竖屏裁切区域，沿消散边缘分批放出粒子。快照计数仍有 GPU 到 CPU 的同步读取。
- Unity MCP 可在 Play Mode 执行 `SplatFX.DormMemoryProbe.Begin();`，约 12 秒后查看 `Captures_Phase44/report.txt` 和截图。探针在手势识别输入层注入合成的掌心位置、捏合和握拳状态，另用 EventSystem 做屏幕射线命中验证。演示采用相同的模拟输入，未连接头显，因此不会显示真实追踪手模。

本次 D3D12 编辑器测试通过 15 项新场景检查和 [12 项旧场景回归检查](Captures_Phase44/legacy_report.json)。两份报告均来自桌面 Play Mode。
