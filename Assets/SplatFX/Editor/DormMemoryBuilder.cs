using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace SplatFX.Editor
{
    public static class DormMemoryBuilder
    {
        public const string ScenePath = "Assets/SplatFX/Scenes/ITHACA_DormMemory.unity";
        static readonly Vector3 Entry = new Vector3(1.60f,-.0193f,.90f);
        static readonly Quaternion Heading = Quaternion.Euler(0,37,0);

        [MenuItem("SplatFX/Phase 4.4/Build Dorm Memory")]
        public static void Build()
        {
            if (Application.isPlaying || Enumerable.Range(0,SceneManager.sceneCount)
                .Any(i => SceneManager.GetSceneAt(i).isDirty))
                throw new System.InvalidOperationException("Exit Play Mode and save scene edits before rebuilding.");
            var lab = EditorSceneManager.OpenScene(IthacaMemoryCardLabBuilder.ScenePath);
            var source = EditorSceneManager.OpenScene(IthacaMemoryCardLabBuilder.TemplateScene,OpenSceneMode.Additive);
            var room = Object.Instantiate(source.GetRootGameObjects().Single(g=>g.name=="StaticRoomRoot"));
            room.name = "StaticRoomRoot";
            SceneManager.MoveGameObjectToScene(room,lab);
            EditorSceneManager.CloseScene(source,true);
            Object.DestroyImmediate(room.GetComponent<IthacaPhysicsDebugView>());
            var quality = new SerializedObject(room.GetComponentInChildren<AB16.AB16StaticQualityMode>());
            quality.FindProperty("m_ShowModeLabel").boolValue = false;
            quality.ApplyModifiedPropertiesWithoutUndo();
            var collision = room.transform.Find("CollisionRoot");
            foreach (var child in collision.Cast<Transform>().ToArray())
                if (child.name != "HybridCollision") Object.DestroyImmediate(child.gameObject);

            Object.DestroyImmediate(GameObject.Find("P43_Environment"));
            Object.DestroyImmediate(GameObject.Find("P43_StageControls"));
            var rig = GameObject.Find("P43_XR Origin");
            rig.transform.SetPositionAndRotation(Entry,Heading);
            var safety = rig.AddComponent<IthacaPlayerSafety>();
            safety.spawnPosition = Entry;
            safety.spawnYaw = Heading.eulerAngles.y;
            var cam = Camera.main;
            cam.fieldOfView = 65;
            var overlay = cam.transform.Find("P43_UICamera").GetComponent<Camera>();
            cam.cullingMask &= ~(1 << 14);
            overlay.fieldOfView = cam.fieldOfView;
            overlay.nearClipPlane = cam.nearClipPlane;
            overlay.farClipPlane = cam.farClipPlane;
            // This rig already uses XRBodyTransformer with CharacterController.
            // The additional legacy driver has no compatible locomotion provider.
            foreach (var part in rig.GetComponents<MonoBehaviour>())
                if (part.GetType().Name == "CharacterControllerDriver") Object.DestroyImmediate(part);
            foreach (var side in new[]{"Left","Right"})
            {
                const string folder = "Assets/Samples/XR Interaction Toolkit/3.5.1/Hands Interaction Demo/Prefabs/";
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(folder+side+"HandQuestVisual.prefab");
                var visual = Object.Instantiate(prefab,cam.transform.parent,false);
                visual.name = side+" tracked hand";
                foreach (var child in visual.GetComponentsInChildren<Transform>(true)
                    .Where(t=>t.name.EndsWith("Interactor Affordances")).ToArray())
                    Object.DestroyImmediate(child.gameObject);
                foreach (var child in visual.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 14;
            }
            var seq = Object.FindAnyObjectByType<SplatFXMemoryCardSequence>();
            seq.enableKeyboard = false;
            seq.cardDissolveDuration = .85f;
            seq.revealStartTime = 1.60f;
            seq.revealDuration = .84f;
            seq.particleCount = 22000;
            seq.actor.transform.SetPositionAndRotation(Entry+Heading*new Vector3(.15f,-.12f,3.42f),Heading*Quaternion.Euler(0,180,0));
            var fx = seq.particles;
            fx.particleShader = Shader.Find("SplatFX/ParticleDraw");
            fx.particleCount = seq.particleCount;
            fx.particleSize = .0072f;
            fx.flightDuration = 1.17f;
            fx.flightDelay = seq.cardDissolveDuration;
            fx.arcHeight = .31f;
            fx.swirl = .36f;
            fx.alphaGain = .71f;

            var card = seq.card;
            card.waitForTap = true;
            card.faceRect = (RectTransform)card.transform;
            card.transform.SetPositionAndRotation(Entry+Heading*new Vector3(-.13f,1.28f,1.73f),Heading);
            card.transform.localScale = Vector3.one*.000875f;
            card.GetComponent<Canvas>().worldCamera = overlay;
            card.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
            card.GetComponent<Image>().color = Color.clear;
            for (int i=0;i<4;i++) Object.DestroyImmediate(card.transform.Find("Accent"+i).gameObject);

            const string path = "Assets/SplatFX/Shaders/DormMemory.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!mat)
            {
                mat = new Material(Shader.Find("SplatFX/UI/DormMemory"));
                AssetDatabase.CreateAsset(mat,path);
            }
            card.dissolveMaterial = mat;
            foreach (var image in new[]{card.posterImage,card.videoImage})
            {
                image.material = mat;
                image.rectTransform.anchoredPosition = Vector2.zero;
                image.rectTransform.sizeDelta = new Vector2(520*.62f,925*.35f);
            }
            var experience = seq.gameObject.AddComponent<DormMemory>();
            experience.head = cam.transform;
            experience.title = Label(card,"Title",391,26,"I T H A C A     /     0 1");
            experience.hint = Label(card,"Hint",-408,36,"Tap to play");
            var badge = new GameObject("Playback cue",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            badge.layer = 14;
            badge.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            badge.transform.localScale = Vector3.one*.002f;
            ((RectTransform)badge.transform).sizeDelta = new Vector2(475,80);
            var backing = badge.AddComponent<Image>();
            backing.raycastTarget = false;
            const string badgePath = "Assets/SplatFX/Shaders/PlaybackCue.mat";
            var pill = AssetDatabase.LoadAssetAtPath<Material>(badgePath);
            if (!pill)
            {
                pill = new Material(mat);
                pill.SetFloat("_Badge",1);
                AssetDatabase.CreateAsset(pill,badgePath);
            }
            backing.material = pill;
            badge.GetComponent<CanvasGroup>().alpha = 0;
            var label = Object.Instantiate(experience.hint,badge.transform,false);
            label.rectTransform.anchoredPosition = Vector2.zero;
            label.fontSize = 35;
            label.rectTransform.sizeDelta = new Vector2(465,74);
            label.gameObject.AddComponent<Outline>().effectDistance = new Vector2(2,-2);
            experience.cue = label;
            experience.cueGroup = badge.GetComponent<CanvasGroup>();
            ClearDoorway(collision);
            EditorSceneManager.MarkSceneDirty(lab);
            if (!EditorSceneManager.SaveScene(lab,ScenePath)) throw new System.IO.IOException(ScenePath);
            EditorBuildSettings.scenes = new[]{new EditorBuildSettingsScene(ScenePath,true)}
                .Concat(EditorBuildSettings.scenes.Where(s=>s.path!=ScenePath)).ToArray();
        }

        static Text Label(SplatFXVideoCard card,string name,float y,int size,string value)
        {
            var t = card.transform.Find(name).GetComponent<Text>();
            t.font = AssetDatabase.LoadAssetAtPath<Font>("Assets/VRTemplateAssets/Fonts/Inter/Inter-Regular.ttf");
            t.text = value;
            t.color = Color.white;
            t.fontSize = size;
            t.rectTransform.anchorMin = t.rectTransform.anchorMax = t.rectTransform.pivot = Vector2.one*.5f;
            t.rectTransform.anchoredPosition = new Vector2(0,y);
            t.rectTransform.sizeDelta = new Vector2(480,66);
            return t;
        }

        static void ClearDoorway(Transform collision)
        {
            // Clearance just through the doorway. Keep the floor and the furniture
            // proxies outside this short swept volume in the scene copy.
            Physics.SyncTransforms();
            foreach (var hit in Physics.OverlapBox(Entry+Heading*new Vector3(0,1,.60f),
                new Vector3(.45f,.96f,1.03f),Heading,1<<9,QueryTriggerInteraction.Ignore))
                if (hit.transform.IsChildOf(collision) && hit.name.StartsWith("Obj_"))
                    hit.enabled = false;
        }
    }
}
