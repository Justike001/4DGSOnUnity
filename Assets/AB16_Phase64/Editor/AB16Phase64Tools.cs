// ============================================================================
// AB16 Phase 6.4 — static 3DGS fidelity audit tooling (editor only).
//
// Callable through the Unity Pipeline:
//   unity command eval --code "AB16Phase64.Fidelity.Preflight();"
//   ... BuildQualityScene / CaptureBaseline / RunGammaAB / RunSortAB /
//       RunCovarianceAB / RunSplatScaleAB / CompareImages / ProfileVariants / ExportReport
//
// Scope rules honoured by this file:
//  * never modifies the source SPZ or the validated 4DGS asset
//  * never modifies the Phase 6.3 scene (Assets/AB16_Phase63) — it builds its own scene
//  * never modifies the ITHACA package; experimental renderer settings are applied at
//    runtime through reflection and are always restored afterwards
//  * every long operation is asynchronous and reports a terminal done/ok flag in
//    AB16_Phase64_Work/logs/<op>.status.json
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

using GaussianSplatting4D.Runtime;

namespace AB16Phase64
{
    public static class Fidelity
    {
        // ---------------------------------------------------------------- paths
        public const string Work     = "AB16_Phase64_Work";
        public const string Logs     = Work + "/logs";
        public const string Caps     = Work + "/captures";
        public const string Metrics  = Work + "/metrics";
        public const string Reports  = Work + "/reports";

        public const string SceneFolder = "Assets/AB16_Phase64/Scenes";
        public const string ScenePath   = SceneFolder + "/AB16_Phase64_StaticQuality.unity";
        public const string RoomAsset   = "Assets/AB16_Phase63/GaussianAssets/AtlasDorm/atlas_dorm.asset";
        public const string P63ImportLog = "AB16_Phase63_Work/logs/import_room.json";

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        // ---------------------------------------------------------------- helpers
        static string Proj(string rel) => Path.GetFullPath(rel);
        static void EnsureDir(string rel) { var p = Proj(rel); if (!Directory.Exists(p)) Directory.CreateDirectory(p); }
        static void WriteText(string rel, string text)
        {
            var full = Proj(rel); var d = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(d) && !Directory.Exists(d)) Directory.CreateDirectory(d);
            File.WriteAllText(full, text, new UTF8Encoding(false));
        }
        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var c in s) sb.Append(c == '"' ? "\\\"" : c == '\\' ? "\\\\" : c == '\n' ? "\\n" : c == '\r' ? "\\r" : c < 0x20 ? " " : c.ToString());
            return sb.Append('"').ToString();
        }
        static string F(double v, int d = 6) => v.ToString("F" + d, CI);
        static string F(float v, int d = 6) => v.ToString("F" + d, CI);

        sealed class Op { public string name; public string phase="init"; public bool done, ok, running; public DateTime t0=DateTime.UtcNow; public string msg=""; public string payload="{}"; }
        static readonly Dictionary<string, Op> s_ops = new Dictionary<string, Op>();
        static Op O(string n) { if (!s_ops.TryGetValue(n, out var o)) { o = new Op { name = n }; s_ops[n] = o; } return o; }
        static void Flush(Op o)
        {
            EnsureDir(Logs);
            WriteText(Logs + "/" + o.name + ".status.json",
                "{\"op\":" + J(o.name) + ",\"phase\":" + J(o.phase) + ",\"done\":" + (o.done?"true":"false")
                + ",\"ok\":" + (o.ok?"true":"false") + ",\"running\":" + (o.running?"true":"false")
                + ",\"elapsedSec\":" + F((DateTime.UtcNow - o.t0).TotalSeconds, 2)
                + ",\"message\":" + J(o.msg) + ",\"payload\":" + o.payload + "}");
        }
        static void Phase(Op o, string p, string m = null) { o.phase = p; if (m != null) o.msg = m; Flush(o); }
        static void Done(Op o, bool ok, string payload, string msg) { o.done=true; o.ok=ok; o.running=false; o.phase = ok?"done":"failed"; o.payload = payload ?? "{}"; o.msg = msg; Flush(o); }

        public static string Status()
        {
            EnsureDir(Logs);
            var parts = Directory.GetFiles(Proj(Logs), "*.status.json").OrderBy(x => x).Select(File.ReadAllText);
            return "{\"ok\":true,\"ops\":[" + string.Join(",", parts) + "]}";
        }

        // ---------------------------------------------------------------- robust box
        static Vector3 s_rmn, s_rmx; static bool s_haveBox;
        static bool LoadRobustBox()
        {
            if (s_haveBox) return true;
            try
            {
                var p = Proj(P63ImportLog);
                if (!File.Exists(p)) return false;
                var t = File.ReadAllText(p);
                if (TryVec(t, "robustMin", out var mn) && TryVec(t, "robustMax", out var mx))
                { s_rmn = mn; s_rmx = mx; s_haveBox = true; return true; }
            } catch { }
            return false;
        }
        static bool TryVec(string json, string key, out Vector3 v)
        {
            v = default;
            int i = json.IndexOf("\"" + key + "\":[", StringComparison.Ordinal);
            if (i < 0) return false; i += key.Length + 4;
            int j = json.IndexOf(']', i); if (j < 0) return false;
            var a = json.Substring(i, j - i).Split(',');
            if (a.Length != 3) return false;
            if (!float.TryParse(a[0], NumberStyles.Float, CI, out var x)) return false;
            if (!float.TryParse(a[1], NumberStyles.Float, CI, out var y)) return false;
            if (!float.TryParse(a[2], NumberStyles.Float, CI, out var z)) return false;
            v = new Vector3(x, y, z); return true;
        }
        static void Box(GaussianSplatAsset a, out Vector3 mn, out Vector3 mx)
        {
            if (LoadRobustBox()) { mn = s_rmn; mx = s_rmx; }
            else if (a != null) { mn = a.boundsMin; mx = a.boundsMax; }
            else { mn = Vector3.zero; mx = Vector3.one * 6f; }
        }

        // 3 mandated views. Derived only from the room's robust box, so they are reproducible.
        public static readonly string[] ViewNames = { "entrance_overview", "bunk_desk_closeup", "central_side_view" };
        static void ViewPose(int i, GaussianSplatAsset a, out Vector3 pos, out Vector3 look)
        {
            Box(a, out var mn, out var mx);
            var sz = mx - mn;
            switch (i)
            {
                case 0: // interior corner near the door, looking across at the window (validated in Phase 6.3)
                    pos  = new Vector3(mn.x + sz.x * 0.15f, mn.y + 1.45f, mn.z + sz.z * 0.12f);
                    look = new Vector3(mn.x + sz.x * 0.55f, mn.y + 1.10f, mn.z + sz.z * 0.55f);
                    break;
                case 1: // close-up on the left bunk frame / shelving unit
                    pos  = new Vector3(mn.x + sz.x * 0.34f, mn.y + 1.28f, mn.z + sz.z * 0.30f);
                    look = new Vector3(mn.x + sz.x * 0.10f, mn.y + 1.62f, mn.z + sz.z * 0.58f);
                    break;
                default: // central side view across the room
                    pos  = new Vector3(mn.x + sz.x * 0.92f, mn.y + 1.42f, mn.z + sz.z * 0.52f);
                    look = new Vector3(mn.x + sz.x * 0.28f, mn.y + 1.08f, mn.z + sz.z * 0.50f);
                    break;
            }
        }

        // ---------------------------------------------------------------- renderer access
        static GaussianSplatRenderer SceneRenderer()
        {
            var go = GameObject.Find("AtlasDormRoot");
            return go == null ? null : go.GetComponent<GaussianSplatRenderer>();
        }
        static float s_gammaSet = 0f;      // the material default is 0: nothing in the static path ever writes it
        static Material CompositeMat(GaussianSplatRenderer g)
        {
            if (g == null) return null;
            var f = typeof(GaussianSplatRenderer).GetField("m_MatComposite", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            return f == null ? null : f.GetValue(g) as Material;
        }
        // _CompositeGamma is a CGPROGRAM uniform, NOT a Properties{} entry, so Material.HasProperty()
        // is always false for it. Read/write it directly and keep the last written value.
        static float GetCompositeGamma(GaussianSplatRenderer g)
        {
            var m = CompositeMat(g);
            if (m == null) return -1f;
            try { return m.GetFloat("_CompositeGamma"); } catch { return s_gammaSet; }
        }
        static void SetCompositeGamma(GaussianSplatRenderer g, float v)
        {
            var m = CompositeMat(g);
            if (m != null) m.SetFloat("_CompositeGamma", v);
            s_gammaSet = v;
        }

        // ---------------------------------------------------------------- capture core
        sealed class Shot
        {
            public string id, path; public int w, h;
            public long lit; public double ms; public double meanR, meanG, meanB, meanA;
            public Vector3 camPos; public Quaternion camRot;
        }

        /// <summary>Renders one frame of the static room. Warm-up frame always discarded (D6).</summary>
        static Shot Render(Camera cam, int w, int h, string relPath, int superSample = 1)
        {
            int rw = w * superSample, rh = h * superSample;
            var rt = new RenderTexture(rw, rh, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_64_CaptureRT" };
            rt.Create();
            var prevT = cam.targetTexture; var prevAspect = cam.aspect;
            cam.targetTexture = rt; cam.aspect = w / (float)h;

            cam.Render();                       // warm-up, discarded
            var sw = System.Diagnostics.Stopwatch.StartNew();
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rw, rh, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, rw, rh), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            sw.Stop();

            if (superSample > 1) { var d = Downsample(tex, w, h); UnityEngine.Object.DestroyImmediate(tex); tex = d; }

            var px = tex.GetPixels32();
            long lit = 0; double sr = 0, sg = 0, sb = 0, sa = 0;
            for (int i = 0; i < px.Length; i++)
            {
                if (px[i].r > 8 || px[i].g > 8 || px[i].b > 8) lit++;
                sr += px[i].r; sg += px[i].g; sb += px[i].b; sa += px[i].a;
            }
            var n = Math.Max(1, px.Length);
            var png = tex.EncodeToPNG();
            Directory.CreateDirectory(Path.GetDirectoryName(Proj(relPath)));
            File.WriteAllBytes(Proj(relPath), png);

            var s = new Shot
            {
                id = Path.GetFileNameWithoutExtension(relPath), path = relPath, w = w, h = h,
                lit = lit, ms = sw.Elapsed.TotalMilliseconds,
                meanR = sr / n, meanG = sg / n, meanB = sb / n, meanA = sa / n,
                camPos = cam.transform.position, camRot = cam.transform.rotation
            };

            cam.targetTexture = prevT; cam.aspect = prevAspect;
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            return s;
        }

        static Texture2D Downsample(Texture2D src, int w, int h)
        {
            var dst = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            var sp = src.GetPixels32(); var dp = new Color32[w * h];
            int f = src.width / w;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0, c = 0;
                    for (int yy = 0; yy < f; yy++)
                        for (int xx = 0; xx < f; xx++)
                        {
                            var p = sp[(y * f + yy) * src.width + x * f + xx];
                            r += p.r; g += p.g; b += p.b; a += p.a; c++;
                        }
                    dp[y * w + x] = new Color32((byte)(r / c), (byte)(g / c), (byte)(b / c), (byte)(a / c));
                }
            dst.SetPixels32(dp); dst.Apply(false, false);
            return dst;
        }

        static void PoseCamera(Camera cam, int view, GaussianSplatAsset a)
        {
            ViewPose(view, a, out var pos, out var look);
            cam.transform.position = pos;
            cam.transform.rotation = Quaternion.LookRotation((look - pos).normalized, Vector3.up);
        }

        static string ShotsJson(List<Shot> shots)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < shots.Count; i++)
            {
                if (i > 0) sb.Append(",");
                var s = shots[i];
                sb.Append("{\"id\":" + J(s.id) + ",\"path\":" + J(s.path) + ",\"size\":\"" + s.w + "x" + s.h + "\"");
                sb.Append(",\"lit\":" + s.lit + ",\"renderMs\":" + F(s.ms, 2));
                sb.Append(",\"meanRGB\":[" + F(s.meanR, 3) + "," + F(s.meanG, 3) + "," + F(s.meanB, 3) + "],\"meanA\":" + F(s.meanA, 3));
                sb.Append(",\"camPos\":[" + F(s.camPos.x, 4) + "," + F(s.camPos.y, 4) + "," + F(s.camPos.z, 4) + "]");
                sb.Append(",\"camRot\":[" + F(s.camRot.x, 5) + "," + F(s.camRot.y, 5) + "," + F(s.camRot.z, 5) + "," + F(s.camRot.w, 5) + "]}");
            }
            return sb.Append("]").ToString();
        }

        // ================================================================ Preflight
        public static string Preflight()
        {
            var o = O("preflight"); o.running = true; Phase(o, "checking");
            try
            {
                EnsureDir(Logs); EnsureDir(Caps); EnsureDir(Metrics); EnsureDir(Reports);
                foreach (var v in new[] { "unity_baseline", "gamma", "sort", "covariance", "splat_scale", "web" }) EnsureDir(Caps + "/" + v);
                EditorSceneManager.SaveOpenScenes();

                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var urp = (QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline : GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
                var sb = new StringBuilder("{");
                sb.Append("\"ok\":true,\"unity\":" + J(Application.unityVersion) + ",\"api\":" + J(SystemInfo.graphicsDeviceType.ToString()));
                sb.Append(",\"gpu\":" + J(SystemInfo.graphicsDeviceName) + ",\"vramMB\":" + SystemInfo.graphicsMemorySize);
                sb.Append(",\"colorSpace\":" + J(QualitySettings.activeColorSpace.ToString()));
                sb.Append(",\"roomAsset\":" + (a == null ? "null" : J(RoomAsset)));
                sb.Append(",\"roomSplats\":" + (a == null ? -1 : a.splatCount));
                sb.Append(",\"roomShFormat\":" + J(a == null ? "?" : a.shFormat.ToString()));
                sb.Append(",\"robustBoxLoaded\":" + (LoadRobustBox() ? "true" : "false"));
                sb.Append(",\"boxMin\":[" + F(s_rmn.x, 4) + "," + F(s_rmn.y, 4) + "," + F(s_rmn.z, 4) + "]");
                sb.Append(",\"boxMax\":[" + F(s_rmx.x, 4) + "," + F(s_rmx.y, 4) + "," + F(s_rmx.z, 4) + "]");
                if (urp != null)
                {
                    sb.Append(",\"urp\":" + J(urp.name));
                    sb.Append(",\"renderScale\":" + F(urp.renderScale, 4));
                    sb.Append(",\"msaa\":" + urp.msaaSampleCount);
                    sb.Append(",\"supportsHDR\":" + (urp.supportsHDR ? "true" : "false"));
                }
                // shader capability probes:
                var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute");
                sb.Append(",\"splatUtilities\":" + (cs != null ? "true" : "false"));
                var comp = Shader.Find("Hidden/Gaussian Splatting/Composite");
                sb.Append(",\"compositeShaderFound\":" + (comp != null ? "true" : "false"));
                sb.Append(",\"lowpassUniformInShader\":" + (comp != null && comp.FindPropertyIndex("_Lowpass") >= 0 ? "true" : "false"));
                sb.Append(",\"msaaNote\":" + J("URP MSAA is " + (urp != null ? urp.msaaSampleCount.ToString() : "?") + "x but BOTH gaussian features hard-code rtDesc.msaaSamples = 1, so MSAA never touches the gaussian layer; supersampling is the only effective AA for splats"));
                sb.Append("}");
                var text = sb.ToString();
                WriteText(Logs + "/preflight.json", text);
                Done(o, a != null, text, a == null ? "room asset missing" : "preflight ok");
                return text;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(o, false, j, e.Message); return j; }
        }

        // ================================================================ scene (3-pass, D5/D6-safe)
        static Op s_buildOp; static int s_tick; static bool s_skelSaved;

        [MenuItem("AB16 Phase 64/01 Build static quality scene")]
        public static string BuildQualityScene()
        {
            var o = O("build_scene"); o.running = true; o.t0 = DateTime.UtcNow; Phase(o, "pass1");
            try
            {
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                if (a == null) { var e = "{\"ok\":false,\"error\":\"room asset missing\"}"; Done(o, false, e, "room asset missing"); return e; }
                EnsureDir(SceneFolder);
                if (!AssetDatabase.IsValidFolder("Assets/AB16_Phase64")) AssetDatabase.CreateFolder("Assets", "AB16_Phase64");
                if (!AssetDatabase.IsValidFolder(SceneFolder)) AssetDatabase.CreateFolder("Assets/AB16_Phase64", "Scenes");

                var sc = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var root = new GameObject("AtlasDormRoot");
                root.transform.position = Vector3.zero; root.transform.rotation = Quaternion.identity; root.transform.localScale = Vector3.one;
                root.AddComponent<GaussianSplatRenderer>();

                var camGo = new GameObject("QualityCam");
                var cam = camGo.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.nearClipPlane = 0.05f; cam.farClipPlane = 100f;
                cam.allowHDR = false; cam.allowMSAA = false; cam.useOcclusionCulling = false;
                cam.depthTextureMode = DepthTextureMode.None;
                PoseCamera(cam, 0, a);
                camGo.tag = "MainCamera";

                EditorSceneManager.MarkSceneDirty(sc);
                s_skelSaved = EditorSceneManager.SaveScene(sc, ScenePath);
                s_buildOp = o; s_tick = 0;
                Phase(o, "pass2_pending", "skeleton saved");
                EditorApplication.update -= BuildTick; EditorApplication.update += BuildTick;
                return "{\"ok\":true,\"started\":true,\"op\":\"build_scene\",\"status\":" + J(Logs + "/build_scene.status.json") + "}";
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(o, false, j, e.Message); return j; }
        }

        static void BuildTick()
        {
            if (s_tick++ < 2) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= BuildTick;
            var o = s_buildOp;
            try
            {
                // Pass 2: reopen so the component is a persisted scene object, then bind (D5).
                var sc = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var go = GameObject.Find("AtlasDormRoot");
                var g = go.GetComponent<GaussianSplatRenderer>();
                ConfigureStatic(g, a);
                g.Update();
                bool valid = g.HasValidAsset && g.HasValidRenderSetup;
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();
                PoseCamera(cam, 0, a);
                EditorSceneManager.MarkSceneDirty(sc);
                bool saved = EditorSceneManager.SaveScene(sc, ScenePath);
                var json = "{\"ok\":true,\"scene\":" + J(ScenePath) + ",\"validAsset\":" + (g.HasValidAsset?"true":"false")
                         + ",\"validSetup\":" + (g.HasValidRenderSetup?"true":"false") + ",\"saved\":" + (saved?"true":"false")
                         + ",\"splats\":" + g.splatCount + ",\"skelSaved\":" + (s_skelSaved?"true":"false") + "}";
                WriteText(Logs + "/build_scene.json", json);
                Done(o, valid && saved, json, valid && saved ? "static quality scene ready" : "bind failed");
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(o, false, j, e.Message); }
        }

        static void ConfigureStatic(GaussianSplatRenderer g, GaussianSplatAsset a)
        {
            g.m_Asset = a;
            g.m_ShaderSplats = Shader.Find("Gaussian Splatting/Render Splats");
            g.m_ShaderComposite = Shader.Find("Hidden/Gaussian Splatting/Composite");
            g.m_ShaderDebugPoints = Shader.Find("Gaussian Splatting/Debug/Render Points");
            g.m_ShaderDebugBoxes = Shader.Find("Gaussian Splatting/Debug/Render Boxes");
            g.m_CSSplatUtilities = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute");
            g.m_SplatScale = 1f; g.m_OpacityScale = 1f; g.m_SHOrder = 3; g.m_RenderOrder = 0; g.m_SortNthFrame = 1;
            EditorUtility.SetDirty(g);
        }

        public static string OpenQualityScene()
        {
            if (EditorSceneManager.GetActiveScene().path != ScenePath)
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var g = SceneRenderer();
            if (g == null) return "{\"ok\":false,\"error\":\"AtlasDormRoot missing — run BuildQualityScene\"}";
            g.Update();
            return "{\"ok\":true,\"validAsset\":" + (g.HasValidAsset?"true":"false") + ",\"splats\":" + g.splatCount
                 + ",\"gamma\":" + F(GetCompositeGamma(g), 3) + "}";
        }

        // ================================================================ CaptureBaseline
        [MenuItem("AB16 Phase 64/02 Capture baseline")]
        public static string CaptureBaseline()
        {
            var op = O("capture_baseline"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "rendering");
            try
            {
                var r = OpenQualityScene();
                if (r.Contains("\"ok\":false")) { Done(op, false, r, "scene not ready"); return r; }
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var g = SceneRenderer();
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();
                var shots = new List<Shot>();
                float gamma = GetCompositeGamma(g);

                foreach (var res in new[] { (1280, 720), (1920, 1080) })
                    for (int v = 0; v < ViewNames.Length; v++)
                    {
                        PoseCamera(cam, v, a);
                        var rel = Caps + "/unity_baseline/" + ViewNames[v] + "_" + res.Item1 + "x" + res.Item2 + ".png";
                        shots.Add(Render(cam, res.Item1, res.Item2, rel));
                    }

                var json = "{\"ok\":true,\"scene\":" + J(ScenePath) + ",\"compositeGamma\":" + F(gamma, 4)
                         + ",\"splatScale\":" + F(g.m_SplatScale, 3) + ",\"opacityScale\":" + F(g.m_OpacityScale, 3)
                         + ",\"shOrder\":" + g.m_SHOrder + ",\"shots\":" + ShotsJson(shots) + "}";
                WriteText(Logs + "/capture_baseline.json", json);
                Done(op, true, json, "baseline captured: " + shots.Count + " shots, gamma=" + F(gamma, 3));
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        // ================================================================ Q2 gamma A/B
        [MenuItem("AB16 Phase 64/03 Run gamma A/B")]
        public static string RunGammaAB()
        {
            var op = O("gamma_ab"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "rendering");
            try
            {
                var r = OpenQualityScene();
                if (r.Contains("\"ok\":false")) { Done(op, false, r, "scene not ready"); return r; }
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var g = SceneRenderer();
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();
                var shots = new List<Shot>();
                float original = GetCompositeGamma(g);

                var bgs = new (string id, Color c)[] {
                    ("black", Color.black), ("gray18", new Color(0.18f,0.18f,0.18f,1f)), ("white", Color.white)
                };

                foreach (var gamma in new[] { 0f, 1f })
                    for (int v = 0; v < ViewNames.Length; v++)
                    {
                        SetCompositeGamma(g, gamma);
                        PoseCamera(cam, v, a);
                        var rel = Caps + "/gamma/g" + (int)gamma + "_" + ViewNames[v] + "_1280x720.png";
                        var s = Render(cam, 1280, 720, rel);
                        s.id = "g" + (int)gamma + "_" + ViewNames[v];
                        shots.Add(s);
                    }

                // background test on view 0: a translucent-edge / alpha behaviour probe
                SetCompositeGamma(g, 0f);
                foreach (var bg in bgs)
                {
                    cam.backgroundColor = bg.c;
                    PoseCamera(cam, 0, a);
                    var s = Render(cam, 1280, 720, Caps + "/gamma/bg_" + bg.id + "_g0_1280x720.png");
                    s.id = "bg_" + bg.id + "_g0"; shots.Add(s);
                    SetCompositeGamma(g, 1f);
                    var s1 = Render(cam, 1280, 720, Caps + "/gamma/bg_" + bg.id + "_g1_1280x720.png");
                    s1.id = "bg_" + bg.id + "_g1"; shots.Add(s1);
                    SetCompositeGamma(g, 0f);
                }
                cam.backgroundColor = Color.black;

                SetCompositeGamma(g, original);   // restore

                var json = "{\"ok\":true,\"originalGamma\":" + F(original, 4) + ",\"restored\":true,\"shots\":" + ShotsJson(shots) + "}";
                WriteText(Logs + "/gamma_ab.json", json);
                Done(op, true, json, "gamma A/B done (" + shots.Count + " shots)");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        // ================================================================ Q5 splat scale / opacity
        [MenuItem("AB16 Phase 64/04 Run splat scale A/B")]
        public static string RunSplatScaleAB()
        {
            var op = O("splat_scale_ab"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "rendering");
            try
            {
                var r = OpenQualityScene();
                if (r.Contains("\"ok\":false")) { Done(op, false, r, "scene not ready"); return r; }
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var g = SceneRenderer();
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();
                var shots = new List<Shot>();
                float s0 = g.m_SplatScale, o0 = g.m_OpacityScale;

                // scale varies alone
                foreach (var sc in new[] { 0.85f, 1.00f, 1.15f })
                {
                    g.m_SplatScale = sc; g.m_OpacityScale = o0;
                    for (int v = 0; v < 2; v++)
                    {
                        PoseCamera(cam, v, a);
                        var s = Render(cam, 1280, 720, Caps + "/splat_scale/scale_" + sc.ToString("F2", CI) + "_" + ViewNames[v] + ".png");
                        s.id = "scale_" + sc.ToString("F2", CI) + "_" + ViewNames[v]; shots.Add(s);
                    }
                }
                // opacity varies alone
                foreach (var oc in new[] { 0.85f, 1.00f, 1.15f })
                {
                    g.m_SplatScale = s0; g.m_OpacityScale = oc;
                    for (int v = 0; v < 2; v++)
                    {
                        PoseCamera(cam, v, a);
                        var s = Render(cam, 1280, 720, Caps + "/splat_scale/opacity_" + oc.ToString("F2", CI) + "_" + ViewNames[v] + ".png");
                        s.id = "opacity_" + oc.ToString("F2", CI) + "_" + ViewNames[v]; shots.Add(s);
                    }
                }
                g.m_SplatScale = s0; g.m_OpacityScale = o0;    // restore

                var json = "{\"ok\":true,\"restoredSplatScale\":" + F(s0, 3) + ",\"restoredOpacityScale\":" + F(o0, 3) + ",\"shots\":" + ShotsJson(shots) + "}";
                WriteText(Logs + "/splat_scale_ab.json", json);
                Done(op, true, json, "splat scale/opacity A/B done");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        // ================================================================ Q4 supersampling (the only available AA for gaussians)
        [MenuItem("AB16 Phase 64/05 Run covariance/AA A/B")]
        public static string RunCovarianceAB()
        {
            var op = O("covariance_ab"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "rendering");
            try
            {
                var src = OpenQualityScene();
                if (src.Contains("\"ok\":false")) { Done(op, false, src, "scene not ready"); return src; }
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();
                var shots = new List<Shot>();

                // No covariance lowpass uniform exists in this fork (verified in Preflight:
                // lowpassUniformInShader == false). The only mechanism that changes gaussian
                // screen-space filtering without touching the data is supersampling, which is
                // also what "antialiasing compensation" amounts to in web splat viewers.
                foreach (var ss in new[] { 1, 2 })
                    for (int v = 0; v < ViewNames.Length; v++)
                    {
                        PoseCamera(cam, v, a);
                        var s = Render(cam, 1280, 720, Caps + "/covariance/ss" + ss + "x_" + ViewNames[v] + "_1280x720.png", ss);
                        s.id = "ss" + ss + "x_" + ViewNames[v]; shots.Add(s);
                    }

                var json = "{\"ok\":true,\"lowpassUniformAvailable\":false,\"note\":\"fork exposes no covariance lowpass; supersampling measured instead\",\"shots\":" + ShotsJson(shots) + "}";
                WriteText(Logs + "/covariance_ab.json", json);
                Done(op, true, json, "supersampling A/B done");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        // ================================================================ Q3 sort (code-level, not measured)
        [MenuItem("AB16 Phase 64/06 Analyse sorting")]
        public static string RunSortAB()
        {
            var op = O("sort_ab"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "analysing");
            try
            {
                var json = new StringBuilder("{");
                json.Append("\"ok\":true,\"measured\":false");
                json.Append(",\"why_not_measured\":" + J("the static sort distance is produced inside SplatUtilities.compute (CalcDistances kernel) from the camera Z axis; there is no exposed sort-mode switch, so an A/B requires a compute-shader variant. Per the task rules no 4D sorting code was touched and no package file was modified, so this stays a code-level finding."));
                // gather the evidence
                var csPath = "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/SplatUtilities.compute";
                var full = Proj(csPath);
                string calcLine = "not found", fwdLine = "not found";
                if (File.Exists(full))
                {
                    var lines = File.ReadAllLines(full);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        var t = lines[i];
                        if (t.Contains("CSSort") || t.Contains("CalcDistances"))
                        {
                            for (int k = i; k < Math.Min(i + 40, lines.Length); k++)
                                if (lines[k].Contains("splatOrder") || lines[k].Contains("dist") && lines[k].Contains("="))
                                { calcLine = "L" + (k + 1) + ": " + lines[k].Trim(); break; }
                            if (calcLine != "not found") break;
                        }
                    }
                    var hlsl = Proj("Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/GaussianSplatting.hlsl");
                    if (File.Exists(hlsl))
                    {
                        var hl = File.ReadAllLines(hlsl);
                        for (int i = 0; i < hl.Length; i++) if (hl[i].Contains("worldToCamMatrix") || hl[i].Contains("centerViewPos =")) { fwdLine = "L" + (i + 1) + ": " + hl[i].Trim(); break; }
                    }
                }
                json.Append(",\"computeFile\":" + J(csPath));
                json.Append(",\"sortContract\":\"camera-space Z (view-space distance), sorted front-to-back by the GPU radix sort\"");
                json.Append(",\"evidence\":" + J(calcLine));
                json.Append(",\"sortNthFrame\":1");
                json.Append(",\"determinism\":" + J("MEASURED in Phase 6.3: repeated captures of the same pose are byte-identical, so the sort is deterministic for a fixed camera"));
                json.Append(",\"proposed\":" + J("a radial-distance variant of the CalcDistances kernel would reduce edge-of-frame popping when the camera rotates, at the cost of a separate compute shader variant and extra VRAM for a second sort key"));
                json.Append("}");
                var text = json.ToString();
                WriteText(Logs + "/sort_ab.json", text);
                Done(op, true, text, "sorting analysed (not measured — no sort-mode switch)");
                return text;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        // ================================================================ CompareImages (PSNR + SSIM)
        [MenuItem("AB16 Phase 64/07 Compare images")]
        public static string CompareImages()
        {
            var op = O("compare"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "comparing");
            try
            {
                EnsureDir(Metrics);
                var rows = new List<string>();
                rows.Add("group,view,image_a,image_b,width,height,psnr_db,ssim,mean_abs_diff,changed_pixels_pct");

                void Pair(string group, string view, string aRel, string bRel)
                {
                    var a = Load(aRel); var b = Load(bRel);
                    if (a == null || b == null) { rows.Add(group + "," + view + "," + aRel + "," + bRel + ",,,,,,"); return; }
                    if (a.width != b.width || a.height != b.height) { rows.Add(group + "," + view + "," + aRel + "," + bRel + "," + a.width + "x" + a.height + "/" + b.width + "x" + b.height + ",,,,,size_mismatch"); return; }
                    var pa = a.GetPixels32(); var pb = b.GetPixels32();
                    double se = 0, ae = 0; long changed = 0; int n = pa.Length * 3;
                    for (int i = 0; i < pa.Length; i++)
                    {
                        int dr = pa[i].r - pb[i].r, dg = pa[i].g - pb[i].g, db = pa[i].b - pb[i].b;
                        se += dr * dr + dg * dg + db * db;
                        ae += Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db);
                        if (Math.Abs(dr) > 2 || Math.Abs(dg) > 2 || Math.Abs(db) > 2) changed++;
                    }
                    double mse = se / n;
                    double psnr = mse <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
                    double ssim = Ssim(pa, pb, a.width, a.height);
                    rows.Add(string.Join(",", new[] { group, view, aRel, bRel, a.width + "x" + a.height,
                        F(psnr, 3), F(ssim, 5), F(ae / n, 4), F(100.0 * changed / pa.Length, 3) }));
                    UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b);
                }

                // gamma 0 vs 1
                foreach (var v in ViewNames)
                    Pair("gamma", v, Caps + "/gamma/g0_" + v + "_1280x720.png", Caps + "/gamma/g1_" + v + "_1280x720.png");
                // background probes (gamma 0 vs 1)
                foreach (var bg in new[] { "black", "gray18", "white" })
                    Pair("gamma_bg", bg, Caps + "/gamma/bg_" + bg + "_g0_1280x720.png", Caps + "/gamma/bg_" + bg + "_g1_1280x720.png");
                // resolution
                foreach (var v in ViewNames)
                    Pair("resolution", v, Caps + "/unity_baseline/" + v + "_1280x720.png", Caps + "/unity_baseline/" + v + "_1920x1080.png");
                // supersampling
                foreach (var v in ViewNames)
                    Pair("supersample", v, Caps + "/covariance/ss1x_" + v + "_1280x720.png", Caps + "/covariance/ss2x_" + v + "_1280x720.png");
                // splat scale vs reference
                foreach (var v in new[] { ViewNames[0], ViewNames[1] })
                {
                    Pair("splat_scale", v, Caps + "/splat_scale/scale_1.00_" + v + ".png", Caps + "/splat_scale/scale_0.85_" + v + ".png");
                    Pair("splat_scale", v, Caps + "/splat_scale/scale_1.00_" + v + ".png", Caps + "/splat_scale/scale_1.15_" + v + ".png");
                    Pair("opacity", v, Caps + "/splat_scale/opacity_1.00_" + v + ".png", Caps + "/splat_scale/opacity_0.85_" + v + ".png");
                    Pair("opacity", v, Caps + "/splat_scale/opacity_1.00_" + v + ".png", Caps + "/splat_scale/opacity_1.15_" + v + ".png");
                }

                File.WriteAllText(Proj(Metrics + "/image_comparison.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"csv\":" + J(Metrics + "/image_comparison.csv") + ",\"rows\":" + (rows.Count - 1)
                         + ",\"note\":" + J("PSNR/SSIM computed between Unity variants only. LPIPS not available (no ML runtime). No Web reference image exists in this run, so no PSNR against a web renderer is claimed.") + "}";
                WriteText(Logs + "/compare.json", json);
                Done(op, true, json, "image comparison done: " + (rows.Count - 1) + " pairs");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        static Texture2D Load(string rel)
        {
            var p = Proj(rel);
            if (!File.Exists(p)) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            if (!t.LoadImage(File.ReadAllBytes(p))) { UnityEngine.Object.DestroyImmediate(t); return null; }
            return t;
        }

        static double Ssim(Color32[] a, Color32[] b, int w, int h)
        {
            // windowed SSIM on luma, 8x8 windows, standard constants
            const double C1 = 6.5025, C2 = 58.5225;
            int win = 8, nwx = 0; double acc = 0;
            for (int y0 = 0; y0 + win <= h; y0 += win)
                for (int x0 = 0; x0 + win <= w; x0 += win)
                {
                    double ma = 0, mb = 0, va = 0, vb = 0, cov = 0;
                    int n = win * win;
                    var la = new double[n]; var lb = new double[n]; int k = 0;
                    for (int y = 0; y < win; y++)
                        for (int x = 0; x < win; x++)
                        {
                            var pa = a[(y0 + y) * w + x0 + x]; var pb = b[(y0 + y) * w + x0 + x];
                            la[k] = 0.299 * pa.r + 0.587 * pa.g + 0.114 * pa.b;
                            lb[k] = 0.299 * pb.r + 0.587 * pb.g + 0.114 * pb.b;
                            ma += la[k]; mb += lb[k]; k++;
                        }
                    ma /= n; mb /= n;
                    for (int i = 0; i < n; i++) { var da = la[i] - ma; var db = lb[i] - mb; va += da * da; vb += db * db; cov += da * db; }
                    va /= (n - 1); vb /= (n - 1); cov /= (n - 1);
                    acc += ((2 * ma * mb + C1) * (2 * cov + C2)) / ((ma * ma + mb * mb + C1) * (va + vb + C2));
                    nwx++;
                }
            return nwx == 0 ? 0 : acc / nwx;
        }

        // ================================================================ ProfileVariants
        [MenuItem("AB16 Phase 64/08 Profile variants")]
        public static string ProfileVariants()
        {
            var op = O("profile_variants"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "measuring");
            try
            {
                var r = OpenQualityScene();
                if (r.Contains("\"ok\":false")) { Done(op, false, r, "scene not ready"); return r; }
                var a = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(RoomAsset);
                var g = SceneRenderer();
                var cam = GameObject.Find("QualityCam").GetComponent<Camera>();
                const int WARM = 20, N = 90;
                var rows = new List<string>(); rows.Add("variant,resolution,sync_ms_p50,sync_ms_p95,sync_ms_p99,sync_ms_avg");
                var summary = new List<string>();
                float gamma0 = GetCompositeGamma(g), s0 = g.m_SplatScale, o0 = g.m_OpacityScale;

                void Measure(string variant, int w, int h, int ss)
                {
                    var times = new List<double>(N);
                    int rw = w * ss, rh = h * ss;
                    var rt = new RenderTexture(rw, rh, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); rt.Create();
                    var pt = cam.targetTexture; var pa = cam.aspect;
                    cam.targetTexture = rt; cam.aspect = w / (float)h;
                    var tex = new Texture2D(rw, rh, TextureFormat.RGBA32, false, false);
                    for (int i = 0; i < WARM + N; i++)
                    {
                        cam.Render();
                        if (i < WARM) continue;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        cam.Render();
                        var prevA = RenderTexture.active; RenderTexture.active = rt;
                        tex.ReadPixels(new Rect(0, 0, rw, rh), 0, 0);   // sync-inclusive (labelled)
                        tex.Apply(); RenderTexture.active = prevA;
                        sw.Stop();
                        times.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    cam.targetTexture = pt; cam.aspect = pa;
                    UnityEngine.Object.DestroyImmediate(tex); rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
                    times.Sort();
                    double P(double q) => times[Mathf.Clamp((int)Math.Round(q * (times.Count - 1)), 0, times.Count - 1)];
                    rows.Add(variant + "," + w + "x" + h + "," + F(P(0.5), 3) + "," + F(P(0.95), 3) + "," + F(P(0.99), 3) + "," + F(times.Average(), 3));
                    summary.Add("{\"variant\":" + J(variant) + ",\"resolution\":\"" + w + "x" + h + "\",\"frames\":" + times.Count
                              + ",\"syncMsP50\":" + F(P(0.5), 3) + ",\"syncMsP95\":" + F(P(0.95), 3) + ",\"syncMsP99\":" + F(P(0.99), 3)
                              + ",\"syncMsAvg\":" + F(times.Average(), 3) + "}");
                }

                PoseCamera(cam, 0, a);
                SetCompositeGamma(g, 0f); g.m_SplatScale = 1f; g.m_OpacityScale = 1f;
                Measure("baseline_1280x720_gamma0", 1280, 720, 1);
                Measure("baseline_1920x1080_gamma0", 1920, 1080, 1);
                Measure("supersample_2x_1280x720", 1280, 720, 2);
                SetCompositeGamma(g, 1f);
                Measure("gamma1_1280x720", 1280, 720, 1);
                g.m_SplatScale = 1.15f; g.m_OpacityScale = 1f;
                Measure("splatScale_1.15_1280x720", 1280, 720, 1);
                g.m_SplatScale = 1f; g.m_OpacityScale = 0.85f;
                Measure("opacity_0.85_1280x720", 1280, 720, 1);

                // restore
                g.m_SplatScale = s0; g.m_OpacityScale = o0; SetCompositeGamma(g, gamma0);

                File.WriteAllText(Proj(Metrics + "/performance_matrix.csv"), string.Join("\n", rows) + "\n", new UTF8Encoding(false));
                var json = "{\"ok\":true,\"regime\":\"SYNC-inclusive upper bound (one ReadPixels inside the measured span); NOT a pure GPU counter\","
                         + "\"warmup\":" + WARM + ",\"measured\":" + N + ",\"csv\":" + J(Metrics + "/performance_matrix.csv")
                         + ",\"variants\":[" + string.Join(",", summary) + "]}";
                WriteText(Logs + "/profile_variants.json", json);
                WriteText(Metrics + "/performance_matrix.json", json);
                Done(op, true, json, "variant profiling done");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }

        // ================================================================ ExportReport
        [MenuItem("AB16 Phase 64/09 Export bundle")]
        public static string ExportReport()
        {
            var op = O("export"); op.running = true; op.t0 = DateTime.UtcNow; Phase(op, "bundling");
            try
            {
                EnsureDir(Reports); EnsureDir(Metrics);
                var sb = new StringBuilder("{\"ok\":true");
                foreach (var f in Directory.GetFiles(Proj(Logs), "*.json").OrderBy(x => x))
                    sb.Append("," + J(Path.GetFileNameWithoutExtension(f)) + ":" + File.ReadAllText(f));
                sb.Append("}");
                WriteText(Logs + "/AB16_Phase64_BUNDLE.json", sb.ToString());

                var man = new StringBuilder("path,bytes\n");
                foreach (var dir in new[] { Caps, Metrics, Logs, Reports, Work })
                {
                    var full = Proj(dir);
                    if (!Directory.Exists(full)) continue;
                    foreach (var f in Directory.GetFiles(full, "*", SearchOption.AllDirectories).OrderBy(x => x))
                        man.AppendLine(f.Substring(Proj(".").Length + 1).Replace('\\', '/') + "," + new FileInfo(f).Length);
                }
                File.WriteAllText(Proj(Metrics + "/DELIVERABLE_MANIFEST.csv"), man.ToString(), new UTF8Encoding(false));
                var json = "{\"ok\":true,\"bundle\":" + J(Logs + "/AB16_Phase64_BUNDLE.json") + ",\"manifest\":" + J(Metrics + "/DELIVERABLE_MANIFEST.csv") + "}";
                Done(op, true, json, "export done");
                return json;
            }
            catch (Exception e) { var j = "{\"ok\":false,\"error\":" + J(e.ToString()) + "}"; Done(op, false, j, e.Message); return j; }
        }
    }
}
