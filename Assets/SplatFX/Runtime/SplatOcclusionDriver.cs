// SplatFX - Pilote de test d'occlusion particules / 3DGS statique (Phase 4.1, §1)
//
// POURQUOI UN PILOTE ET PAS UNE CAPTURE D'EDITEUR
//   Les particules de la phase 3 sont dessinees par Graphics.RenderPrimitives, qui
//   n'est soumis qu'a une VRAIE frame (pas a un Camera.Render() ni a une cible
//   RenderTexture hors frame). Le test d'occlusion doit donc tourner en Play Mode.
//
// CE QUE FAIT LE PILOTE
//   Pour chaque distance demandee le long du rayon camera -> personnage :
//     1. place le personnage, opacite normale ;
//     2. attend que le snapshot de particules soit capture a cette pose ;
//     3. fige les particules ;
//     4. masque le personnage (opacite 0 : les gaussiennes sont coupees par le
//        seuil 1/255 du noyau, sans desactiver le renderer ni le pilote) ;
//     5. capture une image de la Game View.
//   Les particules restent donc seules a l'ecran, a la distance testee : si elles
//   sont devant la surface statique elles sont visibles, si elles sont derriere
//   elles sont masquees par la profondeur ecrite par le 3DGS statique.
//
//   Aucune capture n'est inventee : le fichier PNG est ecrit par ScreenCapture a la
//   fin de la frame, et le pilote consigne le nombre de particules vivantes au
//   moment de la capture.

using System.Collections;
using System.Text;
using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Occlusion Driver")]
    [DisallowMultipleComponent]
    public class SplatOcclusionDriver : MonoBehaviour
    {
        [Header("References")]
        public SplatFXParticleBridge bridge;
        public Gaussian4DSplatRenderer renderer;
        public Transform roomRoot;
        public Camera cam;

        [Header("Test")]
        public float[] fractions = { 0.30f, 0.41f, 0.56f };   // fraction du rayon camera -> personnage
        public float characterTime = 0.5f;
        public string captureDir = "Captures_Phase41";
        public bool logOnly = false;
        public bool runOnStart = false;

        [Header("Etat (lecture seule)")]
        public bool running;
        public string result = "";

        StringBuilder _sb;
        Vector3 _camPos, _dir;
        float _dist;
        Vector3 _home;

        void Start()
        {
            if (runOnStart) Begin();
        }

        /// <summary>Capture la Game View a la fin de la frame (resolution de l'ecran).</summary>
        IEnumerator CapturePixels(System.Action<Color32[]> onDone)
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            if (tex == null) { onDone(null); yield break; }
            onDone(tex.GetPixels32());
            Destroy(tex);
        }

        static int DiffPixels(Color32[] a, Color32[] b, int threshold)
        {
            if (a == null || b == null || a.Length != b.Length) return -1;
            int n = 0;
            for (int i = 0; i < a.Length; ++i)
            {
                int d = Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) + Mathf.Abs(a[i].b - b[i].b);
                if (d > threshold) ++n;
            }
            return n;
        }

        void SavePng(Color32[] px, string tag)
        {
            // CaptureScreenshotAsTexture renvoie les lignes du bas vers le haut ; on les remet a l'endroit.
            int w = Screen.width, h = Screen.height;
            if (px.Length != w * h) return;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var flipped = new Color32[px.Length];
            for (int y = 0; y < h; ++y)
                System.Array.Copy(px, (h - 1 - y) * w, flipped, y * w, w);
            tex.SetPixels32(flipped);
            tex.Apply();
            System.IO.Directory.CreateDirectory(captureDir);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(captureDir, tag + ".png"), tex.EncodeToPNG());
            Destroy(tex);
        }

        /// <summary>Lance la serie. A appeler depuis l'editeur/script apres etre entre en Play Mode.</summary>
        public void Begin()
        {
            if (running) return;
            StartCoroutine(Run());
        }

        IEnumerator Run()
        {
            running = true;
            _sb = new StringBuilder();
            _sb.AppendLine("=== Occlusion particules / 3DGS statique ===");

            if (renderer == null) renderer = GetComponent<Gaussian4DSplatRenderer>();
            if (bridge == null) bridge = GetComponent<SplatFXParticleBridge>();
            if (cam == null) cam = Camera.main;
            if (renderer == null || bridge == null || cam == null)
            {
                result = "REFERENCES MANQUANTES (bridge=" + (bridge != null) + " renderer=" + (renderer != null) + " cam=" + (cam != null) + ")";
                running = false;
                yield break;
            }
            if (roomRoot != null) roomRoot.gameObject.SetActive(true);
            System.IO.Directory.CreateDirectory(captureDir);

            _home = renderer.transform.position;
            _camPos = cam.transform.position;
            Vector3 v = _home - _camPos;
            _dist = v.magnitude;
            _dir = v / _dist;
            _sb.AppendLine($"camera={_camPos} personnage={_home} distance={_dist:0.000} m");
            // Pas de ?. sur un objet Unity : une reference detruite/non assignee leve
            // UnassignedReferenceException au lieu de renvoyer null.
            string roomName = roomRoot != null ? roomRoot.name : "(non assigne)";
            _sb.AppendLine($"room={roomName} active={roomRoot != null && roomRoot.gameObject.activeSelf}");

            // Personnage fige, opacite normale pour la capture du snapshot.
            renderer.m_OpacityScale = 1f;
            var player = GetComponent<Gaussian4DPlayer>();
            if (player != null) { player.Pause(); player.previewTime = characterTime; player.RefreshEditorDisplay(); }
            renderer.m_TemporalCurrentTime = characterTime;
            yield return new WaitForSeconds(0.2f);

            for (int i = 0; i < fractions.Length; ++i)
            {
                float f = Mathf.Clamp(fractions[i], 0.02f, 1.5f);
                float d = _dist * f;
                renderer.transform.position = _camPos + _dir * d;
                renderer.m_OpacityScale = 1f;
                renderer.m_TemporalCurrentTime = characterTime;
                yield return null;
                yield return null;

                bridge.Clear();
                yield return null;
                bridge.Emit();
                yield return null;
                yield return null;
                yield return null;

                bool hasSnap = bridge.HasSnapshot;
                int alive = bridge.ActiveParticleCount;
                bridge.particlesPaused = true;
                renderer.m_OpacityScale = 0f;   // personnage masque : particules seules
                yield return null;
                yield return null;
                yield return null;

                // A/B rigoureux : la MEME frame, avec puis sans particules. Le nombre de pixels qui
                // changent isole exactement les particules ; s'il est nul, elles ne sont pas dessinees
                // (occlusion par la profondeur du decor statique), pas "hors champ" ni "trop faibles".
                Color32[] withParticles = null;
                yield return CapturePixels(t => withParticles = t);
                string tag = $"OCC_particles_d{d:0.00}m";
                if (!logOnly && withParticles != null) SavePng(withParticles, tag + "_with");
                bridge.Clear();
                yield return null;
                yield return null;
                Color32[] withoutParticles = null;
                yield return CapturePixels(t => withoutParticles = t);
                if (!logOnly && withoutParticles != null) SavePng(withoutParticles, tag + "_without");

                int diff = DiffPixels(withParticles, withoutParticles, 8);
                _sb.AppendLine($"distance {d:0.000} m (f={f:0.00}) : snapshot={hasSnap} particules={alive} " +
                               $"| pixels de particules visibles = {diff} / {(withParticles != null ? withParticles.Length : 0)}");
            }

            // Retour a l'etat initial
            renderer.transform.position = _home;
            renderer.m_OpacityScale = 1f;
            bridge.Clear();
            bridge.particlesPaused = false;
            yield return null;

            result = _sb.ToString();
            Debug.Log("[SplatOcclusionDriver]\n" + result);
            running = false;
        }
    }
}
