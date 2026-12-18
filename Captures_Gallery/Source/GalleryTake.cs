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
    var folder="Temp/GalleryTake/";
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
    // Smooth camera keys: t, yaw, pitch. Glance left at the summoned album,
    // right into empty air to dismiss it, then back to centre for the orb.
    float[] lookT = {0,1.2f,1.8f,2.8f,3.8f,5.1f,5.9f,7.0f,7.6f,9.7f,10.7f,11.3f,12.0f,12.6f,13.2f,13.8f,14.8f,15.5f,16.3f,16.9f,17.5f,18.3f,20.6f,21.1f,21.7f,22.3f,23.0f,25.0f,26.4f,27.0f,28.0f,28.7f,29.3f,30.2f,32.0f,33.8f,34.2f,34.9f,35.5f,38f};
    float[] lookYaw = {0,0,-3,3,-2,0,-5,4,0,0,-42,-42,32,32,0,0,0,0,0,-14,-14,0,0,18,18,0,0,0,0,0,0,0,-14,-14,0,0,18,18,0,0};
    float[] lookPitch = {0,0,1,-1,1,0,0,0,0,0,2,2,-3,-3,0,0,0,0,0,1,1,0,0,0,0,0,0,0,0,0,0,1,1,0,0,0,0,0,0,0};
    float[] pinchTimes = {13.95f,17.25f,21.60f,26.60f,29.10f,34.40f};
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
        bool opened=false;
        int n=0;
        using var manifest=new StreamWriter(folder+"time.txt");
        while(t<38 && n<2400)
        {
            float dt=Mathf.Clamp(Time.unscaledDeltaTime,.001f,.05f);
            t+=dt;
            if(command==0 && t>1.20f){p.ToggleFilmstrip();command++;}
            if(command==1 && t>1.45f){p.Select(2);command++;}
            if(command==2 && t>2.25f){p.Select(6);command++;}
            if(command==3 && t>3.05f){p.Select(1);command++;}
            if(command==4 && t>3.95f){p.Select(0);command++;}
            if(command==5 && t>15.35f){p.Select(1);command++;}
            if(command==6 && t>27.25f){p.Select(1);command++;}
            if(!opened && t>5.15f){p.Open();opened=true;}
            // Portal parallax, then walk through the doorway into the dorm.
            float shift=.085f*Ease(5.3f,6.1f,t)-.085f*Ease(6.1f,6.9f,t)+.085f*Ease(6.9f,7.2f,t)-.085f*Ease(7.2f,7.45f,t);
            float walk=2.60f*Ease(7.35f,10.35f,t);
            Vector3 desire=start+right*shift+fwd*walk;
            float advance=Vector3.Dot(desire-rig.position,fwd);
            cc.Move(Vector3.ProjectOnPlane(desire-rig.position,Vector3.up));
            head.localRotation=Quaternion.Euler(Track(t,lookT,lookPitch),Track(t,lookT,lookYaw),0);
            if(t>13.8f)
            {
                hand.valid=true;
                hand.palm=new Vector3(.1f,-.17f,.45f);
                hand.pinch=false;
                for(int i=0;i<pinchTimes.Length;i++)
                    if(t>=pinchTimes[i] && t<pinchTimes[i]+.12f)hand.pinch=true;
                hand.fist=(t>=23.10f && t<23.95f) || (t>=24.60f && t<25.40f);
                p.Step(none,hand,false,dt);
            }
            else p.Step(none,none,false,dt);
            yield return new WaitForEndOfFrame();
            var old=RenderTexture.active;RenderTexture.active=rt;
            pic.ReadPixels(new Rect(0,0,w,h),0,0,false);RenderTexture.active=old;
            if(n%12==0)
                log.AppendLine(t.ToString("F2")+" "+p.stage+" item="+p.Index+" "+p.DistanceToDoor.ToString("F3")+" "
                    +seq.phase+" "+seq.particles.ActiveParticleCount+" album="+p.AlbumOpen+" extract="+seq.particles.extractMode+" target="+p.TargetFocused+" paused="+p.ActorPaused);
            File.WriteAllBytes(folder+n.ToString("0000")+".jpg",pic.EncodeToJPG(95));
            manifest.WriteLine(t.ToString("F5",System.Globalization.CultureInfo.InvariantCulture));
            n++;
        }
        File.WriteAllText(folder+"result.txt",log.ToString()+"Final "+seq.phase+" "+seq.lastSpawnCount+" samples, "+n+" frames");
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
