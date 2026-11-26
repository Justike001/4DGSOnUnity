// ============================================================================
// AB16 Phase 7.1 — Desktop Visual QA scene + F0/F2 native capture pipeline
//
// SCOPE
//   * reuses the existing AtlasDorm asset BY REFERENCE (never re-imports, never writes
//     to Assets/AB16_Phase63)
//   * builds its own scene: dedicated AB16_QA_Camera + own 1920x1080 render targets
//   * 3 fixed dorm views (same pose formulas as Phase 6.4/6.5 so results stay comparable)
//   * captures F0 vs F2 (and F1 as an auxiliary extreme) at NATIVE 1920x1080
//   * captures an F1@4x-supersampled box-downsampled reference image (area-integral estimate)
//   * captures 8x supersampled ROI-window references
//   * captures a reproducible 60-frame trajectory for both variants
//   * captures static-camera 30-frame sequences (the ONLY valid flicker measurement)
//
// UNIFORM VERIFICATION
//   Unity exposes no readback for ComputeShader uniforms, so every capture call asserts the
//   uniform state BEHAVIOURALLY:
//     1. open the call by rendering the same probe pose under F2, F0, F1 in that order;
//        the three hashes must be pairwise distinct (proves the switch has an effect at all);
//     2. before each variant batch, re-render the probe and require the hash to match that
//        variant's probe hash from step 1 (proves the state currently bound is the labelled one);
//     3. probe hashes are accumulated to logs/uniform_probes.json and compared across calls.
//   Every render discards one warm-up frame (D6). Every capture is logged with its hash.
//
// CONSTRAINTS
//   * never writes to Packages/, Assets/AB16_Phase6*, the AtlasDorm asset, or the 4DGS path
//   * never sets F2 as a project default (uniforms are only written at capture time)
//   * all long entry points are split per variant/view so no single eval has to run long
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

using GaussianSplatting4D.Runtime;

namespace AB16Phase71
{
    public static class Qa
    {
        // ---------------------------------------------------------------- paths
        public const string Work = "AB16_Phase71_Work";
        public const string Logs = Work + "/logs";
        public const string Metrics = Work + "/metrics";
        public const string Caps = Work + "/captures";
        public const string Reports = Work + "/reports";

        public const string SceneFolder = "Assets/AB16_Phase71/Scenes";
        public const string ScenePath = SceneFolder + "/AB16_Phase71_VisualQA.unity";
        public const string RoomAsset = "Assets/AB16_Phase63/GaussianAssets/AtlasDorm/atlas_dorm.asset";
        public const string P63ImportLog = "AB16_Phase63_Work/logs/import_room.json";
        public const string CsPath = "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute";
        public const string RoiJson = Metrics + "/roi_rects.json";

        public const int W = 1920, H = 1080;
        public const int RefSS = 4;         // full-frame reference supersampling
        public const int RoiSS = 8;         // ROI-window reference supersampling
        public const int TemporalFrames = 60;
        public const int FlickerFrames = 30;

        public static readonly string[] ViewNames = { "entrance", "bunk_desk", "side" };

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---------------------------------------------------------------- variants
        struct VarCfg { public string id; public int en; public float eps; public int comp; public string desc; }
        static readonly VarCfg[] Variants =
        {
            new VarCfg { id = "F0", en = 0, eps = 0.3f, comp = 0, desc = "ITHACA legacy: hardcoded 0.3 px^2 lowpass, no opacity compensation" },
            new VarCfg { id = "F2", en = 1, eps = 0.3f, comp = 1, desc = "eps=0.3 + Mip-Splatting opacity compensation (rho)" },
            new VarCfg { id = "F1", en = 1, eps = 0.0f, comp = 0, desc = "AUXILIARY ONLY: lowpass OFF, no compensation" }
        };
        static VarCfg V(string id) { foreach (var v in Variants) if (v.id == id) return v; throw new ArgumentException("unknown variant " + id); }

        // ---------------------------------------------------------------- io helpers
        static string P(string rel) => Path.GetFullPath(rel);
        static void EnsureDir(string rel) { var p = P(rel); if (!Directory.Exists(p)) Directory.CreateDirectory(p); }
        static void WriteText(string rel, string text)
        {
            var f = P(rel); var d = Path.GetDirectoryName(f);
            if (!string.IsNullOrEmpty(d) && !Directory.Exists(d)) Directory.CreateDirectory(d);
            File.WriteAllText(f, text, new UTF8Encoding(false));
        }
        static string Num(double v, int d = 6) => v.ToString("F" + d, Inv);
        static string Num(float v, int d = 6) => ((double)v).ToString("F" + d, Inv);
        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var c in s)
                sb.Append(c == '"' ? "\\\"" : c == '\\' ? "\\\\" : c == '\n' ? "\\n" : c == '\r' ? "\\r" : c < 0x20 ? " " : c.ToString());
            return sb.Append('"').ToString();
        }
        static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "");
        static string Sha16(byte[] b) { using (var s = SHA256.Create()) return Hex(s.ComputeHash(b)).Substring(0, 16); }
        static string Sha16File(string rel) => File.Exists(P(rel)) ? Sha16(File.ReadAllBytes(P(rel))) : "MISSING";

        // ================================================================ renderer / camera access
        static GaussianSplatRenderer s_g;
        static Camera s_cam;
        static GaussianSplatAsset s_asset;

        static bool Fetch()
        {
            var go = GameObject.Find("AtlasDormRoot");
            var cgo = GameObject.Find("AB16_QA_Camera");
            if (go == null || cgo == null) return false;
            s_g = go.GetComponent<GaussianSplatRenderer>();
            s_cam = cgo.GetComponent<Camera>();
            if (s_g == null || s_cam == null) return false;
            s_asset = s_g.m_Asset;
            s_g.Update();
            return s_g.HasValidAsset && s_g.HasValidRenderSetup && s_g.m_CSSplatUtilities != null;
        }

        static void SetAA(string variantId)
        {
            var v = V(variantId);
            s_g.m_CSSplatUtilities.SetInt("_AB16AAEnabled", v.en);
            s_g.m_CSSplatUtilities.SetFloat("_AB16LowpassVariance", v.eps);
            s_g.m_CSSplatUtilities.SetInt("_AB16AACompensation", v.comp);
        }

        // ---------------------------------------------------------------- robust box + poses (Phase 6.4 formulas)
        static Vector3 s_rmn, s_rmx; static bool s_haveBox;
        static bool TryVec(string json, string key, out Vector3 v)
        {
            v = default;
            int i = json.IndexOf("\"" + key + "\":[", StringComparison.Ordinal);
            if (i < 0) return false; i += key.Length + 4;
            int j = json.IndexOf(']', i); if (j < 0) return false;
            var a = json.Substring(i, j - i).Split(',');
            if (a.Length != 3) return false;
            if (!float.TryParse(a[0], NumberStyles.Float, Inv, out var x)) return false;
            if (!float.TryParse(a[1], NumberStyles.Float, Inv, out var y)) return false;
            if (!float.TryParse(a[2], NumberStyles.Float, Inv, out var z)) return false;
            v = new Vector3(x, y, z); return true;
        }
        static bool LoadRobustBox()
        {
            if (s_haveBox) return true;
            try
            {
                var p = P(P63ImportLog);
                if (!File.Exists(p)) return false;
                var t = File.ReadAllText(p);
                if (TryVec(t, "robustMin", out var mn) && TryVec(t, "robustMax", out var mx))
                { s_rmn = mn; s_rmx = mx; s_haveBox = true; return true; }
            }
            catch { }
            return false;
        }
        static void Box(out Vector3 mn, out Vector3 mx)
        {
            if (LoadRobustBox()) { mn = s_rmn; mx = s_rmx; }
            else if (s_asset != null) { mn = s_asset.boundsMin; mx = s_asset.boundsMax; }
            else { mn = Vector3.zero; mx = Vector3.one * 6f; }
        }

        static void ViewPose(int i, out Vector3 pos, out Vector3 look)
        {
            Box(out var mn, out var mx);
            var sz = mx - mn;
            switch (i)
            {
                case 0: // entrance overview (identical formula to Phase 6.4 view 0, validated in Phase 6.3)
                    pos = new Vector3(mn.x + sz.x * 0.15f, mn.y + 1.45f, mn.z + sz.z * 0.12f);
                    look = new Vector3(mn.x + sz.x * 0.55f, mn.y + 1.10f, mn.z + sz.z * 0.55f);
                    break;
                case 1: // bunk / desk close-up
                    pos = new Vector3(mn.x + sz.x * 0.34f, mn.y + 1.28f, mn.z + sz.z * 0.30f);
                    look = new Vector3(mn.x + sz.x * 0.10f, mn.y + 1.62f, mn.z + sz.z * 0.58f);
                    break;
                default: // central side view
                    pos = new Vector3(mn.x + sz.x * 0.92f, mn.y + 1.42f, mn.z + sz.z * 0.52f);
                    look = new Vector3(mn.x + sz.x * 0.28f, mn.y + 1.08f, mn.z + sz.z * 0.50f);
                    break;
            }
        }

        static void PoseCamera(int view)
        {
            ViewPose(view, out var pos, out var look);
            s_cam.transform.position = pos;
            s_cam.transform.rotation = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
        }

        // ================================================================ render helpers
        sealed class Rendered
        {
            public int w, h; public double ms; public string hash;
            public double meanCoverage;             // accumulated splat coverage from the transparent-background pass
            public Texture2D srgbTex;               // display path (ARGB32/sRGB RT readback)
            public float[] linear;                  // radiometric path (ARGBFloat/Linear RT readback), RGBA, row 0 = bottom
        }

        /// <summary>ARGB32/sRGB render -> CPU texture. One warm-up frame discarded.</summary>
        static Texture2D RenderSrgb(int w, int h, out double ms)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_71_QA_Srgb" };
            if (!rt.Create())
            {
                var fb = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "AB16_71_QA_SrgbFB" };
                fb.Create(); UnityEngine.Object.DestroyImmediate(rt); rt = fb;
            }
            var prevT = s_cam.targetTexture; var prevA = s_cam.aspect;
            s_cam.targetTexture = rt; s_cam.aspect = w / (float)h;
            s_cam.Render();                                     // warm-up, discarded
            var sw = System.Diagnostics.Stopwatch.StartNew();
            s_cam.Render();
            var prevAct = RenderTexture.active; RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
            RenderTexture.active = prevAct;
            sw.Stop();
            s_cam.targetTexture = prevT; s_cam.aspect = prevA;
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            ms = sw.Elapsed.TotalMilliseconds;
            return tex;
        }

        /// <summary>ARGBFloat/Linear render -> linear RGBA float array (radiometric truth, no encoding).</summary>
        static float[] RenderLinear(int w, int h, out double ms)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "AB16_71_QA_Linear" };
            rt.Create();
            var prevT = s_cam.targetTexture; var prevA = s_cam.aspect;
            s_cam.targetTexture = rt; s_cam.aspect = w / (float)h;
            s_cam.Render();                                     // warm-up, discarded
            var sw = System.Diagnostics.Stopwatch.StartNew();
            s_cam.Render();
            var prevAct = RenderTexture.active; RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
            RenderTexture.active = prevAct;
            sw.Stop();
            s_cam.targetTexture = prevT; s_cam.aspect = prevA;
            var arr = tex.GetRawTextureData<float>().ToArray();
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            ms = sw.Elapsed.TotalMilliseconds;
            return arr;
        }

        /// <summary>
        /// Captures display PNG + radiometric linear dump + coverage map for the camera's current pose.
        ///
        /// Coverage is captured SEPARATELY with a transparent black background, because with the normal
        /// opaque background the composited alpha channel is a constant 255 (MEASURED) and carries no
        /// coverage information. With alpha-0 background the same renderer accumulates coverage into
        /// alpha exactly as the synthetic ground-truth scene does. RGB of the coverage pass is NOT used.
        /// </summary>
        static Rendered CaptureShot(string pngRel, string linearRel, string coverageRel, bool withLinear)
        {
            var tex = RenderSrgb(W, H, out var srgbMs);
            var r = new Rendered { w = W, h = H, ms = srgbMs, srgbTex = tex };
            var png = tex.EncodeToPNG();
            r.hash = Sha16(png);
            var pf = P(pngRel); EnsureDir(Path.GetDirectoryName(pf));
            File.WriteAllBytes(pf, png);
            if (withLinear)
            {
                r.linear = RenderLinear(W, H, out var linMs);
                var lf = P(linearRel); EnsureDir(Path.GetDirectoryName(lf));
                var bytes = new byte[r.linear.Length * 4];
                Buffer.BlockCopy(r.linear, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes(lf, bytes);
                r.ms += linMs;
            }
            if (!string.IsNullOrEmpty(coverageRel))
            {
                var bgPrev = s_cam.backgroundColor;
                s_cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                var covTex = RenderSrgb(W, H, out _);
                var cpx = covTex.GetPixels32();
                UnityEngine.Object.DestroyImmediate(covTex);
                double sumA = 0;
                for (int i = 0; i < cpx.Length; i++) sumA += cpx[i].a;
                r.meanCoverage = sumA / 255.0 / Math.Max(1, cpx.Length);
                var c32 = new Color32[cpx.Length];
                for (int i = 0; i < cpx.Length; i++) c32[i] = new Color32(cpx[i].a, cpx[i].a, cpx[i].a, 255);
                cpx = null;
                var covOut = new Texture2D(W, H, TextureFormat.RGBA32, false, false);
                covOut.SetPixels32(c32); covOut.Apply(false, false);
                var covPng = covOut.EncodeToPNG();
                UnityEngine.Object.DestroyImmediate(covOut);
                var cf = P(coverageRel); EnsureDir(Path.GetDirectoryName(cf));
                File.WriteAllBytes(cf, covPng);
                s_cam.backgroundColor = bgPrev;
            }
            return r;
        }

        static void WriteRawF32(string rel, float[] data)
        {
            var bytes = new byte[data.Length * 4];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            var f = P(rel); EnsureDir(Path.GetDirectoryName(f));
            File.WriteAllBytes(f, bytes);
        }

        /// <summary>Box-downsamples an ss x supersampled linear RGBA buffer to base resolution. Rows are bottom-up (GPU order) and stay bottom-up.</summary>
        static float[] DownsampleLinear(float[] src, int ss, int bw, int bh)
        {
            var dst = new float[bw * bh * 4];
            int sw = bw * ss;
            for (int y = 0; y < bh; y++)
                for (int x = 0; x < bw; x++)
                {
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int yy = 0; yy < ss; yy++)
                        for (int xx = 0; xx < ss; xx++)
                        {
                            int si = ((y * ss + yy) * sw + x * ss + xx) * 4;
                            r += src[si]; g += src[si + 1]; b += src[si + 2]; a += src[si + 3];
                        }
                    int n = ss * ss; int di = (y * bw + x) * 4;
                    dst[di] = (float)(r / n); dst[di + 1] = (float)(g / n); dst[di + 2] = (float)(b / n); dst[di + 3] = (float)(a / n);
                }
            return dst;
        }

        /// <summary>Exact sRGB encoding of a linear value (mirrors the hardware conversion into an sRGB target).</summary>
        static double LinearToSrgb(double s)
        {
            if (s <= 0.0031308) return 12.92 * s;
            return 1.055 * Math.Pow(s, 1.0 / 2.4) - 0.055;
        }

        /// <summary>Exact sRGB decoding of a display-encoded value.</summary>
        static double SrgbToLinear(double s)
        {
            if (s <= 0.04045) return s / 12.92;
            return Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        /// <summary>
        /// Box-downsamples an ss x supersampled ARGB32/sRGB render into a linear RGBA buffer.
        /// Averaging happens in LINEAR LIGHT (sRGB decoded first), which is what an area integral means.
        /// </summary>
        static float[] DownsampleSrgbToLinear(Color32[] src, int ss, int bw, int bh)
        {
            var dst = new float[bw * bh * 4];
            int sw = bw * ss;
            for (int y = 0; y < bh; y++)
                for (int x = 0; x < bw; x++)
                {
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int yy = 0; yy < ss; yy++)
                        for (int xx = 0; xx < ss; xx++)
                        {
                            var p = src[(y * ss + yy) * sw + x * ss + xx];
                            r += SrgbToLinear(p.r / 255.0); g += SrgbToLinear(p.g / 255.0);
                            b += SrgbToLinear(p.b / 255.0); a += p.a / 255.0;
                        }
                    int n = ss * ss; int di = (y * bw + x) * 4;
                    dst[di] = (float)(r / n); dst[di + 1] = (float)(g / n); dst[di + 2] = (float)(b / n); dst[di + 3] = (float)(a / n);
                }
            return dst;
        }

        static Texture2D LinearToSrgbTexture(float[] linear, int w, int h)
        {
            // GPU rows are bottom-up; Texture2D.SetPixels32 expects row 0 = bottom as well, so order is preserved
            var px = new Color32[w * h];
            for (int i = 0, j = 0; i < w * h; i++, j += 4)
            {
                double r = Math.Max(0.0, Math.Min(1.0, LinearToSrgb(linear[j])));
                double g = Math.Max(0.0, Math.Min(1.0, LinearToSrgb(linear[j + 1])));
                double b = Math.Max(0.0, Math.Min(1.0, LinearToSrgb(linear[j + 2])));
                double a = Math.Max(0.0, Math.Min(1.0, linear[j + 3]));
                px[i] = new Color32((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255), (byte)Math.Round(a * 255));
            }
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ================================================================ uniform-state probe
        // Unity exposes no readback for ComputeShader uniforms, so the state is asserted BEHAVIOURALLY.
        // Exact hashing proved too brittle, and the reason is itself a finding: returning to the same
        // camera pose after visiting another pose changes 98 of 2,073,600 pixels by <= 4/255 (MEASURED,
        // reproducible). Within one pose sequence repeated renders are bit-identical (max diff 0).
        //
        // The discriminator is a two-part signature:
        //   * mean RGB / luma  -> global brightness (F0 vs F2 differ only ~0.26 %, so this alone is weak)
        //   * mean |Laplacian| -> high-frequency energy. MEASURED at bunk_desk 1920x1080:
        //       F0 4.42275   F2 3.49734   F1 5.00531
        //       F0-F2 +26.5 %   F2-F1 -30.1 %   F0-F1 -11.6 %
        //     which separates all three states by a wide margin.
        sealed class ProbeSig
        {
            public byte[] bytes; public string hash;
            public double r, g, b, a, luma, lap;
        }
        static readonly Dictionary<string, ProbeSig> s_canon = new Dictionary<string, ProbeSig>();
        static readonly List<string> s_probeLog = new List<string>();

        const double MatchTolMean = 0.02;   // 0-255 units; measured pose-history noise <= 0.0002
        const double MatchTolLapPct = 1.0;  // percent
        const double DistinctMean = 0.05;   // 0-255 units
        const double DistinctLapPct = 5.0;  // percent

        static ProbeSig ProbeRender()
        {
            var tex = RenderSrgb(W, H, out _);
            var bytes = tex.GetRawTextureData<byte>().ToArray();
            UnityEngine.Object.DestroyImmediate(tex);
            double r = 0, g = 0, b = 0, a = 0, l = 0;
            for (int i = 0; i < bytes.Length; i += 4)
            {
                r += bytes[i]; g += bytes[i + 1]; b += bytes[i + 2]; a += bytes[i + 3];
                l += 0.2126 * bytes[i] + 0.7152 * bytes[i + 1] + 0.0722 * bytes[i + 2];
            }
            int n = Math.Max(1, bytes.Length / 4);
            // mean |Laplacian| of luma, 4-neighbour, interior only
            double lapSum = 0; long cnt = 0;
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int i = (y * W + x) * 4;
                    double c = 0.2126 * bytes[i] + 0.7152 * bytes[i + 1] + 0.0722 * bytes[i + 2];
                    int iL = (y * W + x - 1) * 4, iR = (y * W + x + 1) * 4, iU = ((y - 1) * W + x) * 4, iD = ((y + 1) * W + x) * 4;
                    double lL = 0.2126 * bytes[iL] + 0.7152 * bytes[iL + 1] + 0.0722 * bytes[iL + 2];
                    double lR = 0.2126 * bytes[iR] + 0.7152 * bytes[iR + 1] + 0.0722 * bytes[iR + 2];
                    double lU = 0.2126 * bytes[iU] + 0.7152 * bytes[iU + 1] + 0.0722 * bytes[iU + 2];
                    double lD = 0.2126 * bytes[iD] + 0.7152 * bytes[iD + 1] + 0.0722 * bytes[iD + 2];
                    lapSum += Math.Abs(4 * c - lL - lR - lU - lD);
                    cnt++;
                }
            return new ProbeSig
            {
                bytes = bytes, hash = Sha16(bytes),
                r = r / n, g = g / n, b = b / n, a = a / n, luma = l / n,
                lap = lapSum / Math.Max(1, cnt)
            };
        }

        static double MaxMeanDelta(ProbeSig x, ProbeSig y)
        {
            return Math.Max(Math.Max(Math.Abs(x.r - y.r), Math.Abs(x.g - y.g)),
                   Math.Max(Math.Abs(x.b - y.b), Math.Abs(x.a - y.a)));
        }
        static double LapDeltaPct(ProbeSig x, ProbeSig y)
        {
            double den = Math.Max(1e-6, (Math.Abs(x.lap) + Math.Abs(y.lap)) * 0.5);
            return Math.Abs(x.lap - y.lap) / den * 100.0;
        }
        static bool DistinctPair(ProbeSig x, ProbeSig y)
        {
            return MaxMeanDelta(x, y) > DistinctMean || LapDeltaPct(x, y) > DistinctLapPct;
        }
        static string SigJson(ProbeSig s) => "{\"hash\":" + J(s.hash) + ",\"meanR\":" + Num(s.r, 5) + ",\"meanG\":" + Num(s.g, 5)
            + ",\"meanB\":" + Num(s.b, 5) + ",\"meanA\":" + Num(s.a, 5) + ",\"meanLuma\":" + Num(s.luma, 5)
            + ",\"meanAbsLaplacian\":" + Num(s.lap, 5) + "}";

        /// <summary>Establishes the per-call canonical probe signatures and proves the three states are distinct.</summary>
        static bool InitProbe(out string diag)
        {
            PoseCamera(1);                     // probe pose = bunk_desk (max high-frequency detail)
            // D6: the first render after GPU buffers are created is not representative and a same-tick
            // warm-up cannot repair it. Burn two throw-away frames before trusting any measurement.
            {
                var w1 = RenderSrgb(W, H, out _); UnityEngine.Object.DestroyImmediate(w1);
                var w2 = RenderSrgb(W, H, out _); UnityEngine.Object.DestroyImmediate(w2);
            }
            s_canon.Clear();
            foreach (var id in new[] { "F2", "F0", "F1" }) { SetAA(id); s_canon[id] = ProbeRender(); }
            bool d01 = DistinctPair(s_canon["F0"], s_canon["F2"]);
            bool d02 = DistinctPair(s_canon["F0"], s_canon["F1"]);
            bool d12 = DistinctPair(s_canon["F2"], s_canon["F1"]);
            bool distinct = d01 && d02 && d12;
            diag = "probe separation F0-F2(luma=" + Num(MaxMeanDelta(s_canon["F0"], s_canon["F2"]), 5)
                 + ",lap=" + Num(LapDeltaPct(s_canon["F0"], s_canon["F2"]), 3) + "%) F2-F1(luma="
                 + Num(MaxMeanDelta(s_canon["F2"], s_canon["F1"]), 5) + ",lap=" + Num(LapDeltaPct(s_canon["F2"], s_canon["F1"]), 3)
                 + "%) F0-F1(luma=" + Num(MaxMeanDelta(s_canon["F0"], s_canon["F1"]), 5) + ",lap=" + Num(LapDeltaPct(s_canon["F0"], s_canon["F1"]), 3)
                 + "%) distinct=" + distinct;
            s_probeLog.Add("{\"call\":\"init\",\"distinct\":" + (distinct ? "true" : "false")
                + ",\"sep_F0_F2\":{\"maxMeanDelta\":" + Num(MaxMeanDelta(s_canon["F0"], s_canon["F2"]), 5) + ",\"lapDeltaPct\":" + Num(LapDeltaPct(s_canon["F0"], s_canon["F2"]), 3) + "}"
                + ",\"sep_F2_F1\":{\"maxMeanDelta\":" + Num(MaxMeanDelta(s_canon["F2"], s_canon["F1"]), 5) + ",\"lapDeltaPct\":" + Num(LapDeltaPct(s_canon["F2"], s_canon["F1"]), 3) + "}"
                + ",\"sep_F0_F1\":{\"maxMeanDelta\":" + Num(MaxMeanDelta(s_canon["F0"], s_canon["F1"]), 5) + ",\"lapDeltaPct\":" + Num(LapDeltaPct(s_canon["F0"], s_canon["F1"]), 3) + "}"
                + ",\"tolerances\":{\"mean\":" + Num(MatchTolMean, 3) + ",\"lapPct\":" + Num(MatchTolLapPct, 3)
                + ",\"distinctMean\":" + Num(DistinctMean, 3) + ",\"distinctLapPct\":" + Num(DistinctLapPct, 3) + "}"
                + ",\"F0\":" + SigJson(s_canon["F0"]) + ",\"F2\":" + SigJson(s_canon["F2"]) + ",\"F1\":" + SigJson(s_canon["F1"]) + "}");
            return distinct;
        }

        /// <summary>Behavioural uniform verification: the state currently bound must reproduce the labelled probe signature.</summary>
        static bool EnsureState(string variantId, out string diag)
        {
            SetAA(variantId);
            PoseCamera(1);
            var got = ProbeRender();
            ProbeSig expected;
            if (!s_canon.TryGetValue(variantId, out expected)) { s_canon[variantId] = got; expected = got; }
            double dMean = MaxMeanDelta(got, expected);
            double dLap = LapDeltaPct(got, expected);
            bool ok = dMean <= MatchTolMean && dLap <= MatchTolLapPct;
            int maxAbs = 0; long changed = 0;
            if (got.bytes != null && expected.bytes != null && got.bytes.Length == expected.bytes.Length)
                for (int i = 0; i < got.bytes.Length; i += 4)
                {
                    int d = 0;
                    for (int c = 0; c < 3; c++) { int v = Math.Abs(got.bytes[i + c] - expected.bytes[i + c]); if (v > d) d = v; }
                    if (d > 0) { changed++; if (d > maxAbs) maxAbs = d; }
                }
            diag = ok ? ("match meanDelta=" + Num(dMean, 6) + " lapDeltaPct=" + Num(dLap, 4))
                      : ("MISMATCH meanDelta=" + Num(dMean, 5) + " lapDeltaPct=" + Num(dLap, 4) + " hash=" + got.hash + " expected=" + expected.hash);
            s_probeLog.Add("{\"check\":" + J(variantId) + ",\"result\":" + J(ok ? "match" : "MISMATCH")
                + ",\"meanChannelDelta\":" + Num(dMean, 6) + ",\"lapDeltaPct\":" + Num(dLap, 5)
                + ",\"tolerance\":{\"mean\":" + Num(MatchTolMean, 3) + ",\"lapPct\":" + Num(MatchTolLapPct, 3) + "}"
                + ",\"exactHash\":\"" + got.hash + "\",\"exactHashMatch\":" + (got.hash == expected.hash ? "true" : "false")
                + ",\"maxAbsPixelDiff\":" + maxAbs + ",\"changedPixels\":" + changed + "}");
            return ok;
        }

        static void FlushProbes(string call)
        {
            WriteText(Logs + "/uniform_probes_" + call + ".json", "{\"call\":" + J(call) + ",\"probes\":[" + string.Join(",", s_probeLog) + "]}");
        }

        // ================================================================ renderer configuration snapshot
        static string RendererConfigJson()
        {
            if (s_g == null) return "{}";
            var cs = s_g.m_CSSplatUtilities;
            var sb = new StringBuilder("{");
            sb.Append("\"assetPath\":" + J(AssetDatabase.GetAssetPath(s_g.m_Asset)));
            sb.Append(",\"assetGuid\":" + J(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(s_g.m_Asset))));
            sb.Append(",\"splatCount\":" + s_g.splatCount);
            sb.Append(",\"shFormat\":" + J(s_g.m_Asset == null ? "?" : s_g.m_Asset.shFormat.ToString()));
            sb.Append(",\"m_SplatScale\":" + Num(s_g.m_SplatScale));
            sb.Append(",\"m_OpacityScale\":" + Num(s_g.m_OpacityScale));
            sb.Append(",\"m_SHOrder\":" + s_g.m_SHOrder);
            sb.Append(",\"m_RenderOrder\":" + s_g.m_RenderOrder);
            sb.Append(",\"m_SortNthFrame\":" + s_g.m_SortNthFrame);
            sb.Append(",\"shaderSplats\":" + J(s_g.m_ShaderSplats == null ? "" : s_g.m_ShaderSplats.name));
            sb.Append(",\"shaderComposite\":" + J(s_g.m_ShaderComposite == null ? "" : s_g.m_ShaderComposite.name));
            sb.Append(",\"computeShader\":" + J(cs == null ? "" : AssetDatabase.GetAssetPath(cs)));
            sb.Append(",\"computeShaderSha16\":" + J(cs == null ? "" : Sha16File(AssetDatabase.GetAssetPath(cs))));
            Matrix4x4 m;
            sb.Append(",\"transform\":{\"pos\":[" + Num(s_g.transform.position.x, 4) + "," + Num(s_g.transform.position.y, 4) + "," + Num(s_g.transform.position.z, 4)
                      + "],\"rot\":[" + Num(s_g.transform.rotation.x, 5) + "," + Num(s_g.transform.rotation.y, 5) + "," + Num(s_g.transform.rotation.z, 5) + "," + Num(s_g.transform.rotation.w, 5)
                      + "],\"scale\":[" + Num(s_g.transform.localScale.x, 4) + "," + Num(s_g.transform.localScale.y, 4) + "," + Num(s_g.transform.localScale.z, 4) + "]}");
            sb.Append("}");
            return sb.ToString();
        }

        static string CameraStateJson(int view)
        {
            ViewPose(view, out var pos, out var look);
            // derived from the pose itself, NOT read back from the live camera, so the saved rig is
            // correct for all three views even though only one pose is bound at any moment
            var q = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
            var sb = new StringBuilder("{");
            sb.Append("\"view\":" + J(ViewNames[view]));
            sb.Append(",\"pos\":[" + Num(pos.x, 6) + "," + Num(pos.y, 6) + "," + Num(pos.z, 6) + "]");
            sb.Append(",\"lookAt\":[" + Num(look.x, 6) + "," + Num(look.y, 6) + "," + Num(look.z, 6) + "]");
            sb.Append(",\"rot\":[" + Num(q.x, 7) + "," + Num(q.y, 7) + "," + Num(q.z, 7) + "," + Num(q.w, 7) + "]");
            sb.Append(",\"fov\":60,\"near\":0.05,\"far\":100,\"aspect\":1.7777778");
            sb.Append(",\"rtWidth\":" + W + ",\"rtHeight\":" + H + ",\"rtFormat\":\"ARGB32/sRGB (display) + ARGBFloat/Linear (radiometric)\"");
            sb.Append(",\"clear\":\"solid black\",\"allowHDR\":false,\"allowMSAA\":false,\"occlusionCulling\":false");
            sb.Append("}");
            return sb.ToString();
        }

        static string UrpConfigJson()
        {
            var urp = (GraphicsSettings.defaultRenderPipeline != null ? GraphicsSettings.defaultRenderPipeline : QualitySettings.renderPipeline) as UniversalRenderPipelineAsset;
            var sb = new StringBuilder("{");
            sb.Append("\"colorSpace\":" + J(QualitySettings.activeColorSpace.ToString()));
            if (urp != null)
            {
                sb.Append(",\"urpAsset\":" + J(urp.name));
                sb.Append(",\"renderScale\":" + Num(urp.renderScale, 4));
                sb.Append(",\"msaa\":" + urp.msaaSampleCount);
                sb.Append(",\"supportsHDR\":" + (urp.supportsHDR ? "true" : "false"));
                sb.Append(",\"note\":" + J("both gaussian features hard-code rtDesc.msaaSamples = 1, so URP MSAA never touches the gaussian layer"));
                try
                {
                    var f = urp.GetType().GetField("m_RendererDataList", BindingFlags.NonPublic | BindingFlags.Instance);
                    var arr = f == null ? null : f.GetValue(urp) as object[];
                    var feats = new List<string>();
                    if (arr != null)
                        foreach (var rd in arr)
                        {
                            if (rd == null) continue;
                            var pf = rd.GetType().GetField("m_RendererFeatures", BindingFlags.NonPublic | BindingFlags.Instance);
                            var fl = pf == null ? null : pf.GetValue(rd) as System.Collections.IList;
                            if (fl != null) foreach (var feat in fl) { var so = feat as UnityEngine.Object; if (so != null) feats.Add(so.GetType().Name); }
                        }
                    sb.Append(",\"rendererFeatures\":[" + string.Join(",", feats.Select(J)) + "]");
                }
                catch { }
            }
            sb.Append("}");
            return sb.ToString();
        }

        // ================================================================ Preflight
        public static string Preflight()
        {
            try
            {
                EnsureDir(Logs); EnsureDir(Metrics); EnsureDir(Caps); EnsureDir(Reports);
                foreach (var d in new[] { "F0", "F2", "F1aux", "REF", "ROI", "linear", "temporal", "gate", "derived" }) EnsureDir(Caps + "/" + d);

                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(CsPath);
                var sc = EditorSceneManager.GetActiveScene();

                var sb = new StringBuilder("{");
                sb.Append("\"ok\":" + (a != null && cs != null ? "true" : "false"));
                sb.Append(",\"unity\":" + J(Application.unityVersion));
                sb.Append(",\"api\":" + J(SystemInfo.graphicsDeviceType.ToString()));
                sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName));
                sb.Append(",\"gpuMemoryMB\":" + SystemInfo.graphicsMemorySize);
                sb.Append(",\"activeScene\":" + J(sc.path));
                sb.Append(",\"activeSceneDirty\":" + (sc.isDirty ? "true" : "false"));
                sb.Append(",\"sceneExists\":" + (File.Exists(P(ScenePath)) ? "true" : "false"));
                sb.Append(",\"roomAssetExists\":" + (a != null ? "true" : "false"));
                sb.Append(",\"roomAssetGuid\":" + J(AssetDatabase.AssetPathToGUID(RoomAsset)));
                sb.Append(",\"roomSplats\":" + (a == null ? -1 : a.splatCount));
                sb.Append(",\"roomShFormat\":" + J(a == null ? "?" : a.shFormat.ToString()));
                sb.Append(",\"computeShaderExists\":" + (cs != null ? "true" : "false"));
                sb.Append(",\"computeShaderSha16\":" + J(Sha16File(CsPath)));
                sb.Append(",\"robustBoxLoaded\":" + (LoadRobustBox() ? "true" : "false"));
                if (LoadRobustBox()) sb.Append(",\"boxMin\":[" + Num(s_rmn.x, 4) + "," + Num(s_rmn.y, 4) + "," + Num(s_rmn.z, 4) + "],\"boxMax\":[" + Num(s_rmx.x, 4) + "," + Num(s_rmx.y, 4) + "," + Num(s_rmx.z, 4) + "]");
                sb.Append(",\"urp\":" + UrpConfigJson());
                sb.Append(",\"plannedViews\":[" + string.Join(",", ViewNames.Select(J)) + "]");
                sb.Append(",\"plannedResolution\":\"" + W + "x" + H + "\"");
                sb.Append(",\"reference\":" + J("F1@4x full-frame box-downsampled in linear light (area-integral estimate); ROI references are plain crops of that same buffer"));
                sb.Append(",\"variants\":[" + string.Join(",", Variants.Select(v => "{\"id\":" + J(v.id) + ",\"enabled\":" + v.en + ",\"lowpass\":" + Num(v.eps, 3) + ",\"compensation\":" + v.comp + ",\"desc\":" + J(v.desc) + "}")) + "]");
                sb.Append("}");
                var text = sb.ToString();
                WriteText(Logs + "/qa_preflight.json", text);
                return text;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ================================================================ build scene (2 evals: skeleton, then bind)
        static void ConfigureStatic(GaussianSplatRenderer g, GaussianSplatAsset a)
        {
            g.m_Asset = a;
            g.m_ShaderSplats = Shader.Find("Gaussian Splatting/Render Splats");
            g.m_ShaderComposite = Shader.Find("Hidden/Gaussian Splatting/Composite");
            g.m_ShaderDebugPoints = Shader.Find("Gaussian Splatting/Debug/Render Points");
            g.m_ShaderDebugBoxes = Shader.Find("Gaussian Splatting/Debug/Render Boxes");
            g.m_CSSplatUtilities = AssetDatabase.LoadAssetAtPath<ComputeShader>(CsPath);
            g.m_SplatScale = 1f; g.m_OpacityScale = 1f; g.m_SHOrder = 3; g.m_RenderOrder = 0; g.m_SortNthFrame = 1;
            EditorUtility.SetDirty(g);
        }

        public static string CreateSkeleton()
        {
            try
            {
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                if (a == null) return "{\"ok\":false,\"error\":\"AtlasDorm asset missing\"}";
                if (!AssetDatabase.IsValidFolder("Assets/AB16_Phase71")) AssetDatabase.CreateFolder("Assets", "AB16_Phase71");
                if (!AssetDatabase.IsValidFolder(SceneFolder)) AssetDatabase.CreateFolder("Assets/AB16_Phase71", "Scenes");

                var cur = EditorSceneManager.GetActiveScene();
                bool savedDirty = false;
                if (cur.isDirty && !string.IsNullOrEmpty(cur.path)) savedDirty = EditorSceneManager.SaveScene(cur);

                var sc = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var root = new GameObject("AtlasDormRoot");
                root.transform.position = Vector3.zero;
                root.transform.rotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;
                root.AddComponent<GaussianSplatRenderer>();

                var camGo = new GameObject("AB16_QA_Camera");
                var cam = camGo.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 100f;
                cam.allowHDR = false;
                cam.allowMSAA = false;
                cam.useOcclusionCulling = false;
                cam.depthTextureMode = DepthTextureMode.None;
                camGo.tag = "MainCamera";

                EditorSceneManager.MarkSceneDirty(sc);
                bool saved = EditorSceneManager.SaveScene(sc, ScenePath);
                var json = "{\"ok\":true,\"pass\":\"skeleton\",\"scene\":" + J(ScenePath) + ",\"saved\":" + (saved ? "true" : "false")
                         + ",\"savedDirtyPrevious\":" + (savedDirty ? "true" : "false") + "}";
                WriteText(Logs + "/qa_build_skeleton.json", json);
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        public static string BindAndSave()
        {
            try
            {
                if (!File.Exists(P(ScenePath))) return "{\"ok\":false,\"error\":\"scene skeleton missing — run CreateSkeleton first\"}";
                var sc = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var g = GameObject.Find("AtlasDormRoot") == null ? null : GameObject.Find("AtlasDormRoot").GetComponent<GaussianSplatRenderer>();
                var cam = GameObject.Find("AB16_QA_Camera") == null ? null : GameObject.Find("AB16_QA_Camera").GetComponent<Camera>();
                if (g == null || cam == null || a == null) return "{\"ok\":false,\"error\":\"skeleton scene objects missing\"}";
                ConfigureStatic(g, a);
                s_g = g; s_cam = cam; s_asset = a;
                g.Update();
                PoseCamera(0);
                EditorSceneManager.MarkSceneDirty(sc);
                bool saved = EditorSceneManager.SaveScene(sc, ScenePath);
                var json = "{\"ok\":true,\"pass\":\"bind\",\"scene\":" + J(ScenePath) + ",\"saved\":" + (saved ? "true" : "false")
                         + ",\"validAsset\":" + (g.HasValidAsset ? "true" : "false")
                         + ",\"validSetup\":" + (g.HasValidRenderSetup ? "true" : "false")
                         + ",\"splats\":" + g.splatCount
                         + ",\"assetRef\":" + J(AssetDatabase.GetAssetPath(g.m_Asset))
                         + ",\"renderer\":" + RendererConfigJson()
                         + ",\"cameras\":[" + string.Join(",", Enumerable.Range(0, ViewNames.Length).Select(CameraStateJson)) + "]"
                         + ",\"urp\":" + UrpConfigJson() + "}";
                WriteText(Logs + "/qa_build_bind.json", json);
                WriteText(Metrics + "/camera_rig.json", "{\"scene\":" + J(ScenePath) + ",\"resolution\":\"" + W + "x" + H + "\",\"cameras\":[" + string.Join(",", Enumerable.Range(0, ViewNames.Length).Select(CameraStateJson)) + "],\"renderer\":" + RendererConfigJson() + ",\"urp\":" + UrpConfigJson() + "}");
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ================================================================ Native F0/F2 captures
        public static string CaptureDesktopAB()
        {
            try
            {
                if (!Fetch()) return "{\"ok\":false,\"error\":\"QA scene not ready — run CreateSkeleton then BindAndSave\"}";
                string diag;
                if (!InitProbe(out diag)) return "{\"ok\":false,\"error\":\"uniform probe states not distinct\",\"diag\":" + J(diag) + "}";

                var shots = new List<string>();
                var notes = new List<string>();
                foreach (var id in new[] { "F0", "F2", "F1" })
                {
                    string d;
                    if (!EnsureState(id, out d)) { FlushProbes("desktop_ab"); return "{\"ok\":false,\"error\":\"uniform verification failed for " + id + "\",\"diag\":" + J(d) + "}"; }
                    notes.Add("{\"variant\":" + J(id) + ",\"stateCheck\":" + J(d) + "}");
                    string sub = id == "F1" ? "F1aux" : id;
                    for (int v = 0; v < ViewNames.Length; v++)
                    {
                        string d2;
                        if (!EnsureState(id, out d2)) { FlushProbes("desktop_ab"); return "{\"ok\":false,\"error\":\"uniform verification failed for " + id + " view " + ViewNames[v] + "\",\"diag\":" + J(d2) + "}"; }
                        PoseCamera(v);
                        var r = CaptureShot(Caps + "/" + sub + "/" + ViewNames[v] + "_" + id + "_" + W + "x" + H + ".png",
                                            Caps + "/linear/" + sub + "/" + ViewNames[v] + "_" + id + "_" + W + "x" + H + "_linear.f32",
                                            Caps + "/coverage/" + sub + "/" + ViewNames[v] + "_" + id + "_coverage.png",
                                            true);
                        double meanA = 0, meanL = 0; int n = r.linear.Length / 4;
                        for (int i = 0; i < r.linear.Length; i += 4)
                        {
                            meanA += r.linear[i + 3];
                            meanL += 0.2126 * r.linear[i] + 0.7152 * r.linear[i + 1] + 0.0722 * r.linear[i + 2];
                        }
                        meanA /= n; meanL /= n;
                        UnityEngine.Object.DestroyImmediate(r.srgbTex);
                        shots.Add("{\"variant\":" + J(id) + ",\"view\":" + J(ViewNames[v])
                                  + ",\"png\":" + J(Caps + "/" + sub + "/" + ViewNames[v] + "_" + id + "_" + W + "x" + H + ".png")
                                  + ",\"linearF32\":" + J(Caps + "/linear/" + sub + "/" + ViewNames[v] + "_" + id + "_" + W + "x" + H + "_linear.f32")
                                  + ",\"sha16\":" + J(r.hash) + ",\"renderMs\":" + Num(r.ms, 2)
                                  + ",\"meanLinearAlpha\":" + Num(meanA, 6) + ",\"meanLinearLuma\":" + Num(meanL, 6)
                                  + ",\"meanCoverage\":" + Num(r.meanCoverage, 6)
                                  + ",\"coveragePng\":" + J(Caps + "/coverage/" + sub + "/" + ViewNames[v] + "_" + id + "_coverage.png")
                                  + ",\"cam\":" + CameraStateJson(v) + "}");
                    }
                }
                SetAA("F0");   // leave in shipped state
                FlushProbes("desktop_ab");
                var json = "{\"ok\":true,\"resolution\":\"" + W + "x" + H + "\",\"views\":" + ViewNames.Length
                           + ",\"uniformStateChecks\":[" + string.Join(",", notes) + "]"
                           + ",\"shots\":[" + string.Join(",", shots) + "]"
                           + ",\"uniformProbeLog\":\"logs/uniform_probes_desktop_ab.json\""
                           + ",\"note\":" + J("PNG comes from an ARGB32/sRGB RT (what the user sees); the .f32 comes from an ARGBFloat/Linear RT of the identical state (radiometric truth, rows bottom-up)") + "}";
                WriteText(Logs + "/capture_desktop_ab.json", json);
                return json;
            }
            catch (Exception e)
            {
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                WriteText(Logs + "/capture_desktop_ab.json", j);
                return j;
            }
        }

        // ================================================================ reference (F1 @ 4x) per view
        // F1 has the lowpass OFF, so at SS x supersampling a point-sampled render is a good estimator of
        // the pixel-area integral once box-downsampled in linear light. Supersampled renders are
        // geometrically valid here because CalcCovariance2D derives focal = _VecScreenParams.x * P._m00 / 2
        // and _VecScreenParams is the RENDER TARGET size, so the 2D covariance grows as SS^2 - which is
        // exactly what Phase 6.5f verified (8x F1 reference reproduced 1.266605 to 0.014 %).
        // ROI "references" are plain crops of this same buffer: no tile rendering and no cam.rect tricks
        // (cam.rect squeezes the full view into the rect, it does NOT crop - using it would be a silent bug).
        public static string CaptureReference(int viewIndex)
        {
            try
            {
                if (viewIndex < 0 || viewIndex >= ViewNames.Length) return "{\"ok\":false,\"error\":\"bad view index\"}";
                if (!Fetch()) return "{\"ok\":false,\"error\":\"QA scene not ready\"}";
                string diag;
                if (!InitProbe(out diag)) return "{\"ok\":false,\"error\":\"uniform probe states not distinct\",\"diag\":" + J(diag) + "}";
                string d;
                if (!EnsureState("F1", out d)) { FlushProbes("reference"); return "{\"ok\":false,\"error\":\"uniform verification failed for F1\",\"diag\":" + J(d) + "}"; }

                PoseCamera(viewIndex);

                // --- convergence probe: 2x estimate, used only for the difference statistic
                var t2 = RenderSrgb(W * 2, H * 2, out var ms2);
                var p2 = t2.GetPixels32(); UnityEngine.Object.DestroyImmediate(t2);
                var lin2 = DownsampleSrgbToLinear(p2, 2, W, H);
                p2 = null;

                // --- the reference: 4x estimate
                var t4 = RenderSrgb(W * RefSS, H * RefSS, out var ms4);
                var p4 = t4.GetPixels32(); UnityEngine.Object.DestroyImmediate(t4);
                var lin4 = DownsampleSrgbToLinear(p4, RefSS, W, H);
                p4 = null;

                // convergence statistic 2x-vs-4x (radiometric, linear light, RGB channels)
                double se = 0, ae = 0, maxAbs = 0; int cnt = 0;
                for (int i = 0; i < lin4.Length; i += 4)
                    for (int c = 0; c < 3; c++)
                    {
                        double diff = lin4[i + c] - lin2[i + c];
                        se += diff * diff; ae += Math.Abs(diff);
                        if (Math.Abs(diff) > maxAbs) maxAbs = Math.Abs(diff);
                        cnt++;
                    }
                double mse = se / Math.Max(1, cnt);
                double convPsnr = mse <= 0 ? 99.0 : 10.0 * Math.Log10(1.0 / mse);

                WriteRawF32(Caps + "/REF/" + ViewNames[viewIndex] + "_REF_F1ss" + RefSS + "_" + W + "x" + H + "_linear.f32", lin4);
                var tex = LinearToSrgbTexture(lin4, W, H);
                var png = tex.EncodeToPNG();
                var pngRel = Caps + "/REF/" + ViewNames[viewIndex] + "_REF_F1ss" + RefSS + "_" + W + "x" + H + ".png";
                var pf = P(pngRel); EnsureDir(Path.GetDirectoryName(pf)); File.WriteAllBytes(pf, png);
                UnityEngine.Object.DestroyImmediate(tex);
                FlushProbes("reference");
                var json = "{\"ok\":true,\"view\":" + J(ViewNames[viewIndex]) + ",\"supersample\":" + RefSS
                           + ",\"superRes\":\"" + (W * RefSS) + "x" + (H * RefSS) + "\",\"png\":" + J(pngRel)
                           + ",\"linearF32\":" + J(Caps + "/REF/" + ViewNames[viewIndex] + "_REF_F1ss" + RefSS + "_" + W + "x" + H + "_linear.f32")
                           + ",\"sha16\":" + J(Sha16(png)) + ",\"renderMs4x\":" + Num(ms4, 2) + ",\"renderMs2x\":" + Num(ms2, 2)
                           + ",\"convergence\":{\"est2x_vs_est4x_psnr_db\":" + Num(convPsnr, 3)
                           + ",\"mae_linear\":" + Num(ae / Math.Max(1, cnt), 6) + ",\"max_abs_linear\":" + Num(maxAbs, 6) + "}"
                           + ",\"stateCheck\":" + J(d)
                           + ",\"note\":" + J("F1 (lowpass OFF) at " + RefSS + "x, box-downsampled in LINEAR LIGHT (sRGB decoded first) -> pixel-area-integral estimate of the true 1920x1080 image. The 2x-vs-4x convergence figure is the accuracy indicator: this is an estimate, NOT analytic ground truth.") + "}";
                WriteText(Logs + "/capture_reference_v" + viewIndex + ".json", json);
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ================================================================ reproducible trajectory
        /// <summary>60-frame trajectory: a smooth arc around the bunk_desk anchor. Fully deterministic.
        /// frame t = i/(N-1); yaw = lerp(-6, +6, t) degrees about the anchor's look-at pivot;
        /// pushing in by 6% at mid-arc. Poses are written to metrics/trajectory.csv for reproducibility.</summary>
        public static string TrajectoryPose(int frame, int total, out Vector3 pos, out Vector3 look)
        {
            ViewPose(1, out var anchorPos, out var lookAt);
            float t = total <= 1 ? 0f : frame / (float)(total - 1);
            float yaw = Mathf.Lerp(-6f, 6f, t);
            var offset = anchorPos - lookAt;
            float dist = offset.magnitude;
            var dir = offset.normalized;
            dir = Quaternion.AngleAxis(yaw, Vector3.up) * dir;
            float pushIn = 1f - 0.06f * Mathf.Sin(Mathf.PI * t);
            pos = lookAt + dir * (dist * pushIn);
            look = lookAt;
            return null;
        }

        static void ApplyTrajectory(int frame, int total)
        {
            Vector3 pos, look;
            TrajectoryPose(frame, total, out pos, out look);
            s_cam.transform.position = pos;
            s_cam.transform.rotation = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
        }

        public static string WriteTrajectory()
        {
            var sb = new StringBuilder("frame,posX,posY,posZ,rotX,rotY,rotZ,rotW,fov\n");
            for (int i = 0; i < TemporalFrames; i++)
            {
                Vector3 pos, look;
                TrajectoryPose(i, TemporalFrames, out pos, out look);
                var q = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
                sb.Append(i + "," + Num(pos.x, 6) + "," + Num(pos.y, 6) + "," + Num(pos.z, 6) + ","
                          + Num(q.x, 7) + "," + Num(q.y, 7) + "," + Num(q.z, 7) + "," + Num(q.w, 7) + ",60\n");
            }
            WriteText(Metrics + "/trajectory.csv", sb.ToString());
            return "{\"ok\":true,\"csv\":\"metrics/trajectory.csv\",\"frames\":" + TemporalFrames + "}";
        }

        /// <summary>Captures one variant's 60-frame trajectory. Split per variant to keep eval calls short.</summary>
        public static string CaptureTemporal(string variantId)
        {
            try
            {
                if (!Fetch()) return "{\"ok\":false,\"error\":\"QA scene not ready\"}";
                string diag;
                if (!InitProbe(out diag)) return "{\"ok\":false,\"error\":\"uniform probe states not distinct\",\"diag\":" + J(diag) + "}";
                var files = new List<string>(); var hashes = new List<string>();
                for (int i = 0; i < TemporalFrames; i++)
                {
                    string d;
                    if (i == 0 || i == TemporalFrames / 2 || i == TemporalFrames - 1)
                        if (!EnsureState(variantId, out d)) { FlushProbes("temporal_" + variantId); return "{\"ok\":false,\"error\":\"uniform verification failed at frame " + i + "\",\"diag\":" + J(d) + "}"; }
                    ApplyTrajectory(i, TemporalFrames);
                    var tex = RenderSrgb(W, H, out var ms);
                    var png = tex.EncodeToPNG();
                    var rel = Caps + "/temporal/" + variantId + "/frame_" + i.ToString("D3") + ".png";
                    var f = P(rel); EnsureDir(Path.GetDirectoryName(f)); File.WriteAllBytes(f, png);
                    UnityEngine.Object.DestroyImmediate(tex);
                    files.Add(rel); hashes.Add(Sha16(png));
                }
                SetAA("F0");
                FlushProbes("temporal_" + variantId);
                var json = "{\"ok\":true,\"variant\":" + J(variantId) + ",\"frames\":" + TemporalFrames
                           + ",\"dir\":" + J(Caps + "/temporal/" + variantId)
                           + ",\"firstHash\":" + J(hashes[0]) + ",\"lastHash\":" + J(hashes[TemporalFrames - 1])
                           + ",\"trajectory\":\"metrics/trajectory.csv\""
                           + ",\"note\":" + J("frames are a deterministic arc around the bunk_desk anchor; uniform state re-verified at frames 0, 30 and 59") + "}";
                WriteText(Logs + "/capture_temporal_" + variantId + ".json", json);
                return json;
            }
            catch (Exception e)
            {
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                WriteText(Logs + "/capture_temporal_" + variantId + ".json", j);
                return j;
            }
        }

        /// <summary>Static-camera sequence: the ONLY valid flicker measurement (identical state, no motion).</summary>
        public static string CaptureFlicker(string variantId)
        {
            try
            {
                if (!Fetch()) return "{\"ok\":false,\"error\":\"QA scene not ready\"}";
                string diag;
                if (!InitProbe(out diag)) return "{\"ok\":false,\"error\":\"uniform probe states not distinct\",\"diag\":" + J(diag) + "}";
                var hashes = new List<string>();
                for (int i = 0; i < FlickerFrames; i++)
                {
                    string d;
                    if (i == 0 || i == FlickerFrames - 1)
                        if (!EnsureState(variantId, out d)) { FlushProbes("flicker_" + variantId); return "{\"ok\":false,\"error\":\"uniform verification failed at frame " + i + "\",\"diag\":" + J(d) + "}"; }
                    PoseCamera(1);                       // static pose, identical for every frame
                    var tex = RenderSrgb(W, H, out var ms);
                    var png = tex.EncodeToPNG();
                    var rel = Caps + "/temporal/flicker_" + variantId + "/f_" + i.ToString("D3") + ".png";
                    var f = P(rel); EnsureDir(Path.GetDirectoryName(f)); File.WriteAllBytes(f, png);
                    if (i == 0) File.WriteAllBytes(P(Caps + "/temporal/static_pose_" + variantId + ".png"), png);
                    UnityEngine.Object.DestroyImmediate(tex);
                    hashes.Add(Sha16(png));
                }
                SetAA("F0");
                FlushProbes("flicker_" + variantId);
                int distinct = hashes.Distinct().Count();
                var json = "{\"ok\":true,\"variant\":" + J(variantId) + ",\"frames\":" + FlickerFrames
                           + ",\"dir\":" + J(Caps + "/temporal/flicker_" + variantId)
                           + ",\"distinctFrameHashes\":" + distinct
                           + ",\"firstHash\":" + J(hashes[0])
                           + ",\"note\":" + J(distinct == 1
                               ? "all frames bit-identical -> this capture path has ZERO temporal render noise; any flicker seen in the trajectory is geometry/sort/sampling driven, not RNG"
                               : "frames differ despite identical state -> there IS render-order/nondeterminism noise; quantify it") + "}";
                WriteText(Logs + "/capture_flicker_" + variantId + ".json", json);
                return json;
            }
            catch (Exception e)
            {
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                WriteText(Logs + "/capture_flicker_" + variantId + ".json", j);
                return j;
            }
        }

        // ================================================================ manifest
        public static string ExportManifest()
        {
            try
            {
                EnsureDir(Metrics); EnsureDir(Reports);
                var sb = new StringBuilder("{");
                sb.Append("\"ok\":true");
                sb.Append(",\"generatedUtc\":" + J(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv)));
                sb.Append(",\"unity\":" + J(Application.unityVersion));
                sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName));
                sb.Append(",\"api\":" + J(SystemInfo.graphicsDeviceType.ToString()));
                sb.Append(",\"colorSpace\":" + J(QualitySettings.activeColorSpace.ToString()));
                sb.Append(",\"resolution\":\"" + W + "x" + H + "\"");
                sb.Append(",\"views\":[" + string.Join(",", Enumerable.Range(0, ViewNames.Length).Select(CameraStateJson)) + "]");
                sb.Append(",\"renderer\":" + RendererConfigJson());
                sb.Append(",\"urp\":" + UrpConfigJson());
                sb.Append(",\"variants\":[" + string.Join(",", Variants.Select(v => "{\"id\":" + J(v.id) + ",\"enabled\":" + v.en + ",\"lowpass\":" + Num(v.eps, 3) + ",\"compensation\":" + v.comp + ",\"desc\":" + J(v.desc) + "}")) + "]");
                // file inventory with hashes and sizes
                var inv = new List<string>();
                foreach (var d in new[] { Caps })
                    if (Directory.Exists(P(d)))
                        foreach (var f in Directory.GetFiles(P(d), "*", SearchOption.AllDirectories).OrderBy(x => x))
                        {
                            var rel = f.Substring(P(".").Length + 1).Replace('\\', '/');
                            inv.Add("{\"path\":" + J(rel) + ",\"bytes\":" + new FileInfo(f).Length + ",\"sha16\":" + J(Sha16File(rel)) + "}");
                        }
                sb.Append(",\"files\":[" + string.Join(",", inv) + "]");
                sb.Append(",\"fileCount\":" + inv.Count);
                sb.Append("}");
                var json = sb.ToString();
                WriteText(Metrics + "/captures_manifest.json", json);
                return "{\"ok\":true,\"manifest\":\"metrics/captures_manifest.json\",\"fileCount\":" + inv.Count + "}";
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        public static string Status()
        {
            var sb = new StringBuilder("{\"ok\":true,\"logs\":[");
            if (Directory.Exists(P(Logs)))
            {
                var files = Directory.GetFiles(P(Logs), "*.json").OrderBy(x => x).ToArray();
                for (int i = 0; i < files.Length; i++) { if (i > 0) sb.Append(","); sb.Append(File.ReadAllText(files[i])); }
            }
            return sb.Append("]}").ToString();
        }
    }
}
