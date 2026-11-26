// ============================================================================
// AB16 Phase 7.1 — independent GPU time, measured in Editor PLAY mode.
//
// WHY THIS FILE EXISTS
//   In edit mode no GPU timestamp source produces samples (see logs/gpu_timing.json and
//   reports/sections/gpu_timing.md): FrameTimingManager has no player loop to sample and the
//   ProfilerRecorder GPU stats report count=0. In PLAY mode the same probe returns
//   available:true (FrameTimingManager.GetLatestTimings, gpuFrameTime) — MEASURED.
//
// WHAT IT MEASURES, AND WHAT IT DOES NOT
//   * gpuFrameTime is the WHOLE-FRAME GPU time of the Editor Game view at the Game view
//     resolution (NOT 1920x1080), including all non-splat work and editor compositing.
//   * To attribute a splat share, it runs two phases with the identical frame path:
//       phase A: GaussianSplatRenderer enabled
//       phase B: GaussianSplatRenderer disabled (component disabled for the duration; the
//                change is transient Play-mode state and is reverted before this method ends)
//     The A-B difference is a **differenced whole-frame GPU cost of the splat layer**, still
//     including the caveat that fixed frame overhead partly cancels only if it is truly common.
//   * It is NOT a 1920x1080 production GPU time. Never present it as one.
//
// SAFETY
//   * never writes ProjectSettings / assets / scenes; toggles only the component's enabled flag
//     in Play mode and restores it; unregisters its update hook; exits cleanly if it times out.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

using UnityEditor;
using UnityEngine;

using GaussianSplatting4D.Runtime;

namespace AB16Phase71
{
    public static class GpuPlay
    {
        const string OutRel = "AB16_Phase71_Work/metrics/gpu_timing_playmode_series.json";
        const int Warmup = 40;          // frames discarded at the start of each phase
        const int SamplesPerPhase = 180;
        const int MaxFrames = 3000;     // hard stop

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string N(double v, int d = 4) => v.ToString("F" + d, Inv);
        static string J(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static string P(string rel) => Path.GetFullPath(rel);

        static bool s_running;
        static string s_phase = "idle";
        static int s_frame, s_phaseFrame, s_totalFrames;
        static readonly List<double> s_gpuA = new List<double>(), s_cpuA = new List<double>();
        static readonly List<double> s_gpuB = new List<double>(), s_cpuB = new List<double>();
        static GaussianSplatRenderer s_g;
        static string s_error;
        static bool s_restored;

        public static string Status()
        {
            return "{\"running\":" + (s_running ? "true" : "false") + ",\"phase\":" + J(s_phase)
                 + ",\"frame\":" + s_frame + ",\"phaseFrame\":" + s_phaseFrame
                 + ",\"samplesA\":" + s_gpuA.Count + ",\"samplesB\":" + s_gpuB.Count
                 + ",\"error\":" + J(s_error) + "}";
        }

        public static string Begin()
        {
            if (!EditorApplication.isPlaying)
                return "{\"ok\":false,\"error\":\"not in Play mode — this measurement only works in Play mode\"}";
            if (s_running) return "{\"ok\":false,\"error\":\"already running\",\"status\":" + Status() + "}";

            s_gpuA.Clear(); s_cpuA.Clear(); s_gpuB.Clear(); s_cpuB.Clear();
            s_error = null; s_frame = 0; s_phaseFrame = 0; s_totalFrames = 0; s_restored = false;
            s_running = true; s_phase = "warmup";

            var all = UnityEngine.Object.FindObjectsByType<GaussianSplatRenderer>(FindObjectsSortMode.None);
            s_g = all != null && all.Length > 0 ? all[0] : null;
            if (s_g == null) { s_error = "no GaussianSplatRenderer in the active scene"; }

            FrameTimingManager.CaptureFrameTimings();
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            return "{\"ok\":true,\"started\":true,\"renderer\":" + J(s_g == null ? "" : s_g.name)
                 + ",\"rendererEnabled\":" + (s_g != null && s_g.enabled ? "true" : "false")
                 + ",\"out\":" + J(OutRel) + "}";
        }

        static void Tick()
        {
            if (!s_running) return;
            try
            {
                if (!EditorApplication.isPlaying) { Finish("play mode ended before sampling completed"); return; }
                s_totalFrames++;
                if (s_totalFrames > MaxFrames) { Finish("frame budget exceeded"); return; }

                FrameTimingManager.CaptureFrameTimings();
                var arr = new FrameTiming[1];
                uint got = FrameTimingManager.GetLatestTimings(1, arr);
                double gpu = -1, cpu = -1;
                if (got > 0)
                {
                    gpu = arr[0].gpuFrameTime;
                    cpu = arr[0].cpuFrameTime;
                }

                if (s_phase == "warmup")
                {
                    if (++s_phaseFrame >= Warmup && s_g != null)
                    {
                        s_phase = "A"; s_phaseFrame = 0; s_frame = 0;
                        s_g.enabled = true;      // phase A: splats ON
                    }
                    return;
                }

                if (s_phase == "A")
                {
                    if (gpu > 0 && !double.IsNaN(gpu)) { s_gpuA.Add(gpu); s_cpuA.Add(cpu); }
                    if (++s_phaseFrame >= SamplesPerPhase)
                    {
                        s_phase = "B"; s_phaseFrame = 0;
                        if (s_g != null) s_g.enabled = false;    // phase B: splats OFF
                        // let the disable settle before sampling
                    }
                    return;
                }

                if (s_phase == "B")
                {
                    if (s_phaseFrame >= 10 && gpu > 0 && !double.IsNaN(gpu)) { s_gpuB.Add(gpu); s_cpuB.Add(cpu); }
                    if (++s_phaseFrame >= SamplesPerPhase + 10) Finish(null);
                }
            }
            catch (Exception e) { Finish(e.Message); }
        }

        static void Finish(string error)
        {
            if (!s_running) return;
            s_running = false;
            s_phase = "done";
            EditorApplication.update -= Tick;
            try
            {
                if (s_g != null && !s_restored) { s_g.enabled = true; s_restored = true; }
                if (error != null) s_error = error;

                var sb = new StringBuilder("{");
                sb.Append("\"ok\":" + (s_error == null && s_gpuA.Count > 0 && s_gpuB.Count > 0 ? "true" : "false"));
                sb.Append(",\"regime\":" + J("editor-playmode"));
                sb.Append(",\"api\":" + J("FrameTimingManager.GetLatestTimings / gpuFrameTime"));
                sb.Append(",\"scope\":" + J("whole frame, Editor Game view resolution, includes all non-splat work"));
                sb.Append(",\"error\":" + J(s_error));
                sb.Append(",\"phaseSamples\":{\"A_splats_on\":" + s_gpuA.Count + ",\"B_splats_off\":" + s_gpuB.Count + "}");
                sb.Append(",\"stats\":" + StatsJson(s_gpuA, s_gpuB));
                sb.Append(",\"cpuFrameMs\":" + StatsJson(s_cpuA, s_cpuB));
                sb.Append(",\"env\":" + EnvJson());
                sb.Append(",\"caveat\":" + J("gpuFrameTime is a whole-frame GPU time at the Editor Game view resolution, NOT the 1920x1080 capture path. The A-B difference is the splat layer's differenced whole-frame GPU cost with the renderer component disabled; fixed frame overhead cancels only to the extent it is genuinely common. Do not compare these numbers with the sync-readback ms in the handover (those are CPU-inclusive upper bounds)."));
                sb.Append("}");
                var json = sb.ToString();
                var f = P(OutRel);
                var d = Path.GetDirectoryName(f);
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                File.WriteAllText(f, json, new UTF8Encoding(false));
            }
            catch (Exception e) { s_error = "finish: " + e.Message; }
        }

        static string StatsJson(List<double> a, List<double> b)
        {
            string One(List<double> v)
            {
                if (v == null || v.Count == 0) return "{\"n\":0}";
                var s = new List<double>(v); s.Sort();
                double P(double q) => s[Mathf.Clamp((int)Math.Round(q * (s.Count - 1)), 0, s.Count - 1)];
                double avg = s.Average();
                double sd = Math.Sqrt(s.Select(x => (x - avg) * (x - avg)).Average());
                return "{\"n\":" + s.Count + ",\"mean\":" + N(avg) + ",\"sd\":" + N(sd)
                     + ",\"p05\":" + N(P(0.05)) + ",\"p50\":" + N(P(0.5)) + ",\"p95\":" + N(P(0.95))
                     + ",\"min\":" + N(s[0]) + ",\"max\":" + N(s[s.Count - 1]) + "}";
            }
            return "{\"A_splats_on\":" + One(a) + ",\"B_splats_off\":" + One(b) + ",\"delta_ms_p50\":" +
                (a.Count > 0 && b.Count > 0 ? DeltaP50(a, b) : "null") + "}";
        }

        static string DeltaP50(List<double> a, List<double> b)
        {
            var sa = new List<double>(a); sa.Sort();
            var sb2 = new List<double>(b); sb2.Sort();
            double pa = sa[(int)Math.Round(0.5 * (sa.Count - 1))];
            double pb = sb2[(int)Math.Round(0.5 * (sb2.Count - 1))];
            return N(pa - pb);
        }

        static string EnvJson()
        {
            var cam = Camera.main;
            var sb = new StringBuilder("{");
            sb.Append("\"unity\":" + J(Application.unityVersion));
            sb.Append(",\"api\":" + J(SystemInfo.graphicsDeviceType.ToString()));
            sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName));
            sb.Append(",\"isPlaying\":" + (EditorApplication.isPlaying ? "true" : "false"));
            sb.Append(",\"camera\":" + J(cam == null ? "" : cam.name));
            sb.Append(",\"cameraPixels\":\"" + (cam == null ? "?" : cam.pixelWidth + "x" + cam.pixelHeight) + "\"");
            sb.Append(",\"targetTexture\":" + J(cam == null || cam.targetTexture == null ? "null" : cam.targetTexture.name));
            sb.Append(",\"vSyncCount\":" + QualitySettings.vSyncCount);
            sb.Append(",\"enableFrameTimingStats\":" + (UnityEditor.PlayerSettings.enableFrameTimingStats ? "true" : "false"));
            sb.Append(",\"gpuTimerHz\":" + FrameTimingManager.GetGpuTimerFrequency());
            sb.Append(",\"rendererEnabledAtEnd\":" + (s_g != null && s_g.enabled ? "true" : "false"));
            sb.Append(",\"totalFrames\":" + s_totalFrames);
            sb.Append("}");
            return sb.ToString();
        }
    }
}
