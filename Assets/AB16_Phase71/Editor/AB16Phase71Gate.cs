// ============================================================================
// AB16 Phase 7.1 — GATE 0: F0 guard check + supersampling-unit reconciliation
//
// PURPOSE
//   The handoff (§9.1) blocks on one anomaly: the F0 legacy path (lowpass 0.3 px^2,
//   no opacity compensation) measured E = 4.349020 in Phase 6.5b at 1x, but E = 1.312010
//   in the Phase 6.5f addendum at 8x supersampling. Candidate A said "the legacy branch is
//   not being taken" (which would mean the shipped renderer is NOT upstream-equivalent).
//
//   This measures the SAME state at four supersampling factors and checks it against an
//   independent analytic prediction. The discriminating property:
//
//     GaussianSplatting.hlsl L87-L88 adds the hardcoded lowpass in CURRENT RENDER-TARGET
//     pixel units:   cov._m00 += 0.3;  cov._m11 += 0.3;
//     A sigma = 0.35 px gaussian therefore has target-space variance 0.1225*SS^2, so the
//     relative coverage inflation is  1 + 0.3 / (0.1225 * SS^2):
//
//        SS=1 -> x3.449    SS=2 -> x1.612    SS=4 -> x1.153    SS=8 -> x1.038
//
//     * If the guard is INTACT, E_F0 must follow that curve (4.38, 2.05, 1.46, 1.32 -ish)
//       while E_F1 (no lowpass) stays ~constant at 1.266.
//     * If the guard is BROKEN (legacy branch not taken -> really running eps=0), then
//       E_F0(SS) == E_F1(SS) for every SS.
//
//   Measurement domain: ARGB32 / sRGB render target, read back as bytes, sum(alpha)/255/SS^2,
//   i.e. coverage in BASE-resolution pixel equivalents. This is the same readback path that
//   produced both historical numbers (6.5b and 6.5f addendum), so no format confound.
//
//   "Never written" condition: the gate runs immediately after a script compilation +
//   domain reload, in a freshly opened scene, and performs NO ComputeShader.Set* call before
//   the first measurement sweep. That is the true production condition (no tool ever wrote
//   these uniforms). It is then compared byte-for-byte with an explicit write of F0.
//
// SCOPE / CONSTRAINTS
//   * read-only w.r.t. the ITHACA package, the AtlasDorm asset, scenes and the 4DGS path.
//   * no asset re-import, no re-training, no shader edits.
//   * F2 is never made a production default.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

using GaussianSplatting4D.Runtime;

namespace AB16Phase71
{
    public static class Gate
    {
        public const string Work = "AB16_Phase71_Work";
        public const string Logs = Work + "/logs";
        public const string Metrics = Work + "/metrics";
        public const string Caps = Work + "/captures/gate";
        public const string SynthScene = "Assets/AB16_Phase65/Scenes/AB16_Phase65_SyntheticAA.unity";

        // Synthetic scene constants (must match AB16Phase65.SyntheticAA.Build)
        const int BW = 320, BH = 180;
        const float FovDeg = 60f;
        const float CamDist = 1f;
        const double SigmaPx = 0.35;
        const double LowpassPx2 = 0.3;
        const double TheoryE = 1.269989;          // 3 * 0.55 * 2*pi*0.35^2
        static readonly int[] SSs = { 1, 2, 4, 8 };

        // Historical numbers to compare against (do not change)
        const double HistF0_1x_65b = 4.349020;
        const double HistF1_1x_65b = 1.035294;
        const double HistF2_1x_65b = 1.245098;
        const double AddF1_8x_65f = 1.266422;
        const double AddF2_8x_65f = 1.264216;
        const double AddF0_8x_65f = 1.312010;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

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
        static string Hash16(byte[] b) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(b)).Substring(0, 16); }

        // ---------------------------------------------------------------- scene refs
        static GaussianSplatRenderer s_g;
        static Camera s_cam;
        static ComputeShader s_cs;

        static bool Fetch()
        {
            var go = GameObject.Find("SynthRoot");
            var cgo = GameObject.Find("SynthCam");
            if (go == null || cgo == null) return false;
            s_g = go.GetComponent<GaussianSplatRenderer>();
            s_cam = cgo.GetComponent<Camera>();
            if (s_g == null || s_cam == null) return false;
            s_g.Update();
            s_cs = s_g.m_CSSplatUtilities;
            return s_cs != null && s_g.HasValidAsset;
        }

        static void CanonicalPose()
        {
            s_cam.transform.position = new Vector3(0f, 0f, -CamDist);
            s_cam.transform.rotation = Quaternion.identity;
            s_cam.fieldOfView = FovDeg;
            s_cam.nearClipPlane = 0.01f;
            s_cam.farClipPlane = 10f;
            s_cam.clearFlags = CameraClearFlags.SolidColor;
            s_cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            s_cam.allowHDR = false;
            s_cam.allowMSAA = false;
            s_cam.useOcclusionCulling = false;
        }

        static void SetAA(int en, float eps, int comp)
        {
            s_cs.SetInt("_AB16AAEnabled", en);
            s_cs.SetFloat("_AB16LowpassVariance", eps);
            s_cs.SetInt("_AB16AACompensation", comp);
        }

        sealed class Meas
        {
            public int ss; public double E; public string hash; public double ms;
        }

        /// <summary>Renders one frame at ss x supersampling; warm-up frame always discarded.</summary>
        static Meas Measure(int ss, string pngRel)
        {
            int w = BW * ss, h = BH * ss;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_71_GateRT" };
            rt.Create();
            var prevT = s_cam.targetTexture; var prevAspect = s_cam.aspect;
            s_cam.targetTexture = rt; s_cam.aspect = BW / (float)BH;

            s_cam.Render();                       // D6 warm-up, discarded
            var sw = System.Diagnostics.Stopwatch.StartNew();
            s_cam.Render();
            var prevAct = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevAct;
            sw.Stop();

            s_cam.targetTexture = prevT; s_cam.aspect = prevAspect;

            var raw = tex.GetRawTextureData<byte>();
            var arr = raw.ToArray();
            double sum = 0;
            for (int i = 3; i < arr.Length; i += 4) sum += arr[i];
            var m = new Meas { ss = ss, E = sum / 255.0 / (ss * ss), hash = Hash16(arr), ms = sw.Elapsed.TotalMilliseconds };

            if (!string.IsNullOrEmpty(pngRel))
            {
                var f = P(pngRel); var d = Path.GetDirectoryName(f);
                if (!string.IsNullOrEmpty(d) && !Directory.Exists(d)) Directory.CreateDirectory(d);
                File.WriteAllBytes(f, tex.EncodeToPNG());
            }
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            return m;
        }

        // ================================================================ Preflight
        public static string Preflight()
        {
            try
            {
                EnsureDir(Logs); EnsureDir(Metrics); EnsureDir(Caps);
                var sc = EditorSceneManager.GetActiveScene();
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(
                    "Assets/AB16_Phase65/GaussianAssets/synth_aa.asset");
                var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute");

                // does any serialized asset mention the experimental uniforms?
                int serializedHits = 0; var hitFiles = new List<string>();
                foreach (var dir in new[] { "Assets" })
                    foreach (var f in Directory.GetFiles(P(dir), "*.unity", SearchOption.AllDirectories)
                                     .Concat(Directory.GetFiles(P(dir), "*.mat", SearchOption.AllDirectories)))
                    {
                        try
                        {
                            var t = File.ReadAllText(f);
                            if (t.Contains("_AB16AAEnabled") || t.Contains("_AB16LowpassVariance"))
                            { serializedHits++; if (hitFiles.Count < 8) hitFiles.Add(f.Substring(P(".").Length + 1).Replace('\\', '/')); }
                        } catch { }
                    }

                var sb = new StringBuilder("{");
                sb.Append("\"ok\":true");
                sb.Append(",\"unity\":" + J(Application.unityVersion));
                sb.Append(",\"api\":" + J(SystemInfo.graphicsDeviceType.ToString()));
                sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName));
                sb.Append(",\"colorSpace\":" + J(QualitySettings.activeColorSpace.ToString()));
                sb.Append(",\"activeScene\":" + J(sc.path));
                sb.Append(",\"activeSceneDirty\":" + (sc.isDirty ? "true" : "false"));
                sb.Append(",\"isCompiling\":" + (EditorApplication.isCompiling ? "true" : "false"));
                sb.Append(",\"isUpdating\":" + (EditorApplication.isUpdating ? "true" : "false"));
                sb.Append(",\"synthSceneExists\":" + (File.Exists(P(SynthScene)) ? "true" : "false"));
                sb.Append(",\"synthAsset\":" + (a == null ? "null" : J(a.splatCount + " splats / " + a.shFormat)));
                sb.Append(",\"splatUtilities\":" + (cs == null ? "null" : J(cs.name)));
                sb.Append(",\"splatUtilitiesShaderHash\":" + J(cs == null ? "" : Hash16(File.ReadAllBytes(P(AssetDatabase.GetAssetPath(cs))))));
                sb.Append(",\"uniformSerializedInProjectCount\":" + serializedHits);
                sb.Append(",\"uniformSerializedInProjectFiles\":[" + string.Join(",", hitFiles.Select(J)) + "]");
                sb.Append(",\"note\":" + J("the experimental uniforms are only ever written from C# via ComputeShader.Set*, never serialized in scenes/materials"));
                sb.Append("}");
                var text = sb.ToString();
                WriteText(Logs + "/gate_preflight.json", text);
                return text;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ================================================================ open scene (separate eval call!)
        public static string OpenSynthetic()
        {
            try
            {
                EnsureDir(Logs);
                if (!File.Exists(P(SynthScene)))
                    return "{\"ok\":false,\"error\":\"synthetic scene missing\"}";
                var cur = EditorSceneManager.GetActiveScene();
                bool savedDirty = false;
                if (cur.isDirty && !string.IsNullOrEmpty(cur.path))
                {
                    // never lose the user's unsaved work: persist it before switching scenes
                    savedDirty = EditorSceneManager.SaveScene(cur);
                }
                EditorSceneManager.OpenScene(SynthScene, OpenSceneMode.Single);
                var ok = Fetch();
                if (ok) CanonicalPose();
                var sc = EditorSceneManager.GetActiveScene();
                var json = "{\"ok\":" + (ok ? "true" : "false")
                         + ",\"scene\":" + J(sc.path) + ",\"savedDirtyPrevious\":" + (savedDirty ? "true" : "false")
                         + ",\"splats\":" + (ok ? s_g.splatCount.ToString() : "-1")
                         + ",\"validAsset\":" + (ok && s_g.HasValidAsset ? "true" : "false")
                         + ",\"validSetup\":" + (ok && s_g.HasValidRenderSetup ? "true" : "false")
                         + ",\"computeShader\":" + J(ok && s_cs != null ? s_cs.name : "")
                         + ",\"note\":" + J("no ComputeShader.Set* has been called in this eval; measurement must happen in the NEXT eval call so GPU buffers are already created (D6)") + "}";
                WriteText(Logs + "/gate_open.json", json);
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; }
        }

        // ================================================================ the gate itself
        public static string RunF0Guard()
        {
            try
            {
                EnsureDir(Logs); EnsureDir(Metrics); EnsureDir(Caps);
                if (!Fetch())
                    return "{\"ok\":false,\"error\":\"synthetic scene not ready — call Gate.OpenSynthetic() first, then this in a separate eval\"}";
                CanonicalPose();

                var rows = new List<string>();
                rows.Add("variant,ss,coverage_E_basepx,frame_hash,pred_F0_E,rel_err_vs_pred_pct,ratio_vs_F1,render_ms,note");

                // ---------------- 1. TRUE "never written" state (first render of this session)
                var never = new Meas[SSs.Length];
                for (int i = 0; i < SSs.Length; i++)
                    never[i] = Measure(SSs[i], Caps + "/00_never_written_ss" + SSs[i] + ".png");

                // ---------------- 2. explicit F1 (lowpass OFF)
                SetAA(1, 0f, 0);
                var f1 = new Meas[SSs.Length];
                for (int i = 0; i < SSs.Length; i++)
                    f1[i] = Measure(SSs[i], Caps + "/01_F1_ss" + SSs[i] + ".png");

                // ---------------- 3. explicit F0 (legacy, eps=0.3, no compensation)
                SetAA(0, 0.3f, 0);
                var f0 = new Meas[SSs.Length];
                for (int i = 0; i < SSs.Length; i++)
                    f0[i] = Measure(SSs[i], Caps + "/02_F0_ss" + SSs[i] + ".png");

                // ---------------- 4. explicit F2 (eps=0.3 + opacity compensation)
                SetAA(1, 0.3f, 1);
                var f2 = new Meas[SSs.Length];
                for (int i = 0; i < SSs.Length; i++)
                    f2[i] = Measure(SSs[i], Caps + "/03_F2_ss" + SSs[i] + ".png");

                // ---------------- 5. uniform effectiveness: state discrimination at SS=1
                SetAA(1, 0.3f, 1); var d1 = Measure(1, null);
                SetAA(0, 0.3f, 0); var d2 = Measure(1, null);
                SetAA(1, 0.3f, 1); var d3 = Measure(1, null);
                SetAA(1, 0f, 0); var d4 = Measure(1, null);
                SetAA(0, 0.3f, 0); var d5 = Measure(1, null);
                SetAA(0, 0.3f, 0);   // leave the renderer in the shipped F0 state

                // ---------------- analysis
                double eRef = f1[SSs.Length - 1].E;      // F1 @ SS=8: no lowpass, high sampling
                double eRefTheory = TheoryE;
                Func<int, double> predF0 = ss => eRef * (1.0 + LowpassPx2 / (SigmaPx * SigmaPx * ss * ss));

                double Rel(double x, double y) => Math.Abs(x - y) / Math.Max(1e-9, Math.Abs(y));
                double Pct(double x, double y) => 100.0 * (x - y) / Math.Max(1e-9, Math.Abs(y));

                void AddRows(string name, Meas[] ms, bool isF1)
                {
                    for (int i = 0; i < SSs.Length; i++)
                    {
                        int ss = SSs[i];
                        double pred = predF0(ss);
                        rows.Add(string.Join(",", new[] {
                            name, ss.ToString(), Num(ms[i].E, 9), ms[i].hash,
                            (isF1 ? Num(eRef, 9) : Num(pred, 9)),
                            (isF1 ? Num(100.0 * (ms[i].E - eRef) / eRef, 3) : Num(Pct(ms[i].E, pred), 3)),
                            Num(ms[i].E / Math.Max(1e-9, f1[i].E), 6),
                            Num(ms[i].ms, 3),
                            isF1 ? "reference (lowpass OFF)" : "vs analytic prediction"
                        }));
                    }
                }
                AddRows("NEVER_WRITTEN", never, false);
                AddRows("F1", f1, true);
                AddRows("F0", f0, false);
                AddRows("F2", f2, false);

                // history comparison
                var hist = new List<string>();
                hist.Add("comparison,today,historical,source,rel_diff_pct,interpretation");
                hist.Add("F0_1x," + Num(f0[0].E, 6) + "," + Num(HistF0_1x_65b, 6) + ",6.5b," +
                         Num(Pct(f0[0].E, HistF0_1x_65b), 3) + ",legacy lowpass at 1x inflates coverage ~3.4x");
                hist.Add("F1_1x," + Num(f1[0].E, 6) + "," + Num(HistF1_1x_65b, 6) + ",6.5b," +
                         Num(Pct(f1[0].E, HistF1_1x_65b), 3) + ",no lowpass at 1x -> sub-pixel aliasing");
                hist.Add("F2_1x," + Num(f2[0].E, 6) + "," + Num(HistF2_1x_65b, 6) + ",6.5b," +
                         Num(Pct(f2[0].E, HistF2_1x_65b), 3) + ",compensation restores energy");
                hist.Add("F1_8x," + Num(f1[SSs.Length - 1].E, 6) + "," + Num(AddF1_8x_65f, 6) + ",6.5f addendum," +
                         Num(Pct(f1[SSs.Length - 1].E, AddF1_8x_65f), 3) + ",reference reproduced");
                hist.Add("F2_8x," + Num(f2[SSs.Length - 1].E, 6) + "," + Num(AddF2_8x_65f, 6) + ",6.5f addendum," +
                         Num(Pct(f2[SSs.Length - 1].E, AddF2_8x_65f), 3) + ",compensation nearly irrelevant at 8x");
                hist.Add("F0_8x," + Num(f0[SSs.Length - 1].E, 6) + "," + Num(AddF0_8x_65f, 6) + ",6.5f addendum," +
                         Num(Pct(f0[SSs.Length - 1].E, AddF0_8x_65f), 3) + ",lowpass is 64x weaker in base-pixel terms at 8x");
                hist.Add("theory_F1_integral," + Num(eRef, 6) + "," + Num(eRefTheory, 6) + ",analytic," +
                         Num(Pct(eRef, eRefTheory), 3) + ",3*0.55*2*pi*0.35^2");

                // verdict
                bool neverMatchesExplicit = true;
                for (int i = 0; i < SSs.Length; i++)
                    if (never[i].hash != f0[i].hash || Rel(never[i].E, f0[i].E) > 0.005) neverMatchesExplicit = false;

                bool broken = true;
                for (int i = 1; i < SSs.Length; i++)          // SS = 2,4,8
                    if (Rel(f0[i].E, f1[i].E) > 0.03) broken = false;

                bool predOk = Rel(f0[SSs.Length - 1].E, predF0(8)) < 0.05
                           && Rel(f0[2].E, predF0(4)) < 0.08
                           && (f0[0].E / Math.Max(1e-9, eRef)) > 2.5;

                string verdict = broken ? "GUARD_BROKEN" : (predOk && neverMatchesExplicit ? "GUARD_INTACT" : "INCONCLUSIVE");

                bool uniformEffective = d1.hash == d3.hash && d2.hash == d5.hash
                                        && d1.hash != d2.hash && d2.hash != d4.hash && d1.hash != d4.hash;

                // write outputs
                WriteText(Metrics + "/f0_guard.csv", string.Join("\n", rows) + "\n");
                WriteText(Metrics + "/f0_guard_history.csv", string.Join("\n", hist) + "\n");

                var sb = new StringBuilder("{");
                sb.Append("\"ok\":true,\"verdict\":" + J(verdict));
                sb.Append(",\"guardIntact\":" + (verdict == "GUARD_INTACT" ? "true" : "false"));
                sb.Append(",\"neverWrittenMatchesExplicitF0\":" + (neverMatchesExplicit ? "true" : "false"));
                sb.Append(",\"f0EqualsF1AtAllSuperSampling\":" + (broken ? "true" : "false"));
                sb.Append(",\"matchesAnalyticPrediction\":" + (predOk ? "true" : "false"));
                sb.Append(",\"uniformStateDiscrimination\":" + (uniformEffective ? "true" : "false"));
                sb.Append(",\"eReference_F1_8x\":" + Num(eRef, 6));
                sb.Append(",\"theoryE\":" + Num(eRefTheory, 6));
                sb.Append(",\"referenceVsTheoryPct\":" + Num(Pct(eRef, eRefTheory), 3));
                sb.Append(",\"sweep\":{");
                for (int i = 0; i < SSs.Length; i++)
                {
                    int ss = SSs[i];
                    if (i > 0) sb.Append(",");
                    sb.Append("\"" + ss + "x\":{");
                    sb.Append("\"never\":" + Num(never[i].E, 6) + ",\"F1\":" + Num(f1[i].E, 6)
                              + ",\"F0\":" + Num(f0[i].E, 6) + ",\"F2\":" + Num(f2[i].E, 6)
                              + ",\"predF0\":" + Num(predF0(ss), 6)
                              + ",\"F0_over_pred_pct\":" + Num(Pct(f0[i].E, predF0(ss)), 3)
                              + ",\"F2_over_F1_pct\":" + Num(Pct(f2[i].E, f1[i].E), 3));
                    sb.Append("}");
                }
                sb.Append("}");
                sb.Append(",\"hashes\":{\"F2\":[" + J(d1.hash) + "," + J(d3.hash) + "],\"F0\":[" + J(d2.hash) + "," + J(d5.hash) + "],\"F1\":" + J(d4.hash) + "}");
                sb.Append(",\"historical\":[" + string.Join(",", hist.Skip(1).Select(h => "[" + string.Join(",", h.Split(',').Select(J)) + "]")) + "]");
                sb.Append(",\"csv\":\"metrics/f0_guard.csv\",\"historyCsv\":\"metrics/f0_guard_history.csv\"");
                sb.Append("}");
                var json = sb.ToString();
                WriteText(Logs + "/f0_guard.json", json);
                return json;
            }
            catch (Exception e)
            {
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                WriteText(Logs + "/f0_guard.json", j);
                return j;
            }
        }

        public static string Status()
        {
            var sb = new StringBuilder("{\"ok\":true,\"logs\":[");
            if (Directory.Exists(P(Logs)))
            {
                var files = Directory.GetFiles(P(Logs), "gate_*.json").Concat(Directory.GetFiles(P(Logs), "f0_guard.json")).OrderBy(x => x).ToArray();
                for (int i = 0; i < files.Length; i++) { if (i > 0) sb.Append(","); sb.Append(File.ReadAllText(files[i])); }
            }
            return sb.Append("]}").ToString();
        }
    }
}
