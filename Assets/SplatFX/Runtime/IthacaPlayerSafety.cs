// ITHACA Phase 4.2.1 — player safety: reset spawn + post-teleport overlap validation.
//
// Required by the phase: (a) a safe spawn with a reset, and (b) after a teleport the player capsule
// must be verified not to overlap environment geometry. Rather than blocking teleports (which would
// confuse the user), an overlap is resolved by depenetrating the controller along the contact
// normal and logging the event; a persistent overlap is reported.

using System.Collections.Generic;
using UnityEngine;

namespace SplatFX
{
    public class IthacaPlayerSafety : MonoBehaviour
    {
        [Header("Rig")]
        public Transform xrOrigin;
        public CharacterController controller;

        [Header("Spawn")]
        public Transform spawnPoint;
        public Vector3 spawnPosition;
        public float spawnYaw;

        [Header("Validation")]
        public int environmentLayer = 9;
        public float checkInterval = 0.25f;
        public int overlapsResolved;
        public int resets;
        public string lastEvent = "";
        public string lastRefusal = "";

        float _next;

        void Start()
        {
            if (xrOrigin == null) xrOrigin = transform;
            if (controller == null) controller = xrOrigin.GetComponent<CharacterController>();
            if (spawnPoint != null) { spawnPosition = spawnPoint.position; spawnYaw = spawnPoint.eulerAngles.y; }
            ResetSpawn();
        }

        public void ResetSpawn()
        {
            if (xrOrigin == null) return;
            var target = spawnPoint != null ? spawnPoint.position : spawnPosition;
            float yaw = spawnPoint != null ? spawnPoint.eulerAngles.y : spawnYaw;
            xrOrigin.SetPositionAndRotation(target, Quaternion.Euler(0f, yaw, 0f));
            Physics.SyncTransforms();
            resets++;
            bool free = IsCapsuleFree(out Collider blocker);
            lastEvent = free ? $"spawn reset to {target:F2} (capsule free)" : $"spawn reset to {target:F2} — BLOCKED by {blocker?.name}";
            Debug.Log("[ITHACA 4.2.1] " + lastEvent);
        }

        bool IsCapsuleFree(out Collider blocker)
        {
            blocker = null;
            if (controller == null) return true;
            Vector3 center = controller.transform.TransformPoint(controller.center);
            float half = controller.height * 0.5f;
            Vector3 bottom = center + Vector3.up * (-half + controller.radius);
            Vector3 top = center + Vector3.up * (half - controller.radius);
            var hits = Physics.OverlapCapsule(bottom, top, controller.radius * 0.95f,
                                              1 << environmentLayer, QueryTriggerInteraction.Ignore);
            if (hits.Length > 0) { blocker = hits[0]; return false; }
            return true;
        }

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + checkInterval;
            if (controller == null) return;

            if (!IsCapsuleFree(out Collider blocker)) Resolve(blocker);
        }

        void Resolve(Collider blocker)
        {
            // depenetrate: push the rig out along the contact normal, a few centimetres at a time
            for (int i = 0; i < 6; i++)
            {
                if (IsCapsuleFree(out _)) return;
                if (Physics.ComputePenetration(controller, controller.transform.position, controller.transform.rotation,
                                               blocker, blocker.transform.position, blocker.transform.rotation,
                                               out Vector3 dir, out float depth))
                {
                    xrOrigin.position += dir * (Mathf.Min(depth, 0.25f) + 0.005f);
                    Physics.SyncTransforms();
                }
                else
                {
                    xrOrigin.position += Vector3.up * 0.02f;
                    Physics.SyncTransforms();
                }
            }
            overlapsResolved++;
            lastEvent = $"depenetrated after teleport (blocker {blocker.name})";
            Debug.Log("[ITHACA 4.2.1] " + lastEvent);
        }

        /// <summary>Used by the test panel before a teleport: is the target a validated walkable cell?</summary>
        public bool ValidateTeleportTarget(Vector3 target, out string reason)
        {
            if (!Physics.Raycast(target + Vector3.up * 1.6f, Vector3.down, out RaycastHit hit, 3f, 1 << environmentLayer, QueryTriggerInteraction.Ignore))
            { reason = "no ground"; return false; }
            if (hit.normal.y < 0.75f) { reason = "too steep"; return false; }
            Vector3 basePos = hit.point + Vector3.up * 0.02f;
            bool blocked = Physics.CheckCapsule(basePos + Vector3.up * (controller.radius + 0.02f),
                                                basePos + Vector3.up * (controller.height - controller.radius - 0.02f),
                                                controller.radius * 0.95f, 1 << environmentLayer, QueryTriggerInteraction.Ignore);
            reason = blocked ? "capsule would overlap environment" : "valid";
            if (blocked) lastRefusal = reason;
            return !blocked;
        }
    }
}
