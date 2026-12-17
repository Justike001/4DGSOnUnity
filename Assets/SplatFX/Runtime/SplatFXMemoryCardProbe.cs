// SplatFX Phase 4.3 — Play Mode probe for the Memory Card interaction.
// Not placed in the scene: call SplatFXMemoryCardProbe.Begin(outputDir) from the
// Editor/CLI during Play Mode. It drives a real click through the uGUI raycast path,
// captures the Game view at fixed elapsed times, verifies reset/replay and writes
// a JSON report plus PNGs for human review.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Memory Card Probe")]
    public class SplatFXMemoryCardProbe : MonoBehaviour
    {
        [Serializable]
        public class StepRecord
        {
            public string label;
            public float realtime;
            public float elapsed;
            public string phase;
            public float progress;
            public bool cardActive;
            public float cardDissolve;
            public bool videoPlaying;
            public int activeParticles;
            public bool transitionActive;
            public float transitionTime;
            public int snapshotAlive;
            public int cardSpawnCount;
            public bool cardSpawnOk;
            public float actorOpacity;
            public bool actorPlaying;
            public float actorTime;
            public float particleOpacity;
        }

        [Serializable]
        public class Report
        {
            public string startedUtc;
            public string finishedUtc;
            public string gpu;
            public int screenWidth;
            public int screenHeight;
            public int nearFarCount;
            public int nearFarUiCount;
            public bool raycastHitCard;
            public string raycastTarget;
            public string raycastModule;
            public float sequenceTotalDuration;
            public int sequenceParticleCount;
            public StepRecord[] steps;
            public string finalPhase;
            public bool lastSpawnOk;
            public int lastSpawnCount;
            public int lastSampleCount;
            public string lastResult;
            public bool resetOk;
            public bool legacyEmitOk;
            public bool replayStarted;
            public bool replaySpawned;
            public string[] captures;
            public bool[] checks;
            public string[] checkNames;
            public bool pass;
        }

        string _outDir;
        readonly List<StepRecord> _steps = new List<StepRecord>();
        readonly List<string> _captures = new List<string>();
        SplatFXMemoryCardSequence _seq;
        SplatFXVideoCard _card;
        SplatFXParticleBridge _bridge;
        Report _report;

        public static void Begin(string outputDir)
        {
            var go = new GameObject("P43_CardProbe");
            DontDestroyOnLoad(go);
            var probe = go.AddComponent<SplatFXMemoryCardProbe>();
            probe._outDir = outputDir;
        }

        static string RepoPath(string relative)
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.Combine(root, relative).Replace('\\', '/');
        }

        IEnumerator Start()
        {
            _outDir = string.IsNullOrEmpty(_outDir) ? RepoPath("AB16_Phase43_Work/captures") : _outDir;
            Directory.CreateDirectory(_outDir);
            _report = new Report
            {
                startedUtc = DateTime.UtcNow.ToString("o"),
                gpu = SystemInfo.graphicsDeviceType.ToString(),
                screenWidth = Screen.width,
                screenHeight = Screen.height,
            };
            _seq = FindFirstObjectByType<SplatFXMemoryCardSequence>();
            _card = FindFirstObjectByType<SplatFXVideoCard>();
            _bridge = FindFirstObjectByType<SplatFXParticleBridge>();
            if (_seq == null || _card == null || _bridge == null)
            {
                Debug.LogError("[P43][Probe] missing sequence/card/bridge");
                _report.pass = false;
                WriteReport();
                yield break;
            }
            _seq.enableKeyboard = false;

            yield return new WaitForSecondsRealtime(1.2f);
            yield return CaptureAndRecord("01_idle");

            var nfs = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            _report.nearFarCount = nfs.Length;
            int uiCount = 0;
            foreach (var n in nfs) if (n.enableUIInteraction) uiCount++;
            _report.nearFarUiCount = uiCount;

            // ---- raycast + click through the real uGUI path (as XRUIInputModule does) ----
            var ray = ProbeUiRaycast(_card, out var hit);
            _report.raycastHitCard = ray;
            _report.raycastTarget = hit.gameObject != null ? hit.gameObject.name : "none";
            _report.raycastModule = hit.module != null ? hit.module.GetType().Name : "none";
            Debug.Log($"[P43][Probe] UI raycast hit={ray} target={_report.raycastTarget} module={_report.raycastModule}");
            if (ray)
            {
                var ped = new PointerEventData(EventSystem.current) { position = Camera.main.WorldToScreenPoint(_card.transform.position) };
                ExecuteEvents.ExecuteHierarchy(hit.gameObject, ped, ExecuteEvents.pointerClickHandler);
            }
            else
            {
                _card.SimulateClick();
            }
            yield return null;
            Debug.Log($"[P43][Probe] after click phase={_seq.phase} elapsed={_seq.elapsed:F3} samples={_seq.lastSampleCount}");

            // ---- captures on the transition timeline ----
            float[] times = { 0.15f, 0.32f, 0.48f, 0.70f, 0.95f, 1.20f, 1.40f, 1.62f, 1.85f };
            for (int i = 0; i < times.Length; i++)
            {
                while (_seq.elapsed < times[i] && _seq.phase != SplatFXMemoryCardSequence.Phase.Revealed)
                    yield return null;
                yield return CaptureAndRecord($"{i + 2:00}_{_seq.phase}_{_seq.elapsed:F2}s");
            }
            // Wait for completion.
            float guard = 0f;
            while (_seq.phase != SplatFXMemoryCardSequence.Phase.Revealed && guard < 6f)
            {
                guard += Time.unscaledDeltaTime;
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.35f);
            yield return CaptureAndRecord("11_revealed_settled");

            _report.sequenceTotalDuration = _seq.TotalDuration;
            _report.sequenceParticleCount = _seq.particleCount;
            _report.finalPhase = _seq.phase.ToString();
            _report.lastSpawnOk = _seq.lastSpawnOk;
            _report.lastSpawnCount = _seq.lastSpawnCount;
            _report.lastSampleCount = _seq.lastSampleCount;
            _report.lastResult = _seq.lastResult;

            // ---- reset ----
            yield return new WaitForSecondsRealtime(0.4f);
            _seq.ResetToIdle();
            yield return new WaitForSecondsRealtime(0.25f);
            yield return CaptureAndRecord("12_after_reset");
            _report.resetOk = _seq.phase == SplatFXMemoryCardSequence.Phase.Idle &&
                              _card.gameObject.activeSelf && !_seq.actor.playing &&
                              _seq.actor.opacityScale <= 0.001f && _bridge.ActiveParticleCount == 0 &&
                              _card.interactable;

            // ---- legacy Emit() path regression (existing Phase 3 snapshot particle bridge) ----
            _bridge.simMode = SplatFXParticleBridge.SimMode.Liberate;
            _bridge.Clear();
            _bridge.Emit();
            float gLegacy = 0f;
            while (gLegacy < 0.8f && _bridge.ActiveParticleCount <= 0)
            {
                gLegacy += Time.unscaledDeltaTime;
                yield return null;
            }
            _report.legacyEmitOk = _bridge.ActiveParticleCount > 0;
            _seq.ResetToIdle();
            yield return new WaitForSecondsRealtime(0.25f);

            // ---- replay (visible REPLAY button click via UnityEvent) ----
            var controls = FindFirstObjectByType<SplatFXStageControls>();
            if (controls != null && controls.replayButton != null)
            {
                var rsp = Camera.main.WorldToScreenPoint(controls.replayButton.transform.position);
                var rped = new PointerEventData(EventSystem.current) { position = rsp };
                var rhits = new List<RaycastResult>();
                EventSystem.current.RaycastAll(rped, rhits);
                if (rhits.Count > 0) ExecuteEvents.ExecuteHierarchy(rhits[0].gameObject, rped, ExecuteEvents.pointerClickHandler);
                else controls.replayButton.onClick.Invoke();
            }
            else _seq.Replay();
            yield return null;
            _report.replayStarted = _seq.phase != SplatFXMemoryCardSequence.Phase.Idle && _seq.phase != SplatFXMemoryCardSequence.Phase.Failed;
            float g2 = 0f;
            while (g2 < 0.9f && !_bridge.LastCardSpawnSucceeded)
            {
                g2 += Time.unscaledDeltaTime;
                yield return null;
            }
            _report.replaySpawned = _bridge.LastCardSpawnSucceeded && _bridge.LastCardSpawnCount > 0;
            while (_seq.phase != SplatFXMemoryCardSequence.Phase.Revealed && guard < 9f)
            {
                guard += Time.unscaledDeltaTime;
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.2f);
            yield return CaptureAndRecord("13_after_replay_revealed");

            // ---- checks ----
            var names = new List<string>();
            var vals = new List<bool>();
            void Check(string name, bool ok) { names.Add(name); vals.Add(ok); }
            Check("raycast_hit_card", _report.raycastHitCard);
            Check("near_far_interactors_present", _report.nearFarCount >= 2 && _report.nearFarUiCount >= 2);
            Check("particles_spawned", _report.lastSpawnOk && _report.lastSpawnCount > 0);
            Check("particle_count_full", _report.lastSpawnCount == _report.sequenceParticleCount);
            Check("final_phase_revealed", _report.finalPhase == "Revealed");
            Check("actor_visible_and_playing", _seq.actor.opacityScale > 0.99f && _seq.actor.playing);
            Check("card_hidden_after_transition", !_card.gameObject.activeSelf);
            Check("particles_cleared_at_end", _bridge.ActiveParticleCount == 0);
            Check("reset_ok", _report.resetOk);
            Check("legacy_emit_path_ok", _report.legacyEmitOk);
            Check("replay_started", _report.replayStarted);
            Check("replay_spawned_particles", _report.replaySpawned);
            _report.checkNames = names.ToArray();
            _report.checks = vals.ToArray();
            bool pass = true;
            foreach (bool v in vals) pass &= v;
            _report.pass = pass;
            _report.finishedUtc = DateTime.UtcNow.ToString("o");
            _report.captures = _captures.ToArray();
            _report.steps = _steps.ToArray();
            WriteReport();
            Debug.Log($"[P43][Probe] DONE pass={pass} checks={names.Count} captures={_captures.Count} report={Path.Combine(_outDir, "report.json")}");
        }

        bool ProbeUiRaycast(SplatFXVideoCard card, out RaycastResult best)
        {
            best = default;
            var cam = Camera.main;
            if (cam == null || EventSystem.current == null) return false;
            var sp = cam.WorldToScreenPoint(card.transform.position);
            var ped = new PointerEventData(EventSystem.current) { position = sp };
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(ped, hits);
            if (hits.Count == 0) return false;
            best = hits[0];
            return best.gameObject == card.gameObject || best.gameObject.transform.IsChildOf(card.transform);
        }

        IEnumerator CaptureAndRecord(string label)
        {
            yield return new WaitForEndOfFrame();
            string file = Path.Combine(_outDir, label + ".png");
            try
            {
                var tex = ScreenCapture.CaptureScreenshotAsTexture();
                if (tex != null)
                {
                    File.WriteAllBytes(file, tex.EncodeToPNG());
                    Destroy(tex);
                    _captures.Add(file.Replace('\\', '/'));
                }
                else
                {
                    Debug.LogWarning("[P43][Probe] ScreenCapture.CaptureScreenshotAsTexture returned null for " + label);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[P43][Probe] capture failed: " + e.Message);
            }

            var s = new StepRecord
            {
                label = label,
                realtime = Time.realtimeSinceStartup,
                elapsed = _seq.elapsed,
                phase = _seq.phase.ToString(),
                progress = _seq.phaseProgress,
                cardActive = _card.gameObject.activeSelf,
                cardDissolve = _card.dissolve,
                videoPlaying = _card.videoPlaying,
                activeParticles = _bridge.ActiveParticleCount,
                transitionActive = _bridge.TransitionActive,
                transitionTime = _bridge.transitionTime,
                snapshotAlive = _bridge.LastSnapshotAlive,
                cardSpawnCount = _bridge.LastCardSpawnCount,
                cardSpawnOk = _bridge.LastCardSpawnSucceeded,
                actorOpacity = _seq.actor != null ? _seq.actor.opacityScale : -1f,
                actorPlaying = _seq.actor != null && _seq.actor.playing,
                actorTime = _seq.actor != null ? _seq.actor.time : -1f,
                particleOpacity = _bridge.particleOpacity,
            };
            _steps.Add(s);
            Debug.Log($"[P43][Probe] {label}: phase={s.phase} t={s.elapsed:F2} card={s.cardActive}/{s.cardDissolve:F2} " +
                      $"particles={s.activeParticles} transT={s.transitionTime:F2} actorOp={s.actorOpacity:F2} playing={s.actorPlaying}");
        }

        void WriteReport()
        {
            try
            {
                string json = JsonUtility.ToJson(_report, true);
                File.WriteAllText(Path.Combine(_outDir, "report.json"), json, Encoding.UTF8);
            }
            catch (Exception e)
            {
                Debug.LogError("[P43][Probe] WriteReport failed: " + e.Message);
            }
        }
    }
}
