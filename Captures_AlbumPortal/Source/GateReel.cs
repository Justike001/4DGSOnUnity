using System.IO;
using UnityEngine;
using SplatFX;
var p=Object.FindAnyObjectByType<AlbumPortal>();
if(!Application.isPlaying || !p || UnityEngine.XR.XRSettings.isDeviceActive)return "No desktop portal";
var head=p.memory.head;
var cam=head.GetComponent<Camera>();
var rig=p.safety.xrOrigin;
var cc=p.safety.controller;
var seq=p.memory.GetComponent<SplatFXMemoryCardSequence>();
var fwd=p.Panel.forward;
var right=p.Panel.right;
System.Collections.IEnumerator Take()
{
    var folder="Temp/GateReel/";
    Directory.CreateDirectory(folder);
    const int w=1600,h=900;
    var rt=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(w,h,TextureFormat.RGBA32,false);
    var saved=cam.targetTexture;
    var originalMask=cam.cullingMask;
    var hud=head.Find("P43_UICamera").GetComponent<Camera>();
    var log=new System.Text.StringBuilder();
    var yaw=rig.rotation;
    var look=head.localRotation;
    float Ease(float a,float b,float t)=>Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,t));
    try
    {
        cam.targetTexture=rt;
        cam.cullingMask|=1<<14;
        hud.enabled=false;
        rig.rotation=Quaternion.Euler(0,p.safety.spawnYaw,0);
        head.localRotation=Quaternion.identity;
        p.Restart();
        while(!p.Ready)yield return null;
        Vector3 start=rig.position;
        float t=0;
        bool opened=false,selected=false,released=false;
        int n=0;
        using var manifest=new StreamWriter(folder+"time.txt");
        while(t<23 && n<2500)
        {
            float dt=Mathf.Clamp(Time.unscaledDeltaTime,.001f,.05f);
            t+=dt;
            if(!opened && t>3.2f){p.Open();opened=true;}
            float shift=.235f*Ease(4.6f,6.7f,t)-.30f*Ease(6.7f,8.6f,t)+.065f*Ease(8.6f,10,t);
            float advance=2.38f*Ease(7.25f,11.55f,t);
            Vector3 desire=start+right*shift+fwd*advance;
            cc.Move(Vector3.ProjectOnPlane(desire-rig.position,Vector3.up));
            float angle=-6*Ease(4.6f,6.7f,t)+6*Ease(6.7f,8.6f,t)
                +51*Ease(11.1f,12.72f,t)-81*Ease(12.72f,15.12f,t)+30*Ease(15.12f,16.56f,t);
            head.localRotation=Quaternion.Euler(3+3*Ease(3,5,t)-8*Ease(9,12.2f,t)+6*Ease(14.4f,16,t),angle,0);
            if(t>17.25f && !selected && seq.card.interactable && p.phase==AlbumPortal.Phase.Memory)
            {
                selected=true;seq.card.SimulateClick();
            }
            if(t>19.18f && selected && !released && seq.phase==SplatFXMemoryCardSequence.Phase.Preview)
            {
                released=true;p.memory.SendMessage("Release");
            }
            yield return new WaitForEndOfFrame();
            var old=RenderTexture.active;RenderTexture.active=rt;
            pic.ReadPixels(new Rect(0,0,w,h),0,0,false);RenderTexture.active=old;
            if(n%12==0)
                log.AppendLine(t.ToString("F2")+" "+p.phase+" "+p.PlaneDistance.ToString("F3")+" "+seq.phase+" "+seq.particles.ActiveParticleCount);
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
        p.Restart();
    }
}
p.StartCoroutine(Take());return "started";
