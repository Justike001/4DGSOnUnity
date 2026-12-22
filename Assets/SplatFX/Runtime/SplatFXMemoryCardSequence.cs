// SplatFX Phase 4.3 — Memory Card -> 4DGS interaction state machine.
//
// IDLE             card with looping source video is visible, 4DGS actor hidden (opacity 0)
//   click -> optional Preview in hand -> pinch / throw, or direct trigger in the lab
// CARD_DISSOLVING  card dissolves into pixels; 4DGS snapshot is captured at captureTime and
//                  card-coloured particles are spawned on the card surface
// CONVERGING       particles follow curved trajectories to the 4DGS gaussian positions
// REVEALING        card is gone; 4DGS actor fades in at captureTime while particles fade out
// REVEALED         particle system cleared, actor visible (optionally playing / looping)
//
// RESET returns to IDLE; REPLAY resets and triggers again.
// The state machine is deliberately independent of GUI code: any future "elegant" visual
// layer can replace the card visuals, timings and particle trajectories without touching
// the transition contract (VideoCard.Clicked -> Trigger -> bridge.BeginCardTransition).

using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Memory Card Sequence")]
    [DisallowMultipleComponent]
    public class SplatFXMemoryCardSequence : MonoBehaviour
    {
        public enum Phase
        {
            Idle = 0,
            CardDissolving = 1,
            Converging = 2,
            Revealing = 3,
            Revealed = 4,
            Failed = 5,
            Preview = 6,
        }

        [Header("Références")]
        public SplatFXVideoCard card;
        public SplatFXParticleBridge particles;
        public SplatTemporalActor actor;
        public Gaussian4DSplatRenderer targetRenderer;
        public SplatTemporalEcho[] disableEchoes;

        [Header("Timing (secondes, horloge non mise à l'échelle)")]
        [Range(0f, 1f)] public float captureTime = 0.5f;
        [Min(0.05f)] public float cardDissolveDuration = 0.5f;
        [Tooltip("Instant où l'acteur 4DGS commence à apparaître (doit être > durée de dissolution).")]
        [Min(0.05f)] public float revealStartTime = 1.35f;
        [Min(0.05f)] public float revealDuration = 0.7f;

        [Header("Particules")]
        [Range(256, 100000)] public int particleCount = 20000;

        [Header("Acteur après révélation")]
        public bool playAfterReveal = true;
        public bool loopAfterReveal = true;

        [Header("Clavier (debug desktop)")]
        public bool enableKeyboard = true;
        [Tooltip("false : la carte historique reste masquée et la transition part d'une autre source (galerie spatiale).")]
        public bool useCardSource = true;

        [Header("Événements")]
        public UnityEvent onStarted;
        public UnityEvent onRevealed;
        public UnityEvent onReset;

        [Header("State (read-only)")]
        public Phase phase = Phase.Idle;
        [Tooltip("Temps écoulé depuis le trigger (s).")]
        public float elapsed;
        [Range(0f, 1f)] public float phaseProgress;
        public int lastSampleCount;
        public int lastSpawnCount;
        public bool lastSpawnOk;
        public string lastResult = "";

        bool _subscribed;
        bool _started;
        bool _externalStart;
        float _warnedSpawnTime = -1f;

        public Phase CurrentPhase => phase;
        public bool IsTransitioning => phase == Phase.CardDissolving || phase == Phase.Converging || phase == Phase.Revealing;
        public float EffectiveRevealStart => Mathf.Max(revealStartTime, cardDissolveDuration + 0.05f);
        public float TotalDuration => EffectiveRevealStart + revealDuration;

        public string StatusText
        {
            get
            {
                switch (phase)
                {
                    case Phase.Idle: return "READY  ·  point + trigger the memory card";
                    case Phase.CardDissolving: return $"CARD DISSOLVING  {Mathf.RoundToInt(phaseProgress * 100f)}%";
                    case Phase.Converging: return "PARTICLES CONVERGING";
                    case Phase.Revealing: return $"4DGS MATERIALIZING  {Mathf.RoundToInt(phaseProgress * 100f)}%";
                    case Phase.Revealed: return "4DGS LIVE  ·  memory restored";
                    case Phase.Failed: return "TRANSITION FAILED  ·  reset / replay";
                    default: return "";
                }
            }
        }

        void OnEnable()
        {
            Subscribe();
        }

        void Start()
        {
            _started = true;
            Subscribe();
            ApplyIdleState(restartVideo: false);
            lastResult = "idle";
        }

        void OnDisable()
        {
            Unsubscribe();
        }

        void Subscribe()
        {
            if (_subscribed || card == null || !useCardSource) return;
            card.Clicked += OnCardClicked;
            _subscribed = true;
        }

        void Unsubscribe()
        {
            if (!_subscribed || card == null) return;
            card.Clicked -= OnCardClicked;
            _subscribed = false;
        }

        void OnCardClicked()
        {
            if (!_started || !useCardSource) return;
            if (phase != Phase.Idle) return;
            if (!card.waitForTap) { Trigger(); return; }
            phase = Phase.Preview;
            card.SetInteractable(false);
            card.PlayInHand();
        }

        // ------------------------------------------------------------------ public API

        /// <summary>Démarre la transition (ou la relance si une transition est déjà en cours).</summary>
        public void Trigger()
        {
            if (!_started)
            {
                _started = true;
                Subscribe();
            }
            if (phase != Phase.Idle && phase != Phase.Preview) ApplyIdleState(restartVideo: true, notify: false);
            _externalStart = false;
            BeginSequence();

            if (card == null || particles == null)
            {
                phase = Phase.Failed;
                lastResult = "missing card or particles reference";
                Debug.LogError("[P43] Trigger impossible : " + lastResult);
                return;
            }

            particles.particleCount = Mathf.Clamp(particleCount, 256, 100000);
            particles.particleOpacity = 1f;
            particles.particlesPaused = false;
            particles.simMode = SplatFXParticleBridge.SimMode.CardConverge;

            bool started;
            if (card.waitForTap)
            {
                card.FreezeFrame();
                particles.flightDelay = cardDissolveDuration;
                started = particles.BeginVideoTransition(card);
                lastSampleCount = started ? particles.particleCount : 0;
            }
            else
            {
                var samples = card.BuildParticleSamples(particles.particleCount);
                lastSampleCount = samples?.Length ?? 0;
                started = lastSampleCount > 0 && particles.BeginCardTransition(samples,
                    card.transform.position, -card.transform.forward, particles.particleCount);
            }
            lastSpawnOk = started;
            card.SetInteractable(false);
            card.SetDissolve(0f);

            if (!started)
            {
                phase = Phase.Failed;
                lastResult = "BeginCardTransition refused samples";
                Debug.LogError("[P43] " + lastResult + $" (samples={lastSampleCount})");
            }
            else
            {
                Debug.Log($"[P43] Trigger: card samples={lastSampleCount}, captureTime={captureTime:F3}, " +
                          $"revealStart={EffectiveRevealStart:F2}s, total={TotalDuration:F2}s");
            }
            onStarted?.Invoke();
        }

        // Galerie spatiale : la surface vidéo elle-même se dissout puis alimente
        // le même flux de particules GPU que la carte historique.
        public void TriggerFromVideo(Texture frame, Vector4 crop, Matrix4x4 faceToWorld,
            Vector3 center, Vector3 normal)
        {
            if (!_started) _started = true;
            if (phase != Phase.Idle && phase != Phase.Preview)
                ApplyIdleState(restartVideo: false, notify: false);
            _externalStart = true;
            BeginSequence();

            if (particles == null || frame == null)
            {
                phase = Phase.Failed;
                lastResult = "missing frame or particles reference";
                Debug.LogError("[P43] TriggerFromVideo impossible : " + lastResult);
                return;
            }
            particles.particleCount = Mathf.Clamp(particleCount, 256, 100000);
            particles.particleOpacity = 1f;
            particles.particlesPaused = false;
            particles.simMode = SplatFXParticleBridge.SimMode.CardConverge;
            particles.flightDelay = cardDissolveDuration;
            bool started = particles.BeginVideoTransition(frame, crop, faceToWorld, center, normal);
            lastSampleCount = started ? particles.particleCount : 0;
            lastSpawnOk = started;
            if (!started)
            {
                phase = Phase.Failed;
                lastResult = "BeginVideoTransition refused frame";
                Debug.LogError("[P43] " + lastResult);
            }
            else
            {
                Debug.Log($"[P43] TriggerFromVideo: samples={lastSampleCount}, captureTime={captureTime:F3}, " +
                          $"revealStart={EffectiveRevealStart:F2}s, total={TotalDuration:F2}s");
            }
            onStarted?.Invoke();
        }

        void BeginSequence()
        {
            elapsed = 0f;
            phase = Phase.CardDissolving;
            phaseProgress = 0f;
            lastSampleCount = 0;
            lastSpawnCount = 0;
            lastSpawnOk = false;
            _warnedSpawnTime = -1f;
            lastResult = "";

            // Freeze the 4DGS actor at the capture time and hide it (opacity 0 keeps the
            // renderer alive so the snapshot hook still runs, without the temporal error
            // caused by disabling the renderer).
            if (targetRenderer != null) targetRenderer.enabled = true;
            if (actor != null)
            {
                actor.Pause();
                actor.SetTime(captureTime);
                actor.opacityScale = 0f;
                actor.Push();
            }
            if (disableEchoes != null)
                foreach (var e in disableEchoes)
                    if (e != null) e.echoEnabled = false;
        }

        /// <summary>Relance la séquence depuis le début (carte réaffichée, vidéo relancée).</summary>
        public void Replay()
        {
            if (phase != Phase.Idle) ApplyIdleState(restartVideo: true, notify: false);
            Trigger();
        }

        /// <summary>Retour à l'état initial : carte visible, acteur masqué, particules vidées.</summary>
        public void ResetToIdle()
        {
            ApplyIdleState(restartVideo: true, notify: true);
            lastResult = "reset to idle";
            Debug.Log("[P43] Reset to idle");
        }

        // ------------------------------------------------------------------ state machine

        void ApplyIdleState(bool restartVideo, bool notify = false)
        {
            elapsed = 0f;
            phase = Phase.Idle;
            phaseProgress = 0f;
            lastSampleCount = 0;
            lastSpawnCount = 0;
            lastSpawnOk = false;
            _externalStart = false;
            _warnedSpawnTime = -1f;

            if (particles != null)
            {
                particles.Clear();
                particles.particleOpacity = 1f;
                particles.particlesPaused = false;
            }
            if (targetRenderer != null) targetRenderer.enabled = true;
            if (actor != null)
            {
                actor.Pause();
                actor.SetTime(captureTime);
                actor.opacityScale = 0f;
                actor.Push();
            }
            if (card != null && useCardSource)
            {
                if (restartVideo && Application.isPlaying) card.ShowCard();
                else
                {
                    card.SetDissolve(0f);
                    card.SetInteractable(true);
                }
            }
            else if (card != null) card.SetInteractable(false);
            if (notify) onReset?.Invoke();
        }

        void Update()
        {
            if (_started)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                Step(dt);
                if (enableKeyboard) HandleKeyboard();
            }
        }

        void HandleKeyboard()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.rKey.wasPressedThisFrame)
            {
                ResetToIdle();
                return;
            }
            if (kb.enterKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame || kb.cKey.wasPressedThisFrame)
            {
                if (phase == Phase.Idle) Trigger();
                else if (phase == Phase.Revealed || phase == Phase.Failed) Replay();
            }
        }

        void Step(float dt)
        {
            if (phase == Phase.Idle || phase == Phase.Preview || phase == Phase.Revealed || phase == Phase.Failed) return;

            // Stay phase-locked to the GPU stream while a pinch holds the
            // portrait. Keep the timed fallback if a snapshot is unavailable.
            if (_externalStart && particles && particles.extractMode && particles.TransitionActive)
                elapsed = particles.transitionTime;
            else elapsed += dt;
            float revealStart = EffectiveRevealStart;

            if (elapsed < cardDissolveDuration)
            {
                phase = Phase.CardDissolving;
                phaseProgress = Mathf.Clamp01(elapsed / cardDissolveDuration);
                if (useCardSource && !_externalStart && card != null) card.SetDissolve(phaseProgress);
                return;
            }

            // Dissolution terminée : masquer la carte et passer au vol des particules.
            if (phase == Phase.CardDissolving)
            {
                if (useCardSource && !_externalStart && card != null)
                {
                    card.SetDissolve(1f);
                    card.HideCard();
                }
                phase = Phase.Converging;
                Debug.Log($"[P43] Card hidden after dissolve; particles active={particles?.ActiveParticleCount ?? 0}");
            }

            if (elapsed < revealStart)
            {
                phase = Phase.Converging;
                phaseProgress = Mathf.InverseLerp(cardDissolveDuration, revealStart, elapsed);
                // Diagnostic : le spawn doit avoir eu lieu dans les premières frames.
                if (particles != null && !particles.LastCardSpawnSucceeded && _warnedSpawnTime < 0f &&
                    elapsed > cardDissolveDuration + 0.35f)
                {
                    _warnedSpawnTime = elapsed;
                    Debug.LogWarning("[P43] Aucune particule carte n'a été spawnée (snapshot 4DGS indisponible ?). " +
                                     "L'acteur sera tout de même révélé.");
                }
                return;
            }

            if (phase == Phase.Converging)
            {
                phase = Phase.Revealing;
                if (particles != null && !particles.LastCardSpawnSucceeded)
                    Debug.LogWarning("[P43] Révélation sans particules : particules inactives.");
                else
                    Debug.Log($"[P43] Reveal begins: particles={particles?.ActiveParticleCount ?? 0}, " +
                              $"snapshotAlive={particles?.LastSnapshotAlive ?? 0}, spawned={particles?.LastCardSpawnCount ?? 0}");
            }

            float rp = Mathf.Clamp01((elapsed - revealStart) / Mathf.Max(revealDuration, 0.01f));
            phase = Phase.Revealing;
            phaseProgress = rp;
            float smooth = rp * rp * (3f - 2f * rp);
            bool localReveal = _externalStart && particles && particles.LocalReveal;
            if (actor != null)
            {
                actor.opacityScale = localReveal ? 1f : smooth;
                actor.Push();
            }
            if (particles != null)
            {
                // Les particules s'effacent pendant que l'acteur se matérialise.
                particles.particleOpacity = localReveal ? 1f :
                    Mathf.Clamp01(1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, 1f, rp)));
            }

            if (rp >= 0.999f) CompleteReveal();
        }

        void CompleteReveal()
        {
            phase = Phase.Revealed;
            phaseProgress = 1f;
            int spawned = particles != null ? particles.LastCardSpawnCount : 0;
            bool spawnOk = particles != null && particles.LastCardSpawnSucceeded;
            if (actor != null)
            {
                actor.loopMode = loopAfterReveal ? SplatTemporalActor.LoopMode.Loop : SplatTemporalActor.LoopMode.Clamp;
                actor.SetTime(captureTime);
                actor.opacityScale = 1f;
                actor.playing = playAfterReveal;
                actor.Push();
            }
            if (particles != null)
            {
                particles.Clear();
                particles.particleOpacity = 1f;
            }
            lastSpawnCount = spawned;
            lastSpawnOk = spawnOk;
            lastResult = lastSpawnOk ? "revealed with particle convergence" : "revealed (particles unavailable)";
            Debug.Log($"[P43] Revealed: elapsed={elapsed:F2}s particlesSpawned={lastSpawnCount} " +
                      $"status='{lastResult}' actorPlaying={actor?.playing} loop={actor?.loopMode}");
            onRevealed?.Invoke();
        }
    }
}
