using System.IO;
using UnityEngine;
using SplatFX;
var p=Object.FindAnyObjectByType<SpatialAlbum>();
if(!Application.isPlaying||!p||p.scripted||UnityEngine.XR.XRSettings.isDeviceActive)return "Desktop Play Mode required";
var head=p.memory.head;
var cam=head.GetComponent<Camera>();
var rig=head.GetComponentInParent<IthacaPlayerSafety>().xrOrigin;
var cc=rig.GetComponent<CharacterController>();
var seq=p.memory.GetComponent<SplatFXMemoryCardSequence>();
var fold=p.GetComponent<AlbumTimeFold>();
if(!fold || !fold.enabled)return "missing effect";
System.Collections.IEnumerator Take()
{
    const int w=1920,h=1080;
    var folder="Temp/ExposureFinal/";
    Directory.CreateDirectory(folder);
    var rt=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
    var pic=new Texture2D(w,h,TextureFormat.RGB24,false);
    var hud=head.Find("P43_UICamera").GetComponent<Camera>();
    var mask=cam.cullingMask;
    var previous=cam.targetTexture;
    var prior=head.localRotation;
    var fps=Time.captureFramerate;var fov=cam.fieldOfView;
    var log=new System.Text.StringBuilder();
    var no=default(DormHandInput.Sample);
    var hand=new DormHandInput.Sample{valid=true,palm=head.localPosition+new Vector3(.21f,-.23f,.38f)};
    void Check(bool pass,string text){log.AppendLine((pass?"PASS ":"FAIL ")+text);}
    void Advance(int count){for(int j=0;j<count;j++)p.Step(no,no,false,.02f);}
    void Capture(int n)
    {
        var old=RenderTexture.active;
        RenderTexture.active=rt;
        pic.ReadPixels(new Rect(0,0,w,h),0,0,false);
        RenderTexture.active=old;
        File.WriteAllBytes(folder+n.ToString("D4")+".jpg",pic.EncodeToJPG(96));
    }
    try
    {
        p.scripted=true;
        p.Restart();
        hud.enabled=false;cam.cullingMask|=1<<14;
        cam.targetTexture=rt;
        float start=Time.realtimeSinceStartup;
        while(!p.Ready && Time.realtimeSinceStartup-start<10)yield return null;
        Advance(55);p.Open();Advance(104);
        for(int j=0;j<11;j++){cc.Move(rig.forward*.05f);Advance(1);yield return null;}
        Advance(370);p.SummonInRoom();Advance(55);p.Select(1);Advance(110);
        var button=p.Panel.parent.Find("Spatial action");
        var aim=new Ray(head.position,button.position-head.position);
        for(int i=0;i<30;i++)p.Step(no,hand,false,.015f,aim);
        hand.pinch=true;p.Step(no,hand,false,.015f,aim);hand.pinch=false;
        Check(p.Transforming,"eye pinch starts portrait extraction");
        start=Time.realtimeSinceStartup;
        while(p.Transforming && Time.realtimeSinceStartup-start<12)
        {
            p.Step(no,no,false,Time.unscaledDeltaTime);
            yield return null;
        }
        Check(p.ActorLive && seq.actor.playing,"actor live");
        if(!p.ActorLive)yield break;
        p.CloseInRoom();
        Advance(35);
        Vector3 target=seq.particles.PortraitCenter;
        head.rotation=Quaternion.LookRotation(target-head.position);
        cam.fieldOfView=52f;Time.captureFramerate=30;
        seq.actor.SetTime(.56f);
        Vector3 R=head.position+head.rotation*new Vector3(.218f,-.126f,.44f);
        Vector3 L=head.position+head.rotation*new Vector3(-.206f,-.12f,.49f);
        bool rightFlight=false,leftFlight=false,correctRight=true,correctLeft=true;
        bool noEarlyStop=true,noEarlyPlay=true;
        int impact=-1,resume=-1;
        float frozen=0;
        var field=typeof(AlbumTimeFold).GetField("phase",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        var marks=typeof(AlbumTimeFold).GetField("samples",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        for(int i=0;i<221;i++)
        {
            bool useLeft=i>=80 && i<132;
            hand.palm=head.parent.InverseTransformPoint(useLeft?L:R);
            if(i>=31 && i<50)hand.palm+=new Vector3(.065f,-.08f,0);
            if(i>=107 && i<120)hand.palm+=new Vector3(-.06f,0,0);
            hand.fist=(i>=21 && i<60)||(i>=95 && i<125)||(i>=155 && i<164)||(i>=176 && i<186);
            p.Step(useLeft?hand:no,useLeft?no:hand,false,1f/30);
            yield return new WaitForEndOfFrame();
            if(i<150)Capture(i);
            if(fold.InFlight && i<80)
            {
                rightFlight=true;correctRight&=Vector3.Distance(fold.Origin,R)<.0001f;
                noEarlyStop&=seq.actor.playing && !p.ActorPaused;
            }
            if(fold.InFlight && useLeft)
            {
                leftFlight=true;correctLeft&=Vector3.Distance(fold.Origin,L)<.0001f;
                noEarlyPlay&=!seq.actor.playing && p.ActorPaused && seq.actor.time==frozen;
            }
            if(impact<0 && p.ActorPaused){impact=i;frozen=seq.actor.time;}
            if(impact>=0 && resume<0 && !p.ActorPaused)resume=i;
            if(i==55)
            {
                Check(rightFlight && correctRight,"right fist launch error below 0.1mm even after moving hand");
                Check(noEarlyStop && !seq.actor.playing && p.ActorPaused,"playing in flight; paused on arrival frame "+impact);
            }
            if(i==71)
            {
                var b=marks.GetValue(fold) as GraphicsBuffer;
                if(b!=null)
                {
                    var data=new uint[b.count*4];b.GetData(data);
                    int active=0;for(int j=3;j<data.Length;j+=4)if(data[j]!=0)active++;
                    Check(active>0,"three exposure samples "+active);
                    int stride=data.Length/3;
                    for(int k=0;k<3;k++)
                    {
                        int alive=0;
                        for(int j=k*stride+3;j<(k+1)*stride;j+=4)if(data[j]!=0)alive++;
                        Check(alive>500,"pose "+k+" valid splats "+alive);
                    }
                }
            }
            if(i==93)Check(p.ActorPaused && seq.actor.time==frozen && (float)field.GetValue(fold)==1,"clock stationary through hold");
            if(i==146)
            {
                Check(leftFlight && correctLeft,"left fist launch error below 0.1mm even after moving hand");
                Check(noEarlyPlay && seq.actor.playing && !p.ActorPaused && seq.actor.time!=frozen,"frozen during return signal; resumed on arrival frame "+resume);
                Check((float)field.GetValue(fold)==0,"return wave clears");
            }
            if(i==174)Check(p.ActorPaused && (float)field.GetValue(fold)>0,"rapid pause retriggers");
            if(i==218)Check(!p.ActorPaused && (float)field.GetValue(fold)==0,"early reversal settles");
        }
        for(int j=0;j<9;j++){hand.fist=true;p.Step(no,hand,false,1f/30);}
        Check(fold.InFlight,"new gesture in flight before reset");
        p.Restart();
        Advance(30);
        Check(!fold.InFlight && !p.ActorPaused && !p.ActorLive,"reset cancels pending command");
    }
    finally
    {
        cam.fieldOfView=fov;Time.captureFramerate=fps;
        head.localRotation=prior;
        cam.targetTexture=previous;cam.cullingMask=mask;hud.enabled=true;
        rt.Release();Object.Destroy(rt);Object.Destroy(pic);
        p.Restart();p.scripted=false;
        File.WriteAllText(folder+"checks.txt",log.ToString());
    }
}
p.StartCoroutine(Take());return "recording";
