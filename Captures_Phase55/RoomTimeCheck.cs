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
System.Collections.IEnumerator Take()
{
    const int w=1920,h=1080;
    var folder="Temp/TimelineFinal/";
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
        hud.enabled=true;
        cam.targetTexture=rt;
        float start=Time.realtimeSinceStartup;
        while(!p.Ready && Time.realtimeSinceStartup-start<10)yield return null;
        Advance(55);p.Open();Advance(104);
        for(int j=0;j<11;j++){cc.Move(rig.forward*.05f);Advance(1);yield return null;}
        Advance(370);
        void Hand(bool closed,int n=1,bool left=false){
            hand.fist=closed;
            for(int i=0;i<n;i++)p.Step(left?hand:no,left?no:hand,false,1f/30);
        }
        Hand(false,16);Hand(true,12);
        Check(p.HoldingTime && p.TimePaused && !p.ActorLive,"room freezes before an actor exists");
        for(int n=0;n<9;n++){Hand(true);yield return null;}
        yield return new WaitForEndOfFrame();
        Capture(300);
        var first=p.SceneSeconds;
        hand.palm.x-=.16f;Hand(true,15);
        Check(p.SceneSeconds<first-.9,"empty room rewinds");
        Hand(false,18);
        Check(p.TimePaused && !p.HoldingTime,"release holds");
        Hand(true,12);Hand(false,18);
        Check(!p.TimePaused,"empty room resumes");
        hand.palm.x+=.16f;
        p.SummonInRoom();Advance(55);p.Select(1);Advance(110);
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
        var anchor=head.parent.InverseTransformPoint(head.position+head.rotation*new Vector3(.11f,-.235f,.465f));
        var axis=head.parent.InverseTransformDirection(head.right);
        float startPose=0, stopped=0;
        double origin=0,held=0;
        bool synced=true;
        for(int i=0;i<254;i++)
        {
            float shift=-.19f*Mathf.SmoothStep(0,1,Mathf.InverseLerp(52,93,i))+
                .273f*Mathf.SmoothStep(0,1,Mathf.InverseLerp(105,151,i));
            hand.palm=anchor+axis*shift;
            bool closed=(i>=23 && i<165)||(i>=204 && i<217);
            if(i>=176 && i<=200)head.rotation=Quaternion.LookRotation(target-head.position)*Quaternion.Euler(0,-6f*Mathf.Sin((i-176)*Mathf.PI/24),0);
            Hand(closed);
            yield return new WaitForEndOfFrame();
            Capture(i);
            if(i==36){origin=p.SceneSeconds;startPose=seq.actor.time;Check(p.TimePaused && !seq.actor.playing,"fist stops immediately");}
            if(i==46)Check(origin==p.SceneSeconds && seq.actor.time==startPose,"holding steady locks pose");
            if(i>=53 && i<164)
            {
                float expected=Mathf.Repeat(startPose+(float)(p.SceneSeconds-origin)/seq.actor.ClipSeconds,1);
                synced&=Mathf.Abs(seq.actor.time-expected)<.002f;
            }
            if(i==100)Check(p.SceneSeconds<origin-1.2,"drag left rewinds past loop seam");
            if(i==158)Check(p.SceneSeconds>origin+.4,"drag right advances across starting point");
            if(i==176){held=p.SceneSeconds;stopped=seq.actor.time;}
            if(i==201)Check(held==p.SceneSeconds && stopped==seq.actor.time && !p.HoldingTime && p.TimePaused,"release at scrubbed pose");
            if(i==232)Check(seq.actor.playing && !p.TimePaused && p.SceneSeconds>held,"second grip and release resumes");
        }
        Check(synced,"actor follows room seconds through reverse and forward");
        p.SummonInRoom();Advance(100);p.Select(0);Advance(100);
        hand.palm=anchor;
        for(int i=0;i<26;i++){Hand(false,1,true);yield return null;}
        Hand(true,11,true);
        double before=p.Player.time;
        Check(p.HoldingTime && !p.Player.isPlaying,"other hand freezes visible album video");
        hand.palm+=axis*.124f;
        for(int i=0;i<30;i++){Hand(true,1,true);yield return null;}
        double expectedVideo=(before+p.TimeOffset)%p.previewSeconds;
        Check(Math.Abs(p.Player.time-expectedVideo)<.15,"video seeks by same delta "+p.Player.time+" expected "+expectedVideo);
        Advance(16);
        Check(p.TimePaused && !p.HoldingTime,"lost hand stays paused");
        Hand(false,14,true);
        double anchorSeconds=p.SceneSeconds;
        float anchorPose=seq.actor.time;
        Hand(true,13,true);hand.palm-=axis*.074f;Hand(true,14,true);Hand(false,14,true);
        float want=Mathf.Repeat(anchorPose+(float)(p.SceneSeconds-anchorSeconds)/seq.actor.ClipSeconds,1);
        Check(Mathf.Abs(want-seq.actor.time)<.002f && p.TimePaused,"second drag starts at last pose");
        Hand(true,12,true);Hand(false,16,true);
        for(int i=0;i<18;i++){Advance(1);yield return null;}
        Check(!p.TimePaused && seq.actor.playing && p.Player.isPlaying,"resume room and video");
        p.Restart();Check(!p.TimePaused && p.SceneSeconds==0 && !p.HoldingTime,"reset");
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
