// AB16 Phase 7.2 — 3DGS/4DGS mixed occlusion measurement harness.
//
// PURPOSE
//   Prove, by measurement, why the Game View (camera rendering straight into the
//   backbuffer) loses 3DGS<->4DGS occlusion while the Scene View / RenderTexture
//   path keeps it, and later verify a minimal fix against a fixed occlusion matrix.
//
// DESIGN CONSTRAINTS
//   * Read-only with respect to the production assets/scenes: this tool only
//     reads state and writes PNG/JSON under AB16_Phase72_Work/.
//   * No change to the protected baselines (D3 composite fix, D8 static flip fix,
//     F2 default-off AA switch).
//   * The A/B is a *single camera, single renderer, single pose, single frozen
//     4D time*; the only variable is the render destination:
//        - RenderTexture (targetTexture != null)  => URP isActiveTargetBackBuffer = false
//        - backbuffer    (targetTexture == null)  => URP isActiveTargetBackBuffer = true
//     which is exactly the SceneView-vs-GameView distinction.
//
// The back-buffer capture cannot be synchronous (it needs one editor frame), so it
// is split: AB_Begin() renders the RT half and *requests* the backbuffer capture,
// AB_End() (a later eval call, after a frame has been produced) collects it and
// computes the difference.

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace AB16Phase72
{
    public static class Tools
    {
        public const string WorkRoot = "AB16_Phase72_Work";
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------ plumbing

        static string Abs(string rel) => Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), rel));

        static void EnsureDir(string rel)
        {
            var d = Path.GetDirectoryName(Abs(rel));
            if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
        }

        static void WriteText(string rel, string text)
        {
            EnsureDir(rel);
            File.WriteAllText(Abs(rel), text, new UTF8Encoding(false));
        }

        static string J(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CI));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        static string F(double v, string fmt = "F6") => v.ToString(fmt, CI);

        // ------------------------------------------------------------------ scene access

        public static Camera Cam
        {
            get
            {
                var c = Camera.main;
                if (c != null && c.cameraType == CameraType.Game) return c;
                foreach (var x in Camera.allCameras)
                    if (x.cameraType == CameraType.Game) return x;
                return c;
            }
        }

        // These resolve INACTIVE objects too: the occlusion matrix toggles the two roots off, and a lookup that
        // excluded inactive objects could never switch them back on (it silently returned null mid-matrix).
        static GaussianSplatRenderer s_Room;
        static Gaussian4DSplatRenderer s_Actor;
        static AB16Phase6.AB16EndpointPlayer s_Player;

        static T FindSceneObject<T>() where T : UnityEngine.Object
        {
            foreach (var o in UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var c = o as Component;
                if (c != null && c.gameObject.scene.IsValid()) return o;
            }
            return null;
        }

        public static GaussianSplatRenderer Room
        {
            get { if (s_Room == null) s_Room = FindSceneObject<GaussianSplatRenderer>(); return s_Room; }
        }

        public static Gaussian4DSplatRenderer Actor
        {
            get { if (s_Actor == null) s_Actor = FindSceneObject<Gaussian4DSplatRenderer>(); return s_Actor; }
        }

        public static AB16Phase6.AB16EndpointPlayer Player
        {
            get { if (s_Player == null) s_Player = FindSceneObject<AB16Phase6.AB16EndpointPlayer>(); return s_Player; }
        }

        // ------------------------------------------------------------------ occlusion matrix primitives

        /// <summary>Moves the 4D actor (in memory only — never saved to the scene).</summary>
        public static string SetActorPos(float x, float y, float z)
        {
            var a = Actor;
            if (a == null) return "{\"error\":\"no 4D renderer\"}";
            a.transform.position = new Vector3(x, y, z);
            return "{\"actorPos\":[" + F(x) + "," + F(y) + "," + F(z) + "]}";
        }

        public static string ActorPos()
        {
            var a = Actor;
            if (a == null) return "{\"error\":\"no 4D renderer\"}";
            var p = a.transform.position;
            return "{\"actorPos\":[" + F(p.x) + "," + F(p.y) + "," + F(p.z) + "]}";
        }

        static GameObject s_Occluder;

        /// <summary>Creates/destroys a plain opaque URP/Lit box used as a known-depth occluder (O3/O4). Marked
        /// DontSave so it can never be written into the scene asset.</summary>
        public static string MeshOccluder(bool create, float x, float y, float z, float sx, float sy, float sz,
                                          float ex = 0f, float ey = 0f, float ez = 0f)
        {
            if (s_Occluder != null) { UnityEngine.Object.DestroyImmediate(s_Occluder); s_Occluder = null; }
            if (!create) return "{\"occluder\":\"none\"}";
            s_Occluder = GameObject.CreatePrimitive(PrimitiveType.Cube);
            s_Occluder.name = "AB16_P72_Occluder";
            s_Occluder.hideFlags = HideFlags.DontSave;
            s_Occluder.transform.position = new Vector3(x, y, z);
            s_Occluder.transform.rotation = Quaternion.Euler(ex, ey, ez);
            s_Occluder.transform.localScale = new Vector3(sx, sy, sz);
            var mr = s_Occluder.GetComponent<MeshRenderer>();
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh != null) mr.sharedMaterial = new Material(sh) { name = "AB16_P72_OccluderMat", hideFlags = HideFlags.DontSave };
            return "{\"occluder\":\"cube\",\"pos\":[" + F(x) + "," + F(y) + "," + F(z) + "],\"scale\":[" + F(sx) + "," + F(sy) + "," + F(sz) + "],\"euler\":[" + F(ex) + "," + F(ey) + "," + F(ez) + "]}";
        }

        /// <summary>
        /// Frame-time probe with the SAME method for both modes: renders <paramref name="frames"/> frames into a
        /// RenderTexture and reports the median wall time per frame. No ReadPixels, so the number is not a GPU
        /// timestamp — it is a relative, same-method comparison only (labelled as such in the report).
        /// </summary>
        public static string BenchmarkFrames(int frames, int w, int h, string tag)
        {
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no camera\"}";
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AB16_72_BenchRT" };
            rt.Create();
            var prevTarget = cam.targetTexture; var prevAspect = cam.aspect;
            cam.targetTexture = rt; cam.aspect = w / (float)h;
            cam.Render();   // warm-up
            var samples = new List<double>(frames);
            var sw = new System.Diagnostics.Stopwatch();
            for (int i = 0; i < frames; i++)
            {
                sw.Restart();
                cam.Render();
                sw.Stop();
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }
            cam.targetTexture = prevTarget; cam.aspect = prevAspect;
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            samples.Sort();
            double median = samples[samples.Count / 2];
            double sum = 0; foreach (var s in samples) sum += s;
            var sb = new StringBuilder("{");
            sb.Append("\"tag\":").Append(J(tag));
            sb.Append(",\"fixOn\":").Append(Gaussian4DSplatRenderer.AB16DepthTestFix ? "true" : "false");
            sb.Append(",\"frames\":").Append(frames);
            sb.Append(",\"size\":[").Append(w).Append(',').Append(h).Append(']');
            sb.Append(",\"medianMs\":").Append(F(median, "F3"));
            sb.Append(",\"meanMs\":").Append(F(sum / samples.Count, "F3"));
            sb.Append(",\"minMs\":").Append(F(samples[0], "F3"));
            sb.Append(",\"maxMs\":").Append(F(samples[samples.Count - 1], "F3"));
            sb.Append(",\"note\":").Append(J("edit-mode cam.Render() wall time into a RenderTexture, no readback; relative same-method comparison only, not a GPU timestamp"));
            sb.Append('}');
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/bench_" + tag + ".json", json);
            return json;
        }

        /// <summary>
        /// Classifies every pixel of the actor silhouette against two references:
        ///   roomOnly  — actor hidden  (what a correctly occluded actor must look like)
        ///   actorOnly — room hidden   (what a fully visible actor looks like)
        /// A pixel counts as "hidden" when |mixed-roomOnly| is small and "visible" when |mixed-actorOnly| is small.
        /// This is the O1/O2 verdict and it needs no depth knowledge: for a fully occluded actor mixed must equal
        /// roomOnly inside the silhouette.
        /// </summary>
        public static string OcclusionVerdict(string mixedPng, string roomOnlyPng, string actorOnlyPng, string name, int tol = 8)
        {
            foreach (var p in new[] { mixedPng, roomOnlyPng, actorOnlyPng })
                if (!File.Exists(Abs(p))) return "{\"error\":\"missing\",\"path\":" + J(p) + "}";
            var m = LoadPng(mixedPng); var r = LoadPng(roomOnlyPng); var a = LoadPng(actorOnlyPng);
            if (m.width != r.width || m.width != a.width || m.height != r.height || m.height != a.height)
            {
                var bad = "{\"error\":\"size mismatch\"}";
                UnityEngine.Object.DestroyImmediate(m); UnityEngine.Object.DestroyImmediate(r); UnityEngine.Object.DestroyImmediate(a);
                return bad;
            }
            int w = m.width, h = m.height;
            var pm = m.GetPixels32(); var pr = r.GetPixels32(); var pa = a.GetPixels32();
            long silhouette = 0, hidden = 0, visible = 0, blended = 0;
            double sumHidden = 0, sumVisible = 0;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            long visibleAboveMidline = 0, visibleBelowMidline = 0, hiddenAboveMidline = 0, hiddenBelowMidline = 0;
            int midY = h / 2;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    int la = (pa[i].r + pa[i].g + pa[i].b) / 3;
                    if (la <= 8) continue;                       // not actor
                    // Unity pixel rows are bottom-up; report in display (top-down) space so the numbers in the
                    // report match the PNG a human opens.
                    int yd = h - 1 - y;
                    silhouette++;
                    if (minX > x) minX = x; if (maxX < x) maxX = x;
                    if (minY > yd) minY = yd; if (maxY < yd) maxY = yd;
                    int dRoom = Math.Abs(pm[i].r - pr[i].r) + Math.Abs(pm[i].g - pr[i].g) + Math.Abs(pm[i].b - pr[i].b);
                    int dActor = Math.Abs(pm[i].r - pa[i].r) + Math.Abs(pm[i].g - pa[i].g) + Math.Abs(pm[i].b - pa[i].b);
                    bool isHidden = dRoom <= tol;
                    bool isVisible = dActor <= tol;
                    if (isHidden && !isVisible) { hidden++; sumHidden += dRoom; if (yd < midY) hiddenAboveMidline++; else hiddenBelowMidline++; }
                    else if (isVisible && !isHidden) { visible++; sumVisible += dActor; if (yd < midY) visibleAboveMidline++; else visibleBelowMidline++; }
                    else if (isHidden && isVisible) { visible++; visibleAboveMidline++; } // identical refs: count as visible
                    else blended++;
                }
            var sb = new StringBuilder("{");
            sb.Append("\"name\":").Append(J(name));
            sb.Append(",\"mixed\":").Append(J(mixedPng));
            sb.Append(",\"roomOnly\":").Append(J(roomOnlyPng));
            sb.Append(",\"actorOnly\":").Append(J(actorOnlyPng));
            sb.Append(",\"tolerance\":").Append(tol);
            sb.Append(",\"silhouettePixels\":").Append(silhouette);
            sb.Append(",\"silhouetteBBox\":[").Append(minX).Append(',').Append(minY).Append(',').Append(maxX).Append(',').Append(maxY).Append(']');
            sb.Append(",\"hiddenPixels\":").Append(hidden);
            sb.Append(",\"visiblePixels\":").Append(visible);
            sb.Append(",\"blendedPixels\":").Append(blended);
            sb.Append(",\"hiddenFraction\":").Append(F(silhouette == 0 ? 0 : hidden / (double)silhouette, "F6"));
            sb.Append(",\"visibleFraction\":").Append(F(silhouette == 0 ? 0 : visible / (double)silhouette, "F6"));
            sb.Append(",\"hiddenTopHalf\":").Append(hiddenAboveMidline);
            sb.Append(",\"hiddenBottomHalf\":").Append(hiddenBelowMidline);
            sb.Append(",\"visibleTopHalf\":").Append(visibleAboveMidline);
            sb.Append(",\"visibleBottomHalf\":").Append(visibleBelowMidline);
            sb.Append('}');
            UnityEngine.Object.DestroyImmediate(m); UnityEngine.Object.DestroyImmediate(r); UnityEngine.Object.DestroyImmediate(a);
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/verdict_" + name + ".json", json);
            return json;
        }

        /// <summary>Captures one state into an RT and optionally requests the backbuffer twin.</summary>
        public static string CaptureState(string tag, int w, int h, bool backbuffer)
        {
            FreezeActor(FrozenTime);
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no camera\"}";
            var sb = new StringBuilder("{");
            sb.Append("\"tag\":").Append(J(tag));
            sb.Append(",\"frozenTime\":").Append(F(FrozenTime));
            sb.Append(",\"fixOn\":").Append(Gaussian4DSplatRenderer.AB16DepthTestFix ? "true" : "false");
            sb.Append(",\"state\":").Append(ProbeState());
            var cap = RenderRtCapture(tag, w, h);
            sb.Append(",\"rt\":{");
            sb.Append("\"png\":").Append(J(cap.png));
            sb.Append(",\"lastPassInfo\":").Append(J(cap.lastPassInfo));
            sb.Append(",\"meanLuma\":").Append(F(cap.meanLuma, "F4"));
            sb.Append(",\"coverage\":").Append(F(cap.coverage, "F6"));
            sb.Append('}');
            if (backbuffer)
            {
                var bbRel = WorkRoot + "/captures/" + tag + "_bb.png";
                RequestBackbuffer(bbRel);
                sb.Append(",\"bb\":{\"png\":").Append(J(bbRel)).Append(",\"pending\":true}");
            }
            sb.Append('}');
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/state_" + tag + ".json", json);
            return json;
        }

        /// <summary>Sets the alpha threshold above which a splat writes its depth into the occlusion proxy.
        /// 0.5 = original behaviour (speckled boundaries); lower = holes filled.</summary>
        public static string SetDepthThreshold(float v)
        {
            Gaussian4DSplatRenderer.AB16DepthAlphaThreshold = Mathf.Clamp(v, 0.01f, 1f);
            return "{\"alphaThreshold\":" + F(Gaussian4DSplatRenderer.AB16DepthAlphaThreshold, "F3") + "}";
        }

        /// <summary>
        /// Quantifies the "speckle" artifact: inside the actor silhouette, the visible/hidden classification is
        /// turned into a mask and 8-connected components are counted. Correct occlusion gives a few large regions;
        /// a speckled boundary gives many small islands. Reports island count, small-island area and the
        /// largest connected region.
        /// </summary>
        public static string SpeckleMetric(string mixedPng, string roomOnlyPng, string actorOnlyPng, string name,
                                           int tol = 8, int smallThreshold = 8)
        {
            foreach (var p in new[] { mixedPng, roomOnlyPng, actorOnlyPng })
                if (!File.Exists(Abs(p))) return "{\"error\":\"missing\",\"path\":" + J(p) + "}";
            var m = LoadPng(mixedPng); var r = LoadPng(roomOnlyPng); var a = LoadPng(actorOnlyPng);
            if (m.width != r.width || m.width != a.width || m.height != r.height || m.height != a.height)
            {
                UnityEngine.Object.DestroyImmediate(m); UnityEngine.Object.DestroyImmediate(r); UnityEngine.Object.DestroyImmediate(a);
                return "{\"error\":\"size mismatch\"}";
            }
            int w = m.width, h = m.height;
            var pm = m.GetPixels32(); var pr = r.GetPixels32(); var pa = a.GetPixels32();

            // 0 = outside silhouette, 1 = hidden, 2 = visible, 3 = blended
            var cls = new byte[w * h];
            long silhouette = 0, hidden = 0, visible = 0, blended = 0;
            for (int i = 0; i < cls.Length; i++)
            {
                int la = (pa[i].r + pa[i].g + pa[i].b) / 3;
                if (la <= 8) continue;
                silhouette++;
                int dRoom = Math.Abs(pm[i].r - pr[i].r) + Math.Abs(pm[i].g - pr[i].g) + Math.Abs(pm[i].b - pr[i].b);
                int dActor = Math.Abs(pm[i].r - pa[i].r) + Math.Abs(pm[i].g - pa[i].g) + Math.Abs(pm[i].b - pa[i].b);
                if (dActor <= tol && dRoom > tol) { cls[i] = 2; visible++; }
                else if (dRoom <= tol && dActor > tol) { cls[i] = 1; hidden++; }
                else if (dRoom <= tol && dActor <= tol) { cls[i] = 1; hidden++; }
                else { cls[i] = 3; blended++; }
            }

            // connected components over visible pixels only
            var seen = new bool[w * h];
            var stack = new Stack<int>();
            int components = 0, smallComponents = 0;
            long smallArea = 0, largest = 0;
            var areas = new List<int>();
            var smallMask = new bool[w * h];
            for (int i = 0; i < cls.Length; i++)
            {
                if (cls[i] != 2 || seen[i]) continue;
                components++;
                int area = 0;
                var members = new List<int>();
                stack.Clear();
                stack.Push(i);
                seen[i] = true;
                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    area++;
                    members.Add(cur);
                    int cx = cur % w, cy = cur / w;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            int ni = ny * w + nx;
                            if (seen[ni] || cls[ni] != 2) continue;
                            seen[ni] = true;
                            stack.Push(ni);
                        }
                }
                areas.Add(area);
                if (area <= smallThreshold)
                {
                    smallComponents++; smallArea += area;
                    foreach (var mi in members) smallMask[mi] = true;
                }
                if (area > largest) largest = area;
            }
            areas.Sort();
            // visual map: hidden = dark grey, large visible region = green, small island ("speckle") = magenta
            var map = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var mp = new Color32[w * h];
            for (int i = 0; i < cls.Length; i++)
            {
                if (cls[i] == 0) mp[i] = new Color32(0, 0, 0, 255);
                else if (cls[i] == 2 && smallMask[i]) mp[i] = new Color32(255, 0, 255, 255);
                else if (cls[i] == 2) mp[i] = new Color32(0, 220, 90, 255);
                else if (cls[i] == 1) mp[i] = new Color32(45, 45, 55, 255);
                else mp[i] = new Color32(110, 110, 120, 255);
            }
            map.SetPixels32(mp); map.Apply();
            var mapRel = WorkRoot + "/captures/intermediate/speckle_" + name + ".png";
            SavePng(map, mapRel);
            UnityEngine.Object.DestroyImmediate(map);
            var sb = new StringBuilder("{");
            sb.Append("\"name\":").Append(J(name));
            sb.Append(",\"alphaThreshold\":").Append(F(Gaussian4DSplatRenderer.AB16DepthAlphaThreshold, "F3"));
            sb.Append(",\"silhouettePixels\":").Append(silhouette);
            sb.Append(",\"hiddenPixels\":").Append(hidden);
            sb.Append(",\"visiblePixels\":").Append(visible);
            sb.Append(",\"blendedPixels\":").Append(blended);
            sb.Append(",\"hiddenFraction\":").Append(F(silhouette == 0 ? 0 : hidden / (double)silhouette, "F6"));
            sb.Append(",\"visibleFraction\":").Append(F(silhouette == 0 ? 0 : visible / (double)silhouette, "F6"));
            sb.Append(",\"visibleComponents\":").Append(components);
            sb.Append(",\"smallIslands_le").Append(smallThreshold).Append("\":").Append(smallComponents);
            sb.Append(",\"smallIslandArea\":").Append(smallArea);
            sb.Append(",\"largestVisibleComponent\":").Append(largest);
            sb.Append(",\"medianVisibleComponent\":").Append(areas.Count == 0 ? 0 : areas[areas.Count / 2]);
            sb.Append(",\"speckleMapPng\":").Append(J(mapRel));
            sb.Append('}');
            UnityEngine.Object.DestroyImmediate(m); UnityEngine.Object.DestroyImmediate(r); UnityEngine.Object.DestroyImmediate(a);
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/speckle_" + name + ".json", json);
            return json;
        }

        /// <summary>
        /// One-call composition self-check for the demo: captures room-only / actor-only / mixed at the CURRENT
        /// camera + actor pose, then reports whether the occlusion reads cleanly (no speckle islands) and how much
        /// of the actor is in front vs behind the static cloud. Use it after moving the camera or the actor to
        /// decide whether a framing is safe. Non-destructive: only the component toggles are touched, and they are
        /// restored before returning.
        /// </summary>
        public static string CompositionAudit(string name, int w = 1280, int h = 720)
        {
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no camera\"}";
            var room = Room; var actor = Actor;
            if (room == null || actor == null) return "{\"error\":\"missing splat renderers\"}";

            bool roomWas = room.gameObject.activeSelf, actorWas = actor.gameObject.activeSelf;
            FreezeActor(FrozenTime);
            var pos = actor.transform.position;
            var euler = cam.transform.eulerAngles;
            var posC = cam.transform.position;

            // room only
            room.gameObject.SetActive(true); actor.gameObject.SetActive(false);
            var roomPng = RenderRtCapture(name + "_room", w, h).png;
            // actor only
            room.gameObject.SetActive(false); actor.gameObject.SetActive(true);
            var actorPng = RenderRtCapture(name + "_actor", w, h).png;
            // mixed
            room.gameObject.SetActive(true);
            var mixedPng = RenderRtCapture(name + "_mixed", w, h).png;

            room.gameObject.SetActive(roomWas); actor.gameObject.SetActive(actorWas);

            var metric = SpeckleMetric(mixedPng, roomPng, actorPng, name);
            var sb = new StringBuilder("{");
            sb.Append("\"name\":").Append(J(name));
            sb.Append(",\"resolution\":[").Append(w).Append(',').Append(h).Append(']');
            sb.Append(",\"cameraPos\":[").Append(F(posC.x)).Append(',').Append(F(posC.y)).Append(',').Append(F(posC.z)).Append(']');
            sb.Append(",\"cameraEuler\":[").Append(F(euler.x)).Append(',').Append(F(euler.y)).Append(',').Append(F(euler.z)).Append(']');
            sb.Append(",\"actorPos\":[").Append(F(pos.x)).Append(',').Append(F(pos.y)).Append(',').Append(F(pos.z)).Append(']');
            sb.Append(",\"alphaThreshold\":").Append(F(Gaussian4DSplatRenderer.AB16DepthAlphaThreshold, "F3"));
            sb.Append(",\"metric\":").Append(metric);
            sb.Append('}');

            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/audit_" + name + ".json", json);
            return json;
        }

        // ------------------------------------------------------------------ capture primitives

        /// <summary>The Phase 7.1 static-quality mode draws an OnGUI label into the Game View only. It is not part of
        /// the 3DGS/4DGS question and it contaminates backbuffer-vs-RT comparisons, so it is switched off for
        /// measurements (runtime field only — never saved, nothing on disk changes).</summary>
        public static string SetHud(bool on)
        {
            int n = 0;
            try
            {
                var comps = UnityEngine.Object.FindObjectsByType<AB16.AB16StaticQualityMode>(
                    FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                foreach (var c in comps)
                {
                    var f = c.GetType().GetField("m_ShowModeLabel",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Public);
                    if (f != null) { f.SetValue(c, on); n++; }
                }
            }
            catch (Exception e) { return "{\"error\":" + J(e.Message) + "}"; }
            return "{\"hud\":\"" + (on ? "on" : "off") + "\",\"components\":" + n + "}";
        }

        /// <summary>Renders the camera into a RenderTexture and reads it back. Proven idiom
        /// (AB16RoomIntegrationTools.CapturePng): one discarded warm-up frame first (D6).</summary>
        static Texture2D RenderToTexture(Camera cam, int w, int h, out double ms)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                { name = "AB16_72_CaptureRT" };
            rt.Create();
            var prevTarget = cam.targetTexture;
            var prevAspect = cam.aspect;
            cam.targetTexture = rt;
            cam.aspect = w / (float)h;

            cam.Render();   // warm-up, discarded (D6)

            var sw = System.Diagnostics.Stopwatch.StartNew();
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            ms = sw.Elapsed.TotalMilliseconds;

            cam.targetTexture = prevTarget;
            cam.aspect = prevAspect;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            return tex;
        }

        static void SavePng(Texture2D tex, string rel)
        {
            EnsureDir(rel);
            File.WriteAllBytes(Abs(rel), tex.EncodeToPNG());
        }

        /// <summary>Requests the Game View backbuffer capture. The PNG appears after the editor
        /// produces one more frame, i.e. after this eval call returns.</summary>
        public static string RequestBackbuffer(string relPng)
        {
            var abs = Abs(relPng);
            if (File.Exists(abs)) File.Delete(abs);
            EnsureDir(relPng);
            ScreenCapture.CaptureScreenshot(abs);
            return "requested:" + abs;
        }

        public static bool BackbufferReady(string relPng)
        {
            try
            {
                var abs = Abs(relPng);
                if (!File.Exists(abs)) return false;
                // PNG must be complete: verify the trailing IEND chunk is readable.
                var bytes = File.ReadAllBytes(abs);
                if (bytes.Length < 64) return false;
                using var fs = new MemoryStream(bytes);
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                bool ok = t.LoadImage(bytes);
                UnityEngine.Object.DestroyImmediate(t);
                return ok;
            }
            catch { return false; }
        }

        static Texture2D LoadPng(string relPng)
        {
            var bytes = File.ReadAllBytes(Abs(relPng));
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!t.LoadImage(bytes)) throw new Exception("LoadImage failed: " + relPng);
            return t;
        }

        // ------------------------------------------------------------------ state probes

        public static string ProbeState()
        {
            var cam = Cam;
            var sb = new StringBuilder("{");
            sb.Append("\"scene\":").Append(J(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name));
            sb.Append(",\"quality\":").Append(QualitySettings.GetQualityLevel());
            sb.Append(",\"qualityName\":").Append(J(QualitySettings.names[QualitySettings.GetQualityLevel()]));
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            sb.Append(",\"renderPipeline\":").Append(J(rp == null ? null : rp.name));
            sb.Append(",\"graphicsApi\":").Append(J(SystemInfo.graphicsDeviceType.ToString()));
            sb.Append(",\"graphicsUVStartsAtTop\":").Append(SystemInfo.graphicsUVStartsAtTop ? "true" : "false");
            sb.Append(",\"editorProGraphicsEmulation\":").Append(J(
                SystemInfo.graphicsDeviceType.ToString() + "/" + SystemInfo.graphicsDeviceName));
            if (cam != null)
            {
                sb.Append(",\"camera\":{");
                sb.Append("\"name\":").Append(J(cam.name));
                sb.Append(",\"type\":").Append(J(cam.cameraType.ToString()));
                sb.Append(",\"targetTexture\":").Append(J(cam.targetTexture == null ? "null" : cam.targetTexture.name));
                sb.Append(",\"pixelRect\":[").Append(cam.pixelWidth).Append(',').Append(cam.pixelHeight).Append(']');
                sb.Append(",\"aspect\":").Append(F(cam.aspect));
                sb.Append(",\"fov\":").Append(F(cam.fieldOfView));
                sb.Append(",\"near\":").Append(F(cam.nearClipPlane));
                sb.Append(",\"far\":").Append(F(cam.farClipPlane));
                sb.Append(",\"position\":[").Append(F(cam.transform.position.x)).Append(',').Append(F(cam.transform.position.y)).Append(',').Append(F(cam.transform.position.z)).Append(']');
                sb.Append(",\"euler\":[").Append(F(cam.transform.eulerAngles.x)).Append(',').Append(F(cam.transform.eulerAngles.y)).Append(',').Append(F(cam.transform.eulerAngles.z)).Append(']');
                sb.Append('}');
            }
            var room = Room;
            sb.Append(",\"room\":").Append(room == null ? "null" : "{"
                + "\"object\":\"" + room.name + "\""
                + ",\"activeInHierarchy\":" + (room.gameObject.activeInHierarchy ? "true" : "false")
                + ",\"enabled\":" + (room.enabled ? "true" : "false")
                + ",\"asset\":\"" + (room.asset == null ? "null" : room.asset.name) + "\""
                + ",\"splatCount\":" + room.splatCount
                + ",\"pos\":[" + F(room.transform.position.x) + "," + F(room.transform.position.y) + "," + F(room.transform.position.z) + "]"
                + ",\"scale\":[" + F(room.transform.lossyScale.x) + "," + F(room.transform.lossyScale.y) + "," + F(room.transform.lossyScale.z) + "]"
                + "}");
            var actor = Actor;
            sb.Append(",\"actor\":").Append(actor == null ? "null" : "{"
                + "\"object\":\"" + actor.name + "\""
                + ",\"activeInHierarchy\":" + (actor.gameObject.activeInHierarchy ? "true" : "false")
                + ",\"enabled\":" + (actor.enabled ? "true" : "false")
                + ",\"temporalTime\":" + F(actor.m_TemporalCurrentTime)
                + ",\"is4D\":" + F(actor.m_Is4D)
                + ",\"pos\":[" + F(actor.transform.position.x) + "," + F(actor.transform.position.y) + "," + F(actor.transform.position.z) + "]"
                + ",\"scale\":[" + F(actor.transform.lossyScale.x) + "," + F(actor.transform.lossyScale.y) + "," + F(actor.transform.lossyScale.z) + "]"
                + ",\"lastPassInfo\":" + J(Gaussian4DSplatRenderer.lastPassInfo)
                + "}");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>Renders once into an RT and reports what the 4D feature decided.
        /// This is the direct probe of the flip/depth branch.</summary>
        public static string ProbePassBranch(int w, int h)
        {
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no game camera\"}";
            var tex = RenderToTexture(cam, w, h, out var ms);
            var info = Gaussian4DSplatRenderer.lastPassInfo;
            UnityEngine.Object.DestroyImmediate(tex);
            return "{\"branch\":\"rendertarget\",\"targetTexture\":\"rt\",\"lastPassInfo\":" + J(info) + ",\"ms\":" + F(ms, "F3") + "}";
        }

        // ------------------------------------------------------------------ experiment A/B

        /// <summary>Frozen 4D time used for every capture of the matrix.</summary>
        public static float FrozenTime = 0f;

        public static string FreezeActor(float t)
        {
            var p = Player;
            var actor = Actor;
            if (p == null) return "{\"error\":\"no AB16EndpointPlayer\"}";
            p.Pause();
            p.SetTime(t);
            FrozenTime = t;
            if (actor != null) actor.m_TemporalCurrentTime = t;
            return "{\"frozenTime\":" + F(t) + ",\"playerCurrentTime\":" + F(p.currentTime) + "}";
        }

        public static string SetVisibility(bool roomOn, bool actorOn)
        {
            var r = Room; var a = Actor;
            if (r != null) r.gameObject.SetActive(roomOn);
            if (a != null) a.gameObject.SetActive(actorOn);
            return "{\"room\":" + (roomOn ? "true" : "false") + ",\"actor\":" + (actorOn ? "true" : "false") + "}";
        }

        /// <summary>Sets the dedicated Game camera. Kept explicit so Scene/Game parity is exact.</summary>
        public static string SetCamera(float px, float py, float pz, float ex, float ey, float ez,
                                       float fov, float near, float far)
        {
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no camera\"}";
            cam.transform.position = new Vector3(px, py, pz);
            cam.transform.rotation = Quaternion.Euler(ex, ey, ez);
            cam.fieldOfView = fov;
            cam.nearClipPlane = near;
            cam.farClipPlane = far;
            return "{\"ok\":true}";
        }

        class CapResult
        {
            public string tag;
            public string png;
            public double ms;
            public string lastPassInfo;
            public int width, height;
            public double meanLuma, coverage;
        }

        static CapResult RenderRtCapture(string tag, int w, int h)
        {
            var cam = Cam;
            var tex = RenderToTexture(cam, w, h, out var ms);
            var rel = WorkRoot + "/captures/" + tag + ".png";
            SavePng(tex, rel);
            var px = tex.GetPixels32();
            double lumaSum = 0; int lit = 0;
            for (int i = 0; i < px.Length; i++)
            {
                int l = (px[i].r + px[i].g + px[i].b) / 3;
                lumaSum += l;
                if (px[i].r > 8 || px[i].g > 8 || px[i].b > 8) lit++;
            }
            var res = new CapResult
            {
                tag = tag, png = rel, ms = ms,
                lastPassInfo = Gaussian4DSplatRenderer.lastPassInfo,
                width = tex.width, height = tex.height,
                meanLuma = lumaSum / px.Length,
                coverage = lit / (double)px.Length,
            };
            UnityEngine.Object.DestroyImmediate(tex);
            return res;
        }

        /// <summary>
        /// Phase A/B core: capture the SAME camera, SAME frozen pose, SAME resolution twice —
        /// once into a RenderTexture (SceneView-like) and once into the backbuffer (GameView).
        /// Header JSON is written immediately; the caller must then let one editor frame pass and
        /// call AB_End(tag) to collect the backbuffer half and the difference.
        /// </summary>
        public static string AB_Begin(string tag, int w, int h)
        {
            Directory.CreateDirectory(Abs(WorkRoot + "/captures/intermediate"));
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no game camera\"}";

            FreezeActor(FrozenTime);

            var rtCap = RenderRtCapture(tag + "_rt", w, h);

            var bbRel = WorkRoot + "/captures/" + tag + "_bb.png";
            RequestBackbuffer(bbRel);

            var sb = new StringBuilder("{");
            sb.Append("\"tag\":").Append(J(tag));
            sb.Append(",\"requestedResolution\":{").Append("\"w\":").Append(w).Append(",\"h\":").Append(h).Append('}');
            sb.Append(",\"rt\":{");
            sb.Append("\"png\":").Append(J(rtCap.png));
            sb.Append(",\"lastPassInfo\":").Append(J(rtCap.lastPassInfo));
            sb.Append(",\"meanLuma\":").Append(F(rtCap.meanLuma, "F4"));
            sb.Append(",\"coverage\":").Append(F(rtCap.coverage, "F6"));
            sb.Append(",\"ms\":").Append(F(rtCap.ms, "F3"));
            sb.Append('}');
            sb.Append(",\"bb\":{");
            sb.Append("\"png\":").Append(J(bbRel));
            sb.Append(",\"pending\":true");
            sb.Append('}');
            sb.Append(",\"state\":").Append(ProbeState());
            sb.Append('}');
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/ab_" + tag + "_begin.json", json);
            return json;
        }

        /// <summary>Collects the backbuffer PNG requested by AB_Begin and diffs it against the RT one.</summary>
        public static string AB_End(string tag)
        {
            var rtRel = WorkRoot + "/captures/" + tag + "_rt.png";
            var bbRel = WorkRoot + "/captures/" + tag + "_bb.png";
            if (!File.Exists(Abs(rtRel))) return "{\"error\":\"missing rt capture\",\"path\":" + J(rtRel) + "}";
            if (!BackbufferReady(bbRel))
                return "{\"error\":\"backbuffer capture not ready yet\",\"path\":" + J(bbRel) + "}";

            var rt = LoadPng(rtRel);
            var bb = LoadPng(bbRel);
            string err = null;
            int w = rt.width, h = rt.height;
            if (bb.width != w || bb.height != h) err = $"size mismatch rt={w}x{h} bb={bb.width}x{bb.height}";

            var a = rt.GetPixels32();
            var b = bb.GetPixels32();
            var diff = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var dp = new Color32[w * h];

            long n = 0, over2 = 0, over8 = 0, over32 = 0;
            double sumAbs = 0; int maxAbs = 0;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            // vertical mirror check: is the difference explained by a row flip?
            long nMirror = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    int mi = (h - 1 - y) * w + x;          // mirrored read of the RT
                    int d0 = Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b);
                    int d1 = Math.Abs(a[mi].r - b[i].r) + Math.Abs(a[mi].g - b[i].g) + Math.Abs(a[mi].b - b[i].b);
                    n++; sumAbs += d0; if (d0 > maxAbs) maxAbs = d0;
                    if (d0 > 2) { over2++; if (minX > x) minX = x; if (maxX < x) maxX = x; if (minY > y) minY = y; if (maxY < y) maxY = y; }
                    if (d0 > 8) over8++;
                    if (d0 > 32) over32++;
                    if (d1 > 2) nMirror++;
                    byte dv = (byte)Math.Min(255, d0 * 3);
                    dp[i] = new Color32(dv, (byte)(d0 > 8 ? 255 : 0), (byte)(d0 > 32 ? 255 : 0), 255);
                }
            }
            diff.SetPixels32(dp);
            diff.Apply();
            var diffRel = WorkRoot + "/captures/intermediate/" + tag + "_diff.png";
            SavePng(diff, diffRel);
            UnityEngine.Object.DestroyImmediate(diff);
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(bb);

            var sb = new StringBuilder("{");
            sb.Append("\"tag\":").Append(J(tag));
            sb.Append(",\"size\":[").Append(w).Append(',').Append(h).Append(']');
            if (err != null) sb.Append(",\"sizeMismatch\":").Append(J(err));
            sb.Append(",\"pixels\":").Append(n);
            sb.Append(",\"sumAbsDiff\":").Append(F(sumAbs, "F1"));
            sb.Append(",\"meanAbsDiffPerPixel\":").Append(F(sumAbs / n, "F4"));
            sb.Append(",\"maxAbsDiff\":").Append(maxAbs);
            sb.Append(",\"differingPixels_gt2\":").Append(over2);
            sb.Append(",\"differingPixels_gt8\":").Append(over8);
            sb.Append(",\"differingPixels_gt32\":").Append(over32);
            sb.Append(",\"differingFraction_gt8\":").Append(F(over8 / (double)n, "F6"));
            sb.Append(",\"diffBBox_gt2\":[").Append(minX).Append(',').Append(minY).Append(',').Append(maxX).Append(',').Append(maxY).Append(']');
            sb.Append(",\"differingPixels_gt2_ifRtVerticallyMirrored\":").Append(nMirror);
            sb.Append(",\"rtPng\":").Append(J(rtRel));
            sb.Append(",\"bbPng\":").Append(J(bbRel));
            sb.Append(",\"diffPng\":").Append(J(diffRel));
            sb.Append(",\"bbLastPassInfo\":").Append(J(Gaussian4DSplatRenderer.lastPassInfo));
            sb.Append('}');
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/ab_" + tag + "_end.json", json);
            return json;
        }

        // ------------------------------------------------------------------ bulk matrix capture

        /// <summary>Captures one occlusion-matrix condition. RT only (deterministic, resolution
        /// controlled). The backbuffer twin is requested as well and collected by CollectPending().</summary>
        public static string CaptureCondition(string name, int w, int h, bool roomOn, bool actorOn, bool backbuffer)
        {
            FreezeActor(FrozenTime);
            SetVisibility(roomOn, actorOn);
            var cam = Cam;
            if (cam == null) return "{\"error\":\"no camera\"}";

            var sb = new StringBuilder("{");
            sb.Append("\"condition\":").Append(J(name));
            sb.Append(",\"frozenTime\":").Append(F(FrozenTime));
            sb.Append(",\"roomVisible\":").Append(roomOn ? "true" : "false");
            sb.Append(",\"actorVisible\":").Append(actorOn ? "true" : "false");
            sb.Append(",\"resolution\":[").Append(w).Append(',').Append(h).Append(']');

            if (!backbuffer)
            {
                var cap = RenderRtCapture(name + "_rt", w, h);
                sb.Append(",\"rt\":{");
                sb.Append("\"png\":").Append(J(cap.png));
                sb.Append(",\"lastPassInfo\":").Append(J(cap.lastPassInfo));
                sb.Append(",\"meanLuma\":").Append(F(cap.meanLuma, "F4"));
                sb.Append(",\"coverage\":").Append(F(cap.coverage, "F6"));
                sb.Append(",\"ms\":").Append(F(cap.ms, "F3"));
                sb.Append('}');
            }
            else
            {
                var bbRel = WorkRoot + "/captures/" + name + "_bb.png";
                RequestBackbuffer(bbRel);
                sb.Append(",\"bb\":{").Append("\"png\":").Append(J(bbRel)).Append(",\"pending\":true}");
            }
            sb.Append(",\"state\":").Append(ProbeState());
            sb.Append('}');
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/cond_" + name + ".json", json);
            return json;
        }

        /// <summary>Loads a PNG and returns luminance/coverage/alpha statistics plus an optional
        /// region probe. Used to decide which splat set owns a pixel.</summary>
        public static string ImageStats(string relPng)
        {
            if (!File.Exists(Abs(relPng))) return "{\"error\":\"missing\",\"path\":" + J(relPng) + "}";
            var t = LoadPng(relPng);
            var px = t.GetPixels32();
            double lSum = 0; long lit = 0;
            long rSum = 0, gSum = 0, bSum = 0;
            for (int i = 0; i < px.Length; i++)
            {
                int l = (px[i].r + px[i].g + px[i].b) / 3;
                lSum += l; rSum += px[i].r; gSum += px[i].g; bSum += px[i].b;
                if (px[i].r > 8 || px[i].g > 8 || px[i].b > 8) lit++;
            }
            var sb = new StringBuilder("{");
            sb.Append("\"png\":").Append(J(relPng));
            sb.Append(",\"size\":[").Append(t.width).Append(',').Append(t.height).Append(']');
            sb.Append(",\"meanLuma\":").Append(F(lSum / px.Length, "F4"));
            sb.Append(",\"meanR\":").Append(F(rSum / (double)px.Length, "F4"));
            sb.Append(",\"meanG\":").Append(F(gSum / (double)px.Length, "F4"));
            sb.Append(",\"meanB\":").Append(F(bSum / (double)px.Length, "F4"));
            sb.Append(",\"coverage\":").Append(F(lit / (double)px.Length, "F6"));
            sb.Append('}');
            UnityEngine.Object.DestroyImmediate(t);
            return sb.ToString();
        }

        /// <summary>Per-pixel comparison of two PNGs of the same size -> writes a diff PNG and stats.</summary>
        public static string ComparePng(string relA, string relB, string diffName)
        {
            if (!File.Exists(Abs(relA)) || !File.Exists(Abs(relB)))
                return "{\"error\":\"missing input\",\"a\":" + J(relA) + ",\"b\":" + J(relB) + "}";
            var ta = LoadPng(relA);
            var tb = LoadPng(relB);
            if (ta.width != tb.width || ta.height != tb.height)
            {
                var m = "{\"error\":\"size mismatch\",\"a\":\"" + ta.width + "x" + ta.height + "\",\"b\":\"" + tb.width + "x" + tb.height + "\"}";
                UnityEngine.Object.DestroyImmediate(ta); UnityEngine.Object.DestroyImmediate(tb);
                return m;
            }
            int w = ta.width, h = ta.height;
            var pa = ta.GetPixels32(); var pb = tb.GetPixels32();
            var dp = new Color32[w * h];
            long n = 0, gt2 = 0, gt8 = 0, gt32 = 0;
            double sum = 0; int max = 0;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    int d = Math.Abs(pa[i].r - pb[i].r) + Math.Abs(pa[i].g - pb[i].g) + Math.Abs(pa[i].b - pb[i].b);
                    n++; sum += d; if (d > max) max = d;
                    if (d > 2) { gt2++; if (minX > x) minX = x; if (maxX < x) maxX = x; if (minY > y) minY = y; if (maxY < y) maxY = y; }
                    if (d > 8) gt8++;
                    if (d > 32) gt32++;
                    dp[i] = new Color32((byte)Math.Min(255, d * 3), (byte)(d > 8 ? 255 : 0), (byte)(d > 32 ? 255 : 0), 255);
                }
            var diff = new Texture2D(w, h, TextureFormat.RGBA32, false);
            diff.SetPixels32(dp); diff.Apply();
            var diffRel = WorkRoot + "/captures/intermediate/" + diffName + ".png";
            SavePng(diff, diffRel);
            UnityEngine.Object.DestroyImmediate(diff);
            UnityEngine.Object.DestroyImmediate(ta); UnityEngine.Object.DestroyImmediate(tb);
            var sb = new StringBuilder("{");
            sb.Append("\"a\":").Append(J(relA)).Append(",\"b\":").Append(J(relB));
            sb.Append(",\"size\":[").Append(w).Append(',').Append(h).Append(']');
            sb.Append(",\"meanAbsDiffPerPixel\":").Append(F(sum / n, "F4"));
            sb.Append(",\"maxAbsDiff\":").Append(max);
            sb.Append(",\"pixels_gt2\":").Append(gt2);
            sb.Append(",\"pixels_gt8\":").Append(gt8);
            sb.Append(",\"pixels_gt32\":").Append(gt32);
            sb.Append(",\"fraction_gt8\":").Append(F(gt8 / (double)n, "F6"));
            sb.Append(",\"bbox_gt2\":[").Append(minX).Append(',').Append(minY).Append(',').Append(maxX).Append(',').Append(maxY).Append(']');
            sb.Append(",\"diffPng\":").Append(J(diffRel));
            sb.Append('}');
            return sb.ToString();
        }

        // ------------------------------------------------------------------ preflight

        public static string Preflight()
        {
            Directory.CreateDirectory(Abs(WorkRoot + "/reports"));
            Directory.CreateDirectory(Abs(WorkRoot + "/metrics"));
            Directory.CreateDirectory(Abs(WorkRoot + "/captures"));
            Directory.CreateDirectory(Abs(WorkRoot + "/logs"));
            Directory.CreateDirectory(Abs(WorkRoot + "/patches"));

            var sb = new StringBuilder("{");
            sb.Append("\"unity\":").Append(J(Application.unityVersion));
            sb.Append(",\"gfx\":").Append(J(SystemInfo.graphicsDeviceType.ToString()));
            sb.Append(",\"gpu\":").Append(J(SystemInfo.graphicsDeviceName));
            sb.Append(",\"uvStartsAtTop\":").Append(SystemInfo.graphicsUVStartsAtTop ? "true" : "false");
            sb.Append(",\"state\":").Append(ProbeState());
            // feature presence on the active renderer
            sb.Append(",\"features\":[");
            try
            {
                var urp = (UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)
                    UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                if (urp != null)
                {
                    var so = new SerializedObject(urp);
                    var list = so.FindProperty("m_RendererDataList");
                    bool first = true;
                    for (int i = 0; i < list.arraySize; i++)
                    {
                        var rd = list.GetArrayElementAtIndex(i).objectReferenceValue
                                 as UnityEngine.Rendering.Universal.ScriptableRendererData;
                        if (rd == null) continue;
                        var srd = new SerializedObject(rd);
                        var feats = srd.FindProperty("m_RendererFeatures");
                        for (int k = 0; k < feats.arraySize; k++)
                        {
                            var f = feats.GetArrayElementAtIndex(k).objectReferenceValue as ScriptableRendererFeature;
                            if (!first) sb.Append(',');
                            first = false;
                            sb.Append("{\"renderer\":").Append(J(rd.name));
                            sb.Append(",\"index\":").Append(k);
                            sb.Append(",\"name\":").Append(J(f != null ? f.name : "(null)"));
                            sb.Append(",\"type\":").Append(J(f != null ? f.GetType().FullName : "(null)"));
                            sb.Append(",\"active\":").Append(f != null && f.isActive ? "true" : "false");
                            sb.Append('}');
                        }
                    }
                }
            }
            catch (Exception e) { sb.Append("{\"error\":").Append(J(e.Message)).Append('}'); }
            sb.Append(']');
            sb.Append('}');
            var json = sb.ToString();
            WriteText(WorkRoot + "/logs/preflight.json", json);
            return json;
        }
    }
}
#endif
