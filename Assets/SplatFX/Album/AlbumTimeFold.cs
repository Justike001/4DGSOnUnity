using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using Sample = SplatFX.DormHandInput.Sample;

namespace SplatFX
{
    public sealed partial class SpatialAlbum
    {
        [Header("Room timeline")]
        [Tooltip("How much scene time to travel per metre of fist movement.")]
        [Range(2,20)] public float secondsPerMetre=8;
        [Range(.01f,.055f)] public float gripDeadZone=.022f;
        public double SceneSeconds { get; private set; }
        public bool TimePaused { get; private set; }
        public bool HoldingTime => timeHand!=0;
        public double TimeOffset => SceneSeconds-grabSeconds;

        // Capture each clock at its own phase. Every track then receives the
        // same delta in seconds; a two-second loop never stretches to a movie.
        struct Track
        {
            public SplatTemporalActor actor;
            public float at;
            public bool playing;
        }
        readonly List<Track> tracks=new List<Track>();
        int timeHand;
        bool wasPaused, movedTime, usingController;
        double grabSeconds;
        float openAge, missingAge, handFilter, gripAge, cooldown;
        Vector3 gripOrigin, gripAxis;
        Quaternion railRotation;
        float railDistance, railX, railY, railOpacity, direction, holdAfter, freezeMix;
        Vector3 railAnchor;
        Surface rail;
        Material airborne, lightVeil;
        AudioSource timeCueSource, timeScrubSource;
        AudioClip timePauseClip, timeRewindClip, timeFastForwardClip, timeResumeClip;
        TextMeshPro counter;
        int previousStamp=int.MinValue;
        static readonly int Clock=Shader.PropertyToID("_Clock");
        static readonly int Pull=Shader.PropertyToID("_Pull");

        void BuildTimeline()
        {
            rail=MakeUnder(transform,"Time thread",Resources.Load<Shader>("DormTimeRibbon"),3940);
            rail.t.gameObject.SetActive(false);
            counter=new GameObject("Scene time").AddComponent<TextMeshPro>();
            counter.transform.SetParent(rail.t,false);
            counter.font=Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            counter.fontSize=1;
            counter.alignment=TextAlignmentOptions.Center;
            counter.textWrappingMode=TextWrappingModes.NoWrap;
            counter.rectTransform.sizeDelta=new Vector2(2,.18f);
            counter.richText=false;
            counter.fontMaterial.renderQueue=3950;
            counter.fontMaterial.SetFloat("_ZTestMode",8);
            airborne=new Material(Resources.Load<Shader>("DormTimeDust"));
            lightVeil=new Material(Resources.Load<Shader>("DormTimeLight"));
            grading=new TimeGrade(lightVeil);
            materials.Add(airborne);
            materials.Add(lightVeil);

            // Timeline interaction cues: pause, continuous rewind while scrubbing
            // backwards, and the rising cue when normal time flow resumes.
            var audioGo=new GameObject("Time audio");
            audioGo.transform.SetParent(transform,false);
            timePauseClip=Resources.Load<AudioClip>("TimePause");
            timeRewindClip=Resources.Load<AudioClip>("TimeRewind");
            timeFastForwardClip=Resources.Load<AudioClip>("TimeFastForward");
            timeResumeClip=Resources.Load<AudioClip>("TimeResume");
            timeCueSource=audioGo.AddComponent<AudioSource>();
            timeCueSource.playOnAwake=false;
            timeCueSource.loop=false;
            timeCueSource.spatialBlend=0f;
            timeCueSource.ignoreListenerPause=true;
            timeScrubSource=audioGo.AddComponent<AudioSource>();
            timeScrubSource.playOnAwake=false;
            timeScrubSource.loop=true;
            timeScrubSource.spatialBlend=0f;
            timeScrubSource.ignoreListenerPause=true;
            timeScrubSource.clip=timeRewindClip;
            timeScrubSource.volume=0f;
        }

        void PlayTimeCue(AudioClip clip,float volume=1f)
        {
            if(clip==null || timeCueSource==null)return;
            timeCueSource.PlayOneShot(clip,Mathf.Clamp01(volume));
        }

        void StopTimeScrub()
        {
            if(timeScrubSource==null)return;
            timeScrubSource.Stop();
            timeScrubSource.volume=0f;
            timeScrubSource.pitch=1f;
        }

        // mode: -1 = rewind, +1 = fast-forward, 0 = idle. Each direction has
        // its own clip and pitch range so the two scrubs are unmistakable.
        void UpdateTimeScrub(int mode,float strength,float dt)
        {
            if(timeScrubSource==null)return;
            if(mode!=0)
            {
                AudioClip clip=mode<0?timeRewindClip:timeFastForwardClip;
                if(clip==null){StopTimeScrub();return;}
                if(!timeScrubSource.isPlaying || timeScrubSource.clip!=clip)
                {
                    timeScrubSource.Stop();
                    timeScrubSource.clip=clip;
                    timeScrubSource.volume=0f;
                    timeScrubSource.pitch=mode<0?.86f:.92f;
                    timeScrubSource.Play();
                }
                float targetVolume=mode<0?Mathf.Lerp(.22f,.60f,strength):Mathf.Lerp(.24f,.68f,strength);
                float targetPitch=mode<0?Mathf.Lerp(.78f,1.12f,strength):Mathf.Lerp(.88f,1.28f,strength);
                timeScrubSource.volume=Mathf.MoveTowards(timeScrubSource.volume,targetVolume,dt*5f);
                timeScrubSource.pitch=Mathf.MoveTowards(timeScrubSource.pitch,targetPitch,dt*5f);
            }
            else if(timeScrubSource.isPlaying)
            {
                timeScrubSource.volume=Mathf.MoveTowards(timeScrubSource.volume,0f,dt*7f);
                if(timeScrubSource.volume<=.001f)StopTimeScrub();
            }
        }

        void ResetTimeline()
        {
            if(TimePaused)ResumeScene(false);
            StopTimeScrub();
            if(timeCueSource!=null)timeCueSource.Stop();
            timeHand=0;
            SceneSeconds=grabSeconds=0;
            previousStamp=int.MinValue;
            holdAfter=railOpacity=freezeMix=direction=cooldown=0;
            foreach(var c in cards){c.pendingSeek=false;c.seekCooldown=0;}
            rail?.t.gameObject.SetActive(false);
        }

        void PauseScene()
        {
            if(TimePaused)return;
            TimePaused=true;
            PlayTimeCue(timePauseClip,1f);
            tracks.Clear();
            foreach(var actor in FindObjectsByType<SplatTemporalActor>(FindObjectsSortMode.None))
            {
                if(!actor.isActiveAndEnabled || actor.gameObject.scene!=gameObject.scene)continue;
                if(actor==seq.actor && !ActorLive)continue;
                tracks.Add(new Track{actor=actor,at=actor.time,playing=actor.playing});
                actor.Pause();
            }
            actorPaused=ActorLive;
            foreach(var c in cards)
                if(c.player && c.player.isPlaying)c.player.Pause();
        }

        void ResumeScene(bool cue=true)
        {
            bool wasPaused=TimePaused;
            StopTimeScrub();
            foreach(var t in tracks)
                if(t.actor && t.playing && (t.actor!=seq.actor || ActorLive))t.actor.Play();
            tracks.Clear();
            TimePaused=false;
            actorPaused=false;
            holdAfter=0;
            if(cue && wasPaused)PlayTimeCue(timeResumeClip,1f);
        }

        void GrabTime(int side,Sample hand)
        {
            wasPaused=TimePaused;
            PauseScene();
            for(int i=0;i<tracks.Count;i++)
            {
                var track=tracks[i];
                if(track.actor)track.at=track.actor.time;
                tracks[i]=track;
            }
            timeHand=side;
            usingController=hand.controller;
            grabSeconds=SceneSeconds;
            movedTime=false;
            gripAge=openAge=missingAge=handFilter=direction=0;
            gripOrigin=hand.palm;
            Vector3 initialPalm=eye.parent.TransformPoint(gripOrigin);
            railRotation=Quaternion.LookRotation(eye.forward,Vector3.up);
            gripAxis=eye.parent.InverseTransformDirection(railRotation*Vector3.right).normalized;
            var local=Quaternion.Inverse(railRotation)*(initialPalm-eye.position);
            railDistance=Mathf.Clamp(local.z+.14f,.52f,.95f);
            railAnchor=eye.position+railRotation*Vector3.forward*railDistance;
            railX=Mathf.Clamp(local.x,-.34f*railDistance,.34f*railDistance);
            railY=Mathf.Clamp(local.y+.095f,-.38f*railDistance,-.09f*railDistance);
            foreach(var c in cards)if(c.player)c.timeAtGrip=c.pendingSeek?c.requestTime:Math.Max(0,c.player.time);
            ClearFocus();
            pageHand=0;
            leftPointer.Hide();
            rightPointer.Hide();
        }

        void ReleaseTime(bool lost)
        {
            timeHand=0;
            cooldown=.22f;
            direction=0;
            holdAfter=.55f;
            handFilter=movedTime?handFilter:0;
            if(wasPaused && !movedTime && !lost)ResumeScene();
        }

        // The player decodes asynchronously. Coalesce rapid hand changes and
        // always deliver the final sample, even after opening the hand.
        void PumpVideoSeek(Card c,float dt)
        {
            if(!c.player || !c.pendingSeek || !c.player.isPrepared || !c.player.canSetTime)return;
            c.seekCooldown-=dt;
            if(c.seekCooldown>0)return;
            c.pendingSeek=false;
            c.seekCooldown=.07f;
            c.player.time=c.requestTime;
        }

        void SetMoment(float seconds)
        {
            SceneSeconds=grabSeconds+seconds;
            foreach(var t in tracks)
            {
                if(!t.actor || !t.playing)continue;
                float sign=t.actor.reverse?-1:1;
                float phase=t.at+seconds*t.actor.NormalizedRate*t.actor.speed*sign;
                t.actor.SetTime(t.actor.loopMode==SplatTemporalActor.LoopMode.Loop?
                    Mathf.Repeat(phase,1):Mathf.Clamp01(phase));
            }
            foreach(var c in cards)
            {
                if(!c.player || !c.ready || c.paused)continue;
                double length=c.player.clip.length;
                if(c==cards[0] && previewSeconds>.05f)length=Math.Min(length,previewSeconds);
                if(length<=.05)continue;
                double pos=c.timeAtGrip+seconds;
                c.requestTime=Math.Min(length-.035,pos-Math.Floor(pos/length)*length);
                c.pendingSeek=true;
            }
        }

        void PullTime(Sample hand,float dt)
        {
            gripAge+=dt;
            if(!hand.valid || hand.controller!=usingController)
            {
                missingAge+=dt;
                if(missingAge>.16f)ReleaseTime(true);
                return;
            }
            missingAge=0;
            if(!hand.fist)
            {
                openAge+=dt;
                if(openAge>=.085f)ReleaseTime(false);
                return;
            }
            openAge=0;
            float dx=Vector3.Dot(hand.palm-gripOrigin,gripAxis);
            float prior=handFilter;
            if(Mathf.Abs(dx-handFilter)>.26f){ReleaseTime(true);return;}
            handFilter=Mathf.Lerp(handFilter,dx,1-Mathf.Exp(-32*dt));
            float vel=(handFilter-prior)/dt;
            direction=Mathf.Lerp(direction,Mathf.Clamp(vel*4,-1,1),1-Mathf.Exp(-19*dt));
            if(Mathf.Abs(handFilter)>gripDeadZone)movedTime=true;
            if(!movedTime)return;
            float seconds=Mathf.Sign(handFilter)*Mathf.Max(0,Mathf.Abs(handFilter)-gripDeadZone)*secondsPerMetre;
            // Ignore sub-frame tremor at rest, including after a long pull.
            if(Math.Abs(TimeOffset-seconds)>.011 || (seconds==0 && TimeOffset!=0))SetMoment(seconds);
        }

        bool StepTime(Sample l,Sample r,bool fist,bool fromLeft,float dt)
        {
            cooldown=Mathf.Max(0,cooldown-dt);
            holdAfter=Mathf.Max(0,holdAfter-dt);
            if(HoldingTime)PullTime(timeHand<0?l:r,dt);
            else if(fist && cooldown==0)GrabTime(fromLeft?-1:1,fromLeft?l:r);
            if(!TimePaused && (inside || ActorLive))SceneSeconds+=dt;
            for(int i=0;i<cards.Count;i++)PumpVideoSeek(cards[i],dt);
            int scrub=0;
            if(HoldingTime && movedTime)
            {
                if(direction<-.08f)scrub=-1;
                else if(direction>.08f)scrub=1;
            }
            UpdateTimeScrub(scrub,Mathf.Clamp01(Mathf.Abs(direction)),dt);
            freezeMix=Mathf.Lerp(freezeMix,TimePaused?1:0,1-Mathf.Exp(-8*dt));
            railOpacity=Mathf.MoveTowards(railOpacity,HoldingTime || holdAfter>0?1:0,dt*(HoldingTime?7:4));
            if(railOpacity>0)PlaceThread();
            else rail.t.gameObject.SetActive(false);
            return HoldingTime || cooldown>0;
        }

        void PlaceThread()
        {
            rail.t.gameObject.SetActive(true);
            float d=railDistance;
            float x=Mathf.Clamp(railX+handFilter,-.57f*d,.57f*d);
            var centre=railAnchor+railRotation*new Vector3(x,railY,0);
            rail.t.SetPositionAndRotation(centre,railRotation);
            rail.t.localScale=new Vector3(1.72f*d,.29f*d,1);
            float fade=Mathf.SmoothStep(0,1,railOpacity);
            rail.mat.SetVector(Clock,new Vector4((float)(SceneSeconds%60),direction,fade,HoldingTime?1:0));
            rail.mat.SetVector(Pull,new Vector4((float)TimeOffset,handFilter/d,gripAge,0));
            int stamp=(int)Math.Round(SceneSeconds*100);
            if(stamp!=previousStamp)
            {
                previousStamp=stamp;
                int n=Math.Abs(stamp);
                counter.text=$"{(stamp<0?"-":"")}{n/6000%100:00}:{n/100%60:00}.{n%100:00}";
            }
            counter.transform.localScale=new Vector3(.275f/1.72f,.275f/.29f,1);
            counter.transform.localPosition=new Vector3(0,.219f,-.001f);
            counter.color=new Color(.97f,.99f,1,fade);
        }

        void LateUpdate()
        {
            if(!cam || !airborne || !inside)return;
            Vector4 state=new Vector4((float)SceneSeconds,freezeMix,direction,railOpacity);
            var centre=safety.spawnPosition+forward*2.55f+Vector3.up*1.32f;
            var rp=new RenderParams(airborne)
            {
                worldBounds=new Bounds(centre,Vector3.one*11),camera=cam,
                receiveShadows=false,shadowCastingMode=ShadowCastingMode.Off
            };
            airborne.SetVector(Clock,state);
            airborne.SetMatrix("_Room",Matrix4x4.TRS(centre,orientation,Vector3.one));
            Graphics.RenderPrimitives(rp,MeshTopology.Triangles,6,1700);
            lightVeil.SetVector(Clock,state);
            lightVeil.SetVector(Pull,new Vector4(railX/Mathf.Max(.3f,railDistance),railY/Mathf.Max(.3f,railDistance),gripAge,0));
        }

        TimeGrade grading;
        void OnEnable()=>RenderPipelineManager.beginCameraRendering+=DrawTimeGrade;
        void DrawTimeGrade(ScriptableRenderContext _,Camera viewer)
        {
            if(cam!=viewer || !inside || grading==null || freezeMix<.004f)return;
            if(cam.TryGetComponent<UniversalAdditionalCameraData>(out var data))
                data.scriptableRenderer.EnqueuePass(grading);
        }

        // The colour pass changes only the virtual room. Camera poses, input
        // and the UI keep their own clock, including while rewinding.
        sealed class TimeGrade : ScriptableRenderPass
        {
            readonly Material grade;
            public TimeGrade(Material mat)
            {
                grade=mat;
                renderPassEvent=RenderPassEvent.AfterRenderingTransparents;
                requiresIntermediateTexture=true;
            }

            public override void RecordRenderGraph(RenderGraph graph,ContextContainer context)
            {
                var resources=context.Get<UniversalResourceData>();
                if(resources.isActiveTargetBackBuffer)return;
                var color=resources.activeColorTexture;
                var desc=graph.GetTextureDesc(color);
                desc.name="Room time";
                desc.msaaSamples=MSAASamples.None;
                desc.bindTextureMS=false;
                desc.clearBuffer=false;
                var target=graph.CreateTexture(desc);
                graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(color,target,grade,0),"Room time grade");
                // Overlay cameras consume the original stack attachment.
                // Swapping the handle alone loses the grade on that path.
                if(context.Get<UniversalCameraData>().resolveFinalTarget)
                    resources.cameraColor=target;
                else graph.AddBlitPass(target,color,Vector2.one,Vector2.zero,passName:"Room time to stack");
            }
        }
    }
}
