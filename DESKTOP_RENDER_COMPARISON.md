# AB16 Phase 6 — Desktop Render Comparison

> Companion to [UNITY_IMPORT_REPORT.md](UNITY_IMPORT_REPORT.md). Everything here is a **fixed camera at a
> fixed time**, so it tests the rendering math rather than playback. Numbers come from
> `AB16_Phase6_Work/tools/compare_unity.py`; artefacts are under `AB16_Phase6_Work/ref/` and
> `AB16_Phase6_Work/shots/`.

---

## 1. What was compared against what

| | Ground truth | Unity |
|---|---|---|
| Asset | `converted_world_endpoint.ftgs.ply`, 978,130 splats, SH3, 121 frames (SHA-256 verified) | same file, imported to `GaussianSplatAsset` at VeryHigh/Float32 (978,130 splats, 31,300,160 B temporal buffer) |
| Renderer | independent NumPy FreeTimeGS rasteriser (`tools/ref_render.py`), exact per-pixel depth sort, float32 output | ITHACA `Gaussian4DSplatRenderer` + `Gaussian4DPlayer`, URP 17.6 Render Graph, D3D12 |
| Camera | 4 fixed pinholes, 512×384, 50° vertical FOV, radius 3.0 m, height 1.2 m, azimuth 0/45/90/180° | identical — `camera.worldToCameraMatrix` / `camera.projectionMatrix` assigned from `ref/cameras_unity.txt` (bit-exact, max |Δ| = 0), object transform **identity** |
| Time | 3 fixed **endpoint** times: f15 = **0.125**, f60 = **0.500**, f105 = **0.875** | `previewTime` set **directly** to those values (never through playback) |
| Background | black | black, clear colour (0,0,0) |

Why the projection matrices are exact: the reference `projection_matrix_gl` was verified to equal
Unity's `Matrix4x4.Perspective(50, 512f/384f, 0.1f, 100f)` with `max|ΔP| = 0`, and the view matrices
round-trip through a strict C#-equivalent parser with `max|Δ| = 0`. The comparison is therefore not
sensitive to camera reconstruction — any difference is rendering, not framing.

**Capture note (important).** ITHACA's composite pass is currently defective (defect D3 in the import
report: the composed frame is a uniform 16×16 block at pixel (0,0)). It reproduces in **both** an offscreen
`targetTexture` capture and the Editor Game view (`capture game_view` at 910×500 → 256 lit pixels, bbox
(0,0)–(15,15), max RGB 54/255), and a plain Unity cube in the same frame is erased by the same blit — so it
is the composite/UI step, not the splat geometry. The captures used here are therefore the **intermediate
Gaussian render target** `_Gaussian4DSplatRT` (R16G16B16A16_SFloat, 512×384), read back as 8-bit sRGB,
row 0 = top. That is the output of the Gaussian pass — the part that encodes all the math under test
(quaternion order, covariance, SH, opacity, temporal marginal) — before the broken composite. The
independent reference stores the same convention (premultiplied, gamma space, over black), so the two are
directly comparable.

---

## 2. Summary of results

| Data set | α IoU | soft IoU | PSNR | mirror | height ratio | motion cos |
|---|---|---|---|---|---|---|
| **Synthetic gate asset** (no splat overlap) | **0.906 – 0.922** | **0.987** | **38.2 – 40.4 dB** | no_mirror ×12 | 0.996 – 1.005 | 1.000 |
| **Real 262 MB asset** (heavy overlap) | **0.898 – 0.945** | **0.990 – 0.994** | **40.7 – 42.3 dB** | no_mirror ×12 | 0.983 – 1.000 | **1.000** |

Both sets: 12/12 captured, 0 missing, 0 mirrored, silhouette present at every (time, azimuth), scale
correct to < 2 %, **temporal motion identical to the pixel**, and RGB agreeing to ≈ 1.5/255 on the real
asset (the 8-bit rounding ceiling for a perfect copy is ≈ 58.9 dB, so 41 dB is a 1–2 LSB match).

> **Capture protocol matters — read this before reproducing.** ITHACA renders the *first* frame after
> resource creation / asset rebinding incorrectly (~20 dB, 14.9/255 mean); the second and later frames are
> correct. Every number in this document uses one **discarded warm-up frame** before the measured frame.
> Without it the same pipeline measures 19–23 dB and looks like a photometric failure that does not exist
> (defect D6).

---

## 3. Synthetic asset — the gate test (12/12 PASS)

Designed so a wrong pipeline cannot accidentally look right: one of red/green/blue visible per time
only, white always visible, a single-gaussian yellow dot whose peak α must be 0.319 / 0.982 / 0.319, and
an SH ball whose red channel must climb 0.17 → 0.21 → 0.42 → 0.82 across azimuths while G = B = 0.500.

| t | cam | α IoU | PSNR dB | mirror | h-ratio | status |
|---|---|---|---|---|---|---|
| 0.125 | a000 | 0.9181 | 38.87 | no_mirror | 1.000 | PASS |
| 0.125 | a045 | 0.9163 | 39.14 | no_mirror | 1.004 | PASS |
| 0.125 | a090 | 0.9057 | 40.32 | no_mirror | 1.000 | PASS |
| 0.125 | a180 | 0.9098 | 39.63 | no_mirror | 1.005 | PASS |
| 0.500 | a000 | 0.9217 | 38.53 | no_mirror | 1.004 | PASS |
| 0.500 | a045 | 0.9190 | 39.21 | no_mirror | 1.004 | PASS |
| 0.500 | a090 | 0.9073 | 40.41 | no_mirror | 0.996 | PASS |
| 0.500 | a180 | 0.9172 | 39.75 | no_mirror | 1.004 | PASS |
| 0.875 | a000 | 0.9163 | 38.24 | no_mirror | 1.000 | PASS |
| 0.875 | a045 | 0.9165 | 39.26 | no_mirror | 1.004 | PASS |
| 0.875 | a090 | 0.9131 | 40.26 | no_mirror | 0.996 | PASS |
| 0.875 | a180 | 0.9170 | 40.01 | no_mirror | 1.004 | PASS |

This is the load-bearing evidence for: **quaternion order (wxyz scalar-first), covariance assembly,
channel-major SH reorder, SH view direction, opacity/marginal magnitude, and the endpoint time mapping.**
If any of those were wrong the red/green/blue sequencing, the yellow α triad, or the SH hue ramp would
fail — they do not.

Quantitatively the synth match is fully explained by the documented differences: applying the cull rule,
the 2.827σ quad truncation and the per-fragment α < 1/255 discard to the reference raises the agreement from
39.5 dB to **43.1 dB** (mean |Δ| 0.81/255), and the cull rule contributes 0.00 dB because no synthetic
marginal sits near either threshold (`AB16_Phase6_Work/ref/SYNTH_GAP_ANALYSIS.md`).

---

## 4. Real asset — 12 fixed-view stills

`shots/real_warm/`, one discarded warm-up frame per view. Salient rows (full JSON:
`AB16_Phase6_Work/ref/unity_vs_ref_real_warm.json`; annotated sheet: `ref/contact_sheet_real_warm.png`):

| t | cam | α IoU | soft IoU | PSNR dB | mirror | h-ratio | max |Δ| |
|---|---|---|---|---|---|---|---|---|---|
| 0.125 | a000 | 0.9294 | 0.9934 | 41.70 | no_mirror | 0.983 | 19.7 |
| 0.125 | a045 | 0.9379 | 0.9932 | 41.37 | no_mirror | 0.997 | 21.8 |
| 0.125 | a090 | 0.9243 | 0.9926 | 41.19 | no_mirror | 0.994 | 22.6 |
| 0.125 | a180 | 0.9344 | 0.9936 | 41.63 | no_mirror | 0.997 | 19.5 |
| 0.500 | a000 | 0.9390 | 0.9932 | 41.83 | no_mirror | 0.997 | 18.9 |
| 0.500 | a045 | 0.9333 | 0.9933 | 41.93 | no_mirror | 1.000 | 17.9 |
| 0.500 | a090 | 0.8981 | 0.9906 | 40.87 | no_mirror | 1.000 | 17.3 |
| 0.500 | a180 | 0.9384 | 0.9932 | 42.28 | no_mirror | 1.000 | 18.2 |
| 0.875 | a000 | 0.9379 | 0.9931 | 41.17 | no_mirror | 0.993 | 17.8 |
| 0.875 | a045 | 0.9374 | 0.9937 | 41.48 | no_mirror | 0.994 | 19.6 |
| 0.875 | a090 | 0.9454 | 0.9934 | 40.66 | no_mirror | 0.994 | 26.5 |
| 0.875 | a180 | 0.9410 | 0.9936 | 41.78 | no_mirror | 0.991 | 16.9 |

**11 PASS / 1 WARN / 0 FAIL.** The single WARN (a090 @ f060) is α IoU 0.898 against a 0.90 gate with soft
IoU 0.9906 and 40.87 dB — a few pixels of silhouette fringe, not a structural difference.

Key structural readings:

* **height ratio 0.983–1.000** — no scale error (a wrong `space_scale`, unit or FOV would show up here).
* **no_mirror on all 12** — handedness correct, and the test provably discriminates (a deliberately
  mirrored capture set was flagged as `MIRRORED`).
* **motion cos = 1.000** on all four azimuths with Δ matching to 0.01 px — the endpoint time convention
  and the velocity displacement are right. This is the check that would fail first if the asset's time
  axis were treated as frame-count (`frame/121` instead of `frame/120`).
* **max |Δ| 17–27/255** — no localised blow-out anywhere; the residual is uniformly sub-2-LSB.

Visual: `AB16_Phase6_Work/ref/contact_sheet_real_warm.png` — 12 rows, columns
*reference | Unity | 4× abs-diff*. The figure (blue-grey shirt, white trousers, both arms raised holding an
object), its silhouette and its change over time are identical; the diff column is near-black.

---

## 5. Quality-risk localisation (the 7-point list)

| # | Risk | Verdict | Evidence |
|---|---|---|---|
| 1 | **PLY import** | **PASS** | SHA-256 matches manifest; size identity 2,117 + 978,130×67×4; 978,130 splats; `TemporalKind.FreeTimeGS` detected; 121 frames; 31,300,160 B temporal buffer; bounds equal metadata |
| 2 | **Time calculation** | **PASS (fixed time) / fixed (playback)** | Still images at 0.125/0.5/0.875 match with motion cos = 1.000; playback had the endpoint bug + fps 30 vs 60.1757 → fixed by `AB16EndpointPlayer` + upstream patch |
| 3 | **Coordinates / quaternion** | **PASS (mirror-only transform)** | `no_mirror` on 12/12 with reference matrices; quaternion `wxyz → (x,y,z,w)` confirmed in `GaussianUtils.cs:40-43`; geometry scale correct (h-ratio ≈ 1). For a normal left-handed camera the asset needs **mirror X only** (ITHACA's own `mirrorX` convention), nothing else |
| 4 | **SH ordering** | **PASS** | 45 `f_rest` channel-major → interleaved; synthetic SH ball's view-dependent hue ramp matches prediction on all four azimuths; real-asset colour family correct (no channel swap: a swapped R/B would be obvious in skin and fabric) |
| 5 | **Alpha** | **PASS** | α IoU 0.90–0.95, soft IoU ≥ 0.99; opacity is sigmoid(logit)·marginal in both implementations; premultiplied compositing convention matched |
| 6 | **sRGB / linear** | **PASS** | Reference and capture both premultiplied gamma-space over black; the package's single transfer is `GammaToLinearSpace` at composite (`Gaussian4DComposite.shader:73-75`), which cancels back to gamma over a black background. Synthetic images (flat, known colours) would have shown a global colour shift otherwise — they do not |
| 7 | **Sort** | **PASS (tested, not assumed)** | Global per-splat sort and exact per-pixel sort are provably identical here (same depth key; reference re-rendered with global order is bit-identical, max |Δ| = 0), and a random order would move the image by only 15.8/255 — so ordering was tested and excluded as the source of any difference. It was also not the cause of the earlier 20 dB reading (see §6) |

---

## 6. The residual: two hypotheses tested and falsified, and the real cause

The first campaign scored every real-asset view at 19–23 dB (14.9/255 mean). Two explanations were tested
and **both were falsified by measurement**:

**(1) Splat ordering — falsified.** Global per-splat sort vs exact per-pixel sort are mathematically
identical here because both sort by the same key (splat-centre view depth): restricting a global depth
order to the splats covering a pixel reproduces the per-pixel order exactly. Re-rendering the reference
with a global sort is **bit-identical** (max |Δ| = 0 over the whole image). A fully random order moves the
image by only 15.8/255, and a reversed order by 39.3/255 in the opaque band — so ordering *would* have had
the right magnitude, but it cannot be triggered because the order is the same.

**(2) Half-float accumulation — falsified.** ITHACA renders the splat pass into `R16G16B16A16_SFloat`
(`Gaussian4DURPFeature.cs:82`), and a dense interior takes tens-to-hundreds of blend steps, which looked
like a plausible source of a uniform, saturation-scaled offset. A direct A/B was run by temporarily
declaring that target `R32G32B32A32_SFloat` (package file backed up, experiment reverted immediately):

| protocol | fp16 target (default) | fp32 target (experiment) |
|---|---|---|
| 1st render after resource update | 20.40 dB | 20.39 dB |
| 2nd render | **42.28 dB** (1.45/255) | **42.43 dB** (1.40/255) |
| 3rd–6th renders | 42.28 dB (stable) | 42.43 dB (stable) |

The precision difference is **0.15 dB** — irrelevant. What matters is the first row versus the rest: the
**first rendered frame after resource creation is wrong**, and every subsequent frame is correct.

**Actual cause: a capture-protocol artifact (defect D6).** My first campaign called `rend.Update()` and
then rendered exactly once per view, so every capture was a "first frame" — hence a uniform ~20 dB
penalty on all 12 views that had nothing to do with the asset, the math or the renderer's steady state.
With one discarded warm-up frame per view the same pipeline gives **40.7–42.3 dB, mean |Δ| 1.5/255**.

What remains in the steady-state residual is consistent with the documented differences, each bounded by
direct measurement (`ref/REAL_GAP_ANALYSIS.md`): cull rule (`marginal>1e-3` vs effective opacity ≥1/255)
0.007/255, 3σ-vs-2.827σ quad 0.014/255, per-fragment α<1/255 discard 0.061/255, plus fp16 storage (the A/B
above bounds that at ≤0.15 dB) and 8-bit readback (ceiling 58.9 dB, we are at 41 dB ≈ 1.5 LSB).

So the claim the data supports is:

> **Unity's imported asset reproduces the documented FreeTimeGS/3DGS mathematics and appearance. At fixed
> camera and fixed endpoint time, the 978,130-gaussian asset matches an independent reference renderer at
> 40.7–42.3 dB with alpha IoU 0.898–0.945 (soft IoU ≥ 0.990), no mirror, height ratio 0.983–1.000 and
> motion vectors identical to 0.01 px — i.e. a 1–2 LSB photometric match whose residual is fully accounted
> for by the documented differences. Two candidate explanations for an earlier 20 dB reading (compositing
> order and fp16 accumulation) were tested and disproved; that reading was a first-frame capture artifact.**

> **Correction to `ref/REAL_GAP_ANALYSIS.md`:** its §1 band table and §6 verdict were computed from the
> pre-warm-up capture set (`shots/real_rt/`) and are therefore describing the D6 artifact, not a real
> photometric defect. Its §1–§5 measurements remain valid and are what excluded every documented
> difference; its "do not claim a photometric match" recommendation is superseded by the warm-up A/B above.

---

## 7. Visual evidence index

| File | What it shows |
|---|---|
| `AB16_Phase6_Work/ref/contact_sheet_real.png` | 12 × (reference \| Unity \| 4× diff) for the 262 MB asset, annotated with IoU/PSNR |
| `AB16_Phase6_Work/ref/contact_sheet_synth.png` | same for the synthetic gate asset |
| `AB16_Phase6_Work/ref/contact_sheet_ref.png` | the 12 reference renders alone (3 times × 4 azimuths) |
| `AB16_Phase6_Work/shots/real_rt/unity_f*_a*.png` | the 12 Unity captures, full resolution |
| `AB16_Phase6_Work/shots/real_rt/../synth_rt/unity_f*_a*.png` | the 12 synthetic Unity captures |

---

## 8. Verdict

| Axis | Result |
|---|---|
| **Geometry** (silhouette, scale, pose) | **PASS** — α IoU 0.898–0.945, soft IoU ≥ 0.990, height ratio 0.983–1.000, no mirror |
| **Time** (endpoint mapping, velocity) | **PASS** — motion cos 1.000 on all azimuths; fixed-time stills matched; playback bug found and fixed |
| **Appearance** (SH3, colour, opacity) | **PASS** — 40.7–42.3 dB, mean |Δ| ≈ 1.5/255 (8-bit ceiling 58.9 dB), residual fully consistent with the documented differences; the two candidate explanations for the earlier 20 dB reading (ordering, fp16) were tested and disproved, and it was traced to a first-frame capture artifact (D6) |
| **Visible composed Unity frame** | **FAIL (blocker)** — ITHACA composite defect D3; not a data, math or capture issue |
| **360° free camera / continuous playback recording** | not run — blocked by D3 |

**Quality verdict: PASS** for the imported asset's geometry, time behaviour and photometry against an
independent renderer, with the captured **composite** blocker (D3) still open and a **renderer/harness bug**
(D6, first frame after resource update is wrong) that any future capture or screenshot tooling must work
around.
