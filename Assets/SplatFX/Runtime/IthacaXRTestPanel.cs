// ITHACA Phase 4.2 — XR test panel (world-space canvas) + keyboard equivalents.
//
// Every button in the scene's world-space canvas is wired to one of these public methods, so
// the same entry points are reachable from a controller ray, a desktop mouse or a test script.
// No new effects are implemented here: it only drives the Phase 3/4.1 components
// (SplatTemporalActor / SplatTemporalEcho / SplatFXController / SplatFXParticleBridge).

using UnityEngine;

namespace SplatFX
{
    public class IthacaXRTestPanel : MonoBehaviour
    {
        [Header("Phase 4.1 targets")]
        public SplatTemporalActor actor;
        public SplatTemporalEcho echo;
        public SplatFXController fx;
        public SplatFXParticleBridge dust;

        [Header("Phase 4.2 targets")]
        public IthacaPhysicsDebugView debugView;
        public IthacaRuntimeHUD hud;
        public IthacaActorProxies proxies;
        public Transform rightController;
        public Camera head;

        [Header("Phase 4.2.1 targets")]
        public IthacaCollisionModeSwitch collisionSwitch;
        public IthacaPlayerSafety playerSafety;
        public GameObject rowsRoot;          // the collapsible part of the panel (everything but the toggle)

        [Header("Defaults")]
        public int defaultEchoCount = 2;
        public float echoInterval = 0.12f;
        public float echoDecay = 0.75f;

        [Header("State (read-only)")]
        public string lastAction = "";

        void Start()
        {
            if (echo != null)
            {
                echo.echoEnabled = false; // all FX off by default -> previously validated rendering
                echo.tint = new Color(0.45f, 0.8f, 1f, 1f);
                echo.spatialOffset = Vector3.zero;
            }
            UpdateReadout();
        }

        void Update()
        {
            HandleKeyboard();
            UpdateReadout();
        }

        void HandleKeyboard()
        {
            // The project uses the Input System package exclusively (legacy Input would throw).
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;
            if (kb.spaceKey.wasPressedThisFrame) TogglePlay();
            if (kb.leftArrowKey.wasPressedThisFrame || kb.commaKey.wasPressedThisFrame) StepBack();
            if (kb.rightArrowKey.wasPressedThisFrame || kb.periodKey.wasPressedThisFrame) StepForward();
            if (kb.rKey.wasPressedThisFrame) ResetTime();
            if (kb.tKey.wasPressedThisFrame) ToggleReverse();
            if (kb.yKey.wasPressedThisFrame) ToggleEcho();
            if (kb.uKey.wasPressedThisFrame) CycleFxMode();
            if (kb.iKey.wasPressedThisFrame) ToggleDust();
            if (kb.oKey.wasPressedThisFrame) FreezeSnapshot();
            if (kb.pKey.wasPressedThisFrame) ToggleSpatialTimeline();
            if (kb.hKey.wasPressedThisFrame) ToggleHud();
            if (kb.digit9Key.wasPressedThisFrame) SelectActorFromController();
            if (kb.f6Key.wasPressedThisFrame) TogglePanel();
            if (kb.f7Key.wasPressedThisFrame) SetCollisionMode(0);
            if (kb.f8Key.wasPressedThisFrame) SetCollisionMode(1);
            if (kb.f9Key.wasPressedThisFrame) ResetSpawn();
        }

        void UpdateReadout()
        {
            if (hud == null) return;
            string s = "";
            if (actor != null)
                s += $"t={actor.time:F3} frame={actor.FrameAtTime:F0} {(actor.playing ? "PLAY" : "PAUSE")}{(actor.reverse ? " REV" : "")} speed={actor.speed:F2}\n";
            if (echo != null)
                s += $"echo {(echo.echoEnabled ? "ON" : "off")} slices={echo.ActiveSliceCount} offset={echo.spatialOffset.x:F2}\n";
            if (fx != null)
                s += $"fx {fx.effectMode} posField={(fx.positionEnable ? "on" : "off")} reveal={(fx.enable ? fx.progress.ToString("F2") : "off")}\n";
            if (dust != null)
                s += $"dust {(dust.enabled && dust.ActiveParticleCount > 0 ? dust.ActiveParticleCount + " pts" : "off")}\n";
            if (debugView != null) s += $"room {debugView.mode}\n";
            if (collisionSwitch != null) s += collisionSwitch.Describe() + "\n";
            if (playerSafety != null) s += $"spawn resets={playerSafety.resets} depen={playerSafety.overlapsResolved}\n";
            if (proxies != null) s += $"L2 {(proxies.frozenMeshActive ? "on" : "off")}  {proxies.lastSelection}\n";
            s += lastAction;
            hud.SetExtra(s);
        }

        // ---- time -------------------------------------------------------------
        public void TogglePlay() { if (actor) { actor.TogglePlay(); lastAction = "play/pause"; } }
        public void StepBack() { if (actor) { actor.Pause(); actor.StepFrames(-1); lastAction = "step -1"; } }
        public void StepForward() { if (actor) { actor.Pause(); actor.StepFrames(1); lastAction = "step +1"; } }
        public void ResetTime() { if (actor) { actor.SetTime(0f); lastAction = "reset t"; } }
        public void ToggleReverse() { if (actor) { actor.reverse = !actor.reverse; lastAction = "reverse " + actor.reverse; } }
        public void SetSpeed(float s) { if (actor) { actor.SetSpeed(s); lastAction = "speed " + s.ToString("F2"); } }
        public void SetTimeNormalized(float t) { if (actor) { actor.Pause(); actor.SetTime(t); lastAction = "scrub " + t.ToString("F3"); } }

        // ---- echo / spatial timeline ------------------------------------------
        public void ToggleEcho()
        {
            if (!echo) return;
            echo.echoEnabled = !echo.echoEnabled;
            if (echo.echoEnabled)
            {
                echo.echoCount = Mathf.Clamp(defaultEchoCount, 0, 4);
                echo.interval = echoInterval;
                echo.opacityDecay = echoDecay;
                echo.Rebuild();
            }
            lastAction = "echo " + echo.echoEnabled;
        }

        public void SetEchoCount(int count) { if (echo) { echo.echoCount = Mathf.Clamp(count, 0, 4); echo.echoEnabled = count > 0; echo.Rebuild(); lastAction = "echo count " + count; } }

        public void ToggleSpatialTimeline()
        {
            if (!echo) return;
            if (!echo.echoEnabled)
            {
                echo.echoCount = 4;
                echo.Rebuild();
                echo.interval = 0.12f;
                echo.opacityDecay = 0.75f;
                echo.spatialOffset = Vector3.zero;
            }
            bool sliding = echo.spatialOffset.sqrMagnitude < 1e-4f;
            echo.spatialOffset = sliding ? new Vector3(0.32f, 0f, 0f) : Vector3.zero;
            echo.echoEnabled = true;
            lastAction = sliding ? "spatial timeline ON" : "spatial timeline OFF";
        }

        public void FreezeSnapshot()
        {
            if (actor) { actor.Pause(); }
            if (echo) { echo.paused = true; echo.FreezeAll(); }
            lastAction = "freeze snapshot";
        }

        // ---- FX ---------------------------------------------------------------
        public void CycleFxMode()
        {
            if (!fx) return;
            int next = ((int)fx.effectMode + 1) % 5;
            fx.effectMode = (SplatFXController.EffectMode)next;
            fx.positionEnable = next != 0;
            lastAction = "fx mode " + fx.effectMode;
        }

        public void SetRadialReveal(float p)
        {
            if (!fx) return;
            fx.enable = p > 0f;
            fx.progress = p;
            fx.mode = SplatFXController.RevealMode.RevealInside;
            lastAction = "reveal " + p.ToString("F2");
        }

        public void SetRepulsion()
        {
            if (!fx) return;
            fx.effectMode = SplatFXController.EffectMode.Repulsion;
            fx.positionEnable = true;
            lastAction = "fx repulsion";
        }

        public void SetRipple()
        {
            if (!fx) return;
            fx.effectMode = SplatFXController.EffectMode.Ripple;
            fx.positionEnable = true;
            lastAction = "fx ripple";
        }

        public void ToggleDust()
        {
            if (!dust) return;
            bool on = dust.enabled && dust.ActiveParticleCount > 0;
            if (on) dust.Clear();
            else { dust.enabled = true; dust.Emit(); }
            lastAction = "dust " + (!on);
        }

        // ---- room view --------------------------------------------------------
        public void SetRoomView(int mode) { if (debugView) { debugView.Apply(mode); lastAction = "room " + (IthacaPhysicsDebugView.ViewMode)mode; } }

        public void ToggleHud() { if (hud) { hud.ToggleVisible(); lastAction = "hud toggled"; } }

        // ---- Phase 4.2.1 ------------------------------------------------------
        public void TogglePanel()
        {
            if (rowsRoot == null) return;
            bool show = !rowsRoot.activeSelf;
            rowsRoot.SetActive(show);
            lastAction = show ? "panel shown" : "panel hidden (toggle button stays)";
        }

        public void SetCollisionMode(int mode)
        {
            if (collisionSwitch == null) { lastAction = "no collision switch"; return; }
            collisionSwitch.SetMode(mode);
            lastAction = collisionSwitch.Describe();
        }

        public void ResetSpawn()
        {
            if (playerSafety == null) { lastAction = "no player safety"; return; }
            playerSafety.ResetSpawn();
            lastAction = playerSafety.lastEvent;
        }

        // ---- actor selection --------------------------------------------------
        public void SelectActorFromController()
        {
            if (proxies == null || rightController == null) return;
            bool ok = proxies.TrySelect(rightController.position, rightController.forward, out RaycastHit hit, out string reason);
            lastAction = (ok ? "select OK: " : "select FAIL: ") + reason;
            Debug.Log("[ITHACA 4.2] " + lastAction);
        }
    }
}
