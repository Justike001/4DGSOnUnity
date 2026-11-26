// ============================================================================
// AB16 Phase 7.1 - INDEPENDENT GPU TIME PROBE (auditor deliverable, v2)
//
// PURPOSE
//   Decide, honestly and from inside this Editor/D3D12 process, whether any
//   *independent* GPU execution time can be obtained for the static 3DGS path.
//   The Phase 6.3..7.1 performance numbers are all "synchronous readback upper
//   bounds" (CPU-inclusive); handoff section 10.5 flags GPU/CPU time as never
//   separated. This probe reports what is actually reachable instead of guessing.
//
// v2 CHANGES (per Lead instruction)
//   * Candidate selection is now PRIORITISED: (1) the static renderer's own
//     ProfilerMarkers are looked up BY NAME and bound first:
//        GaussianSplat.Draw      (GaussianSplatRenderer.cs:20)
//        GaussianSplat.Compose   (GaussianSplatRenderer.cs:21)
//        GaussianSplat.CalcView  (GaussianSplatRenderer.cs:22)
//        GaussianSplat.Sort      (GaussianSplatRenderer.cs:287)
//        GaussianSplatRenderGraph (GaussianSplatURPFeature.cs:28-29)
//     (2) any marker carrying MarkerFlags.SampleGPU, (3) name-containing-"GPU"
//     markers only as a last resort. Name-only matches are NEVER accepted as GPU
//     time; acceptance requires a SampleGPU marker with TimeNanoseconds samples.
//   * The early 48-candidate cap is gone (kMaxCandidates = 320; the classification
//     loop always scans ALL registered stats). Known CPU false positives
//     (GPUDrivenProcessor.* Burst jobs, MeshSkinning.GPUBatched*, shader-compile
//     markers) are still reported but ranked last and never accepted.
//   * Recorders for the priority markers and for SampleGPU markers are PERSISTENT
//     across Probe() calls, because a ProfilerRecorder needs at least one frame
//     boundary before Count > 0. The first call reports "recorders started"; a
//     second call after >= 1 rendered frame reports their samples. Probe() itself
//     never renders anything.
//
// CREDIBILITY CRITERIA (a number is only accepted as independent GPU time when
// ALL of the following hold; otherwise available=false):
//   1. the value comes from a GPU timestamp source, not from a CPU wait:
//      FrameTimingManager.gpuFrameTime (whole-frame, GPU-timestamped) or a
//      ProfilerRecorder stat whose unit is TimeNanoseconds AND whose marker
//      carries MarkerFlags.SampleGPU (per-marker GPU time when GPU profiling is
//      active);
//   2. samples > 0 from a real frame;
//   3. the value is finite and > 0;
//   4. the scope is stated in the JSON (whole frame vs named marker).
//   A Stopwatch around Camera.Render()/ReadPixels() is explicitly NOT accepted
//   as GPU time - it is a CPU wall-clock upper bound that includes driver
//   submission, waits and the readback stall.
//
// WHAT IT DOES (pure read-only probe; never writes assets/scenes/PlayerSettings)
//   a) FrameTimingManager: IsFeatureEnabled / GetGpuTimerFrequency /
//      GetCpuTimerFrequency / GetVSyncsPerSecond / CaptureFrameTimings /
//      GetLatestTimings. PlayerSettings.enableFrameTimingStats is *read*, never
//      written (writing it dirties ProjectSettings.asset).
//   b) ProfilerRecorderHandle.GetAvailable(): scan ALL stats, classify by
//      priority marker name / MarkerFlags.SampleGPU / name, bind persistent
//      recorders to priority+SampleGPU stats, report unit/validity/count/value,
//      and transiently probe the name-only matches for reporting only.
//   c) Optional frame warm-up (ProbeWithWarmup() only): if an enabled scene
//      camera exists and the Editor is not compiling, render it a few times so
//      recorders/frame-timing can collect samples; also reports the CPU wall
//      time of those renders, clearly labelled CPU-inclusive.
//
// API note: every Unity API used here was checked against the installed
//   6000.6.8f1 managed assemblies (UnityEngine.CoreModule.dll /
//   UnityEditor.CoreModule.dll):
//     Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle.GetAvailable(List<...>)
//     Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle.GetDescription(handle)
//     Unity.Profiling.ProfilerRecorder(handle,int,ProfilerRecorderOptions).{Start,Stop,Dispose,Valid,Count,LastValue,LastValueAsDouble}
//     Unity.Profiling.LowLevel.MarkerFlags.SampleGPU = 256
//     Unity.Profiling.ProfilerMarkerDataUnit.TimeNanoseconds
//     UnityEngine.FrameTimingManager.{IsFeatureEnabled,CaptureFrameTimings,GetLatestTimings,GetGpuTimerFrequency,GetCpuTimerFrequency,GetVSyncsPerSecond}
//     UnityEngine.FrameTiming.{cpuFrameTime,gpuFrameTime,frameStartTimestamp,firstSubmitTimestamp}
//     UnityEditor.PlayerSettings.enableFrameTimingStats (getter/setter present)
//
// USAGE (Editor eval; safe to call any time, ~10-100 ms without warm-up):
//   AB16Phase71.GpuTiming.Probe()            -> detection only (never renders)
//   AB16Phase71.GpuTiming.ProbeWithWarmup()  -> additionally renders 3 frames
//   AB16Phase71.GpuTiming.Shutdown()         -> dispose the persistent recorders
// In Play mode the intended sequence for per-marker samples is:
//   Probe();                       // starts persistent recorders, reports state
//   <wait >= 1 rendered frame>
//   Probe();                       // reads the collected samples
// Returns a single JSON object; extra fields documented in the header of Run().
//
// This file is self-contained: it has no dependency on any other AB16 tool and
// it never throws (all paths are try/catch-guarded and return JSON).
// ============================================================================

#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;

using UnityEditor;
using UnityEngine;

namespace AB16Phase71
{
    public static class GpuTiming
    {
        // ------------------------------------------------------------------ config
        const int kMaxCandidates = 320;        // hard cap on *reported* candidates (classification always scans all)
        const int kMaxPersistentSlots = 96;    // priority + SampleGPU recorders kept alive across calls
        const int kMaxNamesReported = 192;     // names echoed into the JSON
        const int kMaxNotes = 64;
        const int kWarmupFrames = 3;           // ProbeWithWarmup() only
        const int kExpectedStats = 8192;       // initial list capacity only, never a limit
        const double kNsToMs = 1e-6;

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        // The static renderer's own markers; looked up by name and bound first.
        static readonly string[] kPriorityMarkers =
        {
            "GaussianSplat.Draw",
            "GaussianSplat.Sort",
            "GaussianSplat.CalcView",
            "GaussianSplat.Compose",
            "GaussianSplatRenderGraph",
        };

        // Name-only "GPU" matches that are known CPU-side markers; reported but never accepted.
        static readonly string[] kNameOnlyExclusions =
        {
            "GPUDrivenProcessor.",
            "MeshSkinning.GPUBatched",
            "Shader.CreateGPUProgram",
            "Shader.CompileGPUProgram",
            "Shader.DynamicLoadGPUProgram",
        };

        // Persistent recorders (stat name -> recorder + metadata). A recorder needs a frame
        // boundary before Count>0, so Probe() may need to be called twice to read samples.
        sealed class Slot
        {
            public ProfilerRecorder recorder;
            public string stat;
            public string unit = "?";
            public bool sampleGpu;
            public bool priority;
        }

        // One candidate profiler stat found in ProfilerRecorderHandle.GetAvailable().
        sealed class Cand
        {
            public ProfilerRecorderHandle handle;
            public string name = "<unnamed>";
            public string unit = "?";
            public bool sampleGpu;
            public bool priority;
            public bool nameOnly;
        }

        static readonly List<Slot> s_slots = new List<Slot>();
        static readonly Dictionary<string, int> s_slotIndex = new Dictionary<string, int>();
        static bool s_anyRecorderStarted;

        // ------------------------------------------------------------------ entry points
        public static string Probe()
        {
            return Run(false);
        }

        public static string ProbeWithWarmup()
        {
            return Run(true);
        }

        /// <summary>Dispose the persistent ProfilerRecorders (call when done measuring).</summary>
        public static void Shutdown()
        {
            for (int i = 0; i < s_slots.Count; i++)
            {
                try
                {
                    var r = s_slots[i].recorder;
                    r.Stop();
                    r.Dispose();
                }
                catch { }
            }
            s_slots.Clear();
            s_slotIndex.Clear();
            s_anyRecorderStarted = false;
        }

        // ------------------------------------------------------------------ JSON helpers
        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder(s.Length + 8);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append(' ');
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        static string B(bool v) { return v ? "true" : "false"; }

        static string Num(double v, int digits)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "null";
            return v.ToString("F" + digits.ToString(CI), CI);
        }

        static string NamesArray(List<string> names)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(J(names[i]));
            }
            return sb.Append(']').ToString();
        }

        static string NotesArray(List<string> notes)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < notes.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(J(notes[i]));
            }
            return sb.Append(']').ToString();
        }

        static bool IsExcludedName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < kNameOnlyExclusions.Length; i++)
                if (name.IndexOf(kNameOnlyExclusions[i], StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        static bool IsPriorityName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < kPriorityMarkers.Length; i++)
                if (string.Equals(name, kPriorityMarkers[i], StringComparison.Ordinal))
                    return true;
            // also catch any future renderer marker in the same namespace
            return name.StartsWith("GaussianSplat.", StringComparison.Ordinal);
        }

        // ------------------------------------------------------------------ the probe
        // Run() returns JSON:
        //   {ok, available, api_used, stat_name, gpu_time_ms, samples, regime, notes[],
        //    credibility, gpu_time_confidence,
        //    priority_markers:[{name,found,bound,unit,samplegpu,count,last_ns,accepted}],
        //    candidates:{priority,samplegpu,name_only,total,scanned,enumeration_ms},
        //    candidates_found_names[], candidates_tried[], name_only_readouts[],
        //    recorders:{persistent_live,started_this_call,need_another_call},
        //    stats_total, frame_timing{...}, warmup{...}, env{...}, cpu_inclusive_render_ms}
        static string Run(bool allowWarmup)
        {
            var notes = new List<string>();
            var candidatesTried = new List<string>();
            var nameOnlyReadouts = new List<string>();
            void Note(string s) { if (notes.Count < kMaxNotes) notes.Add(s); }

            string apiUsed = "none";
            string statName = null;
            double? gpuMs = null;
            int samples = 0;
            bool available = false;
            string credibility = "not established";
            string confidence = "none";

            // ---- environment (all guarded: a probe must never throw) ----------
            bool compiling = false, updating = false, playing = false;
            string unityVersion = "", gfxApi = "", gfxName = "";
            bool supportsGpuRecorder = false;
            try { compiling = EditorApplication.isCompiling; } catch { }
            try { updating = EditorApplication.isUpdating; } catch { }
            try { playing = Application.isPlaying; } catch { }
            try { unityVersion = Application.unityVersion; } catch { }
            try { gfxApi = SystemInfo.graphicsDeviceType.ToString(); } catch { }
            try { gfxName = SystemInfo.graphicsDeviceName; } catch { }
            try { supportsGpuRecorder = SystemInfo.supportsGpuRecorder; } catch { }
            string regime = (playing ? "editor-playmode" : "editor-editmode") + (allowWarmup ? "+warmup" : "");

            // ---- FrameTimingManager (whole-frame GPU timestamps) ---------------
            bool ftFeatureEnabled = false, ftPlayerSetting = false, ftSettingReadable = false;
            ulong gpuFreq = 0, cpuFreq = 0;
            double vsyncs = 0;
            int ftSamples = 0;
            double ftGpuMsSum = 0.0;
            double ftCpuMsSum = 0.0;
            string ftError = null;

            try { ftFeatureEnabled = FrameTimingManager.IsFeatureEnabled(); } catch (Exception e) { ftError = e.GetType().Name + ": " + e.Message; }
            try { ftPlayerSetting = PlayerSettings.enableFrameTimingStats; ftSettingReadable = true; } catch (Exception e) { if (ftError == null) ftError = e.GetType().Name + ": " + e.Message; }
            try { gpuFreq = FrameTimingManager.GetGpuTimerFrequency(); } catch { }
            try { cpuFreq = FrameTimingManager.GetCpuTimerFrequency(); } catch { }
            try { vsyncs = FrameTimingManager.GetVSyncsPerSecond(); } catch { }

            // Optional warm-up (ProbeWithWarmup only): render a scene camera a few times.
            int warmupRendered = 0;
            double cpuInclusiveRenderMs = -1.0;
            if (allowWarmup && !compiling && !updating)
            {
                try
                {
                    Camera[] cams = Camera.allCameras;
                    if (cams != null && cams.Length > 0)
                    {
                        Camera cam = null;
                        foreach (var c in cams)
                            if (c != null && c.isActiveAndEnabled && c.cameraType == CameraType.Game) { cam = c; break; }
                        if (cam == null)
                            foreach (var c in cams)
                                if (c != null && c.isActiveAndEnabled) { cam = c; break; }

                        if (cam != null)
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            for (int i = 0; i < kWarmupFrames; i++)
                            {
                                try { cam.Render(); warmupRendered++; }
                                catch (Exception e) { Note("camera render failed: " + e.GetType().Name + ": " + e.Message); break; }
                            }
                            sw.Stop();
                            if (warmupRendered > 0)
                                cpuInclusiveRenderMs = sw.Elapsed.TotalMilliseconds / warmupRendered;
                            Note("warm-up rendered " + warmupRendered.ToString(CI) + " frame(s) with camera '" + cam.name +
                                 "'; cpu_inclusive_render_ms is a CPU wall-clock upper bound (submission + GPU wait + readback), NOT GPU time.");
                        }
                        else Note("warm-up skipped: no enabled camera in the loaded scene(s).");
                    }
                    else Note("warm-up skipped: Camera.allCameras is empty (no camera in the loaded scene).");
                }
                catch (Exception e) { Note("warm-up failed: " + e.GetType().Name + ": " + e.Message); }
            }
            else if (allowWarmup)
            {
                Note("warm-up skipped: Editor is compiling or updating assets.");
            }

            try
            {
                FrameTimingManager.CaptureFrameTimings();
                var timings = new FrameTiming[8];
                uint got = FrameTimingManager.GetLatestTimings((uint)timings.Length, timings);
                int n = (int)Math.Min(got, (uint)timings.Length);
                for (int i = 0; i < n; i++)
                {
                    double g = 0.0, c = 0.0;
                    try { g = timings[i].gpuFrameTime; } catch { }
                    try { c = timings[i].cpuFrameTime; } catch { }
                    if (!double.IsNaN(g) && !double.IsInfinity(g) && g > 0.0) { ftGpuMsSum += g; ftSamples++; }
                    if (!double.IsNaN(c) && !double.IsInfinity(c) && c > 0.0) ftCpuMsSum += c;
                }
                if (n == 0)
                    Note("FrameTimingManager.GetLatestTimings returned 0 samples (normal in edit mode: frame timing needs a running player loop).");
                else if (ftSamples == 0)
                    Note("FrameTimingManager returned " + n.ToString(CI) + " timing record(s) but every gpuFrameTime was 0/NaN " +
                         "(GPU timestamps unavailable or frame timing collection is off).");
                else
                    Note("FrameTimingManager produced " + ftSamples.ToString(CI) + " GPU-timed sample(s) (whole-frame scope).");
            }
            catch (Exception e) { Note("FrameTimingManager probe failed: " + e.GetType().Name + ": " + e.Message); }

            if (!ftPlayerSetting)
                Note("PlayerSettings.enableFrameTimingStats == false; GPU frame timing is disabled for this project. " +
                     "The probe deliberately does NOT enable it (that would dirty ProjectSettings.asset).");
            if (gpuFreq == 0) Note("FrameTimingManager.GetGpuTimerFrequency() == 0 (no GPU timestamp counter exposed).");
            else Note("GPU timer frequency = " + gpuFreq.ToString(CI) + " Hz; CPU timer frequency = " + cpuFreq.ToString(CI) +
                      " Hz; vsyncs/s = " + Num(vsyncs, 3) + ".");
            if (!supportsGpuRecorder) Note("SystemInfo.supportsGpuRecorder == false.");

            // ---- Enumerate ALL profiler stats and classify ---------------------
            var enumSw = System.Diagnostics.Stopwatch.StartNew();
            int statsTotal = 0;
            string enumError = null;
            var handles = new List<ProfilerRecorderHandle>(kExpectedStats);
            try { ProfilerRecorderHandle.GetAvailable(handles); statsTotal = handles.Count; }
            catch (Exception e) { enumError = e.GetType().Name + ": " + e.Message; }

            if (enumError != null) Note("ProfilerRecorderHandle.GetAvailable() failed: " + enumError);
            else if (statsTotal == 0)
                Note("ProfilerRecorderHandle.GetAvailable() returned 0 stats (profiler data collection may be off in this Editor session).");
            var priorityCands = new List<Cand>();
            var sampleGpuCands = new List<Cand>();
            var nameOnlyCands = new List<Cand>();
            var foundPriorityNames = new List<string>();
            int scanned = 0;
            int excludedNameOnly = 0;
            for (int i = 0; i < handles.Count; i++)
            {
                scanned++;
                try
                {
                    var desc = ProfilerRecorderHandle.GetDescription(handles[i]);
                    string name = null;
                    string unit = "?";
                    bool flagged = false;
                    try { name = desc.Name; } catch { }
                    try { unit = desc.UnitType.ToString(); } catch { }
                    try { flagged = ((int)desc.Flags & (int)MarkerFlags.SampleGPU) != 0; } catch { }
                    if (string.IsNullOrEmpty(name)) continue;
                    var c = new Cand { handle = handles[i], name = name, unit = unit, sampleGpu = flagged };
                    if (IsPriorityName(name))
                    {
                        c.priority = true;
                        if (!foundPriorityNames.Contains(name)) foundPriorityNames.Add(name);
                        priorityCands.Add(c);
                    }
                    else if (flagged)
                    {
                        sampleGpuCands.Add(c);
                    }
                    else if (name.IndexOf("gpu", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (IsExcludedName(name)) { excludedNameOnly++; continue; }
                        c.nameOnly = true;
                        nameOnlyCands.Add(c);
                    }
                }
                catch { }
            }
            enumSw.Stop();
            Note("scanned " + scanned.ToString(CI) + " registered stats (enumeration + classification) in " + enumSw.Elapsed.TotalMilliseconds.ToString("F1", CI) +
                 " ms; priority=" + priorityCands.Count.ToString(CI) + ", SampleGPU-flagged=" + sampleGpuCands.Count.ToString(CI) +
                 ", name-only(gpu substring)=" + nameOnlyCands.Count.ToString(CI) +
                 (excludedNameOnly > 0 ? " (" + excludedNameOnly.ToString(CI) + " known-CPU name matches skipped)" : "") + ".");

            // Which of the expected renderer markers exist at all?
            var priorityFound = new List<string>();
            for (int i = 0; i < kPriorityMarkers.Length; i++)
            {
                bool found = false;
                for (int k = 0; k < priorityCands.Count; k++)
                {
                    var cc = priorityCands[k];
                    if (string.Equals(cc.name, kPriorityMarkers[i], StringComparison.Ordinal)) { found = true; break; }
                }
                priorityFound.Add(kPriorityMarkers[i] + (found ? "=FOUND" : "=MISSING"));
                if (!found)
                    Note("priority marker '" + kPriorityMarkers[i] + "' is not registered in this session " +
                         "(the renderer class may not have been loaded yet; load the VisualQA/synthetic scene first).");
            }

            // ---- Bind persistent recorders to priority + SampleGPU stats -------
            bool startedThisCall = false;
            int persistentLive = 0;
            void BindPersistent(List<Cand> cands, bool asPriority, List<string> tried)
            {
                for (int i = 0; i < cands.Count && s_slots.Count < kMaxPersistentSlots; i++)
                {
                    var c = cands[i];
                    if (s_slotIndex.ContainsKey(c.name)) continue;
                    try
                    {
                        var rec = new ProfilerRecorder(c.handle, 1, ProfilerRecorderOptions.SumAllSamplesInFrame);
                        rec.Start();
                        var slot = new Slot
                        {
                            recorder = rec,
                            stat = c.name,
                            unit = c.unit,
                            sampleGpu = c.sampleGpu,
                            priority = asPriority || c.priority,
                        };
                        s_slotIndex[c.name] = s_slots.Count;
                        s_slots.Add(slot);
                        s_anyRecorderStarted = true;
                        startedThisCall = true;
                        if (tried.Count < kMaxNamesReported) tried.Add(c.name);
                    }
                    catch (Exception e)
                    {
                        if (tried.Count < kMaxNamesReported)
                            tried.Add(c.name + " [bind-failed:" + e.GetType().Name + "]");
                    }
                }
            }
            BindPersistent(priorityCands, true, candidatesTried);
            BindPersistent(sampleGpuCands, false, candidatesTried);

            // Read every persistent slot that has been running (samples accumulate between calls).
            var priorityRows = new List<string>();
            string bestStat = null;
            double bestMs = -1.0;
            int bestSamples = 0;
            bool bestPriority = false;
            double bestRawNs = 0.0;
            for (int i = 0; i < s_slots.Count; i++)
            {
                var slot = s_slots[i];
                bool valid = false;
                int count = 0;
                long lastValue = 0;
                try { valid = slot.recorder.Valid; } catch { }
                try { count = slot.recorder.Count; } catch { }
                try { lastValue = slot.recorder.LastValue; } catch { }
                if (valid) persistentLive++;

                bool isNs = string.Equals(slot.unit, ProfilerMarkerDataUnit.TimeNanoseconds.ToString(), StringComparison.Ordinal);
                bool accepted = slot.sampleGpu && isNs && valid && count > 0 && lastValue > 0;
                if (slot.priority)
                {
                    priorityRows.Add("{\"name\":" + J(slot.stat) +
                                     ",\"bound\":true" +
                                     ",\"unit\":" + J(slot.unit) +
                                     ",\"samplegpu\":" + B(slot.sampleGpu) +
                                     ",\"valid\":" + B(valid) +
                                     ",\"count\":" + count.ToString(CI) +
                                     ",\"last_ns\":" + lastValue.ToString(CI) +
                                     ",\"accepted\":" + B(accepted) + "}");
                }
                if (accepted)
                {
                    double ms = lastValue * kNsToMs;
                    bool better = slot.priority && !bestPriority;
                    better |= (slot.priority == bestPriority) && (ms > bestMs);
                    if (bestMs < 0.0 || better)
                    {
                        bestStat = slot.stat;
                        bestMs = ms;
                        bestSamples = count;
                        bestPriority = slot.priority;
                        bestRawNs = lastValue;
                    }
                }
            }
            if (startedThisCall)
                Note("persistent recorders were started during this call; a ProfilerRecorder needs >= 1 rendered frame before Count>0, " +
                     "so call Probe() again after a frame to read per-marker samples (Probe() itself never renders).");
            if (persistentLive == 0 && s_slots.Count > 0)
                Note("all persistent recorders reported Valid=false in this call.");

            // ---- Transient read of the name-only matches (reporting only) ------
            int transientTried = 0;
            for (int i = 0; i < nameOnlyCands.Count && transientTried < kMaxCandidates; i++)
            {
                var c = nameOnlyCands[i];
                transientTried++;
                if (candidatesTried.Count < kMaxNamesReported) candidatesTried.Add(c.name + " [name-only]");
                try
                {
                    var rec = new ProfilerRecorder(c.handle, 1, ProfilerRecorderOptions.SumAllSamplesInFrame);
                    rec.Start();
                    bool valid = rec.Valid;
                    int count = 0;
                    long last = 0;
                    try { count = rec.Count; } catch { }
                    try { last = rec.LastValue; } catch { }
                    rec.Stop();
                    rec.Dispose();
                    if (nameOnlyReadouts.Count < kMaxNamesReported)
                        nameOnlyReadouts.Add(c.name + " | unit=" + c.unit + " | valid=" + B(valid) +
                                             " | count=" + count.ToString(CI) + " | last=" + last.ToString(CI));
                }
                catch (Exception e)
                {
                    if (nameOnlyReadouts.Count < kMaxNamesReported)
                        nameOnlyReadouts.Add(c.name + " | bind-failed: " + e.GetType().Name);
                }
            }

            var candidateNames = new List<string>();
            for (int i = 0; i < priorityCands.Count && candidateNames.Count < kMaxNamesReported; i++)
            {
                var c = priorityCands[i];
                candidateNames.Add(c.name + " [priority]");
            }
            for (int i = 0; i < sampleGpuCands.Count && candidateNames.Count < kMaxNamesReported; i++)
            {
                var c = sampleGpuCands[i];
                candidateNames.Add(c.name + " [SampleGPU]");
            }
            for (int i = 0; i < nameOnlyCands.Count && candidateNames.Count < kMaxNamesReported; i++)
            {
                var c = nameOnlyCands[i];
                candidateNames.Add(c.name + " [name]");
            }

            // ---- Decide -------------------------------------------------------
            double frameTimingGpuMs = ftSamples > 0 ? ftGpuMsSum / ftSamples : -1.0;
            if (ftSamples > 0 && frameTimingGpuMs > 0.0)
            {
                available = true;
                apiUsed = "FrameTimingManager.GetLatestTimings";
                statName = "gpuFrameTime";
                gpuMs = frameTimingGpuMs;
                samples = ftSamples;
                confidence = "high";
                credibility = "Whole-frame GPU timestamped time from FrameTimingManager, averaged over " + samples.ToString(CI) +
                              " record(s). Scope = the whole rendered frame (all cameras/objects in that frame), NOT the 3DGS pass; " +
                              "attribute it to the splat path only by differencing runs with the splat renderer enabled vs disabled.";
                Note("Accepted FrameTimingManager.gpuFrameTime as independent GPU time (WHOLE-FRAME scope).");
            }
            else if (bestStat != null && bestMs > 0.0)
            {
                available = true;
                apiUsed = "ProfilerRecorder";
                statName = bestStat;
                gpuMs = bestMs;
                samples = bestSamples;
                confidence = "medium";
                credibility = "ProfilerRecorder on a GPU-sampled marker (MarkerFlags.SampleGPU) with TimeNanoseconds samples: " +
                              bestStat + ", last=" + bestRawNs.ToString(CI) + " ns over " + bestSamples.ToString(CI) +
                              " sample(s). This is per-marker GPU time ONLY if GPU profiling was active while the samples were " +
                              "collected; the flag alone does not prove collection. Cross-check against FrameTimingManager.";
                Note("Accepted ProfilerRecorder stat '" + bestStat + "' as per-marker GPU time (confidence: medium).");
            }
            else
            {
                available = false;
                apiUsed = "none";
                statName = null;
                gpuMs = null;
                samples = 0;
                confidence = "none";
                credibility = "none: no GPU timestamp source produced a non-zero sample in this session. Every performance " +
                              "number in this project therefore remains a CPU-inclusive synchronous upper bound.";
                Note("NO credible independent GPU time is obtainable in this session. Report GPU time as UNAVAILABLE; " +
                     "do not substitute CPU wall-clock or ReadPixels-inclusive timings for it.");
                if (s_slots.Count > 0 && !startedThisCall && persistentLive == 0)
                    Note("persistent recorders exist but are invalid in this call.");
                if (allowWarmup && warmupRendered == 0)
                    Note("No frame warm-up could be performed, so recorder/frame-timing samples were not attempted with real frames.");
            }

            bool needAnotherCall = s_slots.Count > 0 && !available && samples == 0;

            // ---- Assemble JSON ------------------------------------------------
            var sb = new StringBuilder(16384);
            sb.Append('{');
            sb.Append("\"ok\":true");
            sb.Append(",\"available\":").Append(B(available));
            sb.Append(",\"api_used\":").Append(J(apiUsed));
            sb.Append(",\"stat_name\":").Append(J(statName));
            sb.Append(",\"gpu_time_ms\":").Append(gpuMs.HasValue ? Num(gpuMs.Value, 6) : "null");
            sb.Append(",\"samples\":").Append(samples.ToString(CI));
            sb.Append(",\"regime\":").Append(J(regime));
            sb.Append(",\"credibility\":").Append(J(credibility));
            sb.Append(",\"gpu_time_confidence\":").Append(J(confidence));
            sb.Append(",\"notes\":").Append(NotesArray(notes));
            sb.Append(",\"priority_markers\":[").Append(string.Join(",", priorityRows)).Append(']');
            sb.Append(",\"priority_markers_seen\":").Append(NamesArray(priorityFound));
            sb.Append(",\"candidates\":{");
            sb.Append("\"priority\":").Append(priorityCands.Count.ToString(CI));
            sb.Append(",\"samplegpu_flagged\":").Append(sampleGpuCands.Count.ToString(CI));
            sb.Append(",\"name_only\":").Append(nameOnlyCands.Count.ToString(CI));
            sb.Append(",\"name_only_excluded\":").Append(excludedNameOnly.ToString(CI));
            sb.Append(",\"reported\":").Append(candidateNames.Count.ToString(CI));
            sb.Append(",\"scanned\":").Append(scanned.ToString(CI));
            sb.Append(",\"enumeration_ms\":").Append(Num(enumSw.Elapsed.TotalMilliseconds, 2));
            sb.Append('}');
            sb.Append(",\"candidates_found\":").Append(candidateNames.Count.ToString(CI));
            sb.Append(",\"candidates_found_names\":").Append(NamesArray(candidateNames));
            sb.Append(",\"candidates_tried\":").Append(NamesArray(candidatesTried));
            sb.Append(",\"name_only_readouts\":").Append(NamesArray(nameOnlyReadouts));
            sb.Append(",\"recorders\":{");
            sb.Append("\"persistent_live\":").Append(persistentLive.ToString(CI));
            sb.Append(",\"persistent_total\":").Append(s_slots.Count.ToString(CI));
            sb.Append(",\"started_this_call\":").Append(B(startedThisCall));
            sb.Append(",\"any_started_ever\":").Append(B(s_anyRecorderStarted));
            sb.Append(",\"need_another_call\":").Append(B(needAnotherCall));
            sb.Append('}');
            sb.Append(",\"stats_total\":").Append(statsTotal.ToString(CI));
            sb.Append(",\"frame_timing\":{");
            sb.Append("\"feature_enabled\":").Append(B(ftFeatureEnabled));
            sb.Append(",\"player_setting_enableFrameTimingStats\":").Append(B(ftPlayerSetting));
            sb.Append(",\"setting_readable\":").Append(B(ftSettingReadable));
            sb.Append(",\"gpu_timer_frequency_hz\":").Append(gpuFreq.ToString(CI));
            sb.Append(",\"cpu_timer_frequency_hz\":").Append(cpuFreq.ToString(CI));
            sb.Append(",\"vsyncs_per_second\":").Append(Num(vsyncs, 3));
            sb.Append(",\"samples\":").Append(ftSamples.ToString(CI));
            sb.Append(",\"mean_gpu_frame_ms\":").Append(ftSamples > 0 ? Num(frameTimingGpuMs, 6) : "null");
            sb.Append(",\"mean_cpu_frame_ms\":").Append(ftSamples > 0 ? Num(ftCpuMsSum / ftSamples, 6) : "null");
            sb.Append(",\"scope\":\"whole-frame\"");
            sb.Append(",\"error\":").Append(J(ftError));
            sb.Append('}');
            sb.Append(",\"warmup\":{");
            sb.Append("\"requested\":").Append(B(allowWarmup));
            sb.Append(",\"frames_rendered\":").Append(warmupRendered.ToString(CI));
            sb.Append(",\"cpu_inclusive_render_ms\":").Append(cpuInclusiveRenderMs >= 0.0 ? Num(cpuInclusiveRenderMs, 3) : "null");
            sb.Append(",\"note\":\"cpu_inclusive_render_ms is CPU wall-clock around Camera.Render(); it is NOT GPU time\"");
            sb.Append('}');
            sb.Append(",\"env\":{");
            sb.Append("\"unity\":").Append(J(unityVersion));
            sb.Append(",\"graphics_api\":").Append(J(gfxApi));
            sb.Append(",\"gpu\":").Append(J(gfxName));
            sb.Append(",\"supports_gpu_recorder\":").Append(B(supportsGpuRecorder));
            sb.Append(",\"is_compiling\":").Append(B(compiling));
            sb.Append(",\"is_updating\":").Append(B(updating));
            sb.Append(",\"is_playing\":").Append(B(playing));
            sb.Append('}');
            sb.Append('}');
            return sb.ToString();
        }
    }
}

#endif // UNITY_EDITOR

