// SplatFX - Sonde de performance pour le laboratoire temporel (Phase 4.1)
//
// Mesure deux choses, separement :
//   1. LE TEMPS DE FRAME reel : FrameTimingManager (GPU / CPU / main thread / render thread),
//      moyenne sur une fenetre glissante. Disponible en Play Mode (et en build de
//      developpement) ; renvoie 0 en edition, ce que la sonde signale explicitement
//      au lieu d'afficher une valeur trompeuse.
//   2. LA MEMOIRE GRAPHIQUE allouee : Profiler.GetAllocatedMemoryForGraphicsDriver()
//      plus une comptabilite analytique exacte des buffers du renderer
//      (Gaussian4DSplatRenderer.GetGpuMemory), qui distingue donnees d'asset
//      partagees et buffers de travail prives.
//
// Aucune valeur n'est inventee : si une source n'est pas disponible, le champ
// reste a -1 et l'affichage le dit.

using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Temporal Perf Probe")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatTemporalPerfProbe : MonoBehaviour
    {
        [Header("Fenetre de mesure")]
        [Tooltip("Nombre de frames agregees pour les moyennes.")]
        [Min(10)] public int windowFrames = 120;

        [Header("Acteurs a comptabiliser")]
        public SplatTemporalActor[] actors = Array.Empty<SplatTemporalActor>();
        [Tooltip("Si renseigne, les tranches d'echo actives sont comptees comme instances.")]
        public SplatTemporalEcho echo;

        // ---- resultats (lecture seule) ----
        public float GpuFrameMs { get; private set; } = -1f;
        public float CpuFrameMs { get; private set; } = -1f;
        public float MainThreadMs { get; private set; } = -1f;
        public float RenderThreadMs { get; private set; } = -1f;
        public float PresentWaitMs { get; private set; } = -1f;
        public float WallClockMs { get; private set; } = -1f;
        public int Samples { get; private set; }
        public int ActiveActorCount { get; private set; }
        public int VisibleSplatCount { get; private set; }

        /// <summary>Memoire graphique allouee par le driver (Mo), -1 si indisponible.</summary>
        public float GraphicsMemoryMB { get; private set; } = -1f;

        /// <summary>Comptabilite analytique : donnees d'asset (Mo).</summary>
        public float AssetBytesMB { get; private set; }
        /// <summary>Comptabilite analytique : buffers de travail prives (Mo).</summary>
        public float WorkBytesMB { get; private set; }
        /// <summary>Comptabilite analytique : buffers temporels (Mo).</summary>
        public float TemporalBytesMB { get; private set; }
        /// <summary>Vrai si les donnees d'asset comptees sont effectivement partagees.</summary>
        public bool AssetBuffersShared { get; private set; }

        readonly FrameTiming[] _timings = new FrameTiming[1];
        double _gpu, _cpu, _main, _render, _present, _wall;
        int _n;
        float _lastRealtime;

        void OnEnable() => _lastRealtime = Time.realtimeSinceStartup;

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            float wall = Mathf.Clamp(now - _lastRealtime, 0f, 0.5f);
            _lastRealtime = now;
            Accumulate(wall);
        }

        void Accumulate(float wallSeconds)
        {
            if (!Application.isPlaying) return;

            FrameTimingManager.CaptureFrameTimings();
            uint got = FrameTimingManager.GetLatestTimings(1, _timings);
            if (got > 0)
            {
                var t = _timings[0];
                _gpu += t.gpuFrameTime;
                _cpu += t.cpuFrameTime;
                _main += t.cpuMainThreadFrameTime;
                _render += t.cpuRenderThreadFrameTime;
                _present += t.cpuMainThreadPresentWaitTime;
            }
            _wall += wallSeconds * 1000.0;

            ++_n;
            if (_n < windowFrames) return;
            PublishNow();
        }

        /// <summary>Vide l'accumulateur : la mesure suivante ne melange pas la configuration precedente.</summary>
        public void ResetWindow()
        {
            _gpu = _cpu = _main = _render = _present = _wall = 0;
            _n = 0;
            Samples = 0;
        }

        /// <summary>Calcule les moyennes de la fenetre courante et remet l'accumulateur a zero.</summary>
        public void PublishNow()
        {
            if (_n <= 0) return;
            GpuFrameMs = _gpu > 0 ? (float)(_gpu / _n) : -1f;
            CpuFrameMs = _cpu > 0 ? (float)(_cpu / _n) : -1f;
            MainThreadMs = _main > 0 ? (float)(_main / _n) : -1f;
            RenderThreadMs = _render > 0 ? (float)(_render / _n) : -1f;
            PresentWaitMs = _present > 0 ? (float)(_present / _n) : -1f;
            WallClockMs = (float)(_wall / _n);
            Samples = _n;
            ResetWindow();
            RefreshMemory();
        }

        /// <summary>Relit la memoire (analytique + driver) sans attendre la fin de fenetre.</summary>
        public void RefreshMemory()
        {
            long asset = 0, work = 0, temporal = 0;
            int count = 0, splats = 0;
            bool shared = false;

            void Acc(SplatTemporalActor a)
            {
                var r = a != null ? a.TargetRenderer : null;
                if (r == null || !r.isActiveAndEnabled) return;
                r.GetGpuMemory(out long ab, out long wb, out long tb);
                asset += ab; work += wb; temporal += tb;
                shared |= r.SharesAssetGpuBuffers;
                splats += r.splatCount;
                ++count;
            }

            for (int i = 0; i < actors.Length; ++i) Acc(actors[i]);
            if (echo != null && echo.echoEnabled)
                for (int i = 0; i < echo.ActiveSliceCount; ++i) Acc(echo.SliceAt(i));
            AssetBytesMB = asset / (1024f * 1024f);
            WorkBytesMB = work / (1024f * 1024f);
            TemporalBytesMB = temporal / (1024f * 1024f);
            AssetBuffersShared = shared;
            ActiveActorCount = count;
            VisibleSplatCount = splats;

            long driver = -1;
            try { driver = Profiler.GetAllocatedMemoryForGraphicsDriver(); } catch { driver = -1; }
            GraphicsMemoryMB = driver > 0 ? driver / (1024f * 1024f) : -1f;
        }

        /// <summary>Ligne de resultat prete a etre consignee.</summary>
        public string Describe(string label)
        {
            RefreshMemory();
            string f(float v, string fmt = "0.000") => v < 0f ? "n/a" : v.ToString(fmt, CultureInfo.InvariantCulture);
            return $"{label} | actors={ActiveActorCount} splats={VisibleSplatCount} " +
                   $"| gpu={f(GpuFrameMs)} ms cpu={f(CpuFrameMs)} ms main={f(MainThreadMs)} ms " +
                   $"render={f(RenderThreadMs)} ms wall={f(WallClockMs)} ms " +
                   $"| asset={f(AssetBytesMB, "0.0")} MB work={f(WorkBytesMB, "0.0")} MB " +
                   $"temporal={f(TemporalBytesMB, "0.0")} MB driver={f(GraphicsMemoryMB, "0.0")} MB " +
                   $"shared={AssetBuffersShared}";
        }

        /// <summary>Ligne CSV des mesures courantes (invariant culture).</summary>
        public string ToCsvRow(string label)
        {
            RefreshMemory();
            string f(float v) => v < 0f ? "n/a" : v.ToString("0.000", CultureInfo.InvariantCulture);
            return string.Join(",",
                label, ActiveActorCount, VisibleSplatCount,
                f(GpuFrameMs), f(CpuFrameMs), f(MainThreadMs), f(RenderThreadMs), f(WallClockMs),
                f(AssetBytesMB), f(WorkBytesMB), f(TemporalBytesMB), f(GraphicsMemoryMB),
                AssetBuffersShared ? "1" : "0");
        }

        /// <summary>Ajoute une ligne a un CSV (entete ecrite si le fichier n'existe pas).</summary>
        public static void AppendCsv(string path, string row)
        {
            var sb = new StringBuilder();
            if (!System.IO.File.Exists(path))
                sb.AppendLine("label,actors,visibleSplats,gpuMs,cpuMs,mainThreadMs,renderThreadMs,wallMs,assetMB,workMB,temporalMB,driverMB,shared");
            sb.AppendLine(row);
            System.IO.File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
