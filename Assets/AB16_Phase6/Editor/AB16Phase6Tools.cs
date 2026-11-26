// AB16 Phase 6 — Unity-side tooling for the ITHACA 4DGS validation.
// Lives under Assets/AB16_Phase6/Editor so it compiles into Assembly-CSharp-Editor.
// Nothing here modifies the ITHACA package; it only drives public API + reflection for
// the package-internal ScriptableRendererFeature types.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace AB16Phase6
{
    public static class Tools
    {
        public const string HandoffPly = "Assets/AB16_Phase6/Handoff/converted_world_endpoint.ftgs.ply";
        public const string AssetFolder = "Assets/AB16_Phase6/GaussianAssets";
        public const string ShotsDir = "AB16_Phase6_Work/shots";
        public const string LogDir = "AB16_Phase6_Work/logs";
        public const string CamerasFile = "AB16_Phase6_Work/ref/cameras_unity.txt";

        // Temporal buffer layout for FreeTimeGS (GaussianSplatAssetBuilder.SplatTemporalDataFTGS, 8 floats)
        const int kTemporalStrideFtgs = 32;

        static Task<GaussianSplatRuntimeLoader.Prepared> s_importTask;
        static string s_importName;
        static DateTime s_importStartUtc;
        static double s_lastStatusWrite;
        static ProcessStats s_procStart;

        struct ProcessStats
        {
            public long workingSet;
            public long privateBytes;
        }

        // ---------------------------------------------------------------- helpers

        static string Proj(string rel) => Path.GetFullPath(rel);

        static void EnsureDir(string rel)
        {
            var p = Proj(rel);
            Directory.CreateDirectory(p);
        }

        // Writes a file. Callers only ever write OUTSIDE Assets/ (logs, shots), so no asset import is triggered.
        static void WriteTextFile(string rel, string text)
        {
            var full = Proj(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, text, new UTF8Encoding(false));
        }

        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return "\"" + sb + "\"";
        }

        static ProcessStats Proc()
        {
            try
            {
                using var p = System.Diagnostics.Process.GetCurrentProcess();
                return new ProcessStats { workingSet = p.WorkingSet64, privateBytes = p.PrivateMemorySize64 };
            }
            catch { return default; }
        }

        static string Inv()
        {
            var ci = CultureInfo.InvariantCulture;
            return ci.Name;
        }

        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        // ---------------------------------------------------------------- preflight

        [MenuItem("AB16 Phase 6/00 Preflight")]
        public static string Preflight()
        {
            EnsureDir(LogDir);
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"generatedUtc\": {J(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))},");
            sb.AppendLine($"  \"unityVersion\": {J(Application.unityVersion)},");
            sb.AppendLine($"  \"platform\": {J(Application.platform.ToString())},");
            sb.AppendLine($"  \"graphicsDeviceType\": {J(SystemInfo.graphicsDeviceType.ToString())},");
            sb.AppendLine($"  \"graphicsDeviceName\": {J(SystemInfo.graphicsDeviceName)},");
            sb.AppendLine($"  \"graphicsDeviceVersion\": {J(SystemInfo.graphicsDeviceVersion)},");
            sb.AppendLine($"  \"graphicsShaderLevel\": {SystemInfo.graphicsShaderLevel},");
            sb.AppendLine($"  \"supportsComputeShaders\": {(SystemInfo.supportsComputeShaders ? "true" : "false")},");
            sb.AppendLine($"  \"graphicsUVStartsAtTop\": {(SystemInfo.graphicsUVStartsAtTop ? "true" : "false")},");
            sb.AppendLine($"  \"graphicsMemoryMB\": {SystemInfo.graphicsMemorySize},");
            sb.AppendLine($"  \"systemMemoryMB\": {SystemInfo.systemMemorySize},");
            sb.AppendLine($"  \"processorCount\": {SystemInfo.processorCount},");
            sb.AppendLine($"  \"processorType\": {J(SystemInfo.processorType)},");
            sb.AppendLine($"  \"maxTextureSize\": {SystemInfo.maxTextureSize},");
            sb.AppendLine($"  \"computeThreadGroupSize\": [{SystemInfo.maxComputeWorkGroupSizeX},{SystemInfo.maxComputeWorkGroupSizeY},{SystemInfo.maxComputeWorkGroupSizeZ}],");
            sb.AppendLine($"  \"qualityLevelIndex\": {QualitySettings.GetQualityLevel()},");
            sb.AppendLine($"  \"qualityLevelName\": {J(QualitySettings.names.Length > QualitySettings.GetQualityLevel() ? QualitySettings.names[QualitySettings.GetQualityLevel()] : "?")},");

            // pipeline + renderer features
            var pipelines = new List<string>();
            var seen = new HashSet<string>();
            void AddPipeline(RenderPipelineAsset a, string origin)
            {
                if (a == null) { return; }
                var path = AssetDatabase.GetAssetPath(a);
                var key = (path ?? a.name) + "|" + origin;
                if (!seen.Add(key)) return;
                pipelines.Add(RenderPipelineJson(a, path, origin));
            }

            try
            {
                for (int i = 0; i < QualitySettings.names.Length; i++)
                    AddPipeline(QualitySettings.GetRenderPipelineAssetAt(i), "quality[" + i + "]:" + QualitySettings.names[i]);
            }
            catch (Exception e) { sb.AppendLine($"  \"qualityPipelineProbeError\": {J(e.Message)},"); }
            AddPipeline(GraphicsSettings.currentRenderPipeline, "current");
            AddPipeline(GraphicsSettings.defaultRenderPipeline, "default");

            sb.AppendLine("  \"pipelines\": [" + string.Join(",", pipelines) + "],");

            // renderer data assets (universal only)
            var rds = RendererDataJsonList();
            sb.AppendLine("  \"rendererDataAssets\": [" + string.Join(",", rds) + "],");

            // api support for the compute shaders (wave intrinsics need SM6/DX12 or Vulkan)
            sb.AppendLine($"  \"waveIntrinsicsLikely\": {(SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal ? "true" : "false")},");
            sb.AppendLine($"  \"workingSetBytes\": {Proc().workingSet}");
            sb.AppendLine("}");
            var json = sb.ToString();
            WriteTextFile(LogDir + "/preflight.json", json);
            Debug.Log("[AB16] preflight written; graphics=" + SystemInfo.graphicsDeviceType);
            return json;
        }

        static string RendererFeatureList(UniversalRendererData data)
        {
            var so = new SerializedObject(data);
            var feats = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            var list = new List<string>();
            if (feats != null)
            {
                for (int i = 0; i < feats.arraySize; i++)
                {
                    var f = feats.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableRendererFeature;
                    list.Add("{\"index\":" + i + ",\"name\":" + J(f != null ? f.name : "<null>") +
                             ",\"type\":" + J(f != null ? f.GetType().FullName : "<null>") + "}");
                }
            }
            long[] mapv = Array.Empty<long>();
            if (map != null)
            {
                mapv = new long[map.arraySize];
                for (int i = 0; i < map.arraySize; i++) mapv[i] = map.GetArrayElementAtIndex(i).longValue;
            }
            return "[" + string.Join(",", list) + "]|[" + string.Join(",", mapv) + "]";
        }

        static string RendererDataJsonList()
        {
            var outList = new List<string>();
            var guids = AssetDatabase.FindAssets("t:UniversalRendererData");
            foreach (var g in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (data == null) continue;
                var split = RendererFeatureList(data).Split('|');
                outList.Add("{\"path\":" + J(path) + ",\"features\":" + split[0] + ",\"featureMap\":" + split[1] + "}");
            }
            // also the built-in renderer datas that live inside pipeline assets
            return string.Join(",", outList);
        }

        static string RenderPipelineJson(RenderPipelineAsset a, string path, string origin)
        {
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"origin\":" + J(origin) + ",");
            sb.Append("\"path\":" + J(path ?? "") + ",");
            sb.Append("\"type\":" + J(a.GetType().FullName) + ",");
            sb.Append("\"name\":" + J(a.name) + ",");
            if (a is UniversalRenderPipelineAsset ua)
            {
                sb.Append($"\"supportsHDR\":{(ua.supportsHDR ? "true" : "false")},");
                sb.Append($"\"msaa\":{ua.msaaSampleCount},");
                sb.Append($"\"renderScale\":{F((double)ua.renderScale)},");
                var items = new List<string>();
                try
                {
                    var so = new SerializedObject(ua);
                    var listProp = so.FindProperty("m_RendererDataList");
                    if (listProp != null)
                    {
                        for (int i = 0; i < listProp.arraySize; i++)
                        {
                            var d = listProp.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableRendererData;
                            if (d == null) { items.Add("null"); continue; }
                            var p = AssetDatabase.GetAssetPath(d);
                            items.Add("{\"rendererData\":" + J(string.IsNullOrEmpty(p) ? d.name : p) + "}");
                        }
                    }
                }
                catch (Exception e) { items.Add("{\"error\":" + J(e.Message) + "}"); }
                sb.Append("\"renderers\":[" + string.Join(",", items) + "],");
            }
            sb.Append("\"unused\":0}");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- renderer features

        [MenuItem("AB16 Phase 6/01 Add URP Gaussian features")]
        public static string AddUrpFeatures()
        {
            EnsureDir(LogDir);
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == "GaussianSplatting4D");
            if (asm == null)
            {
                var msg = "{\"ok\":false,\"error\":\"assembly GaussianSplatting4D not loaded\"}";
                WriteTextFile(LogDir + "/features.json", msg);
                return msg;
            }
            // order matters: 3D feature first, then 4D feature
            string[] typeNames =
            {
                "GaussianSplatting4D.Runtime.GaussianSplatURPFeature",
                "GaussianSplatting4D.Runtime.Gaussian4DURPFeature",
            };
            var types = new List<Type>();
            foreach (var tn in typeNames)
            {
                var t = asm.GetType(tn);
                if (t == null) Debug.LogWarning("[AB16] feature type not found: " + tn);
                else types.Add(t);
            }

            var report = new StringBuilder();
            report.Append("{\"ok\":true,\"rendererDataAssets\":[");
            bool firstData = true;
            foreach (var g in AssetDatabase.FindAssets("t:UniversalRendererData"))
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (data == null) continue;
                var actions = new List<string>();
                foreach (var t in types)
                {
                    if (HasFeature(data, t.FullName)) { actions.Add("\"present:" + t.Name + "\""); continue; }
                    AddFeature(data, t);
                    actions.Add("\"added:" + t.Name + "\"");
                }
                EditorUtility.SetDirty(data);
                if (!firstData) report.Append(",");
                firstData = false;
                report.Append("{\"path\":" + J(path) + ",\"actions\":[" + string.Join(",", actions) + "],\"features\":" +
                              RendererFeatureList(data).Split('|')[0] + "}");
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            report.Append("]}");
            var json = report.ToString();
            WriteTextFile(LogDir + "/features.json", json);
            Debug.Log("[AB16] URP features: " + json);
            return json;
        }

        // Removes the Gaussian features this tooling added to renderer data assets that live INSIDE read-only
        // packages (URP default renderer, AndroidXR sample renderer). Only project-owned renderer data should
        // carry the features; package assets are left pristine.
        [MenuItem("AB16 Phase 6/01b Revert package renderer-data edits")]
        public static string StripPackageFeatureChanges()
        {
            EnsureDir(LogDir);
            var report = new StringBuilder();
            report.Append("{\"ok\":true,\"reverted\":[");
            bool first = true;
            foreach (var g in AssetDatabase.FindAssets("t:UniversalRendererData"))
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                if (!path.StartsWith("Packages/")) continue;
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (data == null) continue;
                var removed = new List<string>();
                var so = new SerializedObject(data);
                so.Update();
                var feats = so.FindProperty("m_RendererFeatures");
                var map = so.FindProperty("m_RendererFeatureMap");
                for (int i = feats.arraySize - 1; i >= 0; i--)
                {
                    var f = feats.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableRendererFeature;
                    if (f == null) continue;
                    var tn = f.GetType().FullName;
                    if (tn != "GaussianSplatting4D.Runtime.GaussianSplatURPFeature" &&
                        tn != "GaussianSplatting4D.Runtime.Gaussian4DURPFeature") continue;
                    removed.Add(f.GetType().Name);
                    feats.DeleteArrayElementAtIndex(i);
                    if (map != null && i < map.arraySize) map.DeleteArrayElementAtIndex(i);
                    UnityEngine.Object.DestroyImmediate(f, true);
                }
                so.ApplyModifiedPropertiesWithoutUndo();
                if (removed.Count > 0)
                {
                    EditorUtility.SetDirty(data);
                    if (!first) report.Append(",");
                    first = false;
                    report.Append("{\"path\":" + J(path) + ",\"removed\":[" + string.Join(",", removed.Select(J)) + "]}");
                }
            }
            AssetDatabase.SaveAssets();
            report.Append("],\"note\":\"project renderer data untouched\"}");
            var json = report.ToString();
            WriteTextFile(LogDir + "/features_revert.json", json);
            Debug.Log("[AB16] package renderer-data revert: " + json);
            return json;
        }

        static bool HasFeature(UniversalRendererData data, string fullTypeName)
        {
            var so = new SerializedObject(data);
            var feats = so.FindProperty("m_RendererFeatures");
            if (feats == null) return false;
            for (int i = 0; i < feats.arraySize; i++)
            {
                var f = feats.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableRendererFeature;
                if (f != null && f.GetType().FullName == fullTypeName) return true;
            }
            return false;
        }

        static void AddFeature(UniversalRendererData data, Type type)
        {
            var feature = ScriptableObject.CreateInstance(type) as ScriptableRendererFeature;
            if (feature == null) throw new Exception("CreateInstance failed for " + type.FullName);
            feature.name = type.Name;
            AssetDatabase.AddObjectToAsset(feature, data);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out string _, out long localId);

            var so = new SerializedObject(data);
            so.Update();
            var feats = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            feats.InsertArrayElementAtIndex(feats.arraySize);
            feats.GetArrayElementAtIndex(feats.arraySize - 1).objectReferenceValue = feature;
            map.InsertArrayElementAtIndex(map.arraySize);
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        // ---------------------------------------------------------------- import

        [MenuItem("AB16 Phase 6/02 Import main PLY (VeryHigh)")]
        public static string ImportMain() => StartImport(HandoffPly, "converted_world_endpoint");

        public static string StartImport(string plyRel, string assetName)
        {
            EnsureDir(LogDir);
            EnsureDir(AssetFolder);
            var plyFull = Proj(plyRel);
            if (!File.Exists(plyFull))
                return "{\"ok\":false,\"error\":\"missing PLY " + plyFull + "\"}";
            s_importName = assetName;
            s_importStartUtc = DateTime.UtcNow;
            s_procStart = Proc();
            s_lastStatusWrite = -1;
            WriteImportStatus("prepare_started", 0, "");
            try
            {
                s_importTask = GaussianSplatRuntimeLoader.PrepareAsync(plyFull, GaussianSplatRuntimeLoader.Quality.VeryHigh);
            }
            catch (Exception e)
            {
                WriteImportStatus("failed", 0, e.ToString());
                return "{\"ok\":false,\"error\":" + J(e.Message) + "}";
            }
            EditorApplication.update -= ImportTick;
            EditorApplication.update += ImportTick;
            Debug.Log("[AB16] import started for " + plyRel);
            return "{\"ok\":true,\"started\":true}";
        }

        static void WriteImportStatus(string phase, double elapsed, string message)
        {
            var p = Proc();
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"assetName\":" + J(s_importName) + ",");
            sb.Append("\"phase\":" + J(phase) + ",");
            sb.Append("\"elapsedSec\":" + F(Math.Round(elapsed, 2)) + ",");
            sb.Append("\"workingSetMB\":" + F(Math.Round(p.workingSet / 1048576.0, 1)) + ",");
            sb.Append("\"privateMB\":" + F(Math.Round(p.privateBytes / 1048576.0, 1)) + ",");
            sb.Append("\"message\":" + J(message));
            sb.Append("}");
            WriteTextFile(LogDir + "/import_" + s_importName + ".json", sb.ToString());
        }

        static void ImportTick()
        {
            if (s_importTask == null) { EditorApplication.update -= ImportTick; return; }
            double elapsed = (DateTime.UtcNow - s_importStartUtc).TotalSeconds;
            if (!s_importTask.IsCompleted)
            {
                if (elapsed - s_lastStatusWrite >= 1.0)
                {
                    s_lastStatusWrite = elapsed;
                    WriteImportStatus("preparing", elapsed, "");
                }
                return;
            }
            EditorApplication.update -= ImportTick;
            if (s_importTask.IsFaulted)
            {
                WriteImportStatus("failed", elapsed, s_importTask.Exception?.ToString() ?? "unknown");
                Debug.LogError("[AB16] import failed: " + s_importTask.Exception);
                s_importTask = null;
                return;
            }
            try
            {
                var p = s_importTask.Result;
                s_importTask = null;
                WriteImportStatus("writing_files", elapsed, "splats=" + p.splatCount);
                if (!AssetDatabase.IsValidFolder(AssetFolder))
                    AssetDatabase.CreateFolder("Assets/AB16_Phase6", "GaussianAssets");
                var folderFull = Proj(AssetFolder);
                var written = new List<string>();
                void W(string suffix, byte[] data)
                {
                    if (data == null) return;
                    var rel = AssetFolder + "/" + p.name + suffix;
                    File.WriteAllBytes(Proj(rel), data);
                    written.Add(rel + ":" + data.Length);
                }
                W("_chk.bytes", p.chunk);
                W("_pos.bytes", p.pos);
                W("_oth.bytes", p.other);
                W("_col.bytes", p.color);
                W("_shs.bytes", p.sh);
                W("_tmp.bytes", p.temporal);
                WriteImportStatus("importing_assets", elapsed, string.Join(";", written));
                AssetDatabase.Refresh(ImportAssetOptions.ForceUncompressedImport);

                TextAsset TA(string suffix)
                {
                    var rel = AssetFolder + "/" + p.name + suffix;
                    return AssetDatabase.LoadAssetAtPath<TextAsset>(rel);
                }
                var asset = ScriptableObject.CreateInstance<GaussianSplatAsset>();
                asset.name = p.name;
                asset.Initialize(p.splatCount, p.formatPos, p.formatScale, p.formatColor, p.formatSH,
                    p.boundsMin, p.boundsMax, null);
                if (p.temporalFormat == GaussianSplatAsset.TemporalFormat.FreeTimeGS)
                    asset.SetTemporalInfo(p.temporalFormat, p.temporalFrames, p.temporalFirstFrame, p.temporalSegments);
                asset.SetDataHash(p.dataHash);
                asset.SetAssetFiles(TA("_chk.bytes"), TA("_pos.bytes"), TA("_oth.bytes"),
                    TA("_col.bytes"), TA("_shs.bytes"), TA("_tmp.bytes"));
                var assetPath = AssetFolder + "/" + p.name + ".asset";
                if (AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(assetPath) != null)
                    AssetDatabase.DeleteAsset(assetPath);
                AssetDatabase.CreateAsset(asset, assetPath);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                double total = (DateTime.UtcNow - s_importStartUtc).TotalSeconds;
                var detail = new StringBuilder();
                detail.Append("{\"splats\":" + p.splatCount);
                detail.Append(",\"formats\":{\"pos\":" + J(p.formatPos.ToString()) + ",\"scale\":" + J(p.formatScale.ToString()) +
                              ",\"color\":" + J(p.formatColor.ToString()) + ",\"sh\":" + J(p.formatSH.ToString()) + "}");
                detail.Append(",\"temporalFormat\":" + J(p.temporalFormat.ToString()));
                detail.Append(",\"temporalFrames\":" + p.temporalFrames);
                detail.Append(",\"temporalStride\":" + (p.temporal == null ? 0 : p.temporal.Length / Math.Max(1, p.splatCount)));
                detail.Append(",\"temporalBytes\":" + (p.temporal?.Length ?? 0));
                detail.Append(",\"boundsMin\":[" + F(p.boundsMin.x) + "," + F(p.boundsMin.y) + "," + F(p.boundsMin.z) + "]");
                detail.Append(",\"boundsMax\":[" + F(p.boundsMax.x) + "," + F(p.boundsMax.y) + "," + F(p.boundsMax.z) + "]");
                detail.Append(",\"assetPath\":" + J(assetPath));
                detail.Append(",\"written\":[" + string.Join(",", written.Select(J)) + "]");
                detail.Append(",\"peakWorkingSetMB\":" + F(Math.Round(Proc().workingSet / 1048576.0, 1)));
                detail.Append("}");
                WriteImportStatus("done", total, detail.ToString());
                Debug.Log("[AB16] import done in " + total.ToString("F1", CultureInfo.InvariantCulture) + " s : " + detail);
            }
            catch (Exception e)
            {
                WriteImportStatus("failed", (DateTime.UtcNow - s_importStartUtc).TotalSeconds, e.ToString());
                Debug.LogError("[AB16] import post-processing failed: " + e);
            }
        }

        // ---------------------------------------------------------------- temporal buffer audit

        [MenuItem("AB16 Phase 6/03 Audit temporal buffer")]
        public static string AuditTemporal() => AuditTemporalBuffer("converted_world_endpoint");

        public static string AuditTemporalBuffer(string assetName)
        {
            EnsureDir(LogDir);
            var rel = AssetFolder + "/" + assetName + "_tmp.bytes";
            var full = Proj(rel);
            if (!File.Exists(full)) return "{\"ok\":false,\"error\":\"missing " + rel + "\"}";
            var bytes = File.ReadAllBytes(full);
            int n = bytes.Length / kTemporalStrideFtgs;
            if (n == 0) return "{\"ok\":false,\"error\":\"empty temporal buffer\"}";

            double sum = 0;
            float dMin = float.MaxValue, dMax = float.MinValue;
            float tMin = float.MaxValue, tMax = float.MinValue;
            int below002 = 0, below001 = 0, tOut = 0, notFinite = 0, winInert = 0;
            var durations = new float[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * kTemporalStrideFtgs;
                float t = BitConverter.ToSingle(bytes, o + 0);
                float d = BitConverter.ToSingle(bytes, o + 4);
                float w0 = BitConverter.ToSingle(bytes, o + 20);
                float w1 = BitConverter.ToSingle(bytes, o + 24);
                durations[i] = d;
                if (float.IsNaN(t) || float.IsNaN(d) || float.IsInfinity(d)) notFinite++;
                if (d < dMin) dMin = d;
                if (d > dMax) dMax = d;
                if (t < tMin) tMin = t;
                if (t > tMax) tMax = t;
                if (d < 0.02f) below002++;
                if (d < 0.01f) below001++;
                if (t < 0f || t > 1f) tOut++;
                if (w0 <= -1e29f && w1 >= 1e29f) winInert++;
                sum += d;
            }
            Array.Sort(durations);
            float median = durations[n / 2];
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"file\":" + J(rel) + ",");
            sb.Append("\"bytes\":" + bytes.Length + ",");
            sb.Append("\"stride\":32,");
            sb.Append("\"count\":" + n + ",");
            sb.Append("\"durationMin\":" + F(dMin) + ",");
            sb.Append("\"durationMedian\":" + F(median) + ",");
            sb.Append("\"durationMax\":" + F(dMax) + ",");
            sb.Append("\"durationMean\":" + F(Math.Round(sum / n, 9)) + ",");
            sb.Append("\"countDurationBelow0.02\":" + below002 + ",");
            sb.Append("\"countDurationBelow0.01\":" + below001 + ",");
            sb.Append("\"countTimeOutside01\":" + tOut + ",");
            sb.Append("\"countNonFinite\":" + notFinite + ",");
            sb.Append("\"countWindowInert\":" + winInert + ",");
            sb.Append("\"timeMin\":" + F(tMin) + ",");
            sb.Append("\"timeMax\":" + F(tMax));
            sb.Append("}");
            var json = sb.ToString();
            WriteTextFile(LogDir + "/temporal_audit_" + assetName + ".json", json);
            Debug.Log("[AB16] temporal audit: " + json);
            return json;
        }

        // ---------------------------------------------------------------- cameras + capture

        public class CamDef
        {
            public string id;
            public Matrix4x4 view;
            public Matrix4x4 proj;
            public float near, far;
            public int width, height;
        }

        public static List<CamDef> LoadCameras(string relPath)
        {
            var full = Proj(relPath);
            var result = new List<CamDef>();
            foreach (var raw in File.ReadAllLines(full))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var tok = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                if (tok.Length < 38) throw new Exception("camera line too short (" + tok.Length + " tokens): " + line);
                var ci = CultureInfo.InvariantCulture;
                int k = 0;
                var c = new CamDef { id = tok[k++] };
                float[] v = new float[16];
                for (int i = 0; i < 16; i++) v[i] = float.Parse(tok[k++], ci);
                float[] p = new float[16];
                for (int i = 0; i < 16; i++) p[i] = float.Parse(tok[k++], ci);
                c.near = float.Parse(tok[k++], ci);
                c.far = float.Parse(tok[k++], ci);
                c.width = int.Parse(tok[k++], ci);
                c.height = int.Parse(tok[k++], ci);
                c.view = new Matrix4x4();
                c.proj = new Matrix4x4();
                for (int r = 0; r < 4; r++)
                {
                    c.view.SetRow(r, new Vector4(v[r * 4 + 0], v[r * 4 + 1], v[r * 4 + 2], v[r * 4 + 3]));
                    c.proj.SetRow(r, new Vector4(p[r * 4 + 0], p[r * 4 + 1], p[r * 4 + 2], p[r * 4 + 3]));
                }
                result.Add(c);
            }
            return result;
        }

        static byte[] CaptureBytes(Camera cam, CamDef c, float time, out double ms)
        {
            int w = c.width, h = c.height;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.name = "AB16CaptureRT";
            rt.Create();
            var prevTarget = cam.targetTexture;
            cam.targetTexture = rt;
            cam.nearClipPlane = c.near;
            cam.farClipPlane = c.far;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.worldToCameraMatrix = c.view;
            cam.projectionMatrix = c.proj;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            ms = sw.Elapsed.TotalMilliseconds;
            var png = tex.EncodeToPNG();
            cam.targetTexture = prevTarget;
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            return png;
        }

        [MenuItem("AB16 Phase 6/10 Build validation scene")]
        public static string BuildValidationScene() => BuildScene("converted_world_endpoint", true);

        public static string BuildScene(string assetName, bool save)
        {
            var assetPath = AssetFolder + "/" + assetName + ".asset";
            var asset = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(assetPath);
            if (asset == null) return "{\"ok\":false,\"error\":\"asset not found: " + assetPath + "\"}";
            var tmpPath = AssetFolder + "/" + assetName + "_tmp.bytes";
            var tmp = AssetDatabase.LoadAssetAtPath<TextAsset>(tmpPath);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("AB16_4DGS");
            var rend = go.AddComponent<Gaussian4DSplatRenderer>();
            rend.m_Asset = asset;
            rend.m_SplatScale = 1f;
            rend.m_Is4D = 1f;
            var player = go.AddComponent<Gaussian4DPlayer>();
            player.temporalDataAsset = tmp;
            player.playOnStart = false;
            player.loop = true;
            player.fps = 673125f / 11186f;   // capture fps from conversion_metadata (60.1757)
            player.duration = 1f;
            player.numFrames = asset.temporalFrames > 1 ? asset.temporalFrames : 121;
            player.previewTime = 0f;
            player.maxSplatSize = 0f;
            player.minSplatOpacity = 0f;
            player.temporalCutoff = 0f;    // FreeTimeGS path does not use the 4C4D cutoff

            var camGo = new GameObject("AB16_Cam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            cam.allowHDR = false;
            cam.allowMSAA = false;

            if (save)
            {
                EnsureDir("Assets/AB16_Phase6/Scenes");
                var scenePath = "Assets/AB16_Phase6/Scenes/AB16_Validation.unity";
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene, scenePath);
                Debug.Log("[AB16] saved validation scene " + scenePath);
            }
            rend.Update();
            return "{\"ok\":true,\"scene\":\"" + (save ? "Assets/AB16_Phase6/Scenes/AB16_Validation.unity" : "<unsaved>") +
                   "\",\"temporalFrames\":" + asset.temporalFrames + ",\"temporalFormat\":" + J(asset.temporalFormat.ToString()) + "}";
        }

        [MenuItem("AB16 Phase 6/11 Capture 12 stills")]
        public static string CaptureMain() => CaptureAll("converted_world_endpoint");

        static readonly (string id, float t)[] kTimes =
        {
            ("f015", 0.125f),
            ("f060", 0.500f),
            ("f105", 0.875f),
        };

        public static string CaptureAll(string assetName, string subdir = null)
        {
            var shotsDir = string.IsNullOrEmpty(subdir) ? ShotsDir : ShotsDir + "/" + subdir;
            EnsureDir(shotsDir);
            var cams = LoadCameras(CamerasFile);
            var go = GameObject.Find("AB16_4DGS");
            var camGo = GameObject.Find("AB16_Cam");
            if (go == null || camGo == null)
            {
                var built = BuildScene(assetName, false);
                if (built.Contains("\"ok\":false")) return built;
                go = GameObject.Find("AB16_4DGS");
                camGo = GameObject.Find("AB16_Cam");
            }
            var rend = go.GetComponent<Gaussian4DSplatRenderer>();
            var player = go.GetComponent<Gaussian4DPlayer>();
            var cam = camGo.GetComponent<Camera>();
            if (rend == null || player == null || cam == null)
                return "{\"ok\":false,\"error\":\"missing components on scene objects\"}";

            rend.m_Asset = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(AssetFolder + "/" + assetName + ".asset");
            var tmp = AssetDatabase.LoadAssetAtPath<TextAsset>(AssetFolder + "/" + assetName + "_tmp.bytes");
            if (tmp != null) player.temporalDataAsset = tmp;
            player.playOnStart = false;
            player.fps = 673125f / 11186f;
            if (rend.m_Asset != null && rend.m_Asset.temporalFrames > 1) player.numFrames = rend.m_Asset.temporalFrames;
            player.duration = 1f;

            var items = new List<string>();
            foreach (var ct in kTimes)
            {
                foreach (var c in cams)
                {
                    player.previewTime = ct.t;
                    player.RefreshEditorDisplay();
                    rend.m_Is4D = 1f;
                    rend.m_TemporalCurrentTime = ct.t;
                    rend.Update();
                    var png = CaptureBytes(cam, c, ct.t, out double ms);
                    var rel = shotsDir + "/unity_" + ct.id + "_" + c.id + ".png";
                    File.WriteAllBytes(Proj(rel), png);
                    items.Add("{\"shot\":" + J(ct.id + "_" + c.id) + ",\"time\":" + F(ct.t) + ",\"bytes\":" + png.Length +
                              ",\"renderMs\":" + F(Math.Round(ms, 2)) + ",\"path\":" + J(rel) + "}");
                    Debug.Log($"[AB16] captured {ct.id} {c.id} ({ms:F1} ms)");
                }
            }
            var json = "{\"ok\":true,\"fps\":" + F(673125.0 / 11186.0) + ",\"numFrames\":" + player.numFrames + ",\"captures\":[" + string.Join(",", items) + "]}";
            WriteTextFile(LogDir + "/captures_" + assetName + ".json", json);
            return json;
        }

        // ---------------------------------------------------------------- performance probe

        public static string PerfProbe(string assetName, int frames = 24)
        {
            var cams = LoadCameras(CamerasFile);
            var go = GameObject.Find("AB16_4DGS");
            var camGo = GameObject.Find("AB16_Cam");
            if (go == null || camGo == null) return "{\"ok\":false,\"error\":\"build the scene first\"}";
            var player = go.GetComponent<Gaussian4DPlayer>();
            var cam = camGo.GetComponent<Camera>();
            var c = cams[0];
            player.previewTime = 0.5f;
            player.RefreshEditorDisplay();
            // warm-up
            for (int i = 0; i < 3; i++) CaptureBytes(cam, c, 0.5f, out _);
            var times = new List<double>();
            for (int i = 0; i < frames; i++) { CaptureBytes(cam, c, 0.5f, out double ms); times.Add(ms); }
            times.Sort();
            double med = times[times.Count / 2];
            double p95 = times[Math.Min(times.Count - 1, (int)(times.Count * 0.95))];
            var json = "{\"ok\":true,\"resolution\":" + c.width + "x" + c.height + ",\"frames\":" + frames +
                       ",\"medianMs\":" + F(Math.Round(med, 2)) + ",\"p95Ms\":" + F(Math.Round(p95, 2)) +
                       ",\"minMs\":" + F(Math.Round(times[0], 2)) + ",\"maxMs\":" + F(Math.Round(times[times.Count - 1], 2)) +
                       ",\"medianFps\":" + F(Math.Round(1000.0 / med, 2)) +
                       ",\"passInfo\":" + J(Gaussian4DSplatRenderer.lastPassInfo) + "}";
            WriteTextFile(LogDir + "/perf_" + assetName + ".json", json);
            return json;
        }

        // ---------------------------------------------------------------- misc

        public static string AssetInfo(string assetName)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(AssetFolder + "/" + assetName + ".asset");
            if (asset == null) return "{\"ok\":false}";
            var sb = new StringBuilder();
            sb.Append("{\"name\":" + J(asset.name));
            sb.Append(",\"splatCount\":" + asset.splatCount);
            sb.Append(",\"formatVersion\":" + asset.formatVersion);
            sb.Append(",\"temporalFormat\":" + J(asset.temporalFormat.ToString()));
            sb.Append(",\"temporalFrames\":" + asset.temporalFrames);
            sb.Append(",\"temporalStride\":" + asset.temporalStride);
            sb.Append(",\"temporalDataBytes\":" + (asset.temporalData != null ? asset.temporalData.bytes.Length : -1));
            sb.Append(",\"posBytes\":" + (asset.posData != null ? asset.posData.bytes.Length : -1));
            sb.Append(",\"shBytes\":" + (asset.shData != null ? asset.shData.bytes.Length : -1));
            sb.Append(",\"colorBytes\":" + (asset.colorData != null ? asset.colorData.bytes.Length : -1));
            sb.Append(",\"otherBytes\":" + (asset.otherData != null ? asset.otherData.bytes.Length : -1));
            sb.Append(",\"boundsMin\":[" + F(asset.boundsMin.x) + "," + F(asset.boundsMin.y) + "," + F(asset.boundsMin.z) + "]");
            sb.Append(",\"boundsMax\":[" + F(asset.boundsMax.x) + "," + F(asset.boundsMax.y) + "," + F(asset.boundsMax.z) + "]");
            sb.Append("}");
            WriteTextFile(LogDir + "/assetinfo_" + assetName + ".json", sb.ToString());
            return sb.ToString();
        }

        // Runs the full W1/W2 pipeline for a given PLY in one go (import -> audit -> scene -> captures)
        [MenuItem("AB16 Phase 6/20 Smoke test synth W1")]
        public static string SmokeSynth() => StartImport(Proj("AB16_Phase6_Work/ref/synth_w1.ftgs.ply"), "synth_w1");
    }
}

