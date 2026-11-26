// SplatFX - Main virtuelle (sphere 3D deplacable a la souris)
//
// Sert d'origine d'interaction au champ de position. Se deplace reellement en 3D,
// pas seulement dans le plan de projection du personnage :
//
//   clic gauche sur la sphere + glisser  -> deplacement dans le plan face camera
//                                           (perpendiculaire a l'axe de visee)
//   molette pendant le glisser          -> deplacement le long de l'axe de visee
//
// ENTREE : les evenements viennent de OnGUI (Event.current), pas de UnityEngine.Input
// ni de UnityEngine.InputSystem. Raison : le projet est regle sur le nouveau systeme
// d'entree, ou UnityEngine.Input leve une exception ; et surtout Event.current est le
// seul canal garanti dans la Game View en mode edition comme en Play, quel que soit
// le backend. Aucun package d'entree n'est donc requis ici.
//
// Ce composant ne touche pas au rendu : il ne fait que deplacer son Transform.

using UnityEngine;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Hand")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatFXHand : MonoBehaviour
    {
        [Tooltip("Camera utilisee pour le picking. Vide : Camera.main.")]
        public Camera viewCamera;

        [Tooltip("Rayon visuel de la sphere (m). Petit = marqueur discret.")]
        [Min(0.005f)] public float visualRadius = 0.03f;

        [Tooltip("Multiplicateur du rayon de selection (facilite l'attrape).")]
        [Min(1f)] public float pickRadiusScale = 6f;

        [Tooltip("Sensibilite de la molette en profondeur (fraction de la distance par cran).")]
        public float depthScrollSpeed = 0.08f;

        [Tooltip("Afficher la sphere. Desactive : l'origine reste pilotable par le panneau.")]
        public bool showSphere = true;

        /// <summary>Vrai quand la souris est au-dessus d'un element d'interface.</summary>
        public static bool PointerOverUI;

        /// <summary>Vrai pendant un glisser.</summary>
        public bool IsDragging => _dragging;

        Camera _cam;
        bool _dragging;
        Plane _dragPlane;
        Vector3 _grabOffset;
        int _dragButton = -1;

        MeshRenderer _meshRenderer;
        Material _material;

        void OnEnable()
        {
            if (viewCamera == null) viewCamera = Camera.main;
            EnsureVisual();
        }

        void OnDisable() => _dragging = false;

        void OnValidate()
        {
            if (!Application.isPlaying) EnsureVisual();
        }

        /// <summary>Cree (ou remet a l'echelle) la sphere visible.</summary>
        public void EnsureVisual()
        {
            var child = transform.Find("__HandVisual");
            if (child == null)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                go.name = "__HandVisual";
                go.transform.SetParent(transform, false);
                var col = go.GetComponent<Collider>();
                if (col != null) DestroyImmediate(col);
                child = go.transform;
            }
            // Toujours re-appliquer : visualRadius peut changer sans recreer l'objet.
            child.localPosition = Vector3.zero;
            child.localScale = Vector3.one * (visualRadius * 2f);

            if (_meshRenderer == null)
                _meshRenderer = child.GetComponent<MeshRenderer>();
            // Le materiau est cree a l'execution (HideAndDontSave) : il ne survit pas a
            // un rechargement de scene ni a un rechargement de domaine. On le recree des
            // qu'il manque ou qu'il n'est plus le notre, sinon la sphere apparait
            // magenta ou blanche apres un rechargement.
            if (_meshRenderer != null &&
                (_meshRenderer.sharedMaterial == null || _meshRenderer.sharedMaterial.name != "SplatFXHandMat"))
            {
                _meshRenderer.sharedMaterial = CreateHandMaterial();
                _meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _meshRenderer.receiveShadows = false;
            }
        }

        static Material CreateHandMaterial()
        {
            var sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            var m = new Material(sh) { name = "SplatFXHandMat", hideFlags = HideFlags.HideAndDontSave };
            // Cyan sature : le marqueur doit se lire comme un point, pas comme un trou
            // dans le personnage. (La transparence URP n'est pas garantie selon le
            // reglage de surface, donc on ne compte pas dessus pour la discretion :
            // c'est la taille qui la donne.)
            Color tint = new Color(0.10f, 0.95f, 1f, 1f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
            if (m.HasProperty("_Surface"))
            {
                m.SetFloat("_Surface", 1f);   // transparent
                m.SetFloat("_Blend", 0f);
                m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            return m;
        }

        void Update()
        {
            if (viewCamera == null) viewCamera = Camera.main;
            _cam = viewCamera;
            if (_meshRenderer != null && _meshRenderer.enabled != showSphere)
                _meshRenderer.enabled = showSphere;
        }

        void OnGUI()
        {
            var e = Event.current;
            if (e == null) return;
            if (_cam == null) { _cam = viewCamera != null ? viewCamera : Camera.main; }
            if (_cam == null) return;

            // Coordonnees GUI (origine en haut a gauche) -> coordonnees ecran Unity.
            Vector2 screenPos = new Vector2(e.mousePosition.x, Screen.height - e.mousePosition.y);
            Ray ray = _cam.ScreenPointToRay(screenPos);

            switch (e.type)
            {
                case EventType.MouseDown:
                    if (PointerOverUI) return;
                    if (e.button != 0) return;
                    if (!RaySphere(ray, transform.position, visualRadius * Mathf.Max(1f, pickRadiusScale), out _))
                        return;
                    _dragging = true;
                    _dragButton = e.button;
                    _dragPlane = new Plane(-_cam.transform.forward, transform.position);
                    _grabOffset = _dragPlane.Raycast(ray, out float enter)
                        ? transform.position - ray.GetPoint(enter)
                        : Vector3.zero;
                    e.Use();
                    break;

                case EventType.MouseDrag:
                    if (!_dragging || e.button != _dragButton) return;
                    if (_dragPlane.Raycast(ray, out float enter2))
                        transform.position = ray.GetPoint(enter2) + _grabOffset;
                    e.Use();
                    break;

                case EventType.MouseUp:
                    if (!_dragging) return;
                    _dragging = false;
                    _dragButton = -1;
                    e.Use();
                    break;

                case EventType.ScrollWheel:
                    if (!_dragging) return;
                    // Molette : avancer ou reculer le long de l'axe de visee. Pas
                    // proportionnel a la distance pour rester utilisable de loin.
                    float dist = Vector3.Distance(_cam.transform.position, transform.position);
                    transform.position += _cam.transform.forward * (-e.delta.y * depthScrollSpeed * dist);
                    e.Use();
                    break;
            }
        }

        /// <summary>Test analytique rayon/sphere (pas besoin de collider).</summary>
        public static bool RaySphere(Ray ray, Vector3 center, float radius, out float distance)
        {
            distance = 0f;
            Vector3 oc = center - ray.origin;
            float tca = Vector3.Dot(oc, ray.direction);
            if (tca < 0f) return false;
            float d2 = Vector3.Dot(oc, oc) - tca * tca;
            float r2 = radius * radius;
            if (d2 > r2) return false;
            distance = tca - Mathf.Sqrt(Mathf.Max(0f, r2 - d2));
            return true;
        }

        void OnDrawGizmos()
        {
            Gizmos.color = new Color(0.2f, 0.78f, 1f, 0.55f);
            Gizmos.DrawWireSphere(transform.position, visualRadius * Mathf.Max(1f, pickRadiusScale));
            if (_dragging)
            {
                Gizmos.color = new Color(1f, 0.95f, 0.2f, 0.9f);
                Gizmos.DrawRay(transform.position, (_cam != null ? _cam.transform.forward : Vector3.forward) * 0.3f);
            }
        }
    }
}
