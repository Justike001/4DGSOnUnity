# Phase 4.6 — 宿舍内的空间相册与视频表面粒子化

场景：`Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity`

## 本次改动

- 走进 3DGS 宿舍后，旧的 `P43_MemoryCard` 悬浮视频卡片不再出现。`memory` 保持禁用，卡片对象隐藏；`SplatFXMemoryCardSequence` 仍负责 4DGS 演员、粒子桥和时间线，但改由相册画面驱动。
- 旧的左下玻璃相册按钮、暂停标、标题/提示等常驻 UI 全部移除（`SpatialAlbumLayout` 不再生成 dock/pauseCue；旧 `memory.title/hint/cueGroup` 保持禁用）。宿舍保持干净，无任何 LOGO。
- 环视约 3 秒后，在空气中捏合（桌面 `Tab` 或空格）即可在正前方偏左展开同一套空间相册；再次在空气中捏合（桌面 `Tab`）收起。
  - 相册缩放 `0.55`，距离 `1.62 m`，向左偏移 `0.44 m`，并用物理射线避开家具；若玩家已朝向超过 48° 则按当前视线方向展开。
- 相册滑到 `4dgs_test_qyh` 竖幅视频后，点击/捏合主画面（或按空格）：
  1. 相册留在左侧原位，**不溶解、不位移、不追加任何控件**；
  2. `BeginRelease()` 从聚焦视频的干净竖幅画面区域构造矩阵与裁剪 UV，GPU 直接采样相册视频 RenderTexture，并按 `launchOrder` 从视频表面抽取 44,000 个尘埃粒子（粒子数由 22,000 翻倍）；
  3. 粒子使用 Fibonacci 球壳在空中前右方聚成紧凑悬浮球团（gather 半径 `0.14 m`），随后保持球团前飞（`flyStart 1.15 s / flyMove 0.95 s`），末段才散开贴合 4DGS 人物轮廓，舍友淡入；
  4. 揭示完成后相册仍在原位打开并可继续浏览；可收起相册或再次释放同一视频重放粒子化。
- 粒子颜色：每个粒子继承其目标 4DGS snapshot 高斯的原始颜色（`e.rgb`，`characterColorMix=1`），即舍友的肤色、灰蓝衬衫、白裤、深色头发；在 compute 内围绕亮度做 1.4 倍轻微色度提升，使尘埃尺寸下仍能区分冷暖色块，不再是统一灰白。抽取尘埃尺寸系数从 `.34` 降到 `.26`，配合 44,000 粒子保持球团密度；绘制着色器只保留很轻的银色 glint，不再把粒子整体拉向中性白。实测粒子平均 RGB `(0.596, 0.544, 0.546)`、亮度 `0.555`，与 4DGS snapshot 平均 `(0.586, 0.548, 0.550)` 一致，且有可见的肤色/蓝灰/白/黑分布。
- 4DGS 演员出现后，空手握拳 / 手柄 Grip / 空格切换暂停与继续；相册打开时同样响应握拳。暂停时不再有独立暂停标 UI。
- 关键修复：`SplatFXParticleSim.compute` 中 `FXHash31` 未归一化导致抽取粒子位置爆炸到 1e8 量级而完全不可见；现已乘 `1/4294967295` 归一化。粒子材质在抽取模式下 `renderQueue = 3100`（相册 glass 为 3010 等），保持 `ZTest LEqual`，使用基础相机绘制，未重定向 overlay 相机。
- 涉及文件：
  - `SpatialAlbum.cs` / `SpatialAlbumLayout.cs`：阶段机加入 `Room / Browse / Transforming / Revealed`，移除 dock/pauseCue 与旧 `DrawReleasePose`，新增 `SummonInRoom / CloseInRoom / ToggleInRoomAlbum / BeginRelease / ToggleActorPause / Restart`。
  - `SplatFXParticleBridge.cs`：新增 `BeginVideoTransition(Texture, Vector4 crop, Matrix4x4 faceToWorld, Vector3 center, Vector3 normal)` 重载与抽取参数（`extractMode / extractGatherPoint / extractStagger .28 / extractMove .56 / flyStart 1.15 / flyMove .95 / gatherRadius .14 / arcHeight .28 / swirl .10 / characterColorMix 1`）。
  - `SplatFXMemoryCardSequence.cs`：新增 `useCardSource = false`、`TriggerFromVideo`、`BeginSequence`，跳过旧卡片订阅/消散；旧场景卡片路径保持。
  - `SplatFXParticleSim.compute` / `SplatFXParticleDraw.shader`：抽取模式、球壳聚团、4DGS 角色配色（含色度提升）与尘埃包络；44,000 粒子。
  - `SpatialAlbumBuilder.cs`：场景序列化 `releaseClip`、`roomScale .55 / roomDistance 1.62 / roomSideOffset .44`、`useCardSource=false` 与隐藏旧卡片。
  - `Captures_Gallery/Source/{InteractionCheck,GalleryQA,GalleryTake,check.py}`：更新室内手势、镜头关键帧与阶段断言。

## 验证

- `Captures_Gallery/interactions.txt`：52 项桌面 Play Mode 检查全部通过（原外部相册/穿门回归 + 室内空处捏合召唤/关闭、LOGO 与旧 UI 已禁用、视频表面抽取、相册原位保持、44,000 粒子聚团、揭示、暂停、重放、重置）。
- `Temp/GalleryTake/result.txt`：`Final Revealed 44000 samples, 1318 frames`；输出 `Captures_Gallery/SpatialAlbum.mp4` 38.012 s，`encode.py` 校验 `target=True paused=False`。
- `Temp/SpatialQA/log.txt`：`room Room ... album=False`、`roomExtract Transforming ... parts=44000 extract=True`、`roomGather/roomFly/roomReveal Transforming`、`roomActor Browse album=True ... seq=Revealed`、`roomClosed Revealed album=False`、`roomAgain* Browse album=True`。
- 旧 `ITHACA_DormMemory` 场景 `DormMemoryProbe`：15/15 通过（此前验证，且本次抽取逻辑均以 `extractMode/_ExtractMode` 门控，旧卡片路径不变）。
- 当前 Unity Console：0 错误；编辑器停留在非 Play Mode 的 `ITHACA_SpatialAlbum` 场景。
- 备注：Phase 4.3 的 `SplatFXMemoryCardProbe` 在当前 910×505 Game View 下 Replay 按钮射线命中父画布而非按钮，导致该探针自动点击 Replay 失败（9/12）；直接调用 `sequence.Replay()` 正常，与本次相册改动无关。

## 复跑

```powershell
python -X utf8 Captures_Gallery/Source/check.py --prepare
# 在 ITHACA_SpatialAlbum 桌面 Play Mode 中执行 Temp/GalleryAll.cs
python -X utf8 Captures_Gallery/Source/check.py
```

需要 FFmpeg。重跑会覆盖 `Captures_Gallery` 下的截图、报告与视频。黑色区域为桌面透明背景；PICO 实机彩色透视与裸手追踪仍未验证。
