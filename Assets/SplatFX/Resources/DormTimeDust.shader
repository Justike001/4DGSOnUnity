Shader "SplatFX/DormTimeDust"
{
    SubShader
    {
        Tags { "Queue"="Transparent-10" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZTest LEqual ZWrite Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float4 _Clock;
            float4x4 _Room;
            struct App { uint vertexID:SV_VertexID;uint instanceID:SV_InstanceID; };
            struct V {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float4 color:COLOR; UNITY_VERTEX_OUTPUT_STEREO};
            float3 rand3(uint id)
            {
                uint3 h=id*uint3(1597334677u,3812015801u,2798796415u);
                h=(h^(h>>16))*2246822519u;
                return float3(h^(h>>13))*(1./4294967296.);
            }
            V vert(App v)
            {
                V o=(V)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                    uint id=unity_InstanceID;
                #else
                    uint id=v.instanceID;
                #endif
                float3 a=rand3(id+1),b=rand3(id+9291);
                float t=_Clock.x;
                // Analytic trajectories retrace exactly, including through
                // negative time. No integration, spawning or random respawn.
                float u=frac(a.x+t*(.013+.029*b.x));
                float3 p=float3((a.y-.5)*3,(u-.5)*2.75,(a.z-.5)*5.1);
                float angle=t*(.36+b.y*.43)+b.z*6.2831853;
                p.x+=.156*sin(angle)+.092*cos(angle*.53);
                p.z+=.19*cos(.65*angle);
                p.y+=.05*sin(2*angle);
                float3 world=mul(_Room,float4(p,1)).xyz;
                float3 view=UnityWorldToViewPos(world);
                float z=-view.z;
                float sun=exp2(-1.22*(p.x-.27*p.z)*(p.x-.27*p.z));
                float value=smoothstep(.02,.18,u)*(1-smoothstep(.82,.98,u))*smoothstep(.32,.9,z);
                value*=sun*(.16+.84*b.x*b.x)*(.59+.4*sin(angle*2.5));
                uint k=v.vertexID;
                o.uv=float2(k==1||k==4||k==5,k==2||k==3||k==5)*2-1;
                float radius=.0017+.0051*b.z*b.z+.0012*saturate(z);
                view.xy+=radius*o.uv;
                o.pos=mul(UNITY_MATRIX_P,float4(view,1));
                o.color=float4(lerp(float3(1,.94,.82),float3(.76,.90,1),_Clock.y),value*(.65+.42*_Clock.y));
                return o;
            }
            half4 frag(V i):SV_Target
            {
                float d=dot(i.uv,i.uv);
                float alpha=i.color.a*saturate(1-d)*(.54+.46*exp2(-d*5));
                return half4(i.color.rgb*alpha,alpha);
            }
            ENDHLSL
        }
    }
}
