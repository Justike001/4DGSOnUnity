// ============================================================================
// AB16 Phase 6.5b — synthetic ground-truth test for the Mip-Splatting opacity
// compensation (rho = sqrt(det Sigma / det Sigma_f)).
//
// WHY: the real-room comparison in Phase 6.5 has no ground truth; its 2x supersampled
// reference carries the same fixed 0.3 px^2 low pass and is therefore biased. This test
// uses a handful of gaussians with fully known position / scale / opacity, sub-pixel
// camera phases, and a numerical-integration reference, which cleanly separates
//   "really reduces sampling error"          from
//   "just darkens everything".
//
// Reference definition: F1 (low pass DISABLED) rendered at SS x supersampling, then box
// downsampled. At SS=8 a point-sampled low-pass-free render is a good estimator of the
// true pixel-area integral, so it serves as the numerical reference. It is explicitly
// NOT claimed to be an analytic ground truth.
//
// Truth criteria used (both independent of the renderer's exact falloff formula):
//  1. total coverage  E = sum(alpha)/255  must be INVARIANT under sub-pixel phase
//  2. E must agree with the high-sampling reference for every phase
// A variant that merely darkens shifts E *below* the reference at every phase; a variant
// that fixes sampling keeps E on the reference while removing the phase dependence.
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

namespace AB16Phase65
{
    public static class SyntheticAA
    {
        public const string Work    = "AB16_Phase65_Work";
        public const string Logs    = Work + "/logs";
        public const string Caps    = Work + "/captures/synthetic";
        public const string Metrics = Work + "/metrics";

        public const string PlyPath   = "AB16_Phase65_Work/synthetic/synth_aa.ply";
        public const string AssetDir  = "Assets/AB16_Phase65/GaussianAssets";
        public const string AssetPath = AssetDir + "/synth_aa.asset";
        public const string ScenePath = "Assets/AB16_Phase65/Scenes/AB16_Phase65_SyntheticAA.unity";

        // small base resolution so 8x supersampling stays cheap
        const int BW = 320, BH = 180, SS = 8;
        const float FovDeg = 60f;
        const float CamDist = 1f;
        // focal_px for a given target height and vertical fov
        static float Focal(float heightPx) => heightPx / (2f * Mathf.Tan(FovDeg * 0.5f * Mathf.Deg2Rad));

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        // ---------------------------------------------------------------- io helpers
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

        // ---------------------------------------------------------------- synthetic model
        // Three isolated sub-pixel gaussians on a line, well separated so they never overlap.
        // sigma = 0.35 px at the base resolution -> genuinely sub-pixel, the regime where
        // low pass + opacity compensation is supposed to matter.
        struct G { public float x, y, z, sigmaWorld, opacity, gray; }

        static G[] BuildGaussians()
        {
            float focal = Focal(BH);
            float sigmaPx = 0.35f;
            float sigmaWorld = sigmaPx / focal;     // world units -> sigmaPx at the image plane
            var list = new List<G>();
            // spacing 24 px so the 3 blobs cannot overlap at sigma 0.35 px
            foreach (var xPx in new[] { -24f, 0f, 24f })
                list.Add(new G { x = xPx / focal, y = 0f, z = 0f, sigmaWorld = sigmaWorld, opacity = 0.55f, gray = 1f });
            return list.ToArray();
        }

        static void WritePly(G[] gs)
        {
            EnsureDir(Path.GetDirectoryName(Proj(PlyPath)));
            using var fs = new FileStream(Proj(PlyPath), FileMode.Create, FileAccess.Write);
            using var w = new BinaryWriter(fs);
            var sb = new StringBuilder();
            sb.Append("ply\nformat binary_little_endian 1.0\n");
            sb.Append("element vertex " + gs.Length + "\n");
            foreach (var p in new[] { "x", "y", "z", "rot_0", "rot_1", "rot_2", "rot_3", "scale_0", "scale_1", "scale_2", "opacity", "f_dc_0", "f_dc_1", "f_dc_2" })
                sb.Append("property float " + p + "\n");
            sb.Append("end_header\n");
            var bytes = Encoding.ASCII.GetBytes(sb.ToString());
            w.Write(bytes);

            const float kSH_C0 = 0.2820948f;
            foreach (var g in gs)
            {
                float ls = Mathf.Log(g.sigmaWorld);                       // PLY stores log scale
                float logit = Mathf.Log(g.opacity / (1f - g.opacity));     // PLY stores logit opacity
                float dc = (g.gray - 0.5f) / kSH_C0;                       // PLY stores colour DC
                foreach (var v in new[] { g.x, g.y, g.z, 1f, 0f, 0f, 0f, ls, ls, ls, logit, dc, dc, dc })
                    w.Write(v);
            }
        }

        // ---------------------------------------------------------------- build asset + scene
        public static string Build()
        {
            var o = new StringBuilder("{");
            try
            {
                var gs = BuildGaussians();
                WritePly(gs);
                EnsureDir(AssetDir);

                // reuse the validated import path (same one used for the real room)
                var p = GaussianSplatRuntimeLoader.Prepare(Proj(PlyPath), GaussianSplatRuntimeLoader.Quality.VeryHigh, true);
                if (p == null) return "{\"ok\":false,\"error\":\"Prepare returned null\"}";

                void W(string suffix, byte[] d)
                {
                    if (d == null) return;
                    File.WriteAllBytes(Proj(AssetDir + "/" + p.name + suffix), d);
                }
                foreach (var suf in new[] { "_chk.bytes", "_pos.bytes", "_oth.bytes", "_col.bytes", "_shs.bytes", "_tmp.bytes" })
                {
                    var st = Proj(AssetDir + "/" + p.name + suf);
                    if (File.Exists(st)) File.Delete(st);
                }
                W("_chk.bytes", p.chunk); W("_pos.bytes", p.pos); W("_oth.bytes", p.other);
                W("_col.bytes", p.color); W("_shs.bytes", p.sh); W("_tmp.bytes", p.temporal);
                AssetDatabase.Refresh(ImportAssetOptions.ForceUncompressedImport);

                TextAsset TA(string s) => AssetDatabase.LoadAssetAtPath<TextAsset>(AssetDir + "/" + p.name + s);
                var prev = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(AssetPath);
                if (prev != null) AssetDatabase.DeleteAsset(AssetPath);

                var a = ScriptableObject.CreateInstance<GaussianSplatAsset>();
                a.name = p.name;
                a.Initialize(p.splatCount, p.formatPos, p.formatScale, p.formatColor, p.formatSH, p.boundsMin, p.boundsMax, null);
                if (p.temporalFormat == GaussianSplatAsset.TemporalFormat.FreeTimeGS)
                    a.SetTemporalInfo(p.temporalFormat, p.temporalFrames, p.temporalFirstFrame, p.temporalSegments);
                a.SetDataHash(p.dataHash);
                a.SetAssetFiles(TA("_chk.bytes"), TA("_pos.bytes"), TA("_oth.bytes"), TA("_col.bytes"), TA("_shs.bytes"), TA("_tmp.bytes"));
                AssetDatabase.CreateAsset(a, AssetPath);
                AssetDatabase.SaveAssets();

                // scene: save skeleton, reopen, bind (D5)
                EnsureDir("Assets/AB16_Phase65/Scenes");
                var sc = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var root = new GameObject("SynthRoot");
                root.transform.position = Vector3.zero;
                root.AddComponent<GaussianSplatRenderer>();
                var camGo = new GameObject("SynthCam");
                var cam = camGo.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.fieldOfView = FovDeg; cam.nearClipPlane = 0.01f; cam.farClipPlane = 10f;
                cam.allowHDR = false; cam.allowMSAA = false; cam.useOcclusionCulling = false;
                cam.transform.position = new Vector3(0f, 0f, -CamDist);
                cam.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
                camGo.tag = "MainCamera";
                EditorSceneManager.MarkSceneDirty(sc);
                EditorSceneManager.SaveScene(sc, ScenePath);

                var sc2 = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var g = GameObject.Find("SynthRoot").GetComponent<GaussianSplatRenderer>();
                g.m_Asset = a;
                g.m_ShaderSplats = Shader.Find("Gaussian Splatting/Render Splats");
                g.m_ShaderComposite = Shader.Find("Hidden/Gaussian Splatting/Composite");
                g.m_ShaderDebugPoints = Shader.Find("Gaussian Splatting/Debug/Render Points");
                g.m_ShaderDebugBoxes = Shader.Find("Gaussian Splatting/Debug/Render Boxes");
                g.m_CSSplatUtilities = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute");
                g.m_SplatScale = 1f; g.m_OpacityScale = 1f; g.m_SHOrder = 3; g.m_SortNthFrame = 1;
                EditorUtility.SetDirty(g);
                g.Update();
                EditorSceneManager.MarkSceneDirty(sc2);
                EditorSceneManager.SaveScene(sc2, ScenePath);

                o.Append("\"ok\":true,\"splats\":" + p.splatCount + ",\"ply\":" + J(PlyPath) + ",\"asset\":" + J(AssetPath));
                o.Append(",\"scene\":" + J(ScenePath) + ",\"valid\":" + (g.HasValidRenderSetup ? "true" : "false"));
                o.Append(",\"baseRes\":\"" + BW + "x" + BH + "\",\"ss\":" + SS + ",\"focalPx\":" + Fl(Focal(BH), 2));
                o.Append(",\"sigmaPx\":" + Fl(0.35, 3) + ",\"opacity\":0.55}");
                WriteText(Logs + "/synthetic_build.json", o.ToString());
                return o.ToString();
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ---------------------------------------------------------------- run the AB
        [MenuItem("AB16 Phase 65/10 Synthetic AA ground truth")]
        public static string RunSyntheticAB()
        {
            try
            {
                if (EditorSceneManager.GetActiveScene().path != ScenePath)
                    EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var g = GameObject.Find("SynthRoot")?.GetComponent<GaussianSplatRenderer>();
                var cam = GameObject.Find("SynthCam")?.GetComponent<Camera>();
                if (g == null || cam == null) return "{\"ok\":false,\"error\":\"synthetic scene missing — run Build first\"}";
                g.Update();
                var cs = g.m_CSSplatUtilities;
                if (cs == null) return "{\"ok\":false,\"error\":\"compute shader missing\"}";
                EnsureDir(Caps); EnsureDir(Metrics);

                float focalBase = Focal(BH);
                float pxWorld = 1f / focalBase;              // one base-resolution pixel in world units at the image plane

                // 8 sub-pixel phases: camera shifts by 1/8 px each step (phase-only, no scale change)
                int phases = 8;
                var variants = new (string id, int en, float eps, int comp)[] {
                    ("F0", 0, 0.3f, 0), ("F1", 1, 0.0f, 0), ("F2", 1, 0.3f, 1)
                };

                Texture2D RenderPx(int ss, out double ms)
                {
                    int w = BW * ss, h = BH * ss;
                    var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "SynthRT" };
                    rt.Create();
                    var prevT = cam.targetTexture; var prevA = cam.aspect;
                    cam.targetTexture = rt; cam.aspect = BW / (float)BH;
                    cam.Render();                                   // D6 warm-up
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    cam.Render();
                    var pa = RenderTexture.active; RenderTexture.active = rt;
                    var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
                    tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                    RenderTexture.active = pa;
                    sw.Stop(); ms = sw.Elapsed.TotalMilliseconds;
                    cam.targetTexture = prevT; cam.aspect = prevA;
                    rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
                    return tex;
                }

                // ---------- reference: F1 at SS x, no low pass, downsampled -> numerical integral
                var refE = new double[phases];
                var refPix = new Color32[phases][];
                SetAA(cs, 1, 0f, 0);
                for (int k = 0; k < phases; k++)
                {
                    cam.transform.position = new Vector3(k * pxWorld / phases, 0f, -CamDist);
                    var t = RenderPx(SS, out _);
                    double sum = 0;
                    var px = t.GetPixels32();
                    for (int i = 0; i < px.Length; i++) sum += px[i].a;
                    refE[k] = sum / 255.0 / (SS * SS);              // pixel-equivalents at base resolution
                    var d = Down(t, BW, BH); UnityEngine.Object.DestroyImmediate(t);
                    refPix[k] = d.GetPixels32();
                    File.WriteAllBytes(Proj(Caps + "/ref_F1_ss8_phase" + k + ".png"), d.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(d);
                }

                // ---------- variants at 1x
                var rows = new List<string>();
                rows.Add("variant,phase,coverage_E_px,reference_E_px,rel_error_pct,psnr_vs_ref_db");
                var summary = new List<string>();

                foreach (var vv in variants)
                {
                    SetAA(cs, vv.en, vv.eps, vv.comp);
                    var E = new double[phases];
                    var psnr = new double[phases];
                    for (int k = 0; k < phases; k++)
                    {
                        cam.transform.position = new Vector3(k * pxWorld / phases, 0f, -CamDist);
                        var t = RenderPx(1, out _);
                        var px = t.GetPixels32();
                        double sum = 0; for (int i = 0; i < px.Length; i++) sum += px[i].a;
                        E[k] = sum / 255.0;
                        psnr[k] = Psnr(px, refPix[k]);
                        File.WriteAllBytes(Proj(Caps + "/" + vv.id + "_1x_phase" + k + ".png"), t.EncodeToPNG());
                        UnityEngine.Object.DestroyImmediate(t);
                        rows.Add(string.Join(",", new[] { vv.id, k.ToString(), Fl(E[k], 6), Fl(refE[k], 6),
                            Fl(100.0 * (E[k] - refE[k]) / Math.Max(1e-9, refE[k]), 3), Fl(psnr[k], 3) }));
                    }
                    double meanE = E.Average(), meanRef = refE.Average();
                    double sd = Math.Sqrt(E.Select(x => (x - meanE) * (x - meanE)).Average());
                    double sdRef = Math.Sqrt(refE.Select(x => (x - meanRef) * (x - meanRef)).Average());
                    summary.Add("{\"variant\":" + J(vv.id)
                        + ",\"meanCoverage\":" + Fl(meanE, 6)
                        + ",\"referenceMeanCoverage\":" + Fl(meanRef, 6)
                        + ",\"biasPct\":" + Fl(100.0 * (meanE - meanRef) / Math.Max(1e-9, meanRef), 3)
                        + ",\"phaseStd\":" + Fl(sd, 6)
                        + ",\"referencePhaseStd\":" + Fl(sdRef, 6)
                        + ",\"phaseCV_pct\":" + Fl(100.0 * sd / Math.Max(1e-9, meanE), 3)
                        + ",\"meanPsnrVsRef\":" + Fl(psnr.Average(), 3) + "}");
                }
                SetAA(cs, 0, 0.3f, 0);   // restore legacy

                File.WriteAllText(Proj(Metrics + "/synthetic_aa_matrix.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"phases\":" + phases + ",\"baseRes\":\"" + BW + "x" + BH + "\",\"ss\":" + SS
                         + ",\"sigmaPx\":0.35,\"opacity\":0.55,\"focalPx\":" + Fl(focalBase, 3)
                         + ",\"reference\":" + J("F1 (low pass OFF) at 8x supersampled, box downsampled — numerical integration reference, NOT analytic ground truth")
                         + ",\"criterion\":" + J("truth: coverage E must be phase-invariant and must match the reference; a variant that only darkens shifts E below the reference at every phase")
                         + ",\"variants\":[" + string.Join(",", summary) + "]}";
                WriteText(Logs + "/synthetic_aa.json", json);
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        static void SetAA(ComputeShader cs, int en, float eps, int comp)
        {
            cs.SetInt("_AB16AAEnabled", en);
            cs.SetFloat("_AB16LowpassVariance", eps);
            cs.SetInt("_AB16AACompensation", comp);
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
    }
}
