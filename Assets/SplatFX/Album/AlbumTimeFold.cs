using GaussianSplatting4D.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;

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
        const float StopSeconds=1.08f, ResumeSeconds=.49f;
        SplatFXMemoryCardSequence sequence;
        ComputeShader wave;
        Material dust, ripple;
        Camera viewer;
        static readonly Vector3 Chest=new Vector3(0,1.34f,-.27f);
        public bool InFlight {get; private set;}
        public Vector3 Origin {get; private set;}
        public Vector3 Destination => sequence.targetRenderer.transform.TransformPoint(Chest);
        bool releasing;
        int exposures;
        Vector3 drift;
        GlassPass glass;
        float flight,duration;
        static readonly int OriginID=Shader.PropertyToID("_Origin");
        static readonly int ChestID=Shader.PropertyToID("_Chest");
        static readonly int TravelID=Shader.PropertyToID("_Travel");
        GraphicsBuffer samples;
        int captureKernel, waveKernel;
        bool listening;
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
            {
                ripple=new Material(pulseShader){hideFlags=HideFlags.HideAndDontSave};
                glass=new GlassPass(ripple);
            }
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
            if(!releasing)
            {
                exposures=0;
                var side=Vector3.ProjectOnPlane(viewer.transform.right,Vector3.up).normalized;
                float sign=Vector3.Dot(origin-viewer.transform.position,side)<0 && !album.AlbumOpen?-1:1;
                drift=side*sign+Vector3.ProjectOnPlane(viewer.transform.forward,Vector3.up).normalized*.09f;
            }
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
            album.ToggleActorPause();
        }

        // Sample the already composited splats. Keep the real camera target,
        // including its MSAA, alpha and stereo layout, intact outside the lens.
        sealed class GlassPass : ScriptableRenderPass
        {
            readonly Material material;
            public GlassPass(Material mat)
            {
                material=mat;
                renderPassEvent=RenderPassEvent.AfterRenderingTransparents;
                requiresIntermediateTexture=true;
            }

            static readonly int Silhouettes=Shader.PropertyToID("_AlbumExposures");
            public Material ink;
            public int layers;
            sealed class Data { public Material mat; public TextureHandle copy; public int instances; }

            public override void RecordRenderGraph(RenderGraph graph,ContextContainer context)
            {
                var resources=context.Get<UniversalResourceData>();
                if(resources.isActiveTargetBackBuffer)return;
                var color=resources.activeColorTexture;
                var desc=graph.GetTextureDesc(color);
                desc.name="Time refraction source";
                desc.msaaSamples=MSAASamples.None;
                desc.bindTextureMS=false;
                desc.clearBuffer=false;
                desc.width=Mathf.Max(1,desc.width/2);
                desc.height=Mathf.Max(1,desc.height/2);
                var copy=graph.CreateTexture(desc);
                graph.AddBlitPass(color,copy,Vector2.one,Vector2.zero,passName:"Album glass copy");
                // RGB contains independent coverage, not final colour. Each
                // point deposits only into the channel of its captured pose.
                desc.name="Three exposures";
                desc.clearBuffer=true;
                desc.clearColor=Color.clear;
                desc.colorFormat=UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm;
                var mask=graph.CreateTexture(desc);
                using(var exposure=graph.AddRasterRenderPass<Data>("Pose coverage",out var poses))
                {
                    poses.mat=ink;
                    poses.instances=layers*Samples;
                    exposure.SetRenderAttachment(mask,0);
                    exposure.SetGlobalTextureAfterPass(mask,Silhouettes);
                    exposure.SetRenderFunc(static (Data d,RasterGraphContext ctx)=>{
                        if(d.instances>0)ctx.cmd.DrawProcedural(Matrix4x4.identity,d.mat,0,
                            MeshTopology.Triangles,6,d.instances);
                    });
                }
                using var pass=graph.AddRasterRenderPass<Data>("Album glass",out var data);
                data.mat=material;
                data.copy=copy;
                pass.UseTexture(copy);
                pass.UseTexture(mask);
                pass.SetRenderAttachment(color,0,AccessFlags.ReadWrite);
                pass.SetRenderFunc(static (Data d,RasterGraphContext ctx)=>
                    Blitter.BlitTexture(ctx.cmd,d.copy,new Vector4(1,1,0,0),d.mat,0));
            }
        }

        void OnEnable()=>RenderPipelineManager.beginCameraRendering+=BeforeCamera;
        void BeforeCamera(ScriptableRenderContext context,Camera cam)
        {
            if(cam!=viewer || !ripple || !album || !album.ActorLive)return;
            if(!InFlight && (phase<=0 || phase>=.9f))return;
            if(Vector3.Dot(viewer.transform.forward,Destination-viewer.transform.position)<.15f)return;
            glass.ink=dust;
            glass.layers=!InFlight && dust && phase>0?exposures:0;
            if(!cam.TryGetComponent<UniversalAdditionalCameraData>(out var data))return;
            ripple.SetVector(OriginID,Origin);
            ripple.SetVector(ChestID,Destination);
            ripple.SetVector(TravelID,new Vector4(flight,releasing?1:0,phase,InFlight?1:0));
            data.scriptableRenderer.EnqueuePass(glass);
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
            if(!dust || !viewer)return;
            bool pause=album.ActorPaused;
            bool recording=InFlight && !releasing;
            if(!pause && !recording && phase<=0){Listen(false);return;}
            if(samples==null)
            {
                samples=new GraphicsBuffer(GraphicsBuffer.Target.Structured,Samples*3,16);
                dust.SetBuffer(Marks,samples);
            }
            phase=Mathf.MoveTowards(phase,pause?1:0,
                Mathf.Min(Time.unscaledDeltaTime,.05f)/(pause?StopSeconds:ResumeSeconds));
            Listen(recording || (phase>0 && phase<.68f));
            if(phase<=0 || exposures==0)return;
            var t=sequence.targetRenderer.transform;
            dust.SetVector("_Drift",new Vector4(drift.x,drift.y,drift.z,pause?0:1));
            dust.SetFloat(Pulse,phase);
            dust.SetMatrix(ToWorld,t.localToWorldMatrix);
        }

        void AfterView(CommandBuffer cmd,Gaussian4DSplatRenderer renderer,
            GraphicsBuffer view,GraphicsBuffer displaced,int count)
        {
            if(!sequence || renderer!=sequence.targetRenderer || view==null || displaced==null)return;
            count=Mathf.Min(count,Mathf.Min(view.count,displaced.count));
            if(count<=0)return;
            cmd.SetComputeIntParam(wave,Count,count);
            // Take actual poses only during the incoming gesture. No extra
            // 4DGS renderers and no persistent per-frame history or readback.
            if(!releasing && exposures<3 && (flight>=exposures*.39f || album.ActorPaused))
            {
                cmd.SetComputeIntParam(wave,"_Offset",exposures*Samples);
                cmd.SetComputeBufferParam(wave,captureKernel,View,view);
                cmd.SetComputeBufferParam(wave,captureKernel,Positions,displaced);
                cmd.SetComputeBufferParam(wave,captureKernel,Marks,samples);
                cmd.DispatchCompute(wave,captureKernel,Samples/128,1,1);
                exposures++;
            }
            if(phase<=0 || phase>=.68f)return;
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
            exposures=0;
            releasing=false;
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering-=BeforeCamera;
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
