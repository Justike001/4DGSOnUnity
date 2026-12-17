using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Video;
using GaussianSplatting4D.Runtime;

namespace SplatFX.Editor
{
    public static class SpatialAlbumBuilder
    {
        public const string Path="Assets/SplatFX/Scenes/ITHACA_SpatialAlbum.unity";

        [MenuItem("SplatFX/Spatial Album/Build separate scene")]
        public static void Build()
        {
            if(Application.isPlaying || Enumerable.Range(0,SceneManager.sceneCount).Any(i=>SceneManager.GetSceneAt(i).isDirty))
                throw new System.InvalidOperationException("Save scene edits and exit Play Mode first.");
            var clip=AssetDatabase.LoadAssetAtPath<VideoClip>("Assets/Video/dorm_32.mp4");
            var glass=Shader.Find("SplatFX/AlbumGlass");
            var fill=Shader.Find("SplatFX/RoomFromFilm");
            if(!clip || !glass || !fill || ShaderUtil.ShaderHasError(glass) || ShaderUtil.ShaderHasError(fill))
                throw new System.InvalidOperationException("Check the album clip and shaders.");
            var scene=EditorSceneManager.OpenScene(DormMemoryBuilder.ScenePath);
            var album=new GameObject("Spatial Album").AddComponent<SpatialAlbum>();
            album.movie=clip;
            album.glass=glass;
            album.memory=Object.FindAnyObjectByType<DormMemory>();
            album.room=GameObject.Find("GaussianVisual").GetComponent<GaussianSplatRenderer>();
            album.room.m_ShaderSplats=fill;
            album.gameObject.AddComponent<SplatFXPassthroughProbe>();
            // Passthrough-ready presentation: transparent camera background (the real world shows
            // through on a headset) and no HDR/MSAA on the colour buffer.
            var cam=Camera.main;
            cam.clearFlags=CameraClearFlags.SolidColor;
            cam.backgroundColor=new Color(0f,0f,0f,0f);
            cam.allowHDR=false;
            cam.allowMSAA=false;
            if(!EditorSceneManager.SaveScene(scene,Path))throw new System.IO.IOException(Path);
        }
    }
}
