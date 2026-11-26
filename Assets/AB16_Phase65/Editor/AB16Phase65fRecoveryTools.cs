// ============================================================================
// AB16 Phase 6.5f — Harness Recovery & Fidelity Gate
//
// Per the new strategy: GPU Blit accumulation is ABANDONED as a reference mechanism.
// CPU Float64 accumulation over bit-exact RGBAFloat readbacks is the trusted baseline.
// G2/G3 are decoupled from G1.
//
// H1 (not executed yet): single 1x frames are phase-dependent point samples and must NOT be
//     compared with an area integral.
// H2 (tested here): the 0.973 vs 1.266605 discrepancy is a property of the RENDER TARGET
//     FORMAT / readback path (ARGBFloat+Linear vs ARGB32+sRGB), not of projection or accumulation.
//
// No dynamic 4DGS, no asset change, no F0 path change. Fork stays at 52edf3a.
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

namespace AB16Phase65f
{
    public static class Recovery
    {
        const string Work = "AB16_Phase65_Work", Logs = Work + "/logs", Metrics = Work + "/metrics", Caps = Work + "/captures/phase65f";
        const string Scene = "Assets/AB16_Phase65/Scenes/AB16_Phase65_SyntheticAA.unity";
        const int W = 320, H = 180, SS = 8;
        const double TheoryE = 1.269989;
        const double HistE = 1.266605;
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static string P(string r) => Path.GetFullPath(r);
        static void Dir(string r) { var p = P(r); if (!Directory.Exists(p)) Directory.CreateDirectory(p); }
        static string F(double v, int d = 6) => v.ToString("F" + d, CI);

        static GaussianSplatRenderer s_g; static Camera s_cam;
        static bool Open()
        {
            if (EditorSceneManager.GetActiveScene().path != Scene) EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
            var g = GameObject.Find("SynthRoot")?.GetComponent<GaussianSplatRenderer>();
            var c = GameObject.Find("SynthCam")?.GetComponent<Camera>();
            if (g == null || c == null) return false;
            g.Update(); s_g = g; s_cam = c; return true;
        }
        static void SetAA(int en, float eps, int comp)
        {
            var cs = s_g.m_CSSplatUtilities;
            cs.SetInt("_AB16AAEnabled", en); cs.SetFloat("_AB16LowpassVariance", eps); cs.SetInt("_AB16AACompensation", comp);
        }

        // renders one frame into a caller-created RT (no jitter), with a discarded warm-up
        static void Render(RenderTexture rt, float jxPx = 0f, float jyPx = 0f, bool warmup = true)
        {
            int w = rt.width, h = rt.height;
            var prevT = s_cam.targetTexture; var prevA = s_cam.aspect; var prevP = s_cam.projectionMatrix;
            s_cam.targetTexture = rt; s_cam.aspect = W / (float)H;
            var pm = s_cam.projectionMatrix;
            pm.m02 = -2f * jxPx / W; pm.m12 = -2f * jyPx / H;
            s_cam.projectionMatrix = pm;
            if (warmup) s_cam.Render();
            s_cam.Render();
            s_cam.targetTexture = prevT; s_cam.aspect = prevA; s_cam.projectionMatrix = prevP;
        }

        static RenderTexture RF(int w, int h) { var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); rt.Create(); return rt; }
        static RenderTexture RB(int w, int h) { var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); rt.Create(); return rt; }

        static float[] ReadF(RenderTexture rt)
        {
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); t.Apply();
            RenderTexture.active = prev;
            var a = new float[rt.width * rt.height * 4]; t.GetRawTextureData<float>().CopyTo(a);
            UnityEngine.Object.DestroyImmediate(t); return a;
        }
        static byte[] ReadB(RenderTexture rt)
        {
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false, false);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); t.Apply();
            RenderTexture.active = prev;
            var b = t.GetRawTextureData<byte>().ToArray();
            UnityEngine.Object.DestroyImmediate(t); return b;
        }
        static double SumA(float[] a) { double s = 0; for (int i = 3; i < a.Length; i += 4) s += a[i]; return s; }
        static double SumB(byte[] b) { double s = 0; for (int i = 3; i < b.Length; i += 4) s += b[i]; return s / 255.0; }

        // ================================================================ F1: CPU Float64 reference harness
        [MenuItem("AB16 Phase 65f/01 CPU reference identity")]
        public static string CpuIdentity()
        {
            try
            {
                Dir(Metrics); Dir(Logs);
                if (!Open()) return "{\"ok\":false,\"error\":\"scene missing\"}";
                SetAA(1, 0f, 0);
                var rt = RF(W, H); Render(rt);
                var frame = ReadF(rt);                 // bit-exact readback, proven in 6.5e
                UnityEngine.Object.DestroyImmediate(rt);

                // CPU Float64 accumulation of the SAME frozen array, 64 times, /64
                var acc = new double[frame.Length];
                for (int k = 0; k < 64; k++) for (int i = 0; i < acc.Length; i++) acc[i] += frame[i];
                for (int i = 0; i < acc.Length; i++) acc[i] /= 64.0;

                double maxAbs = 0, mae = 0;
                for (int i = 0; i < acc.Length; i++) { double d = Math.Abs(acc[i] - frame[i]); if (d > maxAbs) maxAbs = d; mae += d; }
                mae /= acc.Length;
                double eFrame = SumA(frame), eAcc = 0; for (int i = 3; i < acc.Length; i += 4) eAcc += acc[i];

                var rows = new List<string>();
                rows.Add("check,metric,value,pass,note");
                rows.Add("cpu64_accumulate_64x, max_abs, " + F(maxAbs, 15) + ", " + (maxAbs == 0 ? "PASS" : "FAIL") + ", Float64 accumulation of a frozen array must be identity");
                rows.Add("cpu64_accumulate_64x, mae, " + F(mae, 15) + ", " + (mae == 0 ? "PASS" : "FAIL") + ", full RGBA");
                rows.Add("cpu64_accumulate_64x, E, " + F(eAcc, 9) + ", " + (Math.Abs(eAcc - eFrame) == 0 ? "PASS" : "FAIL") + ", E_frame=" + F(eFrame, 9));
                File.WriteAllText(P(Metrics + "/cpu_reference_identity.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"identityMaxAbs\":" + F(maxAbs, 15) + ",\"identityMae\":" + F(mae, 15)
                         + ",\"frameE\":" + F(eFrame, 9) + ",\"accE\":" + F(eAcc, 9) + ",\"pass\":" + (maxAbs == 0 ? "true" : "false") + "}";
                File.WriteAllText(P(Logs + "/f_cpu_identity.json"), json, new UTF8Encoding(false));
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }

        // ================================================================ F2: G3 historical reproduction + 4-way format matrix
        [MenuItem("AB16 Phase 65f/02 G3 reproduction + format matrix")]
        public static string Reproduce()
        {
            try
            {
                Dir(Metrics); Dir(Logs); Dir(Caps);
                if (!Open()) return "{\"ok\":false,\"error\":\"scene missing\"}";
                SetAA(1, 0f, 0);
                int sw = W * SS, sh = H * SS;

                // --- Path A (historical 6.5b): render into ARGB32/sRGB, read bytes, alpha/255
                var aRT = RB(sw, sh); Render(aRT);
                double eA = SumB(ReadB(aRT)) / (SS * SS);

                // --- Path A2: same ARGB32 RT content, read as float  (isolates READBACK)
                double eA2 = SumA(ReadF(aRT)) / (SS * SS);

                // --- Path B (6.5d): render into ARGBFloat/linear, read float
                var bRT = RF(sw, sh); Render(bRT);
                double eB = SumA(ReadF(bRT)) / (SS * SS);

                // --- Path B2: same ARGBFloat RT content, blit to ARGB32 and read bytes (isolates RENDER TARGET)
                var bCopy = RB(sw, sh);
                Graphics.Blit(bRT, bCopy);
                double eB2 = SumB(ReadB(bCopy)) / (SS * SS);

                UnityEngine.Object.DestroyImmediate(aRT); UnityEngine.Object.DestroyImmediate(bRT); UnityEngine.Object.DestroyImmediate(bCopy);

                var rows = new List<string>();
                rows.Add("path,render_target,readback,E,vs_theory_pct,vs_hist_pct,isolates");
                void Row(string n, string rt, string rd, double e, string iso) => rows.Add(string.Join(",", new[] {
                    n, rt, rd, F(e, 6), F(100.0*(e-TheoryE)/TheoryE, 3), F(100.0*(e-HistE)/HistE, 3), iso }));
                Row("A_historical_6.5b", "ARGB32 sRGB", "byte/255", eA, "baseline; the exact method that produced 1.266605");
                Row("A2_sameRT_floatread", "ARGB32 sRGB", "float readback", eA2, "READBACK path only");
                Row("B_6.5d", "ARGBFloat Linear", "float", eB, "render-target format + readback");
                Row("B2_sameRT_byteread", "ARGBFloat Linear", "byte via blit", eB2, "RENDER TARGET format only");

                // --- jitter 8x8 at 1x, CPU Float64 accumulation (no GPU accumulator anywhere)
                var accJ = new double[W * H * 4];
                for (int iy = 0; iy < SS; iy++) for (int ix = 0; ix < SS; ix++)
                    {
                        var rt = RF(W, H);
                        Render(rt, (ix + 0.5f) / SS - 0.5f, (iy + 0.5f) / SS - 0.5f, warmup: false);
                        var f = ReadF(rt); UnityEngine.Object.DestroyImmediate(rt);
                        for (int k = 0; k < accJ.Length; k++) accJ[k] += f[k];
                    }
                for (int k = 0; k < accJ.Length; k++) accJ[k] /= (SS * SS);
                double eJ = 0; for (int i = 3; i < accJ.Length; i += 4) eJ += accJ[i];
                Row("J_jitter_8x8_1x_cpu", "ARGBFloat Linear", "float, CPU64 accum", eJ, "6.5c/6.5d method, GPU accumulator removed");

                File.WriteAllText(P(Metrics + "/reference_reproduction.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"A_historical\":" + F(eA, 6) + ",\"A2_floatread\":" + F(eA2, 6)
                         + ",\"B_floatRT\":" + F(eB, 6) + ",\"B2_byteread\":" + F(eB2, 6) + ",\"J_jitter_cpu\":" + F(eJ, 6)
                         + ",\"theory\":" + F(TheoryE, 6) + ",\"historical\":" + F(HistE, 6)
                         + ",\"A_reproduces_historical\":" + (Math.Abs(eA - HistE) / HistE < 0.01 ? "true" : "false")
                         + ",\"B_reproduces_historical\":" + (Math.Abs(eB - HistE) / HistE < 0.01 ? "true" : "false")
                         + ",\"J_reproduces_historical\":" + (Math.Abs(eJ - HistE) / HistE < 0.01 ? "true" : "false")
                         + ",\"csv\":\"metrics/reference_reproduction.csv\"}";
                File.WriteAllText(P(Logs + "/f_g3_reproduction.json"), json, new UTF8Encoding(false));
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }

        // ================================================================ F3: real-room ROI fidelity (only if reference gate passed)
        [MenuItem("AB16 Phase 65f/03 Real-room ROI F0/F1/F2")]
        public static string RoomRoi()
        {
            try
            {
                Dir(Metrics); Dir(Logs);
                // reference gate: the historical spatial 8x must reproduce 1.266605 (see F2 result)
                var g3 = File.Exists(P(Logs + "/f_g3_reproduction.json"))
                    ? File.ReadAllText(P(Logs + "/f_g3_reproduction.json")) : "";
                if (!g3.Contains("\"A_reproduces_historical\":true"))
                    return "{\"ok\":false,\"error\":\"reference gate NOT passed — run F2 first and require A_reproduces_historical=true\"}";

                EditorSceneManager.OpenScene("Assets/AB16_Phase64/Scenes/AB16_Phase64_StaticQuality.unity", OpenSceneMode.Single);
                var g = GameObject.Find("AtlasDormRoot")?.GetComponent<GaussianSplatRenderer>();
                var cam = GameObject.Find("QualityCam")?.GetComponent<Camera>();
                if (g == null || cam == null) return "{\"ok\":false,\"error\":\"room quality scene missing\"}";
                g.Update(); var cs = g.m_CSSplatUtilities;

                const int RW = 1920, RH = 1080, SSA = 4;      // 4x ROI supersample, not full-frame 8x64
                // 3 ROIs: thin bunk bars (upper right), desk legs (lower centre), flat door panel (left)
                var rois = new (string id, int x, int y, int w, int h)[] {
                    ("bunk_bars", 1180, 620, 320, 180),
                    ("desk_legs", 700, 120, 320, 180),
                    ("door_panel", 60, 380, 320, 180)
                };
                // camera pose = the validated bunk close-up view
                var mn = new Vector3(0.887939453f, -0.03930664f, -0.09814453f);
                var mx = new Vector3(5.47387695f, 2.90307617f, 5.80151367f);
                var sz = mx - mn;
                var pos = new Vector3(mn.x + sz.x * 0.34f, mn.y + 1.28f, mn.z + sz.z * 0.30f);
                var look = new Vector3(mn.x + sz.x * 0.10f, mn.y + 1.62f, mn.z + sz.z * 0.58f);
                cam.transform.position = pos; cam.transform.rotation = Quaternion.LookRotation((look - pos).normalized, Vector3.up);

                var variants = new (string id, int en, float eps, int comp)[] { ("F0",0,0.3f,0), ("F1",1,0f,0), ("F2",1,0.3f,1) };
                var rows = new List<string>();
                rows.Add("roi,variant,psnr_vs_roi_reference_db,mae_linear,mean_luma,note");

                foreach (var roi in rois)
                {
                    // ROI reference: F1 at SSA x, read ARGB32/sRGB (the path that reproduces the historical E)
                    var refRT = new RenderTexture(roi.w * SSA, roi.h * SSA, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); refRT.Create();
                    var prevT = cam.targetTexture; var prevA = cam.aspect;
                    cam.targetTexture = refRT; cam.aspect = RW / (float)RH;
                    cam.rect = new Rect(roi.x / (float)RW, roi.y / (float)RH, roi.w / (float)RW, roi.h / (float)RH);
                    SetAA(1, 0f, 0); cam.Render(); cam.Render();
                    cam.rect = new Rect(0, 0, 1, 1); cam.targetTexture = prevT; cam.aspect = prevA;
                    var refB = ReadB(refRT); UnityEngine.Object.DestroyImmediate(refRT);

                    foreach (var v in variants)
                    {
                        SetAA(v.en, v.eps, v.comp);
                        var rt = new RenderTexture(roi.w, roi.h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); rt.Create();
                        var pp = cam.targetTexture; var pa = cam.aspect;
                        cam.targetTexture = rt; cam.aspect = RW / (float)RH;
                        cam.rect = new Rect(roi.x / (float)RW, roi.y / (float)RH, roi.w / (float)RW, roi.h / (float)RH);
                        cam.Render(); cam.Render();
                        cam.rect = new Rect(0, 0, 1, 1); cam.targetTexture = pp; cam.aspect = pa;
                        var vb = ReadB(rt); UnityEngine.Object.DestroyImmediate(rt);

                        double se = 0, ae = 0, luma = 0; int n = 0;
                        for (int i = 0; i < vb.Length; i += 4)
                        {
                            int dr = vb[i] - refB[i], dg = vb[i + 1] - refB[i + 1], db = vb[i + 2] - refB[i + 2];
                            se += dr * dr + dg * dg + db * db; ae += Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db);
                            luma += 0.2126 * vb[i] + 0.7152 * vb[i + 1] + 0.0722 * vb[i + 2]; n++;
                        }
                        double mse = se / Math.Max(1, n * 3), mae = ae / Math.Max(1, n * 3), lm = luma / Math.Max(1, n);
                        rows.Add(string.Join(",", new[] { roi.id, v.id, F(mse <= 0 ? 99 : 10 * Math.Log10(65025.0 / mse), 3), F(mae, 4), F(lm, 2),
                            "ROI " + roi.w + "x" + roi.h + " at " + roi.x + "," + roi.y + "; ref=F1@" + SSA + "x" }));
                    }
                }
                SetAA(0, 0.3f, 0);
                File.WriteAllText(P(Metrics + "/phase65f_room_roi.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"rois\":" + rois.Length + ",\"supersample\":" + SSA + ",\"csv\":\"metrics/phase65f_room_roi.csv\",\"rows\":" + (rows.Count - 1) + "}";
                File.WriteAllText(P(Logs + "/f_room_roi.json"), json, new UTF8Encoding(false));
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }
    }
}
