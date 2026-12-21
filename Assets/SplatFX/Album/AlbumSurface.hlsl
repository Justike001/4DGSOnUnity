#include "UnityCG.cginc"
struct In { float4 vertex:POSITION; float2 uv:TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
struct V { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; float3 view:TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
sampler2D _MainTex;
CBUFFER_START(UnityPerMaterial)
float4 _Size,_State,_Crop,_Gate,_Film,_Release;
float4 _Iris,_Lens;
float _GlassAlpha;
CBUFFER_END
V vert(In i)
{
    V o;
    UNITY_SETUP_INSTANCE_ID(i);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.pos=UnityObjectToClipPos(i.vertex);
    o.uv=i.uv;
    o.view=mul((float3x3)unity_WorldToObject,_WorldSpaceCameraPos-mul(unity_ObjectToWorld,i.vertex).xyz);
    return o;
}
float sdBox(float2 p,float2 h,float r)
{
    float2 q=abs(p)-h+r;
    return length(max(q,0))+min(max(q.x,q.y),0)-r;
}
float aaWidth(float2 p){return max(.00048,.64*max(fwidth(p.x),fwidth(p.y)));}
float mask(float d,float px){return 1-smoothstep(-px,px,d);}
float3 blurFilm(float2 uv,float2 view)
{
    float2 at=clamp(uv*.86+.07+view*.023,.025,.975);
    float3 c=tex2Dlod(_MainTex,float4(at,0,6.3)).rgb;
    return lerp(c,dot(c,float3(.21,.72,.07)).xxx,.63);
}
