Shader "SplatFX/AlbumFistWave"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-7" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZWrite Off ZTest LEqual
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float3 _Origin, _Chest;
            float2 _Travel;
            struct InputData { uint vertexID:SV_VertexID; uint instanceID:SV_InstanceID; };
            struct V
            {
                float4 vertex:SV_POSITION;
                float3 band:TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            V vert(InputData input)
            {
                V o=(V)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                    uint id=unity_InstanceID;
                #else
                    uint id=input.instanceID;
                #endif
                // Three coaxial wavefronts. The leading edge always travels
                // from the captured palm to the chest in the gameplay clock.
                float lane=id/192u;
                uint k=input.vertexID;
                float next=(k==1 || k==4 || k==5)?1:0;
                float across=(k==2 || k==3 || k==5)?1:-1;
                float a=6.2831853*((id%192u)+next)/192.;
                float3 delta=_Chest-_Origin;
                float distanceToActor=max(length(delta),.0001);
                float3 axis=distanceToActor>.001?delta/distanceToActor:float3(0,0,1);
                float3 up=abs(axis.y)>.96?float3(1,0,0):float3(0,1,0);
                float3 u=normalize(cross(axis,up)),v=cross(u,axis);
                float3 spoke=cos(a)*u+sin(a)*v;
                float release=_Travel.y;
                float t=_Travel.x;
                float p=saturate(t-.105*lane*sin(3.141593*t));
                float travel=p*(.68+.32*p);
                float opening=saturate(sin(3.141593*p));
                float spread=lerp(.62+.72*p,1.32-.72*p,release);
                float radius=(.019+.186*opening*spread)*(1-.16*lane);
                float w=.011+.019*opening;
                float3 centre=lerp(_Origin,_Chest,travel);
                float3 world=centre+spoke*(radius+w*across)-axis*w*across*.65;
                float sweep=a+lerp(1.,-1.,release)*(p*2.2+.85*lane);
                float strength=.19+.81*pow(saturate(.5+.5*cos(2*sweep)),2);
                float highlight=pow(saturate(.5+.5*cos(sweep)),22);
                o.band=float3(across,strength*(1-.26*lane)*lerp(lane<.5?.74:0,1,smoothstep(0,.12,p)),highlight);
                o.vertex=UnityWorldToClipPos(world);
                return o;
            }

            half4 frag(V i):SV_Target
            {
                float x=i.band.x;
                float core=exp2(-115*x*x);
                float bevel=exp2(-175*(x+.28)*(x+.28));
                float glow=exp2(-5*x*x);
                float3 glass=lerp(float3(.52,.79,1),float3(.84,.93,1),_Travel.y);
                float alpha=saturate(i.band.y*(.93*core+.24*bevel+.18*glow));
                float3 light=glass*(1+.55*core+.82*i.band.z);
                return half4(light*alpha,alpha);
            }
            ENDHLSL
        }
    }
}
