// SplatFX Phase 4.3 — minimal world-space control strip for the Memory Card lab.
// Binds Replay / Reset buttons to the sequence and shows its live state.

using UnityEngine;
using UnityEngine.UI;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Stage Controls")]
    public class SplatFXStageControls : MonoBehaviour
    {
        public SplatFXMemoryCardSequence sequence;
        public Text statusText;
        public Button replayButton;
        public Button resetButton;

        bool _bound;

        void OnEnable() => Bind();
        void Start() => Bind();

        void Bind()
        {
            if (_bound) return;
            if (replayButton != null) replayButton.onClick.AddListener(OnReplay);
            if (resetButton != null) resetButton.onClick.AddListener(OnReset);
            _bound = true;
        }

        void OnDisable()
        {
            if (!_bound) return;
            if (replayButton != null) replayButton.onClick.RemoveListener(OnReplay);
            if (resetButton != null) resetButton.onClick.RemoveListener(OnReset);
            _bound = false;
        }

        void OnReplay()
        {
            if (sequence != null) sequence.Replay();
        }

        void OnReset()
        {
            if (sequence != null) sequence.ResetToIdle();
        }

        void Update()
        {
            if (sequence == null || statusText == null) return;
            statusText.text = sequence.StatusText;
        }
    }
}
