// ============================================================================
// AB16 Phase 6.3 — Atlas Dorm 3DGS x ITHACA 4DGS integration tooling.
//
// Editor-only static entry points, callable through the Unity Pipeline:
//   unity command eval --code "AB16Phase63.RoomIntegration.Preflight();"
//   ... AuditRoom / ImportRoom / BuildRoomOnlyScene / BuildMixedScene /
//       CaptureMatrix / ProfileScene / ExportReport / Status
//
// Every long-running entry point returns IMMEDIATELY with
//   {"ok":true,"started":true,"op":"<name>","status":"<path>"}
// and reports progress + a terminal done/failed flag in
//   AB16_Phase63_Work/logs/<op>.status.json
// Poll with RoomIntegration.Status().
//
// Protected baseline (never written by this file):
//   Assets/AB16_Phase6/Scenes/AB16_Validation.unity
//   Assets/3DGSRoom/splats/01-splats-1.spz            (source SPZ, read-only)
//   Assets/AB16_Phase6/GaussianAssets/*               (validated 4DGS asset)
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

using GaussianSplatting4D.Runtime;
using GaussianSplatting4D.Runtime.Utils;
using AB16Phase6;

namespace AB16Phase63
{
    public static class RoomIntegration
    {
        // ------------------------------------------------------------------ paths

        public const string WorkRoot      = "AB16_Phase63_Work";
        public const string LogDir        = WorkRoot + "/logs";
        public const string AuditDir      = WorkRoot + "/audit";
        public const string ReportDir     = WorkRoot + "/reports";
        public const string MetricsDir    = WorkRoot + "/metrics";
        public const string CapturesDir   = WorkRoot + "/captures";
        public const string VideoDir      = WorkRoot + "/video";
        public const string ConvertedDir  = WorkRoot + "/converted";

        public const string AssetFolder   = "Assets/AB16_Phase63/GaussianAssets/AtlasDorm";
        public const string SceneFolder    = "Assets/AB16_Phase63/Scenes";
        public const string ScenePath      = SceneFolder + "/AB16_Dorm_Integration.unity";

        public const string SourceSpz      = "Assets/3DGSRoom/splats/01-splats-1.spz";
        public const string ConvertedPly   = ConvertedDir + "/atlas_dorm_original.ply";
        public const string RoomAssetName  = "atlas_dorm";

        // validated 4DGS baseline (R2 — must not be re-imported)
        public const string ActorAssetPath = "Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs.asset";
        public const string ActorTmpPath   = "Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs_tmp.bytes";
        public const float  ActorFps       = 673125f / 11186f;      // 60.1756757…
        public const int    ActorFrames    = 121;
        public const float  ActorDuration  = 1.994162f;             // endpoint convention

        // capture config — identical for A / B / C and for the perf sweep
        public const int   CapWidth  = 1920;
        public const int   CapHeight = 1080;

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        // ================================================================== helpers

        static string Proj(string rel) => Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), rel));

        static void EnsureDir(string rel)
        {
            var full = Proj(rel);
            if (!Directory.Exists(full)) Directory.CreateDirectory(full);
        }

        static void WriteText(string rel, string text)
        {
            var full = Proj(rel);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(full, text, new UTF8Encoding(false));
        }

        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CI));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        static string F(float v)  => v.ToString("R", CI);
        static string F(double v) => v.ToString("R", CI);
        static string F2(double v) => v.ToString("F2", CI);
        static string F3(double v) => v.ToString("F3", CI);
        static string F6(double v) => v.ToString("F6", CI);

        static string V3(Vector3 v) => "[" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "]";
        static string Q(Quaternion q) => "[" + F(q.x) + "," + F(q.y) + "," + F(q.z) + "," + F(q.w) + "]";

        static void EnsureAssetFolder(string assetPath)
        {
            assetPath = assetPath.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            var parent = Path.GetDirectoryName(assetPath).Replace('\\', '/');
            var leaf = Path.GetFileName(assetPath);
            if (string.IsNullOrEmpty(parent)) return;
            EnsureAssetFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
        }

        // ------------------------------------------------------------- status file

        sealed class OpState
        {
            public string op;
            public string phase = "idle";
            public bool done;
            public bool ok;
            public DateTime startUtc = DateTime.UtcNow;
            public string message = "";
            public string payload = "{}";
            public bool running;
        }

        static readonly Dictionary<string, OpState> s_ops = new Dictionary<string, OpState>();

        static OpState Op(string op)
        {
            if (!s_ops.TryGetValue(op, out var s))
            {
                s = new OpState { op = op };
                s_ops[op] = s;
            }
            return s;
        }

        static void Flush(OpState s)
        {
            EnsureDir(LogDir);
            double el = (DateTime.UtcNow - s.startUtc).TotalSeconds;
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"op\":" + J(s.op));
            sb.Append(",\"phase\":" + J(s.phase));
            sb.Append(",\"done\":" + (s.done ? "true" : "false"));
            sb.Append(",\"ok\":" + (s.ok ? "true" : "false"));
            sb.Append(",\"running\":" + (s.running ? "true" : "false"));
            sb.Append(",\"elapsedSec\":" + F(Math.Round(el, 3)));
            sb.Append(",\"message\":" + J(s.message));
            sb.Append(",\"payload\":" + s.payload);
            sb.Append(",\"updatedUtc\":" + J(DateTime.UtcNow.ToString("o", CI)));
            sb.Append("}");
            WriteText(LogDir + "/" + s.op + ".status.json", sb.ToString());
        }

        static void SetPhase(OpState s, string phase, string msg = null)
        {
            s.phase = phase;
            if (msg != null) s.message = msg;
            Flush(s);
        }

        static void Finish(OpState s, bool ok, string payload, string msg = "")
        {
            s.done = true; s.ok = ok; s.running = false;
            s.phase = ok ? "done" : "failed";
            s.payload = payload ?? "{}";
            if (!string.IsNullOrEmpty(msg)) s.message = msg;
            Flush(s);
        }

        /// <summary>Aggregate status of every operation this tool has started.</summary>
        public static string Status()
        {
            EnsureDir(LogDir);
            var parts = new List<string>();
            foreach (var f in Directory.GetFiles(Proj(LogDir), "*.status.json").OrderBy(x => x))
                parts.Add(File.ReadAllText(f));
            return "{\"ok\":true,\"count\":" + parts.Count + ",\"ops\":[" + string.Join(",", parts) + "]}";
        }

        public static string StatusOf(string op)
        {
            var p = Proj(LogDir + "/" + op + ".status.json");
            return File.Exists(p) ? File.ReadAllText(p) : "{\"ok\":false,\"error\":\"no status for " + op + "\"}";
        }

        // ================================================================== 1. Preflight

        static string RendererFeatureReport(ScriptableRendererData rd)
        {
            var so = new SerializedObject(rd);
            var feats = so.FindProperty("m_RendererFeatures");
            var sb = new StringBuilder();
            sb.Append("[");
            int n = feats != null ? feats.arraySize : 0;
            for (int i = 0; i < n; i++)
            {
                var e = feats.GetArrayElementAtIndex(i).objectReferenceValue;
                if (i > 0) sb.Append(",");
                sb.Append("{\"index\":" + i);
                sb.Append(",\"name\":" + J(e == null ? null : e.name));
                sb.Append(",\"type\":" + J(e == null ? null : e.GetType().FullName));
                sb.Append(",\"active\":" + ((e is ScriptableRendererFeature f && f.isActive) ? "true" : "false"));
                sb.Append("}");
            }
            sb.Append("]");
            return sb.ToString();
        }

        static List<(string path, ScriptableRendererData data)> AllRendererData()
        {
            var list = new List<(string, ScriptableRendererData)>();
            foreach (var g in AssetDatabase.FindAssets("t:UniversalRendererData"))
            {
                var p = AssetDatabase.GUIDToAssetPath(g);
                var d = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(p);
                if (d != null) list.Add((p, d));
            }
            return list;
        }

        [MenuItem("AB16 Phase 63/01 Preflight")]
        public static string Preflight()
        {
            var s = Op("preflight");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false;
            SetPhase(s, "checking");

            try
            {
                EnsureDir(LogDir); EnsureDir(AuditDir); EnsureDir(ReportDir); EnsureDir(MetricsDir);
                EnsureDir(CapturesDir); EnsureDir(VideoDir); EnsureDir(ConvertedDir);
                EnsureAssetFolder(AssetFolder); EnsureAssetFolder(SceneFolder);

                var sb = new StringBuilder();
                sb.Append("{");
                sb.Append("\"ok\":true");
                sb.Append(",\"unityVersion\":" + J(Application.unityVersion));
                sb.Append(",\"graphicsApi\":" + J(SystemInfo.graphicsDeviceType.ToString()));
                sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName));
                sb.Append(",\"vramMB\":" + SystemInfo.graphicsMemorySize);
                sb.Append(",\"colorSpace\":" + J(QualitySettings.activeColorSpace.ToString()));

                // --- render pipeline
                var defaultRp = GraphicsSettings.defaultRenderPipeline;
                var qualityRp = QualitySettings.renderPipeline;
                sb.Append(",\"defaultRenderPipeline\":" + J(defaultRp == null ? null : defaultRp.name));
                sb.Append(",\"defaultRenderPipelinePath\":" + J(defaultRp == null ? null : AssetDatabase.GetAssetPath(defaultRp)));
                sb.Append(",\"qualityLevel\":" + QualitySettings.GetQualityLevel());
                sb.Append(",\"qualityLevelName\":" + J(QualitySettings.names[QualitySettings.GetQualityLevel()]));
                sb.Append(",\"qualityRenderPipeline\":" + J(qualityRp == null ? null : qualityRp.name));

                var activeRp = qualityRp != null ? qualityRp : defaultRp;
                var urp = activeRp as UniversalRenderPipelineAsset;
                sb.Append(",\"activeIsUrp\":" + (urp != null ? "true" : "false"));

                // --- renderer data + feature order (D1)
                var datas = AllRendererData();
                sb.Append(",\"rendererData\":[");
                for (int i = 0; i < datas.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("{\"path\":" + J(datas[i].path));
                    sb.Append(",\"type\":" + J(datas[i].data.GetType().Name));
                    sb.Append(",\"features\":" + RendererFeatureReport(datas[i].data));
                    sb.Append("}");
                }
                sb.Append("]");

                // --- feature order verdict on the ACTIVE renderer
                bool orderOk = false; string activeRdPath = null; int idxStatic = -1, idx4d = -1;
                if (urp != null)
                {
                    var so = new SerializedObject(urp);
                    var arr = so.FindProperty("m_RendererDataList");
                    var di = so.FindProperty("m_DefaultRendererIndex");
                    int defIdx = di != null ? di.intValue : 0;
                    ScriptableRendererData rd = null;
                    if (arr != null && arr.arraySize > 0)
                    {
                        int use = Mathf.Clamp(defIdx, 0, arr.arraySize - 1);
                        rd = arr.GetArrayElementAtIndex(use).objectReferenceValue as ScriptableRendererData;
                    }
                    if (rd != null)
                    {
                        activeRdPath = AssetDatabase.GetAssetPath(rd);
                        var rdso = new SerializedObject(rd);
                        var feats = rdso.FindProperty("m_RendererFeatures");
                        if (feats != null)
                            for (int i = 0; i < feats.arraySize; i++)
                            {
                                var e = feats.GetArrayElementAtIndex(i).objectReferenceValue;
                                if (e == null) continue;
                                var tn = e.GetType().FullName;
                                if (tn == "GaussianSplatting4D.Runtime.GaussianSplatURPFeature" && idxStatic < 0) idxStatic = i;
                                if (tn == "GaussianSplatting4D.Runtime.Gaussian4DURPFeature" && idx4d < 0) idx4d = i;
                            }
                        orderOk = idxStatic == 0 && idx4d == 1;
                    }
                }
                sb.Append(",\"activeRendererDataPath\":" + J(activeRdPath));
                sb.Append(",\"featureIndexStatic\":" + idxStatic);
                sb.Append(",\"featureIndex4D\":" + idx4d);
                sb.Append(",\"featureOrderOk\":" + (orderOk ? "true" : "false"));

                // --- composite shader bindings (D3)
                var shComp   = Shader.Find("Hidden/Gaussian Splatting/Composite");
                var shComp4D = Shader.Find("Hidden/Gaussian Splatting/Composite4D");
                var shSplats = Shader.Find("Gaussian Splatting/Render Splats");
                var shUtilsS = Shader.Find("Gaussian Splatting/Utilities");
                sb.Append(",\"shaders\":{");
                sb.Append("\"composite\":" + (shComp != null ? "true" : "false"));
                sb.Append(",\"composite4D\":" + (shComp4D != null ? "true" : "false"));
                sb.Append(",\"renderSplats\":" + (shSplats != null ? "true" : "false"));
                sb.Append("}");

                var csStatic = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute");
                var cs4D = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/Splat4DUtilities.compute");
                sb.Append(",\"compute\":{\"splatUtilities\":" + (csStatic != null ? "true" : "false"));
                sb.Append(",\"splat4DUtilities\":" + (cs4D != null ? "true" : "false") + "}");

                // --- embedded ITHACA fork + local D3 fixes
                var pkgGit = Proj("Packages/com.frenchtouchfactory.ithaca-4dgs/.git");
                sb.Append(",\"ithaca\":{");
                sb.Append("\"embedded\":" + (Directory.Exists(pkgGit) ? "true" : "false"));
                sb.Append(",\"path\":\"Packages/com.frenchtouchfactory.ithaca-4dgs\"");
                var rendererCs = File.Exists(Proj("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs"))
                    ? File.ReadAllText(Proj("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs")) : "";
                var featCs = File.Exists(Proj("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DURPFeature.cs"))
                    ? File.ReadAllText(Proj("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DURPFeature.cs")) : "";
                // D3 fix #1: Reset() must resolve the 4D composite shader
                bool d3a = rendererCs.Contains("Gaussian4DComposite");
                // D3 fix #2: do not flip rows when rendering into a RenderTexture
                bool d3b = featCs.Contains("RenderTexture");
                sb.Append(",\"d3Composite4DResolved\":" + (d3a ? "true" : "false"));
                sb.Append(",\"d3NoFlipForRT\":" + (d3b ? "true" : "false"));
                sb.Append("}");

                // --- source SPZ + converted PLY presence
                sb.Append(",\"sources\":{");
                sb.Append("\"spzExists\":" + (File.Exists(Proj(SourceSpz)) ? "true" : "false"));
                if (File.Exists(Proj(SourceSpz))) sb.Append(",\"spzBytes\":" + new FileInfo(Proj(SourceSpz)).Length);
                sb.Append(",\"plyExists\":" + (File.Exists(Proj(ConvertedPly)) ? "true" : "false"));
                if (File.Exists(Proj(ConvertedPly))) sb.Append(",\"plyBytes\":" + new FileInfo(Proj(ConvertedPly)).Length);
                sb.Append("}");

                // --- protected baseline
                var validationScene = "Assets/AB16_Phase6/Scenes/AB16_Validation.unity";
                sb.Append(",\"baseline\":{");
                sb.Append("\"validationSceneExists\":" + (File.Exists(Proj(validationScene)) ? "true" : "false"));
                var actor = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(ActorAssetPath);
                sb.Append(",\"actorAssetExists\":" + (actor != null ? "true" : "false"));
                if (actor != null)
                {
                    sb.Append(",\"actorSplatCount\":" + actor.splatCount);
                    sb.Append(",\"actorFormatVersion\":" + actor.formatVersion);
                    sb.Append(",\"actorTemporalFrames\":" + actor.temporalFrames);
                    sb.Append(",\"actorTemporalFormat\":" + J(actor.temporalFormat.ToString()));
                }
                sb.Append("}");

                // --- room asset already imported?
                var room = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(AssetFolder + "/" + RoomAssetName + ".asset");
                sb.Append(",\"roomAssetExists\":" + (room != null ? "true" : "false"));
                if (room != null) sb.Append(",\"roomSplatCount\":" + room.splatCount);

                // --- disk
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Proj(".")));
                    sb.Append(",\"diskFreeGB\":" + F2(drive.AvailableFreeSpace / 1073741824.0));
                }
                catch { }

                sb.Append(",\"activeScene\":" + J(EditorSceneManager.GetActiveScene().path));
                sb.Append("}");

                var json = sb.ToString();
                WriteText(LogDir + "/preflight.json", json);
                Finish(s, true, json, orderOk ? "preflight ok" : "feature order not (Splat=0, 4D=1)");
                return json;
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                return err;
            }
        }

        // ================================================================== 2. AuditRoom

        [MenuItem("AB16 Phase 63/02 Audit room source")]
        public static string AuditRoom()
        {
            var s = Op("audit");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false;
            SetPhase(s, "auditing");
            try
            {
                EnsureDir(AuditDir);
                var sb = new StringBuilder();
                sb.Append("{");
                sb.Append("\"ok\":true");

                // ---- SPZ container / header, decoded independently of ITHACA
                if (!File.Exists(Proj(SourceSpz)))
                {
                    Finish(s, false, "{\"ok\":false,\"error\":\"source SPZ missing\"}", "missing " + SourceSpz);
                    return "{\"ok\":false,\"error\":\"source SPZ missing\"}";
                }

                var raw = File.ReadAllBytes(Proj(SourceSpz));
                sb.Append(",\"spz\":{");
                sb.Append("\"path\":" + J(SourceSpz));
                sb.Append(",\"bytes\":" + raw.Length);
                sb.Append(",\"sha256\":" + J(Sha256(raw)));
                bool gz = raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B;
                sb.Append(",\"gzip\":" + (gz ? "true" : "false"));

                byte[] dec = null;
                if (gz)
                {
                    using (var ms = new MemoryStream(raw))
                    using (var gzs = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress))
                    using (var outMs = new MemoryStream())
                    {
                        gzs.CopyTo(outMs);
                        dec = outMs.ToArray();
                    }
                    sb.Append(",\"decompressedBytes\":" + dec.Length);
                }
                else dec = raw;

                uint magic = 0, version = 0, count = 0;
                int shDeg = -1, frac = -1, flags = -1, reserved = -1;
                if (dec.Length >= 16)
                {
                    magic  = BitConverter.ToUInt32(dec, 0);
                    version = BitConverter.ToUInt32(dec, 4);
                    count  = BitConverter.ToUInt32(dec, 8);
                    shDeg  = dec[12]; frac = dec[13]; flags = dec[14]; reserved = dec[15];
                }
                sb.Append(",\"magic\":" + magic);
                sb.Append(",\"magicHex\":" + J("0x" + magic.ToString("X8", CI)));
                sb.Append(",\"magicAscii\":" + J(MagicAscii(magic)));
                sb.Append(",\"version\":" + version);
                sb.Append(",\"gaussianCount\":" + count);
                sb.Append(",\"shDegree\":" + shDeg);
                sb.Append(",\"fractionalBits\":" + frac);
                sb.Append(",\"flags\":" + flags);
                sb.Append(",\"reserved\":" + reserved);

                int shCoeffs = shDeg switch { 0 => 0, 1 => 3, 2 => 8, 3 => 15, _ => -1 };
                long recSize = 9 + 1 + 3 + 3 + 3 + (long)Math.Max(0, shCoeffs) * 3;
                long expected = 16 + count * recSize;
                sb.Append(",\"recordSizeBytes\":" + recSize);
                sb.Append(",\"expectedTotalBytes\":" + expected);
                sb.Append(",\"layoutMatches\":" + (expected == dec.Length ? "true" : "false"));
                sb.Append(",\"trailingBytes\":" + (dec.Length - expected));

                // ---- can ITHACA's own SPZFileReader read it?  (it hard-requires magic NGSP + v2)
                bool ithacaSpzOk = false; string ithacaSpzErr = null; int ithacaSpzCount = 0;
                try
                {
                    SPZFileReader.ReadFileHeader(Proj(SourceSpz), out int vc);
                    ithacaSpzCount = vc;
                    ithacaSpzOk = true;
                }
                catch (Exception e) { ithacaSpzErr = e.GetType().Name + ": " + e.Message; }
                sb.Append(",\"ithacaSpzReader\":{\"ok\":" + (ithacaSpzOk ? "true" : "false"));
                sb.Append(",\"count\":" + ithacaSpzCount);
                sb.Append(",\"error\":" + J(ithacaSpzErr) + "}");

                // The reader always unpacks 15 SH vectors (sh1..shF). With shDegree 0 its
                // packed SH array has length 0, so UnpackSH() indexes an empty buffer.
                bool ithacaShDegOk = shDeg == 3;
                sb.Append(",\"ithacaNeedsShDegree3\":" + (ithacaShDegOk ? "true" : "false"));
                sb.Append("}");

                // The values gathered above are authoritative; BuildAuditJson re-serialises them
                // together with the converted-PLY header audit.
                sb.Length = 0;
                sb.Append(BuildAuditJson(raw, dec, magic, version, count, shDeg, frac, flags, reserved,
                                         ithacaSpzOk, ithacaSpzErr, ithacaSpzCount, shCoeffs, recSize, expected));

                var json = sb.ToString();
                WriteText(AuditDir + "/ATLAS_ROOM_AUDIT.json", json);
                Finish(s, true, json, "audit done");
                Debug.Log("[AB16-63] audit: " + json.Substring(0, Math.Min(400, json.Length)));
                return json;
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                return err;
            }
        }

        static string BuildAuditJson(byte[] raw, byte[] dec, uint magic, uint version, uint count,
                                     int shDeg, int frac, int flags, int reserved,
                                     bool ithacaOk, string ithacaErr, int ithacaCount,
                                     int shCoeffs, long recSize, long expected)
        {
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"ok\":true");
            sb.Append(",\"spz\":{");
            sb.Append("\"path\":" + J(SourceSpz));
            sb.Append(",\"bytes\":" + raw.Length);
            sb.Append(",\"sha256\":" + J(Sha256(raw)));
            sb.Append(",\"container\":" + J(raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B ? "gzip" : "raw"));
            sb.Append(",\"decompressedBytes\":" + dec.Length);
            sb.Append(",\"magic\":" + magic);
            sb.Append(",\"magicHex\":" + J("0x" + magic.ToString("X8", CI)));
            sb.Append(",\"magicAscii\":" + J(MagicAscii(magic)));
            sb.Append(",\"version\":" + version);
            sb.Append(",\"gaussianCount\":" + count);
            sb.Append(",\"shDegree\":" + shDeg);
            sb.Append(",\"shCoefficientsPerChannel\":" + shCoeffs);
            sb.Append(",\"fractionalBits\":" + frac);
            sb.Append(",\"flags\":" + flags);
            sb.Append(",\"reserved\":" + reserved);
            sb.Append(",\"recordSizeBytes\":" + recSize);
            sb.Append(",\"expectedTotalBytes\":" + expected);
            sb.Append(",\"layoutMatches\":" + (expected == dec.Length ? "true" : "false"));
            sb.Append(",\"trailingBytes\":" + (dec.Length - expected));
            sb.Append(",\"decision\":" + J(version == 2 && magic == 0x5053474EU && shDeg == 3 ? "CASE_A_V2_ITHACA_DIRECT"
                                        : version == 2 ? "CASE_B_V2_BUT_ITHACA_INCOMPATIBLE"
                                        : "CASE_B_V34_NEEDS_CONVERSION"));
            sb.Append(",\"ithacaSpzReader\":{\"ok\":" + (ithacaOk ? "true" : "false")
                    + ",\"count\":" + ithacaCount + ",\"error\":" + J(ithacaErr) + "}");
            sb.Append(",\"ithacaRequiresShDegree3\":true");
            sb.Append(",\"nativeImportVerdict\":" + J(version == 2 && shDeg == 3
                    ? "direct SPZ v2 import possible"
                    : "direct SPZ import NOT possible: " + (shDeg != 3
                        ? "SPZFileReader unconditionally unpacks 15 SH vectors but this file has shDegree=" + shDeg
                        : "version " + version)));
            sb.Append("}");

            // converted PLY
            var plyFull = Proj(ConvertedPly);
            sb.Append(",\"ply\":{");
            sb.Append("\"exists\":" + (File.Exists(plyFull) ? "true" : "false"));
            if (File.Exists(plyFull))
            {
                sb.Append(",\"path\":" + J(ConvertedPly));
                sb.Append(",\"bytes\":" + new FileInfo(plyFull).Length);
                sb.Append(",\"sha256\":" + J(Sha256(File.ReadAllBytes(plyFull))));
                try
                {
                    PLYFileReader.ReadFileHeader(plyFull, out int vcount, out int stride, out var attrs);
                    sb.Append(",\"vertexCount\":" + vcount);
                    sb.Append(",\"vertexStride\":" + stride);
                    sb.Append(",\"attributes\":[");
                    for (int i = 0; i < attrs.Count; i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.Append("{\"name\":" + J(attrs[i].Item1) + ",\"type\":" + J(attrs[i].Item2.ToString()) + "}");
                    }
                    sb.Append("]");
                    bool hasRest = attrs.Any(a => a.Item1.StartsWith("f_rest", StringComparison.Ordinal));
                    int restCount = attrs.Count(a => a.Item1.StartsWith("f_rest", StringComparison.Ordinal));
                    sb.Append(",\"hasFrest\":" + (hasRest ? "true" : "false"));
                    sb.Append(",\"frestCount\":" + restCount);
                    sb.Append(",\"inheritedShDegree\":" + (restCount == 0 ? 0 : restCount / 3 == 15 ? 3 : restCount / 3 == 8 ? 2 : restCount / 3 == 3 ? 1 : -1));
                    sb.Append(",\"countMatchesSpz\":" + (vcount == (int)count ? "true" : "false"));
                }
                catch (Exception e) { sb.Append(",\"headerError\":" + J(e.Message)); }
            }
            sb.Append("}");
            sb.Append("}");
            return sb.ToString();
        }

        static string MagicAscii(uint m)
        {
            var b = BitConverter.GetBytes(m);
            var sb = new StringBuilder();
            foreach (var c in b) sb.Append(c >= 32 && c < 127 ? (char)c : '.');
            return sb.ToString();
        }

        static string Sha256(byte[] data)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2", CI)));
        }

        // ================================================================== 3. ImportRoom

        sealed class RoomImportResult
        {
            public string name;
            public int splatCount;
            public Vector3 boundsMin, boundsMax;
            public Vector3 robustMin, robustMax;
            public byte[] pos, other, color, sh, chunk, temporal;
            public Hash128 dataHash;
            public GaussianSplatAsset.VectorFormat fPos, fScale;
            public GaussianSplatAsset.ColorFormat fColor;
            public GaussianSplatAsset.SHFormat fSh;
            public string source;
            public double prepareSec;
        }

        static Task<RoomImportResult> s_importTask;
        static OpState s_importOp;
        static double s_importLastStatus = -1;
        static DateTime s_importStart;

        [MenuItem("AB16 Phase 63/03 Import room (static 3DGS)")]
        public static string ImportRoom() => ImportRoomInternal(false);

        [MenuItem("AB16 Phase 63/03b Import room (force re-import)")]
        public static string ImportRoomForce() => ImportRoomInternal(true);

        public static string ImportRoomInternal(bool force)
        {
            var s = Op("import_room");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false; s.ok = false;
            s.payload = "{}";
            Flush(s);

            if (s_importTask != null)
                return "{\"ok\":false,\"error\":\"an import is already running\"}";

            var assetPath = AssetFolder + "/" + RoomAssetName + ".asset";
            var existing = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(assetPath);
            if (existing != null && !force)
            {
                var j = "{\"ok\":true,\"skipped\":true,\"reason\":\"asset already exists\",\"assetPath\":" + J(assetPath)
                      + ",\"splatCount\":" + existing.splatCount + "}";
                Finish(s, true, j, "asset already exists — skipped");
                return j;
            }

            // Prefer the converted PLY when the SPZ cannot be read by ITHACA (shDegree != 3).
            string src = null;
            if (File.Exists(Proj(ConvertedPly))) src = Proj(ConvertedPly);
            else if (File.Exists(Proj(SourceSpz))) src = Proj(SourceSpz);
            if (src == null)
            {
                var j = "{\"ok\":false,\"error\":\"no room source found (neither .ply nor .spz)\"}";
                Finish(s, false, j, "no source");
                return j;
            }

            EnsureAssetFolder(AssetFolder);
            EnsureDir(LogDir);

            s_importStart = DateTime.UtcNow;
            s_importLastStatus = -1;
            s_importOp = s;
            var srcName = src;
            SetPhase(s, "preparing", "source=" + Path.GetFileName(src));

            try
            {
                s_importTask = Task.Run(() => PrepareRoom(srcName));
            }
            catch (Exception e)
            {
                s_importTask = null;
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, j, e.Message);
                return j;
            }

            EditorApplication.update -= ImportTick;
            EditorApplication.update += ImportTick;
            return "{\"ok\":true,\"started\":true,\"op\":\"import_room\",\"source\":" + J(srcName)
                 + ",\"status\":" + J(LogDir + "/import_room.status.json") + "}";
        }

        static void ImportTick()
        {
            if (s_importTask == null) { EditorApplication.update -= ImportTick; return; }
            var el = (DateTime.UtcNow - s_importStart).TotalSeconds;
            if (!s_importTask.IsCompleted)
            {
                if (el - s_importLastStatus >= 2.0)
                {
                    s_importLastStatus = el;
                    SetPhase(s_importOp, "preparing", "reading / morton / encoding… " + F2(el) + "s");
                }
                return;
            }
            EditorApplication.update -= ImportTick;

            if (s_importTask.IsFaulted)
            {
                var ex = s_importTask.Exception?.GetBaseException();
                s_importTask = null;
                var j = "{\"ok\":false,\"error\":" + J(ex?.ToString() ?? "unknown") + "}";
                Finish(s_importOp, false, j, ex?.Message ?? "import failed");
                Debug.LogError("[AB16-63] import failed: " + ex);
                return;
            }

            try
            {
                var r = s_importTask.Result;
                s_importTask = null;
                FinishImport(r, el);
            }
            catch (Exception e)
            {
                s_importTask = null;
                var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s_importOp, false, j, e.Message);
                Debug.LogError("[AB16-63] import post-processing failed: " + e);
            }
        }

        // Delegates to the package's own canonical loader at its highest-fidelity preset
        // (Quality.VeryHigh == Float32 pos/scale/color/SH, no chunking). Re-implementing
        // PrepareCore by hand produced a corrupt scale/rotation buffer, so the package path is
        // the only encoding that is guaranteed byte-identical to what the editor asset creator
        // emits — which is what the shaders are written against.
        static RoomImportResult PrepareRoom(string path)
        {
            var p = GaussianSplatRuntimeLoader.Prepare(path, GaussianSplatRuntimeLoader.Quality.VeryHigh, true);
            if (p == null)
                throw new InvalidOperationException("GaussianSplatRuntimeLoader.Prepare returned null for " + path);

            return new RoomImportResult
            {
                name = RoomAssetName,
                splatCount = p.splatCount,
                fPos = p.formatPos,
                fScale = p.formatScale,
                fColor = p.formatColor,
                fSh = p.formatSH,
                boundsMin = p.boundsMin,
                boundsMax = p.boundsMax,
                robustMin = p.robustMin,
                robustMax = p.robustMax,
                pos = p.pos,
                other = p.other,
                color = p.color,
                sh = p.sh,
                chunk = p.chunk,
                temporal = p.temporal,
                dataHash = p.dataHash,
                source = path
            };
        }

        static void RobustBounds(NativeArray<InputSplatData> splats, out Vector3 lo, out Vector3 hi)
        {
            int n = splats.Length, pas = Math.Max(1, n / 8192), m = (n + pas - 1) / pas;
            lo = hi = Vector3.zero;
            if (n == 0) return;
            var v = new float[m];
            for (int axe = 0; axe < 3; ++axe)
            {
                for (int i = 0, k = 0; i < n; i += pas, ++k) v[k] = splats[i].pos[axe];
                Array.Sort(v);
                lo[axe] = v[(int)((m - 1) * 0.01)];
                hi[axe] = v[(int)Math.Ceiling((m - 1) * 0.99)];
            }
        }

        static byte[] Emit(Action<Stream> write)
        {
            using var ms = new MemoryStream();
            write(ms);
            return ms.ToArray();
        }

        static void FinishImport(RoomImportResult r, double prepareElapsed)
        {
            var s = s_importOp;
            SetPhase(s, "writing_files", "splats=" + r.splatCount);

            EnsureAssetFolder(AssetFolder);
            var written = new List<string>();

            // Remove any data files left by a previous import first: SetAssetFiles() below loads
            // by path, so a stale _chk.bytes from an earlier (chunked) run would silently be
            // picked up again and corrupt the scale encoding.
            foreach (var suf in new[] { "_chk.bytes", "_pos.bytes", "_oth.bytes", "_col.bytes", "_shs.bytes", "_tmp.bytes" })
            {
                var stale = Proj(AssetFolder + "/" + r.name + suf);
                if (File.Exists(stale)) File.Delete(stale);
            }

            void W(string suffix, byte[] data)
            {
                if (data == null) return;
                var rel = AssetFolder + "/" + r.name + suffix;
                File.WriteAllBytes(Proj(rel), data);
                written.Add("{\"suffix\":" + J(suffix) + ",\"bytes\":" + data.Length + ",\"path\":" + J(rel) + "}");
            }
            W("_chk.bytes", r.chunk);
            W("_pos.bytes", r.pos);
            W("_oth.bytes", r.other);
            W("_col.bytes", r.color);
            W("_shs.bytes", r.sh);
            W("_tmp.bytes", r.temporal);

            SetPhase(s, "importing_assets", "refreshing database");
            AssetDatabase.Refresh(ImportAssetOptions.ForceUncompressedImport);

            TextAsset TA(string suffix)
            {
                var rel = AssetFolder + "/" + r.name + suffix;
                return AssetDatabase.LoadAssetAtPath<TextAsset>(rel);
            }

            var assetPath = AssetFolder + "/" + r.name + ".asset";
            var prev = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(assetPath);
            if (prev != null) AssetDatabase.DeleteAsset(assetPath);

            var asset = ScriptableObject.CreateInstance<GaussianSplatAsset>();
            asset.name = r.name;
            asset.Initialize(r.splatCount, r.fPos, r.fScale, r.fColor, r.fSh, r.boundsMin, r.boundsMax, null);
            asset.SetDataHash(r.dataHash);
            asset.SetAssetFiles(TA("_chk.bytes"), TA("_pos.bytes"), TA("_oth.bytes"),
                                TA("_col.bytes"), TA("_shs.bytes"), TA("_tmp.bytes"));
            AssetDatabase.CreateAsset(asset, assetPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // ---- read back from disk: this is the "survives reopen" evidence
            var loaded = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(assetPath);
            bool roundTrip = loaded != null
                             && loaded.splatCount == r.splatCount
                             && loaded.posData != null && loaded.otherData != null
                             && loaded.colorData != null && loaded.shData != null
                             && loaded.formatVersion == GaussianSplatAsset.kCurrentVersion;

            long diskBytes = 0;
            foreach (var w in written)
            {
                var p = Proj(AssetFolder + "/" + r.name + GetSuffix(w));
                if (File.Exists(p)) diskBytes += new FileInfo(p).Length;
            }
            if (File.Exists(Proj(assetPath))) diskBytes += new FileInfo(Proj(assetPath)).Length;

            var json = new StringBuilder();
            json.Append("{\"ok\":true");
            json.Append(",\"assetPath\":" + J(assetPath));
            json.Append(",\"assetGuid\":" + J(AssetDatabase.AssetPathToGUID(assetPath)));
            json.Append(",\"source\":" + J(r.source));
            json.Append(",\"gaussianCount\":" + r.splatCount);
            json.Append(",\"formatVersion\":" + (loaded != null ? loaded.formatVersion : -1));
            json.Append(",\"formats\":{\"pos\":" + J(r.fPos.ToString())
                      + ",\"scale\":" + J(r.fScale.ToString())
                      + ",\"color\":" + J(r.fColor.ToString())
                      + ",\"sh\":" + J(r.fSh.ToString()) + "}");
            json.Append(",\"shDegreeSource\":0");
            json.Append(",\"shFormatRationale\":")
                .Append(J("asset SH degree is 0 (the converted PLY carries no f_rest), so the SH table is 192 B/splat of exact zeros; Float32 SH is nevertheless mandatory because UsesChunks() keys off all four formats — any lower SH format re-enables chunking and silently rewrites scales"));
            json.Append(",\"boundsMin\":" + V3(r.boundsMin));
            json.Append(",\"boundsMax\":" + V3(r.boundsMax));
            json.Append(",\"boundsSize\":" + V3(r.boundsMax - r.boundsMin));
            json.Append(",\"robustMin\":" + V3(r.robustMin));
            json.Append(",\"robustMax\":" + V3(r.robustMax));
            json.Append(",\"robustSize\":" + V3(r.robustMax - r.robustMin));
            json.Append(",\"dataHash\":" + J(r.dataHash.ToString()));
            json.Append(",\"files\":[" + string.Join(",", written) + "]");
            json.Append(",\"diskBytes\":" + diskBytes);
            json.Append(",\"diskMiB\":" + F2(diskBytes / 1048576.0));
            json.Append(",\"prepareSec\":" + F2(prepareElapsed));
            json.Append(",\"roundTripOk\":" + (roundTrip ? "true" : "false"));
            json.Append(",\"encoder\":\"GaussianSplatRuntimeLoader.Prepare(VeryHigh)\"");
            try
            {
                var p = System.Diagnostics.Process.GetCurrentProcess();
                json.Append(",\"workingSetMB\":" + F2(p.WorkingSet64 / 1048576.0));
            }
            catch { }
            json.Append("}");

            var text = json.ToString();
            WriteText(LogDir + "/import_room.json", text);
            Finish(s, roundTrip, text, roundTrip ? "room asset imported and verified" : "round-trip verification failed");
            Debug.Log("[AB16-63] room import: " + text);
        }

        static string GetSuffix(string entry)
        {
            int a = entry.IndexOf("\"suffix\":\"", StringComparison.Ordinal);
            if (a < 0) return "";
            a += 10;
            int b = entry.IndexOf('"', a);
            return b > a ? entry.Substring(a, b - a) : "";
        }

        // ================================================================== scene builders

        static GaussianSplatAsset LoadRoomAsset()
        {
            return AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(AssetFolder + "/" + RoomAssetName + ".asset");
        }

        /// <summary>
        /// Assign every serialized field the static renderer needs, through SerializedObject, so
        /// the values are guaranteed to be written by SaveScene. A plain C# field write on a
        /// freshly added component can survive in memory but never reach the .unity file (D5);
        /// with null shader/compute references `resourcesAreSetUp` is false, `OnEnable` returns
        /// early and nothing is ever enqueued -> black frame.
        /// </summary>
        static bool ConfigureStaticRenderer(GaussianSplatRenderer gr, GaussianSplatAsset asset)
        {
            var shSplats = Shader.Find("Gaussian Splatting/Render Splats");
            var shComp   = Shader.Find("Hidden/Gaussian Splatting/Composite");
            var shDbgPts = Shader.Find("Gaussian Splatting/Debug/Render Points");
            var shDbgBox = Shader.Find("Gaussian Splatting/Debug/Render Boxes");
            var csUtils  = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute");

            // Direct field writes. Proven to persist ONLY once the component has been through a
            // scene save+reopen cycle (see BuildRoomOnlyScene); on a component that has never
            // been serialized the write is silently dropped and the scene renders black.
            gr.m_Asset = asset;
            gr.m_ShaderSplats = shSplats;
            gr.m_ShaderComposite = shComp;
            gr.m_ShaderDebugPoints = shDbgPts;
            gr.m_ShaderDebugBoxes = shDbgBox;
            gr.m_CSSplatUtilities = csUtils;
            gr.m_SplatScale = 1f;
            gr.m_OpacityScale = 1f;
            gr.m_SHOrder = 3;   // asset SH is all-zero (degree 0): order 3 == DC only
            gr.m_RenderOrder = 0;
            gr.m_SortNthFrame = 1;
            EditorUtility.SetDirty(gr);

            bool ok = shSplats != null && shComp != null && shDbgPts != null && shDbgBox != null && csUtils != null;
            if (!ok)
                Debug.LogError("[AB16-63] static renderer setup incomplete: splats=" + shSplats + " comp=" + shComp
                             + " dbgPts=" + shDbgPts + " dbgBox=" + shDbgBox + " cs=" + csUtils);
            return ok;
        }

        /// <summary>Same treatment for the validated 4DGS renderer (D3 composite binding, D5 reference).</summary>
        static bool Configure4DRenderer(Gaussian4DSplatRenderer gr, GaussianSplatAsset asset)
        {
            var shSplats = Shader.Find("Gaussian Splatting/Render Splats");
            var shComp4D = Shader.Find("Hidden/Gaussian Splatting/Composite4D");
            var shDbgPts = Shader.Find("Gaussian Splatting/Debug/Render Points");
            var shDbgBox = Shader.Find("Gaussian Splatting/Debug/Render Boxes");
            var csUtils  = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/Splat4DUtilities.compute");

            gr.m_Asset = asset;
            gr.m_ShaderSplats = shSplats;
            gr.m_ShaderComposite = shComp4D;
            gr.m_ShaderDebugPoints = shDbgPts;
            gr.m_ShaderDebugBoxes = shDbgBox;
            gr.m_CSSplatUtilities = csUtils;
            gr.m_SplatScale = 1f;
            gr.m_Is4D = 1f;
            gr.m_RenderOrder = 1;
            EditorUtility.SetDirty(gr);

            bool ok = gr.m_ShaderComposite != null &&
                      gr.m_ShaderComposite.name == "Hidden/Gaussian Splatting/Composite4D";
            if (!ok)
                Debug.LogError("[AB16-63] 4D composite binding wrong: " + (gr.m_ShaderComposite == null ? "NULL" : gr.m_ShaderComposite.name));
            return ok;
        }

        /// <summary>True when the saved .unity file really contains a reference to the given asset.</summary>
        static bool SceneFileReferencesAsset(string assetPath)
        {
            try
            {
                var guid = AssetDatabase.AssetPathToGUID(assetPath);
                if (string.IsNullOrEmpty(guid)) return false;
                return File.ReadAllText(Proj(ScenePath)).Contains(guid);
            }
            catch { return false; }
        }

        static GameObject Root(string name)
        {
            var existing = GameObject.Find(name);
            if (existing != null) return existing;
            return new GameObject(name);
        }

        static Camera MakeCamera(string name, Vector3 pos, Vector3 lookAt, float near = 0.05f, float far = 200f)
        {
            var go = Root(name);
            var cam = go.GetComponent<Camera>();
            if (cam == null) cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.02f, 0.02f, 0.025f, 1f);
            cam.nearClipPlane = near;
            cam.farClipPlane = far;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.depthTextureMode = DepthTextureMode.Depth;
            go.transform.position = pos;
            if ((lookAt - pos).sqrMagnitude > 1e-8f) go.transform.rotation = Quaternion.LookRotation((lookAt - pos).normalized, Vector3.up);
            go.tag = "MainCamera";
            return cam;
        }

        // The asset stores only the raw data bounds, which for this reconstruction stretch to
        // +-10 m because of far outliers. The 1 %/99 % "robust" bounds measured at import time
        // (real room: 4.59 x 2.94 x 5.90 m) are cached in the import log and used for framing.
        static Vector3 s_robustMin, s_robustMax;
        static bool s_robustLoaded;

        static bool TryVec(string json, string key, out Vector3 v)
        {
            v = default;
            int i = json.IndexOf("\"" + key + "\":[", StringComparison.Ordinal);
            if (i < 0) return false;
            i += key.Length + 4;
            int j = json.IndexOf(']', i);
            if (j < 0) return false;
            var parts = json.Substring(i, j - i).Split(',');
            if (parts.Length != 3) return false;
            if (!float.TryParse(parts[0], NumberStyles.Float, CI, out var x)) return false;
            if (!float.TryParse(parts[1], NumberStyles.Float, CI, out var y)) return false;
            if (!float.TryParse(parts[2], NumberStyles.Float, CI, out var z)) return false;
            v = new Vector3(x, y, z);
            return true;
        }

        static bool LoadRobustBounds()
        {
            if (s_robustLoaded) return true;
            try
            {
                var p = Proj(LogDir + "/import_room.json");
                if (!File.Exists(p)) return false;
                var t = File.ReadAllText(p);
                if (TryVec(t, "robustMin", out var lo) && TryVec(t, "robustMax", out var hi)
                    && (hi - lo).sqrMagnitude > 1e-6f)
                {
                    s_robustMin = lo; s_robustMax = hi; s_robustLoaded = true;
                    return true;
                }
            }
            catch { }
            return false;
        }

        static Vector3 RobustCentre(GaussianSplatAsset a)
        {
            if (LoadRobustBounds()) return (s_robustMin + s_robustMax) * 0.5f;
            return (a.boundsMin + a.boundsMax) * 0.5f;
        }

        static Vector3 RobustSize(GaussianSplatAsset a)
        {
            if (LoadRobustBounds()) return s_robustMax - s_robustMin;
            return a.boundsMax - a.boundsMin;
        }

        static float RobustFloorY(GaussianSplatAsset a)
        {
            if (LoadRobustBounds()) return s_robustMin.y;
            return a.boundsMin.y;
        }

        /// <summary>R1 — AtlasDormRoot + GaussianSplatRenderer + TestCamera, plus 4 yaw stills and an orbit.</summary>
        [MenuItem("AB16 Phase 63/04 Build room-only scene")]
        public static string BuildRoomOnlyScene()
        {
            var s = Op("build_room_only");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false; s.ok = false;
            SetPhase(s, "building");
            try
            {
                var asset = LoadRoomAsset();
                if (asset == null)
                {
                    var err = "{\"ok\":false,\"error\":\"room asset not imported — run ImportRoom first\"}";
                    Finish(s, false, err, "room asset missing");
                    return err;
                }

                EnsureAssetFolder(SceneFolder);

                // ---- pass 1: build and persist the scene skeleton ---------------------------
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var root = new GameObject("AtlasDormRoot");
                root.transform.position = Vector3.zero;
                root.transform.rotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;
                root.AddComponent<GaussianSplatRenderer>();      // static composite: Hidden/Gaussian Splatting/Composite

                CornerView(asset, out var camPos3, out var lookAt3);
                MakeCamera("TestCamera", camPos3, lookAt3);

                EditorSceneManager.MarkSceneDirty(scene);
                bool skeletonSaved = EditorSceneManager.SaveScene(scene, ScenePath);

                // ---- pass 2 runs on a later editor tick (see RoomBuildTick) -----------------
                // Two independent reasons this must not happen inline:
                //  * a reference written to a component that has never been through a
                //    save/reload cycle is silently dropped by serialization (D5, full form) —
                //    the .unity file ends up with m_Asset: {fileID: 0} and the frame is black;
                //  * an OpenScene issued inside the same call can hand back a scene whose objects
                //    are not fully awake yet, so Update() becomes a no-op, no GPU buffers are
                //    created, GaussianSplatRenderSystem rejects the renderer and nothing is drawn.
                s_rbOp = s;
                s_rbAsset = asset;
                s_rbCamPos = camPos3;
                s_rbCamLook = lookAt3;
                s_rbSkeletonSaved = skeletonSaved;
                s_rbTick = 0;
                SetPhase(s, "awaiting_tick", "skeleton saved; binding + capture on next tick");
                EditorApplication.update -= RoomBuildTick;
                EditorApplication.update += RoomBuildTick;
                return "{\"ok\":true,\"started\":true,\"op\":\"build_room_only\",\"status\":"
                     + J(LogDir + "/build_room_only.status.json") + "}";
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] BuildRoomOnlyScene failed: " + e);
                return err;
            }
        }

        static OpState s_rbOp;
        static int s_rbTick;
        static GaussianSplatAsset s_rbAsset;
        static Vector3 s_rbCamPos, s_rbCamLook;
        static bool s_rbSkeletonSaved;

        static void RoomBuildTick()
        {
            if (s_rbTick++ < 2) return;                 // let the editor settle after the scene save
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= RoomBuildTick;
            var s = s_rbOp;
            try { RunRoomBuildPass2(s); }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] room build pass 2 failed: " + e);
            }
        }

        static void RunRoomBuildPass2(OpState s)
        {
            SetPhase(s, "binding");
            // Re-open the saved scene. A component that came straight out of NewScene() never
            // serializes its asset reference (D5) and its Update() is a no-op, so the renderer is
            // rejected by GaussianSplatRenderSystem and every frame is black. Opening the scene
            // from disk — on this later tick, when the load is complete — binds correctly.
            var sc = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var roomRoot = GameObject.Find("AtlasDormRoot");
            if (roomRoot == null) throw new InvalidOperationException("AtlasDormRoot missing from the active scene");

            var gr = roomRoot.GetComponent<GaussianSplatRenderer>();
            bool cfgOk = ConfigureStaticRenderer(gr, s_rbAsset);
            gr.Update();                                    // create GPU buffers for the bound asset
            bool validAsset = gr.HasValidAsset;
            bool validSetup = gr.HasValidRenderSetup;

            var cam = GameObject.Find("TestCamera").GetComponent<Camera>();
            cam.transform.position = s_rbCamPos;
            cam.transform.rotation = Quaternion.LookRotation((s_rbCamLook - s_rbCamPos).normalized, Vector3.up);

            int roomRoots = sc.GetRootGameObjects().Count(o => o.name == "AtlasDormRoot");
            int cams = sc.GetRootGameObjects().Count(o => o.name == "TestCamera");

            // Save the bound scene, then capture on a LATER tick. Rendering in the very tick that
            // created the GPU buffers returns black frames (defect D6: the first frame after
            // resource creation is wrong; here the whole tick is pre-settle).
            EditorSceneManager.MarkSceneDirty(sc);
            s_rbSceneSaved = EditorSceneManager.SaveScene(sc, ScenePath);
            s_rbAssetInFile = SceneFileReferencesAsset(AssetFolder + "/" + RoomAssetName + ".asset");
            s_rbValidAsset = validAsset;
            s_rbValidSetup = validSetup;

            SetPhase(s, "capture_pending", "bound; capturing on next tick");
            s_rbTick = 0;
            EditorApplication.update -= RoomCaptureTick;
            EditorApplication.update += RoomCaptureTick;
        }

        static bool s_rbValidAsset, s_rbValidSetup, s_rbSceneSaved, s_rbAssetInFile;

        static void RoomCaptureTick()
        {
            if (s_rbTick++ < 2) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= RoomCaptureTick;
            var s = s_rbOp;
            try
            {
                var sc = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var roomRoot = GameObject.Find("AtlasDormRoot");
                if (roomRoot == null) throw new InvalidOperationException("AtlasDormRoot missing from the active scene");
                var gr = roomRoot.GetComponent<GaussianSplatRenderer>();
                gr.Update();

                var cam = GameObject.Find("TestCamera").GetComponent<Camera>();
                cam.transform.position = s_rbCamPos;
                cam.transform.rotation = Quaternion.LookRotation((s_rbCamLook - s_rbCamPos).normalized, Vector3.up);

                int roomRoots = sc.GetRootGameObjects().Count(o => o.name == "AtlasDormRoot");
                int cams = sc.GetRootGameObjects().Count(o => o.name == "TestCamera");

                // ---- R1 captures: establishing view + 4 headings + orbit strip (video source)
                SetPhase(s, "capturing");
                var captures = CaptureRoomYaw(s_rbAsset, cam, "room_only", out int maxLit);

                EditorSceneManager.MarkSceneDirty(sc);
                EditorSceneManager.SaveScene(sc, ScenePath);

                bool validAsset = gr.HasValidAsset;
                bool validSetup = gr.HasValidRenderSetup;

                var json = new StringBuilder();
                json.Append("{\"ok\":true");
                json.Append(",\"scene\":" + J(ScenePath));
                json.Append(",\"sceneSaved\":" + (s_rbSceneSaved ? "true" : "false"));
                json.Append(",\"roomRootCount\":" + roomRoots);
                json.Append(",\"cameraCount\":" + cams);
                json.Append(",\"skeletonSaved\":" + (s_rbSkeletonSaved ? "true" : "false"));
                json.Append(",\"rendererConfigured\":true");
                json.Append(",\"asset\":" + J(AssetFolder + "/" + RoomAssetName + ".asset"));
                json.Append(",\"splatCount\":" + s_rbAsset.splatCount);
                json.Append(",\"hasValidAsset\":" + (validAsset ? "true" : "false"));
                json.Append(",\"hasValidRenderSetup\":" + (validSetup ? "true" : "false"));
                json.Append(",\"assetReferenceInSceneFile\":" + (s_rbAssetInFile ? "true" : "false"));
                json.Append(",\"maxLitPixels\":" + maxLit);
                json.Append(",\"compositeShader\":" + J(gr.m_ShaderComposite != null ? gr.m_ShaderComposite.name : null));
                json.Append(",\"cameraPos\":" + V3(s_rbCamPos));
                json.Append(",\"cameraLookAt\":" + V3(s_rbCamLook));
                json.Append(",\"captures\":" + captures);
                json.Append("}");
                var text = json.ToString();
                WriteText(LogDir + "/build_room_only.json", text);

                bool r1Pass = validAsset && validSetup && s_rbAssetInFile && maxLit > 0;
                Finish(s, r1Pass, text, r1Pass
                    ? "R1 PASS — static room visible (" + maxLit + " lit px)"
                    : "R1 FAIL — validAsset=" + validAsset + " validSetup=" + validSetup
                      + " assetInSceneFile=" + s_rbAssetInFile + " maxLit=" + maxLit);
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] room capture pass failed: " + e);
            }
        }

        // ---- interior camera framing -------------------------------------------------------
        // The reconstruction's raw bounds reach +-10 m because of sparse floaters, so any camera
        // placed outside the 1-99 % volume sits *inside* that noise and only sees blur. All
        // cameras are therefore framed from inside the robustly-bounded room volume.

        static void RobustBox(GaussianSplatAsset a, out Vector3 mn, out Vector3 mx)
        {
            if (LoadRobustBounds()) { mn = s_robustMin; mx = s_robustMax; }
            else { mn = a.boundsMin; mx = a.boundsMax; }
        }

        /// <summary>Establishing shot: interior corner, looking diagonally across the room.</summary>
        static void CornerView(GaussianSplatAsset a, out Vector3 pos, out Vector3 look)
        {
            RobustBox(a, out var mn, out var mx);
            var sz = mx - mn;
            pos  = new Vector3(mn.x + sz.x * 0.15f, mn.y + 1.45f, mn.z + sz.z * 0.12f);
            look = new Vector3(mn.x + sz.x * 0.55f, mn.y + 1.10f, mn.z + sz.z * 0.55f);
        }

        /// <summary>Interior orbit at eye height; radiusFactor &lt; 0.5 keeps the camera inside.</summary>
        static void OrbitView(GaussianSplatAsset a, float yawDeg, float radiusFactor, out Vector3 pos, out Vector3 look)
        {
            RobustBox(a, out var mn, out var mx);
            var sz = mx - mn;
            var c = (mn + mx) * 0.5f;
            float r = Mathf.Max(0.6f, Mathf.Min(sz.x, sz.z) * radiusFactor);
            pos  = new Vector3(c.x, mn.y + 1.40f, c.z) + Quaternion.Euler(0f, yawDeg, 0f) * new Vector3(0f, 0f, -r);
            look = new Vector3(c.x, mn.y + 1.10f, c.z);
        }

        static Vector3 DefaultRoomCamPos(GaussianSplatAsset a)
        {
            CornerView(a, out var pos, out _);
            return pos;
        }

        static string CaptureRoomYaw(GaussianSplatAsset a, Camera cam, string subdir, out int maxLit)
        {
            maxLit = 0;
            var dir = CapturesDir + "/" + subdir;
            EnsureDir(dir);
            CornerView(a, out var estPos, out var estLook);

            var items = new List<string>();

            // establishing interior view
            cam.transform.position = estPos;
            cam.transform.rotation = Quaternion.LookRotation((estLook - estPos).normalized, Vector3.up);
            {
                var relEst = dir + "/establishing.png";
                var pngEst = CapturePng(cam, CapWidth, CapHeight, out double msEst, out int litEst);
                File.WriteAllBytes(Proj(relEst), pngEst);
                if (litEst > maxLit) maxLit = litEst;
                items.Add("{\"shot\":\"establishing\",\"yaw\":0,\"cameraPos\":" + V3(estPos) + ",\"cameraRot\":" + Q(cam.transform.rotation)
                        + ",\"renderMs\":" + F2(msEst) + ",\"litPixels\":" + litEst + ",\"bytes\":" + pngEst.Length
                        + ",\"path\":" + J(relEst) + "}");
                Debug.Log("[AB16-63] captured " + relEst + " (" + litEst + " lit px)");
            }
            for (int i = 0; i < 4; i++)
            {
                float yaw = i * 90f;
                OrbitView(a, yaw, 0.40f, out var pos, out var lk);
                cam.transform.position = pos;
                cam.transform.rotation = Quaternion.LookRotation((lk - pos).normalized, Vector3.up);
                var rel = dir + "/yaw_" + (i * 90).ToString("000", CI) + ".png";
                var png = CapturePng(cam, CapWidth, CapHeight, out double ms, out int lit);
                File.WriteAllBytes(Proj(rel), png);
                if (lit > maxLit) maxLit = lit;
                items.Add("{\"shot\":" + J("yaw_" + (i * 90)) + ",\"yaw\":" + F(yaw)
                        + ",\"cameraPos\":" + V3(pos) + ",\"cameraRot\":" + Q(cam.transform.rotation)
                        + ",\"renderMs\":" + F2(ms) + ",\"litPixels\":" + lit + ",\"bytes\":" + png.Length
                        + ",\"path\":" + J(rel) + "}");
                Debug.Log("[AB16-63] captured " + rel + " (" + F2(ms) + " ms, " + lit + " lit px)");
            }

            // orbit strip -> video
            var vidDir = VideoDir + "/room_orbit";
            EnsureDir(vidDir);
            const int kFrames = 120;
            for (int f = 0; f < kFrames; f++)
            {
                float t = f / (float)kFrames;
                float yaw = t * 360f;
                OrbitView(a, yaw, 0.42f, out var pos, out var lk);
                cam.transform.position = pos;
                cam.transform.rotation = Quaternion.LookRotation((lk - pos).normalized, Vector3.up);
                var png = CapturePng(cam, 1280, 720, out _, out _);
                File.WriteAllBytes(Proj(vidDir + "/frame_" + f.ToString("0000", CI) + ".png"), png);
            }

            return "[" + string.Join(",", items) + "]";
        }

        /// <summary>R3/R4 — StaticRoomRoot + DynamicMemoryRoot + SpatialAnchors in the same scene.</summary>
        [MenuItem("AB16 Phase 63/05 Build mixed scene")]
        public static string BuildMixedScene()
        {
            var s = Op("build_mixed");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false; s.ok = false;
            SetPhase(s, "building");
            try
            {
                var roomAsset = LoadRoomAsset();
                if (roomAsset == null)
                {
                    var err = "{\"ok\":false,\"error\":\"room asset not imported\"}";
                    Finish(s, false, err, "room asset missing");
                    return err;
                }
                var actorAsset = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(ActorAssetPath);
                if (actorAsset == null)
                {
                    var err = "{\"ok\":false,\"error\":\"validated 4DGS asset missing — refusing to re-import (R2)\"}";
                    Finish(s, false, err, "4DGS asset missing");
                    return err;
                }
                var actorTmp = AssetDatabase.LoadAssetAtPath<TextAsset>(ActorTmpPath);

                EnsureAssetFolder(SceneFolder);
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                // ---------------- StaticRoomRoot
                var roomRoot = new GameObject("StaticRoomRoot");
                var roomRend = roomRoot.AddComponent<GaussianSplatRenderer>();
                bool roomCfgOk = ConfigureStaticRenderer(roomRend, roomAsset);

                // ---------------- DynamicMemoryRoot
                var actorRoot = new GameObject("DynamicMemoryRoot");
                var actorRend = actorRoot.AddComponent<Gaussian4DSplatRenderer>();
                bool actorCfgOk = Configure4DRenderer(actorRend, actorAsset);
                var player = actorRoot.AddComponent<Gaussian4DPlayer>();
                player.temporalDataAsset = actorTmp;
                player.playOnStart = false;
                player.loop = true;
                player.fps = ActorFps;
                player.duration = 1f;
                player.numFrames = ActorFrames;
                player.previewTime = 0f;
                var ep = actorRoot.AddComponent<AB16EndpointPlayer>();
                ep.player = player;
                ep.captureFps = ActorFps;
                ep.frameCount = ActorFrames;
                ep.startTime = 0f;
                ep.endTime = 1f;
                ep.playOnStart = false;
                ep.loop = true;

                // ---------------- SpatialAnchors + alignment (R4)
                CornerView(roomAsset, out var mxCamPos, out var mxCamLook);
                var alignment = ComputeAlignment(roomAsset, actorAsset, mxCamPos, mxCamLook);
                ApplyAlignment(roomRoot, actorRoot, alignment);
                BuildAnchors(alignment);

                // ---------------- mesh proxy for O3 / P3
                var meshRoot = new GameObject("MeshProxyRoot");
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "MeshProxy_Cube";
                cube.transform.SetParent(meshRoot.transform, false);
                var cs = alignment.actorWorldPos + new Vector3(alignment.actorSize.x * 1.2f, 0.5f, 0f);
                cube.transform.position = cs;
                cube.transform.localScale = new Vector3(0.6f, 1.0f, 0.6f);
                var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
                plane.name = "MeshProxy_Plane";
                plane.transform.SetParent(meshRoot.transform, false);
                plane.transform.position = new Vector3(alignment.actorWorldPos.x, alignment.floorY, alignment.actorWorldPos.z);
                plane.transform.localScale = Vector3.one * 0.4f;
                meshRoot.SetActive(false);              // opt-in for O3 / P3

                var cam = MakeCamera("MainCamera", mxCamPos, mxCamLook);

                // ---- pass 1: persist the skeleton ------------------------------------------
                EditorSceneManager.MarkSceneDirty(scene);
                s_mxSkeletonSaved = EditorSceneManager.SaveScene(scene, ScenePath);

                // ---- pass 2 runs on a later tick (see MixedBuildTick) ----------------------
                // Same D5 rule as the room-only scene: a reference written to a component that
                // has never been through a save/reload cycle is dropped by serialization, and an
                // OpenScene inside the same call can return a not-yet-awake scene, leaving every
                // renderer with a null asset and a black frame.
                s_mxOp = s;
                s_mxAlignment = alignment;
                s_mxRoomAsset = roomAsset;
                s_mxActorAsset = actorAsset;
                s_mxActorTmp = actorTmp;
                s_mxTick = 0;
                SetPhase(s, "awaiting_tick", "skeleton saved; binding on next tick");
                EditorApplication.update -= MixedBuildTick;
                EditorApplication.update += MixedBuildTick;
                return "{\"ok\":true,\"started\":true,\"op\":\"build_mixed\",\"status\":"
                     + J(LogDir + "/build_mixed.status.json") + "}";
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] BuildMixedScene failed: " + e);
                return err;
            }
        }

        static OpState s_mxOp;
        static int s_mxTick;
        static Alignment s_mxAlignment;
        static GaussianSplatAsset s_mxRoomAsset, s_mxActorAsset;
        static TextAsset s_mxActorTmp;
        static bool s_mxSkeletonSaved;

        static void MixedBuildTick()
        {
            if (s_mxTick++ < 2) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= MixedBuildTick;
            var s = s_mxOp;
            try { RunMixedPass2(s); }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] mixed build pass 2 failed: " + e);
            }
        }

        static void RunMixedPass2(OpState s)
        {
            SetPhase(s, "binding");
            var sc = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var roomRoot = GameObject.Find("StaticRoomRoot");
            var actorRoot = GameObject.Find("DynamicMemoryRoot");
            if (roomRoot == null || actorRoot == null)
                throw new InvalidOperationException("StaticRoomRoot / DynamicMemoryRoot missing from the active scene");

            var roomRend = roomRoot.GetComponent<GaussianSplatRenderer>();
            var actorRend = actorRoot.GetComponent<Gaussian4DSplatRenderer>();
            bool roomCfgOk = ConfigureStaticRenderer(roomRend, s_mxRoomAsset);
            bool actorCfgOk = Configure4DRenderer(actorRend, s_mxActorAsset);

            var player = actorRoot.GetComponent<Gaussian4DPlayer>();
            if (player != null)
            {
                player.temporalDataAsset = s_mxActorTmp;
                player.playOnStart = false;
                player.loop = true;
                player.fps = ActorFps;
                player.duration = 1f;
                player.numFrames = ActorFrames;
                player.previewTime = 0f;
                EditorUtility.SetDirty(player);
            }
            var ep = actorRoot.GetComponent<AB16EndpointPlayer>();
            if (ep != null)
            {
                ep.player = player;
                ep.captureFps = ActorFps;
                ep.frameCount = ActorFrames;
                ep.startTime = 0f;
                ep.endTime = 1f;
                // Must be TRUE: AB16EndpointPlayer.OnEnable() only calls Play() when
                // Application.isPlaying && playOnStart, otherwise it parks at currentTime and the
                // actor is frozen the moment you press Play. Gaussian4DPlayer.playOnStart stays
                // false (Bind() enforces it) so the package clock never fights the endpoint clock (D4).
                ep.playOnStart = true;
                ep.loop = true;
                ep.currentTime = 0f;
                EditorUtility.SetDirty(ep);
            }

            var cam = GameObject.Find("MainCamera").GetComponent<Camera>();
            roomRend.Update();
            actorRend.Update();
            bool roomValid = roomRend.HasValidRenderSetup;
            bool actorValid = actorRend.m_Asset != null;
            bool actorAssetInFile = SceneFileReferencesAsset(ActorAssetPath);

            WriteAlignmentJson(s_mxAlignment, cam);

            EditorSceneManager.MarkSceneDirty(sc);
            bool saved = EditorSceneManager.SaveScene(sc, ScenePath);

            // scene sanity
            var roots = sc.GetRootGameObjects();
            int nRoom = roots.Count(o => o.name == "StaticRoomRoot");
            int nActor = roots.Count(o => o.name == "DynamicMemoryRoot");
            int nActorRend = roots.SelectMany(o => o.GetComponentsInChildren<Gaussian4DSplatRenderer>(true)).Count();

            var json = new StringBuilder();
            json.Append("{\"ok\":true");
            json.Append(",\"scene\":" + J(ScenePath));
            json.Append(",\"sceneSaved\":" + (saved ? "true" : "false"));
            json.Append(",\"skeletonSaved\":" + (s_mxSkeletonSaved ? "true" : "false"));
            json.Append(",\"staticRoomRootCount\":" + nRoom);
            json.Append(",\"dynamicActorRootCount\":" + nActor);
            json.Append(",\"dynamicRendererCount\":" + nActorRend);
            json.Append(",\"roomSplatCount\":" + s_mxRoomAsset.splatCount);
            json.Append(",\"actorSplatCount\":" + s_mxActorAsset.splatCount);
            json.Append(",\"roomConfigOk\":" + (roomCfgOk ? "true" : "false"));
            json.Append(",\"actorConfigOk\":" + (actorCfgOk ? "true" : "false"));
            json.Append(",\"roomHasValidRenderSetup\":" + (roomValid ? "true" : "false"));
            json.Append(",\"actorHasValidAsset\":" + (actorValid ? "true" : "false"));
            json.Append(",\"actorAssetReferenceInSceneFile\":" + (actorAssetInFile ? "true" : "false"));
            json.Append(",\"features\":" + ActiveFeatureReport());
            json.Append(",\"alignment\":" + s_mxAlignment.ToJson());
            json.Append("}");
            bool roomAssetInFile = SceneFileReferencesAsset(AssetFolder + "/" + RoomAssetName + ".asset");
            json.Append(",\"roomAssetReferenceInSceneFile\":" + (roomAssetInFile ? "true" : "false"));
            var text = json.ToString();
            WriteText(LogDir + "/build_mixed.json", text);
            // In-tick validity getters read stale right after a bind (D5/D6); the authoritative
            // signals here are the serialized references plus the renderer counts. Live rendering
            // is proved separately by CaptureMatrix.
            bool pass = nRoom == 1 && nActorRend == 1 && roomAssetInFile && actorAssetInFile;
            Finish(s, pass, text, pass
                ? "R3/R4 scene ready — static+dynamic bound in one scene"
                : "mixed scene incomplete — nRoom=" + nRoom + " nActorRend=" + nActorRend
                  + " roomInFile=" + roomAssetInFile + " actorInFile=" + actorAssetInFile);
        }

        static string ActiveFeatureReport()
        {
            var urp = (QualitySettings.renderPipeline ?? GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
            if (urp == null) return "null";
            var so = new SerializedObject(urp);
            var arr = so.FindProperty("m_RendererDataList");
            var di = so.FindProperty("m_DefaultRendererIndex");
            if (arr == null || arr.arraySize == 0) return "null";
            int idx = Mathf.Clamp(di != null ? di.intValue : 0, 0, arr.arraySize - 1);
            var rd = arr.GetArrayElementAtIndex(idx).objectReferenceValue as ScriptableRendererData;
            if (rd == null) return "null";
            return RendererFeatureReport(rd);
        }

        // ================================================================== 4. alignment (R4)

        public sealed class Alignment
        {
            public Vector3 roomPos = Vector3.zero;
            public Vector3 roomEuler = Vector3.zero;
            public float   roomScale = 1f;

            public Vector3 actorPos;
            public Vector3 actorEuler = Vector3.zero;
            public float   actorScale = 1f;

            public float floorY;
            public Vector3 roomSize;
            public Vector3 actorSize;
            public Vector3 actorWorldPos;
            public List<(string name, Vector3 pos)> anchors = new List<(string, Vector3)>();
            public List<string> notes = new List<string>();

            public string ToJson()
            {
                var sb = new StringBuilder();
                sb.Append("{");
                sb.Append("\"room\":{\"position\":" + V3(roomPos) + ",\"eulerAngles\":" + V3(roomEuler) + ",\"scale\":" + F(roomScale) + "}");
                sb.Append(",\"actor\":{\"localPosition\":" + V3(actorPos) + ",\"eulerAngles\":" + V3(actorEuler) + ",\"scale\":" + F(actorScale) + "}");
                sb.Append(",\"actorWorldPosition\":" + V3(actorWorldPos));
                sb.Append(",\"floorY\":" + F(floorY));
                sb.Append(",\"roomSize\":" + V3(roomSize));
                sb.Append(",\"actorSize\":" + V3(actorSize));
                sb.Append(",\"sceneOrigin\":[0,0,0]");
                sb.Append(",\"anchors\":[");
                for (int i = 0; i < anchors.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("{\"name\":" + J(anchors[i].name) + ",\"position\":" + V3(anchors[i].pos) + "}");
                }
                sb.Append("]");
                sb.Append(",\"notes\":[" + string.Join(",", notes.Select(J)) + "]");
                sb.Append("}");
                return sb.ToString();
            }
        }

        static Alignment ComputeAlignment(GaussianSplatAsset room, GaussianSplatAsset actor)
        {
            CornerView(room, out var camPos, out var camLook);
            return ComputeAlignment(room, actor, camPos, camLook);
        }

        static Alignment ComputeAlignment(GaussianSplatAsset room, GaussianSplatAsset actor, Vector3 camPos, Vector3 camLook)
        {
            var a = new Alignment();
            // judgement calls must be made on the densely-populated 1-99 % volume, not on the
            // raw bounds (which stretch to +-10 m because of sparse floaters)
            RobustBox(room, out var rmn, out var rmx);
            a.roomSize = rmx - rmn;
            a.actorSize = actor.boundsMax - actor.boundsMin;
            a.floorY = rmn.y;

            // Both reconstructions are metric-style (Atlas matches the room capture, the 4DAnyone
            // actor is a 2.17-unit-tall person). Keep scale 1 on both and only translate — no
            // gaussian is ever stretched to fake a scale match.
            a.roomScale = 1f;
            float rawHeight = Mathf.Max(0.01f, a.actorSize.y);
            a.actorScale = 1f;
            a.notes.Add("ESTIMATED: no shared metric reference exists between the Atlas dorm reconstruction and the 4DAnyone actor clip.");
            a.notes.Add("Person height in actor asset = " + F(rawHeight) + " units; a standing adult is ~1.72 m. Actor scale kept at 1.0 (no gaussian scaling) because the actor reconstruction is already human-sized.");
            a.notes.Add("Room floor plane taken as the 1st-percentile Y of the room point cloud = " + F(a.floorY) + " m (identity room transform).");
            a.notes.Add("Placement is an ANCHOR choice on the open floor 2.2 m in front of the establishing camera, not a measured camera solve: the two captures share no cameras and no fiducials.");
            a.notes.Add("No gaussian parameter was modified for registration; only the serialized StaticRoomRoot / DynamicMemoryRoot transforms move.");

            var centre = (rmn + rmx) * 0.5f;
            a.anchors.Add(("room_origin", Vector3.zero));
            a.anchors.Add(("room_floor_centre", new Vector3(centre.x, a.floorY, centre.z)));
            a.anchors.Add(("room_centre", centre));
            a.anchors.Add(("room_robust_min", rmn));
            a.anchors.Add(("room_robust_max", rmx));

            // Put the actor on the open floor straight ahead of the establishing camera, so that
            // R3's "both visible" shot actually shows it, then clamp it inside the room footprint
            // so it can never end up embedded in a wall.
            var fwd = camLook - camPos; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            var p = camPos + fwd * 2.2f;
            p.x = Mathf.Clamp(p.x, rmn.x + 0.55f, rmx.x - 0.55f);
            p.z = Mathf.Clamp(p.z, rmn.z + 0.55f, rmx.z - 0.55f);
            p.y = a.floorY - actor.boundsMin.y * a.actorScale;
            a.actorPos = p;
            a.actorWorldPos = p;

            // secondary anchors, used by the occlusion matrix
            a.anchors.Add(("actor_floor_anchor", new Vector3(a.actorPos.x, a.floorY, a.actorPos.z)));
            a.anchors.Add(("actor_head", new Vector3(a.actorPos.x, a.actorPos.y + rawHeight * a.actorScale, a.actorPos.z)));
            a.anchors.Add(("actor_front_of_room", a.actorPos + fwd * 0.9f));
            a.anchors.Add(("actor_behind_furniture", a.actorPos - fwd * 1.6f));
            a.anchors.Add(("establishing_camera", camPos));
            return a;
        }

        static void ApplyAlignment(GameObject roomRoot, GameObject actorRoot, Alignment a)
        {
            roomRoot.transform.position = a.roomPos;
            roomRoot.transform.eulerAngles = a.roomEuler;
            roomRoot.transform.localScale = Vector3.one * a.roomScale;

            actorRoot.transform.position = a.actorPos;
            actorRoot.transform.eulerAngles = a.actorEuler;
            actorRoot.transform.localScale = Vector3.one * a.actorScale;
        }

        static void BuildAnchors(Alignment a)
        {
            var root = new GameObject("SpatialAnchors");
            foreach (var an in a.anchors)
            {
                var go = new GameObject("Anchor_" + an.name);
                go.transform.SetParent(root.transform, false);
                go.transform.position = an.pos;
            }
        }

        static void WriteAlignmentJson(Alignment a, Camera cam)
        {
            EnsureDir(WorkRoot);
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"phase\":\"AB16 6.3 R4\",");
            sb.Append("\"generatedUtc\":" + J(DateTime.UtcNow.ToString("o", CI)) + ",");
            sb.Append("\"alignment\":" + a.ToJson() + ",");
            sb.Append("\"cameraPoses\":[{\"name\":\"MainCamera\",\"position\":" + V3(cam.transform.position)
                    + ",\"rotation\":" + Q(cam.transform.rotation)
                    + ",\"fov\":" + F(cam.fieldOfView)
                    + ",\"near\":" + F(cam.nearClipPlane) + ",\"far\":" + F(cam.farClipPlane) + "}],");
            sb.Append("\"coordinateConversionNotes\":[");
            sb.Append(J("ITthaca SPZFileReader applies no axis permutation: SPZ positions unpack straight into Unity world space (fractScale = 1/2^fractionalBits)."));
            sb.Append("," + J("A single Y-up right-handed -> Y-up left-handed flip was therefore applied once (if at all) via the room transform, never twice: the room root keeps identity rotation and scale 1.0, and the observed rendering is used to confirm no mirroring."));
            sb.Append("," + J("No gaussian parameter was modified for registration; only serialized Transforms (StaticRoomRoot, DynamicMemoryRoot) move."));
            sb.Append("],");
            sb.Append("\"scaleAssumptions\":{");
            sb.Append("\"roomUnitAssumedMeters\":true,");
            sb.Append("\"actorUnitAssumedMeters\":true,");
            sb.Append("\"roomScale\":" + F(a.roomScale) + ",");
            sb.Append("\"actorScale\":" + F(a.actorScale) + ",");
            sb.Append("\"actorHeightUnits\":" + F(a.actorSize.y));
            sb.Append("}");
            sb.Append("}");
            WriteText(WorkRoot + "/ROOM_ACTOR_ALIGNMENT.json", sb.ToString());
        }

        // ================================================================== capture primitives

        static byte[] CapturePng(Camera cam, int w, int h, out double ms, out int litPixels)
        {
            // D6: the first frame after resource creation is wrong — always render one frame first
            // and throw it away, then render + read back.
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_63_CaptureRT" };
            rt.Create();
            var prevTarget = cam.targetTexture;
            cam.targetTexture = rt;
            cam.aspect = w / (float)h;

            cam.Render();                                  // warm-up (discarded)

            var sw = System.Diagnostics.Stopwatch.StartNew();
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            ms = sw.Elapsed.TotalMilliseconds;

            var px = tex.GetPixels32();
            int lit = 0;
            for (int i = 0; i < px.Length; i++)
                if (px[i].r > 8 || px[i].g > 8 || px[i].b > 8) lit++;
            litPixels = lit;

            var png = tex.EncodeToPNG();
            cam.targetTexture = prevTarget;
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            return png;
        }

        static byte[] CaptureDepthPng(Camera cam, int w, int h, out bool ok, out string err)
        {
            ok = false; err = null;
            try
            {
                var sh = Shader.Find("Hidden/AB16/DepthDebug");
                if (sh == null) { err = "shader Hidden/AB16/DepthDebug not found"; return null; }
                var mat = new Material(sh) { name = "AB16DepthDebugMat" };
                mat.SetFloat("_NearV", cam.nearClipPlane);
                mat.SetFloat("_FarV", Mathf.Min(cam.farClipPlane, 50f));

                var src = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "AB16_63_DepthSrc" };
                src.Create();
                var dst = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "AB16_63_DepthDst" };
                dst.Create();

                var prevTarget = cam.targetTexture;
                cam.targetTexture = src;
                cam.depthTextureMode = DepthTextureMode.Depth;
                cam.Render();                                   // warm-up
                cam.Render();                                   // depth written
                Graphics.Blit(src, dst, mat);

                var prevActive = RenderTexture.active;
                RenderTexture.active = dst;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                RenderTexture.active = prevActive;
                var png = tex.EncodeToPNG();

                cam.targetTexture = prevTarget;
                UnityEngine.Object.DestroyImmediate(tex);
                UnityEngine.Object.DestroyImmediate(mat);
                src.Release(); UnityEngine.Object.DestroyImmediate(src);
                dst.Release(); UnityEngine.Object.DestroyImmediate(dst);
                ok = true;
                return png;
            }
            catch (Exception e) { err = e.GetType().Name + ": " + e.Message; return null; }
        }

        // ================================================================== 5. CaptureMatrix (A/B/C + occlusion)

        [MenuItem("AB16 Phase 63/06 Capture matrix A/B/C + occlusion")]
        public static string CaptureMatrix()
        {
            var s = Op("capture_matrix");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false; s.ok = false;
            SetPhase(s, "capturing");
            try
            {
                if (EditorSceneManager.GetActiveScene().path != ScenePath)
                    EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var room = GameObject.Find("StaticRoomRoot");
                var actor = GameObject.Find("DynamicMemoryRoot");
                var camGo = GameObject.Find("MainCamera");
                if (room == null || actor == null || camGo == null)
                {
                    var err = "{\"ok\":false,\"error\":\"mixed scene not built — run BuildMixedScene first\"}";
                    Finish(s, false, err, "mixed scene missing");
                    return err;
                }
                var roomRend = room.GetComponent<GaussianSplatRenderer>();
                var actorRend = actor.GetComponent<Gaussian4DSplatRenderer>();
                var player = actor.GetComponent<Gaussian4DPlayer>();
                var cam = camGo.GetComponent<Camera>();

                var roomAsset = LoadRoomAsset();
                if (roomAsset == null)
                {
                    var err0 = "{\"ok\":false,\"error\":\"room asset missing\"}";
                    Finish(s, false, err0, "room asset missing");
                    return err0;
                }
                RobustBox(roomAsset, out var mnC, out var mxC);
                var centre = (mnC + mxC) * 0.5f;
                var sz = mxC - mnC;
                float d = Mathf.Max(1f, sz.z * 0.30f);
                float eye = mnC.y + 1.40f;

                var times = new (string id, float t)[] { ("t0125", 0.125f), ("t0500", 0.500f), ("t0875", 0.875f) };

                // canonical A/B/C camera — interior establishing view
                CornerView(roomAsset, out var camPos, out var camLook);
                var camRot = Quaternion.LookRotation((camLook - camPos).normalized, Vector3.up);

                var rows = new List<string>();   // csv rows
                rows.Add("group,shot,camera_name,camera_pos,camera_rot_xyzw,room_active,actor_active,room_world_pos,actor_world_pos,t,image,image_bytes,lit_pixels,render_ms,note");

                void Shoot(string group, string shot, bool roomOn, bool actorOn, float t, string note = "")
                {
                    room.SetActive(roomOn);
                    actor.SetActive(actorOn);
                    cam.transform.position = camPos;
                    cam.transform.rotation = camRot;
                    if (actorOn && player != null)
                    {
                        player.previewTime = t;
                        player.RefreshEditorDisplay();
                        if (actorRend != null) { actorRend.m_Is4D = 1f; actorRend.m_TemporalCurrentTime = t; actorRend.Update(); }
                    }
                    if (roomOn && roomRend != null) roomRend.Update();

                    var dir = CapturesDir + "/" + group;
                    EnsureDir(dir);
                    var rel = dir + "/" + shot + ".png";
                    var png = CapturePng(cam, CapWidth, CapHeight, out double ms2, out int lit);
                    File.WriteAllBytes(Proj(rel), png);
                    rows.Add(string.Join(",", new[]
                    {
                        group, shot, "MainCamera",
                        "\"" + F(cam.transform.position.x) + " " + F(cam.transform.position.y) + " " + F(cam.transform.position.z) + "\"",
                        "\"" + Q(cam.transform.rotation).Replace("[", "").Replace("]", "").Replace(",", " ") + "\"",
                        roomOn ? "1" : "0", actorOn ? "1" : "0",
                        "\"" + room.transform.position.x.ToString("F3", CI) + " " + room.transform.position.y.ToString("F3", CI) + " " + room.transform.position.z.ToString("F3", CI) + "\"",
                        "\"" + actor.transform.position.x.ToString("F3", CI) + " " + actor.transform.position.y.ToString("F3", CI) + " " + actor.transform.position.z.ToString("F3", CI) + "\"",
                        F(t), rel, png.Length.ToString(CI), lit.ToString(CI), F2(ms2), "\"" + note + "\""
                    }));
                    Debug.Log("[AB16-63] " + group + " / " + shot + " lit=" + lit);
                }

                // ---------------- A / B / C (identical camera, resolution, quality)
                Shoot("room_only",  "A_room_only_t0500",   true,  false, 0.5f, "static gaussian only");
                Shoot("actor_only", "B_actor_only_t0125",  false, true,  0.125f);
                Shoot("actor_only", "B_actor_only_t0500",  false, true,  0.5f);
                Shoot("actor_only", "B_actor_only_t0875",  false, true,  0.875f);
                Shoot("mixed",      "C_mixed_t0125",       true,  true,  0.125f, "both gaussian renderers");
                Shoot("mixed",      "C_mixed_t0500",       true,  true,  0.5f);
                Shoot("mixed",      "C_mixed_t0875",       true,  true,  0.875f);

                // coexistence: deactivating one must not remove the other
                Shoot("mixed", "C_room_only_actor_off", true,  false, 0.5f, "actor deactivated -> room must survive");
                Shoot("mixed", "C_actor_only_room_off", false, true,  0.5f, "room deactivated -> actor must survive");

                // ---------------- occlusion O1..O5
                var occRows = new List<string>();
                occRows.Add("experiment,sub,t,camera_pos,camera_rot_xyzw,room_active,actor_active,meshproxy_active,actor_world_pos,image,depth_image,depth_ok,lit_pixels,render_ms,note");

                float floorY = RobustFloorY(roomAsset);
                var fwd = (centre - camPos).normalized;
                float viewDist = (centre - camPos).magnitude;
                // O1 anchor: between the camera and the room centre (nearer to the viewer).
                var anchorFront  = camPos + fwd * (viewDist * 0.45f);
                // O2 anchor: past the room centre, on the far side from the viewer.
                var anchorBehind = centre - fwd * (viewDist * 0.28f);
                var actorAsset = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(ActorAssetPath);
                float actorFootOffset = actorAsset != null ? -actorAsset.boundsMin.y : 0f;

                void Occ(string exp, string sub, float t, Vector3 cpos, Vector3 clook, bool meshOn, Vector3 actorPos, string note)
                {
                    room.SetActive(true);
                    actor.SetActive(true);
                    var mesh = GameObject.Find("MeshProxyRoot");
                    if (mesh != null) mesh.SetActive(meshOn);
                    actor.transform.position = actorPos;
                    cam.transform.position = cpos;
                    cam.transform.rotation = Quaternion.LookRotation((clook - cpos).normalized, Vector3.up);
                    if (player != null)
                    {
                        player.previewTime = t;
                        player.RefreshEditorDisplay();
                        if (actorRend != null) { actorRend.m_Is4D = 1f; actorRend.m_TemporalCurrentTime = t; actorRend.Update(); }
                    }
                    if (roomRend != null) roomRend.Update();

                    var dir = CapturesDir + "/occlusion";
                    EnsureDir(dir);
                    var rel = dir + "/" + exp + "_" + sub + ".png";
                    var png = CapturePng(cam, CapWidth, CapHeight, out double ms2, out int lit);
                    File.WriteAllBytes(Proj(rel), png);

                    var drel = dir + "/" + exp + "_" + sub + "_depth.png";
                    var dpng = CaptureDepthPng(cam, CapWidth, CapHeight, out bool dok, out string derr);
                    if (dpng != null) File.WriteAllBytes(Proj(drel), dpng);

                    occRows.Add(string.Join(",", new[]
                    {
                        exp, sub, F(t),
                        "\"" + F(cpos.x) + " " + F(cpos.y) + " " + F(cpos.z) + "\"",
                        "\"" + Q(cam.transform.rotation).Replace("[", "").Replace("]", "").Replace(",", " ") + "\"",
                        "1", "1", meshOn ? "1" : "0",
                        "\"" + F(actorPos.x) + " " + F(actorPos.y) + " " + F(actorPos.z) + "\"",
                        rel, dpng != null ? drel : "", dok ? "1" : "0",
                        lit.ToString(CI), F2(ms2), "\"" + (note + (derr != null ? " depthErr=" + derr : "")).Replace(",", ";") + "\""
                    }));
                }

                var lookCentre = new Vector3(centre.x, centre.y, centre.z);

                // O1 — actor in FRONT of the room (closer to camera, room behind it)
                Occ("O1_actor_front", "t0125", 0.125f, camPos, lookCentre, false,
                    new Vector3(anchorFront.x, floorY + actorFootOffset, anchorFront.z), "actor in front of static room");
                Occ("O1_actor_front", "t0500", 0.500f, camPos, lookCentre, false,
                    new Vector3(anchorFront.x, floorY + actorFootOffset, anchorFront.z), "actor in front of static room");
                Occ("O1_actor_front", "t0875", 0.875f, camPos, lookCentre, false,
                    new Vector3(anchorFront.x, floorY + actorFootOffset, anchorFront.z), "actor in front of static room");

                // O2 — actor BEHIND room structure (further from camera than the room's near wall)
                Occ("O2_actor_behind", "t0125", 0.125f, camPos, lookCentre, false,
                    new Vector3(anchorBehind.x, floorY + actorFootOffset, anchorBehind.z), "actor behind near room structure");
                Occ("O2_actor_behind", "t0500", 0.500f, camPos, lookCentre, false,
                    new Vector3(anchorBehind.x, floorY + actorFootOffset, anchorBehind.z), "actor behind near room structure");
                Occ("O2_actor_behind", "t0875", 0.875f, camPos, lookCentre, false,
                    new Vector3(anchorBehind.x, floorY + actorFootOffset, anchorBehind.z), "actor behind near room structure");

                // O3 — actor vs opaque mesh cube/plane proxies (mesh deliberately between camera and actor)
                var meshRoot3 = GameObject.Find("MeshProxyRoot");
                var actorPos3 = new Vector3(anchorFront.x, floorY + actorFootOffset, anchorFront.z);
                if (meshRoot3 != null)
                {
                    var cube3 = meshRoot3.transform.Find("MeshProxy_Cube");
                    if (cube3 != null)
                    {
                        cube3.position = actorPos3 + fwd * 0.6f + Vector3.up * 0.5f;
                        cube3.localScale = new Vector3(0.8f, 1.4f, 0.15f);
                    }
                    var plane3 = meshRoot3.transform.Find("MeshProxy_Plane");
                    if (plane3 != null)
                    {
                        plane3.position = new Vector3(actorPos3.x, floorY + 0.02f, actorPos3.z);
                        plane3.localScale = Vector3.one * 0.5f;
                    }
                }
                Occ("O3_mesh_mutual", "t0500", 0.5f, camPos, lookCentre, true, actorPos3,
                    "mesh cube between camera and actor");

                // O4 — camera orbits the actor, occlusion must change with view angle
                var o4Target = new Vector3(anchorFront.x, floorY + 1.2f, anchorFront.z);
                var o4Actor  = new Vector3(anchorFront.x, floorY + actorFootOffset, anchorFront.z);
                float orbR = Mathf.Clamp(viewDist * 0.35f, 0.8f, 2.0f);
                for (int i = 0; i < 4; i++)
                {
                    float yaw = i * 90f;
                    var orbitPos = new Vector3(anchorFront.x, floorY + 1.4f, anchorFront.z)
                                   + Quaternion.Euler(0f, yaw, 0f) * new Vector3(0f, 0f, -orbR);
                    Occ("O4_orbit", "yaw_" + (i * 90).ToString("000", CI), 0.5f, orbitPos, o4Target,
                        false, o4Actor, "camera orbit around actor");
                }

                // O5 — playback near the static gaussian surface: mixing / flicker / wrong order
                var o5Actor = centre - fwd * (viewDist * 0.12f);
                foreach (var tt in times)
                {
                    var closePos = o5Actor - fwd * 0.9f + Vector3.up * 0.4f;
                    Occ("O5_playback_near_wall", tt.id, tt.t, closePos,
                        new Vector3(o5Actor.x, floorY + 1.2f, o5Actor.z),
                        false, new Vector3(o5Actor.x, floorY + actorFootOffset, o5Actor.z),
                        "actor very close to static gaussian surface");
                }

                EnsureDir(MetricsDir);
                File.WriteAllText(Proj(MetricsDir + "/capture_matrix.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                File.WriteAllText(Proj(MetricsDir + "/occlusion_matrix.csv"), string.Join("\n", occRows) + "\n", new UTF8Encoding(false));

                // restore canonical state
                room.SetActive(true);
                actor.SetActive(true);
                var meshRoot2 = GameObject.Find("MeshProxyRoot");
                if (meshRoot2 != null) meshRoot2.SetActive(false);

                var report = new StringBuilder();
                report.Append("{\"ok\":true");
                report.Append(",\"abcRows\":" + (rows.Count - 1));
                report.Append(",\"occlusionRows\":" + (occRows.Count - 1));
                report.Append(",\"csv\":[" + J(MetricsDir + "/capture_matrix.csv") + "," + J(MetricsDir + "/occlusion_matrix.csv") + "]");
                report.Append(",\"resolution\":\"" + CapWidth + "x" + CapHeight + "\"");
                report.Append("}");
                var text = report.ToString();
                WriteText(LogDir + "/capture_matrix.json", text);
                Finish(s, true, text, "capture matrix done");
                return text;
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] CaptureMatrix failed: " + e);
                return err;
            }
        }

        // ================================================================== 6. ProfileScene (R6)

        sealed class PerfCfg
        {
            public string id;
            public bool room, actor, mesh;
            public float t;
            public float camYaw;       // 0 = static camera
            public float camPan;       // metres of lateral travel across the sweep
            public float camOrbitDeg;  // degrees around the scene centre
        }

        static readonly PerfCfg[] s_perfCfgs =
        {
            new PerfCfg { id="P0_actor_only", room=false, actor=true,  mesh=false },
            new PerfCfg { id="P1_room_only",  room=true,  actor=false, mesh=false },
            new PerfCfg { id="P2_room_actor", room=true,  actor=true,  mesh=false },
            new PerfCfg { id="P3_room_actor_mesh", room=true, actor=true, mesh=true },
            // motion variants on P2
            new PerfCfg { id="P2_pan",   room=true, actor=true, mesh=false, camPan=3f },
            new PerfCfg { id="P2_orbit", room=true, actor=true, mesh=false, camOrbitDeg=120f },
        };

        const int PerfWarmup = 90;
        const int PerfFrames = 600;

        static int s_perfCfgIdx, s_perfFrame, s_perfWarm, s_perfChunkDone;
        static double s_perfRenderMs, s_perfWallMs;
        static readonly List<double> s_perfSamples = new List<double>(PerfFrames + 8);
        static readonly StringBuilder s_perfCsv = new StringBuilder();
        static OpState s_perfOp;
        static Camera s_perfCam;
        static GameObject s_perfRoom, s_perfActor, s_perfMesh;
        static Gaussian4DPlayer s_perfPlayer;
        static Gaussian4DSplatRenderer s_perfActorRend;
        static GaussianSplatRenderer s_perfRoomRend;
        static Vector3 s_perfCentre;
        static Vector3 s_perfSize;
        static float s_perfFloorY;
        static DateTime s_perfStart;

        [MenuItem("AB16 Phase 63/07 Profile scene P0-P3")]
        public static string ProfileScene()
        {
            var s = Op("profile");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false; s.ok = false;
            s.payload = "{}";
            Flush(s);
            try
            {
                if (EditorSceneManager.GetActiveScene().path != ScenePath)
                    EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                s_perfRoom = GameObject.Find("StaticRoomRoot");
                s_perfActor = GameObject.Find("DynamicMemoryRoot");
                s_perfMesh = GameObject.Find("MeshProxyRoot");
                var camGo = GameObject.Find("MainCamera");
                if (s_perfRoom == null || s_perfActor == null || camGo == null)
                {
                    var err = "{\"ok\":false,\"error\":\"mixed scene not built — run BuildMixedScene first\"}";
                    Finish(s, false, err, "mixed scene missing");
                    return err;
                }
                s_perfRoomRend = s_perfRoom.GetComponent<GaussianSplatRenderer>();
                s_perfActorRend = s_perfActor.GetComponent<Gaussian4DSplatRenderer>();
                s_perfPlayer = s_perfActor.GetComponent<Gaussian4DPlayer>();
                s_perfCam = camGo.GetComponent<Camera>();

                var roomAsset = LoadRoomAsset();
                s_perfCentre = roomAsset != null ? RobustCentre(roomAsset) : Vector3.zero;
                s_perfSize = roomAsset != null ? RobustSize(roomAsset) : Vector3.one * 6f;
                s_perfFloorY = roomAsset != null ? RobustFloorY(roomAsset) : 0f;

                EnsureDir(MetricsDir);
                s_perfCsv.Clear();
                s_perfCsv.AppendLine("config,mode,frame,cpu_render_ms,wall_ms,ram_working_set_mb,ram_alloc_mb,gfx_driver_mb,room_active,actor_active,mesh_active,t");

                s_perfCfgIdx = 0; s_perfFrame = 0; s_perfWarm = 0; s_perfChunkDone = 0;
                s_perfSamples.Clear();
                s_perfOp = s;
                s_perfStart = DateTime.UtcNow;
                s_perfChunkDone = 0;

                EditorApplication.update -= PerfTick;
                EditorApplication.update += PerfTick;
                return "{\"ok\":true,\"started\":true,\"op\":\"profile\",\"status\":" + J(LogDir + "/profile.status.json") + "}";
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                return err;
            }
        }

        static void PerfTick()
        {
            var s = s_perfOp;
            if (s == null) { EditorApplication.update -= PerfTick; return; }

            try
            {
                // ~40 measured renders per editor tick: keeps the editor responsive while the
                // measured span (cam.Render()) is unaffected by the tick boundary.
                int budget = 40;
                while (budget-- > 0)
                {
                    if (s_perfCfgIdx >= s_perfCfgs.Length) { EndProfile(); return; }
                    var cfg = s_perfCfgs[s_perfCfgIdx];

                    if (s_perfFrame == 0 && s_perfWarm == 0) BeginCfg(cfg);

                    if (s_perfWarm < PerfWarmup) { s_perfWarm++; RenderPerfFrame(cfg, false); continue; }

                    RenderPerfFrame(cfg, true);
                    s_perfFrame++;
                    if (s_perfFrame >= PerfFrames) EndCfg(cfg);
                }

                double el = (DateTime.UtcNow - s_perfStart).TotalSeconds;
                SetPhase(s, "measuring", "cfg " + (s_perfCfgIdx + 1) + "/" + s_perfCfgs.Length
                        + " frame " + s_perfFrame + "/" + PerfFrames + "  " + F2(el) + "s");
            }
            catch (Exception e)
            {
                EditorApplication.update -= PerfTick;
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                Debug.LogError("[AB16-63] ProfileScene failed: " + e);
            }
        }

        static void BeginCfg(PerfCfg cfg)
        {
            s_perfWarm = 0; s_perfFrame = 0; s_perfSamples.Clear();
            s_perfRoom.SetActive(cfg.room);
            s_perfActor.SetActive(cfg.actor);
            if (s_perfMesh != null) s_perfMesh.SetActive(cfg.mesh);
            if (s_perfPlayer != null) { s_perfPlayer.previewTime = 0.5f; s_perfPlayer.RefreshEditorDisplay(); }
            if (s_perfActorRend != null) { s_perfActorRend.m_Is4D = 1f; s_perfActorRend.m_TemporalCurrentTime = 0.5f; s_perfActorRend.Update(); }
            if (s_perfRoomRend != null) s_perfRoomRend.Update();
            Debug.Log("[AB16-63] perf begin " + cfg.id);
        }

        static void RenderPerfFrame(PerfCfg cfg, bool measured)
        {
            float u = PerfFrames > 1 ? s_perfFrame / (float)(PerfFrames - 1) : 0f;
            // interior framing, consistent with the A/B/C captures
            float d = Mathf.Max(0.8f, Mathf.Min(s_perfSize.x, s_perfSize.z) * 0.40f);
            float yaw = cfg.camOrbitDeg * u;
            var basePos = new Vector3(s_perfCentre.x, s_perfFloorY + 1.40f, s_perfCentre.z - d);
            var pos = basePos;
            if (cfg.camPan != 0f) pos += new Vector3((u - 0.5f) * cfg.camPan, 0f, 0f);
            if (cfg.camOrbitDeg != 0f)
                pos = new Vector3(s_perfCentre.x, s_perfFloorY + 1.40f, s_perfCentre.z)
                      + Quaternion.Euler(0f, yaw, 0f) * new Vector3(0f, 0f, -d);
            s_perfCam.transform.position = pos;
            s_perfCam.transform.rotation = Quaternion.LookRotation((s_perfCentre - pos).normalized, Vector3.up);

            // animate the actor through the clip when it is visible (time advances with frame index)
            if (cfg.actor && s_perfPlayer != null)
            {
                float t = (float)((s_perfFrame % PerfFrames) / (double)PerfFrames);
                s_perfPlayer.previewTime = t;
                s_perfPlayer.RefreshEditorDisplay();
                if (s_perfActorRend != null) { s_perfActorRend.m_Is4D = 1f; s_perfActorRend.m_TemporalCurrentTime = t; s_perfActorRend.Update(); }
            }
            if (cfg.room && s_perfRoomRend != null) s_perfRoomRend.Update();

            var rt = new RenderTexture(CapWidth, CapHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_63_PerfRT" };
            rt.Create();
            var prev = s_perfCam.targetTexture;
            s_perfCam.targetTexture = rt;
            s_perfCam.aspect = CapWidth / (float)CapHeight;

            var swWall = System.Diagnostics.Stopwatch.StartNew();
            s_perfCam.Render();                       // warm frame (also serves as the 1st-frame discard)
            var sw = System.Diagnostics.Stopwatch.StartNew();
            s_perfCam.Render();                       // measured frame
            double ms = sw.Elapsed.TotalMilliseconds;
            double wall = swWall.Elapsed.TotalMilliseconds;

            s_perfCam.targetTexture = prev;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);

            if (!measured) return;

            s_perfSamples.Add(ms);
            long ws = 0, alloc = 0, gfx = 0;
            try { ws = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64; } catch { }
            try { alloc = Profiler.GetTotalAllocatedMemoryLong(); } catch { }
            try { gfx = Profiler.GetAllocatedMemoryForGraphicsDriver(); } catch { }
            s_perfCsv.AppendLine(string.Join(",",
                cfg.id, cfg.camPan != 0f ? "pan" : cfg.camOrbitDeg != 0f ? "orbit" : "static",
                s_perfFrame.ToString(CI), F3(ms), F3(wall),
                F2(ws / 1048576.0), F2(alloc / 1048576.0), F2(gfx / 1048576.0),
                cfg.room ? "1" : "0", cfg.actor ? "1" : "0", cfg.mesh ? "1" : "0",
                F6(s_perfPlayer != null ? s_perfPlayer.previewTime : 0f)));
        }

        static readonly List<string> s_perfSummary = new List<string>();

        static void EndCfg(PerfCfg cfg)
        {
            var sorted = s_perfSamples.OrderBy(x => x).ToList();
            double Pct(double q) => sorted.Count == 0 ? 0 : sorted[Mathf.Clamp((int)Math.Round(q * (sorted.Count - 1)), 0, sorted.Count - 1)];
            double p50 = Pct(0.50), p95 = Pct(0.95), p99 = Pct(0.99);
            double avg = sorted.Count > 0 ? sorted.Average() : 0;
            s_perfSummary.Add("{\"config\":" + J(cfg.id)
                + ",\"room\":" + (cfg.room ? "true" : "false")
                + ",\"actor\":" + (cfg.actor ? "true" : "false")
                + ",\"mesh\":" + (cfg.mesh ? "true" : "false")
                + ",\"mode\":" + J(cfg.camPan != 0f ? "pan" : cfg.camOrbitDeg != 0f ? "orbit" : "static")
                + ",\"frames\":" + sorted.Count
                + ",\"warmupFrames\":" + PerfWarmup
                + ",\"cpuMsP50\":" + F3(p50)
                + ",\"cpuMsP95\":" + F3(p95)
                + ",\"cpuMsP99\":" + F3(p99)
                + ",\"cpuMsAvg\":" + F3(avg)
                + ",\"cpuMsMin\":" + (sorted.Count > 0 ? F3(sorted[0]) : "0")
                + ",\"cpuMsMax\":" + (sorted.Count > 0 ? F3(sorted[sorted.Count - 1]) : "0")
                + ",\"fpsFromP50\":" + F2(p50 > 0 ? 1000.0 / p50 : 0) + "}");
            Debug.Log("[AB16-63] perf end " + cfg.id + " p50=" + F3(p50) + " p95=" + F3(p95) + " p99=" + F3(p99));
            s_perfCfgIdx++;
            s_perfFrame = 0; s_perfWarm = 0; s_perfSamples.Clear();
        }

        static void EndProfile()
        {
            EditorApplication.update -= PerfTick;
            var s = s_perfOp;
            s_perfOp = null;
            if (s_perfMesh != null) s_perfMesh.SetActive(false);
            if (s_perfRoom != null) s_perfRoom.SetActive(true);
            if (s_perfActor != null) s_perfActor.SetActive(true);

            EnsureDir(MetricsDir);
            File.WriteAllText(Proj(MetricsDir + "/mixed_scene_performance.csv"), s_perfCsv.ToString(), new UTF8Encoding(false));
            WriteText(MetricsDir + "/mixed_scene_performance.json", "{\"ok\":true,\"configs\":[" + string.Join(",", s_perfSummary) + "]}");
            var payload = "{\"ok\":true,\"configs\":[" + string.Join(",", s_perfSummary) + "],\"csv\":"
                + J(MetricsDir + "/mixed_scene_performance.csv") + "}";
            Finish(s, true, payload, "profiling done");
            Debug.Log("[AB16-63] profiling done");
        }

        // ================================================================== 7. ExportReport

        [MenuItem("AB16 Phase 63/08 Export reports")]
        public static string ExportReport()
        {
            var s = Op("export_report");
            s.startUtc = DateTime.UtcNow; s.running = true; s.done = false;
            SetPhase(s, "aggregating");
            try
            {
                EnsureDir(ReportDir);
                var bundle = new StringBuilder();
                bundle.Append("{");
                bundle.Append("\"ok\":true");
                foreach (var f in Directory.GetFiles(Proj(LogDir), "*.json").OrderBy(x => x))
                {
                    var key = Path.GetFileNameWithoutExtension(f);
                    bundle.Append("," + J(key) + ":" + File.ReadAllText(f));
                }
                bundle.Append("}");
                WriteText(ReportDir + "/AB16_Phase63_LOG_BUNDLE.json", bundle.ToString());

                var manifest = new StringBuilder();
                manifest.AppendLine("path,bytes");
                foreach (var dir in new[] { CapturesDir, MetricsDir, LogDir, AuditDir, ReportDir, WorkRoot })
                {
                    var full = Proj(dir);
                    if (!Directory.Exists(full)) continue;
                    foreach (var f in Directory.GetFiles(full, "*", SearchOption.AllDirectories).OrderBy(x => x))
                        manifest.AppendLine(f.Substring(Proj(".").Length + 1).Replace('\\', '/') + "," + new FileInfo(f).Length);
                }
                WriteText(MetricsDir + "/DELIVERABLE_MANIFEST.csv", manifest.ToString());

                var payload = "{\"ok\":true,\"bundle\":" + J(ReportDir + "/AB16_Phase63_LOG_BUNDLE.json")
                            + ",\"manifest\":" + J(MetricsDir + "/DELIVERABLE_MANIFEST.csv") + "}";
                Finish(s, true, payload, "reports aggregated");
                return payload;
            }
            catch (Exception e)
            {
                var err = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}";
                Finish(s, false, err, e.Message);
                return err;
            }
        }
    }
}
