// ITHACA Phase 4.2 — dynamic 4DGS collision/interaction proxies.
//
// Three levels, per the phase spec:
//   L0 Actor Interaction Volume : capsule trigger sized from the actor's real bounds.
//                                 Used for proximity, memory activation and SplatFX targeting.
//                                 Never blocks the XR rig (PlayerBody <-> MemoryInteraction is
//                                 disabled in the physics matrix).
//   L1 Touch Proxy              : head / torso / arms / lower-body triggers derived from the
//                                 actor bounds. These are *proportion estimates*, not tracked
//                                 joints; the component exposes that limitation explicitly.
//   L2 Frozen Gaussian Mesh     : a real MeshCollider generated from the gaussians evaluated at
//                                 a single time (t = 0.5 by default). Only valid while the actor
//                                 is frozen at that exact time; playback/scrub disables it and
//                                 falls back to L0/L1. No per-frame mesh generation.

using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;

namespace SplatFX
{
    public class IthacaActorProxies : MonoBehaviour
    {
        [Header("Source")]
        public SplatTemporalActor temporalActor;
        public Transform actorRoot;

        [Header("L0 — interaction volume")]
        public CapsuleCollider interactionVolume;
        public Vector3 actorSize = new Vector3(0.70f, 2.17f, 1.43f);

        [Header("L1 — body parts")]
        public Collider headProxy;
        public Collider torsoProxy;
        public Collider armsProxy;
        public Collider lowerProxy;

        [Header("L2 — frozen mesh")]
        public MeshCollider frozenMeshCollider;
        public float frozenTime = 0.5f;
        [Range(0f, 0.01f)] public float frozenTimeTolerance = 0.0025f;
        public bool frozenMeshBlocksPlayer = false;

        [Header("SplatFX feed")]
        public SplatFXController fxController;
        public Transform interactionPoint;
        public float maxSelectDistance = 6f;

        [Header("State (read-only)")]
        public bool frozenMeshActive;
        public string lastSelection = "";
        public int interactionLayerMask = (1 << 11) | (1 << 12); // MemoryInteraction | MemoryFrozenMesh
        public int occluderLayerMask = 1 << 9;                   // EnvironmentCollision

        void Awake()
        {
            if (actorRoot == null) actorRoot = transform;
            if (interactionPoint == null)
            {
                var go = new GameObject("InteractionPoint");
                go.transform.SetParent(transform, false);
                interactionPoint = go.transform;
            }
        }

        void Update()
        {
            UpdateFrozenMeshValidity();
        }

        /// <summary>L2 is only useful while the pose is exactly the one it was built from.</summary>
        public void UpdateFrozenMeshValidity()
        {
            if (frozenMeshCollider == null) return;
            bool valid = temporalActor == null
                ? true
                : (!temporalActor.playing && Mathf.Abs(temporalActor.time - frozenTime) <= frozenTimeTolerance);
            if (valid != frozenMeshActive)
            {
                frozenMeshActive = valid;
                frozenMeshCollider.enabled = valid;
                if (!valid) lastSelection = "frozen mesh disabled (pose mismatch)";
                Debug.Log($"[ITHACA 4.2] L2 frozen mesh {(valid ? "ENABLED" : "DISABLED")} " +
                          $"(t={(temporalActor != null ? temporalActor.time.ToString("F4") : "n/a")}, frozen={frozenTime:F2})");
            }
        }

        /// <summary>
        /// Ray selection that respects walls: the environment is checked first, so a wall between
        /// the controller and the actor blocks selection (required by the physics-layer rules).
        /// </summary>
        public bool TrySelect(Vector3 origin, Vector3 direction, out RaycastHit hit, out string reason)
        {
            hit = default;
            if (Physics.Raycast(origin, direction, out RaycastHit wallHit, maxSelectDistance, occluderLayerMask))
            {
                // Only accept the actor when it is in front of the wall.
                if (!Physics.Raycast(origin, direction, out RaycastHit actorHit, wallHit.distance, interactionLayerMask))
                {
                    reason = $"blocked by environment at {wallHit.distance:F2} m ({wallHit.collider.name})";
                    lastSelection = reason;
                    return false;
                }
                hit = actorHit;
                reason = $"hit {actorHit.collider.name} at {actorHit.distance:F2} m (in front of wall)";
                lastSelection = reason;
                Commit(hit);
                return true;
            }

            if (!Physics.Raycast(origin, direction, out RaycastHit h, maxSelectDistance, interactionLayerMask))
            {
                reason = "no actor proxy in range";
                lastSelection = reason;
                return false;
            }
            hit = h;
            reason = $"hit {h.collider.name} at {h.distance:F2} m";
            lastSelection = reason;
            Commit(hit);
            return true;
        }

        void Commit(RaycastHit hit)
        {
            interactionPoint.position = hit.point;
            if (fxController != null)
            {
                fxController.interactionOrigin = interactionPoint;
                if (fxController.target == null && temporalActor != null)
                    fxController.target = temporalActor.renderer;
            }
        }
    }
}
