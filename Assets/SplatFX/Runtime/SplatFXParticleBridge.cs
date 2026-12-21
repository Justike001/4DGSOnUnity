// SplatFX - Pont Gaussian -> Particules independantes (Phase 3.5)
//
// ARCHITECTURE
//
//   1. SNAPSHOT (dans le hook de rendu, donc dans le CommandBuffer de la passe)
//      lit _SplatPosDisplaced + _SplatViewData de l'instant courant et ecrit les
//      gaussiennes vivantes dans un buffer dedie (_snapshot). Aucun readback CPU.
//   2. EMISSION (une seule fois, sur action utilisateur)
//      copie le snapshot dans le buffer de particules et leur donne une vitesse
//      initiale. A partir de cet instant les particules n'ont plus AUCUN lien avec
//      les gaussiennes : ni position, ni fenetre temporelle, ni couleur.
//   3. SIMULATION (par image, ComputeShader immédiat)
//      integration analytique : vent, gravite, trainee, turbulence, ou attraction
//      vers la main, ou reassemblage vers la position d'origine.
//   4. RENDU
//      Graphics.RenderPrimitives : 6 sommets x N instances, shader additif.
//      Pas de GameObject, pas de Mesh, pas de tri a maintenir.
//
// POURQUOI CECI RESOUT LE PROBLEME DE LA FENETRE TEMPORCELLE
// Le modele reel de l'asset (verifie dans les donnees, voir le rapport) donne a
// chaque gaussienne une duree de vie d'environ 0.0092 s, soit ~1.1 image sur les
// 121 de la sequence, avec des bornes w0/w1 inertes (+/-1e30). Un effet qui relit
// les gaussiennes a chaque image ne peut donc pas sortir de la fenetre : les
// particules disparaissent en ~2 images. Ici les particules sont figees au moment
// de l'emission et ne sont plus jamais relues.

using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Particle Bridge")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatFXParticleBridge : MonoBehaviour
    {
        public enum SimMode
        {
            /// <summary>E5 : liberation — vent, gravite, trainee, turbulence.</summary>
            Liberate = 0,
            /// <summary>E4 : extraction — les particules sont attirees vers la main.</summary>
            Extract = 1,
            /// <summary>E6 : reassemblage — retour vers la position d'origine.</summary>
            Reassemble = 2,
            /// <summary>
            /// Phase 4.3 : transition carte vidéo -> 4DGS. Les particules naissent sur la
            /// carte (couleur + position) et convergent en courbe vers le snapshot 4DGS.
            /// </summary>
            CardConverge = 3,
        }

        public enum ColorMode { Original = 0, Tint = 1 }

        /// <summary>Mode de rendu des particules (un seul pass, melange pre-multiplie).</summary>
        public enum RenderMode
        {
            /// <summary>Couleur unie a fort contraste : diagnostic de geometrie/position.</summary>
            DebugSolid = 0,
            /// <summary>RGB d'origine, alpha pre-multiplie. DEPENDANT DE L'ORDRE (pas de tri).</summary>
            OriginalColor = 1,
            /// <summary>Additif, insensible a l'ordre. Couleur teintee.</summary>
            Emissive = 2,
        }

        public enum EmissionMode
        {
            /// <summary>Une rafale par appui sur Emit.</summary>
            Burst = 0,
            /// <summary>Emission continue a partir du meme snapshot capture.</summary>
            Continuous = 1,
        }

        [Header("Cible")]
        [Tooltip("Renderer 4DGS dont on capture les gaussiennes.")]
        public Gaussian4DSplatRenderer target;

        [Header("Particules")]
        [Tooltip("Nombre de particules vise. Aligne sur les paliers demandes.")]
        public int particleCount = 10000;

        [Min(0.001f)]
        [Tooltip("Rayon monde d'une particule (m).")]
        public float particleSize = 0.012f;

        public ColorMode colorMode = ColorMode.Original;
        public Color tint = new Color(0.55f, 0.85f, 1f, 1f);

        [Header("Rendu")]
        public RenderMode renderMode = RenderMode.Emissive;

        [Range(0f, 1f)]
        [Tooltip("Opacite globale des particules (multiplie l'alpha).")]
        public float particleOpacity = 1f;

        [Tooltip("Couleur du mode Debug Solid.")]
        public Color debugColor = new Color(1f, 0.15f, 0.75f, 1f);

        [Header("Emission continue")]
        public EmissionMode emissionMode = EmissionMode.Burst;
        [Min(0f)] public float emissionRate = 1000f;

        [Tooltip("Suspend la simulation des particules (la timeline 4D continue).")]
        public bool particlesPaused = false;

        [Range(0f, 4f)]
        [Tooltip("Gain d'alpha global des particules.")]
        public float alphaGain = 1f;

        [Header("Simulation")]
        public SimMode simMode = SimMode.Liberate;

        [Tooltip("Vent (m/s).")]
        public Vector3 wind = new Vector3(0.45f, 0.05f, 0f);

        [Range(0f, 10f)] public float gravity = 0.35f;
        [Range(0f, 5f)] public float drag = 0.9f;
        [Range(0f, 3f)] public float turbulence = 0.35f;
        [Range(0f, 40f)] public float attract = 6f;
        [Range(0.05f, 10f)] public float lifetime = 4f;
        [Range(0.1f, 20f)] public float reassembleRate = 2.5f;

        [Header("Interaction")]
        [Tooltip("Main virtuelle (origine d'attraction pour Extract).")]
        public Transform hand;
        [Range(0.05f, 5f)] public float handRadius = 0.8f;

        [Header("Card -> 4DGS (Phase 4.3)")]
        [Tooltip("Durée du vol d'une particule, de la carte jusqu'à sa cible 4DGS (s).")]
        [Min(0.05f)] public float flightDuration = 1.25f;
        [Tooltip("Décalage de départ maximal entre particules (s).")]
        [Range(0f, 2f)] public float flightDelay = 0.35f;
        [Tooltip("Hauteur de l'arc parcouru au milieu du vol (m).")]
        [Range(0f, 3f)] public float arcHeight = 0.45f;
        [Tooltip("Étalement latéral des trajectoires (m).")]
        [Range(0f, 3f)] public float swirl = 0.35f;
        [Tooltip("Dispersion initiale autour de la surface de la carte (m).")]
        [Range(0f, 0.2f)] public float cardScatter = 0.02f;
        [Tooltip("Temps écoulé depuis le spawn des particules de la transition (s, écrit par le bridge).")]
        public float transitionTime;

        [Header("Album extraction")]
        [Tooltip("Lift video colours into a stream or a held portrait, then settle at the 4DGS targets.")]
        public bool extractMode;
        // Calibrated to the current clip's subject in the actor's local space.
        static readonly Vector3 PortraitPivot = new Vector3(0,1.20f,-.27f);
        public Vector3 PortraitCenter => target.transform.TransformPoint(PortraitPivot);
        [NonSerialized] public Vector2 extractOrigin = new Vector2(.5f,.5f);
        [NonSerialized] public bool holdPortrait;
        float portraitWeight;
        public float PortraitWeight => portraitWeight;
        ComputeShader portraitShader;
        int portraitKernel = -1;
        static readonly int kPortraitTiming = Shader.PropertyToID("_PortraitTiming");
        public bool LocalReveal => extractMode && TransitionActive && _frozenFrame &&
                                   portraitShader && portraitKernel >= 0;
        public Vector3 extractGatherPoint;
        [Min(0.05f)] public float extractStagger = 0.32f;
        [Min(0.05f)] public float extractMove = 0.55f;
        [Min(0.05f)] public float flyStart = 1.15f;
        [Min(0.05f)] public float flyMove = 0.95f;
        [Min(0.02f)] public float gatherRadius = 0.16f;
        [Range(0f, 1f)] [Tooltip("0 = video pixel colour, 1 = 4DGS snapshot character palette.")]
        public float characterColorMix = 1f;

        // ---------------------------------------------------------------- etat

        [StructLayout(LayoutKind.Sequential)]
        struct ParticleData
        {
            public Vector3 pos; public float size;
            public Vector3 vel; public float life;
            public Vector3 target; public float lifeMax;
            public Vector3 rgb; public float seed;
        }

        /// <summary>Échantillon de la carte : position monde + couleur. Rempli par le code appelant.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct CardSample
        {
            public Vector3 position;
            public Color color;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CardSampleGpu
        {
            public Vector4 pos;
            public Vector4 rgb;
        }

        bool _hasSnapshot;
        float _emitAccum;
        uint _spawnSeed = 12345u;

        const int kSnapshotStride = 32;   // float3 pos, float alpha, float3 rgb, uint id
        const int kParticleStride = 64;   // 4 x float4
        const int kCardSampleStride = 32; // 2 x float4

        GraphicsBuffer _snapshot;
        GraphicsBuffer _snapshotCounters;
        GraphicsBuffer _sampleCounter;
        GraphicsBuffer _particles;
        GraphicsBuffer _cardSamples;
        ComputeShader _snapshotCs;
        ComputeShader _simCs;
        Material _mat;

        int _kResetSnap = -1, _kCountAlive = -1, _kSample = -1;
        int _kSpawn = -1, _kSpawnFromCard = -1, _kSimulate = -1, _kKillAll = -1;

        bool _subscribed;
        bool _emitPending;          // snapshot arme (comptage au prochain rendu)
        bool _cardSpawnPending;     // l'emission armee est une transition carte -> 4DGS
        int _pendingCardSamples;
        Texture _frozenFrame;
        Matrix4x4 _faceToWorld;
        Vector4 _frameCrop;
        public Shader particleShader;
        Vector3 _pendingCardCenter;
        Vector3 _pendingCardNormal = Vector3.back;
        float _pendingCardScatter = 0.02f;
        GraphicsBuffer _lastViewData, _lastPosDisplaced;
        int _lastSplatCount;
        Matrix4x4 _lastO2W, _pendingCountO2W;
        bool _snapshotDispatched;   // snapshot deja envoye, on peut spawner
        int _ringCursor;

        public int ActiveParticleCount { get; private set; }
        public int SnapshotCapacity => particleCount;
        /// <summary>Temps propre de la simulation de particules (independant de la timeline 4D).</summary>
        public float SimTime => _simTime;
        public bool HasSnapshot => _hasSnapshot;
        /// <summary>Vrai entre le spawn réussi d'une transition carte et son Clear().</summary>
        public bool TransitionActive { get; private set; }
        /// <summary>Diagnostic : dernier nombre de gaussiennes vivantes lu dans le snapshot.</summary>
        public int LastSnapshotAlive { get; private set; }
        /// <summary>Diagnostic : dernier nombre de particules réellement créées par la transition carte.</summary>
        public int LastCardSpawnCount { get; private set; }
        /// <summary>Diagnostic : vrai si la dernière transition carte a réussi à spawner.</summary>
        public bool LastCardSpawnSucceeded { get; private set; }

        static readonly int kSnapshot = Shader.PropertyToID("_Snapshot");
        static readonly int kSnapshotCounters = Shader.PropertyToID("_SnapshotCounters");
        static readonly int kCardSamples = Shader.PropertyToID("_CardSamples");
        static readonly int kParticles = Shader.PropertyToID("_Particles");
        static readonly int kSplatViewData = Shader.PropertyToID("_SplatViewData");
        static readonly int kSplatPosDisplaced = Shader.PropertyToID("_SplatPosDisplaced");
        static readonly int kFXObjectToWorld = Shader.PropertyToID("_FXObjectToWorld");
        static readonly int kFXSplatCount = Shader.PropertyToID("_FXSplatCount");
        static readonly int kSnapshotCapacity = Shader.PropertyToID("_SnapshotCapacity");
        static readonly int kSampleRatio = Shader.PropertyToID("_SampleRatio");
        static readonly int kSampleCounter = Shader.PropertyToID("_SampleCounter");
        static readonly int kParticleCapacity = Shader.PropertyToID("_ParticleCapacity");
        static readonly int kSpawnCount = Shader.PropertyToID("_SpawnCount");
        static readonly int kSpawnCursor = Shader.PropertyToID("_SpawnCursor");
        static readonly int kSimDt = Shader.PropertyToID("_SimDt");
        static readonly int kSimMode = Shader.PropertyToID("_SimMode");
        static readonly int kSimTime = Shader.PropertyToID("_SimTime");
        static readonly int kWind = Shader.PropertyToID("_Wind");
        static readonly int kGravity = Shader.PropertyToID("_Gravity");
        static readonly int kDrag = Shader.PropertyToID("_Drag");
        static readonly int kTurbulence = Shader.PropertyToID("_Turbulence");
        static readonly int kAttract = Shader.PropertyToID("_Attract");
        static readonly int kHandPos = Shader.PropertyToID("_HandPos");
        static readonly int kHandRadius = Shader.PropertyToID("_HandRadius");
        static readonly int kReassembleRate = Shader.PropertyToID("_ReassembleRate");
        static readonly int kLifetime = Shader.PropertyToID("_Lifetime");
        static readonly int kParticleSize = Shader.PropertyToID("_ParticleSize");
        static readonly int kColorMode = Shader.PropertyToID("_ColorMode");
        static readonly int kTint = Shader.PropertyToID("_Tint");
        static readonly int kAlphaGain = Shader.PropertyToID("_AlphaGain");
        static readonly int kPixelScale = Shader.PropertyToID("_PixelScale");
        static readonly int kTargetSize = Shader.PropertyToID("_TargetSize");
        static readonly int kRenderMode = Shader.PropertyToID("_RenderMode");
        static readonly int kUseTint = Shader.PropertyToID("_UseTint");
        static readonly int kColorTint = Shader.PropertyToID("_ColorTint");
        static readonly int kDebugColor = Shader.PropertyToID("_DebugColor");
        static readonly int kOpacity = Shader.PropertyToID("_Opacity");
        static readonly int kSpawnSeed = Shader.PropertyToID("_SpawnSeed");
        static readonly int kCardCenter = Shader.PropertyToID("_CardCenter");
        static readonly int kCardNormal = Shader.PropertyToID("_CardNormal");
        static readonly int kCardScatter = Shader.PropertyToID("_CardScatter");
        static readonly int kTransitionTime = Shader.PropertyToID("_TransitionTime");
        static readonly int kFlightDuration = Shader.PropertyToID("_FlightDuration");
        static readonly int kFlightDelay = Shader.PropertyToID("_FlightDelay");
        static readonly int kArcHeight = Shader.PropertyToID("_ArcHeight");
        static readonly int kSwirl = Shader.PropertyToID("_Swirl");
        static readonly int kPeelOrigin = Shader.PropertyToID("_PeelOrigin");
        static readonly int kPortrait = Shader.PropertyToID("_Portrait");
        static readonly int kExtractMode = Shader.PropertyToID("_ExtractMode");
        static readonly int kGatherPoint = Shader.PropertyToID("_GatherPoint");
        static readonly int kExtractStagger = Shader.PropertyToID("_ExtractStagger");
        static readonly int kExtractMove = Shader.PropertyToID("_ExtractMove");
        static readonly int kFlyStart = Shader.PropertyToID("_FlyStart");
        static readonly int kFlyMove = Shader.PropertyToID("_FlyMove");
        static readonly int kGatherRadius = Shader.PropertyToID("_GatherRadius");
        static readonly int kCharacterColorMix = Shader.PropertyToID("_CharacterColorMix");
        static readonly int kExtract = Shader.PropertyToID("_Extract");

        float _simTime;

        Camera _activeCamera;

        // ---------------------------------------------------------------- cycle

        void OnEnable()
        {
            if (target == null) target = GetComponent<Gaussian4DSplatRenderer>();
            _snapshotCs = Resources.Load<ComputeShader>("SplatFXSnapshot");
            _simCs = Resources.Load<ComputeShader>("SplatFXParticleSim");
            portraitShader = Resources.Load<ComputeShader>("SplatFXPortrait");
            portraitKernel = FindK(portraitShader,"RevealPortrait");
            _kResetSnap = FindK(_snapshotCs, "CSResetSnapshot");
            _kCountAlive = FindK(_snapshotCs, "CSCountAlive");
            _kSample = FindK(_snapshotCs, "CSSampleSnapshot");
            _kSpawn = FindK(_simCs, "CSSpawnFromSnapshot");
            _kSpawnFromCard = FindK(_simCs, "CSSpawnFromCard");
            _kSimulate = FindK(_simCs, "CSKillAll") >= 0 ? FindK(_simCs, "CSSimulate") : -1;
            _kKillAll = FindK(_simCs, "CSKillAll");

            EnsureBuffers();
            EnsureMaterial();

            SplatFXHook.afterViewData4D += OnAfterViewData;
            _subscribed = true;
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        }

        void OnDisable()
        {
            if (_subscribed)
            {
                SplatFXHook.afterViewData4D -= OnAfterViewData;
                _subscribed = false;
            }
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            _activeCamera = null;
            ReleaseBuffers();
            if (_mat != null) { DestroyImmediate(_mat); _mat = null; }
        }

        void OnDestroy() => ReleaseBuffers();

        void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            // Phase 4.3: a URP camera stack fires beginCameraRendering for the overlay UI
            // camera too. RenderPrimitives batches submitted to that overlay camera are not
            // visible in the base camera, so only base (non-overlay) cameras become the
            // particle render target. Camera.main remains the fallback in DrawParticles().
            if (cam == null) return;
            var camData = cam.GetUniversalAdditionalCameraData();
            if (camData != null && camData.renderType == CameraRenderType.Overlay) return;
            _activeCamera = cam;
        }

        static Camera ResolveBaseCamera(Camera candidate)
        {
            if (candidate != null)
            {
                var d = candidate.GetUniversalAdditionalCameraData();
                if (d == null || d.renderType != CameraRenderType.Overlay) return candidate;
            }
            if (Camera.main != null)
            {
                var d = Camera.main.GetUniversalAdditionalCameraData();
                if (d == null || d.renderType != CameraRenderType.Overlay) return Camera.main;
            }
            return null;
        }

        static int FindK(ComputeShader cs, string n) =>
            cs != null && cs.HasKernel(n) ? cs.FindKernel(n) : -1;

        void EnsureBuffers()
        {
            // CRITIQUE : la capacite doit suivre particleCount. La version precedente
            // ne creait les buffers qu'une fois, donc changer particleCount (ou un
            // preset comme T3 a 2000) laissait la capacite figee et tout le reste
            // etait borne par elle : impossible d'avoir plus de particules ensuite.
            int cap = Mathf.Clamp(particleCount, 256, 100000);
            if (_particles != null && _particles.count == cap && _snapshot != null && _snapshot.count == cap)
                return;

            ReleaseBuffers();
            _snapshot = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, kSnapshotStride)
                { name = "SplatFXSnapshot" };
            _snapshotCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(uint))
                { name = "SplatFXSnapshotCounters" };
            _sampleCounter = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                { name = "SplatFXSampleCounter" };
            _particles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, kParticleStride)
                { name = "SplatFXParticles" };
            _cardSamples = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, kCardSampleStride)
                { name = "SplatFXCardSamples" };
            if (_mat != null) _mat.SetBuffer(kParticles, _particles);
            ActiveParticleCount = 0;
            _hasSnapshot = false;
            TransitionActive = false;
            transitionTime = 0f;
            _cardSpawnPending = false;
            _pendingCardSamples = 0;
            _ringCursor = 0;
        }

        void ReleaseBuffers()
        {
            _snapshot?.Dispose(); _snapshot = null;
            _snapshotCounters?.Dispose(); _snapshotCounters = null;
            _sampleCounter?.Dispose(); _sampleCounter = null;
            _particles?.Dispose(); _particles = null;
            _cardSamples?.Dispose(); _cardSamples = null;
        }

        void EnsureMaterial()
        {
            if (_mat != null) return;
            var sh = particleShader != null ? particleShader : Shader.Find("SplatFX/ParticleDraw");
            if (sh == null) { Debug.LogWarning("SplatFX: shader SplatFX/ParticleDraw introuvable"); return; }
            _mat = new Material(sh) { name = "SplatFXParticleMat", hideFlags = HideFlags.HideAndDontSave };
            _mat.SetBuffer(kParticles, _particles);
        }

        // ---------------------------------------------------------------- API

        void EnsureKernels()
        {
            // Resolution paresseuse : si le shader n'etait pas encore compile au
            // moment de OnEnable (import, erreur de compilation passee), les index
            // vaudraient -1 pour toute la duree de vie du composant.
            if (_snapshotCs == null) _snapshotCs = Resources.Load<ComputeShader>("SplatFXSnapshot");
            if (_simCs == null) _simCs = Resources.Load<ComputeShader>("SplatFXParticleSim");
            if (_kResetSnap < 0) _kResetSnap = FindK(_snapshotCs, "CSResetSnapshot");
            if (_kCountAlive < 0) _kCountAlive = FindK(_snapshotCs, "CSCountAlive");
            if (_kSample < 0) _kSample = FindK(_snapshotCs, "CSSampleSnapshot");
            if (_kSpawn < 0) _kSpawn = FindK(_simCs, "CSSpawnFromSnapshot");
            if (_kSpawnFromCard < 0) _kSpawnFromCard = FindK(_simCs, "CSSpawnFromCard");
            if (_kSimulate < 0) _kSimulate = FindK(_simCs, "CSSimulate");
            if (_kKillAll < 0) _kKillAll = FindK(_simCs, "CSKillAll");
        }

        /// <summary>E5 : capture un snapshot et libere des particules independantes.</summary>
        public void Emit()
        {
            EnsureKernels();
            EnsureBuffers();
            _emitPending = true;
        }

        /// <summary>E4 : capture puis passe en mode attraction vers la main.</summary>
        public void Extract()
        {
            simMode = SimMode.Extract;
            Emit();
        }

        /// <summary>E6 : renvoie les particules vers leur position d'origine.</summary>
        public void Reassemble() => simMode = SimMode.Reassemble;

        /// <summary>
        /// Phase 4.3 : démarre une transition carte -> 4DGS. Le snapshot 4DGS est armé pour
        /// le prochain rendu ; dès qu'il est compté/échantillonné, les particules sont créées
        /// sur la carte avec les couleurs fournies, puis convergent vers les positions 4DGS.
        /// </summary>
        /// <param name="samples">Échantillons monde de la carte (position + couleur).</param>
        /// <param name="cardCenter">Centre monde de la carte (diagnostic / extensions futures).</param>
        /// <param name="cardNormal">Normale de la face visible de la carte (vers le lecteur).</param>
        /// <param name="count">Nombre de particules voulu. &lt;= 0 : utilise particleCount.</param>
        public bool BeginCardTransition(CardSample[] samples, Vector3 cardCenter, Vector3 cardNormal, int count = -1)
        {
            EnsureKernels();
            EnsureBuffers();
            EnsureMaterial();
            if (_particles == null || _cardSamples == null || _simCs == null || _kSpawnFromCard < 0)
            {
                Debug.LogError("[SplatFX] BeginCardTransition: buffers ou kernel CSSpawnFromCard indisponibles.");
                return false;
            }
            if (samples == null || samples.Length == 0)
            {
                Debug.LogError("[SplatFX] BeginCardTransition: aucun échantillon de carte.");
                return false;
            }

            Clear(); // annule toute transition/emission en cours, vide les particules

            int cap = _particles.count;
            int want = Mathf.Clamp(count > 0 ? count : particleCount, 1, cap);
            want = Mathf.Min(want, samples.Length);
            var gpu = new CardSampleGpu[want];
            for (int i = 0; i < want; i++)
            {
                Color c = samples[i].color;
                gpu[i] = new CardSampleGpu
                {
                    pos = new Vector4(samples[i].position.x, samples[i].position.y, samples[i].position.z, 1f),
                    rgb = new Vector4(c.r, c.g, c.b, 1f),
                };
            }
            _cardSamples.SetData(gpu, 0, 0, want);

            return QueueCard(want, cardCenter, cardNormal);
        }

        // Sample the frozen video on the GPU. No full-frame ReadPixels on headset.
        public bool BeginVideoTransition(SplatFXVideoCard card)
        {
            if (card == null) return false;
            Texture frame = card.ShowingVideo ? card.videoImage.texture : card.posterImage.texture;
            if (frame == null) return false;
            Rect crop = card.ShowingVideo ? card.sourceUvRect : new Rect(0, 0, 1, 1);
            RectTransform face = card.faceRect;
            Matrix4x4 toWorld = face.localToWorldMatrix * Matrix4x4.TRS(face.rect.min, Quaternion.identity,
                new Vector3(face.rect.width, face.rect.height, 1));
            return BeginVideoTransition(frame, new Vector4(crop.x, crop.y, crop.width, crop.height),
                toWorld, face.position, -face.forward);
        }

        // Same GPU stream, but described directly so any spatial surface (album pane,
        // frame or card) can dissolve into the 4DGS snapshot. crop is x/y/width/height.
        public bool BeginVideoTransition(Texture frame, Vector4 crop, Matrix4x4 faceToWorld,
            Vector3 cardCenter, Vector3 cardNormal)
        {
            EnsureKernels();
            EnsureBuffers();
            EnsureMaterial();
            if (_particles == null || _simCs == null || _kSpawnFromCard < 0 || _mat == null) return false;
            Clear();
            _frozenFrame = frame;
            if (_frozenFrame == null) return false;
            _frameCrop = crop;
            _faceToWorld = faceToWorld;
            return QueueCard(Mathf.Min(particleCount, _particles.count), cardCenter, cardNormal);
        }

        bool QueueCard(int want, Vector3 cardCenter, Vector3 cardNormal)
        {
            _pendingCardSamples = want;
            _pendingCardCenter = cardCenter;
            _pendingCardNormal = cardNormal.sqrMagnitude > 1e-8f ? cardNormal.normalized : Vector3.back;
            _pendingCardScatter = Mathf.Max(0f, cardScatter);
            simMode = SimMode.CardConverge;
            emissionMode = EmissionMode.Burst;
            particlesPaused = false;
            transitionTime = 0f;
            TransitionActive = false;
            LastSnapshotAlive = 0;
            LastCardSpawnCount = 0;
            LastCardSpawnSucceeded = false;
            _hasSnapshot = false;
            _emitPending = true;
            _snapshotDispatched = false;
            _cardSpawnPending = true;
            return true;
        }

        /// <summary>Vide toutes les particules.</summary>
        public void Clear()
        {
            holdPortrait = false;
            portraitWeight = 0;
            _frozenFrame = null;
            TransitionActive = false;
            transitionTime = 0f;
            _cardSpawnPending = false;
            _snapshotDispatched = false;
            _pendingCardSamples = 0;
            _emitPending = false;
            ActiveParticleCount = 0;
            _hasSnapshot = false;
            _emitAccum = 0f;

            if (_simCs == null || _kKillAll < 0 || _particles == null) return;
            // _Particles doit etre lie AVANT le dispatch, sinon Unity log
            // "Property (_Particles) at kernel index (2) is not set" et le kernel
            // ne fait rien (les particules ne seraient pas videes).
            _simCs.SetBuffer(_kKillAll, kParticles, _particles);
            _simCs.SetInt(kParticleCapacity, _particles.count);
            _simCs.Dispatch(_kKillAll, (_particles.count + 63) / 64, 1, 1);
        }

        // ---------------------------------------------------------------- hook

        void OnAfterViewData(CommandBuffer cmd, Gaussian4DSplatRenderer renderer,
            GraphicsBuffer viewData, GraphicsBuffer posDisplaced, int splatCount)
        {
            if (renderer != target) return;
            if (viewData == null || posDisplaced == null || splatCount <= 0) return;
            if (!_emitPending)
            {
                if (LocalReveal && transitionTime >= flyStart+flyMove-.10f)
                {
                    int n = Mathf.Min(splatCount, Mathf.Min(viewData.count,posDisplaced.count));
                    if(n<=0)return;
                    cmd.SetComputeBufferParam(portraitShader,portraitKernel,kSplatViewData,viewData);
                    cmd.SetComputeBufferParam(portraitShader,portraitKernel,kSplatPosDisplaced,posDisplaced);
                    cmd.SetComputeIntParam(portraitShader,kFXSplatCount,n);
                    cmd.SetComputeVectorParam(portraitShader,kPeelOrigin,new Vector4(extractOrigin.x,extractOrigin.y,0,0));
                    cmd.SetComputeVectorParam(portraitShader,kPortraitTiming,new Vector4(transitionTime,
                        extractStagger,flyStart+flyMove,Mathf.SmoothStep(0,1,portraitWeight)));
                    cmd.DispatchCompute(portraitShader,portraitKernel,(n+127)/128,1,1);
                }
                return;
            }
            if (_snapshotCs == null || _kSample < 0 || _snapshot == null) return;

            EnsureBuffers();
            int count = Mathf.Min(splatCount, Mathf.Min(viewData.count, posDisplaced.count));
            Matrix4x4 o2w = renderer.transform.localToWorldMatrix;
            int groups = (count + 63) / 64;
            int cap = _snapshot.count;

            // PHASE 1 (dans le rendu) : compter les gaussiennes vivantes a cet instant.
            // Le snapshot lui-meme est fait en PHASE 2, hors rendu, une fois ce
            // compteur relu (8 octets) : cela evite toute dependance d'ordre entre
            // deux dispatchs ecrivant et relisant le meme buffer UAV, qui s'est
            // averee non fiable ici.
            cmd.BeginSample("SplatFX.SnapshotCount");
            // Tous les buffers RW declares dans le shader sont lies pour CHAQUE kernel,
            // meme ceux qu'il n'utilise pas : un UAV declare mais non lie peut faire
            // perdre silencieusement les ecritures des autres (observe ici).
            cmd.SetComputeBufferParam(_snapshotCs, _kResetSnap, kSnapshotCounters, _snapshotCounters);
            cmd.SetComputeBufferParam(_snapshotCs, _kResetSnap, kSnapshot, _snapshot);
            cmd.SetComputeBufferParam(_snapshotCs, _kResetSnap, kSampleCounter, _sampleCounter);
            cmd.DispatchCompute(_snapshotCs, _kResetSnap, 1, 1, 1);
            cmd.SetComputeBufferParam(_snapshotCs, _kCountAlive, kSplatViewData, viewData);
            cmd.SetComputeBufferParam(_snapshotCs, _kCountAlive, kSnapshotCounters, _snapshotCounters);
            cmd.SetComputeBufferParam(_snapshotCs, _kCountAlive, kSnapshot, _snapshot);
            cmd.SetComputeBufferParam(_snapshotCs, _kCountAlive, kSampleCounter, _sampleCounter);
            cmd.SetComputeIntParam(_snapshotCs, kFXSplatCount, count);
            cmd.DispatchCompute(_snapshotCs, _kCountAlive, groups, 1, 1);
            cmd.EndSample("SplatFX.SnapshotCount");

            _lastViewData = viewData;
            _lastPosDisplaced = posDisplaced;
            _lastSplatCount = count;
            _lastO2W = o2w;

            _emitPending = false;
            _snapshotDispatched = true;
            _pendingCountO2W = o2w;
        }

        // ---------------------------------------------------------------- frame

        void Update()
        {
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.05f);
            Pump(dt);
        }

        /// <summary>
        /// Avance le systeme d'une image : spawn (si un snapshot vient d'etre
        /// soumis), integration, puis dessin. Expose publiquement pour pouvoir
        /// avancer le systeme a la main (captures, outils, pas-a-pas) sans dependre
        /// du calendrier d'images de l'editeur.
        /// </summary>
        public void Pump(float dt)
        {
            EnsureBuffers();
            EnsureMaterial();
            if (dt <= 0f) dt = 1f / 60f;
            _simTime += dt;

            // Le snapshot a ete soumis au rendu precedent : on peut echantillonner.
            if (_snapshotDispatched)
            {
                _snapshotDispatched = false;
                if (_cardSpawnPending)
                {
                    _cardSpawnPending = false;
                    SpawnCardFromSnapshot();
                }
                else
                {
                    SpawnFromSnapshot();
                    _hasSnapshot = true;
                }
            }

            // Emission continue : on reutilise le snapshot deja capture (aucun
            // readback, aucune re-capture) et on recycle les slots par ring buffer.
            if (emissionMode == EmissionMode.Continuous && _hasSnapshot && emissionRate > 0f && simMode != SimMode.CardConverge)
            {
                _emitAccum += emissionRate * dt;
                int n = Mathf.FloorToInt(_emitAccum);
                if (n > 0)
                {
                    _emitAccum -= n;
                    DoSpawn(Mathf.Min(n, 500));
                }
            }

            // Horloge propre de la transition carte -> 4DGS (avance après le spawn).
            if (TransitionActive && simMode == SimMode.CardConverge && !particlesPaused)
            {
                if (extractMode && _frozenFrame)
                {
                    // Keep simulating at the hold point so the portrait follows the hand.
                    float stop = extractStagger + .32f;
                    if (holdPortrait)
                    {
                        transitionTime = Mathf.Min(stop,transitionTime+dt);
                        portraitWeight = Mathf.InverseLerp(.44f,stop,transitionTime);
                    }
                    else transitionTime += dt;
                }
                else transitionTime += dt;
            }

            if (!particlesPaused) Simulate(dt);
            DrawParticles();
        }

        /// <summary>
        /// Cree 1000 particules de test cote CPU (positions/tailles/couleurs connues),
        /// sans aucun buffer 4DGS. Sert d'entree de regression permanente pour le
        /// rendu : si ces particules ne s'affichent pas, le probleme est le rendu,
        /// pas le snapshot.
        /// </summary>
        public void SpawnDebugParticles()
        {
            EnsureBuffers();
            EnsureMaterial();
            if (_particles == null) return;

            int n = Mathf.Min(1000, _particles.count);
            var arr = new ParticleData[n];
            var camT = _activeCamera != null ? _activeCamera.transform : (Camera.main != null ? Camera.main.transform : transform);
            Vector3 origin = camT.position + camT.forward * 4f;
            Vector3 right = camT.right, up = camT.up;
            for (int i = 0; i < n; i++)
            {
                // grille 40x25 dans le plan face camera
                int gx = i % 40, gy = i / 40;
                float fx = (gx / 39f - 0.5f) * 2.2f;
                float fy = (gy / 24f - 0.5f) * 1.4f;
                var p = new ParticleData
                {
                    pos = origin + right * fx + up * fy,
                    size = 0.008f,
                    vel = Vector3.zero,
                    life = 999f,
                    lifeMax = 999f,
                    target = origin,
                    rgb = new Vector3(gx / 39f, gy / 24f, 1f - gx / 39f),
                    seed = i * 0.01f,
                };
                arr[i] = p;
            }
            _particles.SetData(arr, 0, 0, n);
            ActiveParticleCount = n;
            _ringCursor = (n % _particles.count);
            _hasSnapshot = false;
        }

        void DoSpawn(int n)
        {
            if (_simCs == null || _kSpawn < 0 || _particles == null || _snapshot == null) return;
            int cap = _particles.count;
            n = Mathf.Clamp(n, 0, cap);
            if (n <= 0) return;

            _spawnSeed = _spawnSeed * 1664525u + 1013904223u;

            _simCs.SetBuffer(_kSpawn, kSnapshot, _snapshot);
            _simCs.SetBuffer(_kSpawn, kSnapshotCounters, _snapshotCounters);
            _simCs.SetBuffer(_kSpawn, kParticles, _particles);
            _simCs.SetInt(kParticleCapacity, cap);
            _simCs.SetInt(kSpawnCount, n);
            _simCs.SetInt(kSpawnCursor, _ringCursor);
            _simCs.SetInt(kSpawnSeed, (int)_spawnSeed);
            _simCs.SetFloat(kLifetime, Mathf.Max(0.05f, lifetime));
            _simCs.SetFloat(kParticleSize, Mathf.Max(0.001f, particleSize));
            _simCs.SetInt(kColorMode, colorMode == ColorMode.Tint ? 1 : 0);
            _simCs.SetVector(kTint, new Vector4(tint.r, tint.g, tint.b, tint.a));
            _simCs.SetVector(kWind, wind);
            _simCs.SetFloat(kTurbulence, turbulence);
            _simCs.Dispatch(_kSpawn, (n + 63) / 64, 1, 1);

            _ringCursor = (_ringCursor + n) % cap;
            ActiveParticleCount = Mathf.Min(cap, Mathf.Max(ActiveParticleCount, n));
        }

        /// <summary>
        /// PHASE 2 : relit le compteur de vivantes (8 octets, une fois par emission),
        /// en deduit le ratio d'echantillonnage, dispatche l'echantillonnage puis
        /// l'initialisation des particules. Aucun readback de buffer complet.
        /// </summary>
        void SpawnFromSnapshot()
        {
            EnsureKernels();
            if (_simCs == null || _kSpawn < 0 || _particles == null || _snapshot == null) return;
            if (_snapshotCs == null || _kSample < 0) return;
            if (_lastViewData == null || _lastPosDisplaced == null) return;

            int cap = _particles.count;
            int want = Mathf.Clamp(particleCount, 1, cap);

            var cc = new uint[2];
            _snapshotCounters.GetData(cc);
            int alive = Mathf.Max(1, (int)cc[0]);

            float ratio = Mathf.Clamp01(want * 1.15f / alive);

            // Compteur d'append remis a zero par le CPU : aucun ordre inter-noyaux.
            _sampleCounter.SetData(new uint[] { 0u });

            int count = Mathf.Min(_lastSplatCount, Mathf.Min(_lastViewData.count, _lastPosDisplaced.count));
            int groups = (count + 63) / 64;
            _snapshotCs.SetBuffer(_kSample, kSplatViewData, _lastViewData);
            _snapshotCs.SetBuffer(_kSample, kSplatPosDisplaced, _lastPosDisplaced);
            _snapshotCs.SetBuffer(_kSample, kSnapshot, _snapshot);
            _snapshotCs.SetBuffer(_kSample, kSnapshotCounters, _snapshotCounters);
            _snapshotCs.SetBuffer(_kSample, kSampleCounter, _sampleCounter);
            _snapshotCs.SetMatrix(kFXObjectToWorld, _lastO2W);
            _snapshotCs.SetInt(kFXSplatCount, count);
            _snapshotCs.SetInt(kSnapshotCapacity, cap);
            _snapshotCs.SetFloat(kSampleRatio, ratio);
            _snapshotCs.Dispatch(_kSample, groups, 1, 1);

            var taken = new uint[1];
            _sampleCounter.GetData(taken);
            int n = Mathf.Clamp((int)taken[0], 0, want);
            if (n <= 0) return;
            DoSpawn(n);
        }

        /// <summary>
        /// Phase 4.3 : échantillonne le snapshot 4DGS (cibles) puis crée les particules
        /// à partir des échantillons de la carte. Aucun autre readback que les deux
        /// petits compteurs déjà utilisés par Emit().
        /// </summary>
        void SpawnCardFromSnapshot()
        {
            EnsureKernels();
            LastCardSpawnSucceeded = false;
            LastCardSpawnCount = 0;
            if (_simCs == null || _kSpawnFromCard < 0 || _particles == null || _snapshot == null || _cardSamples == null) return;
            if (_snapshotCs == null || _kSample < 0) return;
            if (_lastViewData == null || _lastPosDisplaced == null) return;
            if (_pendingCardSamples <= 0) return;

            int cap = _particles.count;
            int want = Mathf.Clamp(particleCount, 1, cap);
            want = Mathf.Min(want, _pendingCardSamples);
            if (want <= 0) return;

            var cc = new uint[2];
            _snapshotCounters.GetData(cc);
            int alive = (int)cc[0];
            LastSnapshotAlive = alive;
            if (alive <= 0)
            {
                Debug.LogWarning("[SplatFX] Card transition: 0 gaussienne vivante dans le snapshot 4DGS — abandon.");
                _pendingCardSamples = 0;
                return;
            }

            float ratio = Mathf.Clamp01(want * 1.15f / alive);
            _sampleCounter.SetData(new uint[] { 0u });

            int count = Mathf.Min(_lastSplatCount, Mathf.Min(_lastViewData.count, _lastPosDisplaced.count));
            int groups = (count + 63) / 64;
            _snapshotCs.SetBuffer(_kSample, kSplatViewData, _lastViewData);
            _snapshotCs.SetBuffer(_kSample, kSplatPosDisplaced, _lastPosDisplaced);
            _snapshotCs.SetBuffer(_kSample, kSnapshot, _snapshot);
            _snapshotCs.SetBuffer(_kSample, kSnapshotCounters, _snapshotCounters);
            _snapshotCs.SetBuffer(_kSample, kSampleCounter, _sampleCounter);
            _snapshotCs.SetMatrix(kFXObjectToWorld, _lastO2W);
            _snapshotCs.SetInt(kFXSplatCount, count);
            _snapshotCs.SetInt(kSnapshotCapacity, cap);
            _snapshotCs.SetFloat(kSampleRatio, ratio);
            _snapshotCs.Dispatch(_kSample, groups, 1, 1);

            var taken = new uint[1];
            _sampleCounter.GetData(taken);
            int n = Mathf.Min((int)taken[0], want);
            if (n <= 0)
            {
                Debug.LogWarning("[SplatFX] Card transition: aucun échantillon 4DGS accepté — abandon.");
                _pendingCardSamples = 0;
                return;
            }
            DoSpawnFromCard(n);
        }

        void DoSpawnFromCard(int n)
        {
            if (_simCs == null || _kSpawnFromCard < 0 || _particles == null || _snapshot == null || _cardSamples == null) return;
            int cap = _particles.count;
            n = Mathf.Clamp(n, 0, Mathf.Min(cap, Mathf.Min(_pendingCardSamples, _cardSamples.count)));
            if (n <= 0) return;

            _spawnSeed = _spawnSeed * 1664525u + 1013904223u;

            _simCs.SetBuffer(_kSpawnFromCard, kSnapshot, _snapshot);
            _simCs.SetBuffer(_kSpawnFromCard, kSnapshotCounters, _snapshotCounters);
            _simCs.SetBuffer(_kSpawnFromCard, kParticles, _particles);
            _simCs.SetBuffer(_kSpawnFromCard, kCardSamples, _cardSamples);
            _simCs.SetTexture(_kSpawnFromCard, "_Frame", _frozenFrame != null ? _frozenFrame : Texture2D.whiteTexture);
            _simCs.SetVector("_Crop", _frameCrop);
            _simCs.SetMatrix("_Face", _faceToWorld);
            _simCs.SetMatrix(kPortrait, _lastO2W.inverse);
            _simCs.SetVector(kPeelOrigin, new Vector4(extractOrigin.x, extractOrigin.y, 0, 0));
            _simCs.SetInt("_Stream", _frozenFrame != null ? 1 : 0);
            _simCs.SetInt(kParticleCapacity, cap);
            _simCs.SetInt(kSpawnCount, n);
            _simCs.SetInt(kSpawnCursor, 0);
            _simCs.SetInt(kSpawnSeed, (int)_spawnSeed);
            _simCs.SetFloat(kLifetime, Mathf.Max(0.05f, lifetime));
            _simCs.SetFloat(kParticleSize, Mathf.Max(0.001f, particleSize));
            _simCs.SetInt(kColorMode, colorMode == ColorMode.Tint ? 1 : 0);
            _simCs.SetVector(kTint, new Vector4(tint.r, tint.g, tint.b, tint.a));
            _simCs.SetVector(kCardCenter, _pendingCardCenter);
            _simCs.SetVector(kCardNormal, _pendingCardNormal);
            _simCs.SetFloat(kCardScatter, _pendingCardScatter);
            _simCs.SetInt(kExtractMode, extractMode ? 1 : 0);
            _simCs.SetFloat(kCharacterColorMix, Mathf.Clamp01(characterColorMix));
            _simCs.Dispatch(_kSpawnFromCard, (n + 63) / 64, 1, 1);

            _ringCursor = n % cap;
            ActiveParticleCount = n;
            LastCardSpawnCount = n;
            LastCardSpawnSucceeded = true;
            _hasSnapshot = true;
            _pendingCardSamples = 0;
            TransitionActive = true;
            transitionTime = 0f;
        }

        void Simulate(float dt)
        {
            if (_simCs == null || _kSimulate < 0 || _particles == null) return;
            if (ActiveParticleCount <= 0) return;

            int cap = _particles.count;
            _simCs.SetBuffer(_kSimulate, kParticles, _particles);
            // For an album launch the card buffer doubles as the per-grain
            // motion history. Other modes never write it.
            _simCs.SetBuffer(_kSimulate, kCardSamples, _cardSamples);
            _simCs.SetMatrix(kPortrait,_lastO2W.inverse);
            _simCs.SetVector(kPeelOrigin,new Vector4(extractOrigin.x,extractOrigin.y,0,0));
            _simCs.SetInt(kParticleCapacity, cap);
            _simCs.SetFloat(kSimDt, dt);
            _simCs.SetInt(kSimMode, (int)simMode);
            _simCs.SetFloat(kSimTime, _simTime);
            _simCs.SetVector(kWind, wind);
            _simCs.SetFloat(kGravity, gravity);
            _simCs.SetFloat(kDrag, drag);
            _simCs.SetFloat(kTurbulence, turbulence);
            _simCs.SetFloat(kAttract, attract);
            Vector3 hp = hand != null ? hand.position : transform.position;
            _simCs.SetVector(kHandPos, new Vector4(hp.x, hp.y, hp.z, 0f));
            _simCs.SetFloat(kHandRadius, Mathf.Max(0.05f, handRadius));
            _simCs.SetFloat(kReassembleRate, reassembleRate);
            _simCs.SetInt("_Stream", _frozenFrame != null ? 1 : 0);
            _simCs.SetFloat(kParticleSize, particleSize);
            _simCs.SetVector(kCardCenter, _pendingCardCenter);
            _simCs.SetVector("_Arrival", extractMode
                ? _lastO2W.MultiplyPoint3x4(PortraitPivot)
                : transform.position + Vector3.up*1.22f);
            _simCs.SetVector(kCardNormal, _pendingCardNormal);
            _simCs.SetFloat(kTransitionTime, transitionTime);
            _simCs.SetFloat(kFlightDuration, Mathf.Max(0.05f, flightDuration));
            _simCs.SetFloat(kFlightDelay, Mathf.Max(0f, flightDelay));
            _simCs.SetFloat(kArcHeight, Mathf.Max(0f, arcHeight));
            _simCs.SetFloat(kSwirl, Mathf.Max(0f, swirl));
            _simCs.SetInt(kExtractMode, extractMode ? 1 : 0);
            _simCs.SetVector(kGatherPoint, extractGatherPoint);
            _simCs.SetFloat("_PortraitWeight", Mathf.SmoothStep(0,1,portraitWeight));
            _simCs.SetFloat(kExtractStagger, Mathf.Max(0.01f, extractStagger));
            _simCs.SetFloat(kExtractMove, Mathf.Max(0.05f, extractMove));
            _simCs.SetFloat(kFlyStart, Mathf.Max(0.05f, flyStart));
            _simCs.SetFloat(kFlyMove, Mathf.Max(0.05f, flyMove));
            _simCs.SetFloat(kGatherRadius, Mathf.Max(0.02f, gatherRadius));
            _simCs.SetFloat(kCharacterColorMix, Mathf.Clamp01(characterColorMix));
            _simCs.Dispatch(_kSimulate, (cap + 63) / 64, 1, 1);
        }

        void DrawParticles()
        {
            if (_mat == null || _particles == null || ActiveParticleCount <= 0) return;
            var cam = ResolveBaseCamera(_frozenFrame != null ? Camera.main : _activeCamera);
            if (cam == null) return;

            // Meme echelle de projection que le paquet : focal = largeur * P00 / 2
            float p00 = cam.projectionMatrix.m00;
            float pixelScale = cam.pixelWidth * p00 * 0.5f;

            _mat.SetBuffer(kParticles, _particles);
            _mat.SetBuffer(kCardSamples, _cardSamples);
            _mat.renderQueue = extractMode ? 3100 : 3000;
            _mat.SetFloat("_Stream", _frozenFrame != null ? 1 : 0);
            _mat.SetFloat(kExtract, extractMode ? 1f : 0f);
            _mat.SetFloat(kPixelScale, pixelScale);
            _mat.SetVector(kTargetSize, new Vector4(cam.pixelWidth, cam.pixelHeight, 0f, 0f));
            _mat.SetFloat(kAlphaGain, alphaGain);
            _mat.SetFloat(kOpacity, Mathf.Clamp01(particleOpacity));
            _mat.SetInt(kRenderMode, (int)renderMode);
            _mat.SetInt(kUseTint, colorMode == ColorMode.Tint ? 1 : 0);
            _mat.SetVector(kColorTint, new Vector4(tint.r, tint.g, tint.b, tint.a));
            _mat.SetVector(kDebugColor, new Vector4(debugColor.r, debugColor.g, debugColor.b, 1f));

            var rp = new RenderParams(_mat)
            {
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 200f),
                camera = cam,
                receiveShadows = false,
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, ActiveParticleCount);
        }

        void OnValidate()
        {
            particleCount = Mathf.Clamp(particleCount, 256, 100000);
            if (Application.isPlaying) return;
            EnsureBuffers();
            EnsureMaterial();
        }
    }
}
