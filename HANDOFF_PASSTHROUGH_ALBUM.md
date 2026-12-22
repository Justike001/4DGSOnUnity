# 透视兼容 · 毛玻璃空间相册（2026-12-17）

打开 `Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity`（Build Settings 首场景），进入 Play Mode。初始画面为透明背景（头显上即彩色透视世界），空中浮现毛玻璃相册；打开相册后门框内露出宿舍高斯房间，穿过门框进入宿舍并触发 4DGS 人物。

本次验证截图与报告在 `Captures_Passthrough/`。

## 1. 备份

- 源码整包：`../_AB16_BACKUPS/4DGSTest_pre_PICO_passthrough_20261217_211114`（Assets / Packages / ProjectSettings / 根目录 md，1.5 GB）。
- Git 快照：`e978829`（master），分支 `backup/pre-passthrough-20261217_211114`，标签同名。

## 2. 结论：高斯计算不是 D3D12 专用

- 高斯核心包 `com.frenchtouchfactory.ithaca-4dgs` 本来就走 D3D12 或 Vulkan，且已包含移动端/立体渲染与透明背景合成（`Gaussian4DComposite.shader` 的 alpha 累积、`Gaussian4DSplatRenderer` 的 EyeView / stereo 路径）。排序用的 `SplatUtilities.compute` / `Splat4DUtilities.compute` 用的是 wave 内建函数，Adreno 7xx（Quest 3 / PICO 4 Ultra 同代）支持。
- Android 目标图形 API 原本已是 Vulkan（`ProjectSettings.asset` 的 `15000000i` = Vulkan），Windows 为 D3D12 + D3D11。
- 我们把 Windows 单独临时改为 Vulkan 构建并实际运行：GPU 排序、4DGS 时变计算、快照/粒子自定义 compute、毛玻璃 shader、4DGS 显隐全部通过，alpha 数据与 D3D12 一致（见 `Captures_Passthrough/win_vulkan/report.txt`）。验证后 Windows 图形 API 已恢复为 D3D12 + D3D11。
- 真正的障碍不在 compute：而是 (1) 相机清屏 alpha / URP 透明输出未配置，(2) 相册 shader 在透明背景上不透明，(3) `SpatialAlbum` 在 `Ready` 前没发布 `_AlbumPlane`，新进程/头显上第一段会整屋泄漏，(4) 初始阶段仍让 200 万高斯和 4D 人物占用 GPU。以上已修。

## 3. 改动

| 文件 | 改动 |
|---|---|
| `Assets/Settings/Project Configuration/Quality URP Config.asset` | `m_AllowPostProcessAlphaOutput: 1`（与 Performance 配置一致） |
| `Assets/Settings/Project Configuration/Standalone Preset.asset` / `Android Preset.asset` | `m_IntermediateTextureMode: 1`（Always），保持透明 alpha 经 URP 合成不丢失 |
| `Assets/SplatFX/Album/AlbumGlass.shader` | 重写为毛玻璃：多 tap 模糊视频 + 双尺度霜纹 + 折射扰动 + 冷色玻璃边缘/光晕/进度线；混合改为 `Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha`，alpha 线性累积（旧写法在透明底上 alpha 是 a²） |
| `Assets/SplatFX/Album/SpatialAlbum.cs` | 新增 `glassOpacity`、`passthrough`；`Restart()` 立即写入 `_AlbumPlane`；去掉 `Watch` 分支提前 return 造成的相册/房间全局变量未更新 bug；初始 Watch 阶段用相机 culling mask 剔除 200 万高斯的 `GaussianEnvironment` 层并关闭 4D actor renderer，打开相册时恢复；Android 上自动调用 `SpatialPassthrough.SetEnabled(true)` |
| `Assets/SplatFX/Runtime/SpatialPassthrough.cs` | 新增。反射查找 PICO OpenXR SDK 的 `Unity.XR.OpenXR.Features.PICOSupport.PassthroughFeature`，读取 `IsPassthroughSupported()` 并设置 `EnableVideoSeeThrough = true/false`。没有 PICO SDK 时静默 no-op，不影响 PC/Editor |
| `Assets/SplatFX/Runtime/SplatFXPassthroughProbe.cs` | 新增。带 `-splatfxProbe <dir>` 启动独立播放器或在 Editor 调用 `Begin(dir)`，在 watch/open/room/memory 四个阶段把相机渲染到 RGBA 渲染纹理，输出 alpha 统计、PNG 与 `report.txt` |
| `Assets/SplatFX/Editor/SpatialAlbumBuilder.cs` | 生成场景时设置主相机 `SolidColor`、背景 `(0,0,0,0)`、关闭 HDR/MSAA，并挂上探针 |
| `Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity` | 用 builder 重生成（相机透明背景、探针组件）；并加入 Build Settings 首场景 |
| `HANDOFF_PASSTHROUGH_ALBUM.md`、`Captures_Passthrough/` | 本说明与验证材料 |

`RoomFromFilm.shader` 未改：它在 `_AlbumClock.x > .5` 且 `open < .02` 时剔除全部房间高斯、开门时只保留门洞内高斯，正好符合「相册外是透视世界，门洞内是宿舍」。

## 4. 验证结果

`Captures_Passthrough/report.txt` 汇总；原始报告：
- `editor_d3d12/report.txt`（Unity 6000.6.8f1，Direct3D12，RTX 5080）
- `win_vulkan/report.txt`（独立播放器 `Build/Passthrough_Win64_Vulkan/SpatialAlbum.exe -force-vulkan`）

| 阶段 | D3D12 编辑器 | Vulkan 独立播放器 |
|---|---|---|
| watch 初始（相册悬浮） | alpha0 85.0%，中心 alpha 156，四角 0 | alpha0 85.0%，中心 alpha 157，四角 0 |
| open 开门（门洞见宿舍） | alpha0 80.1%，中心 251，四角 0 | alpha0 80.1%，中心 251，四角 0 |
| room 穿门后 | 满覆盖，alphaFull 92.8% | 满覆盖，alphaFull 92.8% |
| memory 4DGS 显现 | seq=Revealed，opacity=1，particles=0 | 同左 |

- watch 阶段报告显示 `splats=2000000 rendererEnabled=True culled=True actorRendererEnabled=False`：房间缓冲区保留但被相机剔除，不参与排序/绘制；4D actor renderer 关闭。
- `*_over_world.png` 是把 RGBA 截图叠到 `mock_world.jpg` 的透视预览图；原始 `*.png` 保留 alpha 通道。

## 5. PICO 串联步骤

工程已经具备透视渲染与 Vulkan 计算条件；剩下的是把 PICO OpenXR 插件接进来并在设备上验证：

1. `Packages/manifest.json` 加：
   `"com.unity.xr.openxr.picoxr": "https://github.com/Pico-Developer/PICO-Unity-OpenXR-SDK.git"`（v1.4.1，支持 Unity 6；设备系统要求 ≥ 5.13.0）
2. Project Settings → XR Plug-in Management → OpenXR → **Android**:
   - 启用 PICO XR 功能集：`PICO Support`（`com.unity.openxr.feature.pico`）、`PICO OpenXR Features`（`com.unity.openxr.pico.features`）、`OpenXR Passthrough`（`com.pico.openxr.feature.passthrough`，扩展 `XR_FB_passthrough`）以及一个 PICO 手柄 profile（PICO 4 / PICO 4 Ultra / Neo3）。
   - 按 PICO 的校验规则禁用非 PICO 的交互/厂商特性（`MetaQuestFeature`、`OculusTouchControllerProfile`、`MetaQuestTouchPlusControllerProfile`、`MetaHandTrackingAim`、`AndroidXRSupportFeature` 等）。目前 Android 配置还是 Meta Quest/Android XR 那一套，需要切换。
3. Android 已有：Vulkan、ARM64、IL2CPP、min/target SDK 34、线性色彩空间、URP HDR 关闭、`Intermediate Texture: Always`、`Alpha Output` 开启、相机背景 alpha 0。确认 PICO SDK 对 minSdk 的要求。
4. 打包 APK 安装到 PICO。`SpatialAlbum.Start()` 在 Android 上会自动调用 `SpatialPassthrough.SetEnabled(true)`；若类型存在但返回 false，日志会打印 `PICO OpenXR passthrough is not supported...`。透明区域由头显合成器叠加到彩色摄像头画面上，毛玻璃相册浮在真实空间里。
5. **PC 串联彩透（已在 PICO 4 Ultra B3110 / OS 6.3.3 / PICO Connect TMP 20.6.7.10 / USB 上实测）**：
   - PICO Connect TMP 自带 `PicoStreamingXR` OpenXR 运行时（`C:\Program Files\PICO Streaming Service\openxr_runtime_pc\PicoStreamingXRRuntime\picostreaming-openxr.json`），它支持 `XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND`，但在这套版本上头显合成器**不会仅凭 alpha=0 触发 VST 透视**；需要打开 PICO Connect TMP 的 `vstChromaKey`（VST 环境透视 / 色键）才会把背景替换成彩色摄像头画面。
   - `SpatialAlbum.chromaKeyBackground = true`（默认）与 `chromaKeyColor = (1,0,1,0)` 会在 Windows/Editor 下把相机清屏设为洋红；Android 仍保持透明 alpha 路径。
   - PICO Connect TMP 配置（`%APPDATA%\PICO Connect TMP\settings.json`，修改后需重启 PICO Connect TMP 并从**头显以 USB** 重新连接）：
     - `lab.runtime = "openxr"`（ActiveRuntime 指向 `picostreaming-openxr.json`）
     - `lab.developerMode = true`、`lab.alpha = true`（保留 alpha 扩展；此版本单独开 alpha 不足以触发透视）
     - `lab.vstChromaKey = { "enabled": true, "algorithm": 3, "keyColor": [1,0,1], "similarity": 0.38, "smoothness": 0.16, "spill": 1.0, "saturationGuard": 0.35, "svWeight": 0.45, "transparency": 1.0, "historyColors": [] }`
     - `game.resolution = "ultra"`、`game.codec = "hevc"`、`game.autoBitrate = false`、`game.bitrate.ultra = 150`、`game.sharpenRate = 0`（高分辨率 + 关闭锐化 + 高码率可显著减轻 4:2:0 视频色度压缩导致的洋红泛边）
   - 启动 `ITHACA_SpatialAlbum.unity` Play Mode（OpenXR 在 Editor 中直接使用 PICO OpenXR 运行时；需在头显 PICO Connect 里以 USB 连接，无线桌面串流不会自动切到 VR）。背景为真实彩色环境、相册悬浮其上；剩余轻微洋红边来自色键 + 视频色度压缩，继续压可微调 `similarity`/`smoothness`，过大可能抠掉相册内容。
   - 若要恢复 SteamVR：运行 `C:\Program Files\PICO Streaming Service\openxr_runtime_pc\PicoStreamingXRRuntime\change_runtime_to_steamvr.bat`（或 PICO Connect 的运行时选项切回 SteamVR）。
   - 备注：Unity Console/视频解码可能出现 `WindowsVideoMedia error 0xc00d4a3e`（`dorm_32.mp4` H.264 时间戳），不影响播放与透视；`HANDOFF_PASSTHROUGH_VST.md` 记录本次实测。

## 6. 注意事项与后续

- **真机未验证项**：PICO SDK 安装、Android 打包、PICO OpenXR 特性配置、`EnableVideoSeeThrough` 实机效果、双眼立体（PICO 上 Android OpenXR 当前是 SinglePassInstanced；房间用的是 3D `GaussianSplatRenderer`，其 `GaussianSplatURPFeature` 没有独立双眼路径，可能双眼画面相同/缺少视差；初始相册阶段相机剔除了房间，不受影响；后续可切 MultiPass 或改用 4D 路径渲染房间）。
- **性能**：房间高斯 200 万，4D 人物约 98 万。参考包 README：Quest 3（Adreno 740）约 19.8 万高斯/72fps，PICO 4 Ultra 同代芯片，200 万高斯实时会明显吃紧。初始 watch 已剔除房间并关闭人物 renderer；开门后仍会排序 200 万高斯。建议后续做降采样资产、`m_SortNthFrame > 1`、`stereoResolutionScale < 1` 或只在门洞内可见时先加载低精度代理。
- 视频 `Assets/Video/dorm_32.mp4` 在 Android 上走 VideoPlayer 硬解，未实机验证；PC（D3D12/Vulkan）均正常。
- 本次没有修改 `EditorBuildSettings` 里其他场景；其他并行产生的 `ITHACA_AlbumPortal.unity` / `Assets/SplatFX/Portal` 场景不在本次改动与验证范围内。
