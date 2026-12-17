// ITHACA Phase 4.3 — Memory Card Lab builder.
//
// Generates a clean, self-contained XR scene for the "video card -> particles -> 4DGS"
// interaction, without touching ITHACA_PCVRLab (Phase 4.2.1) or the particle bridge lab:
//   * XR Origin (official XRI Starter Assets prefab) + UI overlay camera + XRUIInputModule
//   * a fresh instance of the existing converted_world_endpoint.ftgs 4DGS asset
//     (renderer settings copied from the Phase 4.2 PCVRLab actor; temporal actor only,
//     no competing player components)
//   * a portrait video card showing 4dgs_test_qyh.mp4 (source file untouched; centre
//     portrait crop, poster in edit mode, video loop in play mode)
//   * a 20k-particle card -> 4DGS transition bridge
//   * a small world-space control strip (status + Replay / Reset)
//
// Scene: Assets/SplatFX/Phase43/Scenes/ITHACA_MemoryCardLab.unity
// Reproducible: SplatFX/Phase 4.3/1. Build Memory Card Lab

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace SplatFX.Editor
{
    public static class IthacaMemoryCardLabBuilder
    {
        public const string PhaseDir = "Assets/SplatFX/Phase43";
        public const string ScenePath = PhaseDir + "/Scenes/ITHACA_MemoryCardLab.unity";
        public const string XrOriginPrefab = "Assets/Samples/XR Interaction Toolkit/3.5.1/Starter Assets/Prefabs/XR Origin (XR Rig).prefab";
        public const string TemplateScene = "Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity";
        public const string VideoPath = "Assets/Video/4dgs_test_qyh.mp4";
        public const string PosterPath = PhaseDir + "/Art/card_poster.png";
        public const string RenderTexturePath = PhaseDir + "/Generated/VideoCard_RT.renderTexture";
        public const string DissolveMaterialPath = PhaseDir + "/Materials/CardDissolve.mat";
        public const string FloorMaterialPath = PhaseDir + "/Materials/StageFloor.mat";
        public const string ActorAssetPath = "Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs.asset";
        public const string TemporalDataPath = "Assets/AB16_Phase6/GaussianAssets/converted_world_endpoint.ftgs_tmp.bytes";
        public const string BuildOutputDir = "Build/ITHACA_MemoryCardLab";

        const int LayerXRInteractable = 14;
        const int LayerEnvironmentCollision = 9;

        // Stage layout (metres). Viewer eyes at ~ (0, 1.36, 0) looking +Z.
        public static readonly Vector3 RigPosition = new Vector3(0f, 0f, 0f);
        public static readonly Vector3 ActorPosition = new Vector3(0.58f, 0.39f, 3.55f);
        public static readonly Quaternion ActorRotation = Quaternion.Euler(0f, 180f, 0f);
        public static readonly Vector3 CardPosition = new Vector3(-0.68f, 1.33f, 1.45f);
        public static readonly Vector3 ControlsPosition = new Vector3(0f, 0.64f, 1.40f);
        public const int ParticleCount = 20000;
        public const float CaptureTime = 0.5f;

        [MenuItem("SplatFX/Phase 4.3/1. Build Memory Card Lab", priority = 431)]
        public static void BuildMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var report = Build();
            EditorUtility.DisplayDialog("SplatFX Phase 4.3", report, "OK");
        }

        [MenuItem("SplatFX/Phase 4.3/2. Open Memory Card Lab", priority = 432)]
        public static void OpenMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (!File.Exists(ScenePath))
            {
                Build();
                return;
            }
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        [MenuItem("SplatFX/Phase 4.3/3. Add scene to build settings", priority = 433)]
        public static void RegisterSceneMenu()
        {
            RegisterScene();
        }

        [MenuItem("SplatFX/Phase 4.3/4. Build Windows x64 (Development)", priority = 434)]
        public static void BuildWindows64Menu() => BuildWindows64();

        [MenuItem("SplatFX/Phase 4.3/5. Validate scene (edit time)", priority = 435)]
        public static void ValidateMenu() => Debug.Log("[P43] Validate:\n" + ValidateScene());

        // ------------------------------------------------------------------ build

        public static string Build()
        {
            var active = SceneManager.GetActiveScene();
            if (active.isDirty)
                throw new Exception("[P43] Active scene has unsaved changes. Save or discard it before building the lab.");

            Directory.CreateDirectory(PhaseDir + "/Scenes");
            Directory.CreateDirectory(PhaseDir + "/Art");
            Directory.CreateDirectory(PhaseDir + "/Materials");
            Directory.CreateDirectory(PhaseDir + "/Generated");
            AssetDatabase.Refresh();

            var log = new StringBuilder();
            var poster = EnsurePoster(log);
            var video = AssetDatabase.LoadAssetAtPath<VideoClip>(VideoPath);
            if (video == null) throw new Exception("VideoClip introuvable: " + VideoPath);
            var rt = EnsureRenderTexture(log);
            var dissolveMat = EnsureDissolveMaterial(log);
            var floorMat = EnsureFloorMaterial(log);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // ---- environment ------------------------------------------------------
            var env = new GameObject("P43_Environment");
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "StageFloor";
            floor.transform.SetParent(env.transform, false);
            floor.transform.position = new Vector3(0f, 0f, 2f);
            floor.transform.localScale = new Vector3(4f, 1f, 4f); // 40 m x 40 m
            floor.layer = LayerEnvironmentCollision;
            var floorRenderer = floor.GetComponent<MeshRenderer>();
            floorRenderer.sharedMaterial = floorMat;
            floorRenderer.shadowCastingMode = ShadowCastingMode.Off;
            floorRenderer.receiveShadows = false;
            log.AppendLine($"environment: floor at y=0, layer {LayerEnvironmentCollision} (rig stays grounded)");

            // ---- XR Rig ------------------------------------------------------------
            var rigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(XrOriginPrefab);
            if (rigPrefab == null) throw new Exception("XR Origin prefab introuvable: " + XrOriginPrefab);
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab, scene);
            rig.name = "P43_XR Origin";
            rig.transform.position = RigPosition;
            rig.transform.rotation = Quaternion.identity;
            var cc = rig.GetComponent<CharacterController>();
            if (cc == null) cc = rig.AddComponent<CharacterController>();
            cc.height = 1.7f; cc.radius = 0.24f; cc.center = new Vector3(0f, 0.85f, 0f);
            cc.stepOffset = 0.25f; cc.slopeLimit = 50f; cc.skinWidth = 0.02f;
            if (rig.GetComponent<CharacterControllerDriver>() == null) rig.AddComponent<CharacterControllerDriver>();

            var mainCamT = FindDeep(rig.transform, "Main Camera");
            if (mainCamT == null) throw new Exception("Main Camera introuvable dans le prefab XR Rig.");
            var mainCam = mainCamT.GetComponent<Camera>();
            mainCam.tag = "MainCamera";
            mainCam.nearClipPlane = 0.05f;
            mainCam.farClipPlane = 200f;
            mainCam.fieldOfView = 60f;
            mainCam.clearFlags = CameraClearFlags.SolidColor;
            mainCam.backgroundColor = new Color(0.008f, 0.012f, 0.022f, 1f);
            mainCam.allowHDR = false;
            mainCam.allowMSAA = false;

            // UI overlay camera: the 4DGS compositor (ZTest Always) would otherwise paint over UI.
            var uiCam = BuildUiOverlayCamera(mainCam.transform);
            log.AppendLine($"XR Rig: {rig.name}, Main Camera at {mainCamT.position:F2}, UI overlay camera layered (mask={uiCam.cullingMask})");

            var uiCamData = mainCam.GetComponent<UniversalAdditionalCameraData>();
            if (uiCamData == null) uiCamData = mainCam.gameObject.AddComponent<UniversalAdditionalCameraData>();
            if (!uiCamData.cameraStack.Contains(uiCam)) uiCamData.cameraStack.Add(uiCam);

            // Desktop mirror controls (WASD / Q,E / hold right mouse).
            var desktop = rig.AddComponent<IthacaDesktopLocomotion>();
            desktop.rig = rig.transform;
            desktop.characterController = cc;
            desktop.head = mainCam.transform;

            // EventSystem + XRUIInputModule (ray/poke UI clicks from the Near-Far Interactors).
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
            var xrUi = esGo.AddComponent<XRUIInputModule>();
            xrUi.enableXRInput = true;
            xrUi.enableMouseInput = true;
            log.AppendLine("EventSystem + XRUIInputModule (XR + mouse UI input enabled)");

            // ---- 4DGS actor (fresh copy of the Phase 4.2 actor renderer) ------------
            var templateScene = EditorSceneManager.OpenScene(TemplateScene, OpenSceneMode.Additive);
            GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer templateRenderer = null;
            SplatTemporalActor templateTemporal = null;
            try
            {
                var templateRoots = templateScene.GetRootGameObjects();
                foreach (var r in templateRoots)
                {
                    if (r.name == "DynamicMemoryRoot")
                    {
                        templateRenderer = r.GetComponent<GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer>();
                        var t = r.transform.Find("P42_ActorTemporal");
                        if (t != null) templateTemporal = t.GetComponent<SplatTemporalActor>();
                    }
                }
                if (templateRenderer == null) throw new Exception("Template DynamicMemoryRoot / Gaussian4DSplatRenderer introuvable dans " + TemplateScene);

                var actorGo = new GameObject("P43_MemoryActor");
                actorGo.transform.position = ActorPosition;
                actorGo.transform.rotation = ActorRotation;
                var renderer = actorGo.AddComponent<GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer>();
                EditorUtility.CopySerialized(templateRenderer, renderer);
                renderer.name = "P43_MemoryActor";

                var actor = actorGo.AddComponent<SplatTemporalActor>();
                if (templateTemporal != null) EditorUtility.CopySerialized(templateTemporal, actor);
                actor.name = "P43_MemoryActor";
                actor.renderer = renderer;
                actor.temporalData = AssetDatabase.LoadAssetAtPath<TextAsset>(TemporalDataPath);
                if (actor.temporalData == null) throw new Exception("Temporal TextAsset introuvable: " + TemporalDataPath);
                actor.time = CaptureTime;
                actor.playing = false;
                actor.opacityScale = 0f; // hidden at idle
                actor.loopMode = SplatTemporalActor.LoopMode.Loop;
                actor.tint = Color.white;
                actor.renderOrder = 1;
                actor.resetTime = CaptureTime;
                if (actor.frameCount < 2) actor.frameCount = 121;
                log.AppendLine($"4DGS actor copied from template renderer: pos={ActorPosition:F2} rot={ActorRotation.eulerAngles:F0} asset={renderer.asset?.name}; temporal opacity=0 at idle");

                // ---- particle bridge (card -> 4DGS convergence) --------------------
                var particlesGo = new GameObject("P43_CardParticles");
                particlesGo.transform.SetParent(actorGo.transform, false);
                var bridge = particlesGo.AddComponent<SplatFXParticleBridge>();
                bridge.target = renderer;
                bridge.particleCount = ParticleCount;
                bridge.particleSize = 0.008f;
                bridge.colorMode = SplatFXParticleBridge.ColorMode.Original;
                bridge.renderMode = SplatFXParticleBridge.RenderMode.OriginalColor;
                bridge.particleOpacity = 1f;
                bridge.alphaGain = 1f;
                bridge.debugColor = new Color(1f, 0.15f, 0.75f, 1f);
                bridge.emissionMode = SplatFXParticleBridge.EmissionMode.Burst;
                bridge.simMode = SplatFXParticleBridge.SimMode.CardConverge;
                bridge.particlesPaused = false;
                bridge.lifetime = 999f;
                bridge.flightDuration = 1.25f;
                bridge.flightDelay = 0.35f;
                bridge.arcHeight = 0.45f;
                bridge.swirl = 0.35f;
                bridge.cardScatter = 0.02f;
                bridge.tint = Color.white;
                log.AppendLine($"particle bridge: count={bridge.particleCount}, flight={bridge.flightDuration}s, delay={bridge.flightDelay}s, arc={bridge.arcHeight}, swirl={bridge.swirl}");

                // ---- stage root, card, control strip, sequence ---------------------
                var stage = new GameObject("P43_MemoryCardStage");
                var card = BuildCard(stage.transform, video, rt, poster, dissolveMat, log);
                var controls = BuildControls(stage.transform, log);

                var seqGo = new GameObject("P43_MemoryCardSequence");
                seqGo.transform.SetParent(stage.transform, false);
                var seq = seqGo.AddComponent<SplatFXMemoryCardSequence>();
                seq.card = card;
                seq.particles = bridge;
                seq.actor = actor;
                seq.targetRenderer = renderer;
                seq.captureTime = CaptureTime;
                seq.cardDissolveDuration = 0.5f;
                seq.revealStartTime = 1.35f;
                seq.revealDuration = 0.7f;
                seq.particleCount = ParticleCount;
                seq.playAfterReveal = true;
                seq.loopAfterReveal = true;
                seq.enableKeyboard = true;

                var controlsComp = controls.GetComponent<SplatFXStageControls>();
                controlsComp.sequence = seq;
                log.AppendLine($"sequence: captureTime={seq.captureTime}, dissolve={seq.cardDissolveDuration}s, revealStart={seq.EffectiveRevealStart:F2}s, reveal={seq.revealDuration}s (total {seq.TotalDuration:F2}s)");
            }
            finally
            {
                if (templateScene.IsValid() && templateScene.isLoaded)
                    EditorSceneManager.CloseScene(templateScene, true);
            }

            EditorSceneManager.MarkSceneDirty(scene);
            bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
            if (!saved) throw new Exception("Failed to save scene: " + ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            RegisterScene();

            var summary = "[P43] Memory Card Lab built: " + ScenePath + "\n" + log;
            Debug.Log(summary);
            return summary;
        }

        // ------------------------------------------------------------------ assets

        static Texture2D EnsurePoster(StringBuilder log)
        {
            AssetDatabase.ImportAsset(PosterPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(PosterPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.mipmapEnabled = false;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.maxTextureSize = 1024;
                importer.SaveAndReimport();
            }
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(PosterPath);
            if (tex == null) throw new Exception("Poster introuvable: " + PosterPath);
            log.AppendLine($"poster: {PosterPath} {tex.width}x{tex.height}");
            return tex;
        }

        static RenderTexture EnsureRenderTexture(StringBuilder log)
        {
            var rt = AssetDatabase.LoadAssetAtPath<RenderTexture>(RenderTexturePath);
            if (rt == null)
            {
                rt = new RenderTexture(1280, 720, 0, RenderTextureFormat.ARGB32)
                {
                    name = "VideoCard_RT",
                    useMipMap = false,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    antiAliasing = 1,
                };
                AssetDatabase.CreateAsset(rt, RenderTexturePath);
            }
            log.AppendLine($"video RenderTexture: {RenderTexturePath} {rt.width}x{rt.height}");
            return rt;
        }

        static Material EnsureDissolveMaterial(StringBuilder log)
        {
            var shader = Shader.Find("SplatFX/UI/CardDissolve");
            if (shader == null) throw new Exception("Shader SplatFX/UI/CardDissolve introuvable.");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(DissolveMaterialPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = "CardDissolve" };
                AssetDatabase.CreateAsset(mat, DissolveMaterialPath);
            }
            mat.shader = shader;
            mat.SetFloat("_Dissolve", 0f);
            mat.SetFloat("_EdgeWidth", 0.07f);
            mat.SetColor("_EdgeColor", new Color(0.65f, 0.92f, 1f, 1f));
            mat.SetFloat("_EdgeIntensity", 1.4f);
            EditorUtility.SetDirty(mat);
            log.AppendLine("dissolve material: " + DissolveMaterialPath);
            return mat;
        }

        static Material EnsureFloorMaterial(StringBuilder log)
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) throw new Exception("Aucun shader unlit disponible pour le sol.");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(FloorMaterialPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = "StageFloor" };
                AssetDatabase.CreateAsset(mat, FloorMaterialPath);
            }
            mat.shader = shader;
            Color c = new Color(0.055f, 0.07f, 0.095f, 1f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
            EditorUtility.SetDirty(mat);
            log.AppendLine("floor material: " + FloorMaterialPath + " shader=" + shader.name);
            return mat;
        }

        // ------------------------------------------------------------------ XR / UI helpers

        static Camera BuildUiOverlayCamera(Transform camT)
        {
            var go = new GameObject("P43_UICamera");
            go.transform.SetParent(camT, false);
            var uiCam = go.AddComponent<Camera>();
            uiCam.clearFlags = CameraClearFlags.Nothing;
            uiCam.cullingMask = 1 << LayerXRInteractable;
            uiCam.depth = camT.GetComponent<Camera>().depth + 10f;
            uiCam.nearClipPlane = 0.05f;
            uiCam.farClipPlane = 50f;
            uiCam.fieldOfView = 60f;
            uiCam.allowHDR = false;
            uiCam.allowMSAA = false;
            uiCam.useOcclusionCulling = false;
            uiCam.depthTextureMode = DepthTextureMode.None;
            var listener = go.AddComponent<AudioListener>();
            listener.enabled = false;
            var data = go.AddComponent<UniversalAdditionalCameraData>();
            data.renderType = CameraRenderType.Overlay;
            data.renderPostProcessing = false;
            data.antialiasing = AntialiasingMode.None;
            data.requiresDepthTexture = false;
            data.requiresColorTexture = false;
            return uiCam;
        }

        static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            for (int i = 0; i < go.transform.childCount; i++)
                SetLayerRecursive(go.transform.GetChild(i).gameObject, layer);
        }

        static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var r = FindDeep(root.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }

        static RectTransform CreateUiRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go.GetComponent<RectTransform>();
        }

        static Text CreateText(string name, Transform parent, string text, int fontSize, Color color, TextAnchor anchor)
        {
            var rt = CreateUiRect(name, parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.text = text;
            t.fontSize = fontSize;
            t.color = color;
            t.alignment = anchor;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        static void StretchFill(RectTransform rt, float left, float bottom, float right, float top)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        // ------------------------------------------------------------------ card

        static SplatFXVideoCard BuildCard(Transform parent, VideoClip clip, RenderTexture rt, Texture2D poster, Material dissolveMat, StringBuilder log)
        {
            var root = new GameObject("P43_MemoryCard");
            root.transform.SetParent(parent, false);
            root.transform.position = CardPosition;
            root.transform.rotation = Quaternion.identity; // même convention que le panneau Phase 4.2 : forward = regard
            root.layer = LayerXRInteractable;

            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 5;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 1f;
            root.AddComponent<GraphicRaycaster>();
            var group = root.AddComponent<CanvasGroup>();
            group.alpha = 1f;
            group.interactable = true;
            group.blocksRaycasts = true;
            var rootRt = root.GetComponent<RectTransform>();
            rootRt.sizeDelta = new Vector2(520f, 925f);
            root.transform.localScale = Vector3.one * 0.001f;

            // Frame / background (also the raycast target for hover and click).
            var bg = root.AddComponent<Image>();
            bg.color = new Color(0.035f, 0.05f, 0.075f, 0.97f);
            bg.raycastTarget = true;

            // Thin accent lines around the portrait face.
            Color accent = new Color(0.45f, 0.8f, 1f, 0.95f);
            for (int i = 0; i < 4; i++)
            {
                var rtLine = CreateUiRect("Accent" + i, root.transform);
                var img = rtLine.gameObject.AddComponent<Image>();
                img.color = accent;
                img.raycastTarget = false;
                if (i == 0) { rtLine.anchorMin = new Vector2(0f, 1f); rtLine.anchorMax = new Vector2(1f, 1f); rtLine.pivot = new Vector2(0.5f, 1f); rtLine.sizeDelta = new Vector2(-16f, 4f); rtLine.anchoredPosition = new Vector2(0f, -4f); }
                else if (i == 1) { rtLine.anchorMin = new Vector2(0f, 0f); rtLine.anchorMax = new Vector2(1f, 0f); rtLine.pivot = new Vector2(0.5f, 0f); rtLine.sizeDelta = new Vector2(-16f, 4f); rtLine.anchoredPosition = new Vector2(0f, 4f); }
                else if (i == 2) { rtLine.anchorMin = new Vector2(0f, 0f); rtLine.anchorMax = new Vector2(0f, 1f); rtLine.pivot = new Vector2(0f, 0.5f); rtLine.sizeDelta = new Vector2(4f, -30f); rtLine.anchoredPosition = new Vector2(4f, 0f); }
                else { rtLine.anchorMin = new Vector2(1f, 0f); rtLine.anchorMax = new Vector2(1f, 1f); rtLine.pivot = new Vector2(1f, 0.5f); rtLine.sizeDelta = new Vector2(4f, -30f); rtLine.anchoredPosition = new Vector2(-4f, 0f); }
            }

            // Poster (edit mode + fallback) and live video RawImages share the portrait face rect.
            var posterRt = CreateUiRect("Poster", root.transform);
            StretchFill(posterRt, 8f, 15f, 8f, 15f);
            var posterImage = posterRt.gameObject.AddComponent<RawImage>();
            posterImage.texture = poster;
            posterImage.uvRect = new Rect(0f, 0f, 1f, 1f);
            posterImage.material = dissolveMat;
            posterImage.color = Color.white;
            posterImage.raycastTarget = false;
            posterImage.enabled = true;

            var videoRt = CreateUiRect("Video", root.transform);
            StretchFill(videoRt, 8f, 15f, 8f, 15f);
            var videoImage = videoRt.gameObject.AddComponent<RawImage>();
            videoImage.texture = rt;
            videoImage.uvRect = new Rect(0.341667f, 0f, 0.316667f, 1f);
            videoImage.material = dissolveMat;
            videoImage.color = Color.white;
            videoImage.raycastTarget = false;
            videoImage.enabled = false;

            // Labels above / below the card (outside the video face).
            var label = CreateText("Title", root.transform, "MEMORY CARD  ·  01", 24, new Color(0.82f, 0.92f, 1f, 1f), TextAnchor.MiddleCenter);
            var labelRt = label.rectTransform;
            labelRt.anchorMin = labelRt.anchorMax = new Vector2(0.5f, 1f);
            labelRt.pivot = new Vector2(0.5f, 0f);
            labelRt.sizeDelta = new Vector2(520f, 40f);
            labelRt.anchoredPosition = new Vector2(0f, 14f);

            var hint = CreateText("Hint", root.transform, "POINT  ·  TRIGGER / PINCH", 19, new Color(0.7f, 0.84f, 1f, 0.92f), TextAnchor.MiddleCenter);
            var hintRt = hint.rectTransform;
            hintRt.anchorMin = hintRt.anchorMax = new Vector2(0.5f, 0f);
            hintRt.pivot = new Vector2(0.5f, 1f);
            hintRt.sizeDelta = new Vector2(520f, 36f);
            hintRt.anchoredPosition = new Vector2(0f, -14f);

            var player = root.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.waitForFirstFrame = true;
            player.isLooping = true;
            player.skipOnDrop = true;
            player.audioOutputMode = VideoAudioOutputMode.None;
            player.renderMode = VideoRenderMode.RenderTexture;
            player.targetTexture = rt;
            if (clip != null)
            {
                player.source = VideoSource.VideoClip;
                player.clip = clip;
            }
            else
            {
                player.source = VideoSource.Url;
                player.url = VideoPath;
            }

            var card = root.AddComponent<SplatFXVideoCard>();
            card.videoPlayer = player;
            card.videoClip = clip;
            card.targetTexture = rt;
            card.videoImage = videoImage;
            card.posterImage = posterImage;
            card.canvasGroup = group;
            card.faceRect = posterRt;
            card.sourceUvRect = new Rect(0.341667f, 0f, 0.316667f, 1f);
            card.dissolveMaterial = dissolveMat;
            card.hoverScale = 1.035f;
            card.hoverLerp = 14f;
            card.dissolveEdgeWidth = 0.07f;
            card.dissolveEdgeColor = new Color(0.65f, 0.92f, 1f, 1f);
            card.dissolveEdgeIntensity = 1.4f;
            card.interactable = true;
            card.fallbackUrl = VideoPath;

            SetLayerRecursive(root, LayerXRInteractable);
            log.AppendLine($"card: pos={CardPosition:F2}, 0.52x0.925 m, clip={(clip != null ? clip.name : "null")}, poster={poster.width}x{poster.height}, layer {LayerXRInteractable}");
            return card;
        }

        // ------------------------------------------------------------------ controls

        static Button CreateButton(string name, Transform parent, string label, Vector2 anchor, Vector2 anchoredPos, Vector2 size, Color color)
        {
            var rt = CreateUiRect(name, parent);
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = size;
            rt.anchoredPosition = anchoredPos;
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = true;
            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.8f, 0.92f, 1f, 1f);
            colors.pressedColor = new Color(0.55f, 0.75f, 1f, 1f);
            colors.selectedColor = Color.white;
            colors.fadeDuration = 0.08f;
            btn.colors = colors;

            var txt = CreateText("Label", rt, label, 23, Color.white, TextAnchor.MiddleCenter);
            StretchFill(txt.rectTransform, 0f, 0f, 0f, 0f);
            return btn;
        }

        static GameObject BuildControls(Transform parent, StringBuilder log)
        {
            var root = new GameObject("P43_StageControls");
            root.transform.SetParent(parent, false);
            root.transform.position = ControlsPosition;
            root.transform.rotation = Quaternion.identity;
            root.layer = LayerXRInteractable;
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 4;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 1f;
            root.AddComponent<GraphicRaycaster>();
            var rt = root.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(980f, 150f);
            root.transform.localScale = Vector3.one * 0.001f;
            var bg = root.AddComponent<Image>();
            bg.color = new Color(0.02f, 0.03f, 0.055f, 0.62f);
            bg.raycastTarget = true;

            var status = CreateText("Status", root.transform, "READY  ·  point + trigger the memory card", 25, new Color(0.86f, 0.94f, 1f, 1f), TextAnchor.MiddleCenter);
            var srt = status.rectTransform;
            srt.anchorMin = new Vector2(0f, 0.42f);
            srt.anchorMax = new Vector2(1f, 1f);
            srt.offsetMin = new Vector2(12f, 0f);
            srt.offsetMax = new Vector2(-12f, -8f);

            var replay = CreateButton("BTN_Replay", root.transform, "REPLAY", new Vector2(0.5f, 0f), new Vector2(-135f, 16f), new Vector2(240f, 52f), new Color(0.13f, 0.24f, 0.38f, 0.96f));
            var reset = CreateButton("BTN_Reset", root.transform, "RESET", new Vector2(0.5f, 0f), new Vector2(135f, 16f), new Vector2(240f, 52f), new Color(0.17f, 0.19f, 0.25f, 0.96f));

            var controls = root.AddComponent<SplatFXStageControls>();
            controls.statusText = status;
            controls.replayButton = replay;
            controls.resetButton = reset;

            SetLayerRecursive(root, LayerXRInteractable);
            log.AppendLine($"controls: status + REPLAY / RESET at {ControlsPosition:F2}, 0.98x0.15 m");
            return root;
        }

        // ------------------------------------------------------------------ build settings / player

        public static void RegisterScene()
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (!scenes.Exists(s => s.path == ScenePath))
            {
                scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
                EditorBuildSettings.scenes = scenes.ToArray();
                Debug.Log("[P43] scene added to build settings: " + ScenePath);
            }
        }

        public static void BuildWindows64() => BuildWindows64To(BuildOutputDir);

        public static void BuildWindows64To(string outDir)
        {
            Directory.CreateDirectory(outDir);
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(outDir, "ITHACA_MemoryCardLab.exe").Replace('\\', '/'),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development,
            };
            var report = BuildPipeline.BuildPlayer(options);
            var sum = report.summary;
            Debug.Log($"[P43] Build {sum.result}: {sum.totalSize / (1024f * 1024f):F1} MB, errors={sum.totalErrors}, warnings={sum.totalWarnings}, output={sum.outputPath}");
            if (sum.result != BuildResult.Succeeded) throw new Exception("Build failed: " + sum.result);
        }

        // ------------------------------------------------------------------ validation

        public static string ValidateScene()
        {
            var scene = SceneManager.GetActiveScene();
            var sb = new StringBuilder();
            if (scene.path != ScenePath) return $"active scene is '{scene.path}', expected '{ScenePath}'";
            var seq = UnityEngine.Object.FindFirstObjectByType<SplatFXMemoryCardSequence>();
            var card = UnityEngine.Object.FindFirstObjectByType<SplatFXVideoCard>();
            var bridge = UnityEngine.Object.FindFirstObjectByType<SplatFXParticleBridge>();
            var actor = UnityEngine.Object.FindFirstObjectByType<SplatTemporalActor>();
            var rig = GameObject.Find("P43_XR Origin");
            var mainCam = Camera.main;
            var uiCam = GameObject.Find("P43_UICamera");
            var es = UnityEngine.Object.FindFirstObjectByType<EventSystem>();
            sb.AppendLine($"scene={scene.path}");
            sb.AppendLine($"sequence={(seq != null)} card={(card != null)} bridge={(bridge != null)} actor={(actor != null)} rig={(rig != null)} mainCam={(mainCam != null)} uiCam={(uiCam != null)} eventSystem={(es != null)}");
            if (seq != null)
            {
                sb.AppendLine($"refs: card={(seq.card != null)} particles={(seq.particles != null)} actor={(seq.actor != null)} renderer={(seq.targetRenderer != null)}");
                sb.AppendLine($"phase={seq.phase} captureTime={seq.captureTime} totalDuration={seq.TotalDuration:F2}s particleCount={seq.particleCount}");
            }
            if (card != null)
            {
                sb.AppendLine($"card: clip={(card.videoClip != null ? card.videoClip.name : "null")} rt={(card.targetTexture != null ? card.targetTexture.width + "x" + card.targetTexture.height : "null")} poster={(card.posterImage != null && card.posterImage.texture != null)} layer={card.gameObject.layer}");
            }
            if (bridge != null)
            {
                sb.AppendLine($"bridge: target={(bridge.target != null)} count={bridge.particleCount} simMode={bridge.simMode} particles={bridge.ActiveParticleCount}");
            }
            if (actor != null)
            {
                sb.AppendLine($"actor: asset={(actor.renderer != null && actor.renderer.asset != null ? actor.renderer.asset.name : "null")} time={actor.time} opacity={actor.opacityScale} playing={actor.playing} pos={actor.transform.position:F2} rot={actor.transform.rotation.eulerAngles:F0}");
            }
            if (mainCam != null)
            {
                var data = mainCam.GetComponent<UniversalAdditionalCameraData>();
                sb.AppendLine($"mainCam: gpu={SystemInfo.graphicsDeviceType} stack={(data != null ? data.cameraStack.Count : -1)} clear={mainCam.clearFlags} pos={mainCam.transform.position:F2}");
            }
            var rigComp = rig != null ? rig.GetComponent<UnityEngine.XR.Interaction.Toolkit.Interactors.NearFarInteractor>() : null;
            var interactors = UnityEngine.Object.FindObjectsByType<UnityEngine.XR.Interaction.Toolkit.Interactors.NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            sb.AppendLine($"nearFarInteractors={interactors.Length} uiInteraction={System.Array.FindAll(interactors, i => i.enableUIInteraction).Length}");
            if (card != null && mainCam != null)
            {
                Vector3 sp = mainCam.WorldToScreenPoint(card.transform.position);
                sb.AppendLine($"card screen pos={sp} visible={(sp.z > 0 && sp.x >= 0 && sp.x <= mainCam.pixelWidth && sp.y >= 0 && sp.y <= mainCam.pixelHeight)}");
            }
            return sb.ToString();
        }
    }
}
