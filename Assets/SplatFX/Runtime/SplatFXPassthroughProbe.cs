using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.XR;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    /// <summary>
    /// Headless/reproducible probe for the passthrough-ready spatial album.
    /// In a player it runs only when launched with: -splatfxProbe &lt;outputDirectory&gt;
    /// In the Editor Play Mode it stays idle unless Begin(dir) is called through an
    /// editor script. It captures the alpha channel of the camera (the channel the
    /// headset compositor uses to blend the app over video passthrough) at four stages:
    /// watch (album floating over transparent background), open (portal open),
    /// room (walked through the pane) and memory (4DGS actor revealed).
    /// </summary>
    public sealed class SplatFXPassthroughProbe : MonoBehaviour
    {
        string _dir;
        bool _running;

        IEnumerator Start()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] != "-splatfxProbe") continue;
                Begin(args[i + 1]);
                break;
            }
            yield break;
        }

        public void Begin(string dir)
        {
            if (_running || string.IsNullOrEmpty(dir)) return;
            _dir = dir;
            _running = true;
            StartCoroutine(Run());
        }

        IEnumerator Run()
        {
            Directory.CreateDirectory(_dir);
            var report = new StringBuilder();
            report.AppendLine("gpu=" + SystemInfo.graphicsDeviceType + " / " + SystemInfo.graphicsDeviceName);
            report.AppendLine("platform=" + Application.platform + " unity=" + Application.unityVersion);
            report.AppendLine("screen=" + Screen.width + "x" + Screen.height
                              + " xrActive=" + XRSettings.isDeviceActive
                              + " eyeTexture=" + XRSettings.eyeTextureWidth + "x" + XRSettings.eyeTextureHeight);

            var album = FindAnyObjectByType<SpatialAlbum>();
            if (album == null)
            {
                report.AppendLine("FAIL no SpatialAlbum");
                Write(report);
                yield break;
            }
            var cam = Camera.main;
            report.AppendLine("camera=" + (cam ? cam.name + " clear=" + cam.clearFlags + " bg=" + cam.backgroundColor : "missing"));
            report.AppendLine("passthroughAvailable=" + SpatialPassthrough.Available + " active=" + SpatialPassthrough.Active);

            float t0 = Time.realtimeSinceStartup;
            while (!album.Ready && Time.realtimeSinceStartup - t0 < 20f) yield return null;
            report.AppendLine("albumReady=" + album.Ready + " after=" + (Time.realtimeSinceStartup - t0).ToString("0.00") + "s");
            yield return new WaitForSecondsRealtime(1.3f);

            var room = GameObject.Find("GaussianVisual");
            var roomRenderer = room ? room.GetComponent<GaussianSplatRenderer>() : null;
            bool roomCulled = cam && room && (cam.cullingMask & (1 << room.layer)) == 0;
            report.AppendLine("room=" + (roomRenderer ? roomRenderer.name + " splats=" + roomRenderer.splatCount + " active=" + room.activeInHierarchy + " rendererEnabled=" + roomRenderer.enabled + " culled=" + roomCulled : "missing")
                              + " actorRendererEnabled=" + (album.memory && album.memory.GetComponent<SplatFXMemoryCardSequence>() && album.memory.GetComponent<SplatFXMemoryCardSequence>().targetRenderer ? album.memory.GetComponent<SplatFXMemoryCardSequence>().targetRenderer.enabled.ToString() : "-"));
            report.AppendLine("stage[watch]=" + album.stage
                              + " playing=" + (album.Player != null && album.Player.isPlaying)
                              + " videoTime=" + (album.Player != null ? album.Player.time.ToString("0.00") : "-")
                              + " panel=" + (album.Panel ? album.Panel.position.ToString("F2") + " scale=" + album.Panel.localScale.x.ToString("0.00") : "null"));
            yield return Capture(cam, "watch", report);

            // Open the album: press once, let Collect finish into Release.
            album.scripted = true;
            var none = default(DormHandInput.Sample);
            album.Step(none, none, true, 0.02f);
            for (int i = 0; i < 110 && album.stage == SpatialAlbum.Stage.Collect; i++)
                album.Step(none, none, false, 0.02f);
            yield return null;
            yield return new WaitForSecondsRealtime(0.35f);
            report.AppendLine("stage[open]=" + album.stage + " time=" + album.StageTime.ToString("0.00")
                              + " roomCulled=" + (cam && room ? ((cam.cullingMask & (1 << room.layer)) == 0).ToString() : "-"));
            yield return Capture(cam, "open", report);

            // Cross the pane plane, then let the look-around timer hand over to the room.
            if (album.Panel != null)
            {
                var head = album.memory.head;
                var root = head.parent;
                while (root.parent != null && root.GetComponent<CharacterController>() == null) root = root.parent;
                var cc = root.GetComponent<CharacterController>();
                if (cc) cc.enabled = false;
                root.position += album.Panel.forward * 2.6f;
                if (cc) cc.enabled = true;
            }
            album.Step(none, none, false, 0.02f);
            for (int i = 0; i < 160; i++) album.Step(none, none, false, 0.05f);
            yield return null;
            report.AppendLine("stage[room]=" + album.stage + " time=" + album.StageTime.ToString("0.00")
                              + " roomActive=" + (room && room.activeInHierarchy));
            yield return Capture(cam, "room", report);

            // Trigger the 4DGS reveal directly (this also exercises the SplatFX compute chain).
            album.memory.enabled = false;
            var seq = album.memory.GetComponent<SplatFXMemoryCardSequence>();
            if (seq != null)
            {
                seq.enableKeyboard = false;
                seq.Trigger();
                float wait = Mathf.Max(0.5f, seq.TotalDuration + 0.6f);
                yield return new WaitForSecondsRealtime(wait);
                report.AppendLine("stage[memory]=" + album.stage + " seq=" + seq.phase
                                  + " actorOpacity=" + (seq.actor ? seq.actor.opacityScale.ToString("0.00") : "-")
                                  + " particles=" + (seq.particles ? seq.particles.ActiveParticleCount.ToString() : "-")
                                  + " sceneShader=" + (album.room && album.room.m_ShaderSplats ? album.room.m_ShaderSplats.name : "-"));
                if (seq.targetRenderer != null) report.AppendLine("lastPassInfo=" + Gaussian4DSplatRenderer.lastPassInfo);
                yield return Capture(cam, "memory", report);
            }
            else report.AppendLine("memory=no sequence");

            Write(report);
            _running = false;
            if (!Application.isEditor) { yield return new WaitForSecondsRealtime(0.2f); Application.Quit(); }
        }

        IEnumerator Capture(Camera cam, string name, StringBuilder report)
        {
            if (cam == null) { report.AppendLine("capture[" + name + "]=no-camera"); yield break; }
            const int w = 960, h = 540;
            var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prevTarget = cam.targetTexture;
            cam.targetTexture = rt;
            yield return null;
            yield return new WaitForEndOfFrame();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            tex.Apply();
            RenderTexture.active = prev;
            cam.targetTexture = prevTarget;

            var px = tex.GetPixels32();
            int zero = 0, full = 0, mid = 0;
            long sum = 0;
            foreach (var p in px)
            {
                if (p.a == 0) zero++;
                else if (p.a == 255) full++;
                else mid++;
                sum += p.a;
            }
            int n = px.Length;
            // Regions: corners must stay transparent for passthrough; centre is where the
            // album/portal sits; right-middle and left-middle check the surround.
            int CenterAlpha(int x0, int y0, int x1, int y1)
            {
                long s = 0; int c = 0;
                for (int y = y0; y < y1; y += 3)
                    for (int x = x0; x < x1; x += 3) { s += px[y * w + x].a; c++; }
                return c > 0 ? (int)(s / c) : 0;
            }
            int centre = CenterAlpha(380, 170, 580, 370);
            int corners = (CenterAlpha(0, 0, 90, 90) + CenterAlpha(w - 90, 0, w, 90)
                         + CenterAlpha(0, h - 90, 90, h) + CenterAlpha(w - 90, h - 90, w, h)) / 4;
            report.AppendLine("capture[" + name + "]=alpha0=" + (zero * 100.0 / n).ToString("0.0")
                              + "% alphaFull=" + (full * 100.0 / n).ToString("0.0")
                              + "% alphaMid=" + (mid * 100.0 / n).ToString("0.0")
                              + "% mean=" + (sum / (double)n).ToString("0.0")
                              + " centreAlpha=" + centre + " cornerAlpha=" + corners
                              + " centreRGBA=" + px[(h / 2) * w + (w / 2)].r + "," + px[(h / 2) * w + (w / 2)].g + "," + px[(h / 2) * w + (w / 2)].b + "," + px[(h / 2) * w + (w / 2)].a);
            try { File.WriteAllBytes(Path.Combine(_dir, name + ".png"), tex.EncodeToPNG()); }
            catch (Exception e) { report.AppendLine("write[" + name + "]=" + e.Message); }
            Destroy(tex);
            RenderTexture.ReleaseTemporary(rt);
        }

        void Write(StringBuilder report)
        {
            try
            {
                File.WriteAllText(Path.Combine(_dir, "report.txt"), report.ToString());
                Debug.Log("[SplatFX] Passthrough probe report written to " + _dir + "\n" + report);
            }
            catch (Exception e) { Debug.LogWarning("[SplatFX] Passthrough probe write failed: " + e.Message + "\n" + report); }
        }
    }
}
