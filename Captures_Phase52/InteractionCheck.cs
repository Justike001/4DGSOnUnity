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
System.Collections.IEnumerator TestAll()
{
    var log=new System.Text.StringBuilder();
    var none=default(DormHandInput.Sample);
    var hand=new DormHandInput.Sample{valid=true,palm=new Vector3(.1f,-.17f,.45f)};
    var look=head.localRotation;
    void Check(bool ok,string text)=>log.AppendLine((ok?"PASS ":"FAIL ")+text);
    void AimAt(Vector3 world,float side=1)
    {
        var forward=Vector3.ProjectOnPlane(head.forward,Vector3.up).normalized;
        var origin=head.position-Vector3.up*.22f-forward*.08f+Vector3.Cross(Vector3.up,forward)*(.14f*side);
        hand.palm=head.parent.InverseTransformPoint(origin+(world-origin).normalized*.51f);
    }
    void PinchAt(Vector3 world)
    {
        AimAt(world);
        hand.pinch=false;hand.fist=false;
        for(int i=0;i<16;i++)p.Step(none,hand,false,.015f);
        hand.pinch=true;
        p.Step(none,hand,false,.015f);
        hand.pinch=false;
        p.Step(none,hand,false,.015f);
    }
    void Look(Vector3? at,int n=1,bool pinch=false)
    {
        hand.pinch=pinch;
        Ray? ray=at.HasValue ? new Ray(head.position,at.Value-head.position) : (Ray?)null;
        for(int i=0;i<n;i++)p.Step(none,hand,false,.01f,ray);
    }
    void EyeTap(Vector3 at)
    {
        Look(at,32);
        Look(at,1,true);
        Look(at);
    }
    void Settle()
    {
        for(int i=0;i<60;i++)p.Step(none,none,false,.017f);
    }
    void Fist(bool close,int hold=24)
    {
        hand.pinch=false;
        if(close)
        {
            hand.fist=false;
            for(int i=0;i<14;i++)p.Step(none,hand,false,.015f);
            hand.fist=true;
            for(int i=0;i<hold;i++)p.Step(none,hand,false,.015f);
        }
        else
        {
            hand.fist=false;
            for(int i=0;i<24;i++)p.Step(none,hand,false,.015f);
        }
    }
    try
    {
        p.Restart();
        float start=Time.realtimeSinceStartup;
        bool nearEnd=false,loop=false;
        while(Time.realtimeSinceStartup-start<12 && !loop)
        {
            if(p.Player.time>6.7)nearEnd=true;
            if(nearEnd && p.Player.time>.4 && p.Player.time<1.7)loop=true;
            yield return null;
        }
        Check(loop,"dorm preview loops");
        p.scripted=true;
        Check(p.Count==8,"eight media");
        Check(!seq.targetRenderer.enabled && (cam.cullingMask&(1<<p.room.gameObject.layer))==0,"room and actor skipped while browsing");
        var gallery=p.Panel.parent;
        var bar=gallery.Find("Transport");
        Settle();
        Check(bar.gameObject.activeSelf && !p.FilmstripVisible,"playing video uses compact transport");
        var action=gallery.Find("Spatial action");
        var beam=gallery.Find("Right hand ray");
        var dot=gallery.Find("Right hand cursor");
        var hot=action.GetComponent<MeshRenderer>().sharedMaterial;
        AimAt(action.position);
        Look(p.Panel.position,32);
        Check(p.UsingEyeGaze && !beam.gameObject.activeSelf && !dot.gameObject.activeSelf,"gaze hides hand ray and cursor");
        Look(action.position,2);
        Look(action.position,1,true);
        Check(p.stage==SpatialAlbum.Stage.Watch,"sweeping pinch cannot activate new target");
        for(int j=0;j<90;j++)Look(action.position+right*(.025f*Mathf.Sin(j*.81f)));
        Check(hot.GetVector("_State").z>.95f && p.stage==SpatialAlbum.Stage.Watch,"jitter filtered, gaze alone never opens");
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot("Temp/P52focus.png");
        yield return null;
        Look(p.Panel.position,1,true);
        Check(p.stage==SpatialAlbum.Stage.Watch,"stale button highlight cannot commit after saccade");
        Look(action.position,28);
        Look(null,15);
        Look(null,1,true);
        Check(p.stage==SpatialAlbum.Stage.Watch && !beam.gameObject.activeSelf && p.UsingEyeGaze,"blink preserves mode and blocks pinch");
        Look(null,22);
        Check(!p.UsingEyeGaze && beam.gameObject.activeSelf && dot.gameObject.activeSelf,"persistent loss enables ray");
        Look(action.position,5);
        Look(null,5);
        Check(!p.UsingEyeGaze && beam.gameObject.activeSelf,"intermittent samples do not flap modes");
        Look(p.Panel.position,26);
        Check(p.UsingEyeGaze && !beam.gameObject.activeSelf,"stable recovery hides ray");
        Look(p.Panel.position,1,true);
        hand.palm.x-=.09f;
        Look(action.position,24,true);
        hand.palm.x+=.09f;
        Look(action.position,20,true);
        Check(p.Index==1 && p.stage==SpatialAlbum.Stage.Watch,"drag captured on media despite gaze moving to button and hand returning");
        Look(p.Panel.position,20);
        p.Select(0);Settle();Settle();
        hand.palm=new Vector3(.1f,.85f,.28f);
        EyeTap(bar.position-bar.right*.437f);
        Check(p.Paused && p.UsingEyeGaze,"low hand pinch operates gazed transport");
        EyeTap(bar.position-bar.right*.437f);
        Check(!p.Paused,"second gaze pinch resumes");
        Settle();
        PinchAt(bar.position-bar.right*.437f);
        Check(p.Paused,"pause with transport");
        PinchAt(bar.position-bar.right*.437f);
        Check(!p.Paused,"resume with transport");
        PinchAt(bar.position+bar.right*.100f);
        yield return new WaitForSecondsRealtime(.42f);
        Check(p.Player.time>3 && p.Player.time<4.95,"seek by pinch on timeline");
        PinchAt(bar.position-bar.right*.322f);Settle();
        Check(p.Index==1,"next via transport");
        Settle();
        PinchAt(bar.position-bar.right*.552f);Settle();Settle();
        Check(p.Index==0,"previous via transport");
        PinchAt(bar.position+bar.right*.544f);Settle();
        Check(p.FilmstripVisible && !bar.gameObject.activeSelf,"ellipsis reveals unframed filmstrip");
        PinchAt(gallery.Find("Overview").position);Settle();
        Check(p.Grid,"pinch opens grid");
        PinchAt(gallery.Find("sunset_road").position);Settle();
        Check(!p.Grid && p.Index==2,"grid selects sunset");
        PinchAt(gallery.Find("Preview 4dgs_test_qyh").position);Settle();
        Check(p.Index==1 && p.Player,"pinch on thumbnail selects portrait video");
        p.Select(0);Settle();p.Nudge(-1);Settle();
        Check(p.Index==7,"wrap left on filmstrip");
        p.Nudge(1);Settle();
        Check(p.Index==0,"wrap right on filmstrip");
        for(int i=0;i<8;i++){
            p.Select(i);Settle();yield return null;
            Check(p.Index==i && p.Ready && p.Panel.gameObject.activeInHierarchy,"ready item "+i);
        }
        var button=gallery.Find("Spatial action");
        for(int i=0;i<p.Count;i++){
            p.Select(i);Settle();
            Check(button.gameObject.activeInHierarchy,"button "+i);
            PinchAt(p.Panel.position);Settle();
            Check(p.stage==SpatialAlbum.Stage.Watch,"pane never opens "+i);
            if(i>=2){
                PinchAt(button.position);Settle();p.Open();
                Check(p.stage==SpatialAlbum.Stage.Watch,"photo mock only "+i);
            }
        }
        void Turn(){
            AimAt(p.Panel.position);
            hand.pinch=false;
            for(int j=0;j<16;j++)p.Step(none,hand,false,.015f);
            hand.pinch=true;
            p.Step(none,hand,false,.015f);
            hand.palm.x-=.09f;
            p.Step(none,hand,false,.015f);
            for(int j=0;j<40;j++)p.Step(none,hand,false,.015f);
            hand.pinch=false;
            hand.palm.x+=.09f;
            p.Step(none,hand,false,.015f);
            Settle();
        }
        p.Select(0);Settle();
        Turn();Check(p.Index==1,"left pinch drag then fast open return");
        Turn();Check(p.Index==2,"second left pinch drag");
        AimAt(p.Panel.position,-1);
        for(int j=0;j<18;j++)p.Step(hand,none,false,.015f);
        hand.pinch=true;
        p.Step(hand,none,false,.015f);
        hand.palm.x+=.09f;
        p.Step(hand,none,false,.015f);
        for(int j=0;j<44;j++)p.Step(hand,none,false,.015f);
        hand.palm.x-=.14f;
        p.Step(hand,none,false,.015f);
        Check(p.Index==1,"left hand right drag then held return turns only once");
        hand.pinch=false;Settle();
        p.Select(1);Settle();
        PinchAt(button.position);
        Check(p.Transforming && !p.InRoom,"portrait in passthrough");
        head.localRotation=look;
        float startActor=Time.realtimeSinceStartup;
        while(p.Transforming && Time.realtimeSinceStartup-startActor<10){p.Step(none,none,false,.02f);yield return null;}
        Settle();
        Check(p.ActorLive && !p.InRoom && p.stage==SpatialAlbum.Stage.Watch,"portrait without room");
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot("Temp/P52actor.png");
        yield return null;yield return null;
        p.Select(0);Settle();
        Check(!p.ActorLive && !seq.targetRenderer.enabled,"switching media dismisses passthrough actor");
        cc.Move(-fwd*.24f+right*.17f);
        yield return null;
        Settle();
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot("Temp/P52dorm.png");
        yield return null;
        var cursor=gallery.Find("Right hand cursor");
        AimAt(button.position);
        for(int i=0;i<24;i++)p.Step(none,hand,false,.015f);
        Check(cursor.gameObject.activeInHierarchy && Vector3.Distance(cursor.position,button.position)<.02f,"ray snapped to button with head facing forward");
        Check(button.localPosition.y+button.localScale.y*.5f < -p.Panel.localScale.y*.5f,"button outside media");
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot("Temp/P52ray.png");
        yield return null;yield return null;
        hand.palm.x-=.064f;
        hand.pinch=true;
        p.Step(none,hand,false,.015f);
        hand.pinch=false;
        Check(!cursor.gameObject.activeInHierarchy,"cursor hidden on activation");
        Settle();Settle();
        Check(p.stage==SpatialAlbum.Stage.Release && !p.ActorLive,"dorm button only");
        Check(Mathf.Abs(p.DistanceToDoor+.42f)<.015f && Mathf.Abs(Vector3.Dot(p.Panel.position-head.position,fwd)-.42f)<.015f,"door and threshold 42cm");
        cc.Move(right*1.16f);
        yield return null;
        for(int i=0;i<25;i++){cc.Move(fwd*.092f);p.Step(none,none,false,.02f);yield return null;}
        Check(p.stage==SpatialAlbum.Stage.Release && p.DistanceToDoor>0,"walk outside frame does not enter");
        head.localRotation=look;
        p.Restart();
        Check(p.stage==SpatialAlbum.Stage.Watch && p.Index==0 && p.DistanceToDoor<0,"reset");

        // ---- Inside the 3DGS dorm: summon the same album and release the 4DGS clip ----
        while(!p.Ready)yield return null;
        p.Select(0);Settle();
        AimAt(p.Panel.position);
        EyeTap(button.position);
        Check(p.stage==SpatialAlbum.Stage.Collect,"gaze button opens door while palm points at film");
        Settle();Settle();
        for(int i=0;i<9;i++){cc.Move(fwd*.052f);p.Step(none,none,false,.017f);yield return null;}
        Check(p.stage==SpatialAlbum.Stage.LookAround,"walking through portal enters the room");
        PinchAt(head.position+head.forward*2);
        Check(p.AlbumOpen,"instant pinch summon during look-around");
        p.CloseInRoom();
        p.Restart();
        while(!p.Ready)yield return null;
        Settle();PinchAt(button.position);Settle();Settle();
        for(int i=0;i<9;i++){cc.Move(fwd*.052f);p.Step(none,none,false,.017f);yield return null;}
        head.rotation=Quaternion.AngleAxis(40,Vector3.up)*head.rotation;
        for(int i=0;i<220 && p.stage==SpatialAlbum.Stage.LookAround;i++)p.Step(none,none,false,.017f);
        head.localRotation=Quaternion.identity;
        Settle();
        Check(p.stage==SpatialAlbum.Stage.Room,"looking around settles into the room");
        Check(!seq.card.gameObject.activeSelf && !p.memory.enabled,"old floating video card retired");
        Check(!p.memory.title.gameObject.activeSelf && !p.memory.hint.gameObject.activeSelf && !p.memory.cueGroup.gameObject.activeSelf,"old UI title, hint and summon logo removed");
        Check(seq.phase==SplatFXMemoryCardSequence.Phase.Idle && !seq.targetRenderer.enabled && !p.ActorLive,"actor stays hidden until released from the album");
        var galleryRoot=p.Panel.parent;
        PinchAt(head.position+head.forward*2f);Settle();
        Check(p.AlbumOpen && p.stage==SpatialAlbum.Stage.Browse,"pinch in empty air summons the album on the left");
        Check(seq.phase==SplatFXMemoryCardSequence.Phase.Idle && (cam.cullingMask&(1<<p.room.gameObject.layer))!=0,"room stays visible while album is open");
        head.localRotation=Quaternion.Euler(0,18,0);
        PinchAt(head.position+head.forward*2f);
        head.localRotation=Quaternion.identity;Settle();
        Check(!p.AlbumOpen && p.stage==SpatialAlbum.Stage.Room,"pinch in empty air again closes album");
        PinchAt(head.position+head.forward*2f);Settle();
        Check(p.AlbumOpen,"pinch in empty air reopens album");
        p.Select(0);Settle();
        PinchAt(p.Panel.position);Settle();
        Check(p.stage==SpatialAlbum.Stage.Browse && seq.phase==SplatFXMemoryCardSequence.Phase.Idle,"pinch on another item does not release");
        Turn();Check(p.Index==1,"room pinch drag and open return");
        p.Select(1);Settle();
        Check(p.Index==1 && p.TargetFocused,"portrait clip selected for release");
        EyeTap(p.Panel.position);
        Check(p.AlbumOpen,"portrait body is inert");
        AimAt(p.Panel.position);
        EyeTap(button.position);
        Check(p.stage==SpatialAlbum.Stage.Transforming && seq.particles.extractMode && seq.particles.characterColorMix>.99f && seq.particles.particleCount==44000,"button pulls particles from the video surface");
        Check(galleryRoot.gameObject.activeInHierarchy && p.Panel.gameObject.activeInHierarchy,"album UI stays intact in place during extraction");
        for(int i=0;i<180 && seq.particles.ActiveParticleCount==0;i++){p.Step(none,none,false,.016f);yield return null;}
        Check(seq.particles.ActiveParticleCount==44000 && seq.particles.extractMode && seq.particles.gatherRadius>.05f,"44000 particles gather in air from the portrait frame");
        float until=Time.realtimeSinceStartup;
        while(p.stage==SpatialAlbum.Stage.Transforming && Time.realtimeSinceStartup-until<10)
        {
            p.Step(none,none,false,.02f);
            yield return null;
        }
        Check(p.stage==SpatialAlbum.Stage.Browse && p.ActorLive && galleryRoot.gameObject.activeInHierarchy,"album stays open as the 4DGS actor materializes");
        Check(seq.lastSpawnOk && seq.lastSpawnCount==44000,"44000 particles converge from the intact video pane");
        Check(seq.actor.playing && seq.targetRenderer.enabled && seq.actor.opacityScale>.95f,"actor plays after reveal");
        Fist(true);
        Check(p.ActorPaused && !seq.actor.playing,"fist pauses 4DGS actor");
        Check(p.ActorPaused,"held fist toggles pause once");
        Fist(false);Fist(true);
        Check(!p.ActorPaused && seq.actor.playing,"fist resumes 4DGS actor");
        Fist(false);
        head.localRotation=Quaternion.Euler(0,18,0);
        PinchAt(head.position+head.forward*2f);
        head.localRotation=Quaternion.identity;Settle();
        Check(p.stage==SpatialAlbum.Stage.Revealed && p.ActorLive,"pinch in empty air returns to the live actor");
        Fist(true);
        Check(p.ActorPaused && !seq.actor.playing,"fist pauses the revealed actor with album closed");
        Fist(false);Fist(true);
        Check(!p.ActorPaused && seq.actor.playing,"fist resumes the revealed actor");
        Fist(false);
        PinchAt(head.position+head.forward*2f);Settle();
        Check(p.AlbumOpen && p.ActorLive,"pinch in empty air re-summons the album while actor lives");
        p.Select(1);Settle();
        EyeTap(p.Panel.position);
        Check(p.AlbumOpen,"portrait body is inert");
        AimAt(p.Panel.position);
        EyeTap(button.position);
        Check(p.stage==SpatialAlbum.Stage.Transforming && seq.particles.extractMode && seq.actor.opacityScale<.05f && galleryRoot.gameObject.activeInHierarchy,"button replays extraction and resets the live actor");
        until=Time.realtimeSinceStartup;
        while(p.stage==SpatialAlbum.Stage.Transforming && Time.realtimeSinceStartup-until<10)
        {
            p.Step(none,none,false,.02f);
            yield return null;
        }
        Check(p.stage==SpatialAlbum.Stage.Browse && p.ActorLive && seq.lastSpawnOk && seq.lastSpawnCount==44000,"replay reveals the actor again from the intact video pane");
        head.localRotation=look;
        p.Restart();
    }finally
    {
        head.localRotation=look;
        p.scripted=false;
        File.WriteAllText("Temp/P52.txt",log.ToString());
    }
}
p.StartCoroutine(TestAll());return "interaction check";
