using System.IO;
using UnityEngine;
using SplatFX;
var p=Object.FindAnyObjectByType<SpatialAlbum>();
if(!Application.isPlaying || !p || p.scripted || UnityEngine.XR.XRSettings.isDeviceActive)return "No desktop gallery";
var head=p.memory.head;
var cam=head.GetComponent<Camera>();
var rig=head.GetComponentInParent<IthacaPlayerSafety>().xrOrigin;
var cc=rig.GetComponent<CharacterController>();
var seq=p.memory.GetComponent<SplatFXMemoryCardSequence>();
var fwd=rig.forward;
var right=rig.right;
System.Collections.IEnumerator Run()
{
    var folder="Temp/SpatialMotion/";
    Directory.CreateDirectory(folder);
    const int w=1280,h=720;
    var rt=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(w,h,TextureFormat.RGBA32,false);
    var hud=head.Find("P43_UICamera").GetComponent<Camera>();
    var oldMask=cam.cullingMask;
    var oldRT=cam.targetTexture;
    var none=default(DormHandInput.Sample);
    void Capture(string name)
    {
        var old=RenderTexture.active; RenderTexture.active=rt;
        pic.ReadPixels(new Rect(0,0,w,h),0,0,false);RenderTexture.active=old;
        File.WriteAllBytes(folder+name+".png",pic.EncodeToPNG());
    }
    try{
        p.scripted=true;p.Restart();
        hud.enabled=false;cam.cullingMask|=1<<14;
        cam.targetTexture=rt;
        while(!p.Ready)yield return null;
        for(int i=0;i<55;i++){p.Step(none,none,false,.02f);yield return null;}
        var hand=new DormHandInput.Sample{valid=true,palm=new Vector3(.1f,-.17f,.45f)};
        for(int i=0;i<16;i++)p.Step(none,hand,false,.016f);
        hand.pinch=true;
        p.Step(none,hand,false,.016f);
        for(int i=0;i<91;i++){
            hand.palm.x=.1f+.22f*Mathf.SmoothStep(0,1,Mathf.InverseLerp(48,88,i));
            p.Step(none,hand,false,.02f);
            yield return new WaitForEndOfFrame();
            if(i==46||i==89)Capture("window"+i);
        }
        var report="held gate="+p.stage+" elapsed="+p.StageTime+"\n";
        hand.pinch=false;
        for(int j=0;j<=100;j++)
        {
            p.Step(none,none,false,.02f);
            yield return new WaitForEndOfFrame();
            if(j%10==0)Capture("gate"+j);
        }
        for(int i=0;i<50;i++){cc.Move(fwd*.052f);p.Step(none,none,false,.017f);yield return null;}
        for(int i=0;i<155;i++)p.Step(none,none,false,.05f);
        p.SummonInRoom();
        for(int i=0;i<40;i++)p.Step(none,none,false,.02f);
        p.Select(1);
        for(int i=0;i<60;i++){p.Step(none,none,false,.02f);yield return null;}
        var look=head.localRotation;
        head.rotation=Quaternion.LookRotation(p.Panel.position-head.position);
        hand.palm.x=.1f;
        for(int i=0;i<18;i++)p.Step(none,hand,false,.016f);
        hand.pinch=true;
        p.Step(none,hand,false,.016f);
        head.localRotation=look;
        var fx=seq.particles;
        int n=0;
        float start=Time.realtimeSinceStartup;
        float heldFor=0;
        var initialPoint=fx.extractGatherPoint;
        while(p.Transforming && Time.realtimeSinceStartup-start<10)
        {
            if(fx.PortraitWeight>.99f && hand.pinch){
                heldFor+=Time.unscaledDeltaTime;
                if(heldFor>.98f)hand.pinch=false;
                float k=Mathf.SmoothStep(0,1,(heldFor-.15f)/.58f);
                hand.palm=new Vector3(.1f+.16f*k,-.17f+.102f*k,.45f);
            }
            p.Step(none,hand,false,Time.unscaledDeltaTime);
            yield return new WaitForEndOfFrame();
            var delta=fx.extractGatherPoint-initialPoint;
            if(fx.ActiveParticleCount>0 && (fx.transitionTime>=n*.16f || (n==8 && heldFor>.86f)))
            {
                Capture("hold"+n);
                report+=n+" t="+fx.transitionTime.ToString("F3")+" weight="+fx.PortraitWeight.ToString("F3")+" offset="+delta.ToString("F3")+"\n";
                if(n==8 || n==15){
                    var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                    foreach(var field in new[]{"_particles","_snapshot"}){
                        var b=(GraphicsBuffer)fx.GetType().GetField(field,flags).GetValue(fx);
                        var buffer=new float[b.count*b.stride/4];b.GetData(buffer);
                        byte[] raw=new byte[buffer.Length*4];System.Buffer.BlockCopy(buffer,0,raw,0,raw.Length);
                        File.WriteAllBytes(folder+n+field+".bin",raw);
                    }
                    File.WriteAllText(folder+"metrics.txt","actor "+fx.target.transform.position.ToString("F4")+" right "+fx.target.transform.right.ToString("F4")+" camera "+head.position.ToString("F4")+" hand "+fx.extractGatherPoint.ToString("F4")+" panel "+p.Panel.position.ToString("F4")+" forward "+fwd.ToString("F4")+" count "+fx.ActiveParticleCount);
                }
                n++;
            }
        }
        yield return new WaitForEndOfFrame();
        Capture("end");
        report+="result="+seq.phase+" count="+seq.lastSpawnCount+"\n";
        p.CloseInRoom();
        seq.actor.SetTime(.88f);
        seq.actor.Play();
        float prev=.88f;
        bool wrapped=false;
        int after=0;
        for(int k=0;k<60 && after<4;k++){
            yield return new WaitForEndOfFrame();
            float tt=seq.actor.time;
            if(tt<prev)wrapped=true;
            if(wrapped)after++;
            Capture("seam"+k.ToString("00"));
            report+="seam"+k.ToString("00")+" t="+tt.ToString("F5")+"\n";
            prev=tt;
        }
        File.WriteAllText(folder+"test.txt",report+"wrapped="+wrapped+"\n");
        File.WriteAllText(folder+"done.txt",seq.phase+" "+seq.lastSpawnCount+" "+n);
    } finally {
        cam.targetTexture=oldRT;cam.cullingMask=oldMask;hud.enabled=true;p.scripted=false;p.Restart();
        Object.Destroy(pic);Object.Destroy(rt);
    }
}
p.StartCoroutine(Run());return "started";
