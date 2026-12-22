# 路线 A · 手部洋红剪影透视（2026-12-22）

在当前 PC 串联 + PICO Connect VST 色键链路里，进入 3DGS 宿舍后把追踪的双手渲染成纯洋红遮罩，色键就会把这部分替换成头显摄像头里的真实手部画面；遮罩之外仍是宿舍 3DGS，不会透视周围真实环境。

## 行为

- 仅在 `SpatialAlbum` / `AlbumPortal` 的**进入房间后阶段**生效；初始相册/门外阶段仍使用原来的半透明手部模型。
- 自动查找场景中的 `XRHandMeshController` 手部网格（`Left tracked hand` / `Right tracked hand`），保存原材质并替换为 `SplatFX/ChromaMask` 纯色不透明材质；退出房间、按 Home、组件禁用或销毁时恢复。
- 只替换手部渲染材质，不改手追逻辑和 `XRHandMeshController` 的显隐控制；手追丢失时渲染器仍会自动隐藏，重新追踪后继续显示洋红遮罩。
- 遮罩沿顶点法线向内收缩 `chromaHandInsetMillimetres`（默认 `2.0 mm`），避免色键窗口大于真实手、把真实房间从手边缘漏出来，同时覆盖串流压缩造成的残余色度扩散。

## 可调参数（`Spatial Album` / `Album Portal` Inspector）

| 字段 | 默认 | 作用 |
|---|---|---|
| `chromaHandsInRoom` | `true` | 房间阶段是否启用手部透视；关闭即回到半透明手模 |
| `chromaHandInsetMillimetres` | `2.0` | 剪影向内收缩量（mm）；0 为不收缩，建议 0–3 mm；依据历史色键实测残余泛边约 3–4 px 取 2 mm |
| `chromaKeyColor` | `(1,0,1)` | 遮罩颜色跟随色键颜色，须与 PICO Connect `vstChromaKey.keyColor` 一致 |

## 新增 / 修改文件

| 文件 | 说明 |
|---|---|
| `Assets/SplatFX/Resources/ChromaMask.shader` | 纯色不透明 URP 遮罩；沿法线内缩、支持 XR 单通道立体 |
| `Assets/SplatFX/Runtime/ChromaHandMask.cs` | 手部网格查找、材质替换与恢复、内缩量/颜色同步 |
| `Assets/SplatFX/Album/SpatialAlbum.HandMask.cs` | `SpatialAlbum` 的开关/参数及房间阶段同步 |
| `Assets/SplatFX/Album/SpatialAlbum.cs` | Start / Restart / Update / OnDisable / OnDestroy 接入 |
| `Assets/SplatFX/Portal/AlbumPortal.cs` | 另一入口场景同样接入（Explore / Memory 阶段） |

## 沿用历史 VST 色键实测数据

2026-12-22 上午同一套 PICO Connect TMP 20.6.7.10 + PICO 4 Ultra 的色键调参记录（与本次同一 `settings.json`）：

1. 初始 (`similarity 0.22 / smoothness 0.05 / spill 0`)：物体和手的边沿泛洋红。
2. 提高到 `0.32 / 0.12 / spill 0.9`：彩透正常，但**泛边没有消失**——说明主因不是色键容差，而是串流 4:2:0 色度压缩/锐化。
3. 改为 `ultra`（源 2592×2592，每眼有效 1296×1296）+ `hevc` + 150 Mbps + `sharpenRate 0`，色键 `0.34 / 0.14 / spill 1.0`：泛边**明显减轻**。
4. 最后安全边界内再压到 `0.38 / 0.16 / spill 1.0`：泛边进一步减轻，用户接受剩余轻微洋红边；再往上会开始抠掉相册内容，判定已接近该串流压缩下限。

**结论/本次参数：**

- 当前 `%APPDATA%\PICO Connect TMP\settings.json` 已是历史最终接受值：`keyColor [1,0,1]`、`algorithm 3`、`similarity 0.38`、`smoothness 0.16`、`spill 1.0`、`saturationGuard 0.35`、`svWeight 0.45`，串流 `ultra / hevc / 150 Mbps / autoBitrate false / sharpenRate 0`。**不要去动 `0.38/0.16`**，那已经是实测安全上限。
- 之前泛红的主因之一是**半透明/抗锯齿边缘和洋红背景混合**；这次手部遮罩用的是不透明硬边 `ChromaMask`（`Blend Off`、无抗锯齿），已从源头避免这一类边缘混色。
- 剩下的主要是 HEVC 4:2:0 编解码造成的 3–4 px 残余色度扩散；因此手部遮罩沿法线内缩默认取 `2.0 mm`（约 3–4 px @ 手部 0.4–0.5 m / 每眼 1296），让扩散仍落在真实手范围内，而不是变成手边缘外的洋红细边或真实房间漏光。
- 若之后重置/重装 PICO Connect，按 `HANDOFF_PASSTHROUGH_VST.md` 的完整参数恢复；否则分辨率降到 sd、H.264 或重新锐化（`sharpenRate 75`）会让之前压下去的泛边重新出现。

## 现场验证与调参

1. Unity 重新聚焦编译后，打开 `Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity` 进入 Play Mode（PICO Connect 保持 VST 色键开启与上述历史参数）。
2. Console 进入宿舍时应出现：`[SplatFX] Chroma hand mask ON (2 hands, inset 2 mm)`；按 Home 回相册时出现 `OFF`。
3. **手边缘露出真实房间或仍有洋红细边**：说明遮罩相对压缩泛边偏大，先增大 `chromaHandInsetMillimetres`（如 2.5–3 mm），仍漏再检查串流是否被重置回低分辨率/锐化。
4. **手看起来变细/被切边**：遮罩小于真实手，减小内缩量（0–1 mm）。
5. **手是纯洋红，没有变透明**：检查 PICO Connect 的 VST 环境透视是否开启、色键颜色是否为洋红、`chromaKeyBackground` 是否为真。
6. 快速挥手时若边缘瞬间错位，属于手追与摄像头链路延迟差；先以静止/慢速手势验收。

## 限制

- 本路线只覆盖手部（手追网格范围）；前臂/躯干/腿仍需后续骨架代理或一体机摄像头分割方案。
- 在桌面 Editor 没有 PICO 色键时，房间内看到纯洋红手是预期现象。
