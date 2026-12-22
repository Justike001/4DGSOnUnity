using GaussianSplatting4D.Runtime;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatFX
{
    public sealed partial class SpatialAlbum
    {
        AlbumTimeFold timeFold;
        void Awake()
        {
            timeFold=gameObject.AddComponent<AlbumTimeFold>();
            timeFold.album=this;
        }

        void SendTimeWave(DormHandInput.Sample hand)
        {
            if(!hand.valid || !ActorLive || timeFold.InFlight)return;
            // XR Hands and controllers report tracking-space poses. Sample
            // once at the accepted gesture, not at the next rendered frame.
            timeFold.Launch(eye.parent.TransformPoint(hand.palm));
        }
    }

    [DisallowMultipleComponent, DefaultExecutionOrder(120)]
    public sealed class AlbumTimeFold : MonoBehaviour
    {
        internal SpatialAlbum album;
        const int Samples=16384;
        const float StopSeconds=.88f, ResumeSeconds=.56f;
        SplatFXMemoryCardSequence sequence;
        ComputeShader wave;
        Material dust, ripple;
        Camera viewer;
        static readonly Vector3 Chest=new Vector3(0,1.34f,-.27f);
        public bool InFlight {get; private set;}
        public Vector3 Origin {get; private set;}
        public Vector3 Destination => sequence.targetRenderer.transform.TransformPoint(Chest);
        bool releasing,impact,wasPaused;
        float flight,duration;
        static readonly int OriginID=Shader.PropertyToID("_Origin");
        static readonly int ChestID=Shader.PropertyToID("_Chest");
        static readonly int TravelID=Shader.PropertyToID("_Travel");
        GraphicsBuffer samples;
        int captureKernel, waveKernel;
        bool waiting, listening;
        float phase;
        static readonly int Marks=Shader.PropertyToID("_TimeMarks");
        static readonly int Pulse=Shader.PropertyToID("_TimePulse");
        static readonly int ToWorld=Shader.PropertyToID("_TimeToWorld");
        static readonly int View=Shader.PropertyToID("_SplatViewData");
        static readonly int Positions=Shader.PropertyToID("_SplatPosDisplaced");
        static readonly int Count=Shader.PropertyToID("_FXSplatCount");

        void Start()
        {
            sequence=album.memory.GetComponent<SplatFXMemoryCardSequence>();
            viewer=album.memory.head.GetComponent<Camera>();
            var pulseShader=Resources.Load<Shader>("AlbumFistWave");
            if(pulseShader && pulseShader.isSupported)
                ripple=new Material(pulseShader){hideFlags=HideFlags.HideAndDontSave};
            wave=Resources.Load<ComputeShader>("AlbumTimeFold");
            var shader=Resources.Load<Shader>("AlbumTimeDust");
            if(!sequence || !wave || !shader || !shader.isSupported || !SystemInfo.supportsComputeShaders)
            {
                wave=null;
                return;
            }
            captureKernel=wave.FindKernel("Capture");
            waveKernel=wave.FindKernel("Ripple");
            dust=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
        }

        internal void Launch(Vector3 origin)
        {
            if(InFlight || !sequence || !sequence.targetRenderer)return;
            Origin=origin;
            releasing=album.ActorPaused;
            float distance=Vector3.Distance(Origin,Destination);
            duration=Mathf.Clamp(.16f+distance*.068f,.19f,.43f)*(releasing?.84f:1);
            flight=0;
            InFlight=true;
        }

        internal void Advance(float dt)
        {
            if(!InFlight)return;
            if(!album.ActorLive || !sequence.targetRenderer || album.ActorPaused!=releasing)
            {
                InFlight=false;
                return;
            }
            flight=Mathf.Min(1,flight+dt/duration);
            if(flight<1)return;
            InFlight=false;
            impact=true;
            album.ToggleActorPause();
        }

        void DrawWave()
        {
            if(!ripple || !viewer)return;
            Vector3 chest=Destination;
            ripple.SetVector(OriginID,Origin);
            ripple.SetVector(ChestID,chest);
            ripple.SetVector(TravelID,new Vector4(flight,releasing?1:0,0,0));
            var bounds=new Bounds(Origin,Vector3.one);
            bounds.Encapsulate(chest);
            bounds.Expand(.8f);
            var rp=new RenderParams(ripple)
            {
                camera=viewer,worldBounds=bounds,receiveShadows=false,
                shadowCastingMode=ShadowCastingMode.Off
            };
            Graphics.RenderPrimitives(rp,MeshTopology.Triangles,6,3*192);
        }

        void Listen(bool on)
        {
            if(listening==on)return;
            if(on)SplatFXHook.afterViewData4D+=AfterView;
            else SplatFXHook.afterViewData4D-=AfterView;
            listening=on;
        }

        void LateUpdate()
        {
            if(!album || !album.isActiveAndEnabled || !album.ActorLive || !sequence.targetRenderer)
            {
                Cancel();
                return;
            }
            if(InFlight || impact)DrawWave();
            impact=false;
            if(!dust || !viewer)return;
            bool pause=album.ActorPaused;
            bool capture=pause && !wasPaused;
            wasPaused=pause;
            if(!pause && phase<=0)return;
            if(capture)
            {
                samples??=new GraphicsBuffer(GraphicsBuffer.Target.Structured,Samples,16);
                dust.SetBuffer(Marks,samples);
                waiting=true;
            }
            phase=Mathf.MoveTowards(phase,pause?1:0,
                Mathf.Min(Time.unscaledDeltaTime,.05f)/(pause?StopSeconds:ResumeSeconds));
            // Once frozen, no further compute work. On resume the same
            // phase runs backwards, including when the gesture is repeated.
            Listen(phase>0 && (phase<1 || waiting));
            if(phase<=0){waiting=false;return;}
            if(waiting)return;
            var t=sequence.targetRenderer.transform;
            dust.SetFloat(Pulse,phase);
            dust.SetMatrix(ToWorld,t.localToWorldMatrix);
            var rp=new RenderParams(dust)
            {
                worldBounds=new Bounds(t.TransformPoint(new Vector3(0,1.2f,-.27f)),Vector3.one*4f),
                camera=viewer,
                receiveShadows=false,shadowCastingMode=ShadowCastingMode.Off
            };
            Graphics.RenderPrimitives(rp,MeshTopology.Triangles,6,Samples);
        }

        void AfterView(CommandBuffer cmd,Gaussian4DSplatRenderer renderer,
            GraphicsBuffer view,GraphicsBuffer displaced,int count)
        {
            if(!sequence || renderer!=sequence.targetRenderer || view==null || displaced==null)return;
            count=Mathf.Min(count,Mathf.Min(view.count,displaced.count));
            if(count<=0)return;
            cmd.SetComputeIntParam(wave,Count,count);
            if(waiting)
            {
                cmd.SetComputeBufferParam(wave,captureKernel,View,view);
                cmd.SetComputeBufferParam(wave,captureKernel,Positions,displaced);
                cmd.SetComputeBufferParam(wave,captureKernel,Marks,samples);
                cmd.DispatchCompute(wave,captureKernel,Samples/128,1,1);
                waiting=false;
            }
            cmd.SetComputeFloatParam(wave,Pulse,phase);
            cmd.SetComputeBufferParam(wave,waveKernel,View,view);
            cmd.SetComputeBufferParam(wave,waveKernel,Positions,displaced);
            cmd.DispatchCompute(wave,waveKernel,(count+127)/128,1,1);
        }

        internal void Cancel()
        {
            InFlight=false;
            Listen(false);
            phase=0;
            impact=wasPaused=waiting=false;
        }

        void OnDisable()
        {
            Cancel();
            samples?.Dispose();
            samples=null;
        }

        void OnDestroy()
        {
            if(dust)Destroy(dust);
            if(ripple)Destroy(ripple);
        }
    }
}
