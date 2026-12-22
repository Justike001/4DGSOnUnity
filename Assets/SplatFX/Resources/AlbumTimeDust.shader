Shader "SplatFX/AlbumTimeDust"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-8" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend One One
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct Mark { float3 local; uint rgb; };
            StructuredBuffer<Mark> _TimeMarks;
            float4x4 _TimeToWorld;
            float _TimePulse;
            float4 _Drift;
            struct Attributes { uint vertexID:SV_VertexID; uint instanceID:SV_InstanceID; };
            struct V
            {
                float4 vertex:SV_POSITION;
                float2 uv:TEXCOORD0;
                float4 tint:COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            float3 hash3(uint id)
            {
                uint3 h=id*uint3(1597334677u,3812015801u,2798796415u);
                h=(h^(h>>16))*2246822519u;
                return float3(h^(h>>13))*(1./4294967296.);
            }
            V vert(Attributes input)
            {
                V o=(V)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                    uint id=unity_InstanceID;
                #else
                    uint id=input.instanceID;
                #endif
                Mark m=_TimeMarks[id];
                if(m.rgb==0){o.vertex=float4(0,0,-2,1);return o;}
                float3 seed=hash3(id);
                uint slice=id/16384u;
                float layer=1-slice*(1./3.);
                float3 q=m.local-float3(0,1.34,-.27);
                float t=_TimePulse;
                float age=saturate((t-.045*layer)/.84);
                float lift=saturate((q.y+1.0)*.62);
                float peel=1-pow(saturate(1-age*1.85),3);
                float drift=layer*peel*(.93+.07*lift);
                float3 world=mul(_TimeToWorld,float4(m.local,1)).xyz;
                float3 away=normalize(_Drift.xyz);
                float3 viewer=normalize(_WorldSpaceCameraPos-_TimeToWorld._m03_m13_m23);
                float3 wind=away+viewer*.16;
                float fall=smoothstep(.42,.94,age+.08*(1-lift));
                world+=wind*(drift*1.29+fall*(.35*seed.x+.045*sin(q.y*18+seed.x)));
                world.y+=drift*(-.17*drift+.035)+fall*.13*(seed.z-.5);
                uint k=input.vertexID;
                o.uv=float2(k==1||k==4||k==5,k==2||k==3||k==5)*2-1;
                float2 size=float2(.029+.074*fall,.029);
                float3 pos=UnityWorldToViewPos(world);
                pos.xy+=size*o.uv;
                o.vertex=mul(UNITY_MATRIX_P,float4(pos.xyz,1));
                float3 rgb=float3((m.rgb>>16)&255,(m.rgb>>8)&255,m.rgb&255)/255.;
                float luma=dot(rgb,float3(.21,.72,.07));
                float alpha=smoothstep(-.91,-.42,q.y)*.22;
                o.tint=float4(float3(slice==0,slice==1,slice==2)*alpha,
                    alpha*.17*smoothstep(.37,.82,luma));
                return o;
            }
            half4 frag(V i):SV_Target
            {
                float d=dot(i.uv,i.uv);
                return i.tint*exp2(-5*d);
            }
            ENDHLSL
        }
    }
}
