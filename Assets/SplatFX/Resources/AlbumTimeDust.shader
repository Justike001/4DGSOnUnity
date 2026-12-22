Shader "SplatFX/AlbumTimeDust"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-8" "RenderType"="Transparent" }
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
            struct Mark { float3 local; uint rgb; };
            StructuredBuffer<Mark> _TimeMarks;
            float4x4 _TimeToWorld;
            float _TimePulse;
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
                if(m.rgb==0 && id>=572){o.vertex=float4(0,0,-2,1);return o;}
                float3 seed=hash3(id);
                float3 color=float3((m.rgb>>16)&255,(m.rgb>>8)&255,m.rgb&255)/255.;
                float3 pivot=float3(0,1.34,-.27);
                float3 q=m.local-pivot;
                float d=length(q*float3(1,.88,1))-.09*q.x;
                float front=1.48*(1-pow(saturate(1-_TimePulse),1.48))-.07;
                float age=saturate((front-d+.04)/(.34+.25*seed.x));
                float peel=1-pow(1-age,3);
                float glide=4*age*(1-age);
                // Small filaments follow the original pose, with the longest
                // paths winding away from the body's central axis.
                float3 radial=normalize(float3(q.x,q.y*.44,q.z)+.042*(seed-.5));
                float3 tangent=float3(-radial.y,radial.x,.35*(seed.z-.5));
                float reach=.055+.38*seed.y*seed.y;
                float3 local=m.local+peel*(radial*reach+tangent*(.025+.095*seed.z))
                    +glide*(.10*tangent+.075*radial);
                float3 dir=radial*.64+tangent;
                float opacity=smoothstep(0,.24,age)*(.63+.37*glide);
                float size=.005+.010*seed.z*seed.z;
                float trail=.041*glide*seed.y;
                // A few slivers trace two tilted, interrupted wavefronts.
                // Both disappear completely as the frame settles.
                if(id<572)
                {
                    // Two interrupted arcs, each formed from 256 short
                    // tangents. The inclined plane gives them stereo depth.
                    bool tick=id>=512;
                    float lane=(!tick && id>=256)?1:0;
                    float phase=1-(1-_TimePulse)*(1-_TimePulse);
                    float a=6.283185*(tick?(id-512)/60.:(id%256)/256.);
                    float sn,cs;sincos(a+.27*phase,sn,cs);
                    float radius=.075+(.92-.135*lane)*phase;
                    float3 u=float3(.94,-.24,.23);
                    float3 v=float3(.23,.91,-.34);
                    float3 outward=cs*u+sn*v;
                    local=pivot+radius*outward;
                    dir=-sn*u+cs*v;
                    float arc=saturate(.31+.69*cos(2*a-3.9*phase+lane*2.6));
                    float envelope=smoothstep(.015,.19,_TimePulse)*(1-smoothstep(.39,.91,_TimePulse));
                    opacity=arc*envelope;
                    size=.008-lane*.002;
                    trail=.018*radius;
                    if(tick)
                    {
                        float major=(id%5==2)?1:0;
                        dir=outward;
                        local+=outward*(.048+.012*major);
                        opacity=(.54+.46*arc)*envelope;
                        size=.007;
                        trail=.009+.022*major;
                    }
                }
                float3 world=mul(_TimeToWorld,float4(local,1)).xyz;
                float3 path=mul((float3x3)_TimeToWorld,dir);
                float3 view=normalize(_WorldSpaceCameraPos-world);
                float3 side=normalize(cross(view,path)+float3(1e-6,0,0));
                float3 along=cross(side,view);
                uint k=input.vertexID;
                o.uv=float2(k==1||k==4||k==5,k==2||k==3||k==5)*2-1;
                world+=side*o.uv.y*size+along*o.uv.x*(size+trail);
                o.vertex=UnityWorldToClipPos(world);
                float3 silver=float3(.74,.89,1);
                float3 tint=lerp(color*color,silver,id<572?1:.22+.45*seed.z);
                o.tint=float4(tint*(id<572?1.45:1.12),opacity*(id<572?1:.75+.25*seed.z));
                return o;
            }
            half4 frag(V i):SV_Target
            {
                float d=dot(i.uv,i.uv);
                float alpha=i.tint.a*saturate(1-d)*(.42+.58*exp2(-5*d));
                return half4(i.tint.rgb*alpha,alpha);
            }
            ENDHLSL
        }
    }
}
