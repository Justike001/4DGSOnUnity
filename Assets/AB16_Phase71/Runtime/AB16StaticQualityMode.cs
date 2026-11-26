// ============================================================================
// AB16 — static 3DGS quality mode for the Windows Desktop Demo.
//
// USER DECISION (2026-11-23, after subjective visual acceptance):
//   F2 becomes the default static-3DGS quality configuration for the Windows Desktop Demo,
//   F0 is kept as a switchable fallback. This supersedes the earlier "F2 must not be a
//   production default" constraint, which existed only pending the user's own visual verdict.
//
// WHAT IT DOES
//   Writes the three experimental compute-shader uniforms that the AB16 Phase 6.5 fork added to
//   `SplatUtilities.compute` (static path only):
//       F2 (default): _AB16AAEnabled=1, _AB16LowpassVariance=0.3, _AB16AACompensation=1
//       F0 (fallback):_AB16AAEnabled=0, _AB16LowpassVariance=0.3, _AB16AACompensation=0
//   F2 was measured in AB16 Phase 7.1 to be closer to a valid high-sampling reference on all
//   three QA views (PSNR +3.3/+7.1/+6.5 dB, SSIM +0.022/+0.009/+0.019) with local rather than
//   global changes; F0 over-covers sub-pixel splats by x3.45 at native 1x.
//   See AB16_Phase71_Work/reports/STATIC_FIDELITY_REVIEW.md.
//
// WHY A COMPONENT AND NOT A FORK CHANGE
//   The ITHACA package is NOT modified: no new serialized fields, no shader edits, no default
//   change inside the renderer. The uniforms are driven from project code, so:
//     * the dynamic 4DGS path (Splat4DUtilities.compute) is untouched and cannot be affected;
//     * F0 fallback is a per-instance inspector switch, not a package revert;
//     * removing/disabling this component returns the renderer to the shipped ITHACA behaviour
//       (F0) exactly, because the uniforms default to 0.
//
// ROBUSTNESS
//   The uniforms live on the shared ComputeShader asset, are NOT serialized anywhere, and are
//   reset by a domain reload. Anything that forgets to re-assert them would silently render F0.
//   So `reassertBeforeRender` re-applies them immediately before every render (3 uniform writes,
//   no measurable cost). Do not disable it unless another system deliberately owns the uniforms.
//
// SCOPE / CAVEATS (from the Phase 7.1 audit)
//   * Applies to the STATIC 3DGS renderer only. 4DGS is a different compute shader.
//   * The 0.3 px^2 lowpass is expressed in RENDER-TARGET pixels. Keep URP `renderScale = 1`
//     (both project URP assets are 1). F2's opacity compensation is renderScale-invariant; F0 is
//     not (renderScale 0.5 would multiply its lowpass variance by 4 in output pixels).
//   * Not a quality change to the asset: no splat data, scale, opacity or SH is modified.
// ============================================================================

using UnityEngine;
using UnityEngine.Rendering;

using GaussianSplatting4D.Runtime;

namespace AB16
{
    [AddComponentMenu("AB16/Static 3DGS Quality Mode")]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(GaussianSplatRenderer))]
    [ExecuteAlways]   // so the EDITOR SCENE VIEW (and any edit-mode camera) also renders the chosen mode
    public sealed class AB16StaticQualityMode : MonoBehaviour
    {
        /// <summary>Static 3DGS screen-space filtering mode.</summary>
        public enum QualityMode
        {
            /// <summary>Shipped ITHACA legacy path (0.3 px^2 lowpass, no opacity compensation).</summary>
            F0_Legacy = 0,

            /// <summary>Phase 7.1 F2: same lowpass plus Mip-Splatting-style opacity compensation.</summary>
            F2_Compensated = 2,
        }

        [Tooltip("Static 3DGS quality mode. F2 (compensated) is the user-accepted Windows Demo default; " +
                 "F0 (legacy) is the switchable fallback and reproduces the shipped ITHACA look.")]
        [SerializeField] private QualityMode m_Mode = QualityMode.F2_Compensated;

        [Tooltip("Re-assert the compute uniforms before every camera render. Recommended: the uniforms are " +
                 "not serialized and a domain reload resets them, which would silently fall back to F0. " +
                 "This is also what makes the EDITOR SCENE VIEW show the same mode as the Game view.")]
        [SerializeField] private bool m_ReassertBeforeRender = true;

        [Tooltip("Log the applied mode once on enable (editor console only).")]
        [SerializeField] private bool m_LogOnEnable = true;

        [Tooltip("Draw a small on-screen label with the active mode (useful while validating the demo).")]
        [SerializeField] private bool m_ShowModeLabel = false;

        // validated Phase 7.1 production constants — do not change without re-running the capture set
        const float kLowpassPx2 = 0.3f;
        static readonly int kIdAAEnabled = Shader.PropertyToID("_AB16AAEnabled");
        static readonly int kIdLowpass = Shader.PropertyToID("_AB16LowpassVariance");
        static readonly int kIdCompensation = Shader.PropertyToID("_AB16AACompensation");

        GaussianSplatRenderer m_Renderer;
        bool m_Hooked;

        /// <summary>Current mode. Assigning it applies immediately.</summary>
        public QualityMode Mode
        {
            get { return m_Mode; }
            set { m_Mode = value; Apply(); }
        }

        /// <summary>Human-readable description of the current mode (for demo UI / debug overlays).</summary>
        public string CurrentModeLabel
        {
            get
            {
                return m_Mode == QualityMode.F2_Compensated
                    ? "F2 (compensated, default)"
                    : "F0 (legacy fallback)";
            }
        }

        void Awake()
        {
            Resolve();
            Apply();
        }

        void OnEnable()
        {
            Resolve();
            Apply();
            TryHook();
            if (m_LogOnEnable)
            {
                Debug.Log("[AB16] Static 3DGS quality mode = " + CurrentModeLabel +
                          (m_Renderer != null && m_Renderer.m_Asset != null
                              ? " on " + m_Renderer.m_Asset.name + " (" + m_Renderer.splatCount + " splats)"
                              : " (renderer not ready yet)"));
            }
            WarnIfConflictingModes();
        }

        void OnDisable()
        {
            Unhook();
        }

        /// <summary>
        /// Edit-mode + play-mode safety net. With [ExecuteAlways] this runs every editor frame, so the
        /// Scene view and the Game view render the same mode even if the per-camera event subscription
        /// was lost (observed once during a script reload). Also self-heals the hook registration.
        /// </summary>
        void Update()
        {
            if (!m_ReassertBeforeRender) return;
            Apply();
            if (!m_Hooked) TryHook();
        }

        void TryHook()
        {
            if (!m_ReassertBeforeRender || m_Hooked) return;
            // Per-CAMERA hooks: fire in BOTH edit and play mode, for the Game view camera AND for the
            // editor Scene view camera. Application.onBeforeRender only fires in the player loop, so it
            // is not sufficient for an editor-time look check.
            try
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
                Camera.onPreCull += OnPreCullCamera;
                m_Hooked = true;
            }
            catch (System.Exception e)
            {
                m_Hooked = false;
                if (m_LogOnEnable) Debug.LogWarning("[AB16] could not hook per-camera render callbacks: " + e.Message);
            }
        }

        void Unhook()
        {
            if (!m_Hooked) return;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            Camera.onPreCull -= OnPreCullCamera;
            m_Hooked = false;
        }

        void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            Apply();
        }

        void OnPreCullCamera(Camera camera)
        {
            Apply();
        }

        void OnGUI()
        {
            if (!m_ShowModeLabel) return;
            GUI.Label(new Rect(12f, 12f, 520f, 28f),
                      "Static 3DGS: " + CurrentModeLabel,
                      new GUIStyle(GUI.skin.label) { fontSize = 18 });
        }

        void WarnIfConflictingModes()
        {
            if (m_WarnedConflict) return;
            var all = FindObjectsByType<AB16StaticQualityMode>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != this && all[i].m_Mode != m_Mode)
                {
                    m_WarnedConflict = true;
                    Debug.LogWarning("[AB16] Two AB16StaticQualityMode instances disagree (" + name + " = " + m_Mode +
                                     ", " + all[i].name + " = " + all[i].m_Mode + "). The AA uniforms live on a " +
                                     "SHARED ComputeShader asset, so the last camera rendered wins. Use one mode " +
                                     "per project/scene.");
                    return;
                }
            }
        }

        bool m_WarnedConflict;

        void Resolve()
        {
            if (m_Renderer == null) m_Renderer = GetComponent<GaussianSplatRenderer>();
        }

        /// <summary>Write the three uniforms for the current mode. Safe to call at any time.</summary>
        [ContextMenu("Re-apply static quality mode")]
        public void Apply()
        {
            Resolve();
            if (m_Renderer == null) return;
            var cs = m_Renderer.m_CSSplatUtilities;
            if (cs == null) return;   // renderer not initialised yet; OnBeforeRender will retry

            bool f2 = m_Mode == QualityMode.F2_Compensated;
            cs.SetInt(kIdAAEnabled, f2 ? 1 : 0);
            cs.SetFloat(kIdLowpass, kLowpassPx2);
            cs.SetInt(kIdCompensation, f2 ? 1 : 0);
        }

        /// <summary>Switch mode at runtime (F0 fallback / F2 default).</summary>
        public void SetMode(QualityMode mode)
        {
            Mode = mode;
        }

        /// <summary>Tick the fallback on/off (convenience for demo scripts).</summary>
        public void ToggleMode()
        {
            Mode = m_Mode == QualityMode.F2_Compensated
                ? QualityMode.F0_Legacy
                : QualityMode.F2_Compensated;
        }

        /// <summary>True when the renderer's compute shader is available and the uniforms can be written.</summary>
        public bool IsReady
        {
            get
            {
                Resolve();
                return m_Renderer != null && m_Renderer.m_CSSplatUtilities != null;
            }
        }
    }
}
