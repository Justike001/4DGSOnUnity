// AB16 Phase 6.1 — play-mode probe.
// Records steady-state frame times (initial loading excluded via warm-up) and verifies the
// endpoint playback clock, then writes JSON for the report. Attach to any object in the scene.
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace AB16Phase6
{
    public class AB16PerfProbe : MonoBehaviour
    {
        [Header("Measurement")]
        public int warmupFrames = 90;
        public int measureFrames = 600;
        public string outPath = "AB16_Phase6_Work/logs/perf_playmode.json";

        [Header("Playback verification (optional)")]
        public AB16EndpointPlayer endpointPlayer;

        readonly List<double> m_FrameMs = new();
        int m_Warm;
        bool m_Written;
        double m_PlayStartTime;
        float m_PlayStartT;
        float m_MinT = 1f, m_MaxT = 0f;
        int m_WrapCount;

        void Start()
        {
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            if (endpointPlayer == null) endpointPlayer = GetComponent<AB16EndpointPlayer>();
            if (endpointPlayer != null)
            {
                endpointPlayer.Play();
                m_PlayStartTime = Time.unscaledTimeAsDouble;
                m_PlayStartT = endpointPlayer.currentTime;
            }
        }

        void Update()
        {
            if (m_Written) return;
            if (m_Warm < warmupFrames) { m_Warm++; return; }

            if (endpointPlayer != null)
            {
                float t = endpointPlayer.currentTime;
                if (t < m_MinT) m_MinT = t;
                if (t > m_MaxT) m_MaxT = t;
                if (m_FrameMs.Count > 0 && t < 0.5f && m_LastT > 0.5f) m_WrapCount++;
                m_LastT = t;
            }

            m_FrameMs.Add(Time.unscaledDeltaTime * 1000.0);
            if (m_FrameMs.Count < measureFrames) return;

            m_Written = true;
            Write();
        }

        float m_LastT;

        void Write()
        {
            m_FrameMs.Sort();
            double p50 = Pct(0.50), p95 = Pct(0.95), p99 = Pct(0.99);
            double sum = 0; foreach (var v in m_FrameMs) sum += v;
            double avg = sum / m_FrameMs.Count;
            double elapsed = Time.unscaledTimeAsDouble - m_PlayStartTime;

            var sb = new StringBuilder();
            var ci = CultureInfo.InvariantCulture;
            sb.Append("{");
            sb.Append($"\"source\":\"playmode\",\"unity\":\"{Application.unityVersion}\",");
            sb.Append($"\"gpu\":\"{SystemInfo.graphicsDeviceName}\",\"api\":\"{SystemInfo.graphicsDeviceType}\",");
            sb.Append($"\"screen\":\"{Screen.width}x{Screen.height}\",\"vsync\":{QualitySettings.vSyncCount},");
            sb.Append($"\"warmupFrames\":{warmupFrames},\"measureFrames\":{m_FrameMs.Count},");
            sb.Append($"\"cpuFrameMsP50\":{p50.ToString("F3", ci)},\"cpuFrameMsP95\":{p95.ToString("F3", ci)},\"cpuFrameMsP99\":{p99.ToString("F3", ci)},");
            sb.Append($"\"cpuFrameMsAvg\":{avg.ToString("F3", ci)},\"cpuFpsFromP50\":{(1000.0 / p50).ToString("F2", ci)},");
            sb.Append($"\"cpuFrameMsMin\":{m_FrameMs[0].ToString("F3", ci)},\"cpuFrameMsMax\":{m_FrameMs[m_FrameMs.Count - 1].ToString("F3", ci)},");
            if (endpointPlayer != null)
            {
                sb.Append($"\"playbackWallSec\":{elapsed.ToString("F6", ci)},");
                sb.Append($"\"playbackStartT\":{m_PlayStartT.ToString("F6", ci)},\"playbackEndT\":{endpointPlayer.currentTime.ToString("F6", ci)},");
                sb.Append($"\"playbackTRange\":[{m_MinT.ToString("F6", ci)},{m_MaxT.ToString("F6", ci)}],");
                sb.Append($"\"playbackWraps\":{m_WrapCount},");
                sb.Append($"\"endpointRatePerSec\":{endpointPlayer.EndpointRate.ToString("F6", ci)},");
                sb.Append($"\"clipDurationSec\":{(1.0 / endpointPlayer.EndpointRate).ToString("F6", ci)},");
                sb.Append($"\"attemptedT\":{endpointPlayer.TimeForElapsed(elapsed).ToString("F6", ci)},");
            }
            sb.Append($"\"finalComposite\":\"{GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer.lastPassInfo.Replace("\"", "'")}\"");
            sb.Append("}");

            var full = System.IO.Path.GetFullPath(outPath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full));
            File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
            Debug.Log("[AB16-PERF] " + sb);
        }

        double Pct(double q)
        {
            if (m_FrameMs.Count == 0) return 0;
            int i = Mathf.Clamp((int)System.Math.Round(q * (m_FrameMs.Count - 1)), 0, m_FrameMs.Count - 1);
            return m_FrameMs[i];
        }
    }
}
