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
            var extra=AssetDatabase.LoadAssetAtPath<VideoClip>("Assets/Video/4dgs_test_qyh.mp4");
            var glass=Shader.Find("SplatFX/AlbumGlass");
            var dot=Shader.Find("SplatFX/AlbumDot");
            var fill=Shader.Find("SplatFX/Portal/Room");
            var photos=new[]{"sunset_road","night_walk","shoes","courtyard_night","hallway_luggage","desk"}
                .Select(name=>AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/SplatFX/Album/Photos/"+name+".jpg")).ToArray();
            if(photos.Any(p=>!p))throw new System.InvalidOperationException("Missing album photograph.");
            if(!clip || !extra || !glass || !dot || !fill || ShaderUtil.ShaderHasError(glass) || ShaderUtil.ShaderHasError(dot) || ShaderUtil.ShaderHasError(fill))
                throw new System.InvalidOperationException("Check the album clips and shaders.");
            var scene=EditorSceneManager.OpenScene(DormMemoryBuilder.ScenePath);
            var album=new GameObject("Spatial Album").AddComponent<SpatialAlbum>();
            album.movie=clip;
            album.movies=new[]{extra};
            album.releaseClip=extra;
            album.roomScale=.55f;
            album.roomDistance=1.62f;
            album.roomSideOffset=.44f;
            album.photos=photos;
            album.glass=glass;
            album.dot=dot;
            album.memory=Object.FindAnyObjectByType<DormMemory>();
            album.room=GameObject.Find("GaussianVisual").GetComponent<GaussianSplatRenderer>();
            album.room.m_ShaderSplats=fill;
            album.chromaKeyBackground=true;
            album.chromaKeyColor=new Color(1f,0f,1f,0f);
            var seq=album.memory.GetComponent<SplatFXMemoryCardSequence>();
            seq.useCardSource=false;
            seq.particleCount=44000;
            if(seq.particles)seq.particles.particleCount=44000;
            seq.card.transform.position+=
                Object.FindAnyObjectByType<IthacaPlayerSafety>().transform.forward*.74f;
            seq.card.gameObject.SetActive(false);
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
