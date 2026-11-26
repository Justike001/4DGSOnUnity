// SplatFX - Decor du laboratoire de particules
//
// Cree a l'execution un sol sombre et une grille, pour que les particules en
// dispersion soient lisibles (une grille donne l'echelle et la profondeur).
//
// Tout est genere par code : aucune texture ni materiau a versionner, rien a
// importer. La grille est une texture 256x256 tracee une fois puis tuee
// (point/line filter + wrap), appliquee a un quad horizontal avec le shader Unlit
// d'URP.

using UnityEngine;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Lab Grid")]
    [DisallowMultipleComponent]
    public class SplatFXLabGrid : MonoBehaviour
    {
        [Tooltip("Taille du sol en metres.")]
        [Min(1f)] public float floorSize = 24f;

        [Tooltip("Nombre de cases de grille sur le sol.")]
        [Min(1)] public int cells = 24;

        [Tooltip("Couleur du sol.")]
        public Color floorColor = new Color(0.055f, 0.058f, 0.064f, 1f);

        [Tooltip("Couleur des lignes de la grille.")]
        public Color lineColor = new Color(0.20f, 0.22f, 0.26f, 1f);

        [Tooltip("Couleur de la ligne centrale (reperes).")]
        public Color axisColor = new Color(0.30f, 0.42f, 0.55f, 1f);

        [Tooltip("Hauteur du sol (monde).")]
        public float floorY = 0f;

        [Tooltip("Fond de la camera en mode couleur unie.")]
        public bool applyCameraBackground = true;

        [Tooltip("Couleur de fond.")]
        public Color backgroundColor = new Color(0.086f, 0.090f, 0.098f, 1f);

        GameObject _floor;
        Texture2D _tex;
        Material _mat;

        void OnEnable() => Build();

        void OnDisable() => Teardown();

        public void Build()
        {
            if (applyCameraBackground)
            {
                var cam = Camera.main;
                if (cam != null)
                {
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = backgroundColor;
                }
            }

            if (_floor != null) return;

            _tex = BuildGridTexture();
            _mat = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color"))
            {
                name = "SplatFXLabGridMat",
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _tex
            };
            if (_mat.HasProperty("_BaseColor")) _mat.SetColor("_BaseColor", Color.white);
            if (_mat.HasProperty("_Color")) _mat.SetColor("_Color", Color.white);
            if (_mat.HasProperty("_BaseMap")) _mat.SetTexture("_BaseMap", _tex);
            if (_mat.HasProperty("_BaseMap"))
                _mat.SetTextureScale("_BaseMap", new Vector2(cells, cells));

            _floor = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _floor.name = "__LabFloor";
            _floor.hideFlags = HideFlags.DontSave;
            var col = _floor.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);
            _floor.transform.SetPositionAndRotation(
                new Vector3(0f, floorY, 0f), Quaternion.Euler(90f, 0f, 0f));
            _floor.transform.localScale = Vector3.one * floorSize;
            _floor.transform.SetParent(transform, true);
            var mr = _floor.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = _mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        Texture2D BuildGridTexture()
        {
            const int S = 256;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, true, false)
            {
                name = "SplatFXLabGridTex",
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 8
            };
            var px = new Color32[S * S];
            Color32 bg = floorColor;
            Color32 line = lineColor;
            Color32 axis = axisColor;
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    bool onLineX = x < 3 || x >= S - 3;
                    bool onLineY = y < 3 || y >= S - 3;
                    Color32 c = bg;
                    if (onLineX || onLineY) c = line;
                    // reperes d'axe au milieu de la texture
                    if (x >= S / 2 - 2 && x < S / 2 + 2) c = axis;
                    if (y >= S / 2 - 2 && y < S / 2 + 2) c = axis;
                    px[y * S + x] = c;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            return tex;
        }

        void Teardown()
        {
            if (_floor != null) { DestroyImmediate(_floor); _floor = null; }
            if (_mat != null) { DestroyImmediate(_mat); _mat = null; }
            if (_tex != null) { DestroyImmediate(_tex); _tex = null; }
        }
    }
}
