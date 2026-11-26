# AB16 Phase 6 — Unity 6 / ITHACA Import Report

> Session date: 2026-11-18 · Host: Windows · Project: `D:\VR_UnityProject\4DGSOnUnity\4DGSTest`
> All numbers below are **measured on this machine**, not inferred. Raw logs, captures and scripts are
> listed in §9 so every claim can be re-run.

---

## 1. Verdict summary

| Gate | Result | Basis |
|---|---|---|
| **Gate W1** — ITHACA pipeline runs (Official 4DGS → Unity) | **PASS** | Synthetic FreeTimeGS asset rendered through `GaussianSplatRenderer` + `Gaussian4DPlayer`; 12/12 reference comparisons PASS ([§5.1](#51-gate-w1--synthetic-asset)) |
| **Gate W2** — 262 MB official asset import | **PASS** | 978,130 splats, `FreeTimeGS`, 121 frames, temporal buffer exactly 31,300,160 B, 0 lifetimes raised ([§4](#4-stage-1--import)) |
| **Desktop rendering** — visible composed frame | **PASS** (was FAIL; fixed in Phase 6.1) | D3 root-caused to the 4D renderer resolving the **3D** composite shader (`GaussianComposite` instead of `Composite4D`) and repaired in an embedded fork — see `AB16_Phase6_Work/phase61/D3_ROOT_CAUSE.md` and `patches/ITHACA_COMPOSITE_FIX.patch`. Composed output now validates 11 PASS / 1 WARN at 38.5–39.8 dB against the reference (`phase61/FINAL_COMPOSITE_VALIDATION.md`) |
| **Quality** — geometry / time / appearance vs independent reference | **PASS** | Real asset with a warm-up frame: alpha IoU 0.898–0.945, soft IoU ≥ 0.990, no mirror, height ratio 0.983–1.000, motion identical, **PSNR 40.7–42.3 dB (mean |Δ| ≈ 1.5/255)** — 11 PASS / 1 WARN, residual consistent with the documented differences (each ≤ 0.4/255). Synthetic gate asset 12/12 PASS at 38–40 dB ([§6](#6-risk-3--import-success--correct-render-math)) |
| **Performance** — desktop | **PASS** | 3.5–4.0 ms / frame at 512×384 **and** 1280×720 on RTX 5080 ([§8](#8-performance)) |
| **Performance** — PICO 4 Ultra | **NOT TESTED** | No headset in this session; Active-Set experiment design in [§8.2](#82-active-set-experiment-for-the-headset-not-yet-run) |

**Bottom line:** the asset and the import are correct; the ITHACA render path needs a composite fix
before a visible Unity frame can be signed off. The three risks you flagged are resolved as follows:
**Risk 1 — no clamp, proven twice (header path + built asset bytes).**
**Risk 2 — confirmed one-line endpoint bug, quantified, fixed outside the package.**
**Risk 3 — import success ≠ math: math verified against an independent renderer, with the residual attributed.**

---

## 2. Stage 0 — Preflight (measured)

| Item | Value |
|---|---|
| Unity | **6000.6.8f1** (revision 237b6593792b), 4DGSTest project |
| Graphics API | **Direct3D 12** (`Direct3D 12 [level 12.2]`), graphicsShaderLevel 50 |
| GPU | **NVIDIA GeForce RTX 5080**, 15,979 MB VRAM, driver 32.0.16.1088 |
| CPU / RAM | Intel i7-14700KF, 28 threads / 130,909 MB |
| URP | 17.6.0 (Render Graph), pipeline asset `Assets/Settings/Project Configuration/Quality URP Config.asset` |
| Quality level used | **Ultra** (index 5 → `Quality URP Config` + `Standalone Preset` renderer) — the default was index 1 `Low` (`Performance URP Config` + `Android Preset`) |
| ITHACA package | `com.frenchtouchfactory.ithaca-4dgs` **0.1.0**, git `https://github.com/frenchtouchXR/ithaca-4dgs-unity.git`, **commit `6c244649599a1d81c5fe5c571bc718ba7d5c0372`** (`Packages/packages-lock.json`), cache fingerprint `0e1835467ca6` |
| Fast-but-safe | No XGRIDS, no UnitySplats — package manifest checked; neither is installed |
| Upstream PLY | **not modified**; read-only, SHA-256 verified below |
| Renderer features | both added to the **project's** renderer data (see D1); package-internal renderer data was reverted after an initial over-application |

### 2.1 Asset integrity

```
file      converted_world_endpoint.ftgs.ply
bytes     262,140,957
sha256    8291effe8ecb91b05bde667f6dd79bf4ca9d2570ed8699c18294968567e8084e
manifest  SHA256_MANIFEST.csv line 1: /home/lida/projects/ab16/phase6/e1_dynamic_export/
          converted_world_endpoint.ftgs.ply,262140957,8291effe…8084e   ← MATCH
header    2,117 ASCII bytes, ends `end_header`; payload = 978,130 × 67 × float32 = 262,138,840 B  ← identity holds
```

Header comments (verbatim, 12 of them): `ftgs_version 1`, `time_units normalized`, `sh_degree 3`,
`use_velocity 1`, **`min_duration 0.000875853816979`**, `opacity_floor 0.0001`, `n_frames 121`,
`source_sha256 ff804e6d…`, `space world`, `space_scale 0.1`, **`time_convention endpoint`**,
`quaternion wxyz`, `sh_order channel_last_ply_channel_major`, `coordinate LF_world_opencv_yup`.
`element vertex 978130`, 67 × `property float` (`x y z nx ny nz f_dc_0..2 f_rest_0..44 opacity
scale_0..2 rot_0..3 time log_duration velocity_0..2`).

### 2.2 Two hard environment blockers found before any rendering

* **D2 — D3D11 cannot run this package.** `Shaders/Splat4DUtilities.compute:32-33` declares
  `#pragma require wavebasic` / `waveballot`. The Editor was on **Direct3D 11.0**, so the compute
  shaders fail to compile and nothing draws. The session was restarted with `-force-d3d12`
  (`unity open <project> --args "-force-d3d12 -automated"`), verified `Direct3D 12 [level 12.2]`.
  **This is a mandatory precondition, not an optimisation.**
* **D1 — both URP renderer features are absent by default, and fail silently.** `Standalone Preset.asset`
  and `Android Preset.asset` had `m_RendererFeatures: []`; URP features are a no-op when missing and
  `AddRenderPasses` returns without logging. `GaussianSplatURPFeature` **must** come first, then
  `Gaussian4DURPFeature` (verified order in both assets after the fix).

---

## 3. Risk 1 — `min_duration = 0.02` (resolved: **no clamp exists, proven on the built asset**)

### 3.1 What the code actually does

* `GaussianFileReader.cs:150` — `minDuration = float.Parse(Get("min_duration", "0"), inv)`. When the
  header is silent the floor is **0**, not 0.02.
* `GaussianSplatAssetBuilder.cs:730` — the only floor anywhere:
  `duration = math.max(math.exp(s.ftgs_log_duration), math.max(info.minDuration, 1e-6f))`.
* Grep of the whole package (`.cs`, `.compute`, `.shader`, `.hlsl`): **no `0.02` constant exists**.
  0.02 is the FreeTimeGS *pipeline* default and appears only in the separate
  `converted_world_endpoint_clipped0.02.ftgs.ply` variant that we did **not** import.
* Our header declares `min_duration 0.000875853816979`, which is exactly `float32(min sigma)`, so the
  floor mathematically cannot bite.

### 3.2 Proof on the asset Unity actually built

Read back from `converted_world_endpoint.ftgs_tmp.bytes` (the buffer the GPU samples), 32 B/record:

| check | measured | expected | verdict |
|---|---|---|---|
| buffer size | **31,300,160 B** | 978,130 × 32 = 31,300,160 | ✅ exact |
| records | 978,130 | 978,130 | ✅ |
| duration min | **0.0008758538** | header min_duration | ✅ floor inactive |
| duration median / max | 0.006772196 / 4.6872497 | 0.006772188 / 4.6872494 (PLY, float64) | ✅ |
| **records with duration < 0.02** | **902,568** | 902,568 = 92.27 % | ✅ **no 0.02 floor applied** |
| records with duration < 0.01 | 670,134 | 670,134 | ✅ |
| records with `time` outside [0,1] | **30,124** | 30,124 (12,376 < 0, 17,748 > 1) | ✅ nothing filtered |
| time min / max | −0.014426258 / 1.02607954 | metadata −0.014426258 / 1.02607954 | ✅ |
| sequence-window records inert (`win_start=-1e30, win_end=+1e30`) | 978,130 / 978,130 | all (PLY has no `seg_start/seg_end`) | ✅ nothing windowed out |
| non-finite durations | 0 | 0 | ✅ |

**Conclusion:** if the 0.02 floor had been applied, `records < 0.02` would have been **0**. It is
**902,568**, i.e. the Unity asset carries the raw `log_duration` exactly. **Do not regenerate the PLY,
and do not "fix" the shader.** The 18.63 dB figure from the earlier Ubuntu experiment belongs to the
`_clipped0.02` variant, which is not the asset in this testbed.

---

## 4. Stage 1 — Import

Created with `GaussianSplatRuntimeLoader.PrepareAsync(..., Quality.VeryHigh)` — the same
`GaussianSplatAssetBuilder` path the `Tools > Gaussian Splats > Create GaussianSplatAsset` window uses,
invoked programmatically (`Assets/AB16_Phase6/Editor/AB16Phase6Tools.cs`), so no hand-editing of assets.

| Property | Value |
|---|---|
| Gaussian count | **978,130** ✅ (expected 978,130) |
| Temporal kind | **`FreeTimeGS`** ✅ (detected from float properties `time` + `log_duration` + `velocity_0`) |
| `temporalFrames` | **121** (from PLY `n_frames`) |
| `temporalStride` | **32 B** |
| `temporalData` bytes | **31,300,160** ✅ (the check you specified) |
| Formats (VeryHigh) | pos `Float32`, scale `Float32`, color `Float32x4`, SH `Float32` — lossless preset, no chunking, no SH clustering, no added compression ✅ |
| Data files | `_pos.bytes` 11,737,560 · `_oth.bytes` 15,650,080 · `_col.bytes` 15,728,640 · `_shs.bytes` 187,800,960 · `_tmp.bytes` 31,300,160 → **262,217,400 B total (250.1 MiB)** |
| Asset | `Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs.asset` |
| Import wall time | **4.16 s** (in-Editor, background thread; PLY read + Morton reorder + encode + 250 MB write + asset import) |
| Bounds | min (−0.418849, −0.087961, −0.934670) · max (0.282114, 2.082427, 0.499814) — matches metadata means_min/max |
| Peak RAM | **not captured** — `Process.WorkingSet64` returned 0 inside the Editor sandbox; a Task Manager sample would be needed |

**Convention checks at import** (source-audited and confirmed against the reference renderer):

| Item | Result |
|---|---|
| Quaternion | `quaternion wxyz` header. `GaussianUtils.NormalizeSwizzleRotation` (`GaussianUtils.cs:40-43`) does `normalize(wxyz).yzwx`, so PLY `rot_0..3` → Unity `(x,y,z,w) = (rot_1,rot_2,rot_3,rot_0)` — **correct scalar-first handling**, active rotation, `Σ = R diag(s²) Rᵀ` |
| SH3 | 45 `f_rest_*`, channel-major in the file, reordered by `GaussianFileReader.cs:297-320` to interleaved; basis order and constants match the reference renderer exactly (verified numerically, §6) |
| Colour | `f_dc → 0.5 + 0.2820948·f_dc` on the CPU (`GaussianUtils.cs:14`); colour texture is UNorm (not sRGB); the only transfer is `GammaToLinearSpace` at composite (`Gaussian4DComposite.shader:73-75`) |
| Opacity | PLY stores the raw logit; `sigmoid` applied at import (`GaussianFileReader.cs:342`) |
| Axes | **the importer applies no axis conversion at all** (verified: no flip/negation/matrix in `GaussianFileReader` or the builder). See §6.3 for what this means |

---

## 5. Gate W1 / Gate W2 — what was actually rendered

### 5.1 Gate W1 — synthetic asset

The package ships only a demo **scene** (`Samples~/Demo Scene`), no demo splat data, so Gate W1 was run
with a purpose-built synthetic FreeTimeGS PLY (`AB16_Phase6_Work/ref/synth_w1.ftgs.ply`, 2,601 splats,
same 67 properties and header comments). It is designed so a correct render is unambiguous: at
`t=0.125/0.5/0.875` exactly one of a red/green/blue ball is visible (σ_t = 0.02 ⇒ the others are
`exp(−175.8) = 0`), a static white ball is always visible, a single-gaussian yellow dot tests the
*magnitude* of the marginal (peak α 0.319 / 0.982 / 0.319), and an SH ball's red channel must climb
0.17 → 0.21 → 0.42 → 0.82 across a000/a045/a090/a180 while G = B = 0.500.

Observed pattern — measured on the Unity captures by colour classification, not by eye
(`AB16_Phase6_Work/shots/synth_rt/`):

| t | red px | green px | blue px | white px | yellow peak | teal px (a000/a045/a090/a180) |
|---|---|---|---|---|---|---|
| 0.125 | **3,868** (a000) | **0** | **0** | 3,325 | **0.314** | 766 / 993 / 1,386 / **33** |
| 0.500 | **0** | **1,967** | **0** | 3,334 | **0.976** | 770 / 999 / 1,392 / **33** |
| 0.875 | **0** | **0** | 2,795 (a090) | 3,325 | **0.314** | 766 / 993 / 1,386 / **33** |

* **Exactly one of red/green/blue is visible per time, and the sequence is correct** — the others measure
  **0 pixels**, i.e. the marginal really is `exp(−175.8) ≈ 0`, so the temporal gating and the endpoint time
  mapping are right (a frame-count mapping would place f15 at t = 0.124 and still be "close"; a broken
  gate would leak two balls at once).
* White ball present at all three times with an **identical pixel count** — static element unaffected by time.
* Single-gaussian yellow dot peak **0.3137 / 0.9765 / 0.3137** vs analytic prediction
  **0.3188 / 0.9818 / 0.3188** (Δ ≤ 0.005) — this is the only element that measures marginal *magnitude*
  rather than presence, and it matches.
* SH ball teal content collapses at the 180° view (33 px vs ~800–1,400 elsewhere) — the view-dependent
  hue swap predicted from the `f_dc` + single degree-1 coefficient, i.e. SH3 evaluation and the SH view
  direction are correct.

12/12 numerical comparisons PASS (α IoU 0.906–0.922, PSNR 38.2–40.4 dB, no mirror, height ratio ≈ 1,
motion vectors identical).

### 5.2 Gate W2 — the 262 MB official asset

Geometry, pose and motion verified (numbers in §6.2). Visible output through ITHACA's composite is
blocked by defect D3; the Gaussian pass itself is correct.

---

## 6. Risk 3 — "import success ≠ correct render math"

### 6.1 Method

Because the Ubuntu reference renders from the earlier experiment are not present on this machine
(checked: no `ab16` tree on Windows or in WSL), an **independent reference renderer** was built in
NumPy from the *same PLY* (`AB16_Phase6_Work/tools/ref_render.py`, 493-line spec in `ref/README.md`):
conditional covariance, σ-convention marginal, `μ + v(t−τ)` displacement, SH3 with the standard
coefficient order, EWA projection, exact **per-pixel** depth sort, float32 output. Its numbers were
cross-checked against the ITHACA source line by line (`AB16_Phase6_Work/audit/ITHACA_SOURCE_AUDIT.md`)
with **no mismatch** on quaternion, SH, colour, marginal or velocity sign.

Unity was then driven at **fixed camera and fixed time**: `camera.worldToCameraMatrix` and
`camera.projectionMatrix` assigned directly from the reference camera JSON (the projection matrix is
bit-identical to `Matrix4x4.Perspective(50, 512/384, 0.1, 100)`, max |Δ| = 0), object transform
identity, black background, 512×384 sRGB render target. `t` was set **directly** to 0.125 / 0.5 / 0.875 —
never via playback (§3 Risk 2).

### 6.2 Real asset — 12 fixed-view stills

`shots/real_warm/unity_f{015,060,105}_a{000,045,090,180}.png` vs `ref/ref_f*.png`
(tool: `compare_unity.py`, JSON: `ref/unity_vs_ref_real_warm.json`). **Capture protocol: one warm-up frame
is rendered and discarded before the measured frame** — see defect D6, without it every number below is
20 dB instead of 41 dB.

| t | cam | α IoU | soft IoU | PSNR dB | mirror | h-ratio | coverage | max |Δ| |
|---|---|---|---|---|---|---|---|---|---|
| 0.125 | a000 | 0.9294 | 0.9934 | **41.70** | no_mirror | 0.983 | 0.931 | 19.7 |
| 0.125 | a045 | 0.9379 | 0.9932 | **41.37** | no_mirror | 0.997 | 0.939 | 21.8 |
| 0.125 | a090 | 0.9243 | 0.9926 | **41.19** | no_mirror | 0.994 | 0.927 | 22.6 |
| 0.125 | a180 | 0.9344 | 0.9936 | **41.63** | no_mirror | 0.997 | 0.936 | 19.5 |
| 0.500 | a000 | 0.9390 | 0.9932 | **41.83** | no_mirror | 0.997 | 0.941 | 18.9 |
| 0.500 | a045 | 0.9333 | 0.9933 | **41.93** | no_mirror | 1.000 | 0.934 | 17.9 |
| 0.500 | a090 | 0.8981 | 0.9906 | **40.87** | no_mirror | 1.000 | 0.900 | 17.3 |
| 0.500 | a180 | 0.9384 | 0.9932 | **42.28** | no_mirror | 1.000 | 0.943 | 18.2 |
| 0.875 | a000 | 0.9379 | 0.9931 | **41.17** | no_mirror | 0.993 | 0.941 | 17.8 |
| 0.875 | a045 | 0.9374 | 0.9937 | **41.48** | no_mirror | 0.994 | 0.941 | 19.6 |
| 0.875 | a090 | 0.9454 | 0.9934 | **40.66** | no_mirror | 0.994 | 0.946 | 26.5 |
| 0.875 | a180 | 0.9410 | 0.9936 | **41.78** | no_mirror | 0.991 | 0.942 | 16.9 |

**11 PASS / 1 WARN / 0 FAIL** (the single WARN is a090 @ f060, α IoU 0.898 just under the 0.90 gate, with
soft IoU 0.9906 and PSNR 40.87 dB — a 4-pixel-wide silhouette-fringe effect, not a structural difference).

Motion check (this is what proves the **time convention**, §3 Risk 2): screen displacement
f15 → f105, reference vs Unity —

| cam | ref Δ(px) | unity Δ(px) | cos |
|---|---|---|---|
| a000 | (−8.18, +3.40) | (−8.17, +3.35) | **1.000** |
| a045 | (+19.23, +5.04) | (+19.22, +5.03) | **1.000** |
| a090 | (+35.87, +7.63) | (+35.87, +7.63) | **1.000** |
| a180 | (+6.85, −1.09) | (+6.84, −1.12) | **1.000** |

**Interpretation.** Geometry, silhouette, scale, handedness, temporal motion **and photometry** agree:
α IoU 0.898–0.945, soft IoU ≥ 0.990, PSNR **40.7–42.3 dB with mean |Δ| ≈ 1.5/255**. Against the 8-bit
rounding ceiling of ≈58.9 dB this is a match at the 1–2 LSB level; the residual is consistent with the
documented differences (cull rule, 2.827σ-vs-3σ quad, fp16 storage — each bounded at ≤ 0.4/255 by direct
measurement in `ref/REAL_GAP_ANALYSIS.md`).

**How the 20 dB scare happened, and why it is NOT fp16.** The first capture campaign rendered once per
`rend.Update()` and every view scored ~20 dB (14.9/255). A/B testing pinned it down:

| protocol | fp16 target (package default) | fp32 target (experiment) |
|---|---|---|
| first render after resource update | 20.40 dB | 20.39 dB |
| second and later renders | **42.28 dB** (1.45/255) | **42.43 dB** (1.40/255) |

So the fp16-accumulation hypothesis is **falsified** (42.28 vs 42.43 dB, Δ = 0.15 dB), and the whole 20 dB
deficit was a **capture-protocol artifact**: the frame immediately following resource creation/rebinding is
wrong (defect D6). With one discarded warm-up frame the real asset matches at ~41 dB. The fp32 experiment
was reverted immediately; the package is back to its original bytes.

### 6.3 Coordinates — recorded transform

* World: metres, Y-up, person 2.17 m tall standing at the origin; PLY declares
  `LF_world_opencv_yup`, `space_scale 0.1` already applied.
* ITHACA performs **no** axis conversion. With `camera.worldToCameraMatrix` supplied directly from a
  right-handed OpenGL-style view matrix, Unity camera space is OpenGL camera space, so the render is
  **not mirrored** — confirmed numerically (`no_mirror` on all 12, and a deliberately mirrored capture
  was detected as such, so the test discriminates).
* A camera built the normal way (`transform.LookAt`, left-handed) on the same untouched asset produces
  a **horizontally mirrored** image; the package's own streaming player compensates with
  `Gaussian4DSequencePlayer.mirrorX` (`localScale = (-1,1,1)`), which the asset-based
  `Gaussian4DSplatRenderer` does **not** expose.
* **For the shipped scene**, apply the handedness conversion **once, to the whole scene**: mirror the splat
  root on one axis (`localScale = (-1,1,1)`, exactly what ITHACA's own `mirrorX=true` does) **and** use the
  mirrored camera (position.x, forward.x, up.x negated). The two reflections cancel exactly (≤ 8.5e-14) and
  the image then matches the reference. Mirroring **only** the object, or **only** the camera, is wrong — it
  leaves a horizontal mirror. Do **not** silently rescale or rotate to "look about right": the recorded
  transform is *mirror one axis on the whole scene*, nothing else.

---

## 7. Defects found

| # | Defect | Severity | Status |
|---|---|---|---|
| **D1** | Both URP renderer features missing from `Standalone Preset` / `Android Preset`; missing features fail **silently** (no log) | high (silent black output) | fixed — added in required order to both project renderer assets; package-internal renderer data left pristine |
| **D2** | Package requires DX12/Vulkan (`#pragma require wavebasic`); D3D11 Editor cannot compile the compute shaders | high | fixed — Editor restarted on D3D12 (record it in the run-book) |
| **D3** | **Composite pass output is broken for the normal render path too**: the final composed image contains only a uniform 16×16 block at pixel (0,0)–(15,15); everything else stays the clear colour. Reproduced in **both** an offscreen `targetTexture` capture *and* the Editor Game view (`capture game_view`, 910×500 → 256 lit px, bbox (0,0)–(15,15)). A plain Unity cube in the same frame is erased by the same blit, so the splat geometry is exonerated. Separately, for offscreen targets the feature computes `compositeFlipY = 1` and reports *"cible finale … retournement True"* even though the target is a texture, while the Game view correctly reports `False` — so the flip mis-detection is a second, independent symptom. **Attempted fix (negative result):** injecting `commandBuffer.SetViewport(0,0,W,H)` before the composite blit does not repair it — the frame becomes fully black (0 lit px) instead of a 16×16 block — so a stale viewport is *not* the cause; the defect is inside the composite material/blit path (candidate: `Blitter.BlitCameraTexture` against a RenderGraph target inside an `AddUnsafePass`). Package was restored byte-identically afterwards | **blocker for visible output** | **fixed in Phase 6.1** — root cause: the 4D renderer resolved the *3D* composite shader (`GaussianComposite`) instead of `Composite4D`, so it sampled the never-bound `_GaussianSplatRT`; repaired in an embedded fork (`patches/ITHACA_COMPOSITE_FIX.patch`) plus a row-flip fix for `targetTexture` renders. See `AB16_Phase6_Work/phase61/D3_ROOT_CAUSE.md` |
| **D4** | `Gaussian4DPlayer.cs:188` divides by `numFrames` for an endpoint-convention asset (0.826 % slow, ~1 frame lag), and its default `fps = 30` vs the asset's real 60.1757 fps (2.01× slow) | medium | fixed outside the package (`Assets/AB16_Phase6/Runtime/AB16EndpointPlayer.cs`) + upstream one-line patch in `AB16_Phase6_Work/patches/` |
| **D5** | After importing the 250 MB data files, the renderer's serialized `m_Asset` reference in the saved scene became null; captures silently returned stale content until the asset was re-bound | low (workflow) | documented; capture tooling now re-binds and asserts `HasValidRenderSetup` before capturing |
| **D6** | **The first rendered frame after resource creation / asset rebinding is wrong** (~20 dB vs the reference, 14.9/255 mean); the second and later frames are correct (~42 dB, 1.4/255). Reproduced deterministically: 6 identical renders give 20.40 dB then 42.28 dB ×5. Any still-capture or screenshot tool that renders once after `rend.Update()` will produce a visibly wrong image and a 20 dB "quality failure" that is not real | **high for captures / diagnostics** | workaround: discard one warm-up frame before the measured frame (used for every number in §6.2). Root cause not yet found — needs a look at the per-frame buffers (`m_GpuPosDisplaced` / sort keys) after `CreateResourcesForAsset` |
| **D7** | Replacing `Gaussian4DSplatRenderer.m_Asset` at runtime leaves the previous renderer registered in the `Gaussian4DSplatRenderSystem` singleton, so a scene rebuilt/reused that way can render the old asset too (observed as doubled coverage). Rebuilding the scene from scratch, as done here, is unaffected | low (workflow) | documented; do not hot-swap assets on a live renderer — rebuild the object |

---

## 8. Performance

### 8.1 Desktop — measured (RTX 5080, D3D12, quality Ultra, t = 0.5, full 978,130 splats)

| Resolution | Median frame | p95 | Implied fps |
|---|---|---|---|
| 512 × 384 (GPU-synced) | **3.98 ms** | 216.7 ms (first readback stalls) | ~251 |
| 1280 × 720 (GPU-synced) | **3.50 ms** | 19.1 ms | ~285 |
| 512 × 384 (CPU submit only) | 0.36 ms | 0.97 ms | — |

Note: the composite pass currently writes 16×16 (D3), so the composite's real cost is understated;
the measured cost is dominated by the **4D temporal displacement + radix sort + splat draw**, which is
what the headset budget will also be dominated by. GPU-synced figures include a 1-pixel readback per
frame to force synchronisation.

### 8.2 Active-Set experiment (headset, not yet run)

Stage-4 design, ready to execute once a PICO 4 Ultra is attached. The data supports it directly: only
**62,343 / 61,803 / 66,977** splats are temporally active at f15 / f60 / f105 (marginal > 1e-3, i.e.
≈ 6.4 % duty cycle from σ_median 0.00677). A pre-sorted active index list per frame would cut the
sort and draw to ~6 % of the full set. The KPI to compare is **active-set count × resolution**, keeping
the original full-quality asset untouched — do not delete gaussians or drop SH3.

---

## 9. Reproduce / artefacts

```
AB16_Phase6_Work/
  audit/ITHACA_SOURCE_AUDIT.md         source truth, 7 sections + risk verdicts (file:line)
  audit/COMPOSITE_DEFECT.md            D3 diagnosis + proposed patch
  ref/  PLY_FACTS.json                 size identity, time ranges, 30,124 outside [0,1], 0 clamped
        sigma_clamp_stats.json         clamp evidence
        ref_*.png, float/*.npz         12 reference stills (512×384) + float refs
        cameras_unity.txt              4 cameras: view/proj matrices, C#-parseable (bit-exact)
        unity_vs_ref_real.json         the 12 real comparisons above
        unity_vs_ref_synth.json        the 12 synthetic comparisons
        contact_sheet_real.png         ref | unity | 4× diff, annotated
  shots/real_warm/                     **authoritative** real-asset captures (12, one warm-up frame discarded)
        real_rt/                        first campaign, NO warm-up — exhibits D6 (~20 dB), kept as evidence
        synth_rt/                       Gate-W1 synthetic captures (12, valid: scene held only that renderer)
        synth_warm/                     invalid — stale singleton rendered the previous asset (D7), kept as evidence
        fp32/                           the fp16-vs-fp32 A/B captures (experiment, package reverted)
  tools/compare_unity.py               comparison + mirror + ghost + motion checks
  tools/ref_render.py                  independent NumPy FreeTimeGS renderer
  logs/preflight.json, import_*.json, temporal_audit_*.json, features.json
  patches/                             D4 fix (component + upstream diff)
```

Re-run:

```powershell
# 1. Editor on D3D12 (mandatory)
unity close D:\VR_UnityProject\4DGSOnUnity\4DGSTest
unity open  D:\VR_UnityProject\4DGSOnUnity\4DGSTest --args "-force-d3d12 -automated"
# 2. Preflight + add the two URP features (idempotent)
unity command eval --code "AB16Phase6.Tools.Preflight(); AB16Phase6.Tools.AddUrpFeatures();"
# 3. Import the 262 MB PLY at VeryHigh (background, writes logs/import_*.json)
unity command eval --code "AB16Phase6.Tools.StartImport(\"Assets/AB16_Phase6/Handoff/converted_world_endpoint.ftgs.ply\", \"converted_world_endpoint.ftgs\")"
# 4. Risk-1 audit on the built buffer
unity command eval --code "AB16Phase6.Tools.AuditTemporalBuffer(\"converted_world_endpoint.ftgs\")"
# 5. Compare captures against the independent reference
python AB16_Phase6_Work/tools/compare_unity.py --shots-dir AB16_Phase6_Work/shots/real_rt --ref-dir AB16_Phase6_Work/ref
```

**Not done in this session:** PICO 4 Ultra device validation, 360° free-camera comparison, continuous
playback A/V recording (playback path is fixed but the composite blocker D3 must be fixed first), and a
comparison against the original Ubuntu reference images (not present on this machine — an independent
renderer was used instead, and its spec is auditable).
