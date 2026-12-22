# PICO PC 串联彩透 · VST 色键模式（2026-12-22）

> 换机器测试请先读 `AGENT_PASSTHROUGH_SETUP.md`：面向 agent 的本机探测、硬件分档、配置与验证清单。

配合 `ITHACA_SpatialAlbum.unity`（Build Settings 首场景）使用。目标是 PC 端 D3D12/Unity 渲染 + PICO Connect USB 串联 + 彩色透视背景 + 空中毛玻璃空间相册。

## 已实测结论

设备：PICO 4 Ultra（B3110，Android 16 / PICO OS 6.3.3）、PICO Connect TMP 20.6.7.10（PC）、USB 3.0、OpenXR 运行时 `PicoStreamingXR`（`PICOSXR 2.5.6.7`）。

- `SpatialAlbum` 的透明 alpha 清屏（`RGBA(0,0,0,0)`）能正常进入视频链路（`alpha_extension=true`、`video_process ... alpha_channel: 1`、`PICO Streaming Service` 打包 alpha 视图），但在这套 PICO Connect / 头显版本上**单独 alpha 不会让头显合成 VST 彩色透视**（背景仍是黑的）。
- 打开 PICO Connect TMP 的 `lab.vstChromaKey`（“VST 环境透视模式”）后，背景被替换为头显彩色摄像头画面，相册悬浮在真实环境里；`alpha` 扩展保持开启。
- 洋红泛边来源：色键半透明边缘 + 视频 4:2:0 色度子采样/压缩 + 锐化。将串流调到 `ultra`（源 2592×2592，每眼有效 1296×1296）+ `hevc` + 150 Mbps + `sharpenRate 0`，并把 `spill` 设为 1.0、`similarity` 0.34→0.38、`smoothness` 0.14→0.16 后明显减轻（最终微调以现场头显观感为准；过大的容差会吃掉相册里的粉色内容）。

## Unity 端开关

`SpatialAlbum.cs` / `AlbumPortal.cs` 新增：

- `chromaKeyBackground`（默认 `true`）：非 Android 平台（Editor / Windows Player）启动时把相机清屏设为 `chromaKeyColor`；Android 继续使用透明 alpha + `SpatialPassthrough`（PICO OpenXR SDK）。
- `chromaKeyColor`（默认 `new Color(1,0,1,0)`，洋红）：必须与 PICO Connect 的 `vstChromaKey.keyColor` 一致。
- `SpatialAlbumBuilder` / `AlbumPortalBuilder` 生成场景时写入上述字段；场景相机本身仍保存透明清屏，`chromaKeyBackground` 在运行时生效。
- 因此直接进入 `ITHACA_SpatialAlbum.unity` Play Mode 或运行 Windows Player，无需再手动改相机背景。

## PICO Connect TMP 配置

修改 `%APPDATA%\PICO Connect TMP\settings.json`（改前备份；修改后完全退出并重启 `PICO Connect TMP.exe`），关键项：

```json
{
  "game": {
    "resolution": "ultra",
    "autoBitrate": false,
    "codec": "hevc",
    "bitDepth": 8,
    "sharpenRate": 0,
    "frameBuffer": true,
    "superResolution": false,
    "asw": false,
    "bitrate": { "ultra": 150 }
  },
  "lab": {
    "runtime": "openxr",
    "developerMode": true,
    "alpha": true,
    "depth": false,
    "vstChromaKey": {
      "enabled": true,
      "algorithm": 3,
      "keyColor": [1, 0, 1],
      "similarity": 0.38,
      "smoothness": 0.16,
      "spill": 1.0,
      "saturationGuard": 0.35,
      "svWeight": 0.45,
      "transparency": 1.0,
      "historyColors": []
    }
  }
}
```

注意：

1. `lab.runtime = "openxr"` 让 PICO Connect 把 OpenXR ActiveRuntime 指向
   `C:\Program Files\PICO Streaming Service\openxr_runtime_pc\PicoStreamingXRRuntime\picostreaming-openxr.json`
   （PICO Connect 日志 `default xr runtime: openxr` / `register openxr runtime through streaming service`）。
2. 重启 PICO Connect TMP 后连接会断开；需要在**头显 PICO Connect 里用 USB 重新连接**（日志 `USB_stream_success`、`usb_type: USB 3.0`）。本次测试中无线桌面串流（`wireless` / `usb_type: N/A`）没有自动切到 `StreamingGameActivity`，USB 可以。
3. 启动 Unity Play Mode 后，PICO Streaming Service 日志应出现：
   - `UpdateOpenXrAppEvent ... app_name: "4DGSTest"` / `content_type: kStreamingContentSteamVRApp`
   - `StartSteamVRStreaming: (2592, 2592), alpha_extension= 1`
   - `video_source_win.cpp ... src(2592,2592), effective(1296,1296) ... sharpening= 0, alpha 1`
   - `vstChromaKey` 参数与上面一致
   - 头显当前 Activity 为 `com.picoxr.streaming.deviceservice.StreamingGameActivity`。
4. 恢复 SteamVR 运行时：`C:\Program Files\PICO Streaming Service\openxr_runtime_pc\PicoStreamingXRRuntime\change_runtime_to_steamvr.bat`，或在 PICO Connect 的 OpenXR 运行时设置中切回 SteamVR；SteamVR 路径不走本 VST 色键方案（场景会显示洋红清屏）。
5. `WindowsVideoMedia error 0xc00d4a3e`（`dorm_32.mp4`）是 Media Foundation 对 H.264 时间戳的警告，Play Mode 仍可播放，与透视无关。

## 验证清单

- [x] 设备 USB 串联 + `StreamingGameActivity` 前台
- [x] `SpatialAlbum` Play Mode，XR 激活（`1920/2592` 双眼纹理）
- [x] 背景彩色透视，相册悬浮
- [x] `ultra` / `hevc` / 150 Mbps / `sharpenRate 0` 后洋红泛边明显减轻
- [x] 0.38 / 0.16 最终微调：泛边进一步减轻，相册内容完好；用户接受剩余轻微洋红边（判定已接近当前串流压缩下限，不再上调容差）
- [ ] Android APK + PICO OpenXR SDK 设备端验证（未安装 SDK、未打包）
