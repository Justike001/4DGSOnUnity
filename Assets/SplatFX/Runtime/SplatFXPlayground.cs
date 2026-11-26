// SplatFX - Panneau du playground 4DGS VFX
//
// Panneau IMGUI autonome (aucune dependance UI Toolkit / uGUI) : il fonctionne en
// edition comme en Play, directement dans la Game View.
//
// Il pilote :
//   - le mode du champ de position (Repulsion / Attraction / Ripple / Vortex)
//   - l'activation et l'amplitude du champ
//   - le rayon, la decroissance, la courbe de retour
//   - la lecture de l'animation (Play/Pause, scrub de la timeline)
//   - le Radial Reveal (progress, largeur, recapture de la couverture mesuree)
//   - la main virtuelle (visibilite, recentrage)
//
// Le panneau capture la souris : SplatFXHand et SplatFXOrbitCamera ignorent les
// clics qui tombent sur son rectangle.

using UnityEngine;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Playground")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatFXPlayground : MonoBehaviour
    {
        [Header("References")]
        public SplatFXController controller;
        public SplatFXHand hand;
        public SplatFXOrbitCamera orbitCamera;
        public Transform character;

        [Tooltip("Pilote de timeline de l'animation (AB16EndpointPlayer). Optionnel.")]
        public AB16Phase6.AB16EndpointPlayer endpointPlayer;

        [Header("Interface")]
        public bool showPanel = true;
        public Rect panelRect = new Rect(10f, 10f, 380f, 0f);
        [Tooltip("Echelle de l'interface (1 = taille native).")]
        [Range(0.7f, 2f)] public float uiScale = 1f;

        float _fps;
        float _frameMs;

        static GUIStyle s_Title;
        static GUIStyle s_Section;

        void OnEnable()
        {
            if (controller == null) controller = GetComponentInChildren<SplatFXController>();
            if (hand == null) hand = GetComponentInChildren<SplatFXHand>();
            if (orbitCamera == null && Camera.main != null)
                orbitCamera = Camera.main.GetComponent<SplatFXOrbitCamera>();
            if (endpointPlayer == null) endpointPlayer = GetComponentInChildren<AB16Phase6.AB16EndpointPlayer>();
            if (character == null && controller != null && controller.target != null)
                character = controller.target.transform;
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 1e-4f)
            {
                float ms = dt * 1000f;
                _frameMs = Mathf.Lerp(_frameMs, ms, 0.1f);
                _fps = Mathf.Lerp(_fps, 1f / dt, 0.1f);
            }
        }

        // ------------------------------------------------------------------ timeline

        public float PlaybackTime
        {
            get
            {
                if (endpointPlayer != null) return endpointPlayer.currentTime;
                return 0f;
            }
        }

        public bool IsPlaying => endpointPlayer != null && endpointPlayer.IsPlaying;

        void SetPlaybackTime(float t)
        {
            t = Mathf.Clamp01(t);
            if (endpointPlayer != null) endpointPlayer.SetTime(t);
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
            // Panneau masque : laisser un moyen de le rouvrir sans passer par l'Inspector.
            if (!showPanel)
            {
                SplatFXHand.PointerOverUI = false;
                if (GUI.Button(new Rect(8f, 8f, 96f, 24f), "Panneau"))
                    showPanel = true;
                return;
            }

            float scale = Mathf.Max(0.1f, uiScale);
            Matrix4x4 prev = GUI.matrix;
            float w = panelRect.width * scale;
            float h = Mathf.Min((Screen.height - 20f), 860f * scale);
            var area = new Rect(panelRect.x, panelRect.y, w, h);

            // Le panneau consomme la souris : les controles 3D l'ignorent.
            // Event.current.mousePosition est deja en coordonnees GUI (origine en haut
            // a gauche) et ne depend pas du backend d'entree.
            Vector2 m = Event.current != null ? Event.current.mousePosition : Vector2.zero;
            SplatFXHand.PointerOverUI = area.Contains(m);

            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            GUILayout.BeginArea(new Rect(area.x / scale, area.y / scale, area.width / scale, area.height / scale),
                GUI.skin.box);
            _scroll = GUILayout.BeginScrollView(_scroll, false, false, GUILayout.Width(area.width / scale - 12f));

            EnsureStyles();
            GUILayout.Label("4DGS VFX Playground", s_Title);

            DrawEffectSection();
            GUILayout.Space(6f);
            DrawTimelineSection();
            GUILayout.Space(6f);
            DrawRevealSection();
            GUILayout.Space(6f);
            DrawHandSection();
            GUILayout.Space(6f);
            DrawDiagnosticsSection();
            GUILayout.Space(6f);

            if (GUILayout.Button("Reset tout"))
                ResetAll();

            GUILayout.EndScrollView();
            GUILayout.EndArea();
            GUI.matrix = prev;
        }

        static void EnsureStyles()
        {
            if (s_Title == null)
            {
                s_Title = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft
                };
            }
            if (s_Section == null)
            {
                s_Section = new GUIStyle(GUI.skin.label)
                {
                    fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft
                };
            }
        }

        Vector2 _scroll;

        void DrawEffectSection()
        {
            if (controller == null) { GUILayout.Label("(aucun SplatFXController)"); return; }

            GUILayout.Label("Champ de position", s_Section);
            controller.positionEnable = Toggle(controller.positionEnable,
                controller.positionEnable ? "Actif" : "Desactive");

            GUILayout.BeginHorizontal();
            ModeButton(SplatFXController.EffectMode.None, "Aucun");
            ModeButton(SplatFXController.EffectMode.Repulsion, "F1 Repulsion");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            ModeButton(SplatFXController.EffectMode.Attraction, "F2 Attraction");
            ModeButton(SplatFXController.EffectMode.Ripple, "F3 Ripple");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            ModeButton(SplatFXController.EffectMode.Vortex, "F4 Vortex");
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            controller.interactionRadius = Slider("Rayon", controller.interactionRadius, 0.05f, 3f, "F2");
            controller.positionStrength = Slider("Strength (m)", controller.positionStrength, 0f, 0.6f, "F3");
            controller.positionFalloff = Slider("Falloff", controller.positionFalloff, 0.5f, 6f, "F2");
            controller.recoveryTime = Slider("Retour (s)", controller.recoveryTime, 0f, 1.5f, "F2");

            if (controller.effectMode == SplatFXController.EffectMode.Ripple)
            {
                GUILayout.Label("Ripple", s_Section);
                controller.rippleSpeed = Slider("Vitesse (m/s)", controller.rippleSpeed, 0.05f, 6f, "F2");
                controller.rippleWidth = Slider("Epaisseur (m)", controller.rippleWidth, 0.01f, 1f, "F3");
                controller.rippleWavelength = Slider("Espacement (m)", controller.rippleWavelength, 0f, 1.5f, "F3");
                controller.rippleLifetime = Slider("Duree de vie (s)", controller.rippleLifetime, 0f, 5f, "F2");
            }
            else if (controller.effectMode == SplatFXController.EffectMode.Vortex)
            {
                GUILayout.Label("Vortex", s_Section);
                Vector3 a = controller.vortexAxis;
                GUILayout.BeginHorizontal();
                AxisButton(ref a, Vector3.up, "Y");
                AxisButton(ref a, Vector3.right, "X");
                AxisButton(ref a, Vector3.forward, "Z");
                GUILayout.EndHorizontal();
                controller.vortexAxis = a;
            }
        }

        void ModeButton(SplatFXController.EffectMode m, string label)
        {
            bool on = controller.effectMode == m;
            if (GUILayout.Button(on ? "> " + label : label, GUILayout.Height(24f)))
            {
                if (m != SplatFXController.EffectMode.None)
                    controller.positionEnable = true;
                controller.effectMode = m;
            }
        }

        static void AxisButton(ref Vector3 axis, Vector3 dir, string label)
        {
            bool on = Vector3.Dot(axis.normalized, dir) > 0.9f;
            if (GUILayout.Button(on ? "(" + label + ")" : label, GUILayout.Height(22f)))
                axis = dir;
        }

        void DrawTimelineSection()
        {
            GUILayout.Label("Animation", s_Section);
            if (endpointPlayer == null)
            {
                GUILayout.Label("(pas de lecteur AB16EndpointPlayer)");
                return;
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(IsPlaying ? "Pause" : "Play", GUILayout.Width(70f), GUILayout.Height(24f)))
                TogglePlay();
            if (GUILayout.Button("Debut", GUILayout.Width(70f), GUILayout.Height(24f)))
                SetPlaybackTime(0f);
            GUILayout.Label("t = " + PlaybackTime.ToString("F3"), GUILayout.Height(24f));
            GUILayout.EndHorizontal();

            float t = GUILayout.HorizontalSlider(PlaybackTime, 0f, 1f);
            if (!Mathf.Approximately(t, PlaybackTime))
                SetPlaybackTime(t);
        }

        void DrawRevealSection()
        {
            if (controller == null) return;
            GUILayout.Label("Radial Reveal", s_Section);
            controller.enable = Toggle(controller.enable,
                controller.enable ? "Actif" : "Desactive");
            controller.progress = Slider("Progress", controller.progress, 0f, 1f, "F3");
            controller.softness = Slider("Largeur (m)", controller.softness, 0f, 1f, "F3");

            if (GUILayout.Button("Recapture couverture"))
                controller.RecaptureCoverage();
            switch (controller.coverageSource)
            {
                case SplatFXController.CoverageSource.MeasuredPerFrame:
                    GUILayout.Label("Rayon = fonction de repartition des distances");
                    GUILayout.Label("progress = fraction de gaussiennes revelees");
                    break;
                case SplatFXController.CoverageSource.MeasuredCycle:
                    GUILayout.Label("Rayon mesure accumule sur le cycle (stable, segment mort)");
                    break;
                default:
                    GUILayout.Label("Rayon boite englobante (segment mort possible)");
                    break;
            }
        }

        void DrawHandSection()
        {
            if (hand == null) { GUILayout.Label("(aucune main)"); return; }
            GUILayout.Label("Main virtuelle", s_Section);
            hand.showSphere = Toggle(hand.showSphere, hand.showSphere ? "Visible" : "Masquee");
            GUILayout.Label("Clic gauche + glisser : plan face camera");
            GUILayout.Label("Molette pendant le glisser : profondeur");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Recentrer sur le corps") && character != null)
            {
                Vector3 c = character.position + Vector3.up * 1.1f;
                hand.transform.position = c;
            }
            if (GUILayout.Button("Vue de face") && orbitCamera != null && character != null)
            {
                orbitCamera.SetFocus(character.position + Vector3.up * 1.1f);
                orbitCamera.yaw = 0f; orbitCamera.pitch = 5f; orbitCamera.distance = 2.2f;
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Vue de cote") && orbitCamera != null && character != null)
            {
                orbitCamera.SetFocus(character.position + Vector3.up * 1.1f);
                orbitCamera.yaw = 90f; orbitCamera.pitch = 5f; orbitCamera.distance = 2.2f;
            }
            if (GUILayout.Button("Vue de dessus") && orbitCamera != null && character != null)
            {
                orbitCamera.SetFocus(character.position + Vector3.up * 1.1f);
                orbitCamera.pitch = 70f; orbitCamera.distance = 2.6f;
            }
            GUILayout.EndHorizontal();
        }

        void DrawDiagnosticsSection()
        {
            GUILayout.Label("Diagnostic", s_Section);
            if (controller != null)
            {
                GUILayout.Label("blend = " + controller.CurrentBlend.ToString("F3")
                                + "   temps effet = " + controller.EffectTime.ToString("F2") + " s");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Armer la sonde"))
                    controller.ArmProjectionProbe();
                if (GUILayout.Button("Lire"))
                    controller.ReadProjectionProbe();
                GUILayout.EndHorizontal();
                GUILayout.Label(controller.LastProbeReport);
                GUILayout.Label("(maxRelErr doit etre ~0 : la correction de clip " +
                                "suppose la meme matrice VP que CSCalcViewData)");
            }
            if (Application.isPlaying)
                GUILayout.Label("frame " + _frameMs.ToString("F2") + " ms  (" + _fps.ToString("F0") + " fps)");
            else
                GUILayout.Label("(hors Play : pas de mesure de frame)");
        }

        // ------------------------------------------------------------------ helpers

        static float Slider(string label, float value, float min, float max, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(130f));
            float v = GUILayout.HorizontalSlider(value, min, max, GUILayout.Height(18f));
            GUILayout.Label(v.ToString(fmt), GUILayout.Width(58f));
            GUILayout.EndHorizontal();
            return v;
        }

        static bool Toggle(bool value, string label)
        {
            return GUILayout.Toggle(value, label, GUILayout.Height(22f));
        }

        public void ResetAll()
        {
            if (endpointPlayer != null) SetPlaybackTime(0f);
            if (controller != null)
            {
                controller.effectMode = SplatFXController.EffectMode.None;
                controller.positionEnable = false;
                controller.interactionRadius = 0.6f;
                controller.positionStrength = 0.15f;
                controller.positionFalloff = 2f;
                controller.recoveryTime = 0.25f;
                controller.rippleSpeed = 1.2f;
                controller.rippleWidth = 0.12f;
                controller.rippleWavelength = 0f;
                controller.rippleLifetime = 1.5f;
                controller.enable = true;
                controller.progress = 1f;
                controller.softness = 0.2f;
                controller.RecaptureCoverage();
            }
            if (hand != null && character != null)
                hand.transform.position = character.position + Vector3.up * 1.1f;
            if (orbitCamera != null && character != null)
            {
                orbitCamera.SetFocus(character.position + Vector3.up * 1.1f);
                orbitCamera.distance = 2.2f;
                orbitCamera.yaw = 35f;
                orbitCamera.pitch = 8f;
            }
        }
    }
}
