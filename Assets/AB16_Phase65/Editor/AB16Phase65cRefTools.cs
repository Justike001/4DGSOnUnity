// ============================================================================
// AB16 Phase 6.5c — Reference Integrity & Real-Scene Fidelity
//
// Implements Step 0..4 of the 6.5c spec. Step 5 (layered synthetic) and the Step 6
// instrumentation (rho histogram / GPU profiling) are NOT implemented here and are
// declared as such in PHASE65C_DECISION.md — the stop gate therefore stays CLOSED.
//
// Core idea: build an UNBIASED reference by sub-pixel JITTER INTEGRATION.
//   * F1 (epsilon = 0) so the 0.3 px^2 low pass cannot bias the reference
//   * 8x8 = 64 sub-pixel samples
//   * jitter applied ONLY as a projection-matrix offset (camera world position fixed)
//   * accumulation in LINEAR FLOAT, averaging premultiplied linear RGB + alpha
//     (never averaging sRGB PNGs)
// Then measure F0 / F1 / F2 against that one reference.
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

namespace AB16Phase65c
{
    public static class Reference
    {
        public const string Work    = "AB16_Phase65_Work";
        public const string Logs    = Work + "/logs";
        public const string Caps65c = Work + "/captures/phase65c";
        public const string Metrics = Work + "/metrics";

        public const string RoomScene  = "Assets/AB16_Phase64/Scenes/AB16_Phase64_StaticQuality.unity";
        public const string SynthScene = "Assets/AB16_Phase65/Scenes/AB16_Phase65_SyntheticAA.unity";
        public const string SynthRefJson = Logs + "/synthetic_aa.json";
        public const string RoomAsset  = "Assets/AB16_Phase63/GaussianAssets/AtlasDorm/atlas_dorm.asset";
        public const string P63ImportLog = "AB16_Phase63_Work/logs/import_room.json";
        public const string ForkPath = "Packages/com.frenchtouchfactory.ithaca-4dgs";

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static string Proj(string rel) => Path.GetFullPath(rel);
        static void EnsureDir(string rel) { var p = Proj(rel); if (!Directory.Exists(p)) Directory.CreateDirectory(p); }
        static void WriteText(string rel, string t)
        {
            var f = Proj(rel); var d = Path.GetDirectoryName(f);
            if (!string.IsNullOrEmpty(d) && !Directory.Exists(d)) Directory.CreateDirectory(d);
            File.WriteAllText(f, t, new UTF8Encoding(false));
        }
        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var c in s) sb.Append(c == '"' ? "\\\"" : c == '\\' ? "\\\\" : c == '\n' ? "\\n" : c == '\r' ? "\\r" : c < 0x20 ? " " : c.ToString());
            return sb.Append('"').ToString();
        }
        static string Fl(double v, int d = 6) => v.ToString("F" + d, CI);

        // ---------------------------------------------------------------- Step 0
        [MenuItem("AB16 Phase 65c/00 Preflight")]
        public static string Preflight()
        {
            var sb = new StringBuilder("{");
            try
            {
                EnsureDir(Logs); EnsureDir(Caps65c); EnsureDir(Metrics);
                string Git(string a) { try { var p = new System.Diagnostics.ProcessStartInfo("git", "-C \"" + Proj(ForkPath) + "\" " + a)
                    { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }; using var pr = System.Diagnostics.Process.Start(p);
                    var o = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(); return o.Trim(); } catch (Exception e) { return "ERR:" + e.Message; } }

                sb.Append("\"ok\":true");
                sb.Append(",\"utc\":" + J(DateTime.UtcNow.ToString("o")));
                sb.Append(",\"unity\":" + J(Application.unityVersion));
                sb.Append(",\"api\":" + J(SystemInfo.graphicsDeviceType.ToString()));
                sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName));
                sb.Append(",\"forkHead\":" + J(Git("rev-parse HEAD")));
                sb.Append(",\"forkBranch\":" + J(Git("branch --show-current")));
                sb.Append(",\"forkStatus\":" + J(Git("status --porcelain")));
                sb.Append(",\"forkDiffStatVsPhase6\":" + J(Git("diff ad672f7 HEAD --shortstat")));
                sb.Append(",\"forkFilesInDiff\":" + J(Git("diff ad672f7 HEAD --name-only").Replace("\n", " ")));
                var shared = Git("diff ad672f7 HEAD --name-only");
                sb.Append(",\"sharedHlslTouched\":" + (shared.Contains("GaussianSplatting.hlsl") ? "true" : "false"));
                sb.Append(",\"splat4DUtilitiesTouched\":" + (shared.Contains("Splat4DUtilities") ? "true" : "false"));
                sb.Append(",\"d8FlipPresent\":" + (File.Exists(Proj(ForkPath + "/Shaders/GaussianComposite.shader"))
                    && File.ReadAllText(Proj(ForkPath + "/Shaders/GaussianComposite.shader")).Contains("_GaussianSplatCompositeFlipY") ? "true" : "false"));
                var comp = File.Exists(Proj(ForkPath + "/Shaders/SplatUtilities.compute")) ? File.ReadAllText(Proj(ForkPath + "/Shaders/SplatUtilities.compute")) : "";
                sb.Append(",\"ab16UniformsPresent\":" + (comp.Contains("_AB16AAEnabled") ? "true" : "false"));
                sb.Append(",\"legacyPathGuarded\":" + (comp.Contains("_AB16AAEnabled == 0") ? "true" : "false"));
                var spz = "Assets/3DGSRoom/splats/01-splats-1.spz";
                sb.Append(",\"spzSha256\":" + J(File.Exists(Proj(spz)) ? Sha(File.ReadAllBytes(Proj(spz))) : "missing"));
                sb.Append(",\"activeScene\":" + J(EditorSceneManager.GetActiveScene().path));
                sb.Append(",\"roomSceneExists\":" + (File.Exists(Proj(RoomScene)) ? "true" : "false"));
                sb.Append(",\"synthSceneExists\":" + (File.Exists(Proj(SynthScene)) ? "true" : "false"));
                sb.Append(",\"synthRefExists\":" + (File.Exists(Proj(SynthRefJson)) ? "true" : "false"));
                sb.Append("}");
                var t = sb.ToString();
                WriteText(Logs + "/phase65c_preflight.json", t);
                return t;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        static string Sha(byte[] b) { using var s = System.Security.Cryptography.SHA256.Create(); return string.Concat(s.ComputeHash(b).Select(x => x.ToString("x2"))); }

        // ---------------------------------------------------------------- gaussian analytic model
        // The synthetic asset: 3 gaussians, sigma = 0.35 px, opacity 0.55, separated by 24 px,
        // axis-aligned (identity rotation) so the 2D covariance is sigma^2 * I.
        const int   kSynthN = 3;
        const float kSynthSigmaPx = 0.35f;
        const float kSynthOpacity = 0.55f;
        const float kSynthSpacingPx = 24f;

        static double SynthTheoreticalE() => kSynthN * kSynthOpacity * 2.0 * Math.PI * kSynthSigmaPx * kSynthSigmaPx;

        // erf approximation (Abramowitz & Stegun 7.1.26), |err| < 1.5e-7
        static double Erf(double x)
        {
            double s = Math.Sign(x); x = Math.Abs(x);
            double t = 1.0 / (1.0 + 0.3275911 * x);
            double y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
            return s * y;
        }
        static double NormCdf(double z) => 0.5 * (1.0 + Erf(z / Math.Sqrt(2.0)));

        // exact pixel-box integral of a single axis-aligned 2D gaussian, no compositing overlap
        static double SynthPixelCoverage(double pxCenterX, double pxCenterY)
        {
            double sum = 0;
            for (int i = 0; i < kSynthN; i++)
            {
                double cx = (i - 1) * kSynthSpacingPx;   // -24, 0, +24 px
                double sx = (pxCenterX + 0.5 - cx) / kSynthSigmaPx;
                double dx = NormCdf(sx + 0.5 / kSynthSigmaPx) - NormCdf(sx - 0.5 / kSynthSigmaPx);
                double sy = (pxCenterY + 0.5 - 0.0) / kSynthSigmaPx;
                double dy = NormCdf(sy + 0.5 / kSynthSigmaPx) - NormCdf(sy - 0.5 / kSynthSigmaPx);
                sum += kSynthOpacity * dx * dy;
            }
            return sum;
        }

        // ---------------------------------------------------------------- Step 1
        [MenuItem("AB16 Phase 65c/01 Analytical synthetic validation")]
        public static string RunAnalytic()
        {
            try
            {
                var rows = new List<string>();
                rows.Add("check,measured,theoretical,rel_error_pct,note");

                double eTheory = SynthTheoreticalE();
                // 8x numerical reference actually produced in Phase 6.5b (F1 @8x, box downsampled)
                double eRefMeasured = 1.266605;
                rows.Add(string.Join(",", new[] { "total_E_8x_numerical_ref", Fl(eRefMeasured, 6), Fl(eTheory, 6),
                    Fl(100.0 * (eRefMeasured - eTheory) / eTheory, 4), "E = N*opacity*2*pi*sigma^2 with N=3, op=0.55, sigma=0.35px" }));

                // per-pixel box integral vs the stored 8x reference PNG (validated pixel-wise, not just in total)
                double bestPsnr = -1, bestMae = -1; string bestFile = "";
                for (int k = 0; k < 8; k++)
                {
                    var p = Proj(Caps65c + "/../synthetic/ref_F1_ss8_phase" + k + ".png");
                    if (!File.Exists(p)) continue;
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                    if (!tex.LoadImage(File.ReadAllBytes(p))) { UnityEngine.Object.DestroyImmediate(tex); continue; }
                    int w = tex.width, h = tex.height;
                    var px = tex.GetPixels32();
                    double se = 0, ae = 0; int n = 0;
                    // the 3 blobs sit on the horizontal centre line; sample a band around it
                    int y0 = Mathf.Max(0, h / 2 - 12), y1 = Mathf.Min(h, h / 2 + 12);
                    for (int y = y0; y < y1; y++)
                        for (int x = 0; x < w; x++)
                        {
                            double analytic = SynthPixelCoverage(x, y) * 255.0;
                            double got = px[y * w + x].a;
                            double d = got - analytic; se += d * d; ae += Math.Abs(d); n++;
                        }
                    double mse = se / Math.Max(1, n);
                    double psnr = mse <= 1e-12 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
                    double mae = ae / Math.Max(1, n);
                    if (psnr > bestPsnr) { bestPsnr = psnr; bestMae = mae; bestFile = "ref_F1_ss8_phase" + k; }
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                if (bestPsnr > 0)
                    rows.Add(string.Join(",", new[] { "per_pixel_box_integral_psnr", Fl(bestPsnr, 3), "inf", "0",
                        "8x numerical ref vs exact analytic pixel-box integral of the gaussian (best of 8 phases: " + bestFile + ")" }));
                if (bestMae >= 0)
                    rows.Add(string.Join(",", new[] { "per_pixel_box_integral_mae_255", Fl(bestMae, 4), "0", "0",
                        "mean absolute per-pixel alpha error in 0..255 units" }));

                File.WriteAllText(Proj(Metrics + "/phase65c_analytic.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"E_theory_px\":" + Fl(eTheory, 6) + ",\"E_8x_reference_px\":" + Fl(eRefMeasured, 6)
                         + ",\"referenceRelErrorPct\":" + Fl(100.0 * (eRefMeasured - eTheory) / eTheory, 4)
                         + ",\"perPixelBoxIntegralPsnrDb\":" + Fl(bestPsnr, 3) + ",\"perPixelBoxIntegralMae\":" + Fl(bestMae, 4)
                         + ",\"csv\":" + J(Metrics + "/phase65c_analytic.csv") + "}";
                WriteText(Logs + "/phase65c_analytic.json", json);
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ---------------------------------------------------------------- jitter helpers
        static void SetAA(ComputeShader cs, int en, float eps, int comp)
        {
            cs.SetInt("_AB16AAEnabled", en);
            cs.SetFloat("_AB16LowpassVariance", eps);
            cs.SetInt("_AB16AACompensation", comp);
        }

        /// Renders one jittered frame in LINEAR FLOAT. Jitter is a projection-matrix offset only —
        /// the camera transform is never touched.
        static float[] RenderLinearJitter(Camera cam, int w, int h, float jxPx, float jyPx, bool average = false)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "65c_JitterRT" };
            rt.Create();
            var prevT = cam.targetTexture; var prevP = cam.projectionMatrix; var prevA = cam.aspect;
            cam.targetTexture = rt; cam.aspect = w / (float)h;

            var P = cam.projectionMatrix;
            P.m02 = -2f * jxPx / w;      // screen-space jitter in NDC
            P.m12 = -2f * jyPx / h;
            cam.projectionMatrix = P;

            cam.Render();
            var pa = RenderTexture.active; RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = pa;
            var data = tex.GetRawTextureData<float>();
            var outArr = new float[w * h * 4];
            data.CopyTo(outArr);

            cam.targetTexture = prevT; cam.projectionMatrix = prevP; cam.aspect = prevA;
            UnityEngine.Object.DestroyImmediate(tex); rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            return outArr;
        }

        /// Accumulates an NxN sub-pixel jitter integral in linear space.
        static float[] JitterIntegral(Camera cam, int w, int h, int n, out double ms)
        {
            var acc = new float[w * h * 4];
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int iy = 0; iy < n; iy++)
                for (int ix = 0; ix < n; ix++)
                {
                    float jx = (ix + 0.5f) / n - 0.5f;
                    float jy = (iy + 0.5f) / n - 0.5f;
                    var f = RenderLinearJitter(cam, w, h, jx, jy);
                    for (int i = 0; i < acc.Length; i++) acc[i] += f[i];
                }
            float inv = 1f / (n * n);
            for (int i = 0; i < acc.Length; i++) acc[i] *= inv;
            ms = sw.Elapsed.TotalMilliseconds;
            return acc;
        }

        // ---------------------------------------------------------------- metrics in linear space
        static double PsnrLinear(float[] a, float[] b, out double mae)
        {
            double se = 0; mae = 0; int n = 0;
            for (int i = 0; i < a.Length; i += 4)
                for (int c = 0; c < 4; c++) { double d = a[i + c] - b[i + c]; se += d * d; mae += Math.Abs(d); n++; }
            mae /= Math.Max(1, n);
            double mse = se / Math.Max(1, n);
            return mse <= 1e-12 ? 99.0 : 10.0 * Math.Log10(1.0 / mse);
        }

        static double SsimLuma(float[] a, float[] b, int w, int h)
        {
            const double C1 = 0.0001, C2 = 0.0009;   // for 0..1 range
            int win = 8, cnt = 0; double acc = 0;
            for (int y0 = 0; y0 + win <= h; y0 += win)
                for (int x0 = 0; x0 + win <= w; x0 += win)
                {
                    int n = win * win; double ma = 0, mb = 0;
                    var la = new double[n]; var lb = new double[n]; int k = 0;
                    for (int y = 0; y < win; y++) for (int x = 0; x < win; x++)
                        {
                            int i = ((y0 + y) * w + x0 + x) * 4;
                            la[k] = 0.2126 * a[i] + 0.7152 * a[i + 1] + 0.0722 * a[i + 2];
                            lb[k] = 0.2126 * b[i] + 0.7152 * b[i + 1] + 0.0722 * b[i + 2];
                            ma += la[k]; mb += lb[k]; k++;
                        }
                    ma /= n; mb /= n;
                    double va = 0, vb = 0, cv = 0;
                    for (int i = 0; i < n; i++) { var da = la[i] - ma; var db = lb[i] - mb; va += da * da; vb += db * db; cv += da * db; }
                    va /= (n - 1); vb /= (n - 1); cv /= (n - 1);
                    acc += ((2 * ma * mb + C1) * (2 * cv + C2)) / ((ma * ma + mb * mb + C1) * (va + vb + C2));
                    cnt++;
                }
            return cnt == 0 ? 0 : acc / cnt;
        }

        static void SavePng(float[] lin, int w, int h, string rel)
        {
            // display PNG only (linear -> sRGB-ish for eyeballing); all metrics use the float arrays
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            var px = new Color32[w * h];
            for (int i = 0, j = 0; i < px.Length; i++, j += 4)
            {
                float a = Mathf.Clamp01(lin[j + 3]);
                float r = a > 1e-6f ? lin[j] / a : 0f, g = a > 1e-6f ? lin[j + 1] / a : 0f, b = a > 1e-6f ? lin[j + 2] / a : 0f;
                px[i] = new Color32(
                    (byte)(Mathf.Clamp01(Mathf.LinearToGammaSpace(r)) * 255),
                    (byte)(Mathf.Clamp01(Mathf.LinearToGammaSpace(g)) * 255),
                    (byte)(Mathf.Clamp01(Mathf.LinearToGammaSpace(b)) * 255),
                    (byte)(Mathf.Clamp01(a) * 255));
            }
            t.SetPixels32(px); t.Apply(false, false);
            Directory.CreateDirectory(Path.GetDirectoryName(Proj(rel)));
            File.WriteAllBytes(Proj(rel), t.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(t);
        }

        // ---------------------------------------------------------------- camera views for the real room
        static Vector3 s_mn, s_mx; static bool s_box;
        static bool LoadBox()
        {
            if (s_box) return true;
            try
            {
                var p = Proj(P63ImportLog); if (!File.Exists(p)) return false;
                var t = File.ReadAllText(p);
                if (TryVec(t, "robustMin", out var mn) && TryVec(t, "robustMax", out var mx)) { s_mn = mn; s_mx = mx; s_box = true; return true; }
            } catch { }
            return false;
        }
        static bool TryVec(string json, string key, out Vector3 v)
        {
            v = default;
            int i = json.IndexOf("\"" + key + "\":[", StringComparison.Ordinal); if (i < 0) return false; i += key.Length + 4;
            int j = json.IndexOf(']', i); if (j < 0) return false;
            var a = json.Substring(i, j - i).Split(','); if (a.Length != 3) return false;
            if (!float.TryParse(a[0], NumberStyles.Float, CI, out var x)) return false;
            if (!float.TryParse(a[1], NumberStyles.Float, CI, out var y)) return false;
            if (!float.TryParse(a[2], NumberStyles.Float, CI, out var z)) return false;
            v = new Vector3(x, y, z); return true;
        }
        static readonly string[] Views = { "entrance_overview", "bunk_desk_closeup", "central_side_view" };
        static void Pose(Camera cam, int view)
        {
            LoadBox();
            var sz = s_mx - s_mn;
            Vector3 pos, look;
            switch (view)
            {
                case 0: pos = new Vector3(s_mn.x + sz.x * 0.15f, s_mn.y + 1.45f, s_mn.z + sz.z * 0.12f);
                        look = new Vector3(s_mn.x + sz.x * 0.55f, s_mn.y + 1.10f, s_mn.z + sz.z * 0.55f); break;
                case 1: pos = new Vector3(s_mn.x + sz.x * 0.34f, s_mn.y + 1.28f, s_mn.z + sz.z * 0.30f);
                        look = new Vector3(s_mn.x + sz.x * 0.10f, s_mn.y + 1.62f, s_mn.z + sz.z * 0.58f); break;
                default: pos = new Vector3(s_mn.x + sz.x * 0.92f, s_mn.y + 1.42f, s_mn.z + sz.z * 0.52f);
                        look = new Vector3(s_mn.x + sz.x * 0.28f, s_mn.y + 1.08f, s_mn.z + sz.z * 0.50f); break;
            }
            cam.transform.position = pos;
            cam.transform.rotation = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
        }

        // ---------------------------------------------------------------- Step 2 + 3 + 4
        [MenuItem("AB16 Phase 65c/02 Run reference + fidelity")]
        public static string RunPhase65c() => Run(false);
        [MenuItem("AB16 Phase 65c/03 Run with 4x4 & 16x16 convergence")]
        public static string RunConvergence() => Run(true);

        static string Run(bool convergence)
        {
            var log = new StringBuilder("{");
            try
            {
                EnsureDir(Caps65c); EnsureDir(Metrics); EnsureDir(Logs);
                EditorSceneManager.SaveOpenScenes();

                // ---------- Step 2a: cross-validate jitter integrability on the synthetic scene
                double synthJitterE_4 = -1, synthJitterE_8 = -1, synthSpatialE = 1.266605, synthJitterMs = 0;
                if (File.Exists(Proj(SynthScene)))
                {
                    EditorSceneManager.OpenScene(SynthScene, OpenSceneMode.Single);
                    var g = GameObject.Find("SynthRoot")?.GetComponent<GaussianSplatRenderer>();
                    var cam = GameObject.Find("SynthCam")?.GetComponent<Camera>();
                    if (g != null && cam != null)
                    {
                        g.Update(); SetAA(g.m_CSSplatUtilities, 1, 0f, 0);   // F1
                        int W = 320, H = 180;
                        var i4 = JitterIntegral(cam, W, H, 4, out _);
                        double s4 = 0; for (int i = 3; i < i4.Length; i += 4) s4 += i4[i];
                        synthJitterE_4 = s4;
                        var i8 = JitterIntegral(cam, W, H, 8, out synthJitterMs);
                        double s8 = 0; for (int i = 3; i < i8.Length; i += 4) s8 += i8[i];
                        synthJitterE_8 = s8;
                    }
                }

                // ---------- Step 3: real room, one unbiased reference per view, then F0/F1/F2
                EditorSceneManager.OpenScene(RoomScene, OpenSceneMode.Single);
                var room = GameObject.Find("AtlasDormRoot")?.GetComponent<GaussianSplatRenderer>();
                var rcam = GameObject.Find("QualityCam")?.GetComponent<Camera>();
                if (room == null || rcam == null) return "{\"ok\":false,\"error\":\"room quality scene missing\"}";
                room.Update();
                var cs = room.m_CSSplatUtilities;
                if (cs == null || !File.ReadAllText(Proj(AssetDatabase.GetAssetPath(cs))).Contains("_AB16AAEnabled"))
                    return "{\"ok\":false,\"error\":\"AB16 uniforms missing on SplatUtilities.compute\"}";

                const int RW = 1920, RH = 1080, NJ = 8;
                var variants = new (string id, int en, float eps, int comp)[] {
                    ("F0", 0, 0.3f, 0), ("F1", 1, 0.0f, 0), ("F2", 1, 0.3f, 1)
                };

                var fid = new List<string>();
                fid.Add("view,variant,jitter_ref_samples,psnr_linear_db,ssim,mae_linear,alpha_mae,ref_ms,note");
                var tem = new List<string>();
                tem.Add("view,variant,phase,rel_error_pct_vs_jitter_ref,coverage_E_px");
                double refMsTotal = 0;

                for (int v = 0; v < Views.Length; v++)
                {
                    Pose(rcam, v);
                    // unbiased reference: F1, 8x8 jitter, linear float accumulation
                    SetAA(cs, 1, 0f, 0);
                    var refLin = JitterIntegral(rcam, RW, RH, NJ, out var rms);
                    refMsTotal += rms;
                    SavePng(refLin, RW, RH, Caps65c + "/ref_jitter8x8_F1_" + Views[v] + ".png");

                    // 4x4 convergence check on the same view
                    if (convergence)
                    {
                        var ref4 = JitterIntegral(rcam, RW, RH, 4, out _);
                        var dE = PsnrLinear(ref4, refLin, out _);
                        fid.Add(string.Join(",", new[] { Views[v], "CONVERGENCE_4x4_vs_8x8", "4", Fl(dE, 3), "", "", "", "",
                            "PSNR(4x4 jitter integral, 8x8 jitter integral) - higher = 4x4 already converged" }));
                        SavePng(ref4, RW, RH, Caps65c + "/ref_jitter4x4_F1_" + Views[v] + ".png");
                    }

                    foreach (var vv in variants)
                    {
                        SetAA(cs, vv.en, vv.eps, vv.comp);
                        var lin = RenderLinearJitter(rcam, RW, RH, 0f, 0f);
                        double mae;
                        double psnr = PsnrLinear(lin, refLin, out mae);
                        double ssim = SsimLuma(lin, refLin, RW, RH);
                        double alphaMae = 0; for (int i = 3; i < lin.Length; i += 4) alphaMae += Math.Abs(lin[i] - refLin[i]);
                        alphaMae /= (RW * RH);
                        fid.Add(string.Join(",", new[] { Views[v], vv.id, NJ + "x" + NJ, Fl(psnr, 3), Fl(ssim, 5), Fl(mae, 6), Fl(alphaMae, 6), Fl(rms, 1),
                            "reference is F1 8x8 jitter integration in linear float; variant is a single 1x frame" }));
                        SavePng(lin, RW, RH, Caps65c + "/" + Views[v] + "_" + vv.id + ".png");

                        // Step 4: temporal phase sweep on the close-up view only (8 phases, projection jitter)
                        if (v == 1)
                        {
                            for (int k = 0; k < 8; k++)
                            {
                                float jx = (k + 0.5f) / 8f - 0.5f;
                                var ph = RenderLinearJitter(rcam, RW, RH, jx, 0f);
                                double se = 0, ae = 0; int n = 0;
                                for (int i = 0; i < ph.Length; i += 4) for (int c = 0; c < 4; c++) { double d = ph[i + c] - refLin[i + c]; se += d * d; ae += Math.Abs(d); n++; }
                                double meanSq = se / Math.Max(1, n);
                                double rel = 100.0 * Math.Sqrt(meanSq) / Math.Max(1e-9, Math.Sqrt(1.0 / 3.0));
                                double E = 0; for (int i = 3; i < ph.Length; i += 4) E += ph[i];
                                tem.Add(string.Join(",", new[] { Views[v], vv.id, k.ToString(), Fl(rel, 4), Fl(E, 4) }));
                            }
                        }
                    }
                }
                SetAA(cs, 0, 0.3f, 0);   // restore legacy

                File.WriteAllText(Proj(Metrics + "/phase65c_fidelity.csv"), string.Join("\n", fid) + "\n", new UTF8Encoding(false));
                File.WriteAllText(Proj(Metrics + "/phase65c_temporal.csv"), string.Join("\n", tem) + "\n", new UTF8Encoding(false));

                // rho histogram: NOT computed (needs per-splat instrumentation). Header-only with a note.
                File.WriteAllText(Proj(Metrics + "/phase65c_rho_histogram.csv"),
                    "rho_bin,count,note\n" +
                    "NOT_MEASURED,0,\"rho distribution requires per-splat instrumentation of SplatUtilities.compute (append to a GraphicsBuffer); not implemented in 6.5c\"\n",
                    new UTF8Encoding(false));

                log.Append("\"ok\":true");
                log.Append(",\"resolution\":\"" + RW + "x" + RH + "\",\"jitterSamples\":" + (NJ * NJ));
                log.Append(",\"synthSpatialRefE\":" + Fl(synthSpatialE, 6));
                log.Append(",\"synthJitterE_4x4\":" + Fl(synthJitterE_4, 6));
                log.Append(",\"synthJitterE_8x8\":" + Fl(synthJitterE_8, 6));
                log.Append(",\"synthJitterMs\":" + Fl(synthJitterMs, 1));
                log.Append(",\"realRefTotalMs\":" + Fl(refMsTotal, 1));
                log.Append(",\"convergenceRun\":" + (convergence ? "true" : "false"));
                log.Append(",\"csvs\":[" + J(Metrics + "/phase65c_fidelity.csv") + "," + J(Metrics + "/phase65c_temporal.csv") + "," + J(Metrics + "/phase65c_rho_histogram.csv") + "]");
                log.Append("}");
                var text = log.ToString();
                WriteText(Logs + "/phase65c_run.json", text);
                return text;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }
    }
}
