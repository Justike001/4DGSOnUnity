// SplatFX - Echo temporel 3D (Phase 4.1, T7)
//
// PRINCIPE
//   Autour de l'acteur principal (SplatTemporalActor), on instancie 1 a 4 copies
//   completes du MEME renderer, chacune figee a un instant anterieur :
//       t_i = time(main) - (i+1) * interval          (i = 0..count-1)
//   Chaque copie est un vrai Gaussian4DSplatRenderer : vraie geometrie, vraie
//   evaluation temporelle, vrai tri, vraie profondeur. Aucun billboard, aucune
//   capture d'ecran, aucun motion blur : ce sont des gaussiennes 3D a un autre
//   instant.
//
//   interval est en temps NORMALISE (0..1 sur la prise). 0.033 ~ 4 images sur
//   121. spatialOffset decale chaque tranche d'un pas constant : a 0 les tranches
//   se superposent (residual ghosting), sinon elles forment une timeline
//   spatiale le long de l'axe choisi.
//
// LIMITE DE COMPOSITION (assumee, mesuree, documentee)
//   Le systeme de rendu du paquet dessine tous les renderers actifs dans UNE
//   texture intermediaire puis compose une fois. Mais chaque renderer trie SES
//   gaussiennes independamment : entre deux tranches qui se recouvrent, l'ordre
//   de composition est celui des renderers (m_RenderOrder puis distance), pas
//   l'ordre par gaussienne. Deux tranches qui s'interpenetrent peuvent donc
//   presenter un melange translucide incorrect a leur intersection. A offset 0
//   (superposition exacte) le resultat est une somme alpha correcte tant que les
//   poses ne s'interpenetrent pas ; des que les volumes se croisent, l'ordre
//   global n'est plus garanti.
//
//   Le tri par tranche est en revanche correct, et la profondeur ecrite dans le
//   proxy d'occlusion (donc l'occlusion par la scene statique) reste correcte.

using System.Collections.Generic;
using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Temporal Echo")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatTemporalEcho : MonoBehaviour
    {
        public enum BoundaryMode
        {
            /// <summary>Les tranches rebouclent avec le temps principal.</summary>
            Wrap = 0,
            /// <summary>Les tranches s'arretent a t=0 (la plus ancienne reste au debut de la prise).</summary>
            Clamp = 1,
        }

        [Header("Source")]
        [Tooltip("Acteur principal : les tranches sont copiees depuis son GameObject.")]
        public SplatTemporalActor source;

        [Header("Echo")]
        public bool echoEnabled = false;
        [Range(0, 4)] public int echoCount = 3;
        [Tooltip("Ecart temporel entre tranches, en temps normalise (0.033 ~ 4 images sur 121).")]
        [Range(0.002f, 0.25f)] public float interval = 0.033f;
        [Tooltip("Facteur d'opacite applique par tranche (0.6 = chaque tranche est 40 % plus faible).")]
        [Range(0.05f, 1f)] public float opacityDecay = 0.6f;

        [Header("Apparence")]
        [Tooltip("Teinte des tranches. Blanc + Original = couleur d'origine.")]
        public Color tint = new Color(0.45f, 0.8f, 1f, 1f);
        public bool applyTint = true;
        [Tooltip("Decalage monde par tranche (0 = superposition exacte).")]
        public Vector3 spatialOffset = Vector3.zero;
        public BoundaryMode boundaryMode = BoundaryMode.Wrap;

        [Header("Securite")]
        [Tooltip("Partage les buffers d'asset immuables entre les tranches (recommande : ~215 Mo par tranche evitee).")]
        public bool shareAssetBuffers = true;

        [Tooltip("Fige les tranches a leur dernier instant : elles ne suivent plus l'acteur principal.")]
        public bool paused = false;

        readonly List<SplatTemporalActor> _slices = new();

        public int ActiveSliceCount => _slices.Count;
        public IReadOnlyList<SplatTemporalActor> Slices => _slices;
        public SplatTemporalActor SliceAt(int i) => i >= 0 && i < _slices.Count ? _slices[i] : null;

        void OnEnable()
        {
            if (source == null) source = GetComponentInChildren<SplatTemporalActor>();
            Subscribe();
            if (echoEnabled) Rebuild();
        }

        void OnDisable()
        {
            Unsubscribe();
            DestroySlices();
        }

        void OnValidate()
        {
            if (!isActiveAndEnabled) return;
            Subscribe();
            if (echoEnabled) Rebuild();
            else DestroySlices();
        }

        void Subscribe()
        {
            if (source == null) return;
            source.TimePushed -= OnSourceTimePushed;
            source.TimePushed += OnSourceTimePushed;
        }

        void Unsubscribe()
        {
            if (source == null) return;
            source.TimePushed -= OnSourceTimePushed;
        }

        void OnSourceTimePushed(SplatTemporalActor a)
        {
            if (paused) return;
            SyncSlices();
        }

        /// <summary>Cree/detruit les tranches pour atteindre echoCount.</summary>
        public void Rebuild()
        {
            if (source == null || source.gameObject == null) return;
            // La source peut avoir ete (re)assignee apres OnEnable : on se reabonne ici.
            Subscribe();
            int want = echoEnabled ? Mathf.Clamp(echoCount, 0, 4) : 0;

            while (_slices.Count > want)
            {
                var s = _slices[_slices.Count - 1];
                _slices.RemoveAt(_slices.Count - 1);
                if (s != null) DestroySafe(s.gameObject);
            }

            while (_slices.Count < want)
            {
                int i = _slices.Count;
                var go = Instantiate(source.gameObject, transform);
                go.name = "Echo_" + i + " (t-" + (i + 1) + "x" + interval.ToString("F3") + ")";
                go.hideFlags = HideFlags.DontSave;
                // Position MONDE : le conteneur d'echo n'est pas a la position de l'acteur, donc un
                // decalage local placerait les tranches a l'origine de la scene.
                go.transform.SetPositionAndRotation(source.transform.position + spatialOffset * (i + 1), source.transform.rotation);
                go.transform.localScale = source.transform.localScale;

                // La copie est un acteur FIGE : elle ne doit pas avancer ni rejouer.
                var a = go.GetComponent<SplatTemporalActor>();
                if (a == null) a = go.AddComponent<SplatTemporalActor>();
                a.renderer = go.GetComponent<Gaussian4DSplatRenderer>();
                a.temporalData = source.temporalData;
                a.captureFps = source.captureFps;
                a.frameCount = source.frameCount;
                a.playing = false;
                a.speed = 0f;
                a.loopMode = SplatTemporalActor.LoopMode.Clamp;
                a.temporalCutoff = source.temporalCutoff;
                a.resetTime = source.time;
                if (a.renderer != null) a.renderer.m_ShareAssetGpuBuffers = shareAssetBuffers;

                _slices.Add(a);
            }

            // Etat dependant du rang (opacite, teinte) recalcule a chaque reconstruction.
            for (int i = 0; i < _slices.Count; ++i)
            {
                var a = _slices[i];
                if (a == null) continue;
                var r = a.renderer != null ? a.renderer : a.GetComponent<Gaussian4DSplatRenderer>();
                if (r != null) r.m_ShareAssetGpuBuffers = shareAssetBuffers;
                a.opacityScale = Mathf.Max(0.02f, source.opacityScale * Mathf.Pow(opacityDecay, i + 1));
                a.tint = applyTint ? Color.Lerp(Color.white, tint, (i + 1f) / (_slices.Count + 1f)) : Color.white;
                a.renderOrder = source.renderOrder;
                a.transform.position = source.transform.position + spatialOffset * (i + 1);
            }

            SyncSlices();

            Debug.Log($"[SplatTemporalEcho] {_slices.Count} tranche(s) active(s), interval={interval:0.###} " +
                      $"({interval * Mathf.Max(source.frameCount - 1, 1):0.#} images), decay={opacityDecay:0.##}, " +
                      $"offset={spatialOffset}, partage buffers={shareAssetBuffers}");
        }

        static void DestroySafe(GameObject go)
        {
            if (go == null) return;
            if (Application.isPlaying) Destroy(go);
            else DestroyImmediate(go);
        }

        void DestroySlices()
        {
            for (int i = _slices.Count - 1; i >= 0; --i)
                if (_slices[i] != null) DestroySafe(_slices[i].gameObject);
            _slices.Clear();
        }

        /// <summary>Instant vise par la tranche i (temps normalise).</summary>
        public float TimeForSlice(int i)
        {
            if (source == null) return 0f;
            float t = source.time - (i + 1) * interval;
            if (boundaryMode == BoundaryMode.Clamp) return Mathf.Clamp01(t);
            return t - Mathf.Floor(t);
        }

        void LateUpdate()
        {
            if (paused) return;
            SyncSlices();
        }

        /// <summary>
        /// Aligne chaque tranche sur (instant principal - (i+1) * interval) et reapplique opacite/teinte.
        /// Appelee a chaque Push de l'acteur source (donc aussi hors Play Mode et pendant un rendu
        /// manuel, ou Update/LateUpdate ne tournent pas), et depuis LateUpdate en secours.
        /// </summary>
        public void SyncSlices()
        {
            if (!echoEnabled || source == null) return;
            Subscribe();
            for (int i = 0; i < _slices.Count; ++i)
            {
                var a = _slices[i];
                if (a == null) continue;
                a.opacityScale = Mathf.Max(0.02f, source.opacityScale * Mathf.Pow(opacityDecay, i + 1));
                a.tint = applyTint ? Color.Lerp(Color.white, tint, (i + 1f) / (_slices.Count + 1f)) : Color.white;
                a.SetTime(TimeForSlice(i));
            }
        }

        /// <summary>Fige toutes les tranches a leur instant courant (aucune avance, aucun rebuild).</summary>
        public void FreezeAll()
        {
            for (int i = 0; i < _slices.Count; ++i)
                if (_slices[i] != null) _slices[i].SetTime(TimeForSlice(i));
        }
    }
}
