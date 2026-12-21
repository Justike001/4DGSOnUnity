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
System.Collections.IEnumerator Take()
{
    var folder="Temp/SpatialTake/";
    Directory.CreateDirectory(folder);
    const int w=1920,h=1080;
    var rt=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(w,h,TextureFormat.RGBA32,false);
    var saved=cam.targetTexture;
    var originalMask=cam.cullingMask;
    var hud=head.Find("P43_UICamera").GetComponent<Camera>();
    var log=new System.Text.StringBuilder();
    var yaw=rig.rotation;
    var look=head.localRotation;
    var none=default(DormHandInput.Sample);
    var hand=new DormHandInput.Sample{valid=true,palm=new Vector3(.1f,-.17f,.45f)};
    float Ease(float a,float b,float t)=>Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,t));
    float Track(float t,float[] ts,float[] vs)
    {
        if(t<=ts[0])return vs[0];
        for(int i=1;i<ts.Length;i++)
            if(t<=ts[i])return Mathf.Lerp(vs[i-1],vs[i],Mathf.SmoothStep(0,1,(t-ts[i-1])/Mathf.Max(.0001f,ts[i]-ts[i-1])));
        return vs[vs.Length-1];
    }
    // Tap, long pinch, tilt to inspect the door and cross at walking pace.
    float[] lookT = {0,1.9f,3.1f,4.9f,6.6f,8.1f,10,11.35f,12.97f,13.8f,15.4f,16.98f,17.48f,18.75f,21.8f,23.35f,24.12f,24.72f,25.82f,27.36f,29,30.8f,31.52f,32.04f,33.4f,35.6f,38f};
    float[] lookYaw = {0,-3,1,0,-5,0,0,-39,30,0,0,-14,-14,-1,3,0,-14,-14,0,0,1,1,19,19,4,-1,5};
    float[] lookPitch = {1,0,2,6,6,5,2,0,-2,1,1,0,0,2,3,1,1,1,1,-2,0,4,1,1,2,0,3};
    try
    {
        cam.targetTexture=rt;
        cam.cullingMask|=1<<14;
        hud.enabled=false;
        rig.rotation=Quaternion.Euler(0,p.memory.head.GetComponentInParent<IthacaPlayerSafety>().spawnYaw,0);
        head.localRotation=Quaternion.identity;
        // Fixed input path for capture. Keep live desktop input events out of the take.
        p.scripted=true;
        p.Restart();
        while(!p.Ready)yield return null;
        Vector3 start=rig.position;
        float t=0; int command=0;
        var previousLive=false;
        float lastTime=0;
        int loops=0;
        int n=0;
        using var manifest=new StreamWriter(folder+"time.txt");
        while(t<38 && n<2400)
        {
            float dt=Mathf.Clamp(Time.unscaledDeltaTime,.001f,.05f);
            t+=dt;
            if(command==0 && t>15.05f){p.Select(1);command++;}
            float shift=.24f*Ease(4.85f,6.44f,t)-.24f*Ease(6.44f,8.25f,t)
                +.18f*Ease(32.6f,35.6f,t)-.18f*Ease(35.6f,38,t);
            float walk=2.49f*Ease(6.88f,10.14f,t);
            Vector3 desire=start+right*shift+fwd*walk;
            float advance=Vector3.Dot(desire-rig.position,fwd);
            cc.Move(Vector3.ProjectOnPlane(desire-rig.position,Vector3.up));
            head.localRotation=Quaternion.Euler(Track(t,lookT,lookPitch),Track(t,lookT,lookYaw),0);
            hand.valid=true;
            hand.pinch=(t>1.88f&&t<3.92f)||(t>14.12f&&t<14.27f)||(t>17.19f&&t<17.32f)
                ||(t>24.42f&&t<27.69f)||(t>31.72f&&t<31.87f);
            hand.fist=(t>=21.70f&&t<22.13f)||(t>=22.94f&&t<23.32f);
            float drag=Ease(2.76f,3.68f,t)-Ease(4.1f,4.85f,t);
            float lift=Ease(25.52f,26.56f,t)-Ease(28,29,t);
            hand.palm=new Vector3(.1f+.205f*drag+.098f*lift,-.17f+.12f*drag+.146f*lift,.45f);
            p.Step(none,hand,false,dt);
            yield return new WaitForEndOfFrame();
            var old=RenderTexture.active;RenderTexture.active=rt;
            pic.ReadPixels(new Rect(0,0,w,h),0,0,false);RenderTexture.active=old;
            bool loop=previousLive && p.ActorLive && seq.actor.time<lastTime-.5f;
            if(loop)loops++;
            previousLive=p.ActorLive;
            lastTime=seq.actor.time;
            if(n%8==0 || loop)
                log.AppendLine(t.ToString("F2")+" "+p.stage+" item="+p.Index+" "+p.DistanceToDoor.ToString("F3")+" "
                    +seq.phase+" "+seq.particles.ActiveParticleCount+" album="+p.AlbumOpen+" extract="+seq.particles.extractMode+" target="+p.TargetFocused+" paused="+p.ActorPaused+" actorTime="+lastTime.ToString("F4")+" weight="+seq.particles.PortraitWeight.ToString("F3")+" frame="+n+(loop?" WRAP":""));
            File.WriteAllBytes(folder+n.ToString("0000")+".jpg",pic.EncodeToJPG(95));
            manifest.WriteLine(t.ToString("F5",System.Globalization.CultureInfo.InvariantCulture));
            n++;
        }
        File.WriteAllText(folder+"result.txt",log.ToString()+"Wraps "+loops+" / Final "+seq.phase+" "+seq.lastSpawnCount+" samples, "+n+" frames");
    }
    finally
    {
        hud.enabled=true;
        cam.targetTexture=saved;
        cam.cullingMask=originalMask;
        head.localRotation=look;rig.rotation=yaw;
        Object.Destroy(pic);Object.Destroy(rt);
        p.scripted=false;
        p.Restart();
    }
}
p.StartCoroutine(Take());return "started";
