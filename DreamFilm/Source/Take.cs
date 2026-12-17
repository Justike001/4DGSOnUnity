using UnityEngine;
using System.IO;
using SplatFX;
if(!Application.isPlaying || UnityEngine.XR.XRSettings.isDeviceActive) return "Desktop Play Mode required";
var seq = Object.FindAnyObjectByType<SplatFXMemoryCardSequence>();
var d = seq.GetComponent<DormMemory>();
var rig = Object.FindAnyObjectByType<IthacaPlayerSafety>();
var cam = Camera.main;
var a = seq.actor;
var card=seq.card;
var face=card.transform;
var eye=cam.transform;
var home = new Vector3(1.60f,0,.90f);
var rot = Quaternion.Euler(0,37,0);
Vector3 W(float x,float y,float z) => home + rot * new Vector3(x,y,z);
void Pose(float x,float y,float z,float yaw,float pitch,float fov)
{
    eye.SetPositionAndRotation(W(x,y,z),rot*Quaternion.Euler(pitch,yaw,0));
    cam.fieldOfView=fov;
    eye.Find("P43_UICamera").GetComponent<Camera>().fieldOfView=fov;
}
void Setup()
{
    foreach(var c in rig.GetComponentsInChildren<MonoBehaviour>(true))
        if(c && c.GetType().Name!="UniversalAdditionalCameraData") c.enabled=false;
    rig.GetComponent<CharacterController>().enabled=false;
    seq.ResetToIdle();
    d.enabled=false;
    card.canvasGroup.alpha=0;
    d.title.enabled=d.hint.enabled=false;
    d.cueGroup.alpha=0;
    a.Pause();
    a.SetTime(.5f);
    a.Push();
}
const int width=1920,height=1080,fps=30;
const bool scout=false;
var dir=scout?"Temp/DreamDraft/":"Temp/DreamTake/";
Directory.CreateDirectory(dir);
AnimationCurve PathCurve(params float[] pts)
{
    var c = new AnimationCurve();
    for(int i=0;i<pts.Length;i+=2) c.AddKey(pts[i],pts[i+1]);
    for(int i=0;i<c.length;i++)
    {
        UnityEditor.AnimationUtility.SetKeyLeftTangentMode(c,i,UnityEditor.AnimationUtility.TangentMode.ClampedAuto);
        UnityEditor.AnimationUtility.SetKeyRightTangentMode(c,i,UnityEditor.AnimationUtility.TangentMode.ClampedAuto);
    }
    return c;
}
var x=PathCurve(0,-.02f,4,.04f,8,.12f,12,.01f,15,-.08f,21,.01f,26,.08f,32,-.025f,36,-.12f,39,.025f,41.5f,.04f,44,-.125f,46,-.398f,48,-.59f,50,-.64f,52,-.58f,55,-.47f,59,-.37f,61,-.33f);
var y=PathCurve(0,1.41f,4,1.51f,7,1.55f,11,1.50f,15,1.52f,18,1.41f,23,1.46f,26,1.43f,35,1.48f,39,1.44f,44,1.525f,50,1.51f,56,1.46f,60,1.52f);
var z=PathCurve(0,-.29f,1,-.28f,4,.64f,6.8f,1.21f,10,1.52f,13.5f,1.60f,16,1.47f,19,1.51f,23,1.83f,26,2.02f,30,1.92f,34.5f,1.94f,36,1.79f,39,1.75f,42,2.04f,45,2.50f,48,3.065f,50,3.60f,52,4.04f,55,4.60f,59,4.84f,61,4.85f);
var yaw=PathCurve(0,-5,2,1.5f,4,-6,6,42,7.9f,97,10.45f,180,11.35f,185,13.8f,268,14.55f,282,17,355,18,365,21,354,24,354,26,357,28,366,31,364,34.4f,365,36,360,39.5f,361,42.5f,360,45,370,47,386,49,411,50.5f,443,52,473,54,502,56.3f,529,58,531,60.9f,523);
var pitch=PathCurve(0,21,3,4,5,-9,7,-13,9,1,10.6f,5,12,-2,13.98f,2,15.25f,3,17.65f,27,19.25f,24,21,6,24,3,26,4,28,5,31,3,34,4,36,-1,39,2,42,1,46,-1,49,-5,52,-4,55,4,58,3,61,-5);
var lens=PathCurve(0,57,4,62,8,66,11,60,14,56,18,66,21,60,26,54,31,51,34,52,37,62,40,60,45,54,50,64,54,62,57,63,61,65);
var roll=PathCurve(0,-3,3,1,5,2.5f,9,-1.1f,11,0,13,1.2f,15,-2,18,1.6f,21,.1f,25,-1,28,1,32,-.4f,35,2,37,-.35f,42,-1,49,1.45f,54,-.8f,57,.65f,61,-1.7f);
var motion=PathCurve(37.5f,.16667f,39.7f,.78f,40.55f,.95f,43.3f,.18f,45.9f,.405f,50.8f,.405f,53.54f,.895f,56.45f,.135f,58.72f,.885f,60.62f,.205f,61.49f,.65f);
var cardX=PathCurve(20,-.055f,24,-.05f,25.42f,-.015f,26.85f,.62f,28,.58f,31,.62f,33,.60f,34.5f,.615f);
var cardY=PathCurve(20,-.12f,23,.0f,25.45f,-.027f,26.3f,.083f,27,.06f,30,.072f,32,.068f,34.5f,.074f);
var cardW=PathCurve(20,.106f,22,.218f,25,.282f,25.52f,.27f,26.67f,.418f,27.5f,.389f,31,.397f,34.5f,.384f);
var turn=PathCurve(20,31,23,-3,25,1,25.48f,-4,26.25f,25,27.15f,3,31,8,34.5f,4);
var tilt=PathCurve(20,8,23,2,25,1,26.34f,-12,27.4f,-5,31,-2,34.5f,-5);
float Ease(float l,float r,float t) => Mathf.SmoothStep(0,1,Mathf.InverseLerp(l,r,t));
System.Collections.IEnumerator Film()
{
    Setup();
    seq.playAfterReveal=false;
    a.transform.position=W(.043f,-.14f,3.67f);
    seq.captureTime=20f/120;
    a.temporalCutoff=.05f;
    seq.cardDissolveDuration=1.08f;
    seq.particles.flightDuration=1.54f;
    seq.particles.arcHeight=.245f;
    seq.particles.swirl=.32f;
    seq.revealStartTime=2.15f;
    seq.revealDuration=.98f;
    seq.particles.particleSize=.006f;
    seq.particles.alphaGain=.72f;
    var rt=new RenderTexture(width,height,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(width,height,TextureFormat.RGB24,false);
    var video=new Texture2D(608,1080,TextureFormat.RGB24,false);
    var poster=card.posterImage.texture;
    var step = (System.Action<float>) System.Delegate.CreateDelegate(typeof(System.Action<float>),seq,"Step");
    var sim = (System.Action<float>) System.Delegate.CreateDelegate(typeof(System.Action<float>),seq.particles,"Simulate");
    seq.enabled=false;
    var oldFps=Time.captureFramerate;
    var oldRT=cam.targetTexture;
    var mat=card.FaceMaterial;
    int prevFrame=-1;
    var start=Time.realtimeSinceStartup;
    try
    {
        Time.captureFramerate=fps;
        cam.cullingMask|=1<<14;
        eye.Find("P43_UICamera").GetComponent<Camera>().enabled=false;
        cam.targetTexture=rt;
        yield return null;
        yield return null;
        for(int f=0;f<68*fps;f++)
        {
            if(scout && f%15!=0 && (f<34*fps || f>=38*fps))continue;
            float t=f/(float)fps;
            float walk=Ease(.95f,1.8f,t)*(1-Ease(5,6.3f,t))+.65f*Ease(19,20,t)*(1-Ease(24.5f,25,t))+.55f*Ease(40,42,t)*(1-Ease(53,55,t));
            float dance=Ease(57.7f,58.6f,t)*(1-Ease(60.5f,61.6f,t));
            float beat=(t-58.2f)*4.65f;
            float sway=Mathf.Sin(t*4.7f)*walk*.011f + dance*.063f*Mathf.Sin(beat);
            float bob=.01f*Mathf.Sin(t*1.46f)+.012f*Mathf.Sin(t*9.4f)*walk+dance*.044f*Mathf.Sin(beat*2);
            Pose(x.Evaluate(t)+sway,y.Evaluate(t)+bob,z.Evaluate(t),yaw.Evaluate(t)+.36f*Mathf.Sin(1.8f*t),pitch.Evaluate(t)+.28f*Mathf.Sin(1.37f*t)+dance*1.6f*Mathf.Sin(beat*2),lens.Evaluate(t));
            eye.Rotate(0,0,roll.Evaluate(t)+.14f*Mathf.Cos(3*t)+dance*3.3f*Mathf.Sin(beat));
            if(f<=1032)
            {
                float h=Ease(25.30f,26.8f,t);
                float dist=Mathf.Lerp(1.23f-.074f*Mathf.Clamp(t-20,0,6),.54f,h);
                float half=dist*Mathf.Tan(cam.fieldOfView*Mathf.Deg2Rad*.5f);
                Vector3 offset = new Vector3(cardX.Evaluate(t)+.008f*Mathf.Sin(3.12f*t),cardY.Evaluate(t)+.019f*Mathf.Sin(2.3f*t),0);
                face.position=eye.position+eye.forward*dist+eye.rotation*(offset*half);
                face.rotation=Quaternion.LookRotation(face.position-eye.position)*Quaternion.Euler(2*Mathf.Cos(t),turn.Evaluate(t),tilt.Evaluate(t)+1.1f*Mathf.Sin(t*2));
                face.localScale=Vector3.one*(cardW.Evaluate(t)*half*2/520f);
                card.canvasGroup.alpha=Ease(20.6f,23.85f,t);
                mat.SetFloat("_Hover",.25f+1.25f*Ease(24.3f,25.58f,t)*(1-Ease(25.58f,26.3f,t)));
                mat.SetFloat("_Playing",Ease(25.35f,25.72f,t));
                mat.SetFloat("_Progress",Mathf.Clamp01((t-26.05f)/7.91f));
                if(t>=26.05f)
                {
                    int id=Mathf.Clamp(Mathf.FloorToInt((t-26.05f)*148/7.91f),0,147);
                    if(id!=prevFrame)
                    {
                        video.LoadImage(File.ReadAllBytes("Temp/DreamVideo/v"+id.ToString("000")+".jpg"));
                        card.posterImage.texture=video;
                        prevFrame=id;
                    }
                }
            }
            if(f==1032){seq.Trigger();seq.particles.particlesPaused=true;}
            if(f>1032 && seq.IsTransitioning)
            {
                step(1f/fps);
                if(seq.IsTransitioning)
                {
                    seq.particles.transitionTime=seq.elapsed;
                    sim(1f/fps);
                }
            }
            if(t>=61.10f)
            {
                a.opacityScale=0;a.Pause();a.Push();
                float u=Ease(61,68,t);
                Pose(.024f,1.47f,.59f-.87f*u,0,5+u*3,57);
            }
            else if(t>37.56f)
            {
                a.Pause();
                a.opacityScale=1f;
                a.SetTime(motion.Evaluate(t));
            }
            yield return null;
            // Let Gaussian sorting settle at the new viewpoint and exposure time.
            if(t>=37.55f && t<61.15f) yield return null;
            yield return new WaitForEndOfFrame();
            if(!scout || f%15==0)
            {
                var prev=RenderTexture.active;
                RenderTexture.active=rt;
                pic.ReadPixels(new Rect(0,0,width,height),0,0,false);
                RenderTexture.active=prev;
                File.WriteAllBytes(dir+(scout?f/15:f).ToString("0000")+".jpg",pic.EncodeToJPG(97));
            }
        }
        File.WriteAllText(dir+"done.txt","particles="+seq.lastSpawnCount+" phase="+seq.phase+" elapsed="+(Time.realtimeSinceStartup-start));
    }
    finally
    {
        seq.enabled=true;
        Time.captureFramerate=oldFps;
        cam.cullingMask&=~(1<<14);
        eye.Find("P43_UICamera").GetComponent<Camera>().enabled=true;
        cam.targetTexture=oldRT;
        card.posterImage.texture=poster;
        Object.Destroy(pic);Object.Destroy(rt);Object.Destroy(video);
        seq.ResetToIdle();
    }
}
seq.StartCoroutine(Film());return dir;
