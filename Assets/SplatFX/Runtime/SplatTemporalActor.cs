// SplatFX - Acteur temporel independant (Phase 4.1, T5 + T6)
//
// UN ACTEUR = UN RENDERER + UNE HORLOGE.
//
// Ce composant remplace Gaussian4DPlayer comme proprietaire du temps pour un
// Gaussian4DSplatRenderer donne. Il ecrit, a chaque image, l'etat temporel du
// renderer (buffer _SplatTemporal, _SplatCurrentTime, _SplatCutoff, opacite,
// teinte). Chaque renderer ayant ses propres buffers de travail et son propre
// tri, deux acteurs du MEME asset peuvent donc afficher deux instants
// differents en meme temps : c'est la base de T6 (instances independantes) et
// de T7 (echo temporel).
//
// CE QUI EST PARTAGE, CE QUI NE L'EST PAS
//   - Partage : le buffer GPU des donnees temporelles (_SplatTemporal), qui est
//     la copie octet-pour-octet du TextAsset et ne change jamais (cache statique
//     par TextAsset, compteur de references). Les buffers d'asset immuables
//     (positions, SH, couleur) le sont aussi, via m_ShareAssetGpuBuffers du
//     renderer.
//   - NON partage : les buffers de travail du renderer (_SplatViewData,
//     _SplatSortKeys, _SplatSortDistances, _SplatPosDisplaced) et l'instant
//     courant. Les partager melangerait les temps et les tris.
//
// MODELE TEMPOREL (inchange, celui du paquet)
//   Temps normalise [0,1] sur la prise. FreeTimeGS : chaque gaussienne a un
//   temps f_time, une duree f_dur et une vitesse ; a l'instant t elle est
//   deplacee de f_vel * (t - f_time) et son opacite est multipliee par
//   exp(-0.5*((t-f_time)/f_dur)^2), donc nulle hors de sa fenetre. Aucun noyau
//   temporel n'est modifie ici : on ne fait que choisir t.
//
// CONVENTION DE TEMPS (endpoint)
//   121 images -> 120 intervalles ; t = image / (n-1). La duree reelle de la
//   prise est (n-1)/captureFps. A vitesse 1, l'acteur avance donc de
//   captureFps/(n-1) par seconde en temps normalise, ce qui redonne la duree
//   reelle de la source (identique a AB16EndpointPlayer, pour que les deux
//   laboratoires comparent les memes poses au meme t).

using System.Collections.Generic;
using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Temporal Actor")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatTemporalActor : MonoBehaviour
    {
        public enum LoopMode
        {
            /// <summary>Bouclage : depasse la fin, revient au debut (ou l'inverse en lecture arriere).</summary>
            Loop = 0,
            /// <summary>Arret sur la borne atteinte.</summary>
            Clamp = 1,
        }

        [Header("Cible")]
        [Tooltip("Renderer pilote. Vide : pris sur le meme GameObject.")]
        public Gaussian4DSplatRenderer renderer;

        [Header("Donnees temporelles")]
        [Tooltip("TextAsset <asset>_tmp.bytes. Vide : recherche a cote de l'asset du renderer.")]
        public TextAsset temporalData;

        [Header("Source")]
        [Tooltip("Cadence de capture de la prise (convention endpoint).")]
        public float captureFps = 673125f / 11186f;
        [Tooltip("Nombre d'images de la prise (endpoint : n-1 intervalles). Lu sur l'asset si > 1.")]
        public int frameCount = 121;

        [Header("Lecture")]
        [Range(0f, 1f)] public float time = 0f;
        public bool playing = false;
        [Tooltip("Multiplicateur de vitesse (1 = temps reel de la source).")]
        public float speed = 1f;
        public bool reverse = false;
        public LoopMode loopMode = LoopMode.Loop;
        [Tooltip("Ramene le temps a cette valeur sur Reset.")]
        [Range(0f, 1f)] public float resetTime = 0f;

        [Header("Rendu")]
        [Range(0.05f, 20f)] public float opacityScale = 1f;
        [Range(0f, 1f)] public float temporalCutoff = 0.05f;
        [Tooltip("0 = desactive. Coupe les gaussiennes dont l'echelle depasse cette valeur.")]
        [Range(0f, 1f)] public float maxSplatSize = 0f;
        [Tooltip("0 = desactive. Coupe les gaussiennes sous cette opacite de base.")]
        [Range(0f, 1f)] public float minSplatOpacity = 0f;
        [Tooltip("Teinte multipliee a la couleur d'origine (blanc = inchange).")]
        public Color tint = Color.white;
        [Tooltip("Ordre de rendu du renderer. Des valeurs differentes separent les groupes de composition.")]
        public int renderOrder = 1;

        // ------------------------------------------------------------------ buffer temporel partage

        class SharedTemporal
        {
            public GraphicsBuffer buffer;
            public int refs;
        }

        // Cle = TextAsset (contenu immuable). Les acteurs d'un meme asset partagent cet upload :
        // 978 130 gaussiennes x 32 octets = 30 Mo par instance evitee.
        static readonly Dictionary<TextAsset, SharedTemporal> s_Shared = new();

        SharedTemporal _shared;
        Gaussian4DSplatRenderer _renderer;
        bool _pushedOnce;

        public Gaussian4DSplatRenderer TargetRenderer
        {
            get
            {
                if (_renderer == null) _renderer = renderer != null ? renderer : GetComponent<Gaussian4DSplatRenderer>();
                return _renderer;
            }
        }

        /// <summary>Duree reelle de la prise, en secondes (endpoint : n-1 intervalles).</summary>
        public float ClipSeconds => Mathf.Max(frameCount - 1, 1) / Mathf.Max(captureFps, 1e-6f);

        /// <summary>Temps normalise avance par seconde a vitesse 1.</summary>
        public float NormalizedRate => 1f / Mathf.Max(ClipSeconds, 1e-6f);

        /// <summary>Image de la prise correspondant a l'instant courant (0..n-1).</summary>
        public float FrameAtTime => time * Mathf.Max(frameCount - 1, 1);

        public bool HasTemporalData => _shared != null && _shared.buffer != null;

        // ------------------------------------------------------------------ cycle de vie

        void OnEnable()
        {
            Resolve();
            Acquire();
            Push();
        }

        void OnDisable()
        {
            // Le renderer ne doit plus pointer sur un buffer qu'on va relacher.
            var r = TargetRenderer;
            if (r != null && r.m_GpuTemporalDummy != null && _shared != null && r.m_GpuTemporalDummy == _shared.buffer)
            {
                r.m_GpuTemporalDummy = null;
                r.m_TemporalBufferExternal = false;
            }
            Release();
        }

        void OnValidate()
        {
            Resolve();
            if (frameCount < 2) frameCount = Mathf.Max(2, frameCount);
            time = Mathf.Clamp01(time);
            // OnValidate peut tourner avant OnEnable (import, prefab) : ne pas allouer de buffer GPU ici.
            if (isActiveAndEnabled && !Application.isPlaying) Acquire();
            if (isActiveAndEnabled) Push();
        }

        void Resolve()
        {
            if (renderer == null) renderer = GetComponent<Gaussian4DSplatRenderer>();
            _renderer = renderer;
            var a = _renderer != null ? _renderer.m_Asset : null;
            if (a != null && a.temporalFrames > 1) frameCount = a.temporalFrames;
            if (temporalData == null) temporalData = FindTemporalAsset();
        }

        // Meme convention que Gaussian4DPlayer : <nomAsset>_tmp.bytes a cote de l'asset.
        TextAsset FindTemporalAsset()
        {
#if UNITY_EDITOR
            if (_renderer == null || _renderer.m_Asset == null) return null;
            string path = UnityEditor.AssetDatabase.GetAssetPath(_renderer.m_Asset);
            if (string.IsNullOrEmpty(path)) return null;
            string dir = System.IO.Path.GetDirectoryName(path);
            string candidate = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(path) + "_tmp.bytes").Replace("\\", "/");
            return UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(candidate);
#else
            return null;
#endif
        }

        void Acquire()
        {
            if (temporalData == null)
            {
                Resolve();
                if (temporalData == null) return;
            }

            if (_shared != null && _shared.buffer != null && _sharedAsset == temporalData) return;
            Release();

            if (!s_Shared.TryGetValue(temporalData, out var entry) || entry.buffer == null)
            {
                byte[] bytes = temporalData.bytes;
                if (bytes == null || bytes.Length < 4) return;
                var buf = new GraphicsBuffer(GraphicsBuffer.Target.Raw, bytes.Length / 4, 4)
                {
                    name = "SplatTemporalData(" + temporalData.name + ")"
                };
                var data = new uint[bytes.Length / 4];
                System.Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
                buf.SetData(data);
                entry = new SharedTemporal { buffer = buf, refs = 0 };
                s_Shared[temporalData] = entry;
            }

            entry.refs++;
            _shared = entry;
            _sharedAsset = temporalData;

            var r = TargetRenderer;
            if (r != null) r.m_TemporalBufferExternal = true;
        }

        TextAsset _sharedAsset;

        void Release()
        {
            if (_shared == null) return;
            _shared.refs--;
            if (_shared.refs <= 0)
            {
                if (_shared.buffer != null) _shared.buffer.Dispose();
                _shared.buffer = null;
                if (_sharedAsset != null) s_Shared.Remove(_sharedAsset);
            }
            _shared = null;
            _sharedAsset = null;
        }

        void OnDestroy() => Release();

        // ------------------------------------------------------------------ horloge

        /// <summary>Nombre d'uploads temporels actuellement en memoire GPU (diagnostic).</summary>
        public static int SharedUploadCount => s_Shared.Count;

        public void Play() { playing = true; }
        public void Pause() { playing = false; }

        public void TogglePlay()
        {
            playing = !playing;
            if (playing && loopMode == LoopMode.Clamp && !reverse && time >= 1f) time = 0f;
            if (playing && loopMode == LoopMode.Clamp && reverse && time <= 0f) time = 1f;
        }

        public void ResetTime()
        {
            time = Mathf.Clamp01(resetTime);
            Push();
        }

        /// <summary>Positionne l'instant courant et pousse immediatement au renderer.</summary>
        public void SetTime(float t)
        {
            time = Mathf.Clamp01(t);
            Push();
        }

        /// <summary>Positionne l'instant courant sans le pousser (usage interne / lot).</summary>
        public void SetTimeDeferred(float t) => time = Mathf.Clamp01(t);

        public void SetSpeed(float s) => speed = Mathf.Max(0f, s);

        public void StepFrames(int frames)
        {
            float dt = frames / Mathf.Max(frameCount - 1, 1);
            SetTime(Wrap(time + dt, loopMode));
        }

        public void StepSeconds(float seconds)
        {
            float dt = seconds * NormalizedRate * speed;
            SetTime(Wrap(time + dt, loopMode));
        }

        static float Wrap(float t, LoopMode mode)
        {
            if (mode == LoopMode.Clamp) return Mathf.Clamp01(t);
            if (t >= 0f && t <= 1f) return t;
            t -= Mathf.Floor(t);
            return t;
        }

        void Update()
        {
            if (!Application.isPlaying)
            {
                // Edition : pas d'avance automatique (les frames ne sont pas continues dans le temps).
                if (!_pushedOnce) Push();
                return;
            }

            if (playing && speed > 1e-5f)
            {
                float dt = Time.deltaTime * speed * NormalizedRate * (reverse ? -1f : 1f);
                float next = time + dt;
                if (loopMode == LoopMode.Clamp)
                {
                    if (next >= 1f) { next = 1f; playing = false; }
                    else if (next <= 0f) { next = 0f; playing = false; }
                }
                else if (next > 1f || next < 0f)
                {
                    next -= Mathf.Floor(next);
                }
                time = Mathf.Clamp01(next);
            }

            Push();
        }

        /// <summary>
        /// Emis a chaque Push (donc a chaque changement d'instant effectivement transmis au renderer).
        /// L'echo temporel s'y abonne : les tranches suivent l'acteur immédiatement, y compris hors
        /// Play Mode ou pendant un rendu manuel (ou Update/LateUpdate ne tournent pas).
        /// </summary>
        public event System.Action<SplatTemporalActor> TimePushed;

        /// <summary>Ecrit l'etat temporel dans le renderer. A appeler apres toute modification.</summary>
        public void Push()
        {
            var r = TargetRenderer;
            if (r == null) return;
            if (_shared == null || _shared.buffer == null) return;

            r.m_GpuTemporalDummy = _shared.buffer;
            r.m_TemporalBufferExternal = true;
            r.m_Is4D = 1f;
            r.m_TemporalCurrentTime = time;
            r.m_TemporalCutoff = temporalCutoff;
            r.m_MaxSplatSize = maxSplatSize;
            r.m_MinSplatOpacity = minSplatOpacity;
            r.m_OpacityScale = opacityScale;
            r.m_Tint = tint;
            r.m_RenderOrder = renderOrder;
            _pushedOnce = true;
            TimePushed?.Invoke(this);
        }
    }
}
