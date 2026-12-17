using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Video;
using GaussianSplatting4D.Runtime;
using Sample = SplatFX.DormHandInput.Sample;

namespace SplatFX
{
    public sealed class SpatialAlbum : MonoBehaviour
    {
        public VideoClip movie;
        public Shader glass;
        public DormMemory memory;
        public GaussianSplatRenderer room;
        [Tooltip("Zero plays the entire video.")]
        public float previewSeconds = 7.2f;
        [Range(0,1)]
        [Tooltip("Frosted glass opacity of the floating album pane.")]
        public float glassOpacity = 0.58f;
        [Tooltip("Switch on PICO colour passthrough when running on device with the PICO OpenXR SDK.")]
        public bool passthrough = true;
        public enum Stage { Watch, Collect, Release, LookAround, Memory }
        public Stage stage;
        public VideoPlayer Player {get; private set;}
        public bool Ready {get; private set;}
        public Transform Panel => panel;
        public Vector3 Focus => hand;
        public float StageTime => elapsed;
        public bool scripted;
        SplatFXMemoryCardSequence seq;
        Transform eye,panel;
        Material mat, splatMat;
        RenderTexture rt;
        readonly DormHandInput input=new DormHandInput();
        readonly DormHandInput.Motion left=new DormHandInput.Motion(),right=new DormHandInput.Motion();
        float elapsed,opening,gather,travel;
        bool rewinding;
        Vector3 hand,initial,baseScale,anchorPos,anchorFwd;
        static readonly int clock=Shader.PropertyToID("_AlbumClock");
        static readonly int spanId=Shader.PropertyToID("_AlbumSpan");
        const float OpenSeconds=.85f;

        void Start()
        {
            eye=memory.head;
            seq=memory.GetComponent<SplatFXMemoryCardSequence>();
            var sheet=GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(sheet.GetComponent<Collider>());
            sheet.layer=0;
            sheet.name="Frosted album";
            panel=sheet.transform;
            panel.SetParent(transform,false);
            baseScale=new Vector3(.96f,2.08f,1f);
            panel.localScale=baseScale;
            mat=new Material(glass);
            mat.SetFloat("_GlassAlpha",Mathf.Clamp01(glassOpacity));
            sheet.GetComponent<MeshRenderer>().sharedMaterial=mat;
            rt=new RenderTexture(1280,720,0,RenderTextureFormat.ARGB32)
                {useMipMap=true,autoGenerateMips=true,filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp};
            rt.Create();
            mat.mainTexture=rt;
            Player=gameObject.AddComponent<VideoPlayer>();
            Player.playOnAwake=false;
            Player.clip=movie;
            Player.isLooping=true;
            Player.audioOutputMode=VideoAudioOutputMode.None;
            Player.renderMode=VideoRenderMode.RenderTexture;
            Player.targetTexture=rt;
            Player.sendFrameReadyEvents=true;
            Player.frameReady+=FirstFrame;
            Player.seekCompleted+=_=>rewinding=false;
            Player.errorReceived+=(_,msg)=>Debug.LogError("Album video: "+msg);
            // Keep the film and the VR presentation free of captions.
            memory.title.gameObject.SetActive(false);
            memory.hint.gameObject.SetActive(false);
            memory.cueGroup.gameObject.SetActive(false);
            if(passthrough && Application.platform==RuntimePlatform.Android)
                SpatialPassthrough.SetEnabled(true);
            Restart();
        }

        void FirstFrame(VideoPlayer source,long frame)
        {
            Ready=true;
            source.sendFrameReadyEvents=false;
        }

        public void Restart()
        {
            memory.enabled=false;
            seq.ResetToIdle();
            seq.card.SetInteractable(false);
            seq.card.canvasGroup.alpha=0;
            // The opening view is passthrough only: cull the 2M-splat dorm and keep the 4D
            // actor renderer off the GPU until the album is opened or its sequence runs.
            ShowRoom(false);
            if(seq.targetRenderer)seq.targetRenderer.enabled=false;
            stage=Stage.Watch;
            elapsed=opening=gather=travel=0;
            rewinding=Ready=false;
            panel.gameObject.SetActive(true);
            panel.localScale=baseScale;
            mat.SetFloat("_Ready",0);
            mat.SetFloat("_Gather",0);
            mat.SetFloat("_Expand",0);
            Shader.SetGlobalFloat(spanId,0);
            Place();
            Player.Stop();
            Player.sendFrameReadyEvents=true;
            Player.Play();
            BindFrame();
            // The room shader clips against this plane; publish it before the first frame so
            // the dorm never flashes in front of the album (a zero matrix gives a NaN normal).
            Shader.SetGlobalMatrix("_AlbumPlane",panel.localToWorldMatrix);
            Shader.SetGlobalVector(clock,new Vector4(1,0,-1,0));
        }

        // The splat material owns this sampler, so a global texture is replaced by its black default.
        void BindFrame()
        {
            Shader.SetGlobalTexture("_AlbumFrame",rt);
            if(!splatMat && room && room.m_ShaderSplats)
                foreach(var candidate in Resources.FindObjectsOfTypeAll<Material>())
                    if(candidate.shader==room.m_ShaderSplats){ splatMat=candidate; break; }
            if(splatMat)splatMat.SetTexture("_AlbumFrame",rt);
        }

        void Place()
        {
            // A door in the room, not a canvas stuck to the lens.
            var forward=Vector3.ProjectOnPlane(eye.forward,Vector3.up).normalized;
            if(forward.sqrMagnitude<.01f)forward=Vector3.forward;
            var p=eye.position+forward*2.15f;
            p.y=1.02f;
            panel.localScale=baseScale;
            panel.SetPositionAndRotation(p,Quaternion.LookRotation(forward,Vector3.up));
            anchorPos=p;
            anchorFwd=forward;
            initial=forward;
        }

        void Walk(float dt)
        {
            if(scripted || Object.FindAnyObjectByType<IthacaDesktopLocomotion>()!=null)return;
            var kb=Keyboard.current;
            if(kb==null || eye==null || eye.parent==null)return;
            float v=(kb.wKey.isPressed?1f:0f)-(kb.sKey.isPressed?1f:0f);
            float h=(kb.dKey.isPressed?1f:0f)-(kb.aKey.isPressed?1f:0f);
            if(v==0 && h==0)return;
            var fwd=Vector3.ProjectOnPlane(eye.forward,Vector3.up).normalized;
            var right=Vector3.ProjectOnPlane(eye.right,Vector3.up).normalized;
            var delta=(fwd*v+right*h);
            if(delta.sqrMagnitude>1f)delta.Normalize();
            delta*=1.7f*dt;
            var body=eye.parent;
            while(body.parent!=null && body.GetComponent<CharacterController>()==null)body=body.parent;
            var cc=body.GetComponent<CharacterController>();
            if(cc)cc.Move(delta);
            else body.position+=delta;
        }

        void Update()
        {
            if(scripted)return;
            var kb=Keyboard.current;
            if(kb!=null && kb.homeKey.wasPressedThisFrame){ Restart();return; }
            Walk(Time.unscaledDeltaTime);
            if(stage==Stage.Memory)return;
            input.Poll(out var l,out var r);
            bool key=kb!=null && (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame);
            bool mouse=Mouse.current!=null && Mouse.current.leftButton.wasPressedThisFrame;
            Step(l,r,key||mouse,Time.unscaledDeltaTime);
        }

        public void Step(Sample l,Sample r,bool press,float dt)
        {
            if(stage==Stage.Memory)return;
            var fwd=eye.parent.InverseTransformDirection(eye.forward);
            left.Step(l,fwd,dt);right.Step(r,fwd,dt);
            dt=Mathf.Clamp(dt,0,.05f);
            elapsed+=dt;
            if(stage==Stage.Watch)
            {
                seq.card.SetInteractable(false);
                seq.card.canvasGroup.alpha=0;
                if(!Ready)return;
                opening=Mathf.Min(1,opening+dt*2);
                mat.SetFloat("_Ready",opening);
                mat.SetFloat("_Expand",0);
                float length=previewSeconds>0?Mathf.Min(previewSeconds,(float)Player.length):(float)Player.length;
                if(length>.1f && Player.time>=length && !rewinding)
                {
                    rewinding=true;
                    Player.time=0;
                }
                mat.SetFloat("_Playback",Mathf.Clamp01((float)Player.time/Mathf.Max(.1f,length)));
                bool aimed=Vector3.Angle(eye.forward,panel.position-eye.position)<28;
                if(press || (aimed && (left.pinchDown || right.pinchDown)))
                {
                    Player.Pause();
                    stage=Stage.Collect;
                    elapsed=0;
                }
            }
            if(stage==Stage.Collect || stage==Stage.Release)
            {
                // The dorm is only revealed through the doorway once the pane is opened.
                ShowRoom(true);
                // The door stays where it is. Opening only cuts a hole you can walk through.
                if(stage==Stage.Collect)
                {
                    gather=Mathf.SmoothStep(0,1,elapsed/OpenSeconds);
                    if(gather>=1){ stage=Stage.Release; elapsed=0; }
                }
                else gather=1;
                hand=panel.position;
                mat.SetFloat("_Expand",gather);
                mat.SetFloat("_Ready",opening);
                Shader.SetGlobalMatrix("_AlbumPlane",panel.localToWorldMatrix);
                if(Vector3.Dot(eye.position-panel.position,panel.forward)>.12f)
                {
                    panel.gameObject.SetActive(false);
                    stage=Stage.LookAround;
                    initial=eye.forward;
                    elapsed=0;
                    Player.Stop();
                }
            }
            if(stage==Stage.LookAround)
            {
                travel=Mathf.Max(travel,Vector3.Angle(initial,eye.forward));
                if((elapsed>3.1f && travel>32f) || elapsed>7f || press)
                {
                    memory.enabled=true;
                    stage=Stage.Memory;
                    elapsed=0;
                }
            }
            bool portal=stage==Stage.Watch || stage==Stage.Collect || stage==Stage.Release;
            if(portal)BindFrame();
            Shader.SetGlobalMatrix("_AlbumPlane",panel.localToWorldMatrix);
            Shader.SetGlobalVector(clock,new Vector4(portal?1:0,stage==Stage.Watch?0:gather,0,Time.time));
        }

        void ShowRoom(bool show)
        {
            if(!room || !eye)return;
            var cam=eye.GetComponent<Camera>();
            if(!cam)cam=Camera.main;
            if(!cam)return;
            int bit=1<<room.gameObject.layer;
            if(show)cam.cullingMask|=bit;else cam.cullingMask&=~bit;
        }

        void OnDisable()=>Shader.SetGlobalVector(clock,Vector4.zero);
        void OnDestroy()
        {
            if(SpatialPassthrough.Active)SpatialPassthrough.SetEnabled(false);
            if(Player)Player.Stop();
            Shader.SetGlobalTexture("_AlbumFrame",null);
            if(rt){rt.Release();Destroy(rt);}
            if(mat)Destroy(mat);
        }
    }
}
