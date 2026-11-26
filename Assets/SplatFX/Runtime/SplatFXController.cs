// SplatFX - Controleur d'effets par gaussienne pour Gaussian4DSplatRenderer (4DGS)
//
// Controleur non destructif : il n'ajoute ni ne retire aucun draw call, ne change
// pas l'ordre de rendu, et n'ecrit que dans les buffers que la passe venait de
// remplir, entre le calcul de vue et le dessin. Aucun shader ni asset du paquet
// n'est modifie ; le seul ajout cote paquet est un point d'accroche inerte
// (SplatFXHook, null par defaut, cout nul sans abonne).
//
// TROIS PASSES, dans cet ordre fixe, un seul abonnement au hook :
//
//   1. COUVERTURE (facultatif) - mesure sur GPU de la distance radiale reelle des
//      gaussiennes vivantes (dmin, dmax). Corrige le segment mort du Radial Reveal
//      sans valeur codee en dur : le rayon n'est plus deduit de la boite
//      englobante (dont les coins sont vides) mais de la geometrie mesuree.
//
//   2. CHAMP DE POSITION (facultatif) - deplacement 3D du centre des gaussiennes
//      (repulsion / attraction / ripple / vortex), applique la position de clip
//      par une correction EXACTE (la projection est lineaire) et ecrit la position
//      deplacee dans _SplatPosDisplaced pour que le TRI voie la geometrie reelle.
//
//   3. RADIAL REVEAL - modulation d'alpha par une sphere (reveler ou masquer).
//
// L'ordre compte : la couverture et le reveal lisent _SplatPosDisplaced, qui
// contient la position d'origine tant que la passe 2 ne l'a pas reecrite. Le
// reveal masque donc la geometrie REELLEMENT dessinee, deplacee comprise.
//
// NON-ACCUMULATION : _SplatPosDisplaced est reecrit a la position d'origine par
// CSCalcViewData a chaque image, juste avant ce hook. Chaque passe repart donc
// toujours de la position temporelle brute de l'instant courant. Les donnees
// source de l'asset ne sont jamais modifiees.
//
// Mise en place : ajouter ce composant sur le GameObject qui porte le
// Gaussian4DSplatRenderer. Laisser les champs shader vides (charges depuis
// Resources). Animer Progress / Enable, ou piloter InteractionOrigin.

using System;
using UnityEngine;
using UnityEngine.Rendering;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Controller")]
    [DisallowMultipleComponent]
    // ExecuteAlways : l'effet doit aussi s'appliquer hors Play mode (Game View et
    // Scene View), sinon l'apercu resterait inerte en edition.
    [ExecuteAlways]
    public class SplatFXController : MonoBehaviour
    {
        public enum RevealMode
        {
            /// <summary>Visible a l'interieur de la sphere, efface dehors.</summary>
            RevealInside = 0,
            /// <summary>Efface a l'interieur de la sphere, visible dehors.</summary>
            HideInside = 1,
        }

        public enum CoverageSource
        {
            /// <summary>Rayon deduit de la boite englobante de l'asset (historique,
            /// presente un segment mort en fin de progress).</summary>
            BoundingBox = 0,
            /// <summary>Bornes dmin/dmax mesurees sur GPU a l'instant courant. La mesure
            /// a lieu dans la meme image que le rendu : progress = 1 couvre exactement la
            /// pose courante, donc aucun segment mort et aucun rognage, quelle que soit
            /// la pose. C'est la portee de l'animation complete, mais reevaluee.</summary>
            MeasuredPerFrame = 1,
            /// <summary>Bornes accumulees en max sur toutes les poses vues depuis la
            /// derniere recapture : rayon stable qui ne respire pas avec la pose, au prix
            /// d'un segment mort en fin de progress (le rayon couvre les autres poses).</summary>
            MeasuredCycle = 2,
        }

        public enum EffectMode
        {
            None = 0,
            Repulsion = 1,
            Attraction = 2,
            Ripple = 3,
            Vortex = 4,
        }

        public enum EffectTimeSource
        {
            /// <summary>Temps reel ecoule depuis l'activation (Time.realtimeSinceStartup).</summary>
            Automatic = 0,
            /// <summary>Valeur imposee par l'appelant (timeline, scrub).</summary>
            Manual = 1,
        }

        [Header("Cible")]
        [Tooltip("Renderer a moduler. Vide : pris sur le meme GameObject.")]
        public Gaussian4DSplatRenderer target;

        // ------------------------------------------------------------------ Radial Reveal

        [Header("Radial Reveal")]
        [Tooltip("Desactive : rendu strictement d'origine (aucun noyau envoye).")]
        public bool enable = true;

        [Range(0f, 1f)]
        [Tooltip("0 = ferme, 1 = entierement ouvert. A animer.")]
        public float progress = 1f;

        [Tooltip("Centre de l'effet. Vide : centre de la boite englobante de l'asset.")]
        public Transform origin;

        [Tooltip("Deduit le rayon de la boite englobante de l'asset. " +
                 "Decocher pour imposer Radius en metres (desactive la mesure GPU).")]
        public bool autoRadius = true;

        [Min(0f)]
        [Tooltip("Rayon en metres a progress = 1 (utilise si Auto Radius est decoche).")]
        public float radius = 1f;

        [Min(0f)]
        [Tooltip("Marge sur le rayon automatique (1.15 couvre les debordements de l'animation 4D).")]
        public float boundsMargin = 1.15f;

        [Min(0f)]
        [Tooltip("Largeur du degrade AU-DELA du rayon, en metres. 0 = bord net.")]
        public float softness = 0.2f;

        [Tooltip("Sens de l'effet.")]
        public RevealMode mode = RevealMode.RevealInside;

        [Range(0f, 1f)]
        [Tooltip("0 = aucun effet, 1 = masque complet.")]
        public float strength = 1f;

        [Tooltip("Vide : charge depuis Resources/SplatFXRadialReveal.")]
        public ComputeShader radialRevealShader;

        [Header("Coverage (corrige le segment mort)")]
        [Tooltip("Source du rayon. MeasuredPerFrame mesure la geometrie reelle sur GPU dans " +
                 "la meme image que le rendu : progress=0 = 'rien', progress=1 = 'tout', sans " +
                 "valeur codee en dur et sans segment mort.")]
        public CoverageSource coverageSource = CoverageSource.MeasuredPerFrame;

        [Min(0.5f)]
        [Tooltip("Depassement applique a dmax a progress = 1 (1.02 securise les bords).")]
        public float coverageBias = 1.02f;

        [Tooltip("Vide : charge depuis Resources/SplatFXCoverage.")]
        public ComputeShader coverageShader;

        // ------------------------------------------------------------------ Position Field

        [Header("Champ de position (deplacement 3D)")]
        [Tooltip("Active le deplacement des gaussiennes. Desactive : aucun noyau envoye.")]
        public bool positionEnable = false;

        [Tooltip("Mode du champ de force.")]
        public EffectMode effectMode = EffectMode.Repulsion;

        [Tooltip("Origine monde de l'interaction (la main virtuelle). Vide : centre du corps.")]
        public Transform interactionOrigin;

        [Min(0.001f)]
        [Tooltip("Rayon d'influence en metres. Au-dela, aucune gaussienne n'est touchee.")]
        public float interactionRadius = 0.6f;

        [Tooltip("Amplitude max du deplacement en metres, atteinte au centre de l'origine. " +
                 "Pour le vortex : longueur d'arc a la peripherie.")]
        public float positionStrength = 0.15f;

        [Min(0.01f)]
        [Tooltip("Exposant de la decroissance radiale. 1 = lineaire, 2 = doux, 4 = tres local.")]
        public float positionFalloff = 2f;

        [Tooltip("Temps propre de l'effet (mode Ripple).")]
        public EffectTimeSource effectTimeSource = EffectTimeSource.Automatic;

        [Tooltip("Valeur imposee quand Effect Time Source = Manual.")]
        public float effectTime = 0f;

        [Min(0f)]
        [Tooltip("Duree de retour a la position d'origine a la desactivation, en secondes. " +
                 "0 = retour immediat.")]
        public float recoveryTime = 0.25f;

        [Tooltip("Axe de rotation du vortex (monde).")]
        public Vector3 vortexAxis = Vector3.up;

        [Tooltip("Vitesse de propagation de l'onde (m/s), mode Ripple.")]
        public float rippleSpeed = 1.2f;

        [Min(0.001f)]
        [Tooltip("Epaisseur de la coque d'onde en metres, mode Ripple.")]
        public float rippleWidth = 0.12f;

        [Min(0f)]
        [Tooltip("Espacement des coques successives en metres. 0 = une seule coque.")]
        public float rippleWavelength = 0f;

        [Min(0f)]
        [Tooltip("Duree de vie de l'onde en secondes (attenuation globale). 0 = pas d'attenuation.")]
        public float rippleLifetime = 1.5f;

        [Tooltip("Vide : charge depuis Resources/SplatFXPositionField.")]
        public ComputeShader positionFieldShader;

        // ------------------------------------------------------------------ shader ids

        static readonly int kSplatViewData = Shader.PropertyToID("_SplatViewData");
        static readonly int kSplatPosDisplaced = Shader.PropertyToID("_SplatPosDisplaced");
        static readonly int kMatrixObjectToWorld = Shader.PropertyToID("_MatrixObjectToWorld");
        static readonly int kFXObjectToWorld = Shader.PropertyToID("_FXObjectToWorld");
        static readonly int kFXWorldToObject = Shader.PropertyToID("_FXWorldToObject");
        static readonly int kFXMatrixVP = Shader.PropertyToID("_FXMatrixVP");
        static readonly int kFXUseGlobalVP = Shader.PropertyToID("_FXUseGlobalVP");
        static readonly int kFXSplatCount = Shader.PropertyToID("_FXSplatCount");
        static readonly int kFXCoverage = Shader.PropertyToID("_FXCoverage");
        static readonly int kFXHistogram = Shader.PropertyToID("_FXHistogram");
        static readonly int kFXRadiusOut = Shader.PropertyToID("_FXRadiusOut");
        static readonly int kFXResolveProgress = Shader.PropertyToID("_FXResolveProgress");
        static readonly int kFXResolveSoftness = Shader.PropertyToID("_FXResolveSoftness");
        static readonly int kFXResolveBias = Shader.PropertyToID("_FXResolveBias");
        static readonly int kFXResolveUseCdf = Shader.PropertyToID("_FXResolveUseCdf");
        static readonly int kFXCoverageCenterWS = Shader.PropertyToID("_FXCoverageCenterWS");
        static readonly int kFXUseMeasuredCoverage = Shader.PropertyToID("_FXUseMeasuredCoverage");

        static readonly int kRadialCenter = Shader.PropertyToID("_FXRadialCenter");
        static readonly int kRadialProgress = Shader.PropertyToID("_FXRadialProgress");
        static readonly int kRadialSoftness = Shader.PropertyToID("_FXRadialSoftness");
        static readonly int kRadialInvert = Shader.PropertyToID("_FXRadialInvert");
        static readonly int kRadialStrength = Shader.PropertyToID("_FXRadialStrength");

        static readonly int kFXOrigin = Shader.PropertyToID("_FXOrigin");
        static readonly int kFXStrength = Shader.PropertyToID("_FXStrength");
        static readonly int kFXFalloff = Shader.PropertyToID("_FXFalloff");
        static readonly int kFXMode = Shader.PropertyToID("_FXMode");
        static readonly int kFXEffectTime = Shader.PropertyToID("_FXEffectTime");
        static readonly int kFXAxis = Shader.PropertyToID("_FXAxis");
        static readonly int kFXRippleSpeed = Shader.PropertyToID("_FXRippleSpeed");
        static readonly int kFXRippleWidth = Shader.PropertyToID("_FXRippleWidth");
        static readonly int kFXRippleWavelength = Shader.PropertyToID("_FXRippleWavelength");
        static readonly int kFXRippleLifetime = Shader.PropertyToID("_FXRippleLifetime");

        static readonly int kFXProbeOut = Shader.PropertyToID("_FXProbeOut");

        const string kRadialKernel = "CSRadialReveal";
        const string kMeasureKernel = "CSMeasureCoverage";
        const string kResetCoverageKernel = "CSResetCoverage";
        const string kResetHistogramKernel = "CSResetHistogram";
        const string kBuildHistogramKernel = "CSBuildHistogram";
        const string kResolveRadiusKernel = "CSResolveRadius";
        const string kFieldKernel = "CSPositionField";
        const string kProbeKernel = "CSProbeClip";
        const string kResetProbeKernel = "CSResetProbe";

        const int kCoverageBins = 256;

        int _radialKernel = -1;
        int _measureKernel = -1;
        int _resetCoverageKernel = -1;
        int _resetHistogramKernel = -1;
        int _buildHistogramKernel = -1;
        int _resolveRadiusKernel = -1;
        int _fieldKernel = -1;

        bool _registered;

        // Buffer de couverture : [0] dmin triable, [1] dmax triable, [2] nb echantillons.
        GraphicsBuffer _coverage;
        // [0..255] effectifs par tranche de distance, [0] du buffer suivant = rayon resolu.
        GraphicsBuffer _histogram;
        GraphicsBuffer _radiusOut;
        bool _coverageNeedsReset = true;

        // Amplitude du champ de position, ramenee a 0 par la courbe de retour.
        float _blend;

        float _effectTimeAccum;
        float _lastRealtime;

        // Sonde de projection (verification ponctuelle, pas dans la boucle).
        /// <summary>1 : le champ de position utilise UNITY_MATRIX_VP. 0 : matrice fournie par le CPU.</summary>
        public bool useGlobalVP = true;

        // ------------------------------------------------------------------ cycle de vie

        void Reset()
        {
            target = GetComponent<Gaussian4DSplatRenderer>();
        }

        void OnEnable()
        {
            if (target == null)
                target = GetComponent<Gaussian4DSplatRenderer>();

            if (radialRevealShader == null)
                radialRevealShader = Resources.Load<ComputeShader>("SplatFXRadialReveal");
            if (coverageShader == null)
                coverageShader = Resources.Load<ComputeShader>("SplatFXCoverage");
            if (positionFieldShader == null)
                positionFieldShader = Resources.Load<ComputeShader>("SplatFXPositionField");

            _radialKernel = FindKernel(radialRevealShader, kRadialKernel);
            _measureKernel = FindKernel(coverageShader, kMeasureKernel);
            _resetCoverageKernel = FindKernel(coverageShader, kResetCoverageKernel);
            _resetHistogramKernel = FindKernel(coverageShader, kResetHistogramKernel);
            _buildHistogramKernel = FindKernel(coverageShader, kBuildHistogramKernel);
            _resolveRadiusKernel = FindKernel(coverageShader, kResolveRadiusKernel);
            _fieldKernel = FindKernel(positionFieldShader, kFieldKernel);

            _coverageNeedsReset = true;
            _lastRealtime = Time.realtimeSinceStartup;

            SplatFXHook.afterViewData4D += OnAfterViewData;
            _registered = true;
        }

        void OnDisable()
        {
            if (_registered)
            {
                SplatFXHook.afterViewData4D -= OnAfterViewData;
                _registered = false;
            }
            ReleaseBuffers();
            _blend = 0f;
        }

        void OnDestroy() => ReleaseBuffers();

        static int FindKernel(ComputeShader cs, string name)
        {
            if (cs == null) return -1;
            return cs.HasKernel(name) ? cs.FindKernel(name) : -1;
        }

        void ReleaseBuffers()
        {
            _coverage?.Dispose();
            _coverage = null;
            _histogram?.Dispose();
            _histogram = null;
            _radiusOut?.Dispose();
            _radiusOut = null;
            _probeBuffer?.Dispose();
            _probeBuffer = null;
        }

        // ------------------------------------------------------------------ etat par image

        /// <summary>Temps propre de l'effet, en secondes.</summary>
        public float EffectTime => effectTimeSource == EffectTimeSource.Manual ? effectTime : _effectTimeAccum;

        /// <summary>Amplitude effective du champ de position (0..1), courbe de retour comprise.</summary>
        public float CurrentBlend => EffectiveBlend;

        // Sans courbe de retour, l'amplitude ne doit dependre d'aucun ordre d'image :
        // on la resout directement a partir de l'etat demande, plutot que d'attendre
        // que Update() ait ramene _blend a sa cible. Evite une image sans effet
        // lors d'une activation par script ou par le panneau.
        float EffectiveBlend => recoveryTime <= 1e-4f
            ? (positionEnable && effectMode != EffectMode.None ? 1f : 0f)
            : _blend;

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            // Delta independant de timeScale et exploitable en edition (ExecuteAlways).
            float dt = Mathf.Clamp(now - _lastRealtime, 0f, 0.1f);
            _lastRealtime = now;

            if (effectTimeSource == EffectTimeSource.Automatic)
                _effectTimeAccum += dt;

            // Courbe de retour : ramene l'amplitude a 0 quand l'effet est desactive,
            // ou a 1 quand il est reactive. recoveryTime = 0 -> bascule immediate.
            float goal = positionEnable && effectMode != EffectMode.None ? 1f : 0f;
            if (recoveryTime <= 1e-4f)
                _blend = goal;
            else if (dt > 0f)
                _blend = Mathf.MoveTowards(_blend, goal, dt / recoveryTime);

            // Lecture automatique une fois que le dispatch a eu le temps de s'executer.
            if (_probeNeedsRead && Time.frameCount > _probeDispatchedFrame + 1)
            {
                _probeNeedsRead = false;
                ReadProjectionProbe();
            }
        }

        /// <summary>Force la remise a zero des bornes mesurees (changement d'asset, bouclage).</summary>
        public void RecaptureCoverage()
        {
            _coverageNeedsReset = true;
        }

        // ------------------------------------------------------------------ geometrie

        /// <summary>
        /// Centre monde de l'effet et rayon complet (metres) a progress = 1.
        /// Rayon deduit de la boite englobante de l'asset (chemin historique).
        /// </summary>
        public void GetEffectGeometry(out Vector3 center, out float fullRadius)
        {
            var renderer = ResolveRenderer();
            Transform tr = renderer != null ? renderer.transform : transform;

            center = origin != null ? origin.position : tr.position;
            fullRadius = Mathf.Max(0f, radius);

            if (!autoRadius || renderer == null || renderer.asset == null)
                return;

            var asset = renderer.asset;
            if (origin == null)
                center = tr.TransformPoint((asset.boundsMin + asset.boundsMax) * 0.5f);
            // Demi-diagonale de la boite, transformee en monde (rotation et echelle
            // comprises) : TransformVector evite le facteur sqrt(3) qu'introduirait
            // lossyScale.magnitude sur une echelle uniforme.
            fullRadius = tr.TransformVector(asset.boundsMax - asset.boundsMin).magnitude * 0.5f
                         * Mathf.Max(0f, boundsMargin);
        }

        Gaussian4DSplatRenderer ResolveRenderer()
        {
            if (target == null) target = GetComponent<Gaussian4DSplatRenderer>();
            return target;
        }

        /// <summary>Origine monde de l'interaction : le transform assigne, sinon le centre de l'effet.</summary>
        public Vector3 GetInteractionOriginWS()
        {
            if (interactionOrigin != null)
                return interactionOrigin.position;
            GetEffectGeometry(out Vector3 c, out _);
            return c;
        }

        // ------------------------------------------------------------------ hook GPU

        // Appele pour CHAQUE objet de splats, a chaque image et pour chaque camera.
        // Seule notre cible est traitee ; les autres gardent leur rendu d'origine.
        void OnAfterViewData(CommandBuffer cmd, Gaussian4DSplatRenderer renderer,
            GraphicsBuffer viewData, GraphicsBuffer posDisplaced, int splatCount)
        {
            if (renderer != target)
                return;
            if (viewData == null || posDisplaced == null || splatCount <= 0)
                return;

            int count = Mathf.Min(splatCount, Mathf.Min(viewData.count, posDisplaced.count));
            if (count <= 0)
                return;

            GetEffectGeometry(out Vector3 centerWS, out float boxRadius);
            Matrix4x4 o2w = renderer.transform.localToWorldMatrix;
            Matrix4x4 w2o = renderer.transform.worldToLocalMatrix;

            // Chemin boite force des que le rayon est impose a la main.
            bool manualRadius = !autoRadius;
            bool wantMeasure = !manualRadius
                               && coverageSource != CoverageSource.BoundingBox
                               && coverageShader != null && _measureKernel >= 0;
            bool revealOn = enable && _radialKernel >= 0 && radialRevealShader != null;
            bool fieldOn = _fieldKernel >= 0 && positionFieldShader != null && EffectiveBlend > 1e-4f;

            // Sonde armee : elle part dans le meme CommandBuffer que le rendu, seule
            // facon d'obtenir la bonne UNITY_MATRIX_VP.
            if (_probeArmed)
                DispatchProbe(cmd, viewData, posDisplaced, count, o2w);

            if (!revealOn && !fieldOn)
                return;

            // 1) Champ de position : ecrit la position deplacee + corrige le clip.
            if (fieldOn)
                DispatchPositionField(cmd, viewData, posDisplaced, count, o2w, w2o);

            // 2) Couverture mesuree : APRES le champ de position, pour que les bornes
            //    correspondent exactement a la geometrie reellement dessinee.
            if (wantMeasure && revealOn)
                DispatchCoverage(cmd, viewData, posDisplaced, count, centerWS, o2w);

            // 3) Radial Reveal : masque la geometrie reellement dessinee.
            if (revealOn)
                DispatchReveal(cmd, viewData, posDisplaced, count, centerWS, boxRadius,
                               o2w, wantMeasure ? 1 : 0);
        }

        /// <summary>
        /// Chaine de couverture : min/max -> histogramme -> rayon resolu.
        /// Le rayon resolu est lu par le noyau de reveal ; aucun readback CPU.
        /// </summary>
        void DispatchCoverage(CommandBuffer cmd, GraphicsBuffer viewData, GraphicsBuffer posDisplaced,
            int count, Vector3 centerWS, Matrix4x4 o2w)
        {
            if (_coverage == null)
                _coverage = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, sizeof(uint))
                    { name = "SplatFXCoverage" };
            if (_histogram == null)
                _histogram = new GraphicsBuffer(GraphicsBuffer.Target.Structured, kCoverageBins, sizeof(uint))
                    { name = "SplatFXHistogram" };
            if (_radiusOut == null)
                _radiusOut = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float))
                    { name = "SplatFXRadiusOut" };

            bool useCdf = coverageSource == CoverageSource.MeasuredPerFrame;

            // En mode par image, les bornes sont remises a zero a chaque image : la
            // mesure et le rendu portent donc toujours sur la meme pose.
            bool reset = _coverageNeedsReset || useCdf;
            if (reset)
            {
                cmd.BeginSample("SplatFX.CoverageReset");
                cmd.SetComputeBufferParam(coverageShader, _resetCoverageKernel, kFXCoverage, _coverage);
                cmd.DispatchCompute(coverageShader, _resetCoverageKernel, 1, 1, 1);
                cmd.EndSample("SplatFX.CoverageReset");
                _coverageNeedsReset = false;
            }

            cmd.BeginSample("SplatFX.Coverage");
            cmd.SetComputeBufferParam(coverageShader, _measureKernel, kSplatViewData, viewData);
            cmd.SetComputeBufferParam(coverageShader, _measureKernel, kSplatPosDisplaced, posDisplaced);
            cmd.SetComputeBufferParam(coverageShader, _measureKernel, kFXCoverage, _coverage);
            cmd.SetComputeMatrixParam(coverageShader, kFXObjectToWorld, o2w);
            cmd.SetComputeVectorParam(coverageShader, kFXCoverageCenterWS,
                new Vector4(centerWS.x, centerWS.y, centerWS.z, 0f));
            cmd.SetComputeIntParam(coverageShader, kFXSplatCount, count);
            cmd.DispatchCompute(coverageShader, _measureKernel, (count + 63) / 64, 1, 1);
            cmd.EndSample("SplatFX.Coverage");

            int groups = (count + 63) / 64;

            if (useCdf)
            {
                cmd.BeginSample("SplatFX.Histogram");
                cmd.SetComputeBufferParam(coverageShader, _resetHistogramKernel, kFXHistogram, _histogram);
                cmd.DispatchCompute(coverageShader, _resetHistogramKernel, 1, 1, 1);

                cmd.SetComputeBufferParam(coverageShader, _buildHistogramKernel, kSplatViewData, viewData);
                cmd.SetComputeBufferParam(coverageShader, _buildHistogramKernel, kSplatPosDisplaced, posDisplaced);
                cmd.SetComputeBufferParam(coverageShader, _buildHistogramKernel, kFXCoverage, _coverage);
                cmd.SetComputeBufferParam(coverageShader, _buildHistogramKernel, kFXHistogram, _histogram);
                cmd.SetComputeMatrixParam(coverageShader, kFXObjectToWorld, o2w);
                cmd.SetComputeVectorParam(coverageShader, kFXCoverageCenterWS,
                    new Vector4(centerWS.x, centerWS.y, centerWS.z, 0f));
                cmd.SetComputeIntParam(coverageShader, kFXSplatCount, count);
                cmd.DispatchCompute(coverageShader, _buildHistogramKernel, groups, 1, 1);
                cmd.EndSample("SplatFX.Histogram");
            }

            cmd.BeginSample("SplatFX.ResolveRadius");
            cmd.SetComputeBufferParam(coverageShader, _resolveRadiusKernel, kFXCoverage, _coverage);
            cmd.SetComputeBufferParam(coverageShader, _resolveRadiusKernel, kFXHistogram, _histogram);
            cmd.SetComputeBufferParam(coverageShader, _resolveRadiusKernel, kFXRadiusOut, _radiusOut);
            cmd.SetComputeFloatParam(coverageShader, kFXResolveProgress, Mathf.Clamp01(progress));
            cmd.SetComputeFloatParam(coverageShader, kFXResolveSoftness, Mathf.Max(0f, softness));
            cmd.SetComputeFloatParam(coverageShader, kFXResolveBias, Mathf.Max(1f, coverageBias));
            cmd.SetComputeIntParam(coverageShader, kFXResolveUseCdf, useCdf ? 1 : 0);
            cmd.DispatchCompute(coverageShader, _resolveRadiusKernel, 1, 1, 1);
            cmd.EndSample("SplatFX.ResolveRadius");
        }

        void DispatchPositionField(CommandBuffer cmd, GraphicsBuffer viewData, GraphicsBuffer posDisplaced,
            int count, Matrix4x4 o2w, Matrix4x4 w2o)
        {
            Vector3 originWS = GetInteractionOriginWS();
            float rad = Mathf.Max(0.001f, interactionRadius);

            cmd.BeginSample("SplatFX.PositionField");
            cmd.SetComputeBufferParam(positionFieldShader, _fieldKernel, kSplatViewData, viewData);
            cmd.SetComputeBufferParam(positionFieldShader, _fieldKernel, kSplatPosDisplaced, posDisplaced);
            cmd.SetComputeMatrixParam(positionFieldShader, kFXObjectToWorld, o2w);
            cmd.SetComputeMatrixParam(positionFieldShader, kFXWorldToObject, w2o);
            cmd.SetComputeIntParam(positionFieldShader, kFXUseGlobalVP, useGlobalVP ? 1 : 0);
            cmd.SetComputeVectorParam(positionFieldShader, kFXOrigin,
                new Vector4(originWS.x, originWS.y, originWS.z, rad));
            cmd.SetComputeFloatParam(positionFieldShader, kFXStrength, Mathf.Max(0f, positionStrength) * EffectiveBlend);
            cmd.SetComputeFloatParam(positionFieldShader, kFXFalloff, positionFalloff);
            cmd.SetComputeIntParam(positionFieldShader, kFXMode, ModeToShaderIndex(effectMode));
            cmd.SetComputeFloatParam(positionFieldShader, kFXEffectTime, EffectTime);
            Vector3 axis = vortexAxis.sqrMagnitude > 1e-8f ? vortexAxis.normalized : Vector3.up;
            cmd.SetComputeVectorParam(positionFieldShader, kFXAxis, new Vector4(axis.x, axis.y, axis.z, 0f));
            cmd.SetComputeFloatParam(positionFieldShader, kFXRippleSpeed, rippleSpeed);
            cmd.SetComputeFloatParam(positionFieldShader, kFXRippleWidth, Mathf.Max(0.001f, rippleWidth));
            cmd.SetComputeFloatParam(positionFieldShader, kFXRippleWavelength, rippleWavelength);
            cmd.SetComputeFloatParam(positionFieldShader, kFXRippleLifetime, rippleLifetime);
            cmd.SetComputeIntParam(positionFieldShader, kFXSplatCount, count);
            cmd.DispatchCompute(positionFieldShader, _fieldKernel, (count + 63) / 64, 1, 1);
            cmd.EndSample("SplatFX.PositionField");
        }

        static int ModeToShaderIndex(EffectMode m)
        {
            switch (m)
            {
                case EffectMode.Repulsion: return 0;
                case EffectMode.Attraction: return 1;
                case EffectMode.Ripple: return 2;
                case EffectMode.Vortex: return 3;
                default: return 0;
            }
        }

        void DispatchReveal(CommandBuffer cmd, GraphicsBuffer viewData, GraphicsBuffer posDisplaced,
            int count, Vector3 centerWS, float boxRadius, Matrix4x4 o2w, int useMeasured)
        {
            if (useMeasured != 0 && _coverage == null)
                useMeasured = 0;

            cmd.BeginSample("SplatFX.RadialReveal");
            cmd.SetComputeBufferParam(radialRevealShader, _radialKernel, kSplatViewData, viewData);
            cmd.SetComputeBufferParam(radialRevealShader, _radialKernel, kSplatPosDisplaced, posDisplaced);
            // Toujours lier les buffers de couverture (meme quand ils ne sont pas
            // utilises) pour que le kernel ne lise jamais une ressource non liee.
            if (_coverage == null)
                _coverage = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, sizeof(uint))
                    { name = "SplatFXCoverage" };
            if (_radiusOut == null)
                _radiusOut = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float))
                    { name = "SplatFXRadiusOut" };
            cmd.SetComputeBufferParam(radialRevealShader, _radialKernel, kFXCoverage, _coverage);
            cmd.SetComputeBufferParam(radialRevealShader, _radialKernel, kFXRadiusOut, _radiusOut);
            cmd.SetComputeMatrixParam(radialRevealShader, kMatrixObjectToWorld, o2w);
            cmd.SetComputeVectorParam(radialRevealShader, kRadialCenter,
                new Vector4(centerWS.x, centerWS.y, centerWS.z, boxRadius));
            cmd.SetComputeFloatParam(radialRevealShader, kRadialProgress, Mathf.Clamp01(progress));
            cmd.SetComputeFloatParam(radialRevealShader, kRadialSoftness, Mathf.Max(0f, softness));
            cmd.SetComputeFloatParam(radialRevealShader, kRadialInvert, mode == RevealMode.HideInside ? 1f : 0f);
            cmd.SetComputeFloatParam(radialRevealShader, kRadialStrength, Mathf.Clamp01(strength));
            cmd.SetComputeIntParam(radialRevealShader, kFXUseMeasuredCoverage, useMeasured);
            cmd.SetComputeIntParam(radialRevealShader, kFXSplatCount, count);
            cmd.DispatchCompute(radialRevealShader, _radialKernel, (count + 63) / 64, 1, 1);
            cmd.EndSample("SplatFX.RadialReveal");
        }

        // ------------------------------------------------------------------ sonde

        // La sonde DOIT etre dispatchee dans le meme CommandBuffer que le rendu :
        // UNITY_MATRIX_VP n'a de valeur correcte que dans ce contexte (un dispatch
        // immediat hors rendu lit une globale perimee, ce qui a ete mesure : erreur
        // relative 2.94 sur 100 % des echantillons). On arme donc la sonde, elle part
        // au prochain rendu, puis on lit le petit buffer apres coup.
        GraphicsBuffer _probeBuffer;
        bool _probeArmed;
        bool _probeNeedsRead;
        int _probeDispatchedFrame = -1;

        public string LastProbeReport { get; private set; } = "(aucune sonde)";

        /// <summary>Arme la sonde : elle sera dispatchee au prochain rendu.</summary>
        public void ArmProjectionProbe()
        {
            _probeArmed = true;
            _probeDispatchedFrame = -1;
            LastProbeReport = "(arme : dispatch au prochain rendu)";
        }

        /// <summary>Lit le resultat de la derniere sonde dispatchee (16 octets).</summary>
        public string ReadProjectionProbe()
        {
            if (_probeBuffer == null || _probeDispatchedFrame < 0)
            {
                LastProbeReport = "(aucun dispatch : armer puis rendre une image)";
                return LastProbeReport;
            }
            var data = new uint[4];
            _probeBuffer.GetData(data);
            float err = FromSortable(data[0]);
            LastProbeReport = $"samples={data[1]}  maxRelErr={err:G6}  over1e-3={data[2]}  firstBadIdx={data[3]}";
            return LastProbeReport;
        }

        // Appele depuis le hook, dans le CommandBuffer du rendu.
        void DispatchProbe(CommandBuffer cmd, GraphicsBuffer viewData, GraphicsBuffer posDisplaced,
            int count, Matrix4x4 o2w)
        {
            var cs = Resources.Load<ComputeShader>("SplatFXDiagnostics");
            if (cs == null) { LastProbeReport = "SplatFXDiagnostics.compute introuvable"; _probeArmed = false; return; }
            int kProbe = FindKernel(cs, kProbeKernel);
            int kReset = FindKernel(cs, kResetProbeKernel);
            if (kProbe < 0 || kReset < 0) { LastProbeReport = "kernels de sonde introuvables"; _probeArmed = false; return; }

            if (_probeBuffer == null)
                _probeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, sizeof(uint))
                    { name = "SplatFXProbe" };

            cmd.BeginSample("SplatFX.ProbeClip");
            cmd.SetComputeBufferParam(cs, kReset, kFXProbeOut, _probeBuffer);
            cmd.DispatchCompute(cs, kReset, 1, 1, 1);

            cmd.SetComputeBufferParam(cs, kProbe, kSplatViewData, viewData);
            cmd.SetComputeBufferParam(cs, kProbe, kSplatPosDisplaced, posDisplaced);
            cmd.SetComputeBufferParam(cs, kProbe, kFXProbeOut, _probeBuffer);
            cmd.SetComputeMatrixParam(cs, kFXObjectToWorld, o2w);
            cmd.SetComputeIntParam(cs, kFXUseGlobalVP, useGlobalVP ? 1 : 0);
            cmd.SetComputeIntParam(cs, kFXSplatCount, count);
            cmd.DispatchCompute(cs, kProbe, (count + 63) / 64, 1, 1);
            cmd.EndSample("SplatFX.ProbeClip");

            _probeArmed = false;
            _probeNeedsRead = true;
            _probeDispatchedFrame = Time.frameCount;
        }

        static float FromSortable(uint u)
        {
            uint mask = (u & 0x80000000u) != 0u ? 0x80000000u : 0xFFFFFFFFu;
            return BitConverter.Int32BitsToSingle(unchecked((int)(u ^ mask)));
        }

        // ------------------------------------------------------------------ gizmos

        void OnDrawGizmosSelected()
        {
            GetEffectGeometry(out Vector3 center, out float fullRadius);
            Gizmos.color = new Color(0.35f, 0.8f, 1f, 0.9f);
            Gizmos.DrawWireSphere(center, Mathf.Max(0.001f, fullRadius));
            Gizmos.color = new Color(1f, 0.55f, 0.2f, 0.9f);
            Gizmos.DrawWireSphere(center, Mathf.Max(0.001f, fullRadius * Mathf.Clamp01(progress)));

            Vector3 io = GetInteractionOriginWS();
            Gizmos.color = new Color(1f, 0.3f, 0.35f, 0.9f);
            Gizmos.DrawWireSphere(io, Mathf.Max(0.001f, interactionRadius));
        }
    }
}
