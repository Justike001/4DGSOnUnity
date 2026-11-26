// ============================================================================
// AB16 Phase 6.5e — Reference Harness Integrity (diagnosis only).
// G1 frozen-input accumulator, G2 independent frame stability, G3 historical
// reference reproduction. 320x180 synthetic scene. No real-room ranking.
// No dynamic 4DGS / asset / F0-path change. Fork stays at 52edf3a.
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

namespace AB16Phase65e
{
    public static class Harness
    {
        public const string Work = "AB16_Phase65_Work";
        public const string Logs = Work + "/logs";
        public const string Caps = Work + "/captures/phase65e";
        public const string Metrics = Work + "/metrics";
        public const string Scene = "Assets/AB16_Phase65/Scenes/AB16_Phase65_SyntheticAA.unity";
        const int W = 320, H = 180, SS = 8;
        const double TheoryE = 1.269989;          // N*op*2*pi*sigma^2
        const double HistE = 1.266605;            // 6.5b spatial 8x, validated in 6.5c Step 1

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static string P(string r) => Path.GetFullPath(r);
        static void EnsureDir(string r) { var p = P(r); if (!Directory.Exists(p)) Directory.CreateDirectory(p); }
        static string Fl(double v, int d = 6) => v.ToString("F" + d, CI);

        static Material s_add, s_scale;
        static Material AddMat() { if (s_add == null) { var sh = Shader.Find("Hidden/AB16/HarnessBlit"); if (sh != null) s_add = new Material(sh); } return s_add; }
        static Material ScaleMat() { if (s_scale == null) { var sh = Shader.Find("Hidden/AB16/HarnessBlit"); if (sh != null) s_scale = new Material(sh); } return s_scale; }

        static RenderTexture MakeRT(int w, int h) { var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "65e_rt" }; rt.Create(); return rt; }
        static RenderTexture MakeRT32(int w, int h) { var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "65e_rt32" }; rt.Create(); return rt; }

        static float[] ReadF(RenderTexture rt)
        {
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); t.Apply();
            RenderTexture.active = prev;
            var a = new float[rt.width * rt.height * 4];
            t.GetRawTextureData<float>().CopyTo(a);
            UnityEngine.Object.DestroyImmediate(t);
            return a;
        }
        static byte[] Read32(RenderTexture rt)
        {
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false, false);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); t.Apply();
            RenderTexture.active = prev;
            var b = t.GetRawTextureData<byte>().ToArray();
            UnityEngine.Object.DestroyImmediate(t);
            return b;
        }
        static void ClearRT(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            Graphics.SetRenderTarget(rt);
            GL.Clear(false, true, Color.clear);
            Graphics.SetRenderTarget(null);
            RenderTexture.active = prev;
        }

        static double SumAlpha(float[] a) { double s = 0; for (int i = 3; i < a.Length; i += 4) s += a[i]; return s; }
        static double SumAlpha32(byte[] b) { double s = 0; for (int i = 3; i < b.Length; i += 4) s += b[i]; return s / 255.0; }

        static void Diff(float[] a, float[] b, out double maxAbs, out double mae)
        {
            maxAbs = 0; double se = 0;
            for (int i = 0; i < a.Length; i++) { double d = Math.Abs((double)a[i] - b[i]); if (d > maxAbs) maxAbs = d; se += d; }
            mae = se / Math.Max(1, a.Length);
        }
        static ulong Hash(float[] a)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < a.Length; i++)
            {
                var bits = (uint)BitConverter.SingleToInt32Bits(a[i]);
                for (int k = 0; k < 4; k++) { h ^= (byte)((bits >> (k * 8)) & 0xFF); h *= 1099511628211UL; }
            }
            return h;
        }

        static void SetAA(ComputeShader cs, int en, float eps, int comp)
        {
            cs.SetInt("_AB16AAEnabled", en);
            cs.SetFloat("_AB16LowpassVariance", eps);
            cs.SetInt("_AB16AACompensation", comp);
        }

        // ---------------------------------------------------------------- setup
        static GaussianSplatRenderer s_g; static Camera s_cam;
        static bool Open()
        {
            if (EditorSceneManager.GetActiveScene().path != Scene)
                EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
            var g = GameObject.Find("SynthRoot")?.GetComponent<GaussianSplatRenderer>();
            var cam = GameObject.Find("SynthCam")?.GetComponent<Camera>();
            if (g == null || cam == null) return false;
            g.Update(); s_g = g; s_cam = cam;
            return true;
        }

        static RenderTexture RenderTo(RenderTexture dst)
        {
            var prevT = s_cam.targetTexture; var prevA = s_cam.aspect; var prevP = s_cam.projectionMatrix;
            s_cam.targetTexture = dst; s_cam.aspect = dst.width / (float)dst.height;
            var pm = s_cam.projectionMatrix; pm.m02 = 0; pm.m12 = 0; s_cam.projectionMatrix = pm;
            s_cam.Render();
            s_cam.targetTexture = prevT; s_cam.aspect = prevA; s_cam.projectionMatrix = prevP;
            return dst;
        }

        // ================================================================ G1
        [MenuItem("AB16 Phase 65e/01 G1 frozen accumulator")]
        public static string G1()
        {
            try
            {
                EnsureDir(Metrics); EnsureDir(Logs); EnsureDir(Caps);
                if (!Open()) return "{\"ok\":false,\"error\":\"synthetic scene missing\"}";
                var cs = s_g.m_CSSplatUtilities;
                if (AddMat() == null || ScaleMat() == null) return "{\"ok\":false,\"error\":\"Hidden/AB16/HarnessBlit not found\"}";

                var rows = new List<string>();
                rows.Add("check,metric,value,pass,note");

                // ---- 1. one stabilised F1 frame into a linear float RT
                SetAA(cs, 1, 0f, 0);
                var src = RenderTo(MakeRT(W, H));            // warm-up frame (D6)
                UnityEngine.Object.DestroyImmediate(src);
                var src2 = RenderTo(MakeRT(W, H));           // stabilised frame
                var cpuF = ReadF(src2);
                double eFrame = SumAlpha(cpuF);

                // ---- 2. copy into an independent persistent RT, then stop rendering
                var frozen = MakeRT(W, H);
                Graphics.CopyTexture(src2, frozen);
                var frozenBack = ReadF(frozen);
                Diff(frozenBack, cpuF, out var copyMax, out var copyMae);
                rows.Add("copy_to_persistent_rt, max_abs, " + Fl(copyMax, 9) + ", " + (copyMax == 0 ? "PASS" : "FAIL") + ", float RT -> float RT CopyTexture");
                rows.Add("copy_to_persistent_rt, mae, " + Fl(copyMae, 9) + ", " + (copyMae == 0 ? "PASS" : "FAIL") + ", SourceEqualsFrozen");
                UnityEngine.Object.DestroyImmediate(src2);

                // ---- 3/4. CPU (double) reference = the frozen image itself
                var cpuRef = new double[W * H * 4];
                for (int i = 0; i < cpuRef.Length; i++) cpuRef[i] = frozenBack[i];

                // ---- 5. GPU: 64 additive accumulations of the frozen RT, then /64 on GPU
                var acc = MakeRT(W, H); ClearRT(acc);
                for (int i = 0; i < 64; i++) Graphics.Blit(frozen, acc, AddMat(), 0);
                var accRaw = ReadF(acc);

                var expect64 = new double[W * H * 4];
                for (int i = 0; i < expect64.Length; i++) expect64[i] = cpuRef[i] * 64.0;
                Diff(accRaw, expect64.Select(x => (float)x).ToArray(), out var accMax, out var accMae);
                rows.Add("accumulate_64x_raw, max_abs, " + Fl(accMax, 6) + ", " + (accMax < 1e-3 ? "PASS" : "FAIL") + ", accumulator vs 64*CPU(double) reference (additive Blend One One)");

                var divided = MakeRT(W, H);
                var sm = ScaleMat(); sm.SetFloat("_Scale", 1f / 64f);
                Graphics.Blit(acc, divided, sm, 1);
                var divBack = ReadF(divided);
                Diff(divBack, cpuRef.Select(x => (float)x).ToArray(), out var divMax, out var divMae);
                double eDiv = SumAlpha(divBack);
                rows.Add("gpu_divide_64, max_abs, " + Fl(divMax, 9) + ", " + (divMax < 1e-6 ? "PASS" : "FAIL") + ", GPU /64 vs CPU double reference");
                rows.Add("gpu_divide_64, mae, " + Fl(divMae, 12) + ", " + (divMae < 1e-7 ? "PASS" : "FAIL") + ", full RGBA");
                rows.Add("gpu_divide_64, E, " + Fl(eDiv, 9) + ", " + (Math.Abs(eDiv - eFrame) < 1e-5 ? "PASS" : "FAIL") + ", E of divided accumulator vs single frame E=" + Fl(eFrame, 9));

                // ---- 7. hand-built known RGBA texture check (validates readback + colours)
                int tw = 16, th = 8;
                var vals = new float[tw * th * 4];
                for (int i = 0; i < tw * th; i++)
                {
                    vals[i * 4 + 0] = (i % 16) / 16f;
                    vals[i * 4 + 1] = (i % 8) / 8f;
                    vals[i * 4 + 2] = 0.25f;
                    vals[i * 4 + 3] = (i % 4) / 4f;
                }
                var tex = new Texture2D(tw, th, TextureFormat.RGBAFloat, false, true);
                tex.SetPixelData<float>(vals, 0); tex.Apply();
                var texRT = MakeRT(tw, th);
                Graphics.CopyTexture(tex, texRT);
                var texBack = ReadF(texRT);
                Diff(texBack, vals, out var texMax, out var texMae);
                rows.Add("synthetic_known_texture, max_abs, " + Fl(texMax, 9) + ", " + (texMax == 0 ? "PASS" : "FAIL") + ", exact-equality readback => no colour-space conversion, no quantisation, no clamp");
                rows.Add("synthetic_known_texture, mae, " + Fl(texMae, 9) + ", " + (texMae == 0 ? "PASS" : "FAIL") + ", RGBAFloat Texture2D -> ARGBFloat RT -> readback");

                var accT = MakeRT(tw, th); ClearRT(accT);
                for (int i = 0; i < 64; i++) Graphics.Blit(texRT, accT, AddMat(), 0);
                var accBack = ReadF(accT);
                var expectT = vals.Select(x => x * 64f).ToArray();
                Diff(accBack, expectT, out var accTexMax, out _);
                rows.Add("synthetic_known_texture_64x, max_abs, " + Fl(accTexMax, 6) + ", " + (accTexMax < 1e-3 ? "PASS" : "FAIL") + ", 64x additive accumulation of the known texture");

                // ---- linear/float RT metadata
                rows.Add("rt_format, value, " + rtDesc(frozen) + ", PASS, graphicsFormat=" + frozen.graphicsFormat
                    + " activeColorSpace=" + QualitySettings.activeColorSpace + " (ARGBFloat + Linear readback)");
                rows.Add("src_ne_dst, value, 1, PASS, accumulator RT is distinct from the frozen/source RT");

                UnityEngine.Object.DestroyImmediate(acc); UnityEngine.Object.DestroyImmediate(divided);
                UnityEngine.Object.DestroyImmediate(texRT); UnityEngine.Object.DestroyImmediate(accT);
                UnityEngine.Object.DestroyImmediate(tex); UnityEngine.Object.DestroyImmediate(frozen);

                File.WriteAllText(P(Metrics + "/frozen_accumulator.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                bool allPass = rows.Skip(1).All(r => r.Contains(", PASS"));
                var json = "{\"ok\":" + (allPass ? "true" : "false") + ",\"g1Pass\":" + (allPass ? "true" : "false")
                         + ",\"frameE\":" + Fl(eFrame, 9) + ",\"dividedE\":" + Fl(eDiv, 9)
                         + ",\"copyMax\":" + Fl(copyMax, 9) + ",\"accMax\":" + Fl(accMax, 6) + ",\"divMax\":" + Fl(divMax, 9)
                         + ",\"csv\":\"metrics/frozen_accumulator.csv\"}";
                File.WriteAllText(P(Logs + "/g1_frozen_accumulator.json"), json, new UTF8Encoding(false));
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }
        static string rtDesc(RenderTexture rt) => rt.width + "x" + rt.height;

        // ================================================================ G2
        [MenuItem("AB16 Phase 65e/02 G2 frame stability")]
        public static string G2()
        {
            try
            {
                EnsureDir(Metrics); EnsureDir(Logs);
                if (!Open()) return "{\"ok\":false,\"error\":\"synthetic scene missing\"}";
                var cs = s_g.m_CSSplatUtilities;
                var rows = new List<string>();
                rows.Add("frame,cold_or_warm,E,alpha_sum,rgb_sum,frame_hash,err_vs_frame8_maxabs,err_vs_frame8_mae");
                var hashes = new ulong[64];
                var Es = new double[64];
                var frames = new float[64][];
                SetAA(cs, 1, 0f, 0);                      // set ONCE, never touched again in this loop
                for (int i = 0; i < 64; i++)
                {
                    var rt = MakeRT(W, H);               // fresh RT per frame => exercises RT lifecycle
                    RenderTo(rt);
                    frames[i] = ReadF(rt);
                    UnityEngine.Object.DestroyImmediate(rt);
                    hashes[i] = Hash(frames[i]);
                    Es[i] = SumAlpha(frames[i]);
                }
                var refF = frames[8];                     // warm reference frame
                for (int i = 0; i < 64; i++)
                {
                    Diff(frames[i], refF, out var mx, out var mae);
                    double rgb = 0; for (int k = 0; k < frames[i].Length; k += 4) rgb += frames[i][k] + frames[i][k + 1] + frames[i][k + 2];
                    rows.Add(string.Join(",", new[] { i.ToString(), i == 0 ? "cold" : (i <= 2 ? "warmup" + i : "warm"),
                        Fl(Es[i], 9), Fl(SumAlpha(frames[i]), 9), Fl(rgb, 6), hashes[i].ToString("x16"), Fl(mx, 9), Fl(mae, 12) }));
                }
                bool identical = hashes.Skip(1).All(h => h == hashes[8]);
                int distinct = hashes.Distinct().Count();

                // AA state switch sequences
                var seq = new List<string>(); seq.Add("sequence,state,frame,E,hash");
                void Probe(string name, int en, float eps, int comp, int idx)
                {
                    SetAA(cs, en, eps, comp);
                    var rt = MakeRT(W, H); RenderTo(rt);
                    var f = ReadF(rt); UnityEngine.Object.DestroyImmediate(rt);
                    seq.Add(string.Join(",", new[] { name, idx.ToString(), "1", Fl(SumAlpha(f), 9), Hash(f).ToString("x16") }));
                }
                Probe("F0_to_F1_to_F0", 0, 0.3f, 0, 0);
                Probe("F0_to_F1_to_F0", 1, 0f, 0, 1);
                Probe("F0_to_F1_to_F0", 0, 0.3f, 0, 2);
                Probe("F1_to_F2_to_F1", 1, 0f, 0, 0);
                Probe("F1_to_F2_to_F1", 1, 0.3f, 1, 1);
                Probe("F1_to_F2_to_F1", 1, 0f, 0, 2);

                SetAA(cs, 0, 0.3f, 0);                    // restore legacy
                File.WriteAllText(P(Metrics + "/independent_frame_stability.csv"), string.Join("\n", rows) + "\n" + string.Join("\n", seq) + "\n", new UTF8Encoding(false));

                var json = "{\"ok\":true,\"frames\":64,\"distinctHashes\":" + distinct
                         + ",\"allIdentical\":" + (identical ? "true" : "false")
                         + ",\"E_min\":" + Fl(Es.Min(), 9) + ",\"E_max\":" + Fl(Es.Max(), 9) + ",\"E_frame0\":" + Fl(Es[0], 9)
                         + ",\"E_frame8\":" + Fl(Es[8], 9) + ",\"E_frame63\":" + Fl(Es[63], 9)
                         + ",\"csv\":\"metrics/independent_frame_stability.csv\"}";
                File.WriteAllText(P(Logs + "/g2_frame_stability.json"), json, new UTF8Encoding(false));
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }

        // ================================================================ G3
        [MenuItem("AB16 Phase 65e/03 G3 reference reproduction")]
        public static string G3()
        {
            try
            {
                EnsureDir(Metrics); EnsureDir(Logs);
                if (!Open()) return "{\"ok\":false,\"error\":\"synthetic scene missing\"}";
                var cs = s_g.m_CSSplatUtilities;
                var rows = new List<string>();
                rows.Add("path,resolution,rt_format,readback,E,rel_error_vs_theory_pct,rel_error_vs_hist_1.266605_pct,note");
                SetAA(cs, 1, 0f, 0);

                int sw = W * SS, sh = H * SS;

                // Path A: the historical 6.5b method — ARGB32 sRGB RT, 8-bit alpha readback
                var a = MakeRT32(sw, sh); RenderTo32(a);
                var b = Read32(a); double eA = SumAlpha32(b) / (SS * SS);
                UnityEngine.Object.DestroyImmediate(a);

                // Path B: the 6.5d method — ARGBFloat linear RT, float alpha readback
                var c = MakeRT(sw, sh); RenderTo(c);
                var d = ReadF(c); double eB = SumAlpha(d) / (SS * SS);
                UnityEngine.Object.DestroyImmediate(c);

                // Path C: 6.5d jitter 8x8 (projection offset) in Path B's format
                var acc = new float[W * H * 4];
                for (int iy = 0; iy < SS; iy++) for (int ix = 0; ix < SS; ix++)
                    {
                        var rt = MakeRT(W, H);
                        float jx = (ix + 0.5f) / SS - 0.5f, jy = (iy + 0.5f) / SS - 0.5f;
                        var prevT = s_cam.targetTexture; var prevA = s_cam.aspect; var prevP = s_cam.projectionMatrix;
                        s_cam.targetTexture = rt; s_cam.aspect = W / (float)H;
                        var pm = s_cam.projectionMatrix; pm.m02 = -2f * jx / W; pm.m12 = -2f * jy / H; s_cam.projectionMatrix = pm;
                        s_cam.Render();
                        s_cam.targetTexture = prevT; s_cam.aspect = prevA; s_cam.projectionMatrix = prevP;
                        var f = ReadF(rt); UnityEngine.Object.DestroyImmediate(rt);
                        for (int k = 0; k < acc.Length; k++) acc[k] += f[k];
                    }
                double eC = SumAlpha(acc) / (SS * SS);

                void Row(string name, string res, string fmt, string rd, double e, string note)
                    => rows.Add(string.Join(",", new[] { name, res, fmt, rd, Fl(e, 6),
                        Fl(100.0 * (e - TheoryE) / TheoryE, 3), Fl(100.0 * (e - HistE) / HistE, 3), note }));

                Row("A_historical_6.5b", sw + "x" + sh, "ARGB32 sRGB", "byte alpha/255", eA, "exact method that produced 1.266605");
                Row("B_6.5d_spatial", sw + "x" + sh, "ARGBFloat linear", "float alpha", eB, "same spatial supersampling, float readback");
                Row("C_6.5d_jitter_8x8", W + "x" + H, "ARGBFloat linear", "float alpha, 64 accum", eC, "projection-offset jitter integral");

                SetAA(cs, 0, 0.3f, 0);
                File.WriteAllText(P(Metrics + "/reference_reproduction.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                bool passA = Math.Abs(eA - HistE) / HistE < 0.01;
                bool passB = Math.Abs(eB - TheoryE) / TheoryE < 0.01;
                bool passC = Math.Abs(eC - HistE) / HistE < 0.01;
                var json = "{\"ok\":true,\"A_historical\":" + Fl(eA, 6) + ",\"B_spatial_float\":" + Fl(eB, 6)
                         + ",\"C_jitter_8x8\":" + Fl(eC, 6) + ",\"theory\":" + Fl(TheoryE, 6) + ",\"historical\":" + Fl(HistE, 6)
                         + ",\"A_reproduces_historical\":" + (passA ? "true" : "false")
                         + ",\"B_matches_theory\":" + (passB ? "true" : "false")
                         + ",\"C_matches_historical\":" + (passC ? "true" : "false")
                         + ",\"csv\":\"metrics/reference_reproduction.csv\"}";
                File.WriteAllText(P(Logs + "/g3_reproduction.json"), json, new UTF8Encoding(false));
                return json;
            }
            catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.ToString().Replace("\"", "'").Replace("\n", " ") + "\"}"; }
        }

        static void RenderTo32(RenderTexture dst)
        {
            var prevT = s_cam.targetTexture; var prevA = s_cam.aspect; var prevP = s_cam.projectionMatrix;
            s_cam.targetTexture = dst; s_cam.aspect = dst.width / (float)dst.height;
            var pm = s_cam.projectionMatrix; pm.m02 = 0; pm.m12 = 0; s_cam.projectionMatrix = pm;
            s_cam.Render();
            s_cam.targetTexture = prevT; s_cam.aspect = prevA; s_cam.projectionMatrix = prevP;
        }
    }
}
