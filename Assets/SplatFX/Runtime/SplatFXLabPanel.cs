// SplatFX - Panneau du laboratoire de particules (Phase 3)
//
// Panneau IMGUI autonome (aucune dependance UI Toolkit / uGUI), utilisable dans la
// Game View en edition comme en Play.
//
// Il pilote :
//   - la forme active : Original / Particle Morph / Materialize / Wind Disintegration
//   - Effect Progress, avec lecture automatique (aller-retour) et sens inverse
//   - les parametres particules (rayon, densite, isotropie, opacite, couverture,
//     stagger, mode couleur, teinte)
//   - les parametres de dispersion (mode, distance, direction du vent, fondu)
//   - la timeline 4D (Play / Pause / scrub)
//   - l'affichage de la piece (Show Room)
//   - l'entree du champ de position F1-F4, composable avec le morph
//
// Entree : evenements de OnGUI (Event.current), pour ne dependre d'aucun backend
// d'entree et fonctionner en edition comme en Play.

using UnityEngine;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Lab Panel")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatFXLabPanel : MonoBehaviour
    {
        [Header("References")]
        public SplatFXController controller;
        public SplatFXHand hand;
        public SplatFXOrbitCamera orbitCamera;
        public Transform character;
        public Transform roomRoot;
        public AB16Phase6.AB16EndpointPlayer endpointPlayer;
        public SplatFXParticleBridge bridge;

        [Header("Interface")]
        public bool showPanel = true;
        public Rect panelRect = new Rect(10f, 10f, 400f, 0f);
        [Range(0.7f, 2f)] public float uiScale = 1f;

        [Header("Lecture automatique")]
        public bool autoPlay;
        public bool autoReverse;
        [Min(0.01f)] public float autoSpeed = 0.35f;

        float _lastRealtime;
        float _frameMs, _fps;
        Vector2 _scroll;
        static GUIStyle s_Title, s_Section;

        // T1 : on figera la simulation des que le snapshot aura ete capture, pour ne
        // pas dependre du nombre d'images ecoulees entre le clic et la capture.
        bool autoFreezeAfterEmit;
        bool autoShowActor = true;

        void OnEnable()
        {
            if (controller == null) controller = GetComponentInChildren<SplatFXController>();
            if (hand == null) hand = GetComponentInChildren<SplatFXHand>();
            if (character == null && controller != null && controller.target != null)
                character = controller.target.transform;
            if (endpointPlayer == null) endpointPlayer = GetComponentInChildren<AB16Phase6.AB16EndpointPlayer>();
            if (bridge == null) bridge = GetComponentInChildren<SplatFXParticleBridge>();
            if (roomRoot == null)
            {
                var go = GameObject.Find("StaticRoomRoot");
                if (go != null) roomRoot = go.transform;
            }
            _lastRealtime = Time.realtimeSinceStartup;
        }

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            float dt = Mathf.Clamp(now - _lastRealtime, 0f, 0.1f);
            _lastRealtime = now;

            if (dt > 1e-5f)
            {
                _frameMs = Mathf.Lerp(_frameMs, dt * 1000f, 0.1f);
                _fps = Mathf.Lerp(_fps, 1f / dt, 0.1f);
            }

            if (autoPlay && controller != null && dt > 0f)
            {
                float p = controller.particleProgress;
                p += (autoReverse ? -1f : 1f) * autoSpeed * dt;
                if (p >= 1f) { p = 1f; autoReverse = true; }
                else if (p <= 0f) { p = 0f; autoReverse = false; }
                controller.particleProgress = p;
            }

            // T1 : figer des que la capture est faite (etat reproductible).
            if (autoFreezeAfterEmit && bridge != null && bridge.HasSnapshot)
            {
                bridge.particlesPaused = true;
                autoFreezeAfterEmit = false;
            }
        }

        // ------------------------------------------------------------------ timeline

        public float PlaybackTime => endpointPlayer != null ? endpointPlayer.currentTime : 0f;
        public bool IsPlaying => endpointPlayer != null && endpointPlayer.IsPlaying;

        void SetPlaybackTime(float t)
        {
            if (endpointPlayer != null) endpointPlayer.SetTime(Mathf.Clamp01(t));
        }

        void TogglePlay()
        {
            if (endpointPlayer == null) return;
            if (endpointPlayer.IsPlaying) endpointPlayer.Pause();
            else endpointPlayer.Play();
        }

        // ------------------------------------------------------------------ UI

        void OnGUI()
        {
            if (!showPanel)
            {
                SplatFXHand.PointerOverUI = false;
                if (GUI.Button(new Rect(8f, 8f, 96f, 24f), "Panneau")) showPanel = true;
                return;
            }

            float scale = Mathf.Max(0.1f, uiScale);
            float w = panelRect.width * scale;
            float h = Mathf.Min(Screen.height - 20f, 900f * scale);
            var area = new Rect(panelRect.x, panelRect.y, w, h);

            Vector2 m = Event.current != null ? Event.current.mousePosition : Vector2.zero;
            SplatFXHand.PointerOverUI = area.Contains(m);

            Matrix4x4 prev = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            GUILayout.BeginArea(new Rect(area.x / scale, area.y / scale, area.width / scale, area.height / scale),
                GUI.skin.box);
            _scroll = GUILayout.BeginScrollView(_scroll, false, false,
                GUILayout.Width(area.width / scale - 12f));

            EnsureStyles();
            GUILayout.Label("4DGS Particle Lab", s_Title);

            DrawFormSection();
            GUILayout.Space(6f);
            DrawProgressSection();
            GUILayout.Space(6f);
            DrawParticleSection();
            GUILayout.Space(6f);
            DrawScatterSection();
            GUILayout.Space(6f);
            DrawFieldSection();
            GUILayout.Space(6f);
            DrawBridgeSection();
            GUILayout.Space(6f);
            DrawSceneSection();
            GUILayout.Space(6f);

            if (GUILayout.Button("Reset tout")) ResetAll();

            GUILayout.EndScrollView();
            GUILayout.EndArea();
            GUI.matrix = prev;
        }

        static void EnsureStyles()
        {
            if (s_Title == null)
                s_Title = new GUIStyle(GUI.skin.label)
                    { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            if (s_Section == null)
                s_Section = new GUIStyle(GUI.skin.label)
                    { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
        }

        void DrawFormSection()
        {
            if (controller == null) { GUILayout.Label("(aucun SplatFXController)"); return; }
            GUILayout.Label("Forme", s_Section);
            GUILayout.BeginHorizontal();
            FormButton(SplatFXController.ParticleForm.Original, "Original");
            FormButton(SplatFXController.ParticleForm.ParticleMorph, "Particle Morph");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            FormButton(SplatFXController.ParticleForm.Materialize, "Materialize");
            FormButton(SplatFXController.ParticleForm.WindDisintegration, "Wind Disinteg.");
            GUILayout.EndHorizontal();
        }

        void FormButton(SplatFXController.ParticleForm f, string label)
        {
            bool on = controller.particleForm == f;
            if (GUILayout.Button(on ? "> " + label : label, GUILayout.Height(24f)))
            {
                controller.particleForm = f;
                // Etat de depart utile pour chaque forme.
                if (f == SplatFXController.ParticleForm.Materialize) controller.particleProgress = 0f;
                else if (f != SplatFXController.ParticleForm.Original) controller.particleProgress = 1f;
                autoReverse = f == SplatFXController.ParticleForm.Materialize;
            }
        }

        void DrawProgressSection()
        {
            if (controller == null) return;
            GUILayout.Label("Effet", s_Section);
            GUILayout.BeginHorizontal();
            controller.particleProgress = S("Effect Progress", controller.particleProgress, 0f, 1f, "F3");
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(autoPlay ? "Auto: ON" : "Auto: OFF", GUILayout.Height(22f))) autoPlay = !autoPlay;
            if (GUILayout.Button(autoReverse ? "Sens: inverse" : "Sens: direct", GUILayout.Height(22f)))
                autoReverse = !autoReverse;
            GUILayout.EndHorizontal();
            autoSpeed = S("Vitesse auto", autoSpeed, 0.02f, 2f, "F2");

            GUILayout.Label("Animation 4D", s_Section);
            if (endpointPlayer == null) { GUILayout.Label("(pas de lecteur)"); return; }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(IsPlaying ? "Pause" : "Play", GUILayout.Width(70f), GUILayout.Height(24f)))
                TogglePlay();
            if (GUILayout.Button("t=0", GUILayout.Width(52f), GUILayout.Height(24f))) SetPlaybackTime(0f);
            GUILayout.Label("t = " + PlaybackTime.ToString("F3"), GUILayout.Height(24f));
            GUILayout.EndHorizontal();
            float t = GUILayout.HorizontalSlider(PlaybackTime, 0f, 1f);
            if (!Mathf.Approximately(t, PlaybackTime)) SetPlaybackTime(t);
        }

        void DrawParticleSection()
        {
            if (controller == null) return;
            GUILayout.Label("Particules", s_Section);
            controller.particleRadius = S("Rayon (m)", controller.particleRadius, 0.004f, 0.15f, "F3");
            controller.particleDensity = S("Densite", controller.particleDensity, 0.05f, 1f, "F2");
            controller.particleIsotropy = S("Isotropie", controller.particleIsotropy, 0f, 1f, "F2");
            controller.particleOpacity = S("Opacite", controller.particleOpacity, 0f, 1f, "F2");
            controller.particleCoverageComp = S("Compensation", controller.particleCoverageComp, 0f, 1f, "F2");
            controller.particleStagger = S("Stagger", controller.particleStagger, 0f, 1f, "F2");
            controller.particleColumnJitter = S("Jitter 2 etages", controller.particleColumnJitter, 0f, 1f, "F2");

            GUILayout.Label("Couleur", s_Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(controller.particleColorMode == SplatFXController.ParticleColorMode.Original
                    ? "> Originale" : "Originale", GUILayout.Height(22f)))
                controller.particleColorMode = SplatFXController.ParticleColorMode.Original;
            if (GUILayout.Button(controller.particleColorMode == SplatFXController.ParticleColorMode.Tint
                    ? "> Teinte" : "Teinte", GUILayout.Height(22f)))
                controller.particleColorMode = SplatFXController.ParticleColorMode.Tint;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            TintSwatch(Color.white, "Blanc");
            TintSwatch(new Color(0.45f, 0.85f, 1f), "Cyan");
            TintSwatch(new Color(1f, 0.80f, 0.35f), "Or");
            TintSwatch(new Color(1f, 0.45f, 0.75f), "Rose");
            GUILayout.EndHorizontal();
        }

        void TintSwatch(Color col, string label)
        {
            var prev = GUI.backgroundColor;
            GUI.backgroundColor = col;
            if (GUILayout.Button(label, GUILayout.Height(22f)))
            {
                controller.particleTint = col;
                controller.particleColorMode = SplatFXController.ParticleColorMode.Tint;
            }
            GUI.backgroundColor = prev;
        }

        void DrawScatterSection()
        {
            if (controller == null) return;
            GUILayout.Label("Dispersion", s_Section);
            controller.scatterDistance = S("Scatter Distance", controller.scatterDistance, 0f, 2f, "F2");
            controller.noiseStrength = S("Bruit", controller.noiseStrength, 0f, 1f, "F2");

            GUILayout.Label("Materialize : distribution initiale", s_Section);
            GUILayout.BeginHorizontal();
            ScatterButton(SplatFXController.ParticleScatterMode.Radial, "Radial");
            ScatterButton(SplatFXController.ParticleScatterMode.Vertical, "Vertical");
            ScatterButton(SplatFXController.ParticleScatterMode.Vortex, "Vortex");
            GUILayout.EndHorizontal();

            GUILayout.Label("Wind Disintegration", s_Section);
            controller.windScatterDistance = S("Wind Distance", controller.windScatterDistance, 0f, 2f, "F2");
            controller.dissolveFadeCurve = S("Fade Curve", controller.dissolveFadeCurve, 0.1f, 4f, "F2");
            controller.dissolveFadeAmount = S("Fondu final", controller.dissolveFadeAmount, 0f, 1f, "F2");
            Vector3 wd = controller.windDirection.sqrMagnitude > 1e-6f ? controller.windDirection.normalized : Vector3.right;
            GUILayout.BeginHorizontal();
            WindButton(wd, Vector3.right, "Vent +X");
            WindButton(wd, Vector3.left, "Vent -X");
            WindButton(wd, Vector3.back, "Vent -Z");
            WindButton(wd, Vector3.forward, "Vent +Z");
            GUILayout.EndHorizontal();
        }

        void ScatterButton(SplatFXController.ParticleScatterMode m, string label)
        {
            bool on = controller.scatterMode == m;
            if (GUILayout.Button(on ? "> " + label : label, GUILayout.Height(22f))) controller.scatterMode = m;
        }

        void WindButton(Vector3 current, Vector3 dir, string label)
        {
            bool on = Vector3.Dot(current, dir) > 0.9f;
            if (GUILayout.Button(on ? "(" + label + ")" : label, GUILayout.Height(22f)))
                controller.windDirection = dir;
        }

        void DrawFieldSection()
        {
            if (controller == null) return;
            GUILayout.Label("Champ de position (F1-F4)", s_Section);
            controller.positionEnable = GUILayout.Toggle(controller.positionEnable,
                controller.positionEnable ? "Actif" : "Desactive", GUILayout.Height(22f));
            GUILayout.BeginHorizontal();
            FieldButton(SplatFXController.EffectMode.Repulsion, "F1 Repulsion");
            FieldButton(SplatFXController.EffectMode.Attraction, "F2 Attraction");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            FieldButton(SplatFXController.EffectMode.Ripple, "F3 Ripple");
            FieldButton(SplatFXController.EffectMode.Vortex, "F4 Vortex");
            GUILayout.EndHorizontal();
            controller.interactionRadius = S("Rayon champ", controller.interactionRadius, 0.05f, 2f, "F2");
            controller.positionStrength = S("Strength", controller.positionStrength, 0f, 0.6f, "F3");
            controller.positionFalloff = S("Falloff", controller.positionFalloff, 0.5f, 6f, "F2");
        }

        void FieldButton(SplatFXController.EffectMode m, string label)
        {
            bool on = controller.positionEnable && controller.effectMode == m;
            if (GUILayout.Button(on ? "> " + label : label, GUILayout.Height(22f)))
            {
                controller.positionEnable = true;
                controller.effectMode = m;
            }
        }

        void DrawBridgeSection()
        {
            if (bridge == null) { GUILayout.Label("(aucun SplatFXParticleBridge)"); return; }
            GUILayout.Label("Particules independantes (Bridge)", s_Title);

            // --- Presets d'experience (T1..T4)
            GUILayout.Label("Presets", s_Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("T1 Frozen", GUILayout.Height(24f))) ApplyPreset(1);
            if (GUILayout.Button("T2 Dust", GUILayout.Height(24f))) ApplyPreset(2);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("T3 Extract", GUILayout.Height(24f))) ApplyPreset(3);
            if (GUILayout.Button("T4 Reassemble", GUILayout.Height(24f))) ApplyPreset(4);
            GUILayout.EndHorizontal();

            // --- Mode de rendu
            GUILayout.Label("Render Mode", s_Section);
            GUILayout.BeginHorizontal();
            RenderModeBtn(SplatFXParticleBridge.RenderMode.DebugSolid, "Debug Solid");
            RenderModeBtn(SplatFXParticleBridge.RenderMode.OriginalColor, "Original");
            RenderModeBtn(SplatFXParticleBridge.RenderMode.Emissive, "Emissive");
            GUILayout.EndHorizontal();

            // --- Emission
            GUILayout.Label("Emission", s_Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(bridge.emissionMode == SplatFXParticleBridge.EmissionMode.Burst
                    ? "> Burst" : "Burst", GUILayout.Height(22f)))
                bridge.emissionMode = SplatFXParticleBridge.EmissionMode.Burst;
            if (GUILayout.Button(bridge.emissionMode == SplatFXParticleBridge.EmissionMode.Continuous
                    ? "> Continuous (snapshot)" : "Continuous (snapshot)", GUILayout.Height(22f)))
                bridge.emissionMode = SplatFXParticleBridge.EmissionMode.Continuous;
            GUILayout.EndHorizontal();
            bridge.emissionRate = S("Emission Rate (/s)", bridge.emissionRate, 0f, 5000f, "F0");

            GUILayout.BeginHorizontal();
            CountBtn(10000, "10k"); CountBtn(30000, "30k"); CountBtn(50000, "50k"); CountBtn(100000, "100k");
            GUILayout.EndHorizontal();

            // --- Taille / opacite
            GUILayout.Label("Aspect", s_Section);
            bridge.particleSize = S("Particle Size (m)", bridge.particleSize, 0.002f, 0.05f, "F3");
            bridge.particleOpacity = S("Opacity", bridge.particleOpacity, 0f, 1f, "F2");
            bridge.alphaGain = S("Alpha Gain", bridge.alphaGain, 0f, 2f, "F2");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(bridge.colorMode == SplatFXParticleBridge.ColorMode.Original
                    ? "> Original Color" : "Original Color", GUILayout.Height(22f)))
                bridge.colorMode = SplatFXParticleBridge.ColorMode.Original;
            if (GUILayout.Button(bridge.colorMode == SplatFXParticleBridge.ColorMode.Tint
                    ? "> Tint" : "Tint", GUILayout.Height(22f)))
                bridge.colorMode = SplatFXParticleBridge.ColorMode.Tint;
            var prev = GUI.backgroundColor; GUI.backgroundColor = new Color(0.45f, 0.85f, 1f);
            if (GUILayout.Button("Cyan", GUILayout.Height(22f)))
            { bridge.tint = new Color(0.45f, 0.85f, 1f); bridge.colorMode = SplatFXParticleBridge.ColorMode.Tint; }
            GUI.backgroundColor = prev;
            GUILayout.EndHorizontal();

            // --- Pause / acteur
            GUILayout.Label("Controle", s_Section);
            bridge.particlesPaused = GUILayout.Toggle(bridge.particlesPaused,
                bridge.particlesPaused ? "Particules: PAUSE" : "Particules: actives", GUILayout.Height(22f));

            var rend = controller != null && controller.target != null ? controller.target : null;
            if (rend != null)
            {
                // Masquer via m_OpacityScale et NON via rend.enabled : desactiver le
                // renderer declenche un chemin du paquet ou _SplatTemporal n'est pas lie
                // ("Property (_SplatTemporal) at kernel index (2) is not set").
                bool show = rend.m_OpacityScale > 0.5f;
                bool want = GUILayout.Toggle(show, "Original Actor visible", GUILayout.Height(22f));
                if (want != show) rend.m_OpacityScale = want ? 1f : 0f;
            }

            // --- Actions
            GUILayout.Label("Actions", s_Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Emit", GUILayout.Height(24f))) bridge.Emit();
            if (GUILayout.Button("Extract", GUILayout.Height(24f))) bridge.Extract();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reassemble", GUILayout.Height(24f))) bridge.Reassemble();
            if (GUILayout.Button("Clear", GUILayout.Height(24f))) bridge.Clear();
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Spawn Debug Particles (regression)", GUILayout.Height(24f)))
                bridge.SpawnDebugParticles();

            // --- Physique
            GUILayout.Label("Physique", s_Section);
            bridge.lifetime = S("Lifetime (s)", bridge.lifetime, 0.2f, 30f, "F2");
            bridge.gravity = S("Gravity", bridge.gravity, 0f, 5f, "F2");
            bridge.drag = S("Drag", bridge.drag, 0f, 4f, "F2");
            bridge.turbulence = S("Turbulence", bridge.turbulence, 0f, 2f, "F2");
            bridge.attract = S("Attraction", bridge.attract, 0f, 30f, "F1");
            bridge.handRadius = S("Hand Radius", bridge.handRadius, 0.1f, 3f, "F2");
            bridge.wind = new Vector3(
                S("Wind X", bridge.wind.x, -3f, 3f, "F2"),
                S("Wind Y", bridge.wind.y, -3f, 3f, "F2"),
                S("Wind Z", bridge.wind.z, -3f, 3f, "F2"));

            // --- Lecture d'etat
            GUILayout.Label("Etat", s_Section);
            GUILayout.Label("particules actives = " + bridge.ActiveParticleCount + " / " + bridge.particleCount);
            GUILayout.Label("snapshot = " + (bridge.HasSnapshot ? "capture" : "aucun")
                + "   sim t = " + bridge.SimTime.ToString("F2") + " s");
            GUILayout.Label("temps personnage = " + PlaybackTime.ToString("F3")
                + (IsPlaying ? "  (play)" : "  (pause)"));
            GUILayout.Label("render = " + bridge.renderMode + "   frame " + _frameMs.ToString("F1") + " ms");
        }

        void CountBtn(int n, string label)
        {
            bool on = bridge.particleCount == n;
            if (GUILayout.Button(on ? "> " + label : label, GUILayout.Height(22f)))
            {
                bridge.particleCount = n;   // EnsureBuffers redimensionne
                bridge.Clear();
            }
        }

        void RenderModeBtn(SplatFXParticleBridge.RenderMode m, string label)
        {
            bool on = bridge.renderMode == m;
            if (GUILayout.Button(on ? "> " + label : label, GUILayout.Height(22f))) bridge.renderMode = m;
        }

        /// <summary>Un clic = un etat complet reproductible (T1..T4).</summary>
        public void ApplyPreset(int id)
        {
            if (bridge == null) return;
            var rend = controller != null && controller.target != null ? controller.target : null;

            switch (id)
            {
                case 1: // T1 Frozen Snapshot : 10000 gaussiennes figees, aucun mouvement
                    if (endpointPlayer != null) SetPlaybackTime(0.5f);
                    bridge.Clear();
                    bridge.particleCount = 30000;
                    bridge.particleSize = 0.010f;
                    bridge.particleOpacity = 1f;
                    bridge.alphaGain = 0.6f;
                    bridge.colorMode = SplatFXParticleBridge.ColorMode.Original;
                    bridge.renderMode = SplatFXParticleBridge.RenderMode.OriginalColor;
                    bridge.simMode = SplatFXParticleBridge.SimMode.Liberate;
                    bridge.wind = Vector3.zero;
                    bridge.gravity = 0f; bridge.drag = 0f; bridge.turbulence = 0f;
                    bridge.lifetime = 9999f;
                    bridge.particlesPaused = false;
                    bridge.Emit();
                    // la simulation sera figee juste apres la capture du snapshot
                    autoFreezeAfterEmit = true;
                    if (rend != null) rend.m_OpacityScale = 0f;
                    autoShowActor = false;
                    break;

                case 2: // T2 Fine Dust : liberation fine, couleur d'origine
                    if (endpointPlayer != null) SetPlaybackTime(0.5f);
                    bridge.Clear();
                    bridge.particleCount = 40000;
                    bridge.particleSize = 0.008f;
                    bridge.particleOpacity = 1f;
                    bridge.alphaGain = 0.5f;
                    bridge.colorMode = SplatFXParticleBridge.ColorMode.Original;
                    bridge.renderMode = SplatFXParticleBridge.RenderMode.OriginalColor;
                    bridge.simMode = SplatFXParticleBridge.SimMode.Liberate;
                    bridge.wind = new Vector3(0.7f, 0.06f, 0f);
                    bridge.gravity = 0.18f; bridge.drag = 0.45f; bridge.turbulence = 1.2f;
                    bridge.lifetime = 8f;
                    bridge.particlesPaused = false;
                    bridge.Emit();
                    if (rend != null) rend.m_OpacityScale = 1f;
                    autoShowActor = true;
                    break;

                case 3: // T3 Hand Extraction
                    if (endpointPlayer != null) SetPlaybackTime(0.5f);
                    bridge.Clear();
                    bridge.particleCount = 2000;
                    bridge.particleSize = 0.008f;
                    bridge.particleOpacity = 1f;
                    bridge.alphaGain = 0.55f;
                    bridge.colorMode = SplatFXParticleBridge.ColorMode.Tint;
                    bridge.tint = new Color(0.45f, 0.85f, 1f);
                    bridge.renderMode = SplatFXParticleBridge.RenderMode.Emissive;
                    bridge.simMode = SplatFXParticleBridge.SimMode.Extract;
                    bridge.attract = 8f; bridge.drag = 1.2f;
                    bridge.lifetime = 30f;
                    bridge.particlesPaused = false;
                    if (rend != null) rend.m_OpacityScale = 1f;
                    autoShowActor = true;
                    bridge.Extract();
                    break;

                case 4: // T4 Reassembly
                    bridge.Clear();
                    bridge.particleSize = 0.006f;
                    bridge.alphaGain = 0.5f;
                    bridge.colorMode = SplatFXParticleBridge.ColorMode.Original;
                    bridge.renderMode = SplatFXParticleBridge.RenderMode.OriginalColor;
                    bridge.simMode = SplatFXParticleBridge.SimMode.Reassemble;
                    bridge.reassembleRate = 1.6f;
                    bridge.lifetime = 9999f;
                    bridge.particlesPaused = false;
                    if (rend != null) rend.m_OpacityScale = 1f;
                    autoShowActor = true;
                    break;
            }
        }
        void DrawSceneSection()
        {
            GUILayout.Label("Scene", s_Section);
            if (roomRoot != null)
            {
                bool on = roomRoot.gameObject.activeSelf;
                bool want = GUILayout.Toggle(on, "Show Room", GUILayout.Height(22f));
                if (want != on) roomRoot.gameObject.SetActive(want);
            }
            if (hand != null)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Main recentree") && character != null)
                    hand.transform.position = character.position + Vector3.up * 1.1f;
                if (GUILayout.Button("Vue rapprochee") && orbitCamera != null && character != null)
                {
                    orbitCamera.SetFocus(character.position + Vector3.up * 1.0f);
                    orbitCamera.distance = 1.6f; orbitCamera.pitch = 4f; orbitCamera.ApplyNow();
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.Label("blend champ = " + (controller != null ? controller.CurrentBlend.ToString("F2") : "-")
                + "   frame " + _frameMs.ToString("F1") + " ms");
            if (controller != null) GUILayout.Label(controller.LastProbeReport);
        }

        // ------------------------------------------------------------------ helpers

        static float S(string label, float value, float min, float max, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(140f));
            float v = GUILayout.HorizontalSlider(value, min, max, GUILayout.Height(18f));
            GUILayout.Label(v.ToString(fmt), GUILayout.Width(56f));
            GUILayout.EndHorizontal();
            return v;
        }

        public void ResetAll()
        {
            if (controller != null)
            {
                controller.particleForm = SplatFXController.ParticleForm.Original;
                controller.particleProgress = 0f;
                controller.particleRadius = 0.045f;
                controller.particleDensity = 1f;
                controller.particleIsotropy = 1f;
                controller.particleOpacity = 1f;
                controller.particleCoverageComp = 0.85f;
                controller.particleStagger = 0.35f;
                controller.particleColumnJitter = 0.5f;
                controller.particleColorMode = SplatFXController.ParticleColorMode.Original;
                controller.scatterMode = SplatFXController.ParticleScatterMode.Radial;
                controller.scatterDistance = 0.5f;
                controller.noiseStrength = 0.35f;
                controller.windScatterDistance = 0.5f;
                controller.windDirection = Vector3.right;
                controller.dissolveFadeCurve = 1f;
                controller.dissolveFadeAmount = 0.8f;
                controller.positionEnable = false;
                controller.effectMode = SplatFXController.EffectMode.None;
                controller.interactionRadius = 0.5f;
                controller.positionStrength = 0.2f;
                controller.positionFalloff = 2f;
            }
            autoPlay = false;
            autoReverse = false;
            if (endpointPlayer != null) SetPlaybackTime(0f);
            if (roomRoot != null) roomRoot.gameObject.SetActive(false);
            if (hand != null && character != null)
                hand.transform.position = character.position + Vector3.up * 1.1f;
        }
    }
}
