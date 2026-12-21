# Phase 4.8 · 从相册走进宿舍

[38 秒无字幕演示](Captures_Phase48/SpatialMotion.mp4) · [轻捏](Captures_Phase48/p7.png) · [长捏](Captures_Phase48/hold8.png) · [分区显现](Captures_Phase48/p12.png) · [六处循环接缝](Captures_Phase48/loops.png)

场景沿用 `Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity`。演示在 Windows D3D12 编辑器中录制，使用模拟手势，1080p、30 fps、静音。门外黑色区域对应透明背景。PICO 实机透视、双眼视差、裸手跟踪和帧率尚未验证。

## 操作

| 片中时间 | 体验 | 桌面复现 |
| --- | --- | --- |
| 0–5 秒 | 对准相册捏合，接触点出现折射波纹。长捏停在窥窗，移动手可调整开口位置。松开后落成门框。 | 点击主画面，或按住空格再松开 |
| 5–14 秒 | 侧移观察门内视差，从门内走进宿舍。环视后在空处捏合，唤出左侧相册。 | WASD 移动，右键拖动视角，Tab 唤出或收起 |
| 15–21 秒 | 切到第二项舍友竖屏视频。轻捏后粒子从人物区域沿弧线分批抽离，重新排列成人物。相册留在原位继续播放。 | 右方向键选片，轻按空格 |
| 21–24 秒 | 握拳暂停，再次握拳继续。 | 先 Tab 收起相册，再按空格切换播放 |
| 24–31 秒 | 再次对准竖屏视频长捏约 1.24 秒，出现约 30% 大小的粒子人像。移动手可牵引，松开后从当前位置展开，最终回到固定的 4DGS 锚点。 | 选中视频后按住空格，再松开。空间牵引需要手部或手柄位置输入 |
| 31–38 秒 | 对准空处捏合收起相册，观察人物连续循环。 | Tab 收起，Home 返回门外 |

## 实现边界

- 相册的浏览方式、8 项媒体和室内相册流程保留。没有恢复旧卡片、常驻徽标或叙事字幕。光圈的画面和高斯裁切共用同一组世界空间尺寸。透视和高斯渲染器仍使用原工程接口。
- 粒子从实际视频帧取初始色，再向目标高斯快照的颜色过渡。GPU 保留原始 RGB，绘制时采用与人物合成一致的颜色空间转换。过渡中的透明度、运动拖尾和遮挡会影响最终屏幕颜色。
- 视频变门时，光圈外侧多渲染一小段门后空间，过渡区可以透出真实视差。人物显现时，粒子模拟和 4DGS 的视图计算共用 PortraitFlow.hlsl 中的时间函数。SplatFXPortrait.compute 只在显现阶段调节每个高斯的帧内透明度。局部淡入与对应粒子淡出同步，完成后不再调度该计算。
- 起点参考当前人物资产的局部坐标与竖幅裁剪。没有逐帧自动分割或从视频现场重建 4DGS，视频和独立 4DGS 的动作没有逐帧同步。替换不同坐标或尺寸的人物时需重校投影。原始资产脚部的稀疏轮廓仍可见。
- 上一版整体淡入的回退点为 `6a4a328`。两轮动效改动之前的基线为根仓库 `5940da8` 和高斯包 `91b8196`。未修改高斯包、人物资产和场景序列化数据，未覆盖 Phase 4.6 的演示。

## 复核与复跑

[52 项回归检查](Captures_Phase48/interactions.txt) · [GPU 对比与接缝时刻](Captures_Phase48/validation.txt) · [演示时间线](Captures_Phase48/timeline.txt)

在工程根目录执行 `python -X utf8 Captures_Phase48/Source/verify.py --prepare`。桌面 Play Mode 中，通过 Unity MCP 的 script_eval 依次执行下列文件，每个协程结束后再运行下一个。

1. `Temp/MotionCheck.cs` 运行轻捏、长捏和原相册回归测试。待 interactions.txt 更新后运行 `python -X utf8 Captures_Phase48/Source/verify.py` 比对 GPU 数据。
2. `Captures_Phase48/Source/MotionTake.cs` 录制全程。待 Temp/SpatialTake/result.txt 更新后执行 `python -X utf8 Captures_Phase48/Source/encode.py`。

需要 NumPy 与 FFmpeg。复跑会覆盖本目录同名输出，临时原始帧和 GPU 读回保存在 Temp 下。
