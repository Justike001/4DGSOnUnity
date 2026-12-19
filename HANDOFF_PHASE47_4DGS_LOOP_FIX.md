# Phase 4.7 — 4DGS 循环首帧“雪花乱码”修复

## 现象与定位

- 现象：4DGS 舍友播放到循环接缝（约 20.67 s 处，`t` 从约 0.986 回到约 0.018）时，出现 **一帧** 全身像雪花/彩色斑块/乱码的渲染；下一帧立刻恢复正常。用户描述的“开头一俩帧雪花乱码”即此接缝帧。
- 旧录屏证据：`Temp/LoopCheck/l_012.png`（放大图 `Temp/LoopCheck/glitch_zoom.png`）。
- 验证资产本身没有坏帧：`converted_world_endpoint.ftgs.ply`（978,130 高斯 / 121 帧 FreeTimeGS）在 t=0/1 的可见高斯数与不透明度和正常帧一致（f0 38,359 vis / 15,223 ops，f60 49,357 / 12,330），静态渲染 t=0/1 干净。
- 真正根因：`Gaussian4DSplatRenderer.RenderSplatObject()` 先 `SortPoints()`、后 `CalcViewData()`。`SortPoints()` 使用 `_SplatPosDisplaced`，但该缓冲在排序时还是**上一帧**时间求值的结果；正常情况下相邻帧位移很小不明显，循环接缝时间跳变时深度顺序滞后一帧，产生一帧严重错序叠加（雪花乱码）。
- 修复：把 `CalcViewData()` 移到 `SortPoints()` 之前；保证排序使用当前时刻位移，同时保持 `SplatFXHook.afterViewData4D` 仍位于视图计算之后、绘制之前。Stereo 的 `SortSplats` 路径也在排序前先求一次当前视图数据，`DrawSplatsForEye` 仍按眼睛计算视图并绘制。

## 验证

- 专用循环探针 `Temp/WrapProbe.cs`：从 `t=0.88` 连续播放跨过循环（`w_03 t=.986` → `w_04 t=.018` → `w_05 t=.051`）。修复前 `w_04` 出现雪花乱码（与录屏帧一致）；修复后 `w_04` 与前后帧均干净正常。
- 该探针同时完整走通室内释放 → 4DGS 揭示 → 关闭相册，确认 `SplatFXHook` 粒子快照链路仍正常。
- 当前 Console 本会话 error = 0。
- 注：本轮根因在渲染器排序时序，**未修改 4DGS 高斯资产**，保留原 978,130 高斯与时间/速度/时长数据。

## 关于 SuperSplat

- SuperSplat（PlayCanvas）是面向**静态 3DGS**（`.ply` / `.splat` / 压缩 PLY）的编辑器，不支持 FreeTimeGS 的 `time / log_duration / velocity` 时间属性；导入/导出会丢失或烘焙掉 4D 时间维度，因此不适合用来修这个 4DGS 资产。
- 本资产已有可用手术管线：原始 `Assets/AB16_Phase6/Handoff/converted_world_endpoint.ftgs.ply`（67 字段）+ `AB16Phase6Tools.StartImport` / `GaussianSplatRuntimeLoader` 可重新生成 `.bytes` 与 `.asset`。若后续确实需要清理少数异常高斯（例如脚部残影/离群点），应写针对 FreeTimeGS 字段的 Python/C# 过滤脚本重新导入，而非用 SuperSplat。

## 改动文件

- `Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs`（包内提交 `91b8196`）
- `Assets/SplatFX/PackagePatches/ithaca-4dgs-patch.json`
- `Assets/SplatFX/PackagePatches/upstream/Gaussian4DSplatRenderer.cs.mirror`
- `HANDOFF_PHASE47_4DGS_LOOP_FIX.md`
