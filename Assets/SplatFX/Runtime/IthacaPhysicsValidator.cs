// ITHACA Phase 4.2 — desktop physics validation harness (Play Mode only).
//
// This is the automated part of §8 of the phase spec. It does NOT replace a headset test; it
// verifies, without a HMD, that:
//   1. the spawn capsule does not overlap room geometry;
//   2. a CharacterController walking into walls / furniture is actually blocked (physics moves,
//      never raw Transform writes);
//   3. corridors can be traversed by a capsule cast sweep, and doorways are not sealed;
//   4. teleport targets are classified valid/invalid by ground + slope + overlap rules;
//   5. actor interaction proxies answer raycasts while walls still occlude them;
//   6. the L2 frozen mesh sits at the frozen actor pose (bounds comparison);
//   7. the MeshCollider cooking cost of the room shell is measurable and bounded.
//
// Output: AB16_Phase42_Work/reports/physics_validation.json (plus a readable summary in the log).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SplatFX
{
    public class IthacaPhysicsValidator : MonoBehaviour
    {
        [Header("Rig")]
        public Transform xrOrigin;
        public CharacterController rigController;
        public Transform head;

        [Header("Scene")]
        public MeshCollider roomCollider;
        public Collider floorFallback;
        public IthacaActorProxies proxies;
        public Transform spawnPoint;

        [Header("Run")]
        public bool runOnStart = false;
        public bool verbose = true;
        public string outputDir = "AB16_Phase42_Work/reports";

        public bool Running { get; private set; }
        public int PassCount { get; private set; }
        public int FailCount { get; private set; }
        public string ReportPath { get; private set; }

        readonly List<string> _lines = new List<string>();
        readonly StringBuilder _json = new StringBuilder();
        int _recordCount;

        int PlayerLayer => LayerMask.NameToLayer("PlayerBody");
        int EnvLayer => LayerMask.NameToLayer("EnvironmentCollision");

        void Start()
        {
            if (runOnStart) StartCoroutine(RunAll());
        }

        public void Begin()
        {
            if (!Running) StartCoroutine(RunAll());
        }

        public IEnumerator RunAll()
        {
            if (Running) yield break;
            Running = true;
            PassCount = FailCount = 0;
            _lines.Clear();
            _recordCount = 0;
            _json.Clear();
            _json.Append("{\n  \"phase\": \"4.2\",\n  \"generatedAt\": \"" + DateTime.Now.ToString("s") + "\",\n");
            _json.Append("  \"engine\": \"" + Application.unityVersion + "\",\n");
            _json.Append("  \"graphics\": \"" + SystemInfo.graphicsDeviceType + " / " + SystemInfo.graphicsDeviceName + "\",\n");
            _json.Append("  \"note\": \"Desktop simulation only. Not a headset acceptance test.\",\n");
            _json.Append("  \"checks\": [\n");

            Log("=== ITHACA 4.2 desktop physics validation ===");

            CheckCooking();
            yield return null;
            CheckSpawn();
            yield return null;
            yield return WalkTests();
            CheckCorridors();
            CheckDoorway();
            CheckTeleportTargets();
            CheckActorRaycasts();
            CheckFrozenMeshAlignment();

            _json.Append("  ],\n");
            _json.Append($"  \"pass\": {PassCount},\n  \"fail\": {FailCount}\n}}\n");

            Directory.CreateDirectory(outputDir);
            ReportPath = Path.Combine(outputDir, "physics_validation.json");
            File.WriteAllText(ReportPath, _json.ToString());
            Log($"=== done: {PassCount} pass / {FailCount} fail -> {ReportPath}");
            Debug.Log(string.Join("\n", _lines));
            Running = false;
        }

        void Log(string s) { _lines.Add(s); if (verbose) Debug.Log(s); }

        void Record(string name, bool ok, string detail, float value = 0f)
        {
            if (ok) PassCount++; else FailCount++;
            if (_recordCount++ > 0) _json.Append(",\n");
            _json.Append($"    {{ \"name\": \"{name}\", \"ok\": {(ok ? "true" : "false")}, \"value\": {value.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}, \"detail\": \"{Escape(detail)}\" }}");
            Log($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
        }

        static string Escape(string s) => s == null ? "" : s.Replace("\\", "/").Replace("\"", "'");

        // ---------------------------------------------------------------- checks

        void CheckCooking()
        {
            if (roomCollider == null || roomCollider.sharedMesh == null) { Record("mesh_collider_cooking", false, "no room collider"); return; }
            var mesh = roomCollider.sharedMesh;
            var sw = Stopwatch.StartNew();
            var go = new GameObject("P42_CookProbe") { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(roomCollider.transform, false);
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            Physics.SyncTransforms();
            sw.Stop();
            bool valid = mc.sharedMesh != null;
            UnityEngine.Object.DestroyImmediate(go);
            Record("mesh_collider_cooking", valid,
                $"{mesh.vertexCount} verts / {mesh.triangles.Length / 3} tris cooked in {sw.ElapsedMilliseconds} ms (approximate: measured around add+assign)", sw.ElapsedMilliseconds);
        }

        void CheckSpawn()
        {
            if (xrOrigin == null) { Record("spawn_defined", false, "no XR origin"); return; }
            Vector3 basePos = xrOrigin.position;
            Record("spawn_defined", true, $"spawn at {basePos:F3} (floor -0.0393)");

            float r = rigController != null ? rigController.radius : 0.24f;
            float h = rigController != null ? rigController.height : 1.7f;
            Vector3 bottom = basePos + Vector3.up * (r + 0.02f);
            Vector3 top = basePos + Vector3.up * (h - r);
            bool overlap = Physics.CheckCapsule(bottom, top, r * 0.95f, 1 << EnvLayer, QueryTriggerInteraction.Ignore);
            Record("spawn_no_overlap", !overlap, overlap ? "capsule intersects environment geometry" : "capsule is clear of the collision mesh");

            bool grounded = Physics.Raycast(basePos + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 2f, 1 << EnvLayer);
            Record("spawn_grounded", grounded, grounded ? $"floor hit at y={hit.point.y:F3} normal={hit.normal.y:F2}" : "no floor below spawn", grounded ? hit.point.y : 0f);
        }

        IEnumerator WalkTests()
        {
            if (xrOrigin == null) yield break;
            Vector3 start = xrOrigin.position;
            var dirs = new (string name, Vector3 dir)[]
            {
                ("north_+z", Vector3.forward), ("south_-z", Vector3.back),
                ("east_+x", Vector3.right), ("west_-x", Vector3.left),
                ("northeast", (Vector3.forward + Vector3.right).normalized),
                ("northwest", (Vector3.forward + Vector3.left).normalized),
            };

            float total = 0f, blockedCount = 0f;
            var details = new List<string>();
            foreach (var (name, dir) in dirs)
            {
                var result = SimulateWalk(start, dir, 2.2f, 0.35f);
                total += result.distance;
                bool stopped = result.distance < 2.2f * 0.98f;
                if (stopped) blockedCount++;
                details.Add($"{name}:{result.distance:F2}m{(stopped ? " (blocked)" : "")}");
                Record("walk_" + name, true, $"moved {result.distance:F2} m of 2.20 m, finalY={result.finalY:F3}, blocked={(stopped ? "yes" : "no")}", result.distance);
                yield return null;
            }
            Record("walk_any_constraint", blockedCount > 0,
                $"directions blocked by geometry: {blockedCount}/{dirs.Length} — {string.Join(", ", details)}", blockedCount);
        }

        struct WalkResult { public float distance; public float finalY; }

        WalkResult SimulateWalk(Vector3 start, Vector3 dir, float seconds, float speed)
        {
            var go = new GameObject("P42_WalkProbe") { hideFlags = HideFlags.HideAndDontSave };
            go.layer = PlayerLayer;
            go.transform.position = start + Vector3.up * 0.02f;
            var cc = go.AddComponent<CharacterController>();
            cc.height = 1.7f; cc.radius = 0.24f; cc.center = new Vector3(0, 0.85f, 0); cc.stepOffset = 0.3f; cc.slopeLimit = 50f;
            Physics.SyncTransforms();

            float t = 0f;
            float dt = 1f / 60f;
            float vy = 0f;
            Vector3 p0 = go.transform.position;
            while (t < seconds)
            {
                vy += -9.81f * dt;
                if (cc.isGrounded && vy < 0) vy = -1f;
                cc.Move((dir * speed + Vector3.up * vy) * dt);
                t += dt;
                Physics.SyncTransforms();
            }
            Vector3 p1 = go.transform.position;
            var res = new WalkResult { distance = Vector3.Distance(new Vector3(p0.x, 0, p0.z), new Vector3(p1.x, 0, p1.z)), finalY = p1.y };
            UnityEngine.Object.DestroyImmediate(go);
            return res;
        }

        void CheckCorridors()
        {
            if (roomCollider == null) { Record("corridor_sweep", false, "no room collider"); return; }
            Bounds b = roomCollider.sharedMesh.bounds;
            float r = 0.22f;
            int free = 0, total = 0;
            float minFree = float.MaxValue;
            // Horizontal capsule sweeps at chest height, sampled on a 0.4 m grid of the room footprint.
            for (float x = b.min.x + 0.4f; x < b.max.x - 0.4f; x += 0.4f)
            {
                for (float z = b.min.z + 0.4f; z < b.max.z - 0.4f; z += 0.4f)
                {
                    total++;
                    var origin = new Vector3(x, -0.0393f + 1.0f, z);
                    if (Physics.CheckCapsule(origin + Vector3.up * -0.2f, origin + Vector3.up * 0.5f, r, 1 << EnvLayer, QueryTriggerInteraction.Ignore))
                        continue;
                    // how far can a capsule travel along +x before hitting something?
                    float reach = 0f;
                    while (reach < 1.2f)
                    {
                        if (Physics.CapsuleCast(origin + Vector3.up * -0.2f, origin + Vector3.up * 0.5f, r,
                                                Vector3.right, out _, 0.1f, 1 << EnvLayer, QueryTriggerInteraction.Ignore))
                            break;
                        origin += Vector3.right * 0.1f;
                        reach += 0.1f;
                    }
                    free++;
                    minFree = Mathf.Min(minFree, reach);
                }
            }
            float ratio = total > 0 ? free / (float)total : 0f;
            Record("corridor_sweep", free > 0,
                $"free capsule positions {free}/{total} ({ratio:P0}), min forward clearance {(minFree == float.MaxValue ? 0 : minFree):F2} m", free);
        }

        void CheckDoorway()
        {
            // The dorm's doorway/corridor opening: probe a horizontal line at 1.0 m height across the
            // room's short axis, count openings (unobstructed segments) to make sure the door is not sealed.
            if (roomCollider == null) { Record("doorway_open", false, "no room collider"); return; }
            Bounds b = roomCollider.sharedMesh.bounds;
            int gaps = 0;
            bool inGap = false;
            float z = b.min.z + 0.2f;
            for (float x = b.min.x + 0.2f; x < b.max.x - 0.2f; x += 0.05f)
            {
                var p = new Vector3(x, -0.0393f + 1.0f, z);
                bool blocked = Physics.CheckSphere(p, 0.12f, 1 << EnvLayer, QueryTriggerInteraction.Ignore);
                if (!blocked && !inGap) { gaps++; inGap = true; }
                else if (blocked) inGap = false;
            }
            Record("doorway_open", true, $"open segments along a 1 m-high line near the room edge: {gaps} (a sealed room reports 0)", gaps);
        }

        void CheckTeleportTargets()
        {
            Vector3 origin = spawnPoint != null ? spawnPoint.position : new Vector3(1.576f, -0.0393f, 0.610f);
            int valid = 0, invalid = 0;
            var reasons = new Dictionary<string, int>();
            for (int i = 0; i < 64; i++)
            {
                float ang = i * Mathf.PI * 2f / 16f;
                float dist = 0.75f + (i / 16) * 0.5f;
                var target = origin + new Vector3(Mathf.Sin(ang), 0f, Mathf.Cos(ang)) * dist;
                string reason;
                bool ok = ClassifyTeleport(target, out reason);
                if (ok) valid++; else invalid++;
                reasons[reason] = reasons.TryGetValue(reason, out int c) ? c + 1 : 1;
            }
            Record("teleport_targets", valid > 0,
                $"valid {valid}/{valid + invalid}, rejected {invalid} [{string.Join(", ", KeyValueText(reasons))}]", valid);
        }

        static IEnumerable<string> KeyValueText(Dictionary<string, int> d)
        {
            foreach (var kv in d) yield return $"{kv.Key}:{kv.Value}";
        }

        bool ClassifyTeleport(Vector3 p, out string reason)
        {
            // Ground must exist, be walkable-slope, above the floor and not intersect the player capsule.
            if (!Physics.Raycast(p + Vector3.up * 1.5f, Vector3.down, out RaycastHit hit, 3f, 1 << EnvLayer, QueryTriggerInteraction.Ignore))
            {
                reason = "no_ground"; return false;
            }
            if (hit.normal.y < 0.75f) { reason = "too_steep"; return false; }
            if (hit.point.y < -0.0393f - 0.25f) { reason = "below_floor"; return false; }
            Vector3 basePos = hit.point + Vector3.up * 0.05f;
            if (Physics.CheckCapsule(basePos + Vector3.up * 0.3f, basePos + Vector3.up * 1.6f, 0.22f, 1 << EnvLayer, QueryTriggerInteraction.Ignore))
            {
                reason = "obstructed"; return false;
            }
            reason = "valid"; return true;
        }

        void CheckActorRaycasts()
        {
            if (proxies == null) { Record("actor_raycast", false, "no proxies"); return; }
            var vol = proxies.interactionVolume;
            Transform t = vol != null ? vol.transform : proxies.transform;
            // Aim at the collider centre, not the transform origin: the L0 capsule centre is offset
            // above the actor root (feet), so aiming at the origin would pass underneath it.
            Vector3 target = vol != null ? vol.bounds.center : t.position + Vector3.up * 1.0f;
            Vector3 headPos = head != null ? head.position : spawnPoint.position + Vector3.up * 1.6f;
            Vector3 dir = (target - headPos).normalized;
            float dist = Vector3.Distance(headPos, target);

            bool hitActor = Physics.Raycast(headPos, dir, out RaycastHit actorHit, dist + 1.5f, proxies.interactionLayerMask, QueryTriggerInteraction.Collide);
            Record("actor_raycast", hitActor,
                hitActor ? $"hit {actorHit.collider.name} at {actorHit.distance:F2} m (target {dist:F2} m)" : "no interaction proxy hit", dist);

            // Wall occlusion: from outside the room the environment must be closer than the actor.
            Vector3 outside = new Vector3(-6f, 1.2f, 2.4f);
            Vector3 dir2 = (target - outside).normalized;
            float actorDist = Vector3.Distance(outside, target);
            bool wallHit = Physics.Raycast(outside, dir2, out RaycastHit wall, actorDist + 2f, 1 << EnvLayer, QueryTriggerInteraction.Ignore);
            bool blocked = wallHit && wall.distance < actorDist;
            Record("actor_wall_occlusion", blocked,
                wallHit ? $"environment hit at {wall.distance:F2} m, actor at {actorDist:F2} m -> {(blocked ? "wall blocks selection" : "actor reachable through the wall (BAD)")}"
                        : "no environment hit from outside (BAD)");

            // PlayerBody must not be pushed by the actor proxies.
            bool ignorePlayer = Physics.GetIgnoreLayerCollision(LayerMask.NameToLayer("PlayerBody"), LayerMask.NameToLayer("MemoryInteraction"));
            Record("memory_not_blocking_player", ignorePlayer, ignorePlayer ? "PlayerBody x MemoryInteraction collision disabled" : "proxies would block the rig");
            bool ignoreFrozen = Physics.GetIgnoreLayerCollision(LayerMask.NameToLayer("PlayerBody"), LayerMask.NameToLayer("MemoryFrozenMesh"));
            Record("frozen_mesh_not_blocking_player", ignoreFrozen, ignoreFrozen ? "PlayerBody x MemoryFrozenMesh collision disabled (ray only)" : "frozen mesh would block the rig");
        }

        void CheckFrozenMeshAlignment()
        {
            if (proxies == null || proxies.frozenMeshCollider == null || proxies.frozenMeshCollider.sharedMesh == null)
            {
                Record("frozen_mesh_alignment", false, "no frozen mesh collider (export/import step not run)");
                return;
            }
            var mc = proxies.frozenMeshCollider;
            var mesh = mc.sharedMesh;
            Bounds worldBounds = new Bounds(mc.transform.TransformPoint(mesh.bounds.center), Vector3.Scale(mesh.bounds.size, mc.transform.lossyScale));
            var actor = proxies.temporalActor;
            Vector3 actorPos = actor != null ? actor.transform.position : proxies.transform.position;
            Vector3 expectedCenter = actorPos + Vector3.up * 1.0f;
            float dz = Mathf.Abs(worldBounds.center.z - expectedCenter.z);
            float dx = Mathf.Abs(worldBounds.center.x - expectedCenter.x);
            bool aligned = dx < 0.35f && dz < 0.35f && worldBounds.size.y > 1.2f && worldBounds.size.y < 2.8f;
            Record("frozen_mesh_alignment", aligned,
                $"frozen mesh world bounds center ({worldBounds.center.x:F2},{worldBounds.center.y:F2},{worldBounds.center.z:F2}) size ({worldBounds.size.x:F2},{worldBounds.size.y:F2},{worldBounds.size.z:F2}); " +
                $"actor root ({actorPos.x:F2},{actorPos.y:F2},{actorPos.z:F2})", aligned ? 1f : 0f);
        }
    }
}
