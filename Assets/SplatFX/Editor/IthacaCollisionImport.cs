// ITHACA Phase 4.2 — collision mesh import helpers.
//
// splat-transform writes .collision.glb in the PlayCanvas/glTF frame, which is the
// Gaussian-splat frame rotated 180 degrees about +Z (verified empirically with a
// 3-point probe: (x,y,z) -> (-x,-y,z)). Unity interprets this project's gaussian
// assets in the *unrotated* PLY frame (room root has identity transform), so the
// inverse rotation must be baked into the vertices on import. The inverse of a
// 180-degree rotation is itself, and it is a proper rotation (determinant +1), so
// triangle winding is preserved by the rotation; only the glTF (CCW) -> Unity (CW)
// front-face convention needs a swap.
//
// The importer is deliberately dependency-free (no glTFast): the files produced by
// splat-transform are a minimal single-primitive GLB, so a small JsonUtility-based
// reader is enough and keeps the project's package set unchanged.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SplatFX.Editor
{
    [Serializable]
    public class GltfAccessor
    {
        public int bufferView = -1;
        public int byteOffset;
        public int componentType;
        public int count;
        public string type;
        public float[] min;
        public float[] max;
    }

    [Serializable]
    public class GltfBufferView
    {
        public int buffer;
        public int byteOffset;
        public int byteLength;
        public int byteStride;
        public int target;
    }

    [Serializable]
    public class GltfAttributes
    {
        public int POSITION = -1;
        public int NORMAL = -1;
    }

    [Serializable]
    public class GltfPrimitive
    {
        public GltfAttributes attributes;
        public int indices = -1;
        public int mode = 4;
    }

    [Serializable]
    public class GltfMesh
    {
        public string name;
        public GltfPrimitive[] primitives;
    }

    [Serializable]
    public class GltfNode
    {
        public string name;
        public int mesh = -1;
    }

    [Serializable]
    public class GltfRoot
    {
        public GltfAsset asset;
        public GltfAccessor[] accessors;
        public GltfBufferView[] bufferViews;
        public GltfMesh[] meshes;
        public GltfNode[] nodes;
    }

    [Serializable]
    public class GltfAsset
    {
        public string generator;
        public string version;
    }

    public static class IthacaCollisionImport
    {
        public const string CollisionAssetDir = "Assets/SplatFX/Phase42/Collision";

        [MenuItem("SplatFX/Phase 4.2/1. Import room collision GLBs", priority = 420)]
        public static void ImportAllMenu()
        {
            string report = ImportAll();
            Debug.Log(report);
        }

        /// <summary>
        /// Imports every *.collision.glb found in AB16_Phase42_Work/collision into
        /// Assets/SplatFX/Phase42/Collision as Unity Mesh assets, baking the
        /// glTF -> Unity frame correction.
        /// </summary>
        public static string ImportAll()
        {
            return ImportSome(null);
        }

        /// <summary>Imports only the GLBs whose file name contains one of <paramref name="nameFilters"/>.</summary>
        public static string ImportSome(string[] nameFilters)
        {
            Directory.CreateDirectory(CollisionAssetDir);
            string[] glbs = Directory.GetFiles("AB16_Phase42_Work/collision", "*.collision.glb");
            if (nameFilters != null && nameFilters.Length > 0)
            {
                var keep = new List<string>();
                foreach (string g in glbs)
                {
                    string n = Path.GetFileName(g);
                    foreach (string f in nameFilters)
                        if (n.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0) { keep.Add(g); break; }
                }
                glbs = keep.ToArray();
            }
            Array.Sort(glbs, StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.AppendLine("[ITHACA 4.2] Collision GLB import");
            foreach (string glb in glbs)
            {
                string name = Path.GetFileNameWithoutExtension(glb).Replace(".collision", "");
                string savePath = $"{CollisionAssetDir}/{name}.asset";
                Mesh mesh = ImportOne(glb, savePath);
                if (mesh == null)
                {
                    sb.AppendLine($"  FAILED {glb}");
                    continue;
                }
                Bounds b = mesh.bounds;
                sb.AppendLine($"  {name}: verts={mesh.vertexCount} tris={mesh.triangles.Length / 3} " +
                              $"bounds=({b.min.x:F3},{b.min.y:F3},{b.min.z:F3})..({b.max.x:F3},{b.max.y:F3},{b.max.z:F3}) " +
                              $"size=({b.size.x:F2},{b.size.y:F2},{b.size.z:F2}) -> {savePath}");
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return sb.ToString();
        }

        public static Mesh ImportOne(string glbPath, string savePath)
        {
            string abs = Path.GetFullPath(glbPath);
            if (!File.Exists(abs)) return null;
            byte[] all = File.ReadAllBytes(abs);
            if (all.Length < 20 || BitConverter.ToUInt32(all, 0) != 0x46546C67) return null;

            GltfRoot root = null;
            byte[] bin = null;
            int off = 12;
            while (off + 8 <= all.Length)
            {
                int len = BitConverter.ToInt32(all, off);
                int type = BitConverter.ToInt32(all, off + 4);
                if (type == 0x4E4F534A) // JSON
                {
                    string json = Encoding.UTF8.GetString(all, off + 8, len).TrimEnd('\0', ' ');
                    root = JsonUtility.FromJson<GltfRoot>(json);
                }
                else if (type == 0x004E4942) // BIN
                {
                    bin = new byte[len];
                    Array.Copy(all, off + 8, bin, 0, len);
                }
                off += 8 + len;
                if ((len & 3) != 0) off += 4 - (len & 3);
            }
            if (root == null || bin == null || root.meshes == null || root.meshes.Length == 0) return null;

            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int mi = 0; mi < root.meshes.Length; mi++)
            {
                GltfMesh gm = root.meshes[mi];
                if (gm?.primitives == null) continue;
                for (int pi = 0; pi < gm.primitives.Length; pi++)
                {
                    GltfPrimitive gp = gm.primitives[pi];
                    if (gp?.attributes == null || gp.attributes.POSITION < 0) continue;
                    GltfAccessor pos = root.accessors[gp.attributes.POSITION];
                    int baseVertex = vertices.Count;
                    int baseByte = root.bufferViews[pos.bufferView].byteOffset + pos.byteOffset;
                    for (int i = 0; i < pos.count; i++)
                    {
                        float x = BitConverter.ToSingle(bin, baseByte + i * 12 + 0);
                        float y = BitConverter.ToSingle(bin, baseByte + i * 12 + 4);
                        float z = BitConverter.ToSingle(bin, baseByte + i * 12 + 8);
                        // Bake the 180-degree rotation about +Z: splat frame -> glTF frame inverse.
                        vertices.Add(new Vector3(-x, -y, z));
                    }

                    if (gp.indices >= 0)
                    {
                        GltfAccessor idx = root.accessors[gp.indices];
                        int idxByte = root.bufferViews[idx.bufferView].byteOffset + idx.byteOffset;
                        int stride = idx.componentType == 5125 ? 4 : 2;
                        for (int i = 0; i + 2 < idx.count; i += 3)
                        {
                            int a = ReadIndex(bin, idxByte + (i + 0) * stride, stride) + baseVertex;
                            int b = ReadIndex(bin, idxByte + (i + 1) * stride, stride) + baseVertex;
                            int c = ReadIndex(bin, idxByte + (i + 2) * stride, stride) + baseVertex;
                            // glTF is CCW front-facing, Unity is CW: swap to keep outward faces.
                            triangles.Add(a); triangles.Add(c); triangles.Add(b);
                        }
                    }
                    else
                    {
                        for (int i = 0; i + 2 < pos.count; i += 3)
                        {
                            triangles.Add(baseVertex + i);
                            triangles.Add(baseVertex + i + 2);
                            triangles.Add(baseVertex + i + 1);
                        }
                    }
                }
            }

            if (vertices.Count == 0 || triangles.Count < 3) return null;

            var mesh = new Mesh
            {
                name = Path.GetFileNameWithoutExtension(savePath),
                indexFormat = vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32
                                                     : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            // Normals are intentionally not generated: a MeshCollider needs none, and
            // RecalculateNormals on a 472k-vertex voxel shell costs seconds per import.
            // The debug view renders with a vertex-colour/unlit material.

            Directory.CreateDirectory(Path.GetDirectoryName(savePath));
            string existing = AssetDatabase.AssetPathToGUID(savePath);
            if (!string.IsNullOrEmpty(existing))
            {
                var old = AssetDatabase.LoadAssetAtPath<Mesh>(savePath);
                if (old != null)
                {
                    EditorUtility.CopySerialized(mesh, old);
                    EditorUtility.SetDirty(old);
                    AssetDatabase.SaveAssets();
                    return old;
                }
            }
            AssetDatabase.CreateAsset(mesh, savePath);
            AssetDatabase.SaveAssets();
            return mesh;
        }

        static int ReadIndex(byte[] bin, int offset, int size)
        {
            if (size == 4) return (int)BitConverter.ToUInt32(bin, offset);
            return BitConverter.ToUInt16(bin, offset);
        }
    }
}
