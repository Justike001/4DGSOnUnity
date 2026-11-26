// ============================================================================
// AB16 Phase 6.5d — Projection Propagation Audit (diagnosis only)
//
// A. Accumulator identity: 64x accumulation of the SAME zero-jitter frame vs one frame.
// B. Projection propagation: apply 0 / +8 / -8 / +0.5 px projection offsets and measure the
//    alpha-weighted centroid displacement of the 3 known gaussians in
//     (i) the Gaussian INTERMEDIATE RT and (ii) the FINAL composited RT.
//    Center displacement is a quantitative geometric measurement, not a screenshot judgement.
// F. Alpha audit: is the alpha used in 6.5 / 6.5c from the gaussian RT or the final composite?
//
// No dynamic 4DGS change, no asset change, no F0 path change. 320x180 synthetic scene only.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

using GaussianSplatting4D.Runtime;

namespace AB16Phase65d
{
    public static class ProjectionAudit
    {
        public const string Work = "AB16_Phase65_Work";
        public const string Logs = Work + "/logs";
        public const string Caps = Work + "/captures/phase65d";
        public const string Metrics = Work + "/metrics";
        public const string SynthScene = "Assets/AB16_Phase65/Scenes/AB16_Phase65_SyntheticAA.unity";

        const int W = 320, H = 180;
        // the 3 synthetic gaussians sit on the horizontal centre line, 24 px apart
        static readonly int[] BlobCenterPx = { W / 2 - 24, W / 2, W / 2 + 24 };
        const double Spatial8xRefE = 1.266605;      // validated in 6.5c Step 1 (theory 1.269989)

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static string Proj2(string rel) => Path.GetFullPath(rel);
        static void EnsureDir(string rel) { var p = Proj2(rel); if (!Directory.Exists(p)) Directory.CreateDirectory(p); }
        static string Fl(double v, int d = 6) => v.ToString("F" + d, CI);

        static void SetAA(ComputeShader cs, int en, float eps, int comp)
        {
            cs.SetInt("_AB16AAEnabled", en);
            cs.SetFloat("_AB16LowpassVariance", eps);
            cs.SetInt("_AB16AACompensation", comp);
        }

        // ---------------------------------------------------------------- render helpers
        sealed class Frame
        {
            public float[] lin;          // final composited linear premul RGBA
            public float[] splat;        // gaussian intermediate RT linear premul RGBA (may be null)
            public Matrix4x4 proj, nonJittered, gpuProj;
            public double ms;
        }

        static Frame RenderFrame(Camera cam, float jxPx, float jyPx, bool wantSplatRT)
        {
            var f = new Frame();
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "65d_RT" };
            rt.Create();
            var prevT = cam.targetTexture; var prevP = cam.projectionMatrix; var prevA = cam.aspect;
            cam.targetTexture = rt; cam.aspect = W / (float)H;

            var P = cam.projectionMatrix;
            P.m02 = -2f * jxPx / W;
            P.m12 = -2f * jyPx / H;
            cam.projectionMatrix = P;

            f.proj = cam.projectionMatrix;
            f.nonJittered = cam.nonJitteredProjectionMatrix;
            f.gpuProj = GL.GetGPUProjectionMatrix(cam.projectionMatrix, true);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            cam.Render();
            sw.Stop(); f.ms = sw.Elapsed.TotalMilliseconds;

            if (wantSplatRT)
            {
                try
                {
                    var g = Shader.GetGlobalTexture("_GaussianSplatRT");
                    if (g is RenderTexture grt && grt.IsCreated() && grt.width == W && grt.height == H)
                    {
                        var p2 = RenderTexture.active;
                        RenderTexture.active = grt;
                        var t2 = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
                        t2.ReadPixels(new Rect(0, 0, W, H), 0, 0); t2.Apply();
                        f.splat = new float[W * H * 4];
                        t2.GetRawTextureData<float>().CopyTo(f.splat);
                        RenderTexture.active = p2;
                        UnityEngine.Object.DestroyImmediate(t2);
                    }
                }
                catch { f.splat = null; }
            }

            var pa = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
            t.ReadPixels(new Rect(0, 0, W, H), 0, 0); t.Apply();
            RenderTexture.active = pa;
            f.lin = new float[W * H * 4];
            t.GetRawTextureData<float>().CopyTo(f.lin);

            cam.targetTexture = prevT; cam.projectionMatrix = prevP; cam.aspect = prevA;
            UnityEngine.Object.DestroyImmediate(t); rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            return f;
        }

        // alpha-weighted centroid of one blob, measured in the given channel set
        static void BlobCentroid(float[] rgba, int cx, int halfBand, out double centroidX, out double mass)
        {
            double sw = 0, sx = 0; int x0 = Mathf.Max(0, cx - halfBand), x1 = Mathf.Min(W, cx + halfBand);
            for (int y = 0; y < H; y++)
                for (int x = x0; x < x1; x++)
                {
                    double a = rgba[(y * W + x) * 4 + 3];
                    if (a <= 0) continue;
                    sw += a; sx += a * (x + 0.5);
                }
            mass = sw; centroidX = sw > 1e-9 ? sx / sw : double.NaN;
        }

        static void SavePng(float[] lin, string rel)
        {
            var t = new Texture2D(W, H, TextureFormat.RGBA32, false, false);
            var px = new Color32[W * H];
            for (int i = 0, j = 0; i < px.Length; i++, j += 4)
            {
                float a = Mathf.Clamp01(lin[j + 3]);
                float r = a > 1e-6f ? lin[j] / a : 0, g = a > 1e-6f ? lin[j + 1] / a : 0, b = a > 1e-6f ? lin[j + 2] / a : 0;
                px[i] = new Color32((byte)(Mathf.Clamp01(Mathf.LinearToGammaSpace(r)) * 255),
                                    (byte)(Mathf.Clamp01(Mathf.LinearToGammaSpace(g)) * 255),
                                    (byte)(Mathf.Clamp01(Mathf.LinearToGammaSpace(b)) * 255),
                                    (byte)(Mathf.Clamp01(a) * 255));
            }
            t.SetPixels32(px); t.Apply(false, false);
            Directory.CreateDirectory(Path.GetDirectoryName(Proj2(rel)));
            File.WriteAllBytes(Proj2(rel), t.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(t);
        }

        static double SumAlpha(float[] rgba) { double s = 0; for (int i = 3; i < rgba.Length; i += 4) s += rgba[i]; return s; }

        static double PsnrAlpha(float[] a, float[] b, out double mae)
        {
            double se = 0; mae = 0; int n = 0;
            for (int i = 3; i < a.Length; i += 4) { double d = a[i] - b[i]; se += d * d; mae += Math.Abs(d); n++; }
            mae /= Math.Max(1, n);
            double mse = se / Math.Max(1, n);
            return mse <= 1e-12 ? 99.0 : 10.0 * Math.Log10(1.0 / mse);
        }

        static string M(Matrix4x4 m) => "[" + Fl(m.m00, 5) + "," + Fl(m.m01, 5) + "," + Fl(m.m02, 5) + "," + Fl(m.m03, 5) + "; "
            + Fl(m.m10, 5) + "," + Fl(m.m11, 5) + "," + Fl(m.m12, 5) + "," + Fl(m.m13, 5) + "; "
            + Fl(m.m20, 5) + "," + Fl(m.m21, 5) + "," + Fl(m.m22, 5) + "," + Fl(m.m23, 5) + "]";

        // ================================================================ run all
        [MenuItem("AB16 Phase 65d/01 Run projection audit")]
        public static string Run()
        {
            var sb = new StringBuilder("{");
            try
            {
                EnsureDir(Logs); EnsureDir(Caps); EnsureDir(Metrics);
                if (EditorSceneManager.GetActiveScene().path != SynthScene)
                    EditorSceneManager.OpenScene(SynthScene, OpenSceneMode.Single);
                var g = GameObject.Find("SynthRoot")?.GetComponent<GaussianSplatRenderer>();
                var cam = GameObject.Find("SynthCam")?.GetComponent<Camera>();
                if (g == null || cam == null) return "{\"ok\":false,\"error\":\"synthetic scene missing\"}";
                g.Update();
                var cs = g.m_CSSplatUtilities;

                // ---- F: alpha audit — which RT does the alpha we have been using come from?
                SetAA(cs, 1, 0f, 0);                        // F1
                var f0 = RenderFrame(cam, 0f, 0f, true);
                bool haveSplatRT = f0.splat != null;
                double finalA = SumAlpha(f0.lin), splatA = haveSplatRT ? SumAlpha(f0.splat) : -1;
                // the final composite uses Blend One OneMinusSrcAlpha for alpha: over-composited, so
                // sum(final alpha) <= sum(splat alpha); the two are DIFFERENT quantities by construction.
                if (haveSplatRT) SavePng(f0.splat, Caps + "/intermediate_rt/splatRT_F1_offset0.png");
                SavePng(f0.lin, Caps + "/intermediate_rt/finalRT_F1_offset0.png");

                // ---- A: accumulator identity (64x the same zero-jitter frame)
                var acc = new float[W * H * 4];
                for (int i = 0; i < 64; i++) { var f = RenderFrame(cam, 0f, 0f, false); for (int k = 0; k < acc.Length; k++) acc[k] += f.lin[k]; }
                for (int k = 0; k < acc.Length; k++) acc[k] /= 64f;
                double maxAbs = 0; for (int k = 0; k < acc.Length; k++) maxAbs = Math.Max(maxAbs, Math.Abs(acc[k] - f0.lin[k]));
                double ea = SumAlpha(acc), eb = SumAlpha(f0.lin);
                double psnrAcc = PsnrAlpha(acc, f0.lin, out var maeAcc);

                // ---- B: projection propagation
                var propRows = new List<string>();
                propRows.Add("offset_px_spec,applied_m02,proj_m00,proj_m02,nonJittered_m02,gpuProj_m02,blob,centroid_splatRT_px,centroid_finalRT_px,displacement_final_px,mass_final");
                var audit = new StringBuilder();
                audit.AppendLine("# Projection propagation audit");
                audit.AppendLine();
                audit.AppendLine("Synthetic scene, 320x180, F1 (epsilon=0). 3 gaussians at image x = 136 / 160 / 184 px.");
                audit.AppendLine();
                var offsets = new (string id, float px)[] { ("0", 0f), ("plus8", 8f), ("minus8", -8f), ("plus0p5", 0.5f) };
                var baseCentroid = new double[3];
                var baseSplatCentroid = new double[3];
                bool gotBase = false;

                foreach (var off in offsets)
                {
                    var fr = RenderFrame(cam, off.px, 0f, true);
                    SavePng(fr.lin, Caps + "/finalRT_F1_offset_" + off.id + ".png");
                    if (haveSplatRT && fr.splat != null) SavePng(fr.splat, Caps + "/intermediate_rt/splatRT_F1_offset_" + off.id + ".png");

                    audit.AppendLine("## offset " + off.id + " (" + Fl(off.px, 3) + " px)");
                    audit.AppendLine();
                    audit.AppendLine("- `camera.projectionMatrix`      = " + M(fr.proj));
                    audit.AppendLine("- `camera.nonJitteredProjection` = " + M(fr.nonJittered));
                    audit.AppendLine("- `GL.GetGPUProjectionMatrix`    = " + M(fr.gpuProj));
                    audit.AppendLine("- proj.m02 = " + Fl(fr.proj.m02, 6) + " | nonJittered.m02 = " + Fl(fr.nonJittered.m02, 6)
                        + " | gpu.m02 = " + Fl(fr.gpuProj.m02, 6) + " | applied = -2*" + Fl(off.px, 2) + "/" + W + " = " + Fl(-2f * off.px / W, 6));
                    audit.AppendLine();

                    for (int b = 0; b < 3; b++)
                    {
                        BlobCentroid(fr.lin, BlobCenterPx[b], 10, out var cx, out var mass);
                        double sxc = double.NaN;
                        if (fr.splat != null) BlobCentroid(fr.splat, BlobCenterPx[b], 10, out sxc, out _);
                        if (!gotBase && off.px == 0f) { baseCentroid[b] = cx; baseSplatCentroid[b] = sxc; }
                        propRows.Add(string.Join(",", new[] {
                            Fl(off.px, 3), Fl(-2f * off.px / W, 6), Fl(fr.proj.m00, 5), Fl(fr.proj.m02, 6),
                            Fl(fr.nonJittered.m02, 6), Fl(fr.gpuProj.m02, 6), "blob" + b,
                            double.IsNaN(sxc) ? "NA" : Fl(sxc, 4), double.IsNaN(cx) ? "NA" : Fl(cx, 4),
                            double.IsNaN(cx) || off.px == 0f ? "0" : Fl(cx - baseCentroid[b], 4), Fl(mass, 4) }));
                        audit.AppendLine("  - blob" + b + ": splatRT centroid = " + (double.IsNaN(sxc) ? "NA" : Fl(sxc, 4))
                            + " px, finalRT centroid = " + (double.IsNaN(cx) ? "NA" : Fl(cx, 4))
                            + " px, displacement vs offset 0 = " + (double.IsNaN(cx) || off.px == 0f ? "0" : Fl(cx - baseCentroid[b], 4)) + " px");
                    }
                    audit.AppendLine();
                    if (off.px == 0f) gotBase = true;
                }

                File.WriteAllText(Proj2(Metrics + "/projection_propagation.csv"), string.Join("\n", propRows) + "\n", new UTF8Encoding(false));
                File.WriteAllText(Proj2(Logs + "/projection_propagation.md"), audit.ToString());

                // ---- D: reference validation (F1 4x4 and 8x8 jitter vs the validated spatial reference)
                var valRows = new List<string>();
                valRows.Add("n_samples,total_E_px,rel_error_vs_spatial_ref_pct,alpha_psnr_vs_spatial_ref_db,alpha_mae,note");
                // build the spatial 8x reference for comparison at this resolution
                var spatialRef = BuildSpatialRef(cam);
                double refE = SumAlpha(spatialRef) / (8.0 * 8.0);
                double spatialPsnr = PsnrAlpha(spatialRef, spatialRef, out _);
                foreach (var n in new[] { 4, 8 })
                {
                    var integ = JitterIntegral(cam, n);
                    double e = SumAlpha(integ);
                    // compare the jitter integral to the spatial reference (both at 1x pixel scale)
                    double psnr = PsnrAlpha(integ, spatialRef, out var mae);
                    valRows.Add(string.Join(",", new[] { (n * n).ToString(), Fl(e, 5),
                        Fl(100.0 * (e - Spatial8xRefE) / Spatial8xRefE, 3), Fl(psnr, 3), Fl(mae, 6),
                        "spatial8x_ref_E_measured=" + Fl(Spatial8xRefE, 6) + " (theory 1.269989)" }));
                }
                File.WriteAllText(Proj2(Metrics + "/jitter_reference_validation.csv"), string.Join("\n", valRows) + "\n", new UTF8Encoding(false));

                SetAA(cs, 0, 0.3f, 0);

                sb.Append("\"ok\":true");
                sb.Append(",\"syntheticResolution\":\"" + W + "x" + H + "\"");
                sb.Append(",\"haveSplatRT\":" + (haveSplatRT ? "true" : "false"));
                sb.Append(",\"finalAlphaSum\":" + Fl(finalA, 4));
                sb.Append(",\"splatRTalphaSum\":" + (haveSplatRT ? Fl(splatA, 4) : "\"NA\""));
                sb.Append(",\"accumulatorMaxAbsDiff\":" + Fl(maxAbs, 9));
                sb.Append(",\"accumulatorAlphaPsnr\":" + Fl(psnrAcc, 3));
                sb.Append(",\"accumulatorAlphaMae\":" + Fl(maeAcc, 9));
                sb.Append(",\"accumulatorE\":" + Fl(ea, 5) + ",\"singleFrameE\":" + Fl(eb, 5));
                sb.Append(",\"projectionCsv\":" + JsonPath(Metrics + "/projection_propagation.csv"));
                sb.Append(",\"validationCsv\":" + JsonPath(Metrics + "/jitter_reference_validation.csv"));
                sb.Append(",\"auditMd\":" + JsonPath(Logs + "/projection_propagation.md"));
                sb.Append("}");
                var text = sb.ToString();
                File.WriteAllText(Proj2(Logs + "/phase65d_run.json"), text, new UTF8Encoding(false));
                return text;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }

        static string JsonPath(string s) => "\"" + s.Replace("\\", "/") + "\"";

        static float[] BuildSpatialRef(Camera cam)
        {
            int w = W * 8, h = H * 8;
            var prevT = cam.targetTexture; var prevP = cam.projectionMatrix; var prevA = cam.aspect;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); rt.Create();
            cam.targetTexture = rt; cam.aspect = W / (float)H;
            var P = cam.projectionMatrix; P.m02 = 0; P.m12 = 0; cam.projectionMatrix = P;
            cam.Render();
            var pa = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            t.ReadPixels(new Rect(0, 0, w, h), 0, 0); t.Apply();
            RenderTexture.active = pa;
            var hi = new float[w * h * 4]; t.GetRawTextureData<float>().CopyTo(hi);
            cam.targetTexture = prevT; cam.projectionMatrix = prevP; cam.aspect = prevA;
            UnityEngine.Object.DestroyImmediate(t); rt.Release(); UnityEngine.Object.DestroyImmediate(rt);

            var lo = new float[W * H * 4];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        double s = 0;
                        for (int yy = 0; yy < 8; yy++) for (int xx = 0; xx < 8; xx++) s += hi[((y * 8 + yy) * w + x * 8 + xx) * 4 + c];
                        lo[(y * W + x) * 4 + c] = (float)(s / 64.0);
                    }
            return lo;
        }

        static float[] JitterIntegral(Camera cam, int n)
        {
            var acc = new float[W * H * 4];
            for (int iy = 0; iy < n; iy++) for (int ix = 0; ix < n; ix++)
                {
                    float jx = (ix + 0.5f) / n - 0.5f, jy = (iy + 0.5f) / n - 0.5f;
                    var f = RenderFrame(cam, jx, jy, false);
                    for (int k = 0; k < acc.Length; k++) acc[k] += f.lin[k];
                }
            float inv = 1f / (n * n);
            for (int k = 0; k < acc.Length; k++) acc[k] *= inv;
            return acc;
        }
    }
}
