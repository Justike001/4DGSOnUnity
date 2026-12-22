// ITHACA Phase 4.2.1 — hybrid collision fallback.
//
// Why this exists: the phase 4.2.1 navigation analysis shows the auto voxel shell leaves ZERO
// standable cells for the shipped 1.70 m / 0.24 m capsule inside the reconstructed room, in all
// three variants (A: F3 fill, B: F1 geo, C: external fill only). The voxelisation merges beds,
// wardrobes and the luggage pile into one mass, so the aisle is closed by collision the visuals
// do not show at that width.
//
// This tool replaces that shell with proxies fitted to what is *actually visible*:
//   * floor  -> one box at the measured floor plane
//   * obstacles (beds, desks, wardrobes, bags, walls) -> oriented boxes fitted to clusters of
//     gaussians that really occupy the 0.30-1.60 m band, straight from the source PLY
//
// The gaussian asset, its renderer and all render settings are untouched; this only builds
// colliders. Boxes are inset by a small margin so the player is not pushed by their padding.
//
// Switching between Auto mesh / Hybrid is done at runtime by IthacaCollisionModeSwitch, which
// guarantees only one collision set is active at a time.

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
    public static class IthacaHybridCollision
    {
        const float FloorY = -0.0393f;
        const float CellXZ = 0.05f;          // clustering grid (fine enough not to close narrow gaps)
        const float BandLow = 0.30f, BandHigh = 1.60f;
        const float XMin = 0.70f, XMax = 5.75f, ZMin = -0.25f, ZMax = 6.00f;
        const int MinClusterCells = 6;       // ~0.06 m2: below that it is noise
        const int MinGaussiansCell = 10;     // real density, not the halo around an object
        const float BoxInset = 0.03f;
        // Cells whose visible geometry tops out below this height are floor-level luggage bags /
        // clutter. They are removed from collision so the aisle can be walked (user request).
        // Tall furniture (bunk beds, desks, wardrobes, walls) reaches above this and is unchanged.
        const float FloorBagMaxTop = 1.35f;
        const string PlyPath = "AB16_Phase63_Work/converted/atlas_dorm_original.ply";
        const string CollisionRoot = "StaticRoomRoot/CollisionRoot";

        [MenuItem("SplatFX/Phase 4.2.1/5. Build hybrid collision", priority = 434)]
        public static void BuildMenu() => Debug.Log(Build());

        [MenuItem("SplatFX/Phase 4.2.1/6. Rebuild hybrid collision in all room scenes", priority = 435)]
        public static void RebuildAllMenu() => Debug.Log(RebuildAllRoomScenes());

        /// <summary>Rebuilds HybridCollision (without floor luggage boxes) in every scene that carries the room.</summary>
        public static string RebuildAllRoomScenes()
        {
            var paths = new[]
            {
                "Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity",
                "Assets/SplatFX/Scenes/ITHACA_DormMemory.unity",
                "Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity",
                "Assets/SplatFX/Scenes/ITHACA_AlbumPortal.unity",
            };
            var all = new StringBuilder();
            string previousPath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
            foreach (var path in paths)
            {
                if (!File.Exists(path)) continue;
                var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                var root = GameObject.Find(CollisionRoot);
                if (root == null) { all.AppendLine($"{path}: CollisionRoot not found"); continue; }
                var existing = root.transform.Find("HybridCollision");
                bool wasActive = existing == null || existing.gameObject.activeSelf;
                var built = BuildInto(root.transform, out string report);
                built.SetActive(wasActive);
                foreach (var sw in UnityEngine.Object.FindObjectsByType<IthacaCollisionModeSwitch>(
                             FindObjectsInactive.Include))
                {
                    sw.hybridSet = built;
                    sw.hybridAvailable = built.transform.childCount > 2;
                }
                Physics.SyncTransforms();
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                all.AppendLine($"{path}").Append(report);
            }
            if (!string.IsNullOrEmpty(previousPath) && File.Exists(previousPath))
                EditorSceneManager.OpenScene(previousPath, OpenSceneMode.Single);
            return all.ToString();
        }

        public static string Build()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.path != "Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity")
                EditorSceneManager.OpenScene("Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity", OpenSceneMode.Single);

            var root = GameObject.Find(CollisionRoot);
            if (root == null) return "CollisionRoot not found";
            var built = BuildInto(root.transform, out string report);
            EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            return report;
        }

        /// <summary>Builds the hybrid set under an existing CollisionRoot (no scene I/O).</summary>
        public static GameObject BuildInto(Transform collisionRoot, out string report)
        {
            var root = collisionRoot.gameObject;
            var layerMask = LayerMask.NameToLayer("EnvironmentCollision");
            var old = collisionRoot.Find("HybridCollision");
            // Reuse the root GameObject so serialized references (IthacaCollisionModeSwitch) survive
            // a rebuild; only the box children are replaced.
            GameObject hybrid;
            if (old != null)
            {
                hybrid = old.gameObject;
                for (int i = old.childCount - 1; i >= 0; i--)
                    UnityEngine.Object.DestroyImmediate(old.GetChild(i).gameObject);
                old.localPosition = Vector3.zero;
                old.localRotation = Quaternion.identity;
                old.localScale = Vector3.one;
            }
            else
            {
                hybrid = new GameObject("HybridCollision");
                hybrid.transform.SetParent(root.transform, false);
            }
            hybrid.layer = layerMask;
            hybrid.SetActive(true);

            // 1) occupancy from the source gaussians (ground truth for "what is visible")
            var (grid, heights) = LoadOccupancy(out int nx, out int nz, out float cell);

            // 2) two height layers + greedy rectangle merge.
            //    Clustering whole objects was tried first and fails: beds, wardrobes and the luggage
            //    pile touch each other, so everything merges into one box that fills the room.
            //    Instead each occupied cell becomes part of a merged rectangle, per layer, which keeps
            //    the true obstacle footprint (and leaves the visually clear aisle open).
            var sb = new StringBuilder();
            sb.AppendLine("[ITHACA 4.2.1] Hybrid collision");
            sb.AppendLine($"  occupancy grid {nx}x{nz} @ {cell} m");

            float[] bandLo = { 0.15f, 0.45f, 0.90f, 1.35f };
            float[] bandHi = { 0.45f, 0.90f, 1.35f, 1.90f };
            int boxes = 0;
            int removedClutterCells = 0;
            var occ = new bool[nx, nz, bandLo.Length];
            for (int ix = 0; ix < nx; ix++)
                for (int iz = 0; iz < nz; iz++)
                {
                    if (grid[ix, iz] < MinGaussiansCell) continue;
                    float ymin = heights[ix, iz, 0] - FloorY;
                    float ymax = heights[ix, iz, 1] - FloorY;
                    if (ymax < FloorBagMaxTop) { removedClutterCells++; continue; }
                    for (int b = 0; b < bandLo.Length; b++)
                        occ[ix, iz, b] = ymin < bandHi[b] && ymax > bandLo[b];
                }
            sb.AppendLine($"  floor luggage/clutter cells removed (top < {FloorBagMaxTop:F2} m): {removedClutterCells}");
            var perBand = new int[bandLo.Length];
            for (int b = 0; b < bandLo.Length; b++)
                for (int ix = 0; ix < nx; ix++)
                    for (int iz = 0; iz < nz; iz++) if (occ[ix, iz, b]) perBand[b]++;
            sb.AppendLine($"  occupied cells per band: {string.Join(", ", perBand)}  (threshold {MinGaussiansCell} gaussians/cell)");

            for (int b = 0; b < bandLo.Length; b++)
            {
                var used = new bool[nx, nz];
                for (int ix = 0; ix < nx; ix++)
                    for (int iz = 0; iz < nz; iz++)
                    {
                        if (used[ix, iz] || !occ[ix, iz, b]) continue;
                        int w = 1;
                        while (ix + w < nx && occ[ix + w, iz, b] && !used[ix + w, iz]) w++;
                        int d = 1;
                        while (iz + d < nz)
                        {
                            bool rowOk = true;
                            for (int k = 0; k < w; k++) if (!occ[ix + k, iz + d, b] || used[ix + k, iz + d]) { rowOk = false; break; }
                            if (!rowOk) break;
                            d++;
                        }
                        for (int k = 0; k < w; k++)
                            for (int m = 0; m < d; m++) used[ix + k, iz + m] = true;

                        var go = new GameObject($"Obj_{b}_{boxes:000}");
                        go.layer = layerMask;
                        go.transform.SetParent(hybrid.transform, false);
                        float cx = XMin + (ix + w * 0.5f) * cell;
                        float cz = ZMin + (iz + d * 0.5f) * cell;
                        float yLo = FloorY + bandLo[b], yHi = FloorY + bandHi[b];
                        go.transform.position = new Vector3(cx, (yLo + yHi) * 0.5f, cz);
                        var box = go.AddComponent<BoxCollider>();
                        box.size = new Vector3(w * cell - BoxInset, yHi - yLo, d * cell - BoxInset);
                        boxes++;
                    }
            }

            // 3) floor + ceiling slabs over the reconstructed footprint
            var floor = new GameObject("Floor");
            floor.layer = layerMask;
            floor.transform.SetParent(hybrid.transform, false);
            floor.transform.position = new Vector3((XMin + XMax) * 0.5f, FloorY - 0.10f, (ZMin + ZMax) * 0.5f);
            var fb = floor.AddComponent<BoxCollider>();
            fb.size = new Vector3(XMax - XMin, 0.20f, ZMax - ZMin);

            var ceil = new GameObject("Ceiling");
            ceil.layer = layerMask;
            ceil.transform.SetParent(hybrid.transform, false);
            ceil.transform.position = new Vector3((XMin + XMax) * 0.5f, 2.95f, (ZMin + ZMax) * 0.5f);
            var cb = ceil.AddComponent<BoxCollider>();
            cb.size = new Vector3(XMax - XMin, 0.10f, ZMax - ZMin);

            hybrid.SetActive(false);   // activated by the caller / IthacaCollisionModeSwitch

            report = sb.Append($"  boxes={boxes} + floor + ceiling").ToString();
            return hybrid;
        }

        /// <summary>Per-cell gaussian count in the body band and the occupied height range.</summary>
        static (int[,] count, float[,,] heights) LoadOccupancy(out int nx, out int nz, out float cell)
        {
            cell = CellXZ;
            nx = Mathf.FloorToInt((XMax - XMin) / cell) + 1;
            nz = Mathf.FloorToInt((ZMax - ZMin) / cell) + 1;
            var count = new int[nx, nz];
            var heights = new float[nx, nz, 2];
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++) { heights[i, j, 0] = float.MaxValue; heights[i, j, 1] = float.MinValue; }
            if (!File.Exists(PlyPath)) return (count, heights);

            byte[] all = File.ReadAllBytes(PlyPath);
            int headerEnd = IndexOf(all, Encoding.ASCII.GetBytes("end_header")) + 10;
            if (headerEnd < 10) return (count, heights);
            while (headerEnd < all.Length && (all[headerEnd] == (byte)'\n' || all[headerEnd] == (byte)'\r')) headerEnd++;
            const int stride = 14 * 4;
            int n = (all.Length - headerEnd) / stride;
            for (int i = 0; i < n; i++)
            {
                int o = headerEnd + i * stride;
                float x = BitConverter.ToSingle(all, o);
                float y = BitConverter.ToSingle(all, o + 4);
                float z = BitConverter.ToSingle(all, o + 8);
                float op = BitConverter.ToSingle(all, o + 40);
                if (op < 0.10f) continue;
                if (x < XMin || x > XMax || z < ZMin || z > ZMax) continue;
                if (y < FloorY + BandLow || y > FloorY + BandHigh) continue;
                int ix = Mathf.RoundToInt((x - XMin) / cell);
                int iz = Mathf.RoundToInt((z - ZMin) / cell);
                if (ix < 0 || iz < 0 || ix >= nx || iz >= nz) continue;
                count[ix, iz]++;
                heights[ix, iz, 0] = Mathf.Min(heights[ix, iz, 0], y);
                heights[ix, iz, 1] = Mathf.Max(heights[ix, iz, 1], y);
            }
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    if (heights[i, j, 0] == float.MaxValue) { heights[i, j, 0] = FloorY; heights[i, j, 1] = FloorY + 0.4f; }
                }
            return (count, heights);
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
    }
}
