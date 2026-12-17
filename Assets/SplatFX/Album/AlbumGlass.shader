Shader "SplatFX/AlbumGlass"
{
 Properties { _MainTex ("Video",2D)="black" {} }
 SubShader
 {
  Tags { "Queue"="Transparent" "RenderType"="Transparent" }
  Pass
  {
   Cull Off ZTest LEqual ZWrite Off
   Blend SrcAlpha OneMinusSrcAlpha
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma target 3.5
   #pragma multi_compile_instancing
   #include "UnityCG.cginc"
   struct In { float4 vertex:POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID };
   struct V { float4 pos:SV_POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO };
   sampler2D _MainTex;
   float _Playback,_Gather,_Ready,_Expand;
   V vert(In i)
   {
       V o;
       UNITY_SETUP_INSTANCE_ID(i);
       UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
       o.pos=UnityObjectToClipPos(i.vertex);
       o.uv=i.uv;
       return o;
   }
   float box(float2 p,float2 b,float r)
   {
       float2 q=abs(p)-b+r;
       return length(max(q,0))+min(max(q.x,q.y),0)-r;
   }
   float mask(float d) {return 1-smoothstep(-.0014,.0014,d);}
   float hash(float2 p){float3 v=frac(p.xyx*float3(.1031,.103,.0973));v+=dot(v,v.yzx+33.33);return frac((v.x+v.y)*v.z);}
   float4 frag(V i):SV_Target
   {
       // The quad is a door standing in the room. UV fills that door; it is not a screen canvas.
       float2 uv=float2(1-i.uv.x,i.uv.y);
       float2 p=uv-.5;
       float door=box(p,float2(.5,.5),.045);
       float3 aura=lerp(float3(.13,.57,.94),float3(.96,.53,.22),saturate(.5+p.y));
       float2 film=float2(lerp(.37,.63,uv.x),uv.y);
       float3 video=tex2D(_MainTex,film).rgb;
       float rim=mask(abs(door+.012)-.018);
       float3 c=lerp(video,aura,rim*.85);
       float a=mask(door)*.96*_Ready;
       a+=rim*.35;
       if(_Expand>0)
       {
           float pinch=length(p*float2(1.05,.55));
           float open=_Expand*.62;
           a*=lerp(1,smoothstep(-.01,.06,pinch-open),smoothstep(0,.15,_Expand));
           c+=aura*exp(-pow(pinch-open,2)*70)*.7*_Expand;
       }
       return float4(c,saturate(a));
   }
   ENDCG
  }
 }
}
