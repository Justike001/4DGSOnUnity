using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Video;
using GaussianSplatting4D.Runtime;

namespace SplatFX.Editor
{
    public static class AlbumPortalBuilder
    {
        public const string Path="Assets/SplatFX/Scenes/ITHACA_AlbumPortal.unity";

        [MenuItem("SplatFX/Spatial Album/Build walk-through portal")]
        public static void Build()
        {
            if(Application.isPlaying || Enumerable.Range(0,SceneManager.sceneCount).Any(i=>SceneManager.GetSceneAt(i).isDirty))
                throw new System.InvalidOperationException("Save edits and exit Play Mode first.");
            var clip=AssetDatabase.LoadAssetAtPath<VideoClip>("Assets/Video/dorm_32.mp4");
            var glass=Shader.Find("SplatFX/Portal/Glass");
            var fill=Shader.Find("SplatFX/Portal/Room");
            if(!clip || !glass || !fill || ShaderUtil.ShaderHasError(glass) || ShaderUtil.ShaderHasError(fill))
                throw new System.InvalidOperationException("Check clip and portal shaders.");
            var scene=EditorSceneManager.OpenScene(DormMemoryBuilder.ScenePath);
            var portal=new GameObject("Album Portal").AddComponent<AlbumPortal>();
            portal.clip=clip;
            portal.glass=glass;
            portal.memory=Object.FindAnyObjectByType<DormMemory>();
            portal.safety=Object.FindAnyObjectByType<IthacaPlayerSafety>();
            portal.room=GameObject.Find("GaussianVisual").GetComponent<GaussianSplatRenderer>();
            portal.roomCollision=portal.room.transform.parent.Find("CollisionRoot").gameObject;
            portal.room.m_ShaderSplats=fill;
            portal.chromaKeyBackground=true;
            portal.chromaKeyColor=new Color(1f,0f,1f,0f);
            var card=portal.memory.GetComponent<SplatFXMemoryCardSequence>().card;
            card.transform.position+=portal.safety.transform.forward*.74f;
            var cam=Camera.main;
            cam.clearFlags=CameraClearFlags.SolidColor;
            cam.backgroundColor=Color.clear;
            cam.allowHDR=false;
            cam.allowMSAA=false;
            if(!EditorSceneManager.SaveScene(scene,Path)) throw new System.IO.IOException(Path);
        }
    }
}
