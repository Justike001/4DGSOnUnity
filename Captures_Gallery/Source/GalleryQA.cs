using System.IO;
using UnityEngine;
using SplatFX;
var p=Object.FindAnyObjectByType<SpatialAlbum>();
if(!Application.isPlaying || !p || UnityEngine.XR.XRSettings.isDeviceActive)return "No desktop gallery";
var head=p.memory.head;
var cam=head.GetComponent<Camera>();
var rig=head.GetComponentInParent<IthacaPlayerSafety>().xrOrigin;
var cc=rig.GetComponent<CharacterController>();
var seq=p.memory.GetComponent<SplatFXMemoryCardSequence>();
var fwd=rig.forward;
var right=rig.right;
System.Collections.IEnumerator Test()
{
    string folder="Temp/SpatialQA/";
    Directory.CreateDirectory(folder);
    var log="";
    const int w=1280,h=720;
    var rt=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(w,h,TextureFormat.RGBA32,false);
    var saved=cam.targetTexture;
    var look=head.localRotation;
    var none=default(DormHandInput.Sample);
    var hand=new DormHandInput.Sample{valid=true,palm=new Vector3(.1f,-.17f,.45f)};
    void Shot(string name,bool transparent=false)
    {
        var old=RenderTexture.active; RenderTexture.active=rt;
        pic.ReadPixels(new Rect(0,0,w,h),0,0,false);RenderTexture.active=old;
        var pixels=pic.GetPixels32();
        log+=name+" "+p.stage+" id="+p.Index+" ready="+p.Ready+" outside="+pixels[3].a+" center="+pixels[w*h/2+w/2].a
            +" dist="+p.DistanceToDoor.ToString("F2")+" album="+p.AlbumOpen+" target="+p.TargetFocused
            +" seq="+seq.phase+" parts="+seq.particles.ActiveParticleCount+" extract="+seq.particles.extractMode+" paused="+p.ActorPaused+"\n";
        File.WriteAllBytes(folder+name+".png",pic.EncodeToPNG());
        File.WriteAllText(folder+"log.txt",log);
    }
    System.Collections.IEnumerator PinchAt(Vector3 world)
    {
        head.rotation=Quaternion.LookRotation(world-head.position);
        hand.pinch=false;hand.fist=false;
        for(int i=0;i<16;i++)p.Step(none,hand,false,.015f);
        hand.pinch=true;
        p.Step(none,hand,false,.015f);
        hand.pinch=false;
        p.Step(none,hand,false,.015f);
        yield return null;
    }
    System.Collections.IEnumerator StepFor(float seconds)
    {
        float t=0;
        while(t<seconds){float dt=Mathf.Clamp(Time.unscaledDeltaTime,.001f,.02f);t+=dt;p.Step(none,none,false,dt);yield return null;}
    }
    try{
        cam.targetTexture=rt;
        p.Restart();
        while(!p.Ready)yield return null;
        yield return new WaitForSecondsRealtime(1.25f);yield return new WaitForEndOfFrame();Shot("main");
        p.TogglePlayback();
        double before=p.Player.time;
        yield return new WaitForSecondsRealtime(.43f);yield return new WaitForEndOfFrame();Shot("pause");
        log+="paused="+(p.Paused && !p.Player.isPlaying && System.Math.Abs(p.Player.time-before)<.1)+"\n";
        p.TogglePlayback();
        p.ToggleFilmstrip();
        yield return new WaitForSecondsRealtime(.55f);yield return new WaitForEndOfFrame();Shot("filmstrip");
        p.Nudge(1);
        yield return new WaitForSecondsRealtime(.115f);yield return new WaitForEndOfFrame();Shot("switch");
        yield return new WaitForSecondsRealtime(.82f);yield return new WaitForEndOfFrame();Shot("portrait");
        p.ToggleGrid();
        yield return new WaitForSecondsRealtime(.86f);yield return new WaitForEndOfFrame();Shot("grid");
        p.Select(2);
        yield return new WaitForSecondsRealtime(.95f);yield return new WaitForEndOfFrame();Shot("sunset");
        p.Select(6);
        yield return new WaitForSecondsRealtime(1.15f);yield return new WaitForEndOfFrame();Shot("tall");
        p.Select(0);
        yield return new WaitForSecondsRealtime(1.35f);
        p.Open();
        yield return new WaitForSecondsRealtime(.63f);yield return new WaitForEndOfFrame();Shot("rise");
        yield return new WaitForSecondsRealtime(.55f);yield return new WaitForEndOfFrame();Shot("split");
        yield return new WaitForSecondsRealtime(1);yield return new WaitForEndOfFrame();Shot("door");
        cc.Move(right*.37f);yield return null;yield return new WaitForEndOfFrame();Shot("side");
        cc.Move(-right*.37f);
        for(int i=0;i<49;i++){cc.Move(fwd*.05f);yield return null;}
        yield return new WaitForEndOfFrame();Shot("inside");

        // In-room album flow, driven with simulated hand pinch.
        p.scripted=true;
        float turn=0;
        while(p.stage==SpatialAlbum.Stage.LookAround && turn<8)
        {
            turn+=Time.unscaledDeltaTime;
            head.localRotation=Quaternion.Euler(0,Mathf.Sin(turn*1.4f)*42f,0);
            p.Step(none,none,false,Mathf.Clamp(Time.unscaledDeltaTime,.001f,.02f));
            yield return null;
        }
        head.localRotation=Quaternion.identity;
        yield return StepFor(.75f);
        Shot("room");
        yield return PinchAt(head.position+head.forward*2f);
        head.localRotation=Quaternion.identity;
        yield return StepFor(.2f);Shot("roomRise");
        yield return StepFor(.7f);Shot("roomAlbum");
        p.Select(1);
        yield return StepFor(1.15f);Shot("roomTarget");
        yield return PinchAt(p.Panel.position);
        head.localRotation=Quaternion.identity;
        float wait=0;
        while(wait<4 && (seq.particles.ActiveParticleCount==0 || seq.particles.transitionTime<.24f)){wait+=.016f;p.Step(none,none,false,.016f);yield return null;}
        Shot("roomExtract");
        wait=0;
        while(wait<4 && seq.particles.transitionTime<.9f){wait+=.016f;p.Step(none,none,false,.016f);yield return null;}
        Shot("roomGather");
        wait=0;
        while(wait<4 && seq.particles.transitionTime<1.5f){wait+=.016f;p.Step(none,none,false,.016f);yield return null;}
        Shot("roomFly");
        wait=0;
        while(wait<4 && (seq.phase!=SplatFXMemoryCardSequence.Phase.Revealing || seq.actor.opacityScale<.28f)){wait+=.016f;p.Step(none,none,false,.016f);yield return null;}
        Shot("roomReveal");
        while(p.stage==SpatialAlbum.Stage.Transforming){p.Step(none,none,false,.016f);yield return null;}
        yield return StepFor(.45f);Shot("roomActor");
        p.ToggleActorPause();
        yield return StepFor(.35f);Shot("roomPaused");
        p.ToggleActorPause();
        yield return StepFor(.25f);
        head.localRotation=Quaternion.Euler(0,18f,0);
        yield return PinchAt(head.position+head.forward*2f);
        head.localRotation=Quaternion.identity;
        yield return StepFor(.35f);Shot("roomClosed");
        yield return PinchAt(head.position+head.forward*2f);
        head.localRotation=Quaternion.identity;
        yield return StepFor(.85f);Shot("roomAgain");
        p.Select(1); yield return StepFor(1.15f);Shot("roomAgainTarget");
    }finally{
        cam.targetTexture=saved;head.localRotation=look;
        Object.Destroy(pic);Object.Destroy(rt);
        p.scripted=false;p.Restart();
    }
}
p.StartCoroutine(Test());return "checking "+p.Count;
