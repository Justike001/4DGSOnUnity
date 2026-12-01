// ITHACA Phase 4.2 — builds Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity from the validated
// AB16_Dorm_Integration scene. Re-runnable: every generated object is named with a marker
// prefix and removed before being rebuilt, so the scene can be regenerated after the collision
// mesh or the frozen actor mesh is regenerated.
//
// What it does (and deliberately does NOT do):
//  * keeps the original gaussian renderers, URP asset, renderer features, quality settings and
//    the F2 quality path untouched (no renderer settings are modified anywhere in this file);
//  * moves the room's gaussian renderer under a GaussianVisual child so the hierarchy matches
//    the phase spec (StaticRoomRoot / GaussianVisual / CollisionRoot) without touching the asset;
//  * adds a non-convex MeshCollider room shell on its own physics layer, invisible by default;
//  * builds the XR Origin from the official XRI Starter Assets prefab and positions it at a
//    validated spawn point;
//  * builds L0/L1 actor proxies from the actor's real bounds, and attaches the L2 frozen mesh
//    when the generated asset is present;
//  * builds the world-space test panel and the head-mounted debug HUD.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace SplatFX.Editor
{
    public static class IthacaPCVRLabBuilder
    {
        public const string TargetScene = "Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity";
        public const string SourceScene = "Assets/AB16_Phase63/Scenes/AB16_Dorm_Integration.unity";
        public const string TemporalLabScene = "Assets/SplatFX/Scenes/SplatFX_TemporalLab.unity";
        public const string ParticleLabScene = "Assets/SplatFX/Scenes/SplatFX_ParticleBridgeLab.unity";
        public const string XrOriginPrefab = "Assets/Samples/XR Interaction Toolkit/3.5.1/Starter Assets/Prefabs/XR Origin (XR Rig).prefab";
        public const string Marker = "P42_";

        const int LayerGaussianEnvironment = 8;
        const int LayerEnvironmentCollision = 9;
        const int LayerPlayerBody = 10;
        const int LayerMemoryInteraction = 11;
        const int LayerMemoryFrozenMesh = 12;
        const int LayerTeleportSurface = 13;
        const int LayerXRInteractable = 14;
        const int LayerDebugView = 15;

        // Phase 6.3 spatial alignment (measured): floor plane and robust room volume.
        const float FloorY = -0.0393f;

        [MenuItem("SplatFX/Phase 4.2/2. Build ITHACA_PCVRLab scene", priority = 421)]
        public static void BuildMenu()
        {
            Build();
        }

        [MenuItem("SplatFX/Phase 4.2/3. Validate collision mesh bounds", priority = 422)]
        public static void ValidateCollisionMenu()
        {
            Debug.Log(DescribeCollisionMeshes());
        }

        public static string Build()
        {
            var log = new System.Text.StringBuilder();
            log.AppendLine("[ITHACA 4.2] Building ITHACA_PCVRLab");

            var active = SceneManager.GetActiveScene();
            if (active.path != SourceScene)
            {
                if (active.isDirty) EditorSceneManager.SaveOpenScenes();
                EditorSceneManager.OpenScene(SourceScene, OpenSceneMode.Single);
            }
            if (File.Exists(TargetScene) == false)
                Directory.CreateDirectory(Path.GetDirectoryName(TargetScene));
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), TargetScene);

            Scene scene = SceneManager.GetActiveScene();
            PrepareMaterials(log);

            // ---- room hierarchy -------------------------------------------------
            GameObject roomRoot = FindRoot(scene, "StaticRoomRoot");
            if (roomRoot == null) throw new Exception("StaticRoomRoot not found");
            var gaussianRenderer = roomRoot.GetComponent<GaussianSplatting4D.Runtime.GaussianSplatRenderer>();
            if (gaussianRenderer == null)
                gaussianRenderer = roomRoot.GetComponentInChildren<GaussianSplatting4D.Runtime.GaussianSplatRenderer>(true);
            if (gaussianRenderer == null) throw new Exception("StaticRoomRoot has no GaussianSplatRenderer");

            // Phase 4.2.1: never destroy/duplicate the renderer component (Phase 4.2's copy+destroy
            // failed with "Can't remove GaussianSplatRenderer because AB16StaticQualityMode depends on
            // it", leaving two renderers). Instead rename the existing root to GaussianVisual, create
            // a fresh empty StaticRoomRoot above it and reparent — component references are preserved.
            Transform gaussianVisual;
            if (roomRoot.GetComponent<GaussianSplatting4D.Runtime.GaussianSplatRenderer>() != null)
            {
                roomRoot.name = "GaussianVisual";
                gaussianVisual = roomRoot.transform;
                var newRoot = new GameObject("StaticRoomRoot");
                if (roomRoot.transform.parent != null)
                    newRoot.transform.SetParent(roomRoot.transform.parent, false);
                newRoot.transform.position = roomRoot.transform.position;
                newRoot.transform.rotation = roomRoot.transform.rotation;
                newRoot.transform.localScale = roomRoot.transform.localScale;
                gaussianVisual.SetParent(newRoot.transform, true);
                roomRoot = newRoot;
                log.AppendLine("  hierarchy: renamed original root to GaussianVisual, new StaticRoomRoot above it (no component copy)");
            }
            else
            {
                gaussianVisual = GetOrCreateChild(roomRoot.transform, "GaussianVisual", removeMarker: false);
            }
            gaussianVisual.gameObject.layer = LayerGaussianEnvironment;
            roomRoot.layer = LayerDefaultOr(roomRoot, "Default");

            Transform collisionRoot = GetOrCreateChild(roomRoot.transform, "CollisionRoot", removeMarker: false);

            Mesh geoMesh = LoadCollisionMesh("room_F1_geo005");
            Mesh indoorMesh = LoadCollisionMesh("room_F3_indoor_fill005");
            Mesh primary = indoorMesh != null ? indoorMesh : geoMesh;

            var collision = BuildCollisionMeshObject(collisionRoot, "RoomCollisionMesh", primary, opaqueMaterial, log);
            var geoOnly = BuildCollisionMeshObject(collisionRoot, "RoomCollisionMesh_GeoOnly", geoMesh, opaqueMaterial, log);
            if (geoOnly != null) geoOnly.gameObject.SetActive(false);
            var collisionCollider = collision != null ? collision.GetComponent<MeshCollider>() : null;

            Transform patches = GetOrCreateChild(collisionRoot, "LocalCollisionPatches", removeMarker: false);

            // Floor fallback: a thin box under the room. The scan leaves 25-30% of the floor
            // without geometry at 0.05 m voxel resolution, so this is enabled: it is the
            // documented "FloorFallback (only when necessary)" of the phase spec, and it sits
            // 1 cm below the reconstructed floor plane so the collision mesh stays authoritative.
            var floorGo = FindChild(collisionRoot, "FloorFallback");
            if (floorGo == null)
            {
                floorGo = new GameObject("FloorFallback").transform;
                floorGo.SetParent(collisionRoot, false);
            }
            floorGo.position = new Vector3(3.156f, FloorY - 0.06f, 2.865f);
            var floorBox = floorGo.GetComponent<BoxCollider>();
            if (floorBox == null) floorBox = floorGo.gameObject.AddComponent<BoxCollider>();
            floorBox.size = new Vector3(4.7f, 0.1f, 6.0f);
            floorBox.center = Vector3.zero;
            floorGo.gameObject.layer = LayerEnvironmentCollision;
            floorGo.gameObject.SetActive(true);
            log.AppendLine("  FloorFallback enabled at y=" + (FloorY - 0.06f).ToString("F3") + " (top at " + (FloorY - 0.01f).ToString("F3") + ")");

            // Phase 4.2.1: build the hybrid box proxies from the visible gaussians and make them the
            // default collision set (the auto voxel mesh leaves no standable floor inside the room).
            var hybridBuilt = IthacaHybridCollision.BuildInto(collisionRoot, out string hybridReport);
            log.AppendLine(hybridReport);
            var hybridDefault = hybridBuilt != null ? hybridBuilt.transform : null;
            if (hybridDefault != null)
            {
                hybridDefault.gameObject.SetActive(true);
                if (collision != null) collision.SetActive(false);
                if (geoOnly != null) geoOnly.SetActive(false);
                floorGo.gameObject.SetActive(false);
                Physics.SyncTransforms();
                log.AppendLine("  hybrid collision is the default set (auto mesh off, floor fallback off)");
            }

            // ---- camera ---------------------------------------------------------
            GameObject oldCamRoot = FindRoot(scene, "MainCamera");
            if (oldCamRoot != null)
            {
                var cam = oldCamRoot.GetComponent<Camera>();
                if (cam != null) cam.enabled = false;
                var orbit = oldCamRoot.GetComponent<SplatFXOrbitCamera>();
                if (orbit != null) orbit.enabled = false;
                var listener = oldCamRoot.GetComponent<AudioListener>();
                if (listener != null) listener.enabled = false;
                oldCamRoot.SetActive(false);
                log.AppendLine("  old MainCamera deactivated (single active camera rule)");
            }

            // ---- XR Origin ------------------------------------------------------
            // The spawn must be a *validated* point: the phase spec forbids shrinking the room or
            // the player to make a bad spawn fit, so the spawn is searched for instead.
            Vector3 spawn = FindSpawnPoint(collisionCollider, log);
            // Face down the room's long axis towards the door: from most standing spots this frames
            // the beds, the actor and the entrance in one view.
            Vector3 toDoor = new Vector3(1.576f, 0f, 0.610f) - new Vector3(spawn.x, 0f, spawn.z);
            Vector3 toCentre = toDoor.sqrMagnitude > 0.5f ? toDoor : (new Vector3(3.156f, 0f, 2.865f) - new Vector3(spawn.x, 0f, spawn.z));
            if (toCentre.sqrMagnitude < 0.01f) toCentre = Vector3.forward;
            Quaternion spawnRotation = Quaternion.LookRotation(toCentre.normalized, Vector3.up);
            GameObject xrRoot = BuildXrRig(scene, spawn, spawnRotation, log);

            // ---- actor proxies + FX --------------------------------------------
            GameObject memoryRoot = FindRoot(scene, "DynamicMemoryRoot");
            var actor4d = memoryRoot != null ? memoryRoot.GetComponent<GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer>() : null;

            var actor = BuildTemporalActor(memoryRoot, actor4d, log);
            var echo = BuildEcho(actor, log);
            var fx = BuildFxHost(memoryRoot, actor4d, log);
            var dust = BuildDust(memoryRoot, actor4d, log);
            var proxies = BuildActorProxies(memoryRoot, actor4d, actor, fx, log);

            // ---- debug view, panel, HUD ----------------------------------------
            var debugView = GetOrAdd<IthacaPhysicsDebugView>(roomRoot);
            debugView.gaussianRenderer = gaussianRenderer;
            debugView.collisionRenderer = collision != null ? collision.GetComponent<MeshRenderer>() : null;
            debugView.collisionFilter = collision != null ? collision.GetComponent<MeshFilter>() : null;
            debugView.collisionCollider = collision != null ? collision.GetComponent<MeshCollider>() : null;
            debugView.opaqueMaterial = opaqueMaterial;
            debugView.transparentMaterial = transparentMaterial;
            debugView.wireMaterial = wireMaterial;
            debugView.walkMaterial = walkMaterial;
            debugView.mode = IthacaPhysicsDebugView.ViewMode.GaussianOnly;
            debugView.walkLayerMask = 1 << LayerEnvironmentCollision;

            var hud = BuildHud(xrRoot, log);
            // Phase 4.2.1: collision set switch + player safety (reset spawn, teleport depenetration)
            var collisionSwitchGo = FindRoot(scene, Marker + "CollisionMode");
            if (collisionSwitchGo != null) UnityEngine.Object.DestroyImmediate(collisionSwitchGo);
            collisionSwitchGo = new GameObject(Marker + "CollisionMode");
            var collisionSwitch = collisionSwitchGo.AddComponent<IthacaCollisionModeSwitch>();
            collisionSwitch.autoMeshSet = collision;
            var hybridRoot = FindChild(collisionRoot, "HybridCollision");
            collisionSwitch.hybridSet = hybridRoot != null ? hybridRoot.gameObject : null;
            collisionSwitch.floorFallback = floorGo.gameObject;
            collisionSwitch.hybridAvailable = hybridRoot != null;
            collisionSwitch.mode = hybridRoot != null ? IthacaCollisionModeSwitch.Mode.Hybrid
                                                      : IthacaCollisionModeSwitch.Mode.AutoMesh;

            var spawnMarker = FindRoot(scene, Marker + "SpawnPoint");
            if (spawnMarker == null) spawnMarker = new GameObject(Marker + "SpawnPoint");
            spawnMarker.transform.position = spawn + Vector3.up * 0.02f;
            spawnMarker.transform.rotation = Quaternion.Euler(0f, spawnRotation.eulerAngles.y, 0f);

            var safety = GetOrAdd<IthacaPlayerSafety>(xrRoot);
            safety.xrOrigin = xrRoot.transform;
            safety.controller = xrRoot.GetComponent<CharacterController>();
            safety.spawnPoint = spawnMarker.transform;
            safety.spawnPosition = spawnMarker.transform.position;
            safety.environmentLayer = LayerEnvironmentCollision;

            var panel = BuildTestPanel(scene, spawn, toCentre.normalized, actor, echo, fx, dust, debugView, hud, proxies, xrRoot,
                                       collisionSwitch, safety, log);
            BuildUiOverlayCamera(xrRoot, log);

            // ---- desktop locomotion --------------------------------------------
            var desktop = GetOrAdd<IthacaDesktopLocomotion>(xrRoot);
            desktop.rig = xrRoot.transform;
            desktop.characterController = xrRoot.GetComponent<CharacterController>();
            var xrCam = FindDeep(xrRoot.transform, "Main Camera");
            desktop.head = xrCam != null ? xrCam : null;

            // ---- teleport surfaces ---------------------------------------------
            BuildTeleportArea(collisionRoot, log);

            // ---- desktop physics validation harness -----------------------------
            var validatorGo = FindRoot(scene, Marker + "PhysicsValidator");
            if (validatorGo != null) UnityEngine.Object.DestroyImmediate(validatorGo);
            validatorGo = new GameObject(Marker + "PhysicsValidator");
            var validator = validatorGo.AddComponent<IthacaPhysicsValidator>();
            validator.xrOrigin = xrRoot.transform;
            validator.rigController = xrRoot.GetComponent<CharacterController>();
            validator.head = xrCam;
            validator.roomCollider = collision != null ? collision.GetComponent<MeshCollider>() : null;
            validator.floorFallback = floorGo.GetComponent<Collider>();
            validator.proxies = proxies;
            validator.spawnPoint = spawnMarker.transform;
            validator.runOnStart = false;
            log.AppendLine("  physics validator attached (run from Play Mode: IthacaPhysicsValidator.Begin)");

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, TargetScene);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            log.AppendLine($"  saved {TargetScene}");
            log.AppendLine($"  XR Origin at {spawn:F3}  (floor {FloorY:F3})");
            Debug.Log(log.ToString());
            return log.ToString();
        }

        // ------------------------------------------------------------------ helpers

        static int LayerDefaultOr(GameObject go, string name)
        {
            int l = LayerMask.NameToLayer(name);
            return l >= 0 ? l : go.layer;
        }

        static T GetOrAdd<T>(GameObject go) where T : Component
        {
            var c = go.GetComponent<T>();
            if (c == null) c = go.AddComponent<T>();
            return c;
        }

        static GameObject FindRoot(Scene scene, string name)
        {
            foreach (var go in scene.GetRootGameObjects())
                if (go.name == name) return go;
            return null;
        }

        static Transform FindChild(Transform parent, string name)
        {
            for (int i = 0; i < parent.childCount; i++)
                if (parent.GetChild(i).name == name) return parent.GetChild(i);
            return null;
        }

        static Transform GetOrCreateChild(Transform parent, string name, bool removeMarker = true)
        {
            var existing = FindChild(parent, name);
            if (existing != null) return existing;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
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

        static void DestroyMarked(Transform root)
        {
            var doomed = new List<GameObject>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith(Marker, StringComparison.Ordinal)) doomed.Add(t.gameObject);
            foreach (var go in doomed)
                if (go != null && go.transform.parent != null) UnityEngine.Object.DestroyImmediate(go);
        }

        static Mesh LoadCollisionMesh(string name)
        {
            return AssetDatabase.LoadAssetAtPath<Mesh>($"{IthacaCollisionImport.CollisionAssetDir}/{name}.asset");
        }

        static GameObject BuildCollisionMeshObject(Transform parent, string name, Mesh mesh, Material mat, System.Text.StringBuilder log)
        {
            if (mesh == null)
            {
                log.AppendLine($"  ! collision mesh for {name} missing (run the collision import first)");
                return null;
            }
            var existing = FindChild(parent, name);
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.layer = LayerEnvironmentCollision;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.enabled = false;             // invisible by default: the gaussian visual is the only display
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.convex = false;              // static environment: non-convex mesh collider
            if (mesh.vertexCount > 65535) { /* index format already UInt32 */ }
            log.AppendLine($"  {name}: {mesh.vertexCount} verts / {mesh.triangles.Length / 3} tris, layer EnvironmentCollision, convex={mc.convex}");
            return go;
        }

        static Material opaqueMaterial, transparentMaterial, wireMaterial, walkMaterial;

        static void PrepareMaterials(System.Text.StringBuilder log)
        {
            const string dir = "Assets/SplatFX/Phase42/Materials";
            Directory.CreateDirectory(dir);
            opaqueMaterial = GetOrCreateMaterial($"{dir}/P42_CollisionOpaque.mat", new Color(0.55f, 0.62f, 0.75f, 1f), false);
            transparentMaterial = GetOrCreateMaterial($"{dir}/P42_CollisionTransparent.mat", new Color(0.3f, 0.85f, 1f, 0.20f), true);
            wireMaterial = GetOrCreateMaterial($"{dir}/P42_CollisionWire.mat", new Color(1f, 0.25f, 0.85f, 1f), false);
            walkMaterial = GetOrCreateMaterial($"{dir}/P42_Walkable.mat", new Color(0.15f, 1f, 0.45f, 0.85f), true);
            log.AppendLine("  materials ready (URP/Unlit, URP/Unlit transparent)");
        }

        static Material GetOrCreateMaterial(string path, Color color, bool transparent)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) return existing;
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            var m = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
            m.SetColor("_BaseColor", color);
            m.SetColor("_Color", color);
            if (transparent)
            {
                m.SetFloat("_Surface", 1f);          // transparent
                m.SetFloat("_Blend", 0f);            // alpha blend
                m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static GameObject BuildXrRig(Scene scene, Vector3 spawn, Quaternion rotation, System.Text.StringBuilder log)
        {
            var existing = FindRoot(scene, Marker + "XR Origin");
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(XrOriginPrefab);
            if (prefab == null) throw new Exception("XR Origin prefab not found: " + XrOriginPrefab);
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            rig.name = Marker + "XR Origin";
            rig.transform.position = spawn;
            rig.transform.rotation = rotation;

            var cc = rig.GetComponent<CharacterController>();
            if (cc == null) cc = rig.AddComponent<CharacterController>();
            cc.height = 1.7f;
            cc.radius = 0.24f;
            cc.center = new Vector3(0f, 0.85f, 0f);
            cc.stepOffset = 0.25f;
            cc.slopeLimit = 50f;
            cc.skinWidth = 0.02f;

            var driver = rig.GetComponent<CharacterControllerDriver>();
            if (driver == null) driver = rig.AddComponent<CharacterControllerDriver>();

            // One camera, one listener.
            var cameras = rig.GetComponentsInChildren<Camera>(true);
            foreach (var c in cameras)
            {
                c.enabled = true;
                c.tag = "MainCamera";
                c.nearClipPlane = 0.05f;
                c.farClipPlane = 200f;
                c.clearFlags = CameraClearFlags.Skybox;
            }
            var listeners = UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
            foreach (var l in listeners)
                if (!l.transform.IsChildOf(rig.transform)) l.enabled = false;

            log.AppendLine($"  XR Origin instantiated from Starter Assets prefab, cameras={cameras.Length}, CharacterController h={cc.height}");
            return rig;
        }

        static SplatTemporalActor BuildTemporalActor(GameObject memoryRoot, GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer actor4d, System.Text.StringBuilder log)
        {
            if (memoryRoot == null || actor4d == null) return null;
            var host = FindChild(memoryRoot.transform, Marker + "ActorTemporal");
            if (host == null)
            {
                host = new GameObject(Marker + "ActorTemporal").transform;
                host.SetParent(memoryRoot.transform, false);
            }
            var actor = GetOrAdd<SplatTemporalActor>(host.gameObject);
            CopySerializedFromScene(TemporalLabScene, "Temporal_ActorA", actor);
            actor.renderer = actor4d;
            if (actor.temporalData == null)
            {
                var asset = actor4d.asset;
                if (asset != null) actor.temporalData = asset.temporalData;
            }
            actor.playing = false;
            log.AppendLine($"  SplatTemporalActor on {host.name}: frames={actor.frameCount} fps={actor.captureFps:F4} t={actor.time:F3}");
            return actor;
        }

        static SplatTemporalEcho BuildEcho(SplatTemporalActor actor, System.Text.StringBuilder log)
        {
            if (actor == null) return null;
            var host = FindChild(actor.transform, Marker + "Echo");
            if (host == null)
            {
                host = new GameObject(Marker + "Echo").transform;
                host.SetParent(actor.transform.parent, false);
            }
            var echo = GetOrAdd<SplatTemporalEcho>(host.gameObject);
            CopySerializedFromScene(TemporalLabScene, "Temporal_Echo", echo);
            echo.source = actor;
            echo.echoEnabled = false;
            echo.echoCount = 2;
            echo.spatialOffset = Vector3.zero;
            log.AppendLine("  SplatTemporalEcho ready (disabled by default)");
            return echo;
        }

        static SplatFXController BuildFxHost(GameObject memoryRoot, GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer actor4d, System.Text.StringBuilder log)
        {
            if (memoryRoot == null) return null;
            var host = FindChild(memoryRoot.transform, Marker + "FXController");
            if (host == null)
            {
                host = new GameObject(Marker + "FXController").transform;
                host.SetParent(memoryRoot.transform, false);
            }
            var fx = GetOrAdd<SplatFXController>(host.gameObject);
            CopySerializedFromScene(ParticleLabScene, null, fx, typeof(SplatFXController));
            fx.target = actor4d;
            fx.enable = false;
            fx.positionEnable = false;
            fx.progress = 1f;
            log.AppendLine("  SplatFXController ready (radial reveal / position field, all off by default)");
            return fx;
        }

        static SplatFXParticleBridge BuildDust(GameObject memoryRoot, GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer actor4d, System.Text.StringBuilder log)
        {
            if (memoryRoot == null) return null;
            var host = FindChild(memoryRoot.transform, Marker + "FineDust");
            if (host == null)
            {
                host = new GameObject(Marker + "FineDust").transform;
                host.SetParent(memoryRoot.transform, false);
            }
            var bridge = GetOrAdd<SplatFXParticleBridge>(host.gameObject);
            CopySerializedFromScene(ParticleLabScene, null, bridge, typeof(SplatFXParticleBridge));
            bridge.target = actor4d;
            bridge.enabled = false;
            log.AppendLine("  SplatFXParticleBridge (fine dust) ready, disabled by default");
            return bridge;
        }

        /// <summary>Copies the first component of type T found in <paramref name="scenePath"/> onto dst.</summary>
        static void CopySerializedFromScene(string scenePath, string objectName, Component dst, Type type = null)
        {
            if (!File.Exists(scenePath)) return;
            Scene src = SceneManager.GetSceneByPath(scenePath);
            bool opened = !src.IsValid();
            if (opened) src = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                type = type ?? dst.GetType();
                Component found = null;
                foreach (var root in src.GetRootGameObjects())
                {
                    if (objectName != null && root.name != objectName) continue;
                    found = root.GetComponentInChildren(type, true);
                    if (found != null) break;
                }
                if (found == null)
                {
                    foreach (var root in src.GetRootGameObjects())
                    {
                        found = root.GetComponentInChildren(type, true);
                        if (found != null) break;
                    }
                }
                if (found == null) return;
                UnityEditorInternal.ComponentUtility.CopyComponent(found);
                UnityEditorInternal.ComponentUtility.PasteComponentValues(dst);
            }
            finally
            {
                if (opened) EditorSceneManager.CloseScene(src, true);
            }
        }

        static IthacaActorProxies BuildActorProxies(GameObject memoryRoot, GaussianSplatting4D.Runtime.Gaussian4DSplatRenderer actor4d,
                                                    SplatTemporalActor actor, SplatFXController fx, System.Text.StringBuilder log)
        {
            if (memoryRoot == null) return null;
            var host = FindChild(memoryRoot.transform, Marker + "ActorProxies");
            if (host != null) UnityEngine.Object.DestroyImmediate(host.gameObject);
            var go = new GameObject(Marker + "ActorProxies");
            go.transform.SetParent(memoryRoot.transform, false);
            var proxies = go.AddComponent<IthacaActorProxies>();
            proxies.temporalActor = actor;
            proxies.fxController = fx;
            proxies.actorRoot = memoryRoot.transform;

            var asset = actor4d != null ? actor4d.asset : null;
            Vector3 size = asset != null ? (asset.boundsMax - asset.boundsMin) : new Vector3(0.70f, 2.17f, 1.43f);
            Vector3 bmin = asset != null ? asset.boundsMin : new Vector3(-0.35f, -0.089f, -0.72f);
            proxies.actorSize = size;
            float footOffset = -bmin.y;

            // L0 — whole-actor capsule trigger (never blocks the rig).
            var l0 = new GameObject(Marker + "L0_InteractionVolume");
            l0.transform.SetParent(go.transform, false);
            l0.layer = LayerMemoryInteraction;
            var cap = l0.AddComponent<CapsuleCollider>();
            cap.isTrigger = true;
            cap.direction = 1;
            cap.height = Mathf.Max(size.y * 0.95f, 0.5f);
            cap.radius = Mathf.Clamp(Mathf.Max(size.x, size.z) * 0.5f, 0.15f, 0.6f);
            cap.center = new Vector3(bmin.x + size.x * 0.5f, footOffset + size.y * 0.5f, bmin.z + size.z * 0.5f);
            proxies.interactionVolume = cap;

            // L1 — coarse body parts as proportion estimates of the measured bounds
            // (no joint tracking exists in Phase 4, so these are declared estimates).
            proxies.headProxy = AddPart(l0.transform, "L1_Head", new Vector3(bmin.x + size.x * 0.5f, footOffset + size.y * 0.88f, bmin.z + size.z * 0.5f),
                                        new Vector3(0.24f, 0.24f, 0.24f), 0);
            proxies.torsoProxy = AddPart(l0.transform, "L1_Torso", new Vector3(bmin.x + size.x * 0.5f, footOffset + size.y * 0.60f, bmin.z + size.z * 0.5f),
                                        new Vector3(0.22f, 0.30f, 0.18f), 1, size.y * 0.42f);
            proxies.armsProxy = AddPart(l0.transform, "L1_Arms", new Vector3(bmin.x + size.x * 0.5f, footOffset + size.y * 0.62f, bmin.z + size.z * 0.5f),
                                        new Vector3(size.x * 0.55f, 0.18f, size.z * 0.45f), 2);
            proxies.lowerProxy = AddPart(l0.transform, "L1_LowerBody", new Vector3(bmin.x + size.x * 0.5f, footOffset + size.y * 0.22f, bmin.z + size.z * 0.5f),
                                        new Vector3(0.18f, 0.34f, 0.16f), 1, size.y * 0.40f);

            // L2 — frozen gaussian mesh at t = 0.5 (only valid while frozen)
            Mesh frozen = LoadCollisionMesh("actor_t050_frozen");
            var l2 = new GameObject(Marker + "L2_FrozenMesh_t050");
            l2.transform.SetParent(go.transform, false);
            l2.layer = LayerMemoryFrozenMesh;
            var mf = l2.AddComponent<MeshFilter>();
            var mr = l2.AddComponent<MeshRenderer>();
            mr.sharedMaterial = transparentMaterial;
            mr.enabled = false;
            var mcol = l2.AddComponent<MeshCollider>();
            mcol.convex = false;
            mcol.enabled = false;
            if (frozen != null)
            {
                mf.sharedMesh = frozen;
                mcol.sharedMesh = frozen;
                log.AppendLine($"  L2 frozen mesh attached: {frozen.vertexCount} verts, bounds {frozen.bounds.min:F3}..{frozen.bounds.max:F3}");
            }
            else
            {
                log.AppendLine("  ! L2 frozen mesh asset missing (actor_t050_frozen) — proxies L0/L1 only");
            }
            proxies.frozenMeshCollider = mcol;
            proxies.frozenMeshActive = false;

            log.AppendLine($"  actor proxies: size=({size.x:F3},{size.y:F3},{size.z:F3}) footOffset={footOffset:F3}");
            return proxies;
        }

        static Collider AddPart(Transform parent, string name, Vector3 localCenter, Vector3 halfExtents, int kind, float height = 0f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.layer = LayerMemoryInteraction;
            if (kind == 0)
            {
                var s = go.AddComponent<SphereCollider>();
                s.isTrigger = true;
                s.radius = Mathf.Max(halfExtents.x, 0.05f);
                s.center = localCenter;
                return s;
            }
            var c = go.AddComponent<CapsuleCollider>();
            c.isTrigger = true;
            c.direction = 1;
            c.radius = Mathf.Max(halfExtents.x, 0.06f);
            c.height = Mathf.Max(height, c.radius * 2.2f);
            c.center = localCenter;
            return c;
        }

        // ------------------------------------------------------------------ spawn / teleport search

        const float PlayerRadius = 0.24f;
        const float PlayerHeight = 1.7f;

        static bool CapsuleFree(Vector3 floorPoint, float radius, float height)
        {
            Vector3 bottom = floorPoint + Vector3.up * (radius + 0.02f);
            Vector3 top = floorPoint + Vector3.up * (height - radius);
            return !Physics.CheckCapsule(bottom, top, radius * 0.95f, 1 << LayerEnvironmentCollision, QueryTriggerInteraction.Ignore);
        }

        static bool FloorAt(Vector3 p, out Vector3 hitPoint)
        {
            if (Physics.Raycast(new Vector3(p.x, FloorY + 1.2f, p.z), Vector3.down, out RaycastHit hit, 2.5f,
                                1 << LayerEnvironmentCollision, QueryTriggerInteraction.Ignore))
            {
                hitPoint = hit.point;
                return hit.normal.y > 0.7f;
            }
            hitPoint = p;
            return false;
        }

        /// <summary>
        /// Picks the most open valid standing point inside the reconstructed room volume:
        /// free capsule, floor under it, and the largest clearance in the 8 principal directions.
        /// </summary>
        static Vector3 FindSpawnPoint(MeshCollider roomCollider, System.Text.StringBuilder log)
        {
            // Phase 4.2.1: validated from the navigation analysis (navgrid_Hybrid.json).
            // The reconstruction has no continuous walkable path; the largest standable pocket is
            // 0.85 m2 around (3.09, 0.34). The spawn is placed at its centre and re-verified here.
            var validated = new[]
            {
                new Vector3(3.09f, FloorY, 0.34f),
                new Vector3(1.25f, FloorY, 1.03f),
                new Vector3(4.36f, FloorY, 4.21f),
                new Vector3(3.06f, FloorY, 5.58f),
            };
            foreach (var cand in validated)
            {
                if (!FloorAt(cand, out Vector3 ground)) continue;
                if (Mathf.Abs(ground.y - FloorY) > 0.15f) continue;
                var stand = new Vector3(cand.x, ground.y, cand.z);
                if (!CapsuleFree(stand, PlayerRadius, PlayerHeight)) continue;
                log.AppendLine($"  spawn (validated pocket): {stand:F3}");
                return stand;
            }

            Vector3 prior = new Vector3(1.576f, FloorY, 0.610f);

            // Spiral search outwards from the validated establishing viewpoint: the closest open
            // standing spot to the viewpoint the room was signed off from in earlier phases.
            for (float radius = 0.30f; radius <= 2.20f; radius += 0.15f)
            {
                for (int a = 0; a < 24; a++)
                {
                    float ang = a * Mathf.PI * 2f / 24f;
                    var probe = new Vector3(prior.x + Mathf.Sin(ang) * radius, FloorY, prior.z + Mathf.Cos(ang) * radius);
                    if (probe.x < 1.15f || probe.x > 5.15f || probe.z < 0.30f || probe.z > 5.55f) continue;
                    if (!FloorAt(probe, out Vector3 ground)) continue;
                    if (Mathf.Abs(ground.y - FloorY) > 0.10f) continue;
                    var stand = new Vector3(probe.x, ground.y, probe.z);
                    if (!CapsuleFree(stand, PlayerRadius, PlayerHeight)) continue;

                    float minClear = 3f;
                    var chest = stand + Vector3.up * 1.0f;
                    foreach (var d in new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left })
                    {
                        float reach = 3f;
                        if (Physics.SphereCast(chest, 0.28f, d, out RaycastHit h, 3f, 1 << LayerEnvironmentCollision, QueryTriggerInteraction.Ignore))
                            reach = h.distance;
                        minClear = Mathf.Min(minClear, reach);
                    }
                    if (minClear < 0.45f) continue;
                    log.AppendLine($"  spawn validated: {stand:F3}  (spiral from establishing camera, radius {radius:F2} m, min clearance {minClear:F2} m)");
                    return stand;
                }
            }

            log.AppendLine("  ! no validated spawn near the establishing camera, trying the central aisle candidates");
            // The aisle is partly blocked by the reconstructed luggage pile (the collision mesh is
            // conservative on soft objects), so several candidate spots legitimately fail.
            var aisle = new[]
            {
                new Vector3(3.156f, FloorY, 1.30f),
                new Vector3(3.156f, FloorY, 1.80f),
                new Vector3(3.40f, FloorY, 1.20f),
                new Vector3(2.80f, FloorY, 1.60f),
                new Vector3(3.156f, FloorY, 2.30f),
                new Vector3(3.156f, FloorY, 4.60f),
            };
            foreach (var cand in aisle)
            {
                if (!FloorAt(cand, out Vector3 ground)) continue;
                if (Mathf.Abs(ground.y - FloorY) > 0.12f) continue;
                var stand = new Vector3(cand.x, ground.y, cand.z);
                if (!CapsuleFree(stand, PlayerRadius, PlayerHeight)) continue;
                log.AppendLine($"  spawn (aisle candidate): {stand:F3}");
                return stand;
            }

            // Last resort: the most open validated spot in the room, excluding a 1.1 m radius around the actor.
            log.AppendLine("  ! aisle candidates blocked, falling back to the most open validated spot");
            Vector3 actorPos = new Vector3(3.417f, 0f, 3.389f);
            Vector3 best = new Vector3(3.156f, FloorY, 2.865f);
            float bestScore = float.MinValue;
            var dirs = new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left,
                               (Vector3.forward + Vector3.right).normalized, (Vector3.forward + Vector3.left).normalized,
                               (Vector3.back + Vector3.right).normalized, (Vector3.back + Vector3.left).normalized };
            for (float x = 1.15f; x <= 5.15f; x += 0.15f)
            {
                for (float z = 0.30f; z <= 5.50f; z += 0.15f)
                {
                    var probe = new Vector3(x, FloorY, z);
                    if (Vector2.Distance(new Vector2(x, z), new Vector2(actorPos.x, actorPos.z)) < 1.1f) continue;
                    if (!FloorAt(probe, out Vector3 ground)) continue;
                    if (Mathf.Abs(ground.y - FloorY) > 0.10f) continue;
                    var stand = new Vector3(x, ground.y, z);
                    if (!CapsuleFree(stand, PlayerRadius, PlayerHeight)) continue;
                    // Horizontal elbow room in eight directions at chest height: a spot 40 cm from a
                    // wall or inside a bed frame is physically valid but unusable as a spawn.
                    float minClear = 3f;
                    var chest = stand + Vector3.up * 1.0f;
                    foreach (var d in dirs)
                    {
                        if (Physics.SphereCast(chest, 0.30f, d, out RaycastHit h, 3f, 1 << LayerEnvironmentCollision, QueryTriggerInteraction.Ignore))
                            minClear = Mathf.Min(minClear, h.distance);
                    }
                    if (minClear < 0.75f) continue;
                    float score = Mathf.Min(minClear, 2.5f) * 10f
                                - Vector2.Distance(new Vector2(x, z), new Vector2(3.156f, 2.865f)) * 0.5f;
                    if (score > bestScore) { bestScore = score; best = stand; }
                }
            }
            log.AppendLine($"  spawn fallback: {best:F3} (score {bestScore:F2})");
            return best;
        }
        /// <summary>Small teleport pads placed only on validated walkable floor.</summary>
        static void BuildTeleportArea(Transform collisionRoot, System.Text.StringBuilder log)
        {
            var existing = FindChild(collisionRoot, Marker + "TeleportSurface");
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

            var root = new GameObject(Marker + "TeleportSurface");
            root.transform.SetParent(collisionRoot, false);
            root.layer = LayerTeleportSurface;

            // Phase 4.2.1: pads are placed only at the centroids of the *validated* walkable pockets
            // found by the navigation analysis, so a teleport can never drop the player into furniture.
            var pockets = new[]
            {
                new Vector3(3.09f, FloorY, 0.34f),
                new Vector3(1.25f, FloorY, 1.03f),
                new Vector3(4.36f, FloorY, 4.21f),
                new Vector3(3.06f, FloorY, 5.58f),
            };
            var pads = new List<Vector3>();
            foreach (var p in pockets)
            {
                if (!FloorAt(p, out Vector3 ground)) continue;
                if (Mathf.Abs(ground.y - FloorY) > 0.15f) continue;
                var stand = new Vector3(p.x, ground.y, p.z);
                if (!CapsuleFree(stand, PlayerRadius, PlayerHeight)) continue;
                pads.Add(stand);
            }

            int i = 0;
            foreach (var p in pads)
            {
                var pad = new GameObject($"Pad_{i:00}");
                pad.transform.SetParent(root.transform, false);
                pad.transform.position = p + Vector3.up * 0.01f;
                pad.layer = LayerTeleportSurface;
                var box = pad.AddComponent<BoxCollider>();
                box.size = new Vector3(0.42f, 0.02f, 0.42f);
                box.isTrigger = true;
                pad.AddComponent<UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation.TeleportationArea>();
                i++;
            }
            log.AppendLine($"  {pads.Count} validated teleport pads created (layer TeleportSurface)");
        }

        static void BuildUiOverlayCamera(GameObject xrRoot, System.Text.StringBuilder log)
        {
            Transform camT = FindDeep(xrRoot.transform, "Main Camera");
            if (camT == null) { log.AppendLine("  ! UI overlay camera skipped (no XR camera)"); return; }
            var old = FindDeep(camT, Marker + "UICamera");
            if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);

            // The gaussian composite uses ZTest Always at the end of the URP frame, so anything drawn
            // in the transparent queue (world-space Canvas, UI) is covered where splats are dense.
            // A URP *overlay* camera (camera stack) that renders only the UI layer draws after the
            // base camera without clearing it, which is the supported URP way to layer UI on top.
            var go = new GameObject(Marker + "UICamera");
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
            uiCam.stereoTargetEye = StereoTargetEyeMask.Both;
            uiCam.depthTextureMode = DepthTextureMode.None;
            go.AddComponent<AudioListener>().enabled = false;

            var uiData = uiCam.GetUniversalAdditionalCameraData();
            uiData.renderType = CameraRenderType.Overlay;
            uiData.renderPostProcessing = false;
            uiData.antialiasing = AntialiasingMode.None;
            uiData.requiresDepthTexture = false;
            uiData.requiresColorTexture = false;
            var baseData = camT.GetComponent<Camera>().GetUniversalAdditionalCameraData();
            if (!baseData.cameraStack.Contains(uiCam)) baseData.cameraStack.Add(uiCam);
            log.AppendLine($"  UI overlay camera stacked on the XR camera (layer XRInteractable, stack={baseData.cameraStack.Count})");
        }

        static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            for (int i = 0; i < go.transform.childCount; i++)
                SetLayerRecursive(go.transform.GetChild(i).gameObject, layer);
        }

        static IthacaRuntimeHUD BuildHud(GameObject xrRoot, System.Text.StringBuilder log)
        {
            Transform cam = FindDeep(xrRoot.transform, "Main Camera");
            if (cam == null) return null;
            var old = FindChild(cam, Marker + "HUD");
            if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);

            var canvasGo = new GameObject(Marker + "HUD");
            canvasGo.transform.SetParent(cam, false);
            canvasGo.transform.localPosition = new Vector3(0f, -0.46f, 0.95f);
            canvasGo.transform.localRotation = Quaternion.Euler(24f, 0f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.00085f;
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var rt = canvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(420f, 190f);
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 10f;

            var bg = new GameObject("BG");
            bg.transform.SetParent(canvasGo.transform, false);
            var bgImg = bg.AddComponent<Image>();
            bgImg.color = new Color(0f, 0f, 0f, 0.55f);
            var brt = bg.GetComponent<RectTransform>();
            brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one;
            brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(canvasGo.transform, false);
            var text = textGo.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 15;
            text.color = Color.white;
            text.alignment = TextAnchor.UpperLeft;
            var trt = textGo.GetComponent<RectTransform>();
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(8f, 6f); trt.offsetMax = new Vector2(-8f, -6f);

            var hud = canvasGo.AddComponent<IthacaRuntimeHUD>();
            hud.legacyText = text;
            hud.panelRoot = canvasGo;
            SetLayerRecursive(canvasGo, LayerXRInteractable);
            log.AppendLine("  HUD canvas attached to the XR camera (world space, UI layer)");
            return hud;
        }

        static IthacaXRTestPanel BuildTestPanel(Scene scene, Vector3 spawn, Vector3 facing, SplatTemporalActor actor, SplatTemporalEcho echo,
                                                SplatFXController fx, SplatFXParticleBridge dust, IthacaPhysicsDebugView debugView,
                                                IthacaRuntimeHUD hud, IthacaActorProxies proxies, GameObject xrRoot,
                                                IthacaCollisionModeSwitch collisionSwitch, IthacaPlayerSafety safety,
                                                System.Text.StringBuilder log)
        {
            var existing = FindRoot(scene, Marker + "TestPanel");
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing);

            var root = new GameObject(Marker + "TestPanel");
            // Placed *inside* the room, between the spawn and the room centre, so it is never
            // pushed through a wall by a long room axis.
            Vector3 panelPos = spawn + facing * 1.45f + Vector3.up * 1.15f;
            root.transform.position = panelPos;
            // Empirical: a world-space Canvas is readable from its *back* (-Z) side in this project,
            // i.e. its forward must point away from the viewer. Verified with the button labels.
            Vector3 eye = spawn + Vector3.up * 1.32f;
            root.transform.rotation = Quaternion.LookRotation((root.transform.position - eye).normalized, Vector3.up);
            SetLayerRecursive(root, LayerXRInteractable);

            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            root.AddComponent<CanvasScaler>();
            root.AddComponent<GraphicRaycaster>();
            var rt = root.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(1080f, 470f);
            root.transform.localScale = Vector3.one * 0.0011f;

            var bg = new GameObject("BG");
            bg.transform.SetParent(root.transform, false);
            var img = bg.AddComponent<Image>();
            img.color = new Color(0.05f, 0.06f, 0.08f, 0.85f);
            var brt = bg.GetComponent<RectTransform>();
            brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one;
            brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;

            var panel = root.AddComponent<IthacaXRTestPanel>();
            panel.actor = actor;
            panel.echo = echo;
            panel.fx = fx;
            panel.dust = dust;
            panel.debugView = debugView;
            panel.hud = hud;
            panel.proxies = proxies;
            panel.collisionSwitch = collisionSwitch;
            panel.playerSafety = safety;
            var camT = FindDeep(xrRoot.transform, "Main Camera");
            panel.head = camT != null ? camT.GetComponent<Camera>() : null;

            // rows of buttons: (label, method name on the panel, float/int arg or none)
            var rows = new List<(string label, string method, float arg)[]>
            {
                new[] { ("Play/Pause", "TogglePlay", 0f), ("Reverse", "ToggleReverse", 0f), ("Step -1", "StepBack", 0f), ("Step +1", "StepForward", 0f), ("Reset t", "ResetTime", 0f) },
                new[] { ("Echo ON/OFF", "ToggleEcho", 0f), ("Echo x2", "SetEchoCount", 2f), ("Echo x4", "SetEchoCount", 4f), ("Spatial Timeline", "ToggleSpatialTimeline", 0f), ("Freeze", "FreezeSnapshot", 0f) },
                new[] { ("Reveal .25", "SetRadialReveal", 0.25f), ("Reveal .6", "SetRadialReveal", 0.6f), ("Repulsion", "SetRepulsion", 0f), ("Ripple", "SetRipple", 0f), ("Fine Dust", "ToggleDust", 0f) },
                new[] { ("Gaussian Only", "SetRoomView", 0f), ("Collision Only", "SetRoomView", 1f), ("Gauss+Collision", "SetRoomView", 2f), ("Wireframe", "SetRoomView", 3f), ("Walkable", "SetRoomView", 4f) },
                new[] { ("Select Actor", "SelectActorFromController", 0f), ("HUD", "ToggleHud", 0f), ("t=0.5", "SetTimeNormalized", 0.5f), ("Speed 1x", "SetSpeed", 1f), ("Speed .25x", "SetSpeed", 0.25f) },
                new[] { ("Reset Spawn", "ResetSpawn", 0f), ("Collision: Auto", "SetCollisionMode", 0f), ("Collision: Hybrid", "SetCollisionMode", 1f), ("Hide UI", "TogglePanel", 0f), ("Panel", "TogglePanel", 0f) },
            };

            const float bw = 200f, bh = 62f, sx = 8f, sy = 8f;
            int cols = 5;
            float totalW = cols * bw + (cols - 1) * sx;
            float startX = -(totalW * 0.5f) + bw * 0.5f;
            float startY = 275f - bh * 0.5f - 12f;

            // Everything except the collapse toggle lives in "Rows" so the panel can be hidden
            // while a single always-visible button restores it (required for a headset session).
            var rowsGo = new GameObject("Rows");
            rowsGo.transform.SetParent(root.transform, false);
            var rowsRt = rowsGo.AddComponent<RectTransform>();
            rowsRt.anchorMin = Vector2.zero; rowsRt.anchorMax = Vector2.one;
            rowsRt.offsetMin = Vector2.zero; rowsRt.offsetMax = Vector2.zero;

            for (int r = 0; r < rows.Count; r++)
            {
                for (int c = 0; c < rows[r].Length; c++)
                {
                    var (label, method, arg) = rows[r][c];
                    var bgo = new GameObject($"BTN_{method}_{r}_{c}");
                    bgo.transform.SetParent(rowsGo.transform, false);
                    var bimg = bgo.AddComponent<Image>();
                    bimg.color = new Color(0.16f, 0.2f, 0.26f, 1f);
                    var btn = bgo.AddComponent<Button>();
                    btn.targetGraphic = bimg;
                    var brt2 = bgo.GetComponent<RectTransform>();
                    brt2.sizeDelta = new Vector2(bw, bh);
                    brt2.anchoredPosition = new Vector2(startX + c * (bw + sx), startY - r * (bh + sy));

                    var tgo = new GameObject("Label");
                    tgo.transform.SetParent(bgo.transform, false);
                    var txt = tgo.AddComponent<Text>();
                    txt.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    txt.text = label;
                    txt.fontSize = 20;
                    txt.color = Color.white;
                    txt.alignment = TextAnchor.MiddleCenter;
                    var trt2 = tgo.GetComponent<RectTransform>();
                    trt2.anchorMin = Vector2.zero; trt2.anchorMax = Vector2.one;
                    trt2.offsetMin = Vector2.zero; trt2.offsetMax = Vector2.zero;

                    AddListener(btn, panel, method, arg);
                }
            }

            // always-visible collapse/restore button, outside the collapsible "Rows" container
            {
                var bgo = new GameObject("BTN_TogglePanel");
                bgo.transform.SetParent(root.transform, false);
                var bimg = bgo.AddComponent<Image>();
                bimg.color = new Color(0.35f, 0.42f, 0.55f, 1f);
                var btn = bgo.AddComponent<Button>();
                btn.targetGraphic = bimg;
                var tglRt = bgo.GetComponent<RectTransform>();
                tglRt.sizeDelta = new Vector2(200f, 54f);
                tglRt.anchoredPosition = new Vector2(startX + 4 * (bw + sx), startY - 6 * (bh + sy));
                var tgo = new GameObject("Label");
                tgo.transform.SetParent(bgo.transform, false);
                var txt = tgo.AddComponent<Text>();
                txt.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                txt.text = "HIDE / SHOW UI";
                txt.fontSize = 20; txt.color = Color.white; txt.alignment = TextAnchor.MiddleCenter;
                var trt = tgo.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero; trt.offsetMax = Vector2.zero;
                AddListener(btn, panel, "TogglePanel", 0f);
            }

            panel.rowsRoot = rowsGo;
            GameObject es = null;
            foreach (var go in UnityEngine.Object.FindObjectsByType<UnityEngine.EventSystems.EventSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                es = go.gameObject;
            if (es == null)
            {
                es = new GameObject("EventSystem");
                es.AddComponent<UnityEngine.EventSystems.EventSystem>();
            }
            if (es.GetComponent<XRUIInputModule>() == null)
                es.AddComponent<XRUIInputModule>();
            foreach (var m in es.GetComponents<UnityEngine.EventSystems.BaseInputModule>())
                if (m is not XRUIInputModule) m.enabled = false;

            log.AppendLine($"  test panel built: {rows.Count * 5} buttons at {root.transform.position:F2}");
            return panel;
        }

        static void AddListener(Button btn, IthacaXRTestPanel panel, string method, float arg)
        {
            var mi = typeof(IthacaXRTestPanel).GetMethod(method);
            if (mi == null) { Debug.LogWarning("missing panel method " + method); return; }
            var ps = mi.GetParameters();
            // Persistent listeners must target a UnityEngine.Object; delegates are therefore bound
            // to the panel component itself (never to a lambda closure).
            if (ps.Length == 0)
            {
                var d = (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), panel, mi);
                UnityEventTools.AddVoidPersistentListener(btn.onClick, d);
            }
            else if (ps[0].ParameterType == typeof(float))
            {
                var d = (UnityAction<float>)Delegate.CreateDelegate(typeof(UnityAction<float>), panel, mi);
                UnityEventTools.AddFloatPersistentListener(btn.onClick, d, arg);
            }
            else if (ps[0].ParameterType == typeof(int))
            {
                var d = (UnityAction<int>)Delegate.CreateDelegate(typeof(UnityAction<int>), panel, mi);
                UnityEventTools.AddIntPersistentListener(btn.onClick, d, Mathf.RoundToInt(arg));
            }
            else
            {
                Debug.LogWarning("unsupported panel method signature " + method);
            }
        }

        public static string DescribeCollisionMeshes()
        {
            var sb = new System.Text.StringBuilder();
            foreach (string name in new[] { "room_F1_geo005", "room_F3_indoor_fill005", "room_B_voxel0025", "actor_t050_frozen" })
            {
                var m = LoadCollisionMesh(name);
                if (m == null) { sb.AppendLine($"{name}: MISSING"); continue; }
                var b = m.bounds;
                sb.AppendLine($"{name}: verts={m.vertexCount} tris={m.triangles.Length / 3} " +
                              $"min=({b.min.x:F3},{b.min.y:F3},{b.min.z:F3}) max=({b.max.x:F3},{b.max.y:F3},{b.max.z:F3})");
            }
            sb.AppendLine("expected room: floor y≈-0.039, robust volume (0.852,-0.033,-0.081)..(5.460,2.902,5.811)");
            return sb.ToString();
        }
    }
}
