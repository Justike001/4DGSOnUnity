// AB16 Phase 6 — Endpoint-convention playback driver for ITHACA's Gaussian4DPlayer.
//
// WHY THIS EXISTS
// ITHACA's Gaussian4DPlayer.Update() advances time as:
//     m_CurrentTime += Time.deltaTime * (duration / (numFrames / fps));      // Gaussian4DPlayer.cs:188
// With duration forced to 1 (FreeTimeGS) that is a rate of fps/numFrames per second, i.e. the whole
// normalised [0,1] span is played over numFrames frame intervals. The AB16 asset's time convention is
// ENDPOINT (header comment "time_convention endpoint"): frame f sits at t = f/(n_frames-1), so the clip
// contains n_frames-1 intervals. With n_frames = 121 the built-in player is therefore 120/121 = 0.99174
// of the correct rate (0.826 % slow, ~1 frame of lag by the end of the clip).
// Its default fps is also 30 while this asset was captured at 673125/11186 = 60.1757 fps (metadata
// "fps"), which would play it 2.02x too slow.
//
// WHAT THIS DOES
// The player component is left paused (playOnStart = false, Play() never called). This component owns
// the clock and pushes `player.previewTime` each frame, using the endpoint mapping:
//     t = fps * elapsed / (n_frames - 1)          (wrapped or clamped, plus a start offset)
// followed by player.RefreshEditorDisplay() so the renderer receives the new time in edit mode as well.
// No file inside the ITHACA package is modified; the one-line upstream fix is documented in
// AB16_Phase6_Work/patches/ITHACA_player_endpoint.patch for whoever maintains the fork.
using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace AB16Phase6
{
    [ExecuteInEditMode]
    [RequireComponent(typeof(Gaussian4DPlayer))]
    public class AB16EndpointPlayer : MonoBehaviour
    {
        [Header("Target")]
        public Gaussian4DPlayer player;

        [Header("Timing")]
        [Tooltip("Capture frame rate of the source clip: 673125/11186 = 60.1757 fps for converted_world_endpoint.")]
        public float captureFps = 673125f / 11186f;
        [Tooltip("Number of frames in the clip (PLY header n_frames). Endpoint convention => n-1 intervals.")]
        public int frameCount = 121;
        [Tooltip("Start of the played range in normalised endpoint time.")]
        [Range(0f, 1f)] public float startTime = 0f;
        [Tooltip("End of the played range in normalised endpoint time (1 = last frame).")]
        [Range(0f, 1f)] public float endTime = 1f;

        [Header("Playback")]
        public bool playOnStart = true;
        public bool loop = true;
        [Tooltip("Current normalised endpoint time. Written by playback, editable for fixed-time inspection.")]
        [Range(0f, 1f)] public float currentTime = 0f;
        [Tooltip("Playback rate multiplier (1 = real time).")]
        public float rate = 1f;

        bool m_Playing;
        double m_Clock;      // seconds since Play()

        public bool IsPlaying => m_Playing;

        /// <summary>Correct endpoint mapping: t = fps * elapsed / (frameCount - 1) + start, wrapped into the range.</summary>
        public float TimeForElapsed(double elapsedSeconds)
        {
            int intervals = Mathf.Max(frameCount - 1, 1);           // endpoint convention
            double span = (endTime - startTime) > 0f ? (endTime - startTime) : 1.0;
            double t = startTime + elapsedSeconds * captureFps * rate / intervals;
            if (loop) t = startTime + Mod(t - startTime, span);
            else t = Mathf.Min((float)t, endTime);
            return Mathf.Clamp01((float)t);
        }

        /// <summary>Rate the built-in ITHACA player would use, for the report/diagnostics.</summary>
        public float BuiltInPlayerRate(float fps) => 1f / (Mathf.Max(frameCount, 1) / Mathf.Max(fps, 1e-6f));

        /// <summary>Rate this component uses (normalised time per second).</summary>
        public float EndpointRate => captureFps * rate / Mathf.Max(frameCount - 1, 1);

        static double Mod(double a, double m) => a - m * System.Math.Floor(a / m);

        /// <summary>Frame count as recorded on the Gaussian asset (PLY n_frames), falling back to the player field.</summary>
        public int FramesFromAsset()
        {
            var r = player != null ? player.GetComponent<Gaussian4DSplatRenderer>() : null;
            if (r != null && r.m_Asset != null && r.m_Asset.temporalFrames > 1) return r.m_Asset.temporalFrames;
            if (player != null && player.numFrames > 1) return player.numFrames;
            return frameCount;
        }

        void Reset()
        {
            player = GetComponent<Gaussian4DPlayer>();
            frameCount = FramesFromAsset();
        }

        void Awake() => Bind();

        void OnEnable()
        {
            Bind();
            if (Application.isPlaying && playOnStart) Play();
            else { m_Playing = false; Apply(currentTime); }
        }

        void OnValidate()
        {
            Bind();
            if (frameCount < 2) frameCount = 2;
            Apply(currentTime);
        }

        void Bind()
        {
            if (player == null) player = GetComponent<Gaussian4DPlayer>();
            if (player == null) return;
            // Never let the package component run its own clock: it would fight this one.
            player.playOnStart = false;
            int frames = FramesFromAsset();
            if (frames > 1) frameCount = frames;
        }

        public void Play()
        {
            m_Playing = true;
            m_Clock = 0.0;
            currentTime = startTime;
        }

        public void Pause() => m_Playing = false;

        public void Stop()
        {
            m_Playing = false;
            m_Clock = 0.0;
            currentTime = startTime;
            Apply(currentTime);
        }

        /// <summary>Set a fixed normalised endpoint time and push it to the renderer immediately.</summary>
        public void SetTime(float t)
        {
            m_Playing = false;
            currentTime = Mathf.Clamp01(t);
            Apply(currentTime);
        }

        void Update()
        {
            if (!Application.isPlaying) { Apply(currentTime); return; }
            if (!m_Playing) { Apply(currentTime); return; }
            m_Clock += Time.deltaTime;
            currentTime = TimeForElapsed(m_Clock);
            Apply(currentTime);
        }

        void Apply(float t)
        {
            if (player == null) return;
            player.previewTime = t;
            player.RefreshEditorDisplay();
        }
    }
}
