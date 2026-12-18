# 空间相册与宿舍入口

[23 秒无字幕演示](AlbumPortal.mp4) · [相册](album.png) · [开门](split.png) · [正面](gate.png) · [侧面](angle.png) · [穿门后](entered.png)

打开 `Assets/SplatFX/Scenes/ITHACA_AlbumPortal.unity`，在 Unity 里进入 Play Mode。相册和门是运行时创建的世界空间物体。原来的 `ITHACA_SpatialAlbum` 和 `ITHACA_DormMemory` 都保留，启动场景顺序没有改变。

## 交互

| 阶段 | XR 操作 | 桌面操作 |
| --- | --- | --- |
| 空间相册 | 面向画面中间，拇指与食指捏合一次，或按扳机 | 点击画面，或按空格 |
| 视频控制 | 对准左下角小图标捏合 | 点击左下角暂停或播放 |
| 开门后 | 可先侧移看视差，再从门框内走过去。也可使用现有 XR 移动控制 | 按 A、D 观察，W 走进门，右键拖动转头 |
| 进入宿舍 | 环视后转回过道 | 环视或等约 7 秒，也可按空格跳过等待 |
| 舍友卡片 | 食指触碰或对准捏合。松开再捏合或前抛，人物出现后握拳暂停或继续 | 点击或按空格进入预览，再按空格释放。人物出现后空格暂停或继续 |
| 回到相册 | — | Home。R 只重置屋内的舍友卡片 |

相册播放 `Assets/Video/dorm_32.mp4`，静音预览开头的宿舍段。Inspector 中将 Album Portal 的 Preview Seconds 设为 0 可播放完整素材。画面和门框没有叙事字幕。图层只在边缘用原片的模糊采样模拟磨砂折射，不读取现实摄像头画面。

## 空间行为

相册默认放在出生点前方 1.92 米，视频保持 16:9。触发后用约 1.58 秒展开，形成宽 1.22 米、高 2.27 米的入口。打开后门的位置固定。左移、右移时能看到宿舍里不同角度的床架、窗户和行李。

门内是现有 atlas_dorm 的实时静态高斯渲染。PortalRoom 在高斯椭圆片元上按视线和门平面的交点裁剪，不需要第二台宿舍相机。越过门槛时撤销裁剪并接通原宿舍碰撞。判定要求头部路径与门平面的交点落在门框以内。没有真实房间网格或自动避障，门的位置不代表现实中的通道。进入宿舍后是单向沉浸模式，需要回到起点可按 Home。

面板播放时，主相机剔除宿舍层。进入屋内并结束环视前，4DGS 人物暂停排序和绘制，保留缓冲区以便揭示时使用。

## 渲染与接入

- 新增的入口脚本与两份着色器在 `Assets/SplatFX/Portal/`，生成器在 `Assets/SplatFX/Editor/AlbumPortalBuilder.cs`。菜单 `SplatFX/Spatial Album/Build walk-through portal` 从 DormMemory 重新生成独立场景，会替换此场景中的手工修改。
- 使用现有的 `SplatFX.SpatialPassthrough` 接口请求透视。相机清屏色透明，门外保留透明区域。只有运行时支持并成功合成现实层时才能看到真实环境。桌面预览的黑色部分是透明背景。PC 串流下的实际透视、双眼一致性和手指识别仍需头显验证。
- 录制和验证均在桌面 Play Mode 进行，测试脚本调用开门与释放事件，并移动实际 CharacterController。录屏中没有模拟或合成真实透视画面。

## 验证

查看 [穿门检查](checks.txt) 和 [录制时间线](timeline.txt)。edgeA 为画面左右两端各 10% 区域的平均透明度通道值，取值范围 0 到 255。正面与侧移时两边都应为 0。靠近门框后，门内宿舍自然占满视野。outside 表示从门旁越过同一平面，此时应保持 Gate。

如需重录，在工程根目录运行 `python -X utf8 Captures_AlbumPortal/Source/check.py --prepare`。打开独立入口场景，在桌面 Play Mode 下通过 Unity MCP 的 `script_eval` 执行文件 `Temp/PortalAll.cs`。待本次 `Temp/GateReel/result.txt` 写入后运行 `python -X utf8 Captures_AlbumPortal/Source/check.py`。脚本使用 FFmpeg 覆盖本目录同名测试输出。录屏输出为静音 H.264，1600 × 900，30 fps。
