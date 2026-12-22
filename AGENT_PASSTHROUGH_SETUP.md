# Agent 现场配置指南 · PICO PC 串联彩色透视 + 手部洋红透视

> 给另一台机器上的 agent 用。先读本文，再检查本机实际路径/硬件，最后修改本机配置。
> 主场景：`Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity`（Build Settings 第一个场景）。
> 目标：Unity PC 渲染 → PICO Connect TMP USB 串联 → 头显上环境是彩色 VST 透视，宿舍 3DGS 内只有手部通过洋红剪影透出真实手。

## 0. 最终目标状态（TL;DR）

- **OpenXR 运行时**：PICO 自带 `PicoStreamingXR`，**不是 SteamVR**。
- **PICO Connect TMP**：
  - `lab.runtime = "openxr"`
  - `lab.developerMode = true`
  - `lab.alpha = true`
  - `lab.depth = false`
  - `lab.vstChromaKey.enabled = true`，洋红色 `[1,0,1]`
  - `similarity 0.38 / smoothness 0.16 / spill 1.0 / algorithm 3 / saturationGuard 0.35 / svWeight 0.45 / transparency 1.0`
  - 串流：优先 `resolution = "ultra"`（超清，源 2592×2592，每眼有效 1296×1296），`codec = "hevc"`，`sharpenRate = 0`，`autoBitrate = false`，`bitrate[resolution] = 150`（按本机 GPU 选档，见 §2）
  - 如测试**手部透视**：`game.handTracking = true`（PICO Connect 的“手势追踪”开）
- **Unity**：直接 Play `ITHACA_SpatialAlbum.unity`。相机背景/色键已由 `SpatialAlbum.chromaKeyBackground` + `chromaKeyColor=(1,0,1,0)` 在运行时处理，手部剪影由 `ChromaHandMask` 自动处理，**不需要改场景或拖引用**。
- **连接**：必须 **USB 3.0 有线** 串联，头显停在 `StreamingGameActivity`；无线桌面串流不算 VR 串流。

---

## 1. 先探查本机环境（不要直接照搬路径）

在 Windows PowerShell 中查：

```powershell
# Unity 版本/工程
Get-Content ProjectSettings\ProjectVersion.txt

# 显卡和驱动（决定分辨率/编码档位）
Get-CimInstance Win32_VideoController | Select-Object Name,DriverVersion

# 当前 PICO 相关进程与安装路径
Get-CimInstance Win32_Process |
  Where-Object { $_.Name -match 'PICO|Streaming' } |
  Select-Object Name,ExecutablePath | Format-Table -AutoSize

# OpenXR 当前 ActiveRuntime（关键）
Get-ItemProperty 'HKLM:\SOFTWARE\Khronos\OpenXR\1' ActiveRuntime |
  Select-Object -ExpandProperty ActiveRuntime

# PICO Connect TMP 的配置和日志目录
$cfg = Join-Path $env:APPDATA 'PICO Connect TMP\settings.json'
$log = Join-Path $env:APPDATA 'PICO Connect TMP\logs'
Write-Output $cfg; Test-Path $cfg; Write-Output $log
```

另外建议查：

```powershell
# PICO Streaming Service 安装位置（第二台机器不一定在 C:\Program Files）
Get-ChildItem 'C:\Program Files\PICO Streaming Service' -ErrorAction SilentlyContinue
Get-ChildItem 'C:\ProgramData\PICO Connect\logs' -ErrorAction SilentlyContinue
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'PICO Connect\logs') -ErrorAction SilentlyContinue
```

要点：

- 正确运行时路径必须指向类似：
  `...\PICO Streaming Service\openxr_runtime_pc\PicoStreamingXRRuntime\picostreaming-openxr.json`
  而不是 SteamVR 的 `steamxr_win64.json`。
- 参考机：PICO 4 Ultra（B3110，PICO OS 6.3.3）、PICO Connect TMP 20.6.7.10、PICOSXR 2.5.6.7、RTX 5080、USB 3.0。
- 参考机 PICO Connect TMP 安装在 `D:\PicoConnect\PICO Connect TMP\PICO Connect TMP.exe`；其它机器通常可能在其他盘或 `C:\Program Files`。
- 若第二台机器没有 `PICO Connect TMP` 或版本过旧，先安装/升级到同一 20.6.7.10 或更新版本，再继续。

---

## 2. 按本机硬件选择串流档位

参考机实测结论：**洋红泛边主要来自 4:2:0 色度压缩 + 锐化**，不是色键容差本身；所以要在本机性能允许范围内尽量选高分辨率 + HEVC + 关锐化。

| 本机 GPU 级别 | 建议 `resolution` | 码率 | 说明 |
|---|---|---|---|
| RTX 3090/4080/4090/5080/5090、RX 6950 XT/7900 XT 等高端 | `ultra`（超清） | 150 Mbps | 参考机档位，泛边最少 |
| RTX 3070/4070、RX 6800 XT/7800 XT 等中高端 | 先试 `ultra`；若掉帧/延迟大再退 `hd`（高清） | `ultra` 150 / `hd` 100 | 退 `hd` 后泛边会比 `ultra` 略重，手部 `chromaHandInsetMillimetres` 可加到 2.5–3 |
| RTX 2070/RX 5700 XT 级别 | `sd`（标清） | 60 Mbps | 仅功能验证，泛边会明显更重，不建议作为最终画质 |
| 集成显卡/低于最低要求 | 不支持 | — | 不要强行上 ultra，会卡顿/连接不稳；需换机器 |

统一要求：

- `codec = "hevc"`（H.265）；GPU 不支持 HEVC 时只能临时用 `avc`，但 4:2:0/H.264 泛边更明显。
- `bitDepth = 8`
- `autoBitrate = false`
- `sharpenRate = 0`（关键；不要用默认 75）
- `frameBuffer = true`
- `superResolution = false`
- `asw = false`
- `bitrate` 中对应档位设为上表值（参考机 `ultra=150`）。USB 3.0 才用 150 Mbps。
- 如果 PICO Connect 日志显示 USB 2.0/带宽异常或连接不稳定，降低到 `hd` + 100 或 `sd` + 60，并记录。

Unity 侧无需按 GPU 改画质设置，只要确保 OpenXR 运行时是 PICO、场景可正常运行。参考机 Windows 图形 API 为 D3D12（Vulkan 也曾验证可用），不要改成奇怪的图形后端。

---

## 3. 修改 PICO Connect TMP 配置

**先完全退出 PICO Connect TMP，再改 JSON**（避免程序退出时把旧配置写回覆盖）。

```powershell
# 1) 备份
$cfg = Join-Path $env:APPDATA 'PICO Connect TMP\settings.json'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
Copy-Item $cfg "$cfg.bak-$stamp"

# 2) 完全退出 PICO Connect TMP（托盘也退掉；确认没有进程）
Get-Process 'PICO Connect TMP' -ErrorAction SilentlyContinue |
  Stop-Process -Force
Start-Sleep -Seconds 2
Get-Process 'PICO Connect TMP' -ErrorAction SilentlyContinue
```

然后用脚本合并修改（**保留原有所有键**，不要整文件替换；`bitrate` 也只改对应档位）：

```powershell
python - <<'PY'
import json, os, pathlib
p = pathlib.Path(os.environ['APPDATA']) / 'PICO Connect TMP' / 'settings.json'
d = json.loads(p.read_text(encoding='utf-8'))

g = d.setdefault('game', {})
lab = d.setdefault('lab', {})

# ==== 按 §2 的本机硬件决定这两项 ====
resolution = 'ultra'          # ultra / hd / sd
bitrate_map = {'ultra': 150, 'hd': 100, 'sd': 60}
bitrate = bitrate_map[resolution]

g['resolution'] = resolution
g['autoBitrate'] = False
g['bitrate'] = dict(g.get('bitrate', {}), **{resolution: bitrate})
g['codec'] = 'hevc'
g['bitDepth'] = 8
g['sharpenRate'] = 0
g['frameBuffer'] = True
g['superResolution'] = False
g['asw'] = False
g['handTracking'] = True      # 手部透视需要裸手追踪；若本机由其它输入提供手追可再确认

lab['runtime'] = 'openxr'
lab['developerMode'] = True
lab['alpha'] = True
lab['depth'] = False
lab['vstChromaKey'] = {
    'enabled': True,
    'algorithm': 3,
    'keyColor': [1, 0, 1],
    'similarity': 0.38,
    'smoothness': 0.16,
    'spill': 1.0,
    'saturationGuard': 0.35,
    'svWeight': 0.45,
    'transparency': 1.0,
    'historyColors': []
}

p.write_text(json.dumps(d, ensure_ascii=False, indent='\t'), encoding='utf-8')
print('updated', p, 'resolution=', resolution, 'bitrate=', bitrate)
PY
```

参数解释/边界：

- `lab.alpha = true`：保持开启（参考机验证配置）；但在这套版本上**单独 alpha 不会触发 VST 透视**，真正让背景变成摄像头画面的是 `vstChromaKey`。
- `lab.depth = false`：不需要 depth 通道。
- `lab.vstChromaKey.similarity/smoothness` **不要超过 0.38 / 0.16**：参考机实测这是安全上限，再高会开始把相册/粉色画面也抠掉；`spill=1.0` 已最大。
- 如果本机 GPU 只能选 `hd`/`sd`，色键参数仍保持这套；不要为补偿低分辨率而继续提高容差，否则内容会被抠掉。
- `lab.runtime='openxr'`：PICO Connect 启动后应把 ActiveRuntime 指向 `picostreaming-openxr.json`。若启动后注册表仍是 SteamVR，需在 PICO Connect TMP 里切换运行时，或手动把 ActiveRuntime 指到实际的 `picostreaming-openxr.json`（先找对本机 PICO Streaming Service 安装路径）。

---

## 4. 重启、USB 重连与验证

1. 重新启动 `PICO Connect TMP.exe`（用本机实际路径）。
2. 此时连接会断开，**请人工在头显 PICO Connect 里用 USB 重新连接电脑**（这个步骤 agent 无法完全代替，需提示现场用户操作）。
3. 确认连接成功：

```powershell
# 进程和运行时
Get-CimInstance Win32_Process | Where-Object { $_.Name -match 'PICO|Streaming' } |
  Select-Object Name,ExecutablePath | Format-Table -AutoSize
Get-ItemProperty 'HKLM:\SOFTWARE\Khronos\OpenXR\1' ActiveRuntime

# 配置日志（确认 vstChromaKey 新参数已下发）
$logDir = Join-Path $env:APPDATA 'PICO Connect TMP\logs'
Select-String -Path (Join-Path $logDir 'pico_connect_sdk.log') -Pattern 'vstChromaKey' |
  Select-Object -Last 2

# Streaming Service 日志（不同版本可能在以下任一路径）
$pssCandidates = @(
  (Join-Path $env:LOCALAPPDATA 'PICO Connect\logs\ps_server\ps_service.log'),
  'C:\ProgramData\PICO Connect\logs\ps_server\ps_service.log'
)
$pssCandidates | Where-Object { Test-Path $_ } | ForEach-Object {
  Select-String -Path $_ -Pattern 'StartSteamVRStreaming|vstChromaKey|usb_type|StreamingGameActivity' |
    Select-Object -Last 10
}

# 头显前台 Activity（adb 可用时）
# 期望包含：com.picoxr.streaming.deviceservice.StreamingGameActivity
adb shell "dumpsys window | grep -iE 'mCurrentFocus|mFocusedApp'"
```

期望日志/状态：

- `ActiveRuntime` = `...\PicoStreamingXRRuntime\picostreaming-openxr.json`
- 连接日志出现 `USB_stream_success`、`usb_type: USB 3.0`
- PSS 出现 `StartSteamVRStreaming: (2592, 2592), alpha_extension= 1`（`ultra` 时；`hd`/`sd` 数字会不同）
- `video_source_win.cpp ... src(2592,2592), effective(1296,1296) ... sharpening= 0, alpha 1`（`ultra` 时）
- `vstChromaKey` 参数为 `similarity 0.38 / smoothness 0.16 / spill 1.0 / keyColor [1,0,1]`
- 头显 `StreamingGameActivity` 在前台；Unity 里 XR 已激活（`XRSettings.isDeviceActive`）

Unity 现场验证：

1. 打开 `Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity`，进入 Play Mode。
2. 初始门外/相册阶段：背景应是真实彩色环境（不是黑色、不是洋红纯色），相册悬浮。
3. 穿过门进入宿舍：3DGS 宿舍覆盖环境；双手应显示真实手部（Console 出现 `[SplatFX] Chroma hand mask ON (2 hands, inset 2 mm)`）；按 Home 回相册出现 `OFF`。
4. 手边缘若有轻微洋红/真实背景细边：把 `Spatial Album` 的 `Chroma Hand Inset Millimetres` 调到 `2.5–3`；若手被切得太细，降到 `1–1.5`。
5. 已知无害警告：`WindowsVideoMedia error 0xc00d4a3e`（`dorm_32.mp4` H.264 时间戳）不影响透视。

---

## 5. 常见问题定位

| 现象 | 首先检查 |
|---|---|
| 背景是纯洋红 | OpenXR ActiveRuntime 是否仍为 SteamVR；PICO Connect 是否 `vstChromaKey.enabled=true`；是否 USB VR 串流（非无线桌面） |
| 背景黑色 | `vstChromaKey.enabled` 是否被关；Unity 是否没运行/相机清屏没生效；PICO Connect 参数是否被重启覆盖 |
| 背景彩色但泛洋红边很重 | 是否退回 `sd`/`avc`/`sharpenRate 75`；把串流改为 `ultra`/`hd` + `hevc` + `sharpenRate 0`，保持 `0.38/0.16/1.0`；不要上调容差 |
| 手是纯洋红，没变成真实手 | 是否没进入房间阶段（只在 `inside`/Explore/Memory 生效）；PICO Connect 手势追踪是否开；Unity 是否编译了新 shader/脚本；Console 是否出现 `Chroma hand mask ON` |
| 手边缘露真实房间 / 有细洋红边 | 增大 `chromaHandInsetMillimetres`（2.5–3）；确认 `sharpenRate=0` 与 HEVC |
| 手看起来被切细 | 减小 `chromaHandInsetMillimetres`（0–1.5） |
| 只有一只/没有手模 | 检查 PICO Connect `game.handTracking` / UI 手势追踪；`XRHandMeshController` 是否隐藏渲染器 |
| Unity 找不到/连不上 XR | 关闭 SteamVR；确认 ActiveRuntime 是 PICO；重启 Unity 让它重新加载 OpenXR 运行时 |

回滚：

- 恢复 PICO Connect 配置：把 `%APPDATA%\PICO Connect TMP\settings.json.bak-<timestamp>` 覆盖回 `settings.json`，完全退出并重启 PICO Connect TMP，再 USB 重连。
- 恢复 SteamVR 运行时：运行本机 PICO Streaming Service 目录下 `openxr_runtime_pc\PicoStreamingXRRuntime\change_runtime_to_steamvr.bat`，或 PICO Connect 设置切回 SteamVR；SteamVR 下本场景只会看到洋红清屏，不走这套 VST 方案。

---

## 6. 参考文档 / 数据来源

- 完整历史与实测记录：`HANDOFF_PASSTHROUGH_VST.md`（本机 PICO Connect TMP 参数、日志、恢复方法）
- 透视相册与 PC 串联说明：`HANDOFF_PASSTHROUGH_ALBUM.md`
- 手部洋红剪影与历史色键调参记录：`HANDOFF_CHROMA_HANDS.md`
- 参考机已实测接受的色键档位：`similarity 0.38 / smoothness 0.16 / spill 1.0 / algorithm 3`，`ultra/HEVC/150 Mbps/sharpen 0`；剩余轻微洋红边接近 HEVC 4:2:0 压缩下限，别再上调容差。
