using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Video;
using GaussianSplatting4D.Runtime;

namespace SplatFX
{
    // The existing rig, hands and interior remain in their original coordinate
    // system. Only the starting point is moved back into a temporary vestibule.
    [DefaultExecutionOrder(90)]
    public sealed class AlbumPortal : MonoBehaviour
    {
        public enum Phase { Album, Opening, Gate, Explore, Memory }
        public Phase phase { get; private set; }
        public VideoClip clip;
        public Shader glass;
        public DormMemory memory;
        public GaussianSplatRenderer room;
        public IthacaPlayerSafety safety;
        public GameObject roomCollision;
        [Range(1.4f,2.8f)] public float distance=1.92f;
        [Range(1f,1.6f)] public float width=1.22f;
        public float previewSeconds=7.2f;
        public bool requestPassthrough=true;
        [Header("PICO VST chroma key (PC streaming)")]
        [Tooltip("On PC/Editor clear the album stage to a solid key colour for PICO Connect VST chroma key.")]
        public bool chromaKeyBackground=true;
        public Color chromaKeyColor=new Color(1f,0f,1f,0f);
        [Header("Chroma hand passthrough (inside room)")]
        [Tooltip("Inside the 3DGS dorm, draw the tracked hands as a solid key-colour silhouette so PICO VST chroma key reveals the real hands only.")]
        public bool chromaHandsInRoom=true;
        [Tooltip("Millimetres shaved off the tracked hand silhouette so the keyed window stays inside the real hand, not the real room around it. ~2 mm covers the 3-4 px residual chroma bleed measured at ultra/HEVC 1296 per eye.")]
        [Range(0f,8f)] public float chromaHandInsetMillimetres=2f;
        public VideoPlayer Player {get;private set;}
        public Transform Panel {get;private set;}
        public bool Ready {get;private set;}
        public float Elapsed {get;private set;}
        public float PlaneDistance => Vector3.Dot(head.position-sill,forward);

        const float Height=2.27f;
        const float FloorY=-.0393f;
        const float Duration=1.58f;
        static readonly int Gate=Shader.PropertyToID("_DPGate");
        static readonly int WorldToGate=Shader.PropertyToID("_DPWorldToGate");
        readonly DormHandInput input=new DormHandInput();
        readonly DormHandInput.Motion left=new DormHandInput.Motion(),right=new DormHandInput.Motion();
        Camera cam;
        ChromaHandMask chromaHands;
        Transform head,pool;
        Material surface,lightPool;
        SplatFXMemoryCardSequence seq;
        GameObject landing;
        RenderTexture film;
        Vector3 sill,forward,previous,arrivalLook;
        Quaternion orientation;
        float level,fade,focus,travel;
        bool paused,ownsPassthrough,visibleRoom;
        int layerBit;
        Color originalBackground;

        Transform Quad(string label,Material mat)
        {
            var quad=GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name=label;
            quad.transform.SetParent(transform,false);
            var collider=quad.GetComponent<Collider>();
            collider.enabled=false;
            Destroy(collider);
            var renderer=quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial=mat;
            renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
            return quad.transform;
        }

        void Start()
        {
            head=memory.head;
            cam=head.GetComponent<Camera>();
            originalBackground=cam.backgroundColor;
            seq=memory.GetComponent<SplatFXMemoryCardSequence>();
            layerBit=1<<room.gameObject.layer;
            visibleRoom=(cam.cullingMask&layerBit)!=0;
            surface=new Material(glass);
            lightPool=new Material(glass);
            Panel=Quad("Album • glass",surface);
            pool=Quad("Threshold • light",lightPool);
            landing=new GameObject("Approach floor",typeof(BoxCollider));
            landing.transform.SetParent(transform,false);
            landing.layer=9;
            landing.GetComponent<BoxCollider>().size=new Vector3(40,.10f,40);

            film=new RenderTexture(1280,720,0,RenderTextureFormat.ARGB32)
                {name="Portal film",useMipMap=true,autoGenerateMips=true,filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp};
            film.Create();
            surface.mainTexture=film;
            Player=gameObject.AddComponent<VideoPlayer>();
            Player.playOnAwake=false;
            Player.clip=clip;
            Player.isLooping=true;
            Player.audioOutputMode=VideoAudioOutputMode.None;
            Player.renderMode=VideoRenderMode.RenderTexture;
            Player.targetTexture=film;
            Player.frameReady+=OnFrame;
            Player.errorReceived+=(_,msg)=>Debug.LogError("Portal film: "+msg);
            memory.title.gameObject.SetActive(false);
            memory.hint.gameObject.SetActive(false);
            memory.cueGroup.gameObject.SetActive(false);
            Restart();
            chromaHands=ChromaHandMask.Ensure(gameObject,chromaKeyColor,chromaHandInsetMillimetres);
            UpdateChromaHands();
        }

        void OnFrame(VideoPlayer source,long index)
        {
            Ready=true;
            source.sendFrameReadyEvents=false;
        }

        void ShowRoom(bool show)
        {
            if(show && visibleRoom)cam.cullingMask|=layerBit;
            else cam.cullingMask&=~layerBit;
        }

        public void Restart()
        {
            memory.enabled=false;
            seq.ResetToIdle();
            // Keep the actor's buffers warm but skip the hidden 4D sort and draw.
            if(seq.targetRenderer)seq.targetRenderer.suspended=true;
            seq.card.SetInteractable(false);
            seq.card.canvasGroup.alpha=0;
            phase=Phase.Album;
            chromaHands?.SetActive(false);
            Elapsed=fade=focus=travel=0;
            Ready=paused=false;
            orientation=Quaternion.Euler(0,safety.spawnYaw,0);
            forward=orientation*Vector3.forward;
            sill=safety.spawnPosition+forward*.94f;
            sill.y=FloorY;
            landing.transform.position=sill-Vector3.up*.05f;
            landing.SetActive(true);
            roomCollision.SetActive(false);
            var rig=safety.xrOrigin;
            var pos=sill-forward*distance+Vector3.up*.02f;
            rig.SetPositionAndRotation(pos,orientation);
            // Compensate for a non-zero room-scale headset offset on reset.
            rig.position+=Vector3.ProjectOnPlane(pos-head.position,Vector3.up);
            Physics.SyncTransforms();
            previous=head.position;
            level=Mathf.Clamp(head.position.y-.09f,1.06f,1.49f);
            pool.SetPositionAndRotation(sill+Vector3.up*.005f,orientation*Quaternion.Euler(90,0,0));
            pool.localScale=new Vector3(2.2f,2.4f,1);
            Panel.gameObject.SetActive(true);
            pool.gameObject.SetActive(true);
            ShowRoom(false);
            cam.backgroundColor=chromaKeyBackground && Application.platform!=RuntimePlatform.Android ? chromaKeyColor : Color.clear;
            // Use the shared bridge only when it is present. PC streaming
            // and the vendor compositor are configured separately.
            if(requestPassthrough && !ownsPassthrough && SpatialPassthrough.Available && !SpatialPassthrough.Active)
                ownsPassthrough=SpatialPassthrough.SetEnabled(true);
            Draw(0,0);
            Player.Stop();
            Player.sendFrameReadyEvents=true;
            Player.Play();
        }

        public void Open()
        {
            if(!Ready || phase!=Phase.Album)return;
            Player.Pause();
            Elapsed=0;
            phase=Phase.Opening;
        }

        void Update()
        {
            var kb=Keyboard.current;
            if(kb!=null && kb.homeKey.wasPressedThisFrame){Restart();return;}
            UpdateChromaHands();
            if(phase==Phase.Memory)return;
            float dt=Mathf.Min(.05f,Time.unscaledDeltaTime);
            Elapsed+=dt;
            bool key=kb!=null && (kb.spaceKey.wasPressedThisFrame||kb.enterKey.wasPressedThisFrame);
            if(phase==Phase.Explore)
            {
                travel=Mathf.Max(travel,Vector3.Angle(arrivalLook,head.forward));
                if((Elapsed>=3.2f && travel>32) || Elapsed>7 || key)
                {
                    if(seq.targetRenderer)seq.targetRenderer.suspended=false;
                    memory.enabled=true;
                    phase=Phase.Memory;
                }
                return;
            }

            if(phase==Phase.Album)
            {
                if(!Ready || Elapsed<.32f)level=Mathf.Clamp(head.position.y-.09f,1.06f,1.49f);
                if(!Ready)return;
                fade=Mathf.Min(1,fade+dt*1.15f);
                input.Poll(out var l,out var r);
                var direction=head.parent.InverseTransformDirection(head.forward);
                left.Step(l,direction,dt);right.Step(r,direction,dt);
                bool aim=Hit(new Ray(head.position,head.forward),out var point);
                focus=Mathf.MoveTowards(focus,aim?1:0,dt*4);
                bool pinch=aim && (left.pinchDown||right.pinchDown);
                var mouse=Mouse.current;
                bool click=mouse!=null && mouse.leftButton.wasPressedThisFrame &&
                    Hit(cam.ScreenPointToRay(mouse.position.ReadValue()),out point);
                if(key)Open();
                else if(pinch || click)
                {
                    if(point.y<-.44f && point.x<-.68f)
                    {
                        paused=!paused;
                        if(paused)Player.Pause();else Player.Play();
                    }
                    else Open();
                }
                // This variable-timestamp H.264 clip does not reliably seek to
                // frame zero on Windows. Retain the last RT while reopening.
                if(phase==Phase.Album && !paused && previewSeconds>0 &&
                   Player.isPlaying && Player.time>=previewSeconds)
                {
                    Player.Stop();
                    Player.Play();
                }
                Draw(0,0);
            }
            if(phase==Phase.Opening || phase==Phase.Gate)
            {
                float u=phase==Phase.Gate?1:Mathf.Clamp01(Elapsed/Duration);
                Draw(Mathf.SmoothStep(0,1,u/.76f),Mathf.SmoothStep(0,1,(u-.39f)/.61f));
                if(u>=1)phase=Phase.Gate;
                if(u>.42f)ShowRoom(true);
                // Crossing the infinite plane outside the frame is not entry.
                float a=Vector3.Dot(previous-sill,forward),b=PlaneDistance;
                if(a<0 && b>=0)
                {
                    var hit=Vector3.Lerp(previous,head.position,-a/(b-a));
                    if(Inside(hit)){Enter();return;}
                }
            }
            previous=head.position;
        }

        bool Inside(Vector3 p)
        {
            Vector3 local=Quaternion.Inverse(orientation)*(p-sill);
            return Mathf.Abs(local.x)<width*.5f-.025f && local.y>.05f && local.y<Height;
        }

        bool Hit(Ray ray,out Vector3 p)
        {
            p=default;
            var plane=new Plane(forward,Panel.position);
            if(!plane.Raycast(ray,out float d))return false;
            p=Quaternion.Inverse(orientation)*(ray.GetPoint(d)-Panel.position);
            return Mathf.Abs(p.x)<.891f && Mathf.Abs(p.y)<.563f;
        }

        void Draw(float grow,float open)
        {
            float a=Mathf.Lerp(.855f,width*.5f,grow);
            float b=Mathf.Lerp(.855f*9/16,Height*.5f,grow);
            float radius=Mathf.Lerp(.056f,.112f,grow);
            float y=Mathf.Lerp(level+.009f*Mathf.Sin(Time.time*1.45f),FloorY+b,grow);
            Panel.SetPositionAndRotation(sill+Vector3.up*(y-FloorY),orientation);
            Panel.localScale=new Vector3(2*a+.62f,2*b+.7f,1);
            var center=Panel.position+Vector3.up*.046f*(1-grow);
            Shader.SetGlobalMatrix(WorldToGate,Matrix4x4.TRS(center,orientation,Vector3.one).inverse);
            Shader.SetGlobalVector(Gate,new Vector4(a,b,radius,1+open));
            float length=previewSeconds>0?previewSeconds:(float)clip.length;
            float progress=Mathf.Clamp01((float)Player.time/Mathf.Max(.1f,length));
            var life=new Vector4(Mathf.SmoothStep(0,1,fade),open,progress,Time.time);
            surface.SetVector("_Pane",new Vector4(a,b,radius,grow));
            surface.SetVector("_Life",life);
            surface.SetVector("_RightAxis",Panel.right);
            surface.SetFloat("_Paused",paused?1:0);
            surface.SetVector("_Metrics",new Vector4(Panel.localScale.x,Panel.localScale.y,0,focus));
            lightPool.SetVector("_Metrics",new Vector4(2.2f,2.4f,1,0));
            lightPool.SetVector("_Life",life);
        }

        void Enter()
        {
            phase=Phase.Explore;
            Elapsed=0;
            arrivalLook=head.forward;
            Shader.SetGlobalVector(Gate,Vector4.zero);
            ShowRoom(true);
            Panel.gameObject.SetActive(false);
            pool.gameObject.SetActive(false);
            Player.Stop();
            landing.SetActive(false);
            roomCollision.SetActive(true);
            Physics.SyncTransforms();
            StopPassthrough();
            cam.backgroundColor=originalBackground;
            UpdateChromaHands();
        }

        void UpdateChromaHands()
        {
            if(chromaHands==null)
                chromaHands=ChromaHandMask.Ensure(gameObject,chromaKeyColor,chromaHandInsetMillimetres);
            chromaHands.Configure(chromaKeyColor,chromaHandInsetMillimetres);
            bool insideRoom=phase==Phase.Explore || phase==Phase.Memory;
            chromaHands.SetActive(chromaHandsInRoom && chromaKeyBackground && insideRoom &&
                                  Application.platform!=RuntimePlatform.Android);
        }

        void StopPassthrough()
        {
            if(ownsPassthrough)SpatialPassthrough.SetEnabled(false);
            ownsPassthrough=false;
        }

        void OnDestroy()
        {
            chromaHands?.SetActive(false);
            StopPassthrough();
            if(seq && seq.targetRenderer)seq.targetRenderer.suspended=false;
            Shader.SetGlobalVector(Gate,Vector4.zero);
            if(cam){ShowRoom(true);cam.backgroundColor=originalBackground;}
            if(roomCollision)roomCollision.SetActive(true);
            if(Player)Player.Stop();
            if(film){film.Release();Destroy(film);}
            if(surface)Destroy(surface);
            if(lightPool)Destroy(lightPool);
        }
    }
}
