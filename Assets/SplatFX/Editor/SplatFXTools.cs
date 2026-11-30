// SplatFX - Outils editeur
//
//   1. Construction de la scene Playground (copie non destructive de la scene
//      d'integration, puis ajout du materiel interactif).
//   2. Suivi des modifications apportees au PAQUET : le projet n'a aucun systeme
//      de gestion de versions (pas de .git, git absent du PATH). Les deux fichiers
//      du paquet touches par SplatFX sont donc miroites dans Assets/ (arbre
//      normalement versionne) avec une empreinte SHA-256 et les points d'ancrage
//      exacts, pour qu'une mise a jour du paquet ne les fasse pas disparaitre en
//      silence.
//
// Menu : SplatFX / ...

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SplatFX.EditorTools
{
    public static class SplatFXTools
    {
        // ------------------------------------------------------------------ scene

        const string SourceScenePath = "Assets/AB16_Phase63/Scenes/AB16_Dorm_Integration.unity";
        const string PlaygroundDir = "Assets/SplatFX/Scenes";
        const string PlaygroundScenePath = PlaygroundDir + "/SplatFX_Playground.unity";

        [MenuItem("SplatFX/Playground/Creer la scene Playground", priority = 10)]
        public static void CreatePlaygroundScene()
        {
            if (!File.Exists(SourceScenePath))
            {
                EditorUtility.DisplayDialog("SplatFX", "Scene source introuvable :\n" + SourceScenePath, "OK");
                return;
            }
            if (!AssetDatabase.IsValidFolder(PlaygroundDir))
                AssetDatabase.CreateFolder("Assets/SplatFX", "Scenes");

            if (File.Exists(PlaygroundScenePath))
            {
                if (!EditorUtility.DisplayDialog("SplatFX",
                        "La scene Playground existe deja.\nLa remplacer ?", "Remplacer", "Annuler"))
                    return;
                AssetDatabase.DeleteAsset(PlaygroundScenePath);
            }

            if (!AssetDatabase.CopyAsset(SourceScenePath, PlaygroundScenePath))
            {
                Debug.LogError("SplatFX: copie de la scene impossible.");
                return;
            }
            AssetDatabase.Refresh();

            var scene = EditorSceneManager.OpenScene(PlaygroundScenePath, OpenSceneMode.Single);
            string report = AddRigToCurrentScene();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);

            Debug.Log("SplatFX: scene Playground creee -> " + PlaygroundScenePath + "\n" + report);
            EditorUtility.DisplayDialog("SplatFX",
                "Scene Playground creee :\n" + PlaygroundScenePath + "\n\n" + report, "OK");
        }

        [MenuItem("SplatFX/Playground/Ajouter le materiel a la scene courante", priority = 11)]
        public static void AddRigMenu()
        {
            string report = AddRigToCurrentScene();
            var scene = EditorSceneManager.GetActiveScene();
            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log("SplatFX: " + report);
            EditorUtility.DisplayDialog("SplatFX", report, "OK");
        }

        /// <summary>Ajoute (ou met a jour) le materiel interactif dans la scene ouverte.</summary>
        static string AddRigToCurrentScene()
        {
            var sb = new StringBuilder();
            var actorGo = GameObject.Find("DynamicMemoryRoot");
            if (actorGo == null)
                return "DynamicMemoryRoot introuvable : rien n'a ete ajoute.";

            var controller = actorGo.GetComponent<SplatFXController>();
            if (controller == null)
            {
                controller = actorGo.AddComponent<SplatFXController>();
                sb.AppendLine("- SplatFXController ajoute sur DynamicMemoryRoot");
            }
            if (controller.target == null)
                controller.target = actorGo.GetComponent<GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer>();

            // Etat de depart sur : rien de deplace, tout revele.
            controller.effectMode = SplatFXController.EffectMode.None;
            controller.positionEnable = false;
            controller.coverageSource = SplatFXController.CoverageSource.MeasuredPerFrame;
            controller.enable = true;
            controller.progress = 1f;

            // Main virtuelle.
            var handGo = GameObject.Find("SplatFX_Hand");
            if (handGo == null)
            {
                handGo = new GameObject("SplatFX_Hand");
                sb.AppendLine("- SplatFX_Hand cree");
            }
            var hand = handGo.GetComponent<SplatFXHand>();
            if (hand == null) hand = handGo.AddComponent<SplatFXHand>();
            if (hand.viewCamera == null) hand.viewCamera = Camera.main;
            if (GameObject.Find("SplatFX_Hand/__HandVisual") == null)
                hand.EnsureVisual();
            handGo.transform.position = actorGo.transform.position + Vector3.up * 1.1f;
            controller.interactionOrigin = handGo.transform;

            // Camera orbitale.
            var cam = Camera.main;
            if (cam != null)
            {
                var orbit = cam.GetComponent<SplatFXOrbitCamera>();
                if (orbit == null)
                {
                    orbit = cam.gameObject.AddComponent<SplatFXOrbitCamera>();
                    sb.AppendLine("- SplatFXOrbitCamera ajoute sur MainCamera");
                }
                orbit.focus = actorGo.transform;
                orbit.interactive = true;
            }

            // Panneau.
            var pgGo = GameObject.Find("SplatFX_Playground");
            if (pgGo == null)
            {
                pgGo = new GameObject("SplatFX_Playground");
                sb.AppendLine("- SplatFX_Playground cree");
            }
            var pg = pgGo.GetComponent<SplatFXPlayground>();
            if (pg == null) pg = pgGo.AddComponent<SplatFXPlayground>();
            pg.controller = controller;
            pg.hand = hand;
            pg.orbitCamera = cam != null ? cam.GetComponent<SplatFXOrbitCamera>() : null;
            pg.character = actorGo.transform;
            pg.endpointPlayer = actorGo.GetComponent<AB16Phase6.AB16EndpointPlayer>();

            sb.AppendLine("- main : " + handGo.transform.position.ToString("F2"));
            sb.AppendLine("- origine d'interaction assignee au controleur");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ paquet

        const string PatchDir = "Assets/SplatFX/PackagePatches";
        const string MirrorDir = PatchDir + "/upstream";
        const string ManifestPath = PatchDir + "/ithaca-4dgs-patch.json";

        // Suffixe volontairement NON compilable : un miroir .cs sous Assets/ serait
        // compile par Unity dans Assembly-CSharp et creerait un type en double
        // (CS0433 'exists in both Assembly-CSharp and GaussianSplatting4D'). C'est
        // exactement ce qui s'est produit avec la premiere version de ce miroir.
        const string MirrorSuffix = ".mirror";

        static readonly string[] TrackedPackageFiles =
        {
            "Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/SplatFXHook.cs",
            "Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
            // Phase 4.1 : teinte par renderer (echo temporel, actor B) + partage des buffers
            // d'asset immuables. Le miroir .shader.mirror n'est pas compile par Unity.
            "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/RenderGaussianSplats.shader",
        };

        // Points d'ancrage qui doivent rester presents dans le paquet.
        static readonly (string file, string marker, string why)[] Anchors =
        {
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
             "SplatFXHook.afterViewData4D?.Invoke(",
             "appel du hook entre CalcViewData et DrawProcedural"),
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
             "internal GraphicsBuffer FXViewDataBuffer => m_GpuView;",
             "acces au buffer de vue pour le hook"),
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
             "internal GraphicsBuffer FXPosDisplacedBuffer => m_GpuPosDisplaced;",
             "acces au buffer de positions pour le hook"),
            // --- Phase 4.1 : instances temporelles multiples ---
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
             "public bool m_ShareAssetGpuBuffers = false;",
             "partage opt-in des buffers d'asset immuables entre instances"),
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
             "internal static class GaussianSplatGpuAssetCache",
             "cache a compteur de references des buffers d'asset"),
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Runtime/Gaussian4DSplatRenderer.cs",
             "public bool m_TemporalBufferExternal = false;",
             "buffer temporel fourni par l'appelant : ne pas le detruire"),
            ("Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/RenderGaussianSplats.shader",
             "if (_SplatTint.w > 0.5)",
             "teinte par renderer, inchangee quand l'uniforme n'est pas lie (chemin 3D)"),
        };

        [MenuItem("SplatFX/Paquet/Enregistrer l'empreinte des modifications", priority = 40)]
        public static void StampManifest()
        {
            string msg = StampManifestCore();
            Debug.Log("SplatFX: " + msg);
            EditorUtility.DisplayDialog("SplatFX", msg, "OK");
        }

        /// <summary>Ecrit le manifeste + le miroir sous Assets/. Retourne un compte rendu.</summary>
        public static string StampManifestCore()
        {
            Directory.CreateDirectory(PatchDir);
            Directory.CreateDirectory(MirrorDir);

            var entries = new List<string>();
            foreach (var rel in TrackedPackageFiles)
            {
                if (!File.Exists(rel))
                {
                    Debug.LogError("SplatFX: fichier de paquet introuvable : " + rel);
                    continue;
                }
                string text = File.ReadAllText(rel);
                string hash = Sha256(rel);
                // Miroir dans Assets/ : c'est cet arbre-la qui serait versionne.
                string mirror = MirrorDir + "/" + Path.GetFileName(rel) + MirrorSuffix;
                File.Copy(rel, mirror, true);
                entries.Add($"    {{ \"path\": \"{Escape(rel)}\", \"sha256\": \"{hash}\", " +
                            $"\"bytes\": {new FileInfo(rel).Length}, \"mirror\": \"{Escape(mirror)}\" }}");
            }

            var anchorLines = new List<string>();
            foreach (var a in Anchors)
            {
                bool ok = File.Exists(a.file) && File.ReadAllText(a.file).Contains(a.marker);
                anchorLines.Add($"    {{ \"file\": \"{Escape(a.file)}\", \"marker\": \"{Escape(a.marker)}\", " +
                                $"\"present\": {(ok ? "true" : "false")}, \"why\": \"{Escape(a.why)}\" }}");
            }

            var json = new StringBuilder();
            json.AppendLine("{");
            json.AppendLine("  \"note\": \"Le projet n'a aucun systeme de gestion de versions. " +
                            "Ce manifeste + le miroir sous Assets/ sont la trace des modifications " +
                            "apportees au paquet com.frenchtouchfactory.ithaca-4dgs.\",");
            json.AppendLine("  \"generatedUtc\": \"" + DateTime.UtcNow.ToString("o") + "\",");
            json.AppendLine("  \"package\": \"com.frenchtouchfactory.ithaca-4dgs\",");
            json.AppendLine("  \"files\": [");
            json.AppendLine(string.Join(",\n", entries));
            json.AppendLine("  ],");
            json.AppendLine("  \"anchors\": [");
            json.AppendLine(string.Join(",\n", anchorLines));
            json.AppendLine("  ]");
            json.AppendLine("}");
            File.WriteAllText(ManifestPath, json.ToString(), new UTF8Encoding(false));
            AssetDatabase.Refresh();

            return "manifeste ecrit -> " + ManifestPath + " (" + TrackedPackageFiles.Length + " fichiers miroites)";
        }

        [MenuItem("SplatFX/Paquet/Verifier les modifications", priority = 41)]
        public static void VerifyManifest()
        {
            var sb = new StringBuilder();
            if (!File.Exists(ManifestPath))
            {
                sb.AppendLine("Aucun manifeste : lancer d'abord 'Enregistrer l'empreinte'.");
                Debug.LogWarning("SplatFX: " + sb);
                EditorUtility.DisplayDialog("SplatFX", sb.ToString(), "OK");
                return;
            }

            foreach (var a in Anchors)
            {
                bool ok = File.Exists(a.file) && File.ReadAllText(a.file).Contains(a.marker);
                sb.AppendLine((ok ? "[OK]   " : "[PERDU] ") + a.why);
            }

            var manifest = File.ReadAllText(ManifestPath);
            foreach (var rel in TrackedPackageFiles)
            {
                string mirror = MirrorDir + "/" + Path.GetFileName(rel) + MirrorSuffix;
                if (!File.Exists(mirror)) { sb.AppendLine("[MIRROIR MANQUANT] " + mirror); continue; }
                string a = Sha256(rel), b = Sha256(mirror);
                if (a == b) sb.AppendLine("[IDENTIQUE] " + Path.GetFileName(rel));
                else sb.AppendLine("[DIFFERENT] " + Path.GetFileName(rel) + " (le paquet a change depuis l'empreinte)");
            }

            bool anchorsOk = true;
            foreach (var a in Anchors)
                if (!File.Exists(a.file) || !File.ReadAllText(a.file).Contains(a.marker)) anchorsOk = false;

            if (!anchorsOk)
            {
                sb.AppendLine();
                sb.AppendLine("Au moins un point d'ancrage a disparu (mise a jour du paquet ?).");
                sb.AppendLine("Relancer 'Ajouter le materiel a la scene' ne suffit pas : il faut " +
                              "re-appliquer les 3 insertions decrites dans le manifeste.");
            }

            Debug.Log("SplatFX: verification\n" + sb);
            EditorUtility.DisplayDialog("SplatFX", sb.ToString(), "OK");
        }

        [MenuItem("SplatFX/Paquet/Restaurer le miroir dans le paquet", priority = 42)]
        public static void RestoreFromMirror()
        {
            if (!EditorUtility.DisplayDialog("SplatFX",
                    "Ecraser les 2 fichiers du paquet par le miroir sous Assets/ ?\n" +
                    "A faire apres une mise a jour du paquet, en connaissance de cause.", "Ecraser", "Annuler"))
                return;
            foreach (var rel in TrackedPackageFiles)
            {
                string mirror = MirrorDir + "/" + Path.GetFileName(rel) + MirrorSuffix;
                if (!File.Exists(mirror)) { Debug.LogWarning("SplatFX: miroir manquant " + mirror); continue; }
                File.Copy(mirror, rel, true);
                Debug.Log("SplatFX: restaure " + rel);
            }
            AssetDatabase.Refresh();
        }

        // ------------------------------------------------------------------ utils

        static string Sha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            byte[] h = sha.ComputeHash(fs);
            var sb = new StringBuilder(h.Length * 2);
            foreach (byte b in h) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        static string Escape(string s) => s == null ? "" : s.Replace("\\", "/").Replace("\"", "'");
    }
}
