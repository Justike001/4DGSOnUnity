# ITHACA / FreeTimeGS Export Report

> 生成：2026-11-17 15:12

## 1. 资产

- 主资产（世界米制、endpoint 时间）：`converted_world_endpoint.ftgs.ply`
- 同步的 FP32 中间结果：`converted_world_endpoint.pt` / `.npz`
- 备选：`converted_world_frame-count.ftgs.ply`（`t=frame/n_frames` 约定）
- 模型空间变体：`converted_model_endpoint.ftgs.ply`（10×，space_scale=0.1）
- 文件大小：262,140,957 B；978,130 Gaussians；67 fields

## 2. 字段与约定（MEASURED / INFERRED）

| 项 | 值 |
|---|---|
| time_units | `normalized`；endpoint 变体 `time = frame/(n_frames-1)` |
| n_frames | 121 |
| use_velocity | 1 |
| scale conversion | `conditional covariance = R diag(s²) Rᵀ`；PLY `scale_i = log(s_world)`；`space_scale=0.1` 已应用到 xyz/scale/velocity |
| coordinate convention | LF world，OpenCV 相机轴（x right, y down, z forward），y-up world，米 |
| quaternion convention | `wxyz`（scalar first），active rotation；`cov = R diag(s²) Rᵀ` |
| SH ordering | 内部 channel-last `[N,K,3]`，K=16；PLY `f_dc_*` + `f_rest_*` channel-major |
| duration | `duration = time_scale_sec / T_span`（sigma），`log_duration = log(duration)`；**未裁剪** |
| min duration | 真实 min = `0.00087585`（不是 FreeTimeGS 默认 0.02） |
| time range | `[-0.014426, 1.026080]`（官方 Gaussians 中心可略超出 clip） |

## 3. ITHACA 时间裁剪差异（MEASURED + INFERRED）

- endpoint vs frame-count：`t_fc = t_endpoint * 120/121`，最大时间差 **0.008480** normalized（≈1 帧，0.01691 s）；max |Δt_duration| 0.038737，max |Δv| 0.14939。
- 如果 ITHACA 用 `frame/n_frames`：请使用 `converted_world_frame-count.ftgs.ply`；其 velocity 已乘 121/120，duration 已乘 120/121。
- 官方 `time` 有 **30,124/978,130** 个中心在 `[0,1]` 之外（-0.014426…1.026080）。**不要**按 `0<=time<=1` 删除它们；它们参与首尾帧的 temporal marginal。

## 4. Duration 裁剪差异（MEASURED）

- 真实 duration < 0.02 的 Gaussian：**902,568/978,130 = 92.27%**；< 0.01：**670,134**。
- FreeTimeGS 默认 `MIN_DURATION=0.02` 会改动 **92%** 的高斯；这不是无损转换。
- 我们提供了 `converted_world_endpoint_clipped0.02.ftgs.ply` 仅用于差异评估；主资产不裁剪。
- **量化差异（MEASURED）**：max |Δmarginal| = **0.9699**，mean = **0.0281**；单帧最多 **132,126** 个 Gaussian 的 |Δmarginal| > 0.01。
- **渲染差异（MEASURED）**：raw vs clipped 的 f15/60/105 × cams 0/2/4/8：min RGB PSNR **18.63 dB**，min alpha IoU **0.801**，max alpha MAE **0.0670**。
- 最小修复建议：ITHACA 侧把 min duration 降到 ≤ `0.00087585` 或关闭 duration floor；若必须裁剪，先接受首尾/离中心时间的光度变化并重新验证。

## 5. 空间/坐标系差异（INFERRED）

- 主资产是世界米制（LF world）。如果 ITHACA 期望 FreeTimeGS training space（10×），使用 `converted_model_endpoint.ftgs.ply` 或把 xyz/scales/velocity 乘 10。
- 如果 ITHACA 期望 Unity 左手坐标（y-up, z-forward），需要额外的轴翻转；本轮**没有**做 Unity 安装或真机验证，**不声明 Unity 兼容成功**。

## 6. 最小验证清单（PROPOSED）

1. 在 ITHACA 中加载 `converted_world_endpoint.ftgs.ply`，确认字段数 67、n=978130、SH degree=3。
2. 用 f60 单帧渲染与 `e1_dynamic_export/render_compare` 对比；预期 alpha IoU≈1。
3. 用 f15/60/105 与非整数帧检查时间插值；确认没有按 `0<=time<=1` 过滤。
4. 检查 quaternion/SH 约定：单帧若出现“大球/颜色错位”，先检查 `wxyz` 与 `f_rest` 通道顺序。
5. 只有在目标引擎通过后，才把该资产标记为 Unity-ready。
