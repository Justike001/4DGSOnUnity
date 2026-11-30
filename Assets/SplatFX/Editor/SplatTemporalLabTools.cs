// SplatFX - Construction de la scene du laboratoire temporel (Phase 4.1)
//
// La scene est CONSTRUITE, pas editee a la main : la source est une copie de
// SplatFX_ParticleBridgeLab (camera orbitale, decor de piece, grille, volume
// de post-traitement, eclairage), dont on retire le materiel particulaire de la
// phase 3 avant d'ajouter les acteurs temporels. Rejouer le menu reconstruit une
// scene identique, ce qui rend l'experience reproductible.
//
// Menu : SplatFX / Temporal Lab / ...
//
// Ce fichier ne touche aucun asset existant : seule la scene cible est ecrite
// (Assets/SplatFX/Scenes/SplatFX_TemporalLab.unity).

using System;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GaussianSplatting4D.Runtime;

namespace SplatFX.EditorTools
{
    public static class SplatTemporalLabTools
    {
        const string SourceScenePath = "Assets/SplatFX/Scenes/SplatFX_ParticleBridgeLab.unity";
        const string LabScenePath = "Assets/SplatFX/Scenes/SplatFX_TemporalLab.unity";

        [MenuItem("SplatFX/Temporal Lab/1. Construire la scene", priority = 20)]
        public static void BuildScene()
        {
            if (!System.IO.File.Exists(SourceScenePath))
            {
                EditorUtility.DisplayDialog("SplatFX", "Scene source introuvable :\n" + SourceScenePath, "OK");
                return;
            }

            var srcDir = System.IO.Path.GetDirectoryName(LabScenePath)?.Replace("\\", "/");
            if (!string.IsNullOrEmpty(srcDir) && !AssetDatabase.IsValidFolder(srcDir))
                AssetDatabase.CreateFolder("Assets/SplatFX", "Scenes");

            // La scene est GENENREE : elle est toujours reconstruite, sans dialogue de confirmation
            // (un dialogue bloquerait aussi les appels par script et l'automatisation).
            if (System.IO.File.Exists(LabScenePath))
                AssetDatabase.DeleteAsset(LabScenePath);

            if (!AssetDatabase.CopyAsset(SourceScenePath, LabScenePath))
            {
                Debug.LogError("SplatFX: copie de la scene impossible.");
                return;
            }
            AssetDatabase.Refresh();

            var scene = EditorSceneManager.OpenScene(LabScenePath, OpenSceneMode.Single);
            string report = BuildRig(scene);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, LabScenePath);
            AssetDatabase.Refresh();

            Debug.Log("[SplatTemporalLabTools] Scene construite.\n" + report);
        }

        [MenuItem("SplatFX/Temporal Lab/2. Ouvrir la scene", priority = 21)]
        public static void OpenScene()
        {
            if (!System.IO.File.Exists(LabScenePath))
            {
                EditorUtility.DisplayDialog("SplatFX", "Scene absente. Lancer d'abord « Construire la scene ».", "OK");
                return;
            }
            EditorSceneManager.OpenScene(LabScenePath, OpenSceneMode.Single);
        }

        static Transform FindInScene(Scene scene, string name)
        {
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (t.name == name) return t;
            return null;
        }

        static string BuildRig(Scene scene)
        {
            var sb = new StringBuilder();

            // ---- 1. Personnage existant : on en fait l'acteur A -------------------------------
            var dyn = FindInScene(scene, "DynamicMemoryRoot");
            if (dyn == null)
            {
                Debug.LogError("[SplatTemporalLabTools] DynamicMemoryRoot introuvable dans la scene source.");
                return sb.ToString();
            }

            // Retirer le materiel de la phase 3 (particules, effets, horloge AB16, player du paquet).
            RemoveIfPresent<AB16Phase6.AB16EndpointPlayer>(dyn.gameObject, sb);
            RemoveIfPresent<SplatFXController>(dyn.gameObject, sb);
            RemoveIfPresent<SplatFXParticleBridge>(dyn.gameObject, sb);
            // Gaussian4DPlayer est retire aussi : SplatTemporalActor possede desormais l'horloge et
            // l'upload du buffer temporel (partage entre instances). Deux proprietaires du temps se
            // disputeraient m_TemporalCurrentTime a chaque image.
            RemoveIfPresent<Gaussian4DPlayer>(dyn.gameObject, sb);

            dyn.name = "Temporal_ActorA";
            var rendererA = dyn.GetComponent<Gaussian4DSplatRenderer>();
            if (rendererA == null)
            {
                Debug.LogError("[SplatTemporalLabTools] Pas de Gaussian4DSplatRenderer sur l'acteur source.");
                return sb.ToString();
            }
            rendererA.m_ShareAssetGpuBuffers = true;
            rendererA.m_RenderOrder = 1;
            rendererA.m_OpacityScale = 1f;

            var actorA = dyn.GetComponent<SplatTemporalActor>();
            if (actorA == null) actorA = dyn.gameObject.AddComponent<SplatTemporalActor>();
            actorA.renderer = rendererA;
            actorA.time = 0.2f;
            actorA.resetTime = 0.2f;
            actorA.playing = true;
            actorA.speed = 1f;
            actorA.loopMode = SplatTemporalActor.LoopMode.Loop;
            actorA.opacityScale = 1f;
            actorA.tint = Color.white;
            actorA.renderOrder = 1;
            if (actorA.temporalData == null) actorA.temporalData = FindTemporalAsset(rendererA);
            sb.AppendLine("ActorA: " + dyn.name + " t=0.2 playing");

            // ---- 2. Acteur B : copie du meme asset, horloge independante -----------------------
            var existingB = FindInScene(scene, "Temporal_ActorB");
            if (existingB != null) UnityEngine.Object.DestroyImmediate(existingB.gameObject);
            var goB = UnityEngine.Object.Instantiate(dyn.gameObject, dyn.parent);
            goB.name = "Temporal_ActorB";
            goB.transform.position = dyn.position + new Vector3(0.9f, 0f, 0f);
            var rendererB = goB.GetComponent<Gaussian4DSplatRenderer>();
            var actorB = goB.GetComponent<SplatTemporalActor>();
            var oldPlayerB = goB.GetComponent<Gaussian4DPlayer>();
            if (oldPlayerB != null) UnityEngine.Object.DestroyImmediate(oldPlayerB);
            rendererB.m_ShareAssetGpuBuffers = true;
            rendererB.m_RenderOrder = 1;
            actorB.renderer = rendererB;
            actorB.temporalData = actorA.temporalData;
            actorB.time = 0.8f;
            actorB.resetTime = 0.8f;
            actorB.playing = false;
            actorB.speed = 0f;
            actorB.loopMode = SplatTemporalActor.LoopMode.Clamp;
            goB.SetActive(false);   // mode par defaut : un seul acteur a l'ecran
            sb.AppendLine("ActorB: " + goB.name + " t=0.8 fixed (inactif au demarrage)");

            // ---- 3. Echo temporel --------------------------------------------------------------
            var oldEcho = FindInScene(scene, "Temporal_Echo");
            if (oldEcho != null) UnityEngine.Object.DestroyImmediate(oldEcho.gameObject);
            var goEcho = new GameObject("Temporal_Echo");
            goEcho.transform.SetParent(dyn.parent, false);
            var echo = goEcho.AddComponent<SplatTemporalEcho>();
            echo.source = actorA;
            echo.echoEnabled = false;
            echo.echoCount = 3;
            echo.interval = 0.033f;
            echo.opacityDecay = 0.6f;
            echo.spatialOffset = Vector3.zero;
            echo.shareAssetBuffers = true;
            sb.AppendLine("Echo: 3 tranches possibles, desactivees");

            // ---- 4. Sonde de performance -------------------------------------------------------
            // ---- 5. Panneau --------------------------------------------------------------------
            var oldPanel = FindInScene(scene, "SplatFX_LabPanel");
            if (oldPanel != null) UnityEngine.Object.DestroyImmediate(oldPanel.gameObject);

            var goPanel = new GameObject("Temporal_LabPanel");
            var probe = goPanel.AddComponent<SplatTemporalPerfProbe>();
            var panel = goPanel.AddComponent<SplatTemporalLabPanel>();
            panel.actorA = actorA;
            panel.actorB = actorB;
            panel.echo = echo;
            panel.probe = probe;
            panel.basePositionA = dyn.position;
            panel.basePositionB = dyn.position + new Vector3(0.9f, 0f, 0f);
            panel.useExplicitBasePositions = true;
            panel.sideBySide = 0.9f;
            panel.spatialStep = new Vector3(0.35f, 0f, 0f);
            panel.mode = SplatTemporalLabPanel.LabMode.SingleActor;
            panel.roomVisible = false;

            var room = FindInScene(scene, "StaticRoomRoot");
            if (room != null)
            {
                panel.roomRoot = room;
                room.gameObject.SetActive(false);
                sb.AppendLine("Room: " + room.name + " (desactivee)");
            }
            else sb.AppendLine("Room: INTROUVABLE");

            var cam = Camera.main;
            if (cam != null)
            {
                var orbit = cam.GetComponent<SplatFXOrbitCamera>();
                panel.orbitCamera = orbit;
                if (orbit != null)
                {
                    orbit.focus = null;
                    orbit.focusPoint = dyn.position + Vector3.up * 1.0f;
                    orbit.distance = 2.8f;
                    orbit.ApplyNow();
                }
                sb.AppendLine("Camera: " + cam.name + " fov=" + cam.fieldOfView);
            }
            else sb.AppendLine("Camera: INTROUVABLE");

            // Le rendu des particules n'a plus lieu d'etre : retirer la main et le focus vide.
            var hand = FindInScene(scene, "SplatFX_Hand");
            if (hand != null) UnityEngine.Object.DestroyImmediate(hand.gameObject);
            var focus = FindInScene(scene, "SplatFX_Focus");
            if (focus != null) UnityEngine.Object.DestroyImmediate(focus.gameObject);

            probe.actors = new[] { actorA, actorB };
            probe.echo = echo;
            sb.AppendLine("Panel: " + goPanel.name);
            return sb.ToString();
        }

        static void RemoveIfPresent<T>(GameObject go, StringBuilder sb) where T : Component
        {
            var c = go.GetComponent<T>();
            if (c == null) return;
            sb.AppendLine("  retirer " + typeof(T).Name);
            UnityEngine.Object.DestroyImmediate(c, true);
        }

        static TextAsset FindTemporalAsset(Gaussian4DSplatRenderer r)
        {
            if (r == null || r.m_Asset == null) return null;
            string path = AssetDatabase.GetAssetPath(r.m_Asset);
            if (string.IsNullOrEmpty(path)) return null;
            string dir = System.IO.Path.GetDirectoryName(path);
            string candidate = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(path) + "_tmp.bytes").Replace("\\", "/");
            return AssetDatabase.LoadAssetAtPath<TextAsset>(candidate);
        }

        // ------------------------------------------------------------------ diagnostic

        [MenuItem("SplatFX/Temporal Lab/3. Etat des instances (log)", priority = 22)]
        public static void LogState()
        {
            var sb = new StringBuilder();
            sb.AppendLine("── Temporal Lab state ──");
            var panel = UnityEngine.Object.FindFirstObjectByType<SplatTemporalLabPanel>();
            if (panel == null) { Debug.Log("(scene TemporalLab non ouverte)"); return; }

            void Actor(string label, SplatTemporalActor a)
            {
                if (a == null) { sb.AppendLine(label + ": (null)"); return; }
                var r = a.TargetRenderer;
                long asset = 0, work = 0, temporal = 0;
                if (r != null) r.GetGpuMemory(out asset, out work, out temporal);
                string shared = r != null ? r.SharesAssetGpuBuffers.ToString() : "n/a";
                int splats = r != null ? r.splatCount : 0;
                sb.AppendLine($"{label}: t={a.time:0.0000} playing={a.playing} speed={a.speed} rev={a.reverse} " +
                              $"frames={a.frameCount} data={(a.HasTemporalData ? "ok" : "MANQUANT")} " +
                              $"shared={shared} assetMB={asset / 1048576.0:0.0} workMB={work / 1048576.0:0.0} " +
                              $"temporalMB={temporal / 1048576.0:0.0} splats={splats}");
            }

            Actor("A", panel.actorA);
            Actor("B", panel.actorB);
            if (panel.echo == null) sb.AppendLine("echo: (non assigne)");
            else sb.AppendLine($"echo: enabled={panel.echo.echoEnabled} count={panel.echo.ActiveSliceCount} interval={panel.echo.interval} " +
                               $"offset={panel.echo.spatialOffset} decay={panel.echo.opacityDecay}");
            if (panel.echo != null)
                for (int i = 0; i < panel.echo.ActiveSliceCount; ++i)
                {
                    var s = panel.echo.SliceAt(i);
                    if (s != null) sb.AppendLine($"   slice {i}: t={s.time:0.0000} opacity={s.opacityScale:0.00} tint={s.tint}");
                }
            sb.AppendLine($"mode={panel.mode} room={panel.roomVisible} instances={panel.InstanceCount}");
            Debug.Log(sb.ToString());
        }
    }
}
