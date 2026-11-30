// ITHACA Phase 4.2 — export a single frozen FreeTimeGS pose as a static 3DGS PLY.
//
// This is the L2 prerequisite: it evaluates the temporal kernel at one time t, applies the
// temporal opacity factor, drops the gaussians that the renderer itself would cull, and writes
// a standard static PLY (logit opacity, log scale, wxyz rotation) that both this project's PLY
// reader and splat-transform accept.
//
// Implementation follows the package's own conventions, verified against the sources:
//   temporal record  : 32 B  { time, duration, vel.xyz, win_start, win_end, reserved }
//   position(t)      : pos + vel * (t - time)                      (object space)
//   temporal factor  : (t < w0 || t >= w1) ? 0 : exp(-0.5*((t-time)/duration)^2)
//   effective alpha  : alpha0 * factor, culled below 1/255
//   PLY opacity      : logit(alpha)   (this project's reader applies sigmoid on import)
// Positions come from the GPU displaced-position buffer (the exact values the renderer uses);
// all other columns come from the package's own 62-float export kernel, so scale/rotation/SH/dc
// keep their canonical PLY encodings.

using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace SplatFX.Editor
{
    public static class IthacaFrozenActorExport
    {
        const int FloatsPerSplat = 62;
        const int TEMPORAL_STRIDE = 32;

        static readonly FieldInfo s_PosDisplaced = typeof(Gaussian4DSplatRenderer)
            .GetField("m_GpuPosDisplaced", BindingFlags.NonPublic | BindingFlags.Instance);

        [MenuItem("SplatFX/Phase 4.2/4. Export frozen actor PLY (t=0.5)", priority = 423)]
        public static void ExportMenu()
        {
            var result = Export(0.5f, "AB16_Phase42_Work/frozen/actor_frozen_t050.ply");
            Debug.Log("[ITHACA 4.2] Frozen actor export\n" + result);
        }

        public static string Export(float t, string outPath)
        {
            var sb = new StringBuilder();
            var rend = UnityEngine.Object.FindFirstObjectByType<Gaussian4DSplatRenderer>();
            if (rend == null) return "no Gaussian4DSplatRenderer in the open scene";
            var actor = rend.GetComponentInParent<SplatTemporalActor>();

            // 1) freeze the pose at t and make sure the temporal kernel actually runs.
            rend.m_Is4D = 1f;
            rend.m_TemporalCurrentTime = t;
            if (actor != null)
            {
                actor.Pause();
                actor.SetTime(t);
            }
            SplatFX.EditorTools.SplatTemporalVerification.RenderFrame(320, 180);

            int n = rend.splatCount;
            if (n <= 0) return "renderer has no splats";

            // 2) evaluate positions on the GPU (object space, exactly what is rasterized).
            var gpuPos = s_PosDisplaced?.GetValue(rend) as GraphicsBuffer;
            if (gpuPos == null || gpuPos.count < n) return "m_GpuPosDisplaced not available";
            var posEval = new Vector3[n];
            gpuPos.GetData(posEval);

            // 3) canonical PLY columns for everything except position/opacity.
            var exportBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, FloatsPerSplat * 4);
            bool ok = false;
            try
            {
                ok = rend.EditExportData(exportBuf, false);
                if (!ok) return "EditExportData returned false";
                var raw = new float[n * FloatsPerSplat];
                exportBuf.GetData(raw);

                // 4) temporal records on the CPU.
                var asset = rend.m_Asset;
                if (asset == null || asset.temporalData == null) return "asset has no temporal data";
                byte[] tmp = asset.temporalData.bytes;
                int stride = asset.temporalStride;
                if (stride != TEMPORAL_STRIDE)
                    sb.AppendLine($"! temporal stride {stride} (expected {TEMPORAL_STRIDE} for FreeTimeGS)");

                float Read(int i, int off) => BitConverter.ToSingle(tmp, i * stride + off);

                // 5) merge and write.
                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                var header = BuildHeader(t);
                int written = 0;
                float alphaSum = 0f;
                var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                var rowBytes = new byte[FloatsPerSplat * 4];

                using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                using (var bw = new BinaryWriter(fs))
                {
                    // header must contain the final vertex count: build rows first, then write.
                    var kept = new System.Collections.Generic.List<int>(n / 4);
                    var alphas = new System.Collections.Generic.List<float>(n / 4);
                    for (int i = 0; i < n; i++)
                    {
                        float mu = Read(i, 0);
                        float dur = Read(i, 4);
                        float w0 = Read(i, 20);
                        float w1 = Read(i, 24);
                        float factor = (t < w0 || t >= w1) ? 0f : Mathf.Exp(-0.5f * Mathf.Pow((t - mu) / Mathf.Max(dur, 1e-6f), 2f));
                        if (factor <= 0f) continue;
                        float logitOpacity = raw[i * FloatsPerSplat + 54];
                        float alpha0 = 1f / (1f + Mathf.Exp(-logitOpacity));
                        float alpha = alpha0 * factor;
                        if (alpha < 1f / 255f) continue;
                        kept.Add(i);
                        alphas.Add(alpha);
                    }

                    bw.Write(Encoding.ASCII.GetBytes(BuildHeaderHeader(kept.Count, t)));
                    var row = new float[FloatsPerSplat];
                    for (int k = 0; k < kept.Count; k++)
                    {
                        int i = kept[k];
                        int b = i * FloatsPerSplat;
                        row[0] = posEval[i].x; row[1] = posEval[i].y; row[2] = posEval[i].z;
                        for (int f = 3; f <= 53; f++) row[f] = raw[b + f];
                        float a = Mathf.Clamp(alphas[k], 1e-4f, 1f - 1e-6f);
                        row[54] = Mathf.Log(a / (1f - a));
                        row[55] = raw[b + 55]; row[56] = raw[b + 56]; row[57] = raw[b + 57];
                        row[58] = raw[b + 58]; row[59] = raw[b + 59]; row[60] = raw[b + 60]; row[61] = raw[b + 61];
                        Buffer.BlockCopy(row, 0, rowBytes, 0, FloatsPerSplat * 4);
                        bw.Write(rowBytes);
                        written++;
                        alphaSum += alphas[k];
                        min = Vector3.Min(min, posEval[i]);
                        max = Vector3.Max(max, posEval[i]);
                    }
                }

                sb.AppendLine($"t={t:F4} splats in asset={n} kept={written} ({100f * written / n:F2}%)");
                sb.AppendLine($"sum alpha={alphaSum:F1}  bounds=({min.x:F3},{min.y:F3},{min.z:F3})..({max.x:F3},{max.y:F3},{max.z:F3})");
                sb.AppendLine($"size=({max.x - min.x:F3},{max.y - min.y:F3},{max.z - min.z:F3})");
                sb.AppendLine("written " + Path.GetFullPath(outPath));
                File.WriteAllText(Path.ChangeExtension(outPath, ".json"),
                    $"{{\"t\":{t},\"splats\":{n},\"kept\":{written},\"sumAlpha\":{alphaSum:F2}," +
                    $"\"boundsMin\":[{min.x:F4},{min.y:F4},{min.z:F4}],\"boundsMax\":[{max.x:F4},{max.y:F4},{max.z:F4}]}}");
            }
            finally
            {
                exportBuf.Release();
            }
            return sb.ToString();
        }

        static string BuildHeader(float t) => BuildHeaderHeader(0, t);

        static string BuildHeaderHeader(int count, float t)
        {
            var sb = new StringBuilder();
            sb.Append("ply\nformat binary_little_endian 1.0\n");
            sb.Append($"comment ithaca_frozen_pose t_endpoint={t:F6}\n");
            sb.Append("comment opacity_encoding=logit scale_encoding=log rot_order=wxyz\n");
            sb.Append("comment source=FreeTimeGS temporal eval (pos=pos+vel*dt, alpha=alpha0*exp(-0.5*((t-mu)/dur)^2))\n");
            sb.Append($"element vertex {count}\n");
            foreach (string p in new[] { "x", "y", "z", "nx", "ny", "nz", "f_dc_0", "f_dc_1", "f_dc_2" })
                sb.Append($"property float {p}\n");
            for (int i = 0; i < 45; i++) sb.Append($"property float f_rest_{i}\n");
            foreach (string p in new[] { "opacity", "scale_0", "scale_1", "scale_2", "rot_0", "rot_1", "rot_2", "rot_3" })
                sb.Append($"property float {p}\n");
            sb.Append("end_header\n");
            return sb.ToString();
        }
    }
}
