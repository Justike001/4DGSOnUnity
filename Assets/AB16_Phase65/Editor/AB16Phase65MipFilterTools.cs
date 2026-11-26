// ============================================================================
// AB16 Phase 6.5 — screen-space Gaussian filtering & opacity compensation.
//
// Experiment is deliberately narrow (first round): F0 / F1 / F2 only.
//   F0 : _AB16AAEnabled = 0                       legacy ITHACA (eps 0.3, no compensation)
//   F1 : enabled, eps = 0.0, compensation OFF     isolates the effect of the existing low pass
//   F2 : enabled, eps = 0.3, compensation ON      primary candidate (Mip-Splatting style)
// Optional second round via extended=true: F3 (eps 0.1 + comp), F4 (eps 0.5 + comp).
//
// Only the STATIC path is affected. The uniforms live in SplatUtilities.compute (static-only);
// the shared GaussianSplatting.hlsl is not modified and the 4D renderer is untouched.
//
// Every capture path: 1280x720 and 1920x1080 RenderTexture PNG (Game view is NOT used for
// quality judgement). High-sampling reference = F0 rendered at 2x and box-downsampled.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

using GaussianSplatting4D.Runtime;

namespace AB16Phase65
{
    public static class MipFilter
    {
        public const string Work    = "AB16_Phase65_Work";
        public const string Logs    = Work + "/logs";
        public const string Caps    = Work + "/captures";
        public const string Metrics = Work + "/metrics";
        public const string Reports = Work + "/reports";

        // reuse the Phase 6.4 static-only quality scene (same room, same camera, no actor)
        public const string ScenePath = "Assets/AB16_Phase64/Scenes/AB16_Phase64_StaticQuality.unity";
        public const string RoomAsset = "Assets/AB16_Phase63/GaussianAssets/AtlasDorm/atlas_dorm.asset";
        public const string P63ImportLog = "AB16_Phase63_Work/logs/import_room.json";
        public const string P65ReportLog = Work + "/logs/mip_filter_ab.json";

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
        static string F(double v, int d = 5) => v.ToString("F" + d, CI);

        sealed class Op { public string n; public string ph = "init"; public bool done, ok, run; public DateTime t0 = DateTime.UtcNow; public string msg = "", pl = "{}"; }
        static readonly Dictionary<string, Op> s_ops = new Dictionary<string, Op>();
        static Op O(string n) { if (!s_ops.TryGetValue(n, out var o)) { o = new Op { n = n }; s_ops[n] = o; } return o; }
        static void Flush(Op o) => WriteText(Logs + "/" + o.n + ".status.json",
            "{\"op\":" + J(o.n) + ",\"phase\":" + J(o.ph) + ",\"done\":" + (o.done ? "true" : "false") + ",\"ok\":" + (o.ok ? "true" : "false")
            + ",\"running\":" + (o.run ? "true" : "false") + ",\"elapsedSec\":" + F((DateTime.UtcNow - o.t0).TotalSeconds, 2)
            + ",\"message\":" + J(o.msg) + ",\"payload\":" + o.pl + "}");
        static void Ph(Op o, string p, string m = null) { o.ph = p; if (m != null) o.msg = m; Flush(o); }
        static void End(Op o, bool ok, string pl, string m) { o.done = true; o.ok = ok; o.run = false; o.ph = ok ? "done" : "failed"; o.pl = pl ?? "{}"; o.msg = m; Flush(o); }

        public static string Status()
        {
            EnsureDir(Logs);
            var parts = Directory.GetFiles(Proj(Logs), "*.status.json").OrderBy(x => x).Select(File.ReadAllText);
            return "{\"ok\":true,\"ops\":[" + string.Join(",", parts) + "]}";
        }

        // ---------------------------------------------------------------- scene / renderer
        static GaussianSplatRenderer Rend()
        {
            var go = GameObject.Find("AtlasDormRoot");
            return go == null ? null : go.GetComponent<GaussianSplatRenderer>();
        }

        public static string OpenScene()
        {
            if (EditorSceneManager.GetActiveScene().path != ScenePath)
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var g = Rend();
            if (g == null) return "{\"ok\":false,\"error\":\"AtlasDormRoot missing — build the Phase 6.4 quality scene first\"}";
            g.Update();
            return "{\"ok\":true,\"valid\":" + (g.HasValidRenderSetup ? "true" : "false") + ",\"splats\":" + g.splatCount + "}";
        }

        // ---------------------------------------------------------------- AB16 uniforms
        static readonly string[] kUniforms = { "_AB16AAEnabled", "_AB16LowpassVariance", "_AB16AACompensation" };

        static bool HasAB16Uniforms(ComputeShader cs)
        {
            if (cs == null) return false;
            // ComputeShader.SetInt on an unknown uniform is silently ignored in Unity, so it cannot be
            // used as a probe. Verify the compiled source instead (the uniform must exist in the .compute).
            var path = AssetDatabase.GetAssetPath(cs);
            var full = Proj(path);
            if (!File.Exists(full)) return false;
            return File.ReadAllText(full).Contains("_AB16AAEnabled");
        }

        static void SetAA(ComputeShader cs, int enabled, float eps, int comp)
        {
            if (cs == null) return;
            cs.SetInt("_AB16AAEnabled", enabled);
            cs.SetFloat("_AB16LowpassVariance", eps);
            cs.SetInt("_AB16AACompensation", comp);
        }
        static void ResetAA(ComputeShader cs) { SetAA(cs, 0, 0.3f, 0); }   // legacy == F0

        // ---------------------------------------------------------------- capture
        sealed class Shot { public string id, path; public long partial, empty, opaque; public double meanA, ms; }

        static Texture2D RenderRaw(Camera cam, int w, int h, int ss, Color clear, out double ms)
        {
            int rw = w * ss, rh = h * ss;
            var prevClear = cam.clearFlags; var prevBg = cam.backgroundColor;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = clear;

            var rt = new RenderTexture(rw, rh, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_65_RT" };
            rt.Create();
            var prevT = cam.targetTexture; var prevA = cam.aspect;
            cam.targetTexture = rt; cam.aspect = w / (float)h;
            cam.Render();                                    // D6 warm-up, discarded
            var sw = System.Diagnostics.Stopwatch.StartNew();
            cam.Render();
            var pa = RenderTexture.active; RenderTexture.active = rt;
            var tex = new Texture2D(rw, rh, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, rw, rh), 0, 0);
            tex.Apply(); RenderTexture.active = pa;
            sw.Stop(); ms = sw.Elapsed.TotalMilliseconds;

            cam.targetTexture = prevT; cam.aspect = prevA;
            cam.clearFlags = prevClear; cam.backgroundColor = prevBg;
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);

            if (ss > 1) { var d = Down(tex, w, h); UnityEngine.Object.DestroyImmediate(tex); tex = d; }
            return tex;
        }

        static Texture2D Down(Texture2D src, int w, int h)
        {
            var dst = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            var sp = src.GetPixels32(); var dp = new Color32[w * h]; int f = src.width / w;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0, c = 0;
                    for (int yy = 0; yy < f; yy++) for (int xx = 0; xx < f; xx++) { var p = sp[(y * f + yy) * src.width + x * f + xx]; r += p.r; g += p.g; b += p.b; a += p.a; c++; }
                    dp[y * w + x] = new Color32((byte)(r / c), (byte)(g / c), (byte)(b / c), (byte)(a / c));
                }
            dst.SetPixels32(dp); dst.Apply(false, false); return dst;
        }

        static Shot Save(string rel, Texture2D tex, double ms)
        {
            var px = tex.GetPixels32();
            long partial = 0, empty = 0, opaque = 0; double sa = 0;
            for (int i = 0; i < px.Length; i++)
            {
                sa += px[i].a;
                if (px[i].a <= 8) empty++;
                else if (px[i].a < 250) partial++;
                else opaque++;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Proj(rel)));
            File.WriteAllBytes(Proj(rel), tex.EncodeToPNG());
            return new Shot
            {
                id = Path.GetFileNameWithoutExtension(rel), path = rel, ms = ms,
                partial = partial, empty = empty, opaque = opaque, meanA = sa / Math.Max(1, px.Length)
            };
        }

        static Texture2D LoadTex(string rel)
        {
            var p = Proj(rel); if (!File.Exists(p)) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            if (!t.LoadImage(File.ReadAllBytes(p))) { UnityEngine.Object.DestroyImmediate(t); return null; }
            return t;
        }

        // ---------------------------------------------------------------- camera views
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
        static void Pose(Camera cam, int view, GaussianSplatAsset a, float lateralShift = 0f)
        {
            if (!LoadBox() && a != null) { s_mn = a.boundsMin; s_mx = a.boundsMax; }
            var sz = s_mx - s_mn;
            Vector3 pos, look;
            switch (view)
            {
                case 0:
                    pos = new Vector3(s_mn.x + sz.x * 0.15f, s_mn.y + 1.45f, s_mn.z + sz.z * 0.12f);
                    look = new Vector3(s_mn.x + sz.x * 0.55f, s_mn.y + 1.10f, s_mn.z + sz.z * 0.55f); break;
                case 1:
                    pos = new Vector3(s_mn.x + sz.x * 0.34f, s_mn.y + 1.28f, s_mn.z + sz.z * 0.30f);
                    look = new Vector3(s_mn.x + sz.x * 0.10f, s_mn.y + 1.62f, s_mn.z + sz.z * 0.58f); break;
                default:
                    pos = new Vector3(s_mn.x + sz.x * 0.92f, s_mn.y + 1.42f, s_mn.z + sz.z * 0.52f);
                    look = new Vector3(s_mn.x + sz.x * 0.28f, s_mn.y + 1.08f, s_mn.z + sz.z * 0.50f); break;
            }
            var rot = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
            if (lateralShift != 0f) pos += rot * new Vector3(lateralShift, 0f, 0f);   // sub-pixel-ish lateral nudge
            cam.transform.position = pos;
            cam.transform.rotation = rot;
        }

        static readonly string[] Views = { "entrance_overview", "bunk_desk_closeup", "central_side_view" };

        // ---------------------------------------------------------------- ROI
        // fractions in texture space (v from BOTTOM). Chosen from the validated bunk close-up:
        //   bunk frame / thin metal bars : upper right
        //   flat door panel / wall       : left, mid
        static void EdgeEnergy(Color32[] px, int w, int h, float u0, float v0, float u1, float v1,
                                out double meanGrad, out double meanLuma)
        {
            int x0 = (int)(u0 * w), x1 = (int)(u1 * w), y0 = (int)(v0 * h), y1 = (int)(v1 * h);
            x0 = Mathf.Clamp(x0, 1, w - 2); x1 = Mathf.Clamp(x1, x0 + 1, w - 1);
            y0 = Mathf.Clamp(y0, 1, h - 2); y1 = Mathf.Clamp(y1, y0 + 1, h - 1);
            double g = 0, l = 0; int n = 0;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++)
                {
                    int i = y * w + x;
                    double L(int xx, int yy) { var c = px[yy * w + xx]; return 0.299 * c.r + 0.587 * c.g + 0.114 * c.b; }
                    double gx = L(x + 1, y) - L(x - 1, y), gy = L(x, y + 1) - L(x, y - 1);
                    g += Math.Sqrt(gx * gx + gy * gy); l += L(x, y); n++;
                }
            meanGrad = n > 0 ? g / n : 0; meanLuma = n > 0 ? l / n : 0;
        }

        static double Psnr(Color32[] a, Color32[] b)
        {
            double se = 0; int n = a.Length * 3;
            for (int i = 0; i < a.Length; i++)
            {
                int dr = a[i].r - b[i].r, dg = a[i].g - b[i].g, db = a[i].b - b[i].b;
                se += dr * dr + dg * dg + db * db;
            }
            double mse = se / Math.Max(1, n);
            return mse <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
        }

        static double Ssim(Color32[] a, Color32[] b, int w, int h)
        {
            const double C1 = 6.5025, C2 = 58.5225;
            int win = 8, cnt = 0; double acc = 0;
            for (int y0 = 0; y0 + win <= h; y0 += win)
                for (int x0 = 0; x0 + win <= w; x0 += win)
                {
                    int n = win * win; double ma = 0, mb = 0;
                    var la = new double[n]; var lb = new double[n]; int k = 0;
                    for (int y = 0; y < win; y++) for (int x = 0; x < win; x++)
                        {
                            var pa = a[(y0 + y) * w + x0 + x]; var pb = b[(y0 + y) * w + x0 + x];
                            la[k] = 0.299 * pa.r + 0.587 * pa.g + 0.114 * pa.b;
                            lb[k] = 0.299 * pb.r + 0.587 * pb.g + 0.114 * pb.b;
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

        // ================================================================ RunMipFilterAB
        [MenuItem("AB16 Phase 65/01 Run F0/F1/F2")]
        public static string RunMipFilterAB() => Run(false);
        [MenuItem("AB16 Phase 65/02 Run F0..F4")]
        public static string RunMipFilterABExtended() => Run(true);

        static string Run(bool extended)
        {
            var op = O("mip_filter_ab"); op.run = true; op.t0 = DateTime.UtcNow; Ph(op, "preparing");
            try
            {
                foreach (var d in new[] { "f0", "f1", "f2", "f3", "f4", "reference", "alpha", "flicker" }) EnsureDir(Caps + "/" + d);
                EnsureDir(Metrics); EnsureDir(Reports); EnsureDir(Logs);
                EditorSceneManager.SaveOpenScenes();

                var open = OpenScene();
                if (open.Contains("\"ok\":false")) { End(op, false, open, "scene not ready"); return open; }

                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var g = Rend();
                var cs = g.m_CSSplatUtilities;
                if (!HasAB16Uniforms(cs))
                {
                    var e = "{\"ok\":false,\"error\":\"_AB16AAEnabled uniform not found on SplatUtilities.compute — shader not recompiled?\"}";
                    End(op, false, e, "AB16 uniforms missing"); return e;
                }
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();

                var variants = new List<(string id, int en, float eps, int comp)>
                {
                    ("F0", 0, 0.3f, 0),
                    ("F1", 1, 0.0f, 0),
                    ("F2", 1, 0.3f, 1),
                };
                if (extended) { variants.Add(("F3", 1, 0.1f, 1)); variants.Add(("F4", 1, 0.5f, 1)); }

                var shots = new List<string>();
                const int W = 1920, H = 1080;

                // ---------- high-sampling reference: F0 at 2x, box-downsampled to WxH
                ResetAA(cs);
                Ph(op, "reference");
                foreach (var v in new[] { 0, 1, 2 })
                {
                    Pose(cam, v, a);
                    var tex = RenderRaw(cam, W, H, 2, Color.black, out var ms);
                    var s = Save(Caps + "/reference/ref_" + Views[v] + "_" + W + "x" + H + ".png", tex, ms);
                    UnityEngine.Object.DestroyImmediate(tex);
                    shots.Add("{\"ref\":" + J(s.id) + ",\"ms\":" + F(s.ms, 2) + "}");
                }

                // ---------- variants: 1x colour + transparent-clear alpha + flicker pair
                foreach (var vv in variants)
                {
                    Ph(op, vv.id, "eps=" + F(vv.eps, 2) + " comp=" + vv.comp);
                    SetAA(cs, vv.en, vv.eps, vv.comp);
                    var grp = vv.id.ToLowerInvariant();

                    foreach (var v in new[] { 0, 1, 2 })
                    {
                        Pose(cam, v, a);
                        var tex = RenderRaw(cam, W, H, 1, Color.black, out var ms);
                        var s = Save(Caps + "/" + grp + "/" + vv.id + "_" + Views[v] + "_" + W + "x" + H + ".png", tex, ms);
                        UnityEngine.Object.DestroyImmediate(tex);
                        shots.Add("{\"variant\":" + J(vv.id) + ",\"view\":" + J(Views[v]) + ",\"ms\":" + F(s.ms, 2) + "}");
                    }

                    // coverage alpha: transparent clear so the final alpha is the accumulated splat coverage
                    // (the intermediate _GaussianSplatRT is a render-graph transient and cannot be sampled here)
                    Pose(cam, 0, a);
                    var at = RenderRaw(cam, W, H, 1, new Color(0f, 0f, 0f, 0f), out var ams);
                    var ashot = Save(Caps + "/alpha/" + vv.id + "_coverage_alpha.png", at, ams);
                    UnityEngine.Object.DestroyImmediate(at);
                    shots.Add("{\"alphaVariant\":" + J(vv.id) + ",\"meanA\":" + F(ashot.meanA, 3)
                            + ",\"partial\":" + ashot.partial + ",\"opaque\":" + ashot.opaque + ",\"empty\":" + ashot.empty + "}");

                    // flicker: same view, camera nudged 2 cm laterally
                    Pose(cam, 1, a, 0f);
                    var f0 = RenderRaw(cam, 1280, 720, 1, Color.black, out _);
                    Save(Caps + "/flicker/" + vv.id + "_shift0.png", f0, 0);
                    UnityEngine.Object.DestroyImmediate(f0);
                    Pose(cam, 1, a, 0.02f);
                    var f1 = RenderRaw(cam, 1280, 720, 1, Color.black, out _);
                    Save(Caps + "/flicker/" + vv.id + "_shift2cm.png", f1, 0);
                    UnityEngine.Object.DestroyImmediate(f1);

                    // also 1280x720 colour set for the lower fixed resolution
                    foreach (var v in new[] { 0, 1, 2 })
                    {
                        Pose(cam, v, a);
                        var tex = RenderRaw(cam, 1280, 720, 1, Color.black, out _);
                        Save(Caps + "/" + grp + "/" + vv.id + "_" + Views[v] + "_1280x720.png", tex, 0);
                        UnityEngine.Object.DestroyImmediate(tex);
                    }
                }

                ResetAA(cs);   // restore shipped behaviour
                Ph(op, "metrics");

                // ---------- metrics
                var rows = new List<string>();
                rows.Add("variant,resolution,metric,view,value_a,value_b,psnr_db_vs_ref,ssim_vs_ref,note");

                foreach (var vv in variants)
                {
                    var grp = vv.id.ToLowerInvariant();
                    for (int vi = 0; vi < 3; vi++)
                    {
                        var vn = Views[vi];
                        var refT = LoadTex(Caps + "/reference/ref_" + vn + "_" + W + "x" + H + ".png");
                        var varT = LoadTex(Caps + "/" + grp + "/" + vv.id + "_" + vn + "_" + W + "x" + H + ".png");
                        var f0T = LoadTex(Caps + "/f0/F0_" + vn + "_" + W + "x" + H + ".png");
                        if (refT == null || varT == null || f0T == null) { UnityEngine.Object.DestroyImmediate(refT); UnityEngine.Object.DestroyImmediate(varT); UnityEngine.Object.DestroyImmediate(f0T); continue; }

                        var pr = refT.GetPixels32(); var pv = varT.GetPixels32(); var p0 = f0T.GetPixels32();
                        double psnrRef = Psnr(pv, pr), ssimRef = Ssim(pv, pr, W, H);
                        double psnrF0 = Psnr(pv, p0);
                        // ROI on the close-up view
                        EdgeEnergy(pv, W, H, 0.55f, 0.55f, 0.95f, 0.90f, out var gradBars, out var lumaBars);
                        EdgeEnergy(pv, W, H, 0.05f, 0.10f, 0.30f, 0.50f, out var gradFlat, out var lumaFlat);
                        EdgeEnergy(pr, W, H, 0.55f, 0.55f, 0.95f, 0.90f, out var gradBarsR, out _);
                        EdgeEnergy(pr, W, H, 0.05f, 0.10f, 0.30f, 0.50f, out var gradFlatR, out _);

                        rows.Add(string.Join(",", new[] {
                            vv.id, W+"x"+H, "vs_highsampling_ref", vn, "", "",
                            F(psnrRef,3), F(ssimRef,5),
                            "highsampling_ref=F0@2x_box_down" }));
                        rows.Add(string.Join(",", new[] {
                            vv.id, W+"x"+H, "vs_F0_1x", vn, "", "", F(psnrF0,3), "", "same-resolution comparison against the shipped renderer" }));
                        if (vi == 1)
                        {
                            rows.Add(string.Join(",", new[] {
                                vv.id, W+"x"+H, "ROI_edge_bunk_bars", vn, F(gradBars,4), F(gradBarsR,4), "", "",
                                "mean_gradient_variant,mean_gradient_ref (higher = more edge energy retained)" }));
                            rows.Add(string.Join(",", new[] {
                                vv.id, W+"x"+H, "ROI_flat_panel", vn, F(gradFlat,4), F(gradFlatR,4), "", "",
                                "flat region gradient (lower = less noise); luma variant=" + F(lumaFlat,2) + " bars=" + F(lumaBars,2) }));
                        }
                        UnityEngine.Object.DestroyImmediate(refT); UnityEngine.Object.DestroyImmediate(varT); UnityEngine.Object.DestroyImmediate(f0T);
                    }

                    // coverage alpha row
                    var at = LoadTex(Caps + "/alpha/" + vv.id + "_coverage_alpha.png");
                    if (at != null)
                    {
                        var p = at.GetPixels32(); double s = 0; long part = 0, emp = 0;
                        for (int i = 0; i < p.Length; i++) { s += p[i].a; if (p[i].a <= 8) emp++; else if (p[i].a < 250) part++; }
                        rows.Add(string.Join(",", new[] { vv.id, W+"x"+H, "coverage_alpha", "entrance_overview",
                            F(s/p.Length,3), "", "", "", "meanA,partialPx="+part+",emptyPx="+emp }));
                        UnityEngine.Object.DestroyImmediate(at);
                    }

                    // flicker row
                    var s0 = LoadTex(Caps + "/flicker/" + vv.id + "_shift0.png");
                    var s1 = LoadTex(Caps + "/flicker/" + vv.id + "_shift2cm.png");
                    if (s0 != null && s1 != null)
                    {
                        double p = Psnr(s0.GetPixels32(), s1.GetPixels32());
                        rows.Add(string.Join(",", new[] { vv.id, "1280x720", "flicker_2cm_shift", "bunk_desk_closeup",
                            F(p,3), "", "", "", "PSNR between two poses 2 cm apart (higher = more temporally stable)" }));
                        UnityEngine.Object.DestroyImmediate(s0); UnityEngine.Object.DestroyImmediate(s1);
                    }
                }

                File.WriteAllText(Proj(Metrics + "/mip_filter_matrix.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));

                var json = "{\"ok\":true,\"variants\":" + J(string.Join(",", variants.Select(x => x.id)))
                         + ",\"resolution\":\"" + W + "x" + H + "\",\"reference\":" + J("F0 rendered at 2x then box-downsampled (Unity-internal high-sampling reference, not ground truth)")
                         + ",\"csv\":" + J(Metrics + "/mip_filter_matrix.csv") + ",\"shots\":[" + string.Join(",", shots) + "]}";
                WriteText(Logs + "/mip_filter_ab.json", json);
                End(op, true, json, "F0/F1/F2 measured" + (extended ? " (+F3/F4)" : ""));
                return json;
            }
            catch (Exception e)
            {
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                End(op, false, j, e.Message);
                return j;
            }
        }

        // ================================================================ Export
        [MenuItem("AB16 Phase 65/03 Export")]
        public static string ExportReport()
        {
            var op = O("export"); op.run = true; op.t0 = DateTime.UtcNow; Ph(op, "bundling");
            try
            {
                EnsureDir(Reports); EnsureDir(Metrics);
                var sb = new StringBuilder("{\"ok\":true");
                foreach (var f in Directory.GetFiles(Proj(Logs), "*.json").OrderBy(x => x))
                    sb.Append("," + J(Path.GetFileNameWithoutExtension(f)) + ":" + File.ReadAllText(f));
                sb.Append("}");
                WriteText(Logs + "/AB16_Phase65_BUNDLE.json", sb.ToString());

                var man = new StringBuilder("path,bytes\n");
                foreach (var dir in new[] { Caps, Metrics, Logs, Reports, Work })
                {
                    var full = Proj(dir); if (!Directory.Exists(full)) continue;
                    foreach (var f in Directory.GetFiles(full, "*", SearchOption.AllDirectories).OrderBy(x => x))
                        man.AppendLine(f.Substring(Proj(".").Length + 1).Replace('\\', '/') + "," + new FileInfo(f).Length);
                }
                File.WriteAllText(Proj(Metrics + "/DELIVERABLE_MANIFEST.csv"), man.ToString(), new UTF8Encoding(false));
                var json = "{\"ok\":true,\"bundle\":" + J(Logs + "/AB16_Phase65_BUNDLE.json") + ",\"manifest\":" + J(Metrics + "/DELIVERABLE_MANIFEST.csv") + "}";
                End(op, true, json, "export done");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; End(op, false, j, e.Message); return j; }
        }
    }
}
