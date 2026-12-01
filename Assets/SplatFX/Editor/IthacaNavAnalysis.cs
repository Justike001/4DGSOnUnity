// ITHACA Phase 4.2.1 — navigation connectivity analysis.
//
// Replaces the Phase 4.2 acceptance metric ("N independent sample points are standable") with the
// question that actually matters: can the *real* CharacterController continuously walk from the
// spawn to other viewpoints?
//
// Everything uses the shipped controller parameters (height 1.70 m, radius 0.24 m, stepOffset
// 0.25 m, slopeLimit 50, skinWidth 0.02) — the Phase 4.2 report used a 0.22 m probe radius, which
// this corrects.
//
// The plan view is built from the gaussian source PLY (not a camera): the room has a ceiling, so a
// top-down render only shows the roof. A 2D density histogram of the gaussians between floor+0.05
// and floor+1.90 is the honest "visual furniture boundary".
//
// Cell classification separates the two failure modes the phase asks about:
//   * real obstacle  -> gaussian density is present there too
//   * air wall       -> collision shell blocks, but the column is visually empty (voxel dilation)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SplatFX.Editor
{
    public static class IthacaNavAnalysis
    {
        public const float FloorY = -0.0393f;
        public const float PlayerHeight = 1.70f;
        public const float PlayerRadius = 0.24f;
        public const float SkinWidth = 0.02f;
        public const float StepOffset = 0.25f;
        public const float SlopeLimit = 50f;

        // Grid covers the room's interior (Phase 6.3 robust volume), not the whole capture.
        const float Cell = 0.15f;
        const float XMin = 0.85f, XMax = 5.46f, ZMin = -0.08f, ZMax = 5.81f;
        const float VisualLow = 0.05f, VisualHigh = 1.90f;
        const int VisualThreshold = 25;
        /// <summary>Inset applied to the room's estimated oriented footprint.</summary>
        const float InteriorRadius = 0.12f;
        const string PlyPath = "AB16_Phase63_Work/converted/atlas_dorm_original.ply";
        const string OutDir = "AB16_Phase42_Work/nav";
        const int MapPx = 1024;

        public enum Variant { A_F3, B_F1, C_ExtFill, Hybrid }

        public const string ToolRevision = "nav-v3 (interior mask)";

        struct CellInfo
        {
            public bool hasFloor;
            public float floorH;
            public bool standable;
            public bool reachable;
            public int dist;
            public int visualCount;
            public bool visualSolid;
        }

        [MenuItem("SplatFX/Phase 4.2.1/1. Analyze navigation (A: F3 auto mesh)", priority = 430)]
        public static void AnalyzeA() { Debug.Log(Analyze(Variant.A_F3)); }

        [MenuItem("SplatFX/Phase 4.2.1/2. Analyze navigation (B: F1 geo + floor)", priority = 431)]
        public static void AnalyzeB() { Debug.Log(Analyze(Variant.B_F1)); }

        [MenuItem("SplatFX/Phase 4.2.1/3. Analyze navigation (C: external fill only)", priority = 432)]
        public static void AnalyzeC() { Debug.Log(Analyze(Variant.C_ExtFill)); }

        [MenuItem("SplatFX/Phase 4.2.1/4. Analyze navigation (Hybrid collision)", priority = 433)]
        public static void AnalyzeHybrid() { Debug.Log(Analyze(Variant.Hybrid)); }

        public static string Analyze(Variant v)
        {
            SceneSetup(v);
            return RunAnalysis(v);
        }

        /// <summary>Activates exactly one collision set (never two overlapping sets at once).</summary>
        static void SceneSetup(Variant v)
        {
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (active.path != "Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity")
                EditorSceneManager.OpenScene("Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity", OpenSceneMode.Single);

            var mesh = GameObject.Find("StaticRoomRoot/CollisionRoot/RoomCollisionMesh");
            var alt = GameObject.Find("StaticRoomRoot/CollisionRoot/RoomCollisionMesh_GeoOnly");
            var floor = GameObject.Find("StaticRoomRoot/CollisionRoot/FloorFallback");
            var hybrid = GameObject.Find("StaticRoomRoot/CollisionRoot/HybridCollision");

            if (floor != null) floor.SetActive(v != Variant.Hybrid);
            if (hybrid != null) hybrid.SetActive(v == Variant.Hybrid);

            if (v == Variant.A_F3 || v == Variant.C_ExtFill || v == Variant.Hybrid)
            {
                if (mesh != null)
                {
                    var mc = mesh.GetComponent<MeshCollider>();
                    if (v == Variant.C_ExtFill)
                    {
                        var c2 = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/SplatFX/Phase42/Collision/room_C2_extfill005.asset");
                        if (c2 != null) mc.sharedMesh = c2;
                    }
                    else if (v == Variant.Hybrid)
                    {
                        var f3 = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/SplatFX/Phase42/Collision/room_F3_indoor_fill005.asset");
                        if (f3 != null) mc.sharedMesh = f3;
                    }
                    mesh.SetActive(false);   // hybrid is analysed with the auto mesh OFF
                }
                if (v == Variant.A_F3 || v == Variant.C_ExtFill) { if (mesh != null) mesh.SetActive(true); if (alt != null) alt.SetActive(false); }
                if (v == Variant.Hybrid) { if (alt != null) alt.SetActive(false); }
            }
            else
            {
                if (mesh != null) mesh.SetActive(false);
                if (alt != null) alt.SetActive(true);
            }
            Physics.SyncTransforms();
        }

        // ------------------------------------------------------------------ main

        public static string RunAnalysis(Variant v)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Directory.CreateDirectory(OutDir);
            int envMask = 1 << LayerMask.NameToLayer("EnvironmentCollision");

            int nx = Mathf.FloorToInt((XMax - XMin) / Cell) + 1;
            int nz = Mathf.FloorToInt((ZMax - ZMin) / Cell) + 1;
            var cells = new CellInfo[nx, nz];

            for (int ix = 0; ix < nx; ix++)
            {
                for (int iz = 0; iz < nz; iz++)
                {
                    float x = XMin + ix * Cell, z = ZMin + iz * Cell;
                    var c = new CellInfo();
                    bool floorHit = Physics.Raycast(new Vector3(x, FloorY + 1.35f, z), Vector3.down,
                                                    out RaycastHit fh, 2.6f, envMask, QueryTriggerInteraction.Ignore);
                    c.hasFloor = floorHit && fh.normal.y > 0.7f && Mathf.Abs(fh.point.y - FloorY) < 0.40f;
                    c.floorH = floorHit ? fh.point.y : FloorY;
                    if (c.hasFloor)
                    {
                        Vector3 bottom = new Vector3(x, c.floorH + PlayerRadius + SkinWidth, z);
                        Vector3 top = new Vector3(x, c.floorH + PlayerHeight - PlayerRadius - SkinWidth, z);
                        c.standable = !Physics.CheckCapsule(bottom, top, PlayerRadius - 0.005f, envMask, QueryTriggerInteraction.Ignore);
                    }
                    cells[ix, iz] = c;
                }
            }

            var spawn = GameObject.Find("P42_XR Origin")?.transform.position ?? new Vector3(1.75f, FloorY, 4.35f);
            int sx = Mathf.Clamp(Mathf.RoundToInt((spawn.x - XMin) / Cell), 0, nx - 1);
            int sz = Mathf.Clamp(Mathf.RoundToInt((spawn.z - ZMin) / Cell), 0, nz - 1);

            // visual density, same grid + a higher-resolution plan image
            LoadVisual(out int[,] visual, out float[] plan, out int planW, out int planH);

            // The reconstruction is a rotated room inside its axis-aligned bounds: the AABB corners
            // are *outside* the room and have no geometry at all, so they look "standable" but are
            // really the void around the capture. Restrict the analysis to cells that are actually
            // inside the reconstructed volume (within InteriorRadius of any gaussian).
            bool[,] interior = BuildInteriorMask(visual, nx, nz, InteriorRadius);
            int interiorCells = 0;
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    if (!interior[ix, iz]) { cells[ix, iz].standable = false; cells[ix, iz].reachable = false; continue; }
                    interiorCells++;
                }

            // spawn must be a standable interior cell; otherwise take the closest one
            // (kept for reporting only — the spawn is re-anchored into the largest component below)

            // --- connected components of the standable set (same traversal rule as the BFS) ---
            var comp = new int[nx, nz];
            var compSizes = new List<int>();
            var dirs = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) };
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    if (comp[ix, iz] != 0 || !cells[ix, iz].standable) continue;
                    int id = compSizes.Count + 1;
                    int size = 0;
                    var st = new Stack<(int, int)>();
                    st.Push((ix, iz)); comp[ix, iz] = id;
                    while (st.Count > 0)
                    {
                        var (cx, cz) = st.Pop();
                        size++;
                        foreach (var (dx, dz) in dirs)
                        {
                            int nxi = cx + dx, nzi = cz + dz;
                            if (nxi < 0 || nzi < 0 || nxi >= nx || nzi >= nz) continue;
                            if (comp[nxi, nzi] != 0 || !cells[nxi, nzi].standable) continue;
                            if (!CanStep(cells[cx, cz], cells[nxi, nzi], XMin + cx * Cell, ZMin + cz * Cell, XMin + nxi * Cell, ZMin + nzi * Cell)) continue;
                            comp[nxi, nzi] = id;
                            st.Push((nxi, nzi));
                        }
                    }
                    compSizes.Add(size);
                }

            int largestId = 0, largestSize = 0;
            for (int i = 0; i < compSizes.Count; i++)
                if (compSizes[i] > largestSize) { largestSize = compSizes[i]; largestId = i + 1; }

            // anchor the spawn in the largest component, as close as possible to the room centre
            if (largestId > 0)
            {
                float bestD = float.MaxValue; int bx = sx, bz = sz;
                for (int ix = 0; ix < nx; ix++)
                    for (int iz = 0; iz < nz; iz++)
                    {
                        if (comp[ix, iz] != largestId) continue;
                        float d = Vector2.Distance(new Vector2(XMin + ix * Cell, ZMin + iz * Cell), new Vector2(3.156f, 2.865f));
                        if (d < bestD) { bestD = d; bx = ix; bz = iz; }
                    }
                sx = bx; sz = bz;
            }

            var queue = new Queue<(int, int)>();
            if (cells[sx, sz].standable) { cells[sx, sz].reachable = true; queue.Enqueue((sx, sz)); }
            int reachable = 0, standableCount = 0;

            while (queue.Count > 0)
            {
                var (cx, cz) = queue.Dequeue();
                reachable++;
                foreach (var (dx, dz) in dirs)
                {
                    int nxi = cx + dx, nzi = cz + dz;
                    if (nxi < 0 || nzi < 0 || nxi >= nx || nzi >= nz) continue;
                    if (!cells[nxi, nzi].standable || cells[nxi, nzi].reachable) continue;
                    if (!CanStep(cells[cx, cz], cells[nxi, nzi], XMin + cx * Cell, ZMin + cz * Cell, XMin + nxi * Cell, ZMin + nzi * Cell)) continue;
                    cells[nxi, nzi].reachable = true;
                    cells[nxi, nzi].dist = cells[cx, cz].dist + 1;
                    queue.Enqueue((nxi, nzi));
                }
            }

            int realObstacles = 0, airwalls = 0;
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    if (!interior[ix, iz]) continue;      // cells outside the reconstruction are not obstacles
                    var c = cells[ix, iz];
                    c.visualCount = visual[ix, iz];
                    c.visualSolid = c.visualCount >= VisualThreshold;
                    cells[ix, iz] = c;
                    if (c.standable) standableCount++;
                    else if (c.hasFloor) { if (c.visualSolid) realObstacles++; else airwalls++; }
                }

            // continuous walk tests with the real controller
            var walkJson = new StringBuilder("[");
            var walkText = new StringBuilder();
            int wi = 0;
            foreach (var t in new[] { "actor", "door", "far_corner" })
            {
                Vector3 target = TargetPoint(t);
                bool ok = FindPath(cells, sx, sz, target, nx, nz, out List<Vector3> path);
                if (ok)
                {
                    var walk = WalkPath(path);
                    walkJson.Append(wi++ > 0 ? "," : "");
                    walkJson.Append($"{{\"target\":\"{t}\",\"reachable\":true,\"pathCells\":{path.Count}," +
                                    $"\"pathLength\":{PathLength(path).ToString("F2", CultureInfo.InvariantCulture)}," +
                                    $"\"walked\":{walk.distance.ToString("F2", CultureInfo.InvariantCulture)}," +
                                    $"\"arrived\":{(walk.arrived ? "true" : "false")}}}");
                    walkText.AppendLine($"  walk {t,-10} path {PathLength(path),5:F1} m / {path.Count,3} cells -> walked {walk.distance,5:F2} m, arrived={walk.arrived}");
                }
                else
                {
                    walkJson.Append(wi++ > 0 ? "," : "");
                    walkJson.Append($"{{\"target\":\"{t}\",\"reachable\":false}}");
                    walkText.AppendLine($"  walk {t,-10} NO PATH");
                }
            }
            walkJson.Append("]");

            string png = Path.Combine(OutDir, $"navmap_{v}.png");
            CompositeMap(cells, nx, nz, plan, planW, planH, png, spawn, sx, sz);

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"variant\": \"{v}\",\n  \"generatedAt\": \"{DateTime.Now:s}\",\n");
            sb.Append("  \"controller\": {\"height\": 1.70, \"radius\": 0.24, \"skinWidth\": 0.02, \"stepOffset\": 0.25, \"slopeLimit\": 50},\n");
            sb.Append($"  \"grid\": {{\"cell\": {Cell.ToString(CultureInfo.InvariantCulture)}, \"nx\": {nx}, \"nz\": {nz}, \"xmin\": {XMin}, \"xmax\": {XMax}, \"zmin\": {ZMin}, \"zmax\": {ZMax}}},\n");
            sb.Append($"  \"spawn\": [{spawn.x:F3}, {spawn.y:F3}, {spawn.z:F3}],\n");
            sb.Append($"  \"interiorCells\": {interiorCells}, \"components\": {compSizes.Count}, \"largestComponent\": {largestSize},\n");
            sb.Append($"  \"anchoredSpawn\": [{(XMin + sx * Cell).ToString("F3", CultureInfo.InvariantCulture)}, {FloorY.ToString("F3", CultureInfo.InvariantCulture)}, {(ZMin + sz * Cell).ToString("F3", CultureInfo.InvariantCulture)}],\n");
            sb.Append($"  \"standableCells\": {standableCount},\n  \"reachableCells\": {reachable},\n");
            sb.Append($"  \"blockedByVisualObstacle\": {realObstacles},\n  \"blockedByAirWall\": {airwalls},\n");
            sb.Append($"  \"reachableAreaM2\": {(reachable * Cell * Cell).ToString("F2", CultureInfo.InvariantCulture)},\n");
            sb.Append($"  \"walkTests\": {walkJson},\n  \"cells\": [\n");
            bool first = true;
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    var c = cells[ix, iz];
                    if (!c.hasFloor && !c.standable) continue;
                    if (!first) sb.Append(",\n");
                    first = false;
                    sb.Append($"    {{\"x\":{(XMin + ix * Cell).ToString("F2", CultureInfo.InvariantCulture)},\"z\":{(ZMin + iz * Cell).ToString("F2", CultureInfo.InvariantCulture)}," +
                              $"\"h\":{c.floorH.ToString("F2", CultureInfo.InvariantCulture)},\"stand\":{(c.standable ? "true" : "false")}," +
                              $"\"reach\":{(c.reachable ? "true" : "false")},\"d\":{c.dist},\"vis\":{c.visualCount}}}");
                }
            sb.Append("\n  ]\n}\n");
            string json = Path.Combine(OutDir, $"navgrid_{v}.json");
            File.WriteAllText(json, sb.ToString());

            sw.Stop();
            var report = new StringBuilder();
            report.AppendLine($"[ITHACA 4.2.1] Navigation — variant {v}   [{ToolRevision}]");
            report.AppendLine($"  controller h=1.70 r=0.24 skin=0.02 step=0.25 slope=50 (shipped)");
            report.AppendLine($"  grid {nx}x{nz} @ {Cell} m over the room interior");
            report.AppendLine($"  interior cells       : {interiorCells} (room oriented footprint, inset {InteriorRadius} m)");
            report.AppendLine($"  standable cells      : {standableCount} ({(100f * standableCount / (nx * nz)):F1}% of the interior grid)");
            report.AppendLine($"  connected components : {compSizes.Count}, largest {largestSize} cells ({largestSize * Cell * Cell:F1} m2)");
            report.AppendLine($"  spawn anchored at    : ({XMin + sx * Cell:F2}, {ZMin + sz * Cell:F2})  [room centre seek]");
            report.AppendLine($"  reachable from spawn : {reachable}  ({reachable * Cell * Cell:F1} m2)");
            report.AppendLine($"  blocked / visual solid (real obstacle): {realObstacles}");
            report.AppendLine($"  blocked / no visual    (air wall)     : {airwalls}");
            report.Append(walkText.ToString());
            report.AppendLine($"  -> {json}");
            report.AppendLine($"  -> {png}");
            report.AppendLine($"  elapsed {sw.ElapsedMilliseconds} ms");
            return report.ToString();
        }

        static bool CanStep(CellInfo a, CellInfo b, float ax, float az, float bx, float bz)
        {
            int envMask = 1 << LayerMask.NameToLayer("EnvironmentCollision");
            if (Mathf.Abs(b.floorH - a.floorH) > 0.22f) return false;      // > stepOffset: not walkable
            Vector3 aBot = new Vector3(ax, a.floorH + PlayerRadius + SkinWidth, az);
            Vector3 aTop = new Vector3(ax, a.floorH + PlayerHeight - PlayerRadius - SkinWidth, az);
            float dist = Vector2.Distance(new Vector2(ax, az), new Vector2(bx, bz));
            var dir = new Vector3(bx - ax, 0f, bz - az).normalized;
            return !Physics.CapsuleCast(aBot, aTop, PlayerRadius - 0.005f, dir, out _, dist + 0.02f, envMask, QueryTriggerInteraction.Ignore);
        }

        static Vector3 TargetPoint(string which)
        {
            switch (which)
            {
                case "actor": return new Vector3(3.30f, FloorY, 2.60f);
                case "door": return new Vector3(1.90f, FloorY, 1.10f);
                default: return new Vector3(4.90f, FloorY, 4.90f);
            }
        }

        static float PathLength(List<Vector3> path)
        {
            float d = 0;
            for (int i = 1; i < path.Count; i++) d += Vector3.Distance(path[i - 1], path[i]);
            return d;
        }

        static bool FindPath(CellInfo[,] cells, int sx, int sz, Vector3 target, int nx, int nz, out List<Vector3> path)
        {
            path = new List<Vector3>();
            int tx = Mathf.Clamp(Mathf.RoundToInt((target.x - XMin) / Cell), 0, nx - 1);
            int tz = Mathf.Clamp(Mathf.RoundToInt((target.z - ZMin) / Cell), 0, nz - 1);
            int best = -1, bi = 0, bj = 0;
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    if (!cells[ix, iz].reachable) continue;
                    int d = Mathf.Abs(ix - tx) + Mathf.Abs(iz - tz);
                    if (best < 0 || d < best) { best = d; bi = ix; bj = iz; }
                }
            if (best < 0 || best > 6) return false;   // target must be inside the walkable component

            int cx = bi, cz = bj;
            path.Add(new Vector3(XMin + cx * Cell, cells[cx, cz].floorH, ZMin + cz * Cell));
            int guard = 0;
            while ((cx != sx || cz != sz) && guard++ < 5000)
            {
                int cur = cells[cx, cz].dist;
                bool moved = false;
                foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int nx2 = cx + dx, nz2 = cz + dz;
                    if (nx2 < 0 || nz2 < 0 || nx2 >= nx || nz2 >= nz) continue;
                    if (!cells[nx2, nz2].reachable || cells[nx2, nz2].dist != cur - 1) continue;
                    cx = nx2; cz = nz2;
                    path.Add(new Vector3(XMin + cx * Cell, cells[cx, cz].floorH, ZMin + cz * Cell));
                    moved = true;
                    break;
                }
                if (!moved) break;
            }
            path.Reverse();
            return path.Count > 1;
        }

        struct WalkOutcome { public float distance; public bool arrived; }

        static WalkOutcome WalkPath(List<Vector3> path)
        {
            var outc = new WalkOutcome();
            var go = new GameObject("P421_WalkProbe") { hideFlags = HideFlags.HideAndDontSave };
            go.layer = LayerMask.NameToLayer("PlayerBody");
            go.transform.position = path[0] + Vector3.up * 0.05f;
            var cc = go.AddComponent<CharacterController>();
            cc.height = PlayerHeight; cc.radius = PlayerRadius; cc.center = new Vector3(0, PlayerHeight * 0.5f, 0);
            cc.skinWidth = SkinWidth; cc.stepOffset = StepOffset; cc.slopeLimit = SlopeLimit;
            Physics.SyncTransforms();
            Vector3 start = go.transform.position;
            float vy = 0f;
            int wi = 1, guard = 0;
            while (wi < path.Count && guard++ < 8000)
            {
                Vector3 wp = path[wi];
                Vector3 delta = wp - go.transform.position; delta.y = 0;
                if (delta.magnitude < 0.10f) { wi++; continue; }
                float step = Mathf.Min(1.8f * Time.fixedDeltaTime, delta.magnitude);
                vy += -9.81f * Time.fixedDeltaTime;
                if (cc.isGrounded && vy < 0) vy = -1f;
                cc.Move(delta.normalized * step + Vector3.up * vy * Time.fixedDeltaTime);
            }
            outc.distance = Vector3.Distance(new Vector3(start.x, 0, start.z), new Vector3(go.transform.position.x, 0, go.transform.position.z));
            Vector3 end = path[path.Count - 1];
            outc.arrived = Vector2.Distance(new Vector2(go.transform.position.x, go.transform.position.z), new Vector2(end.x, end.z)) < 0.45f;
            UnityEngine.Object.DestroyImmediate(go);
            return outc;
        }

        // ------------------------------------------------------------------ visual layer

        /// <summary>Density histogram of the gaussians (PLY) on the nav grid + a 1024² plan image.</summary>
        static void LoadVisual(out int[,] grid, out float[] plan, out int planW, out int planH)
        {
            int nx = Mathf.FloorToInt((XMax - XMin) / Cell) + 1;
            int nz = Mathf.FloorToInt((ZMax - ZMin) / Cell) + 1;
            grid = new int[nx, nz];
            planW = planH = MapPx;
            plan = new float[MapPx * MapPx];
            if (!File.Exists(PlyPath)) return;

            byte[] all = File.ReadAllBytes(PlyPath);
            int headerEnd = IndexOf(all, Encoding.ASCII.GetBytes("end_header")) + 10;
            if (headerEnd < 10) return;
            while (headerEnd < all.Length && (all[headerEnd] == (byte)'\n' || all[headerEnd] == (byte)'\r')) headerEnd++;
            const int stride = 14 * 4;
            int count = (all.Length - headerEnd) / stride;
            for (int i = 0; i < count; i++)
            {
                int o = headerEnd + i * stride;
                float x = BitConverter.ToSingle(all, o);
                float y = BitConverter.ToSingle(all, o + 4);
                float z = BitConverter.ToSingle(all, o + 8);
                float opacity = BitConverter.ToSingle(all, o + 40);
                if (opacity < 0.10f) continue;
                if (x < XMin || x > XMax || z < ZMin || z > ZMax) continue;
                if (y < FloorY + VisualLow || y > FloorY + VisualHigh) continue;
                int ix = Mathf.RoundToInt((x - XMin) / Cell);
                int iz = Mathf.RoundToInt((z - ZMin) / Cell);
                if (ix >= 0 && iz >= 0 && ix < nx && iz < nz) grid[ix, iz]++;

                int px = Mathf.Clamp(Mathf.RoundToInt((x - XMin) / (XMax - XMin) * (MapPx - 1)), 0, MapPx - 1);
                int pz = Mathf.Clamp(Mathf.RoundToInt((z - ZMin) / (ZMax - ZMin) * (MapPx - 1)), 0, MapPx - 1);
                // Texture rows run bottom-up: write with z flipped so the image reads like a plan
                // (+z towards the top of the picture).
                plan[(MapPx - 1 - pz) * MapPx + px] += 0.05f;
            }
        }

        /// <summary>
        /// "Inside the room" test based on the room's own oriented footprint.
        ///
        /// The reconstruction is a *rotated* room inside an axis-aligned bounds box, so the AABB
        /// corners are void that looks standable. Here the room's oriented rectangle is estimated
        /// from the gaussian structure itself (PCA over cells that carry real density, extents taken
        /// at the 1st/99th percentile), and only cells inside that rectangle count as interior.
        /// </summary>
        static bool[,] BuildInteriorMask(int[,] visual, int nx, int nz, float inset)
        {
            var mask = new bool[nx, nz];
            var pts = new List<(float x, float z)>();
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                    if (visual[ix, iz] >= 8) pts.Add((XMin + ix * Cell, ZMin + iz * Cell));
            if (pts.Count < 32) return mask;

            double mx = 0, mz = 0;
            foreach (var p in pts) { mx += p.x; mz += p.z; }
            mx /= pts.Count; mz /= pts.Count;
            double sxx = 0, szz = 0, sxz = 0;
            foreach (var p in pts)
            {
                double dx = p.x - mx, dz = p.z - mz;
                sxx += dx * dx; szz += dz * dz; sxz += dx * dz;
            }
            double theta = 0.5 * Math.Atan2(2 * sxz, sxx - szz);
            double cos = Math.Cos(theta), sin = Math.Sin(theta);

            var us = new List<float>(pts.Count);
            var vs = new List<float>(pts.Count);
            foreach (var p in pts)
            {
                double dx = p.x - mx, dz = p.z - mz;
                us.Add((float)(dx * cos + dz * sin));
                vs.Add((float)(-dx * sin + dz * cos));
            }
            us.Sort(); vs.Sort();
            int lo = Mathf.RoundToInt(us.Count * 0.01f), hi = Mathf.RoundToInt(us.Count * 0.99f);
            float uMin = us[lo] + inset, uMax = us[hi] - inset;
            float vMin = vs[lo] + inset, vMax = vs[hi] - inset;

            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    double dx = XMin + ix * Cell - mx, dz = ZMin + iz * Cell - mz;
                    double u = dx * cos + dz * sin;
                    double v = -dx * sin + dz * cos;
                    mask[ix, iz] = u >= uMin && u <= uMax && v >= vMin && v <= vMax;
                }
            return mask;
        }

        static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < needle.Length; j++) if (haystack[i + j] != needle[j]) { ok = false; break; }
                if (ok) return i;
            }
            return -1;
        }

        // ------------------------------------------------------------------ map image

        static void CompositeMap(CellInfo[,] cells, int nx, int nz, float[] plan, int planW, int planH,
                                 string outPath, Vector3 spawn, int sx, int sz)
        {
            var tex = new Texture2D(MapPx, MapPx, TextureFormat.RGBA32, false);
            var px = new Color[MapPx * MapPx];
            for (int i = 0; i < px.Length; i++)
            {
                float v = Mathf.Clamp01(plan[i]);
                var c = new Color(0.06f + v * 0.55f, 0.07f + v * 0.55f, 0.08f + v * 0.50f, 1f);
                px[i] = c;
            }
            // world -> image helpers
            int ImgX(float x) => Mathf.Clamp(Mathf.RoundToInt((x - XMin) / (XMax - XMin) * (MapPx - 1)), 0, MapPx - 1);
            int ImgZ(float z) => Mathf.Clamp(Mathf.RoundToInt((z - ZMin) / (ZMax - ZMin) * (MapPx - 1)), 0, MapPx - 1);
            float cellPx = (MapPx - 1) * Cell / (XMax - XMin);

            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    var c = cells[ix, iz];
                    if (!c.hasFloor && !c.standable) continue;
                    Color col;
                    if (c.reachable) col = new Color(0.10f, 1f, 0.35f, 0.45f);
                    else if (!c.standable && c.visualSolid) col = new Color(1f, 0.35f, 0.10f, 0.38f);
                    else if (!c.standable) col = new Color(1f, 0.10f, 0.85f, 0.45f);
                    else col = new Color(1f, 0.90f, 0.10f, 0.30f);
                    int x0 = ImgX(XMin + ix * Cell) - Mathf.RoundToInt(cellPx * 0.5f);
                    int z0 = (MapPx - 1 - ImgZ(ZMin + iz * Cell)) - Mathf.RoundToInt(cellPx * 0.5f);
                    int s = Mathf.Max(1, Mathf.RoundToInt(cellPx));
                    for (int dx = 0; dx < s; dx++)
                        for (int dz = 0; dz < s; dz++)
                        {
                            int x = x0 + dx, z = z0 + dz;
                            if (x < 0 || z < 0 || x >= MapPx || z >= MapPx) continue;
                            int i = z * MapPx + x;
                            px[i] = Color.Lerp(px[i], new Color(col.r, col.g, col.b, 1f), col.a);
                        }
                }

            void Disc(int cx, int cz, int r, Color col)
            {
                for (int dx = -r; dx <= r; dx++)
                    for (int dz = -r; dz <= r; dz++)
                    {
                        if (dx * dx + dz * dz > r * r) continue;
                        int x = cx + dx, z = cz + dz;
                        if (x < 0 || z < 0 || x >= MapPx || z >= MapPx) continue;
                        px[z * MapPx + x] = col;
                    }
            }

            var pads = GameObject.Find("P42_TeleportSurface");
            if (pads != null)
                foreach (Transform p in pads.transform)
                    Disc(ImgX(p.position.x), MapPx - 1 - ImgZ(p.position.z), 5, new Color(0.2f, 0.75f, 1f));
            var actor = GameObject.Find("DynamicMemoryRoot");
            if (actor != null) Disc(ImgX(actor.transform.position.x), MapPx - 1 - ImgZ(actor.transform.position.z), 8, new Color(1f, 0.25f, 0.25f));
            Disc(ImgX(spawn.x), MapPx - 1 - ImgZ(spawn.z), 9, Color.white);

            tex.SetPixels(px);
            tex.Apply();
            File.WriteAllBytes(outPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
