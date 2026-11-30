// SplatFX - Verification experimentale du laboratoire temporel (Phase 4.1)
//
// PRINCIPE : ne rien affirmer qui ne soit mesure. Deux sondes independantes.
//
//  1. LECTURE GPU DES POSITIONS DEPLACEES (_SplatPosDisplaced), apres un vrai
//     rendu : c'est la sortie du noyau temporel du paquet, donc la pose
//     reellement dessinee. On en tire une empreinte (FNV-1a) et une somme.
//     Deux instants identiques doivent donner la MEME empreinte, deux instants
//     differents des empreintes differentes, et deux acteurs ne doivent jamais
//     se contaminer.
//
//  2. RENDU DANS UNE RENDER TEXTURE + relecture pixels -> PNG. C'est l'idiome
//     deja utilise par les phases AB16 (cam.targetTexture + cam.Render()) : il
//     traverse la vraie passe URP des gaussiennes. Il ne capture PAS les
//     primitives Graphics.RenderPrimitives (particules), qui n'existent que
//     dans une vraie frame — d'ou le test d'occlusion separe en Play Mode.
//
// Toutes les methodes sont appelables depuis un menu ou depuis l'eval.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using GaussianSplatting4D.Runtime;

namespace SplatFX.EditorTools
{
    public static class SplatTemporalVerification
    {
        public const string CaptureDir = "Captures_Phase41";
        const int CapW = 960, CapH = 540;

        static FieldInfo s_PosDisplaced = typeof(Gaussian4DSplatRenderer)
            .GetField("m_GpuPosDisplaced", BindingFlags.NonPublic | BindingFlags.Instance);

        // ------------------------------------------------------------------ sondes

        public struct PoseSignature
        {
            public string Hash;
            public Vector3 Sum;
            public int Count;
            public float SumX, SumY, SumZ;
            public override string ToString() => $"{Hash} sum=({SumX:0.000},{SumY:0.000},{SumZ:0.000}) n={Count}";
        }

        /// <summary>Empreinte FNV-1a des positions objet deplacees, telles que le noyau temporel les a ecrites.</summary>
        public static PoseSignature ReadPose(Gaussian4DSplatRenderer r)
        {
            var sig = new PoseSignature();
            if (r == null || s_PosDisplaced == null) return sig;
            var buf = s_PosDisplaced.GetValue(r) as GraphicsBuffer;
            if (buf == null || buf.count == 0) return sig;

            var data = new Vector3[buf.count];
            buf.GetData(data);

            ulong hash = 1469598103934665603UL;
            double sx = 0, sy = 0, sz = 0;
            int live = 0;
            for (int i = 0; i < data.Length; ++i)
            {
                var v = data[i];
                // Les gaussiennes hors fenetre temporelle restent a leur position ; on hache tout,
                // ce qui rend l'empreinte sensible a la moindre difference de pose.
                uint x = (uint)BitConverter.SingleToInt32Bits(v.x);
                uint y = (uint)BitConverter.SingleToInt32Bits(v.y);
                uint z = (uint)BitConverter.SingleToInt32Bits(v.z);
                hash = (hash ^ x) * 1099511628211UL;
                hash = (hash ^ y) * 1099511628211UL;
                hash = (hash ^ z) * 1099511628211UL;
                if (float.IsFinite(v.x)) { sx += v.x; sy += v.y; sz += v.z; ++live; }
            }
            sig.Hash = hash.ToString("x16");
            sig.Count = live;
            sig.SumX = (float)sx; sig.SumY = (float)sy; sig.SumZ = (float)sz;
            sig.Sum = new Vector3(sig.SumX, sig.SumY, sig.SumZ);
            return sig;
        }

        /// <summary>Force un vrai rendu de la camera principale (deux passes : echauffement + mesure).</summary>
        public static void RenderFrame(int w = CapW, int h = CapH)
        {
            var cam = Camera.main;
            if (cam == null) { Debug.LogError("[SplatTemporalVerification] Pas de camera principale."); return; }
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "SplatTemporalVerifyRT" };
            rt.Create();
            var prevTarget = cam.targetTexture;
            var prevAspect = cam.aspect;
            cam.targetTexture = rt;
            cam.aspect = w / (float)h;
            cam.Render();
            cam.Render();
            cam.targetTexture = prevTarget;
            cam.aspect = prevAspect;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }

        /// <summary>Rendu + relecture pixels + PNG. Renvoie le chemin ecrit.</summary>
        public static string RenderToPng(string tag, int w = CapW, int h = CapH)
        {
            var cam = Camera.main;
            if (cam == null) return null;
            Directory.CreateDirectory(CaptureDir);

            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "SplatTemporalCaptureRT" };
            rt.Create();
            var prevTarget = cam.targetTexture;
            var prevAspect = cam.aspect;
            cam.targetTexture = rt;
            cam.aspect = w / (float)h;
            cam.Render();   // echauffement, jete (premier rendu : ressources + tri)
            cam.Render();

            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            cam.targetTexture = prevTarget;
            cam.aspect = prevAspect;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);

            string path = Path.Combine(CaptureDir, tag + ".png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            return Path.GetFullPath(path);
        }

        // ------------------------------------------------------------------ occlusion 4DGS / 3DGS

        /// <summary>Rend la camera et renvoie les pixels (ARGB32, ligne 0 = bas).</summary>
        static Color32[] RenderPixels(int w, int h)
        {
            var cam = Camera.main;
            if (cam == null) return null;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "SplatOccRT" };
            rt.Create();
            var prevTarget = cam.targetTexture;
            var prevAspect = cam.aspect;
            cam.targetTexture = rt;
            cam.aspect = w / (float)h;
            cam.Render();
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            var px = tex.GetPixels32();
            RenderTexture.active = prevActive;
            cam.targetTexture = prevTarget;
            cam.aspect = prevAspect;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(tex);
            return px;
        }

        static int DiffPixels(Color32[] a, Color32[] b, int threshold)
        {
            if (a == null || b == null || a.Length != b.Length) return -1;
            int n = 0;
            for (int i = 0; i < a.Length; ++i)
            {
                int d = Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) + Mathf.Abs(a[i].b - b[i].b);
                if (d > threshold) ++n;
            }
            return n;
        }

        /// <summary>
        /// Balaye la position de l'acteur le long du rayon camera -> acteur et mesure, par
        /// difference d'image, la part de l'acteur visible malgre le decor statique.
        /// Sert a localiser la frontiere d'occlusion pour y placer ensuite des particules.
        /// </summary>
        [MenuItem("SplatFX/Temporal Lab/20. Balayage de la frontiere d'occlusion", priority = 50)]
        public static void OcclusionSweep()
        {
            var sb = new StringBuilder();
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }

            var cam = Camera.main;
            panel.SetRoomVisible(true);
            panel.SetMode(SplatTemporalLabPanel.LabMode.SingleActor);
            panel.SetPlayingA(false);
            panel.actorA.SetTime(0.5f);
            panel.actorA.Push();

            var actorTr = panel.actorA.transform;
            Vector3 home = actorTr.position;
            Vector3 camPos = cam.transform.position;
            Vector3 dir = (home - camPos);
            float dist = dir.magnitude;
            dir /= dist;

            // reference : decor seul
            panel.actorA.gameObject.SetActive(false);
            var baseline = RenderPixels(480, 270);
            panel.actorA.gameObject.SetActive(true);

            sb.AppendLine("=== Frontiere d'occlusion acteur 4D / decor 3DGS statique ===");
            sb.AppendLine($"camera={camPos}  acteur={home}  distance={dist:0.000} m  axe={dir}");
            sb.AppendLine("frac | distance m | pixels differents de la reference (sur 129600)");
            for (float f = 0.30f; f <= 1.001f; f += 0.05f)
            {
                actorTr.position = camPos + dir * (dist * f);
                panel.actorA.Push();
                var px = RenderPixels(480, 270);
                int diff = DiffPixels(px, baseline, 12);
                sb.AppendLine($"{f:0.00} | {dist * f,7:0.000} | {diff,8}");
            }
            actorTr.position = home;
            panel.actorA.Push();
            Debug.Log(sb.ToString());
        }

        // ------------------------------------------------------------------ T5 : determinisme temporel

        /// <summary>
        /// T5 : le meme instant doit donner la meme pose, quel que soit le chemin
        /// (avance, recul, saut direct). Mesure sur les positions GPU reelles.
        /// </summary>
        [MenuItem("SplatFX/Temporal Lab/10. Verifier T5 (determinisme)", priority = 40)]
        public static void VerifyT5()
        {
            var sb = new StringBuilder();
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null || panel.actorA == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }
            var A = panel.actorA;
            var r = A.TargetRenderer;
            A.playing = false;
            panel.SetPlayingA(false);

            // 1) reference : saut direct a t=0.37
            A.SetTime(0.37f); RenderFrame(); var direct = ReadPose(r);

            // 2) avance depuis 0, pas de 0.01
            A.SetTime(0f); RenderFrame();
            for (float t = 0.01f; t <= 0.3701f; t += 0.01f) { A.SetTime(t); RenderFrame(320, 180); }
            A.SetTime(0.37f); RenderFrame(); var forward = ReadPose(r);

            // 3) recul depuis 1
            A.SetTime(1f); RenderFrame(320, 180);
            for (float t = 0.99f; t >= 0.3699f; t -= 0.01f) { A.SetTime(t); RenderFrame(320, 180); }
            A.SetTime(0.37f); RenderFrame(); var backward = ReadPose(r);

            // 4) un autre instant doit differer
            A.SetTime(0.80f); RenderFrame(); var other = ReadPose(r);

            sb.AppendLine("=== T5 determinisme temporel (positions GPU _SplatPosDisplaced) ===");
            sb.AppendLine("t=0.37 saut direct : " + direct);
            sb.AppendLine("t=0.37 par avance  : " + forward);
            sb.AppendLine("t=0.37 par recul   : " + backward);
            sb.AppendLine("t=0.80 (temoin)    : " + other);
            bool sameFwd = direct.Hash == forward.Hash;
            bool sameBwd = direct.Hash == backward.Hash;
            bool differs = direct.Hash != other.Hash;
            sb.AppendLine($"=> avance == direct : {sameFwd}   recul == direct : {sameBwd}   t=0.80 != t=0.37 : {differs}");
            sb.AppendLine(sameFwd && sameBwd && differs
                ? "T5 DETERMINISME : PASS (la pose ne depend que de t, pas du chemin de lecture)"
                : "T5 DETERMINISME : FAIL");

            // 5) pause + orbite : changer la camera ne doit pas changer la pose
            var cam = Camera.main;
            var before = ReadPose(r);
            var rot = cam.transform.rotation;
            cam.transform.Rotate(25f, 35f, 0f, Space.World);
            RenderFrame();
            var afterOrbit = ReadPose(r);
            cam.transform.rotation = rot;
            sb.AppendLine($"orbite a t fige : {before.Hash} -> {afterOrbit.Hash} : {(before.Hash == afterOrbit.Hash ? "identique (PASS)" : "DIFFERENT (FAIL)")}");

            // 6) bornes de bouclage : t=0 et t=1
            A.SetTime(0f); RenderFrame(); var t0 = ReadPose(r);
            A.SetTime(1f); RenderFrame(); var t1 = ReadPose(r);
            sb.AppendLine($"t=0 {t0.Hash} | t=1 {t1.Hash} | distincts : {t0.Hash != t1.Hash}");

            A.SetTime(panel.timeA);
            Debug.Log(sb.ToString());
        }

        // ------------------------------------------------------------------ T6 : instances independantes

        /// <summary>
        /// T6 : deux renderers du meme asset doivent pouvoir afficher deux instants
        /// differents, sans que ni le temps, ni les positions, ni le tri de l'un ne
        /// contamine l'autre. Preuve par echange des deux instants : A doit alors
        /// prendre exactement l'empreinte qu'avait B, et reciproquement.
        /// </summary>
        [MenuItem("SplatFX/Temporal Lab/11. Verifier T6 (independance)", priority = 41)]
        public static void VerifyT6()
        {
            var sb = new StringBuilder();
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null || panel.actorA == null || panel.actorB == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }

            panel.SetMode(SplatTemporalLabPanel.LabMode.IndependentActors);
            var A = panel.actorA; var B = panel.actorB;
            panel.SetPlayingA(false); panel.SetPlayingB(false);

            // configuration 1 : A=0.2, B=0.8
            A.SetTime(0.20f); B.SetTime(0.80f);
            RenderFrame();
            var a1 = ReadPose(A.TargetRenderer);
            var b1 = ReadPose(B.TargetRenderer);

            // configuration 2 : instants echanges
            A.SetTime(0.80f); B.SetTime(0.20f);
            RenderFrame();
            var a2 = ReadPose(A.TargetRenderer);
            var b2 = ReadPose(B.TargetRenderer);

            // configuration 3 : A seul a 0.2 (B masque) -> l'empreinte de A ne doit pas changer
            panel.SetTimeA(0.20f);
            B.gameObject.SetActive(false);
            RenderFrame();
            var aAlone = ReadPose(A.TargetRenderer);
            B.gameObject.SetActive(true);
            B.SetTime(0.80f);
            RenderFrame();
            var aWithB = ReadPose(A.TargetRenderer);

            sb.AppendLine("=== T6 independance de deux instances du meme asset ===");
            sb.AppendLine("A@0.20 : " + a1);
            sb.AppendLine("B@0.80 : " + b1);
            sb.AppendLine("A@0.80 : " + a2);
            sb.AppendLine("B@0.20 : " + b2);
            sb.AppendLine($"A@0.20 == B@0.20 (apres echange) : {a1.Hash == b2.Hash}");
            sb.AppendLine($"B@0.80 == A@0.80 (apres echange) : {b1.Hash == a2.Hash}");
            sb.AppendLine($"A@0.20 != A@0.80                : {a1.Hash != a2.Hash}");
            sb.AppendLine($"A@0.20 seul == A@0.20 avec B actif : {aAlone.Hash == aWithB.Hash}  ({aAlone.Hash} / {aWithB.Hash})");
            sb.AppendLine($"buffers partages A={A.TargetRenderer.SharesAssetGpuBuffers} B={B.TargetRenderer.SharesAssetGpuBuffers}");

            // Les buffers de travail doivent rester prives (identite d'objet differente).
            var fView = typeof(Gaussian4DSplatRenderer).GetField("m_GpuView", BindingFlags.NonPublic | BindingFlags.Instance);
            var fKeys = typeof(Gaussian4DSplatRenderer).GetField("m_GpuSortKeys", BindingFlags.NonPublic | BindingFlags.Instance);
            var fPos = typeof(Gaussian4DSplatRenderer).GetField("m_GpuPosData", BindingFlags.NonPublic | BindingFlags.Instance);
            var vA = fView.GetValue(A.TargetRenderer); var vB = fView.GetValue(B.TargetRenderer);
            var kA = fKeys.GetValue(A.TargetRenderer); var kB = fKeys.GetValue(B.TargetRenderer);
            var pA = fPos.GetValue(A.TargetRenderer); var pB = fPos.GetValue(B.TargetRenderer);
            sb.AppendLine($"view prive : {!ReferenceEquals(vA, vB)}   orderBuffer prive : {!ReferenceEquals(kA, kB)}   pos partage : {ReferenceEquals(pA, pB)}");

            bool pass = a1.Hash == b2.Hash && b1.Hash == a2.Hash && a1.Hash != a2.Hash
                        && aAlone.Hash == aWithB.Hash && !ReferenceEquals(vA, vB) && !ReferenceEquals(kA, kB);
            sb.AppendLine(pass ? "T6 INDEPENDANCE : PASS" : "T6 INDEPENDANCE : FAIL");

            Debug.Log(sb.ToString());
        }

        /// <summary>Capture cote a cote A/B (verification visuelle).</summary>
        [MenuItem("SplatFX/Temporal Lab/12. Capturer A/B cote a cote", priority = 42)]
        public static void CaptureAB()
        {
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }
            panel.SetMode(SplatTemporalLabPanel.LabMode.IndependentActors);
            panel.SetPlayingA(false); panel.SetPlayingB(false);
            panel.SetTimeA(0.20f); panel.SetTimeB(0.80f);
            panel.Frame(panel.actorA.transform.position + Vector3.up * 1.0f + new Vector3(panel.sideBySide * 0.5f, 0f, 0f), 3.2f, 0f, 8f);
            var p = RenderToPng("T6_AB_t020_t080");
            Debug.Log("[SplatTemporalVerification] capture A/B : " + p);

            panel.SetTimeA(0.80f); panel.SetTimeB(0.20f);
            var p2 = RenderToPng("T6_AB_swapped_t080_t020");
            Debug.Log("[SplatTemporalVerification] capture A/B inverse : " + p2);

            panel.SetTimeA(0.50f);
            var p3 = RenderToPng("T6_A_only_t050");
            Debug.Log("[SplatTemporalVerification] capture A seul : " + p3);
        }

        // ------------------------------------------------------------------ T7 : echo temporel

        [MenuItem("SplatFX/Temporal Lab/13. Verifier T7 (echo temporel)", priority = 43)]
        public static void VerifyT7()
        {
            var sb = new StringBuilder();
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }

            panel.SetMode(SplatTemporalLabPanel.LabMode.TemporalEcho);
            panel.SetPlayingA(false);
            panel.SetEchoCount(3);
            panel.SetEchoInterval(0.05f);
            panel.actorA.SetTime(0.50f);
            panel.SetSpatialOffset(Vector3.zero);
            RenderFrame();

            var echo = panel.echo;
            var a = ReadPose(panel.actorA.TargetRenderer);
            sb.AppendLine("=== T7 echo temporel ===");
            sb.AppendLine($"source A t={panel.actorA.time:0.000} {a.Hash}");
            sb.AppendLine("tranches : " + echo.ActiveSliceCount);

            // 1) instant ET empreinte de chaque tranche, releves AVANT toute modification du temps principal
            int n = echo.ActiveSliceCount;
            var sliceTimes = new float[n];
            var slicePose = new PoseSignature[n];
            var sliceOpacity = new float[n];
            var sliceTint = new Color[n];
            for (int i = 0; i < n; ++i)
            {
                sliceTimes[i] = echo.TimeForSlice(i);
                slicePose[i] = ReadPose(echo.SliceAt(i).TargetRenderer);
                sliceOpacity[i] = echo.SliceAt(i).TargetRenderer.m_OpacityScale;
                sliceTint[i] = echo.SliceAt(i).TargetRenderer.m_Tint;
                sb.AppendLine($"tranche {i}: t={sliceTimes[i]:0.0000} pos={echo.SliceAt(i).transform.position} " +
                              $"opacite={sliceOpacity[i]:0.00} teinte=({sliceTint[i].r:0.00},{sliceTint[i].g:0.00},{sliceTint[i].b:0.00})");
            }
            echo.paused = true;   // les tranches ne suivent plus l'acteur : on peut le deplacer librement

            // 2) l'acteur SEUL, place a l'instant de chaque tranche, doit donner la meme empreinte
            int match = 0;
            for (int i = 0; i < n; ++i)
            {
                panel.actorA.SetTime(sliceTimes[i]); RenderFrame();
                var reference = ReadPose(panel.actorA.TargetRenderer);
                bool ok = reference.Hash == slicePose[i].Hash;
                if (ok) ++match;
                sb.AppendLine($"tranche {i}: t={sliceTimes[i]:0.0000} tranche={slicePose[i].Hash} acteur seul a ce t={reference.Hash} {(ok ? "IDENTIQUE" : "DIFFERENT")}");
            }
            sb.AppendLine($"tranches conformes a l'acteur seul : {match}/{n}");

            // 3) les tranches suivent-elles un scrub de l'acteur principal ?
            echo.paused = false;
            panel.actorA.SetTime(0.30f); RenderFrame();
            var s0 = ReadPose(echo.SliceAt(0).TargetRenderer);
            float t0 = echo.SliceAt(0).time;
            panel.actorA.SetTime(0.60f); RenderFrame();
            var s1 = ReadPose(echo.SliceAt(0).TargetRenderer);
            float t1 = echo.SliceAt(0).time;
            sb.AppendLine($"scrub A 0.30 -> 0.60 : tranche 0 t {t0:0.0000} -> {t1:0.0000}, empreinte change : {s0.Hash != s1.Hash}");
            sb.AppendLine($"attendu : {0.30f - echo.interval:0.0000} puis {0.60f - echo.interval:0.0000}");

            // 4) opacite decroissante et teinte par tranche effectivement poussees au renderer
            bool decayOk = true;
            for (int i = 1; i < n; ++i) decayOk &= sliceOpacity[i] < sliceOpacity[i - 1] + 1e-4f;
            sb.AppendLine($"opacites decroissantes : {decayOk}   teintes distinctes : {n < 2 || !sliceTint[0].Equals(sliceTint[n - 1])}");

            bool pass = match == n && s0.Hash != s1.Hash && decayOk;
            sb.AppendLine(pass ? "T7 ECHO : PASS" : "T7 ECHO : FAIL");
            Debug.Log(sb.ToString());
        }

        /// <summary>Captures T7 : superposition (offset 0) puis timeline spatiale.</summary>
        [MenuItem("SplatFX/Temporal Lab/14. Capturer T7 (echo / timeline)", priority = 44)]
        public static void CaptureT7()
        {
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }

            panel.SetMode(SplatTemporalLabPanel.LabMode.TemporalEcho);
            panel.SetPlayingA(false);
            panel.SetEchoCount(0);
            panel.actorA.SetTime(0.50f);
            panel.Frame(panel.actorA.transform.position + Vector3.up * 1.0f, 3.0f, 0f, 8f);
            Debug.Log("PNG " + RenderToPng("T7_0_source_t050"));

            panel.SetEchoCount(3);
            panel.SetEchoInterval(0.05f);
            panel.SetSpatialOffset(Vector3.zero);
            panel.echo.applyTint = false;
            Debug.Log("PNG " + RenderToPng("T7_1_echo_overlap_offset0"));

            panel.echo.applyTint = true;
            Debug.Log("PNG " + RenderToPng("T7_2_echo_overlap_tinted"));

            panel.SetMode(SplatTemporalLabPanel.LabMode.SpatialTimeline);
            panel.SetEchoCount(4);
            panel.Frame(panel.actorA.transform.position + Vector3.up * 1.0f + new Vector3(0.7f, 0f, 0f), 4.2f, 0f, 8f);
            Debug.Log("PNG " + RenderToPng("T7_3_spatial_timeline_4"));

            // comparaison de composition : ordre des tranches
            panel.echo.shareAssetBuffers = true;
            Debug.Log("PNG " + RenderToPng("T7_4_spatial_timeline_shared"));
        }

        // ------------------------------------------------------------------ memoire

        [MenuItem("SplatFX/Temporal Lab/15. Memoire GPU par nombre de tranches", priority = 45)]
        public static void MeasureMemory()
        {
            var sb = new StringBuilder();
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null) { Debug.LogError("Scene TemporalLab non ouverte."); return; }
            panel.SetMode(SplatTemporalLabPanel.LabMode.TemporalEcho);
            panel.SetPlayingA(false);
            panel.actorA.SetTime(0.5f);

            sb.AppendLine("=== Memoire GPU analytique par nombre de tranches ===");
            sb.AppendLine("tranches | renderers | asset MB | work MB | temporal MB | total MB | partage");
            for (int n = 0; n <= 4; ++n)
            {
                panel.SetEchoCount(n);
                RenderFrame(320, 180);

                long asset = 0, work = 0, temporal = 0;
                int count = 0; bool shared = true;
                void Acc(SplatTemporalActor a)
                {
                    var r = a != null ? a.TargetRenderer : null;
                    if (r == null || !r.isActiveAndEnabled) return;
                    r.GetGpuMemory(out long ab, out long wb, out long tb);
                    asset += ab; work += wb; temporal += tb; ++count; shared &= r.SharesAssetGpuBuffers;
                }
                Acc(panel.actorA);
                for (int i = 0; i < panel.echo.ActiveSliceCount; ++i) Acc(panel.echo.SliceAt(i));

                double total = (asset + work + temporal) / 1048576.0;
                sb.AppendLine($"{n,8} | {count,9} | {asset / 1048576.0,8:0.0} | {work / 1048576.0,7:0.0} | {temporal / 1048576.0,11:0.0} | {total,8:0.0} | {shared}");
            }
            panel.SetEchoCount(0);
            Debug.Log(sb.ToString());
        }
    }
}
