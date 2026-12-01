// ITHACA Phase 4.2.1 — collision set switch (Auto mesh  <->  Hybrid).
//
// The phase 4.2.1 analysis shows the automatic voxel shell leaves almost no standable floor for the
// shipped controller (13 cells of 815 inside the room footprint), while the hybrid box proxies
// fitted to the visible gaussians roughly decuple that (117 cells). Both are delivered; this
// component guarantees exactly one set is active and never two overlapping ones.

using UnityEngine;

namespace SplatFX
{
    public class IthacaCollisionModeSwitch : MonoBehaviour
    {
        public enum Mode { AutoMesh = 0, Hybrid = 1 }

        [Header("Collision sets (exactly one active)")]
        public GameObject autoMeshSet;      // RoomCollisionMesh  (+ RoomCollisionMesh_GeoOnly stays off)
        public GameObject hybridSet;        // HybridCollision (boxes fitted to visible obstacles)
        public GameObject floorFallback;    // only needed by the auto mesh

        [Header("State")]
        public Mode mode = Mode.Hybrid;
        public bool hybridAvailable;

        void Start()
        {
            hybridAvailable = hybridSet != null && hybridSet.transform.childCount > 2;
            Apply(mode);
        }

        public void SetMode(int m) => Apply((Mode)Mathf.Clamp(m, 0, 1));

        public void Apply(Mode m)
        {
            bool useHybrid = m == Mode.Hybrid && hybridAvailable;
            mode = useHybrid ? Mode.Hybrid : Mode.AutoMesh;

            if (autoMeshSet != null) autoMeshSet.SetActive(!useHybrid);
            if (hybridSet != null) hybridSet.SetActive(useHybrid);
            if (floorFallback != null) floorFallback.SetActive(!useHybrid);   // hybrid brings its own floor

            Physics.SyncTransforms();
            Debug.Log($"[ITHACA 4.2.1] collision mode = {mode} (auto={(autoMeshSet != null ? autoMeshSet.activeSelf : false)}, hybrid={(hybridSet != null ? hybridSet.activeSelf : false)})");
        }

        public string Describe()
        {
            if (!hybridAvailable) return "collision: auto mesh (hybrid not built)";
            return "collision: " + (mode == Mode.Hybrid ? "hybrid boxes" : "auto mesh");
        }
    }
}
