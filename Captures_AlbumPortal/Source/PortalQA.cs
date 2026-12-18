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
System.Collections.IEnumerator Test()
{
    var folder="Temp/PortalQA/";
    Directory.CreateDirectory(folder);
    const int w=1120,h=630;
    var rt=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(w,h,TextureFormat.RGBA32,false);
    var saved=cam.targetTexture;
    var log="";
    cam.targetTexture=rt;
    void Shot(string name)
    {
        var old=RenderTexture.active; RenderTexture.active=rt;
        pic.ReadPixels(new Rect(0,0,w,h),0,0,false);RenderTexture.active=old;
        int outside=0,inside=0;
        var pixels=pic.GetPixels32();
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            if(x<w/10||x>=w-w/10)outside+=pixels[y*w+x].a;
            if(x>w*.45f&&x<=w*.55f)inside+=pixels[y*w+x].a;
        }
        log+=name+" "+p.phase+" "+p.PlaneDistance.ToString("F2")+" "+head.position.ToString("F2")+" edgeA="+outside/(w*h/5)+" centerA="+inside/(w*h/10)+"\n";
        File.WriteAllBytes(folder+name+".png",pic.EncodeToPNG());
        File.WriteAllText(folder+"status.txt",log);
    }
    try {
        p.Restart();
        while(!p.Ready)yield return null;
        yield return new WaitForSecondsRealtime(1.1f);
        yield return new WaitForEndOfFrame();
        Shot("album");
        p.Open();
        yield return new WaitForSecondsRealtime(.98f);yield return new WaitForEndOfFrame();
        Shot("split");
        while(p.phase==AlbumPortal.Phase.Opening)yield return null;
        yield return new WaitForEndOfFrame();Shot("gate");
        cc.Move(right*.40f);yield return null;yield return new WaitForEndOfFrame();Shot("angle");
        cc.Move(right*-.40f);
        for(int i=0;i<46;i++){
            cc.Move(fwd*.05f);
            yield return null;
            if(i==18 || i==33 || i==37 || i==39 || i==45){yield return new WaitForEndOfFrame();Shot("step"+i);}
        }
        yield return new WaitForSecondsRealtime(.55f);yield return new WaitForEndOfFrame();Shot("entered");
    }finally{
        cam.targetTexture=saved;
        Object.Destroy(pic);Object.Destroy(rt);
        p.Restart();
    }
}
p.StartCoroutine(Test());return "probe";
