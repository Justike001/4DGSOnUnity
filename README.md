# 4DGS on Unity · 空间相册与宿舍漫游

一个基于 **Unity 6（6000.6.8f1）+ URP + XR** 的 4D Gaussian Splatting（4DGS）实验工程：在 XR/桌面环境下播放 3DGS 重建的宿舍房间与 4DGS 人物，并通过「空间相册 → 门框 → 穿门进入宿舍」的方式在沉浸式空间与彩色透视（Passthrough）之间切换。

Gaussian Splatting 渲染核心来自 [`com.frenchtouchfactory.ithaca-4dgs`](Packages/com.frenchtouchfactory.ithaca-4dgs)（[ithaca-4dgs-unity](https://github.com/frenchtouchXR/ithaca-4dgs-unity)，MIT，fork 自 aras-p/UnityGaussianSplatting）。

## 主要内容

- **空间相册 / 入口门 Portal**（`Assets/SplatFX/Portal/`、`Editor/AlbumPortalBuilder.cs`）
  - 世界空间中的毛玻璃相册播放宿舍预览视频，捏合 / 点击后展开成一扇门（约 1.58 s 展开，门框 1.22 m × 2.27 m）。
  - 门内是现有 `atlas_dorm` 静态 3DGS 渲染，`PortalRoom.shader` 按视线与门平面交点裁剪，不需第二台相机；侧移有视差，越过门槛后撤销裁剪并接通宿舍碰撞。
  - 进入宿舍后触发 4DGS 舍友卡片与揭示动效；毛玻璃折射 `PortalGlass.shader`。
  - 演示与说明见 [`Captures_AlbumPortal/README.md`](Captures_AlbumPortal/README.md)。
- **透视（Passthrough）毛玻璃空间相册**（`Assets/SplatFX/Album/`、`Runtime/SpatialPassthrough.cs`）
  - 相机透明清屏 + URP Alpha 输出，桌面透明背景，在支持透视的运行时可合成真实环境。
  - **PICO PC 串联 VST 色键模式**：`SpatialAlbum.chromaKeyBackground`（默认开启）与 `chromaKeyColor`（默认洋红 `1,0,1,0`）会在非 Android 平台把相机清屏临时设为色键色，配合 PICO Connect TMP 的 `vstChromaKey` 将背景替换为头显彩色透视；Android 仍走透明 alpha + `SpatialPassthrough`。PICO Connect 参数见 `HANDOFF_PASSTHROUGH_ALBUM.md` 与 `HANDOFF_PASSTHROUGH_VST.md`；换机器部署让 agent 读 `AGENT_PASSTHROUGH_SETUP.md`；手部房间内洋红剪影见 `HANDOFF_CHROMA_HANDS.md`。
  - `SplatFXPassthroughProbe` 可离屏渲染四阶段 RGBA 截图与 alpha 统计报告（`Captures_Passthrough/`）。
- **4DGS 视觉实验**：时变高斯、粒子桥接、位置场、径向揭示、形变等（`Assets/SplatFX/Shaders/`、`Runtime/`、`Scenes/SplatFX_*`）。
- **XR 交互**：OpenXR / XR Interaction Toolkit，手柄、手势与桌面键鼠两套操作；含 PICO 4 Ultra / Quest 桌面与真机接入说明。

## 快速开始

1. 用 **Unity 6000.6.8f1**（Unity 6.1）打开工程根目录，等待包导入。
2. 主场景：
   - `Assets/SplatFX/Scenes/ITHACA_AlbumPortal.unity` — 空间相册 → 穿门进入宿舍（最新入口）
   - `Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity` — 透视毛玻璃相册（Build Settings 首场景）
   - `Assets/SplatFX/Scenes/ITHACA_DormMemory.unity` — 宿舍记忆 / 4DGS 人物
   - `Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity` — PCVR 实验场
   - `Assets/SplatFX/Scenes/SplatFX_*.unity` — 4DGS 着色器与粒子实验室
3. 进入 Play Mode：
   - 桌面：点击 / 空格捏合，A、D 侧移观察视差，W 穿门，右键拖动转头，Home 回相册。
   - XR：捏合或扳机确认，摇杆移动（详见场景对应的 HANDOFF 文档）。

> 操作细节、阶段验收与设计取舍见根目录各 `HANDOFF_*.md` 与 `Captures_*/README.md`、`report.txt`。

## 目录结构

| 路径 | 说明 |
| --- | --- |
| `Assets/SplatFX/` | 本项目全部自研代码：Album / Portal / Runtime / Shaders / Editor / Scenes / Phase42-43 资源 |
| `Packages/com.frenchtouchfactory.ithaca-4dgs/` | 4DGS 渲染与导入本地包（MIT） |
| `Assets/AB16_Phase*` | 高斯场景源资源、场景、生成器与验证截图 |
| `Assets/3DGSRoom/`、`Assets/Video/` | 宿舍参考帧与预览视频 |
| `Captures_*` | 各阶段录屏、截图、检查报告与复现脚本 |
| `HANDOFF_*.md` | 阶段交接说明（改动、验证方法、遗留事项） |

## 关于数据文件

为了保持仓库体积可控，`.gitignore` 排除了以下**可再生的重型高斯数据**（每份数百 MB 至 GB 级）：

- `*.ply`、`*.spz`、`*.ftgs` 源数据
- `*_pos/_oth/_shs/_col/_tmp.bytes` 等导入器展开的 GPU 载荷
- `Library/`、`Temp/`、`Build/`、`Logs/`、`UserSettings/`、`*.csproj` 等 Unity 生成物

克隆后场景、脚本、着色器和生成器都完整可用；但播放宿舍 3DGS 与 4DGS 内容需要自备对应的 PLY/SPZ 数据，放到 `Assets/AB16_Phase63/GaussianAssets/AtlasDorm/`、`Assets/AB16_Phase6/GaussianAssets/` 等目录，并用工程内的导入器（`SplatFX` 菜单）重新展开为 `.bytes`。

## 许可与致谢

- `Packages/com.frenchtouchfactory.ithaca-4dgs`：MIT，French Touch Factory / ITHACA（fork 自 aras-p/UnityGaussianSplatting）。
- XR Interaction Toolkit Samples、TextMesh Pro 等随 Unity 分发的示例资源遵循各自许可。
