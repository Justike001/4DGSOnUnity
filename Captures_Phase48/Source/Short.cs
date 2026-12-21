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
    var folder="Temp/MotionShort/";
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
        p.Open();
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
        var startFrame=p.Player.frame;
        p.Step(none,none,true,.015f);
        var fx=seq.particles;
        int n=0;
        float start=Time.realtimeSinceStartup;
        while(p.Transforming && Time.realtimeSinceStartup-start<8)
        {
            p.Step(none,none,false,Time.unscaledDeltaTime);
            yield return new WaitForEndOfFrame();
            if(fx.ActiveParticleCount>0 && fx.transitionTime>=n*.16f)
            {
                Capture("p"+n);
                if(n==4 || n==15){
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
        File.WriteAllText(folder+"done.txt",seq.phase+" "+seq.lastSpawnCount+" "+n+" video frames "+startFrame+" -> "+p.Player.frame);
    } finally {
        cam.targetTexture=oldRT;cam.cullingMask=oldMask;hud.enabled=true;p.scripted=false;p.Restart();
        Object.Destroy(pic);Object.Destroy(rt);
    }
}
p.StartCoroutine(Run());return "started";
