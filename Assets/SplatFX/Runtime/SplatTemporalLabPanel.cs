// SplatFX - Panneau du laboratoire temporel (Phase 4.1)
//
// Panneau IMGUI autonome (aucune dependance UI Toolkit / uGUI), utilisable dans
// la Game View en edition comme en Play, et pilotable par script : toutes les
// actions des boutons existent aussi comme methodes publiques (SetMode,
// SetTimeA, FreezeAll...), ce qui permet de mesurer les configurations sans
// cliquer.
//
// MODES
//   Single Actor      : un seul acteur, horloge A.
//   Independent Actors: A et B cote a cote, deux horloges independantes.
//   Temporal Echo     : A + N tranches figees, superposees (offset 0).
//   Spatial Timeline  : A + N tranches decalees dans l'espace.
//
// Le panneau ne modifie aucun asset : il ne fait que regler des composants.

using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Temporal Lab Panel")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatTemporalLabPanel : MonoBehaviour
    {
        public enum LabMode
        {
            SingleActor = 0,
            IndependentActors = 1,
            TemporalEcho = 2,
            SpatialTimeline = 3,
        }

        [Header("References")]
        public SplatTemporalActor actorA;
        public SplatTemporalActor actorB;
        public SplatTemporalEcho echo;
        public Transform roomRoot;
        public SplatFXOrbitCamera orbitCamera;
        public SplatTemporalPerfProbe probe;
        public Transform echoSpace;

        [Header("Mise en scene")]
        [Tooltip("Position monde de reference de A (mode Single / A-B). Serialisee : un rechargement de " +
                 "domaine ou une reconstruction de scene ne peut pas la remettre a zero par accident.")]
        public Vector3 basePositionA = new Vector3(3.42f, -0.19f, 3.39f);
        [Tooltip("Position monde de reference de B.")]
        public Vector3 basePositionB = new Vector3(4.32f, -0.19f, 3.39f);
        [Tooltip("Si faux, les positions de reference ci-dessus sont ignorees au profit de la position " +
                 "courante des acteurs a l'activation.")]
        public bool useExplicitBasePositions = true;
        [Tooltip("Ecart lateral entre A et B en mode Independent Actors (m).")]
        public float sideBySide = 0.9f;
        [Tooltip("Decalage par tranche en mode Spatial Timeline (m).")]
        public Vector3 spatialStep = new Vector3(0.35f, 0f, 0f);

        [Header("Interface")]
        public bool showPanel = true;
        public Rect panelRect = new Rect(10f, 10f, 430f, 0f);
        [Range(0.7f, 2f)] public float uiScale = 1f;

        [Header("Etat")]
        public LabMode mode = LabMode.SingleActor;
        [Range(0.1f, 2f)] public float speed = 1f;
        public bool roomVisible = false;
        public float timeA = 0.2f;
        public float timeB = 0.8f;
        public bool playingA = true;
        public bool playingB = false;
        [Range(0f, 1f)] public float opacityB = 1f;

        Vector3 _baseA, _baseB;
        Vector2 _scroll;
        bool _frozen;
        static GUIStyle s_Title, s_Section;
        float _fps, _frameMs, _lastRealtime;

        static readonly float[] Speeds = { 0.1f, 0.25f, 0.5f, 1f, 2f };

        // ------------------------------------------------------------------ cycle de vie

        void OnEnable()
        {
            if (echo == null) echo = GetComponentInChildren<SplatTemporalEcho>(true);
            if (probe == null) probe = GetComponentInChildren<SplatTemporalPerfProbe>(true);
            if (actorA == null && echo != null) actorA = echo.source;
            // Les positions de reference sont serialisees (voir useExplicitBasePositions) : les relire
            // ici depuis la scene ecraserait la valeur voulue par la position courante, qui peut etre
            // celle d'un acteur deplace par un test.
            if (!useExplicitBasePositions)
            {
                if (actorA != null) basePositionA = actorA.transform.position;
                if (actorB != null) basePositionB = actorB.transform.position;
            }
            _baseA = basePositionA;
            _baseB = basePositionB;
            if (roomRoot == null)
            {
                var go = GameObject.Find("StaticRoomRoot");
                if (go != null) roomRoot = go.transform;
            }
            _lastRealtime = Time.realtimeSinceStartup;
            ApplyMode(mode);
            SetRoomVisible(roomVisible);
        }

        void Update()
        {
            if (actorA == null) return;

            float now = Time.realtimeSinceStartup;
            float dt = Mathf.Clamp(now - _lastRealtime, 0f, 0.2f);
            _lastRealtime = now;
            if (Application.isPlaying && dt > 1e-5f)
            {
                _frameMs = Mathf.Lerp(_frameMs, dt * 1000f, 0.1f);
                _fps = Mathf.Lerp(_fps, 1f / dt, 0.1f);
            }

            // Le panneau est la source de verite des deux horloges : il pousse l'etat
            // chaque image, ce qui evite toute derive entre l'affichage et le rendu.
            if (Application.isPlaying)
            {
                timeA = actorA.time;
                if (actorB != null && actorB.gameObject.activeSelf) timeB = actorB.time;
            }
            else
            {
                // Edition : pas d'avance automatique, les sliders pilotent l'instant.
                actorA.SetTime(timeA);
                if (actorB != null && actorB.gameObject.activeSelf) actorB.SetTime(timeB);
            }
        }

        // ------------------------------------------------------------------ API (boutons et script)

        public void SetMode(LabMode m)
        {
            mode = m;
            ApplyMode(m);
        }

        public void SetMode(int m) => SetMode((LabMode)Mathf.Clamp(m, 0, 3));

        void ApplyMode(LabMode m)
        {
            if (actorA == null) return;
            bool needB = m == LabMode.IndependentActors;
            bool needEcho = m == LabMode.TemporalEcho || m == LabMode.SpatialTimeline;

            actorA.gameObject.SetActive(true);
            actorA.transform.position = _baseA;
            actorA.renderOrder = 1;

            if (actorB != null)
            {
                actorB.gameObject.SetActive(needB);
                if (needB)
                {
                    actorB.transform.position = _baseA + new Vector3(sideBySide, 0f, 0f);
                    actorB.opacityScale = opacityB;
                    actorB.renderOrder = 1;
                    actorB.time = timeB;
                    actorB.playing = false;
                    actorB.Push();
                }
            }

            if (echo != null)
            {
                echo.source = actorA;
                echo.echoEnabled = needEcho;
                echo.spatialOffset = m == LabMode.SpatialTimeline ? spatialStep : Vector3.zero;
                if (!needEcho) echo.Rebuild();
                else echo.Rebuild();
            }

            _frozen = false;
        }

        public void SetTimeA(float t)
        {
            timeA = Mathf.Clamp01(t);
            if (actorA != null) { actorA.time = timeA; actorA.Push(); }
        }

        public void SetTimeB(float t)
        {
            timeB = Mathf.Clamp01(t);
            if (actorB != null) { actorB.time = timeB; actorB.Push(); }
        }

        public void SetPlayingA(bool p)
        {
            playingA = p;
            if (actorA != null) actorA.playing = p;
        }

        public void SetPlayingB(bool p)
        {
            playingB = p;
            if (actorB != null) actorB.playing = p;
        }

        public void SetSpeed(float s)
        {
            speed = Mathf.Max(0f, s);
            if (actorA != null) actorA.speed = speed;
            if (actorB != null) actorB.speed = speed;
        }

        public void SetReverse(bool r)
        {
            if (actorA != null) actorA.reverse = r;
            if (actorB != null) actorB.reverse = r;
        }

        public void SetLoop(bool loop)
        {
            var m = loop ? SplatTemporalActor.LoopMode.Loop : SplatTemporalActor.LoopMode.Clamp;
            if (actorA != null) actorA.loopMode = m;
            if (actorB != null) actorB.loopMode = m;
        }

        public void SetRoomVisible(bool visible)
        {
            roomVisible = visible;
            if (roomRoot != null) roomRoot.gameObject.SetActive(visible);
        }

        public void ResetAll()
        {
            if (echo != null && echo.echoEnabled) { echo.echoEnabled = false; echo.Rebuild(); }
            SetRoomVisible(false);
            if (actorB != null) actorB.gameObject.SetActive(false);
            speed = 1f;
            SetSpeed(1f);
            SetReverse(false);
            SetLoop(true);
            timeA = 0.2f; timeB = 0.8f;
            SetTimeA(timeA);
            SetTimeB(timeB);
            if (actorA != null)
            {
                actorA.opacityScale = 1f;
                actorA.tint = Color.white;
                actorA.transform.position = _baseA;
                actorA.time = timeA;
                actorA.playing = true;
                actorA.speed = 1f;
                actorA.Push();
            }
            _frozen = false;
            mode = LabMode.SingleActor;
        }

        /// <summary>Fige tout : acteurs et tranches restent sur leur instant courant.</summary>
        public void FreezeAll()
        {
            _frozen = true;
            if (actorA != null) { actorA.playing = false; actorA.time = timeA; actorA.Push(); }
            if (actorB != null) { actorB.playing = false; actorB.time = timeB; actorB.Push(); }
            if (echo != null) echo.FreezeAll();
            playingA = false;
        }

        public void UnfreezeAll()
        {
            _frozen = false;
            if (actorA != null) actorA.playing = playingA;
        }

        public void SetEchoCount(int n)
        {
            if (echo == null) return;
            echo.echoCount = Mathf.Clamp(n, 0, 4);
            echo.echoEnabled = echo.echoCount > 0;
            echo.Rebuild();
        }

        public void SetEchoInterval(float v)
        {
            if (echo == null) return;
            echo.interval = Mathf.Clamp(v, 0.002f, 0.25f);
            if (echo.echoEnabled) echo.Rebuild();
        }

        public void SetOpacityDecay(float v)
        {
            if (echo == null) return;
            echo.opacityDecay = Mathf.Clamp(v, 0.05f, 1f);
        }

        public void SetSpatialOffset(Vector3 offset)
        {
            if (echo == null) return;
            echo.spatialOffset = offset;
            for (int i = 0; i < echo.ActiveSliceCount; ++i)
            {
                var s = echo.SliceAt(i);
                if (s != null) s.transform.position = echo.source.transform.position + offset * (i + 1);
            }
        }

        /// <summary>Nombre total d'instances temporelles affichees (A + B + tranches).</summary>
        public int InstanceCount
        {
            get
            {
                int n = actorA != null && actorA.gameObject.activeSelf ? 1 : 0;
                n += actorB != null && actorB.gameObject.activeSelf ? 1 : 0;
                n += echo != null && echo.echoEnabled ? echo.ActiveSliceCount : 0;
                return n;
            }
        }

        // ------------------------------------------------------------------ UI

        void OnGUI()
        {
            if (!showPanel)
            {
                SplatFXHand.PointerOverUI = false;
                if (GUI.Button(new Rect(8f, 8f, 104f, 24f), "Panneau")) showPanel = true;
                return;
            }

            float scale = Mathf.Max(0.1f, uiScale);
            float w = panelRect.width;
            float h = Mathf.Min(Screen.height / scale - 16f, 900f);
            var area = new Rect(panelRect.x, panelRect.y, w, h);

            SplatFXHand.PointerOverUI = area.Contains(Event.current.mousePosition);

            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            EnsureStyles();

            GUILayout.BeginArea(new Rect(area.x / scale, area.y / scale, area.width / scale, area.height / scale), GUI.skin.box);
            _scroll = GUILayout.BeginScrollView(_scroll, false, false, GUILayout.Width(w / scale - 12f));

            GUILayout.Label("4DGS Temporal Lab", s_Title);
            GUILayout.Label("Une instance = un Gaussian4DSplatRenderer + une horloge.", GUI.skin.label);

            SectionModes();
            SectionPlayback();
            SectionIndependent();
            SectionEcho();
            SectionScene();
            SectionReadout();

            GUILayout.Space(6f);
            if (GUILayout.Button("Reset", GUILayout.Height(26f))) ResetAll();

            GUILayout.EndScrollView();
            GUILayout.EndArea();
            GUI.matrix = Matrix4x4.identity;
        }

        static void EnsureStyles()
        {
            if (s_Title != null) return;
            s_Title = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold };
            s_Section = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold };
        }

        void SectionModes()
        {
            GUILayout.Label("Mode", s_Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(mode == LabMode.SingleActor ? "> Single" : "Single", GUILayout.Height(24f))) SetMode(LabMode.SingleActor);
            if (GUILayout.Button(mode == LabMode.IndependentActors ? "> A/B" : "A/B", GUILayout.Height(24f))) SetMode(LabMode.IndependentActors);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(mode == LabMode.TemporalEcho ? "> Echo" : "Echo", GUILayout.Height(24f))) SetMode(LabMode.TemporalEcho);
            if (GUILayout.Button(mode == LabMode.SpatialTimeline ? "> Timeline" : "Timeline", GUILayout.Height(24f))) SetMode(LabMode.SpatialTimeline);
            GUILayout.EndHorizontal();
            GUILayout.Label("instances affichees = " + InstanceCount);
        }

        void SectionPlayback()
        {
            GUILayout.Label("Playback (A)", s_Section);
            if (!Application.isPlaying)
                GUILayout.Label("Edition : la lecture continue exige Play Mode. Ici on regle l'instant a la main\n" +
                                "(la pose est exacte, mais rien n'avance tout seul).");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Application.isPlaying ? (playingA ? "Pause" : "Play") : "Play (Play Mode)",
                                 GUILayout.Width(120f), GUILayout.Height(24f)))
            {
                SetPlayingA(!playingA);
                _frozen = false;
            }
            if (GUILayout.Button("Reset t", GUILayout.Width(70f), GUILayout.Height(24f))) { timeA = 0f; SetTimeA(0f); }
            if (GUILayout.Button(actorA != null && actorA.reverse ? "Sens: inverse" : "Sens: direct", GUILayout.Height(24f)))
                SetReverse(actorA == null || !actorA.reverse);
            GUILayout.EndHorizontal();

            float t = GUILayout.HorizontalSlider(timeA, 0f, 1f);
            if (Mathf.Abs(t - timeA) > 1e-5f)
            {
                _frozen = true;
                SetPlayingA(false);
                SetTimeA(t);
            }
            GUILayout.Label($"t = {timeA:0.0000}   image {timeA * Mathf.Max((actorA != null ? actorA.frameCount : 121) - 1, 1):0.0}");

            GUILayout.Label("Vitesse", s_Section);
            GUILayout.BeginHorizontal();
            foreach (float s in Speeds)
                if (GUILayout.Button(Mathf.Approximately(speed, s) ? "> " + s + "x" : s + "x", GUILayout.Height(22f)))
                    SetSpeed(s);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(actorA != null && actorA.loopMode == SplatTemporalActor.LoopMode.Loop ? "> Loop" : "Loop", GUILayout.Height(22f))) SetLoop(true);
            if (GUILayout.Button(actorA != null && actorA.loopMode == SplatTemporalActor.LoopMode.Clamp ? "> Clamp" : "Clamp", GUILayout.Height(22f))) SetLoop(false);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Freeze Snapshot", GUILayout.Height(26f))) { if (_frozen) UnfreezeAll(); else FreezeAll(); }
            GUILayout.Label(_frozen ? "FIGE" : "actif", GUILayout.Width(50f));
            GUILayout.EndHorizontal();
            GUILayout.Label(_frozen
                ? "Toutes les instances sont figees : on peut orbiter librement."
                : "Freeze fige A/B et toutes les tranches sur leur instant courant.");
        }

        void SectionIndependent()
        {
            GUILayout.Label("Instances independantes A / B", s_Section);
            if (actorB == null) { GUILayout.Label("(pas d'acteur B)"); return; }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(playingB ? "B: Pause" : "B: Play", GUILayout.Height(24f))) SetPlayingB(!playingB);
            GUILayout.Label("t B = " + timeB.ToString("0.0000"), GUILayout.Height(24f));
            GUILayout.EndHorizontal();
            float tb = GUILayout.HorizontalSlider(timeB, 0f, 1f);
            if (Mathf.Abs(tb - timeB) > 1e-5f) { SetPlayingB(false); SetTimeB(tb); }

            float ob = GUILayout.HorizontalSlider(opacityB, 0f, 1f);
            if (Mathf.Abs(ob - opacityB) > 1e-5f)
            {
                opacityB = ob;
                if (actorB != null) { actorB.opacityScale = Mathf.Max(0.0f, ob); actorB.Push(); }
            }
            GUILayout.Label("opacite B = " + opacityB.ToString("0.00"));

            float sbs = GUILayout.HorizontalSlider(sideBySide, 0f, 2.5f);
            if (Mathf.Abs(sbs - sideBySide) > 1e-5f)
            {
                sideBySide = sbs;
                if (actorB != null && actorB.gameObject.activeSelf)
                    actorB.transform.position = _baseA + new Vector3(sideBySide, 0f, 0f);
            }
            GUILayout.Label("ecart lateral = " + sideBySide.ToString("0.00") + " m");
        }

        void SectionEcho()
        {
            GUILayout.Label("Temporal Echo", s_Section);
            if (echo == null) { GUILayout.Label("(pas de SplatTemporalEcho)"); return; }

            GUILayout.BeginHorizontal();
            for (int n = 0; n <= 4; ++n)
                if (GUILayout.Button(echo.echoEnabled && echo.echoCount == n ? "[" + n + "]" : n.ToString(), GUILayout.Height(22f)))
                    SetEchoCount(n);
            GUILayout.EndHorizontal();
            GUILayout.Label("tranches actives = " + echo.ActiveSliceCount);

            float iv = GUILayout.HorizontalSlider(echo.interval, 0.002f, 0.25f);
            if (Mathf.Abs(iv - echo.interval) > 1e-6f) SetEchoInterval(iv);
            GUILayout.Label($"Echo Interval = {echo.interval:0.0000}  ({echo.interval * Mathf.Max((actorA != null ? actorA.frameCount : 121) - 1, 1):0.0} images)");

            float dec = GUILayout.HorizontalSlider(echo.opacityDecay, 0.05f, 1f);
            if (Mathf.Abs(dec - echo.opacityDecay) > 1e-5f) SetOpacityDecay(dec);
            GUILayout.Label("Opacity Decay = " + echo.opacityDecay.ToString("0.00"));

            GUILayout.BeginHorizontal();
            echo.applyTint = GUILayout.Toggle(echo.applyTint, echo.applyTint ? "Tint" : "Original Color", GUILayout.Width(140f), GUILayout.Height(22f));
            GUILayout.Label("couleur", GUILayout.Width(60f));
            echo.tint = RGBRow(echo.tint);
            GUILayout.EndHorizontal();

            GUILayout.Label("Spatial Offset (" + echo.spatialOffset.x.ToString("0.00") + ", "
                            + echo.spatialOffset.y.ToString("0.00") + ", " + echo.spatialOffset.z.ToString("0.00") + ")");
            float ox = GUILayout.HorizontalSlider(echo.spatialOffset.x, -1f, 1f);
            if (Mathf.Abs(ox - echo.spatialOffset.x) > 1e-5f)
                SetSpatialOffset(new Vector3(ox, echo.spatialOffset.y, echo.spatialOffset.z));
            float oz = GUILayout.HorizontalSlider(echo.spatialOffset.z, -1f, 1f);
            if (Mathf.Abs(oz - echo.spatialOffset.z) > 1e-5f)
                SetSpatialOffset(new Vector3(echo.spatialOffset.x, echo.spatialOffset.y, oz));

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Offset 0 (superposition)", GUILayout.Height(22f))) SetSpatialOffset(Vector3.zero);
            if (GUILayout.Button("Step " + spatialStep.x.ToString("0.00") + " m", GUILayout.Height(22f))) SetSpatialOffset(spatialStep);
            GUILayout.EndHorizontal();

            echo.boundaryMode = (SplatTemporalEcho.BoundaryMode)GUILayout.Toolbar(
                (int)echo.boundaryMode, new[] { "Loop Boundary", "Clamp Boundary" }, GUILayout.Height(22f));
        }

        static Color RGBRow(Color c)
        {
            GUILayout.BeginHorizontal();
            c.r = GUILayout.HorizontalSlider(c.r, 0f, 1f, GUILayout.Width(46f));
            c.g = GUILayout.HorizontalSlider(c.g, 0f, 1f, GUILayout.Width(46f));
            c.b = GUILayout.HorizontalSlider(c.b, 0f, 1f, GUILayout.Width(46f));
            GUILayout.EndHorizontal();
            return c;
        }

        void SectionScene()
        {
            GUILayout.Label("Scene", s_Section);
            bool wantRoom = GUILayout.Toggle(roomVisible, roomVisible ? "Show Room: ON" : "Show Room: OFF", GUILayout.Height(24f));
            if (wantRoom != roomVisible) SetRoomVisible(wantRoom);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Cadrer A", GUILayout.Height(22f)) && actorA != null)
                Frame(actorA.transform.position + Vector3.up * 1.0f, 2.8f, 35f, 8f);
            if (GUILayout.Button("Vue de face", GUILayout.Height(22f)) && actorA != null)
                Frame(actorA.transform.position + Vector3.up * 1.0f, 2.8f, 0f, 10f);
            GUILayout.EndHorizontal();

            if (GUILayout.Button("Cadrer A+B", GUILayout.Height(22f)) && actorA != null)
                Frame(actorA.transform.position + Vector3.up * 1.0f + new Vector3(sideBySide * 0.5f, 0f, 0f),
                      Mathf.Max(2.8f, sideBySide * 1.6f + 1.6f), 35f, 8f);
        }

        /// <summary>Cadrage scripte de la camera orbitale (aucune dependance a son etat interne).</summary>
        public void Frame(Vector3 worldPoint, float dist, float yaw, float pitch)
        {
            if (orbitCamera == null) return;
            orbitCamera.focus = null;
            orbitCamera.focusPoint = worldPoint;
            orbitCamera.distance = Mathf.Clamp(dist, orbitCamera.minDistance, orbitCamera.maxDistance);
            orbitCamera.yaw = yaw;
            orbitCamera.pitch = pitch;
            orbitCamera.ApplyNow();
        }

        void SectionReadout()
        {
            GUILayout.Label("Mesures", s_Section);
            if (probe != null)
            {
                probe.RefreshMemory();
                GUILayout.Label($"GPU {probe.GpuFrameMs:0.000} ms   CPU {probe.CpuFrameMs:0.000} ms   ({(probe.GpuFrameMs < 0 ? "Play Mode requis" : probe.Samples + " frames")})");
                GUILayout.Label($"wall {probe.WallClockMs:0.000} ms   instances {probe.ActiveActorCount}   splats {probe.VisibleSplatCount}");
                GUILayout.Label($"asset {probe.AssetBytesMB:0.0} MB   work {probe.WorkBytesMB:0.0} MB   temporal {probe.TemporalBytesMB:0.0} MB");
                GUILayout.Label($"driver {probe.GraphicsMemoryMB:0.0} MB   partage = {probe.AssetBuffersShared}");
            }
            else GUILayout.Label("(pas de sonde)");

            if (actorA != null)
                GUILayout.Label($"A: t={actorA.time:0.000}  {(actorA.playing ? "play" : "pause")}  {actorA.speed:0.##}x  {(actorA.reverse ? "arriere" : "avant")}  cutoff={actorA.temporalCutoff:0.00}");
            if (actorB != null && actorB.gameObject.activeSelf)
                GUILayout.Label($"B: t={actorB.time:0.000}  {(actorB.playing ? "play" : "pause")}  opacite={actorB.opacityScale:0.00}");
            GUILayout.Label($"fps {_fps:0.0}  frame {_frameMs:0.0} ms");
        }
    }
}
