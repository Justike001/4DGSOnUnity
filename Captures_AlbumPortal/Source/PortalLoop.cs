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
System.Collections.IEnumerator Run(){
    p.Restart();
    float timeout=Time.realtimeSinceStartup+15;
    bool end=false,loop=false;
    string report="";
    double prev=0;
    while(Time.realtimeSinceStartup<timeout && !loop)
    {
        yield return null;
        var now=p.Player.time;
        if(now>6.5)end=true;
        if(end && now>.32 && now<2 && now>prev)loop=true;
        prev=now;
    }
    report+="loop="+loop+" videoTime="+prev+"\n";
    p.Open();
    while(p.phase==AlbumPortal.Phase.Opening)yield return null;
    var original=rig.position;
    cc.Move(right*1.08f);
    yield return null;
    for(int i=0;i<25;i++){cc.Move(fwd*.084f); yield return null;}
    report+="outside="+p.phase+" side="+p.PlaneDistance+" offset="+Vector3.Dot(rig.position-original,right)+"\n";
    p.Restart();
    File.WriteAllText("Temp/PortalQA/loop.txt",report);
}
p.StartCoroutine(Run());return "checking";
