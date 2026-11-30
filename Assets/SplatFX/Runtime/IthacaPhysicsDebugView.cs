// ITHACA Phase 4.2 — collision debug view.
//
// Provides the five inspection modes required by the phase spec:
//   GaussianOnly                - room splats only (default boot state, matches previous phases)
//   CollisionOnly               - gaussians hidden, collision shell visible (opaque)
//   GaussianTransparentCollision- both visible, collision drawn semi-transparent to check overlap
//   ColliderWireframe           - collision shell drawn as a line mesh (subsampled) over the gaussians
//   WalkableFloor               - collision mesh hidden, walkable samples drawn as quads
//
// Everything is toggleable at runtime and never touches the gaussian renderer's asset,
// URP feature list or layer masks: it only enables/disables the renderer component and
// swaps debug materials on the collision MeshRenderer.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;

namespace SplatFX
{
    public class IthacaPhysicsDebugView : MonoBehaviour
    {
        public enum ViewMode
        {
            GaussianOnly = 0,
            CollisionOnly = 1,
            GaussianTransparentCollision = 2,
            ColliderWireframe = 3,
            WalkableFloor = 4,
        }

        [Header("References")]
        public GaussianSplatting4D.Runtime.GaussianSplatRenderer gaussianRenderer;
        public MeshRenderer collisionRenderer;
        public MeshFilter collisionFilter;
        public MeshCollider collisionCollider;

        [Header("Materials")]
        public Material opaqueMaterial;
        public Material transparentMaterial;
        public Material wireMaterial;
        public Material walkMaterial;

        [Header("State")]
        public ViewMode mode = ViewMode.GaussianOnly;
        public bool collisionColliderEnabledInAllModes = true;

        [Header("Walkable sampling")]
        public float walkSampleSpacing = 0.25f;
        public float walkProbeHeight = 1.2f;
        public int walkLayerMask = 1 << 9; // EnvironmentCollision
        public float walkMaxSlopeNormalY = 0.75f;
        public float walkMaxHeightDelta = 0.12f;

        Mesh _wireMesh;
        MeshFilter _wireFilter;
        MeshRenderer _wireRenderer;
        readonly List<GameObject> _walkQuads = new List<GameObject>();
        bool _walkBuilt;

        void Start()
        {
            EnsureWireObject();
            Apply(mode);
        }

        void Update()
        {
            // Desktop-only convenience keys; the project uses the Input System package exclusively,
            // so the legacy UnityEngine.Input API must not be used here.
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;
            if (kb.f1Key.wasPressedThisFrame) Apply(ViewMode.GaussianOnly);
            else if (kb.f2Key.wasPressedThisFrame) Apply(ViewMode.CollisionOnly);
            else if (kb.f3Key.wasPressedThisFrame) Apply(ViewMode.GaussianTransparentCollision);
            else if (kb.f4Key.wasPressedThisFrame) Apply(ViewMode.ColliderWireframe);
            else if (kb.f5Key.wasPressedThisFrame) Apply(ViewMode.WalkableFloor);
        }

        public void Apply(int modeIndex) => Apply((ViewMode)modeIndex);

        public void Apply(ViewMode newMode)
        {
            mode = newMode;
            if (gaussianRenderer != null)
                gaussianRenderer.enabled = newMode != ViewMode.CollisionOnly;

            if (collisionRenderer != null)
            {
                bool showMesh = newMode == ViewMode.CollisionOnly ||
                                newMode == ViewMode.GaussianTransparentCollision;
                collisionRenderer.enabled = showMesh;
                if (showMesh)
                {
                    collisionRenderer.sharedMaterial = newMode == ViewMode.CollisionOnly
                        ? opaqueMaterial : transparentMaterial;
                }
            }

            if (collisionCollider != null)
                collisionCollider.enabled = true; // collider stays active: movement must still be constrained

            if (_wireRenderer != null)
            {
                _wireRenderer.enabled = newMode == ViewMode.ColliderWireframe;
                if (newMode == ViewMode.ColliderWireframe) EnsureWireMesh();
            }

            bool showWalk = newMode == ViewMode.WalkableFloor;
            if (showWalk && !_walkBuilt) BuildWalkableSamples();
            for (int i = 0; i < _walkQuads.Count; i++)
                if (_walkQuads[i] != null) _walkQuads[i].SetActive(showWalk);
        }

        void EnsureWireObject()
        {
            if (collisionFilter == null && collisionRenderer != null)
                collisionFilter = collisionRenderer.GetComponent<MeshFilter>();
            if (collisionFilter == null) return;

            var go = new GameObject("CollisionWireDebug");
            go.transform.SetParent(collisionFilter.transform, false);
            go.layer = LayerMask.NameToLayer("DebugCollisionView");
            _wireFilter = go.AddComponent<MeshFilter>();
            _wireRenderer = go.AddComponent<MeshRenderer>();
            _wireRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _wireRenderer.receiveShadows = false;
            _wireRenderer.sharedMaterial = wireMaterial;
            _wireRenderer.enabled = false;
        }

        void EnsureWireMesh()
        {
            if (_wireMesh != null || collisionFilter == null || collisionFilter.sharedMesh == null) return;
            _wireMesh = BuildWireMesh(collisionFilter.sharedMesh, 60000);
            _wireFilter.sharedMesh = _wireMesh;
        }

        /// <summary>Subsampled edge extraction so the wireframe stays cheap at runtime.</summary>
        public static Mesh BuildWireMesh(Mesh source, int maxLines)
        {
            var tris = source.triangles;
            var verts = source.vertices;
            int triCount = tris.Length / 3;
            int step = Mathf.Max(1, Mathf.CeilToInt(triCount / (float)Mathf.Max(1, maxLines)));
            var lines = new List<Vector3>(maxLines * 2);
            for (int t = 0; t < triCount; t += step)
            {
                int i0 = tris[t * 3 + 0], i1 = tris[t * 3 + 1], i2 = tris[t * 3 + 2];
                lines.Add(verts[i0]); lines.Add(verts[i1]);
                lines.Add(verts[i1]); lines.Add(verts[i2]);
                lines.Add(verts[i2]); lines.Add(verts[i0]);
                if (lines.Count >= maxLines * 2) break;
            }
            var m = new Mesh { name = "CollisionWire" };
            m.indexFormat = lines.Count > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            m.SetVertices(lines);
            var idx = new int[lines.Count];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            m.SetIndices(idx, MeshTopology.Lines, 0);
            m.RecalculateBounds();
            return m;
        }

        public void BuildWalkableSamples()
        {
            _walkBuilt = true;
            foreach (var q in _walkQuads) if (q != null) Destroy(q);
            _walkQuads.Clear();

            Bounds b = collisionFilter != null && collisionFilter.sharedMesh != null
                ? collisionFilter.sharedMesh.bounds
                : new Bounds(Vector3.zero, Vector3.one * 6f);
            // Only sample the floor band: improves the mesh slightly, keeps the probe grid small.
            float floorY = float.MaxValue;
            // Establish the floor height from the collision mesh itself (lowest hit along -Y),
            // then sample within +/-0.5 m of it so that tables and beds are not painted as floor.
            if (Physics.Raycast(new Vector3(b.center.x, b.max.y + 1f, b.center.z), Vector3.down,
                                out RaycastHit hit, 50f, walkLayerMask))
            {
                // Keep casting downward through the room to find the lowest surface along the centre line.
                floorY = float.MaxValue;
                var origin = new Vector3(b.center.x, b.max.y + 1f, b.center.z);
                for (int i = 0; i < 12; i++)
                {
                    if (!Physics.Raycast(origin, Vector3.down, out RaycastHit h2, 50f, walkLayerMask)) break;
                    floorY = Mathf.Min(floorY, h2.point.y);
                    origin = h2.point + Vector3.down * 0.02f;
                }
                if (floorY == float.MaxValue) floorY = b.min.y;
            }
            else
            {
                floorY = b.min.y;
            }

            int n = 0;
            for (float x = b.min.x; x <= b.max.x; x += walkSampleSpacing)
            {
                for (float z = b.min.z; z <= b.max.z; z += walkSampleSpacing)
                {
                    var top = new Vector3(x, floorY + walkProbeHeight, z);
                    if (!Physics.Raycast(top, Vector3.down, out RaycastHit h, walkProbeHeight + 1.2f, walkLayerMask))
                        continue;
                    if (h.normal.y < walkMaxSlopeNormalY) continue;
                    if (Mathf.Abs(h.point.y - floorY) > walkMaxHeightDelta) continue;
                    var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    q.name = "Walkable";
                    Destroy(q.GetComponent<Collider>());
                    q.transform.SetParent(transform, false);
                    q.transform.position = h.point + Vector3.up * 0.01f;
                    q.transform.rotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);
                    q.transform.localScale = new Vector3(walkSampleSpacing * 0.8f, walkSampleSpacing * 0.8f, 1f);
                    q.layer = LayerMask.NameToLayer("DebugCollisionView");
                    var r = q.GetComponent<MeshRenderer>();
                    r.sharedMaterial = walkMaterial;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    q.SetActive(false);
                    _walkQuads.Add(q);
                    n++;
                }
            }
            Debug.Log($"[ITHACA 4.2] WalkableFloor: {n} samples, floorY={floorY:F3}");
        }
    }
}
