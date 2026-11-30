// ITHACA Phase 4.2 — runtime debug panel: FPS / CPU / GPU / XR state readouts.
// Works both on the desktop mirror and inside the HMD (world-space canvas parented to the rig).

using System.Text;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.XR;
using UnityEngine.UI;

namespace SplatFX
{
    public class IthacaRuntimeHUD : MonoBehaviour
    {
        [Header("Targets")]
        public Text legacyText;
        public GameObject panelRoot;
        public MonoBehaviour[] reportTargets;

        [Header("Sampling")]
        public float refreshInterval = 0.25f;
        public int frameWindow = 60;

        ProfilerRecorder _gpuRecorder;
        ProfilerRecorder _mainThreadRecorder;
        float _next;
        readonly StringBuilder _sb = new StringBuilder(512);
        readonly float[] _frameMs = new float[240];
        int _frameCursor;
        int _frameCount;
        string _extra = "";

        void OnEnable()
        {
            _gpuRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "GpuFrameTime", 32);
            _mainThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 32);
        }

        void OnDisable()
        {
            if (_gpuRecorder.Valid) _gpuRecorder.Dispose();
            if (_mainThreadRecorder.Valid) _mainThreadRecorder.Dispose();
        }

        void Update()
        {
            _frameMs[_frameCursor] = Time.unscaledDeltaTime * 1000f;
            _frameCursor = (_frameCursor + 1) % _frameMs.Length;
            if (_frameCount < _frameMs.Length) _frameCount++;

            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + refreshInterval;

            float sum = 0f;
            for (int i = 0; i < _frameCount; i++) sum += _frameMs[i];
            float avg = _frameCount > 0 ? sum / _frameCount : 0f;

            bool gpuValid = _gpuRecorder.Valid && _gpuRecorder.LastValue > 0;
            double gpuMs = gpuValid ? _gpuRecorder.LastValue / 1_000_000.0 : -1;
            bool mainValid = _mainThreadRecorder.Valid && _mainThreadRecorder.LastValue > 0;
            double mainMs = mainValid ? _mainThreadRecorder.LastValue / 1_000_000.0 : -1;

            bool xrDevice = XRSettings.isDeviceActive;
            string stereo = XRSettings.stereoRenderingMode.ToString();
            string eye = xrDevice ? $"{XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}" : "-";

            _sb.Clear();
            _sb.AppendLine("ITHACA 4.2 — PCVR Lab");
            _sb.AppendLine($"FPS {1f / Mathf.Max(avg / 1000f, 1e-5f):F0}   frame {avg:F1} ms");
            _sb.AppendLine($"CPU main {mainMs:F2} ms   GPU {gpuMs:F2} ms");
            _sb.AppendLine($"XR {(xrDevice ? "ACTIVE" : "inactive")}  {stereo}  eye {eye}");
            _sb.AppendLine($"cam {Screen.width}x{Screen.height}  pos {transform.position:F1}");
            if (!string.IsNullOrEmpty(_extra)) _sb.Append(_extra);
            SetText(_sb.ToString());
        }

        public void SetExtra(string text) => _extra = text;

        void SetText(string s)
        {
            if (legacyText != null) legacyText.text = s;
        }

        public void ToggleVisible()
        {
            if (panelRoot != null) panelRoot.SetActive(!panelRoot.activeSelf);
        }
    }
}
