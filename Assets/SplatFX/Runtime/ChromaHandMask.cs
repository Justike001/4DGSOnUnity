using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace SplatFX
{
    /// <summary>
    /// Inside the 3DGS dorm, temporarily replaces the tracked hand mesh materials
    /// with a flat key colour. PICO Connect's VST chroma key swaps those pixels for
    /// the headset camera view of the real hands. The silhouette is slightly inset
    /// along its normals so the keyed window does not spill onto the real room
    /// around the hand.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ChromaHandMask : MonoBehaviour
    {
        [SerializeField, Range(0f, 8f)]
        float insetMillimetres = 2f;

        [SerializeField]
        Color keyColor = new Color(1f, 0f, 1f, 1f);

        public bool Active { get; private set; }
        public int HandCount => handRenderers.Count;
        public float InsetMillimetres => insetMillimetres;

        readonly List<Renderer> handRenderers = new List<Renderer>();
        readonly List<Material[]> originalMaterials = new List<Material[]>();
        Material maskMaterial;
        bool captured;
        float nextScan;

        /// <summary>Creates or updates the mask component on the album host.</summary>
        public static ChromaHandMask Ensure(GameObject host, Color colour, float insetMm)
        {
            var mask = host.GetComponent<ChromaHandMask>();
            if (mask == null) mask = host.AddComponent<ChromaHandMask>();
            mask.Configure(colour, insetMm);
            return mask;
        }

        public void Configure(Color colour, float insetMm)
        {
            keyColor = new Color(colour.r, colour.g, colour.b, 1f);
            insetMillimetres = Mathf.Clamp(insetMm, 0f, 8f);
            if (maskMaterial != null) ApplyMaterial();
        }

        public void SetActive(bool on)
        {
            if (on == Active) return;
            if (!on)
            {
                Restore();
                return;
            }

            EnsureMaterial();
            if (maskMaterial == null) return;

            if (!captured || !AllRenderersAlive())
            {
                if (Time.unscaledTime < nextScan) return;
                nextScan = Time.unscaledTime + .5f;
                Capture();
                if (handRenderers.Count == 0) return;
            }

            for (int i = 0; i < handRenderers.Count; i++)
            {
                var renderer = handRenderers[i];
                if (renderer == null) continue;
                var original = originalMaterials[i];
                int count = Mathf.Max(1, original.Length);
                var fill = new Material[count];
                for (int j = 0; j < count; j++)
                    fill[j] = IsDepthOnly(original.Length > j ? original[j] : null)
                        ? original[j] : maskMaterial;
                renderer.sharedMaterials = fill;
            }
            Active = true;
            Debug.Log($"[SplatFX] Chroma hand mask ON ({handRenderers.Count} hands, inset {insetMillimetres:0.##} mm)");
        }

        void Restore()
        {
            for (int i = 0; i < handRenderers.Count; i++)
            {
                var renderer = handRenderers[i];
                if (renderer != null && i < originalMaterials.Count)
                    renderer.sharedMaterials = originalMaterials[i];
            }
            if (Active)
                Debug.Log("[SplatFX] Chroma hand mask OFF");
            Active = false;
        }

        bool AllRenderersAlive()
        {
            if (handRenderers.Count == 0) return false;
            for (int i = 0; i < handRenderers.Count; i++)
                if (handRenderers[i] == null) return false;
            return true;
        }

        void Capture()
        {
            handRenderers.Clear();
            originalMaterials.Clear();

            // The XR Hands prefab owns one SkinnedMeshRenderer per hand through
            // XRHandMeshController; this is the exact mesh that was visible before.
            foreach (var controller in FindObjectsByType<XRHandMeshController>(
                         FindObjectsInactive.Include))
            {
                if (controller == null) continue;
                AddRenderer(controller.handMeshRenderer);
            }

            // Fallback if the scene was assembled without XRHandMeshController.
            if (handRenderers.Count == 0)
            {
                foreach (var name in new[] { "Left tracked hand", "Right tracked hand" })
                {
                    var go = GameObject.Find(name);
                    if (go == null) continue;
                    foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
                        AddRenderer(renderer);
                }
            }

            captured = handRenderers.Count > 0;
        }

        static bool IsDepthOnly(Material material)
        {
            if (material == null) return false;
            if (material.name == "DepthOnly") return true;
            return material.shader != null && material.shader.name == "Unlit/DepthOnly";
        }

        void AddRenderer(Renderer renderer)
        {
            if (renderer == null || handRenderers.Contains(renderer)) return;
            var materials = renderer.sharedMaterials;
            var copy = new Material[materials.Length];
            System.Array.Copy(materials, copy, materials.Length);
            handRenderers.Add(renderer);
            originalMaterials.Add(copy);
        }

        void EnsureMaterial()
        {
            if (maskMaterial != null)
            {
                ApplyMaterial();
                return;
            }

            Shader shader = Resources.Load<Shader>("ChromaMask");
            if (shader == null) shader = Shader.Find("SplatFX/ChromaMask");
            bool fallback = shader == null;
            if (fallback) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null)
            {
                Debug.LogWarning("[SplatFX] Chroma hand mask shader is missing.");
                return;
            }

            maskMaterial = new Material(shader)
            {
                name = "ChromaHandMask (runtime)",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!fallback)
            {
                ApplyMaterial();
                return;
            }

            // Fallback keeps the feature working without the custom inset shader.
            if (maskMaterial.HasProperty("_BaseColor")) maskMaterial.SetColor("_BaseColor", keyColor);
            if (maskMaterial.HasProperty("_Color")) maskMaterial.SetColor("_Color", keyColor);
            if (maskMaterial.HasProperty("_Surface")) maskMaterial.SetFloat("_Surface", 0f);
            if (maskMaterial.HasProperty("_ZWrite")) maskMaterial.SetFloat("_ZWrite", 1f);
            if (maskMaterial.HasProperty("_Cull")) maskMaterial.SetFloat("_Cull", 2f);
            Debug.LogWarning("[SplatFX] ChromaMask shader missing; using non-inset fallback material.");
        }

        void ApplyMaterial()
        {
            if (maskMaterial == null) return;
            if (maskMaterial.HasProperty("_Color")) maskMaterial.SetColor("_Color", keyColor);
            if (maskMaterial.HasProperty("_Inset")) maskMaterial.SetFloat("_Inset", insetMillimetres * .001f);
        }

        void OnDisable()
        {
            Restore();
        }

        void OnDestroy()
        {
            Restore();
            if (maskMaterial != null)
            {
                Destroy(maskMaterial);
                maskMaterial = null;
            }
        }
    }
}
