Shader "SplatFX/AlbumGlass"
{
 Properties
 {
  _MainTex ("Video",2D)="black" {}
  _GlassAlpha ("Frosted glass opacity",Range(0,1))=0.58
  _Frost ("Frost amount",Range(0,1))=1
 }
 SubShader
 {
  Tags { "Queue"="Transparent" "RenderType"="Transparent" }
  Pass
  {
   Cull Off ZTest LEqual ZWrite Off
   // Straight alpha colour, linear accumulated alpha (premultiplied result over a
   // transparent background) so the headset compositor blends the pane over passthrough.
   Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma target 3.5
   #pragma multi_compile_instancing
   #include "UnityCG.cginc"
   struct In { float4 vertex:POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID };
   struct V { float4 pos:SV_POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_OUTPUT_STEREO };
   sampler2D _MainTex;
   float4 _MainTex_TexelSize;
   float _Playback,_Gather,_Ready,_Expand,_GlassAlpha,_Frost;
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
   float n2(float2 p)
   {
       float2 i=floor(p),f=frac(p);
       f=f*f*(3-2*f);
       return lerp(lerp(hash(i),hash(i+float2(1,0)),f.x),
                   lerp(hash(i+float2(0,1)),hash(i+float2(1,1)),f.x),f.y);
   }
   // Soft, slightly mottled glass filter. The film is read through a frosted pane,
   // never as a sharp screen: wide taps first, then a smaller ring for body.
   float3 frostedFilm(float2 uv,float frost)
   {
       float2 t=_MainTex_TexelSize.xy*(2.8+1.6*frost);
       float2 d=float2(.86,.5);
       float3 c=tex2D(_MainTex,uv).rgb*.20;
       c+=tex2D(_MainTex,uv+float2(t.x,0)).rgb*.08;
       c+=tex2D(_MainTex,uv-float2(t.x,0)).rgb*.08;
       c+=tex2D(_MainTex,uv+float2(0,t.y)).rgb*.08;
       c+=tex2D(_MainTex,uv-float2(0,t.y)).rgb*.08;
       c+=tex2D(_MainTex,uv+t*d).rgb*.06;
       c+=tex2D(_MainTex,uv-t*d).rgb*.06;
       c+=tex2D(_MainTex,uv+float2(t.x,-t.y)*d).rgb*.06;
       c+=tex2D(_MainTex,uv-float2(t.x,-t.y)*d).rgb*.06;
       c+=tex2D(_MainTex,uv+t*2.1*float2(1,0)).rgb*.03;
       c+=tex2D(_MainTex,uv-t*2.1*float2(1,0)).rgb*.03;
       c+=tex2D(_MainTex,uv+t*2.1*float2(0,1)).rgb*.03;
       c+=tex2D(_MainTex,uv-t*2.1*float2(0,1)).rgb*.03;
       return c;
   }
   float4 frag(V i):SV_Target
   {
       // The quad is a floating pane. UV fills the pane; it is not a screen canvas.
       float2 uv=float2(1-i.uv.x,i.uv.y);
       float2 p=uv-.5;
       float door=box(p,float2(.5,.5),.045);
       float inside=mask(door);
       float3 aura=lerp(float3(.13,.57,.94),float3(.96,.53,.22),saturate(.5+p.y));
       float2 film=float2(lerp(.37,.63,uv.x),uv.y);
       // Frost: two scales of grain plus a tiny refractive wobble of the film.
       float frost=lerp(.35,.5+.5*n2(uv*float2(72,155)),_Frost)*.65
                  +lerp(.2,.5+.5*n2(uv*float2(156,330)+7.3),_Frost)*.35;
       float2 warp=(float2(n2(uv*float2(36,78)+1.7),n2(uv*float2(36,78)+9.2))-.5)*.0045*_Frost;
       float2 filmWarp=film+float2(warp.x*.26,warp.y);
       float3 video=frostedFilm(filmWarp,frost);
       float luma=dot(video,float3(.299,.587,.114));
       video=lerp(float3(luma,luma,luma),video,1.08);
       // Thicker rime toward the rim, clear in the middle, milky where the film is bright.
       float edge=smoothstep(-.18,.0,door);
       float3 glassTint=lerp(float3(.68,.84,.95),float3(.93,.97,1.0),saturate(uv.y+.06));
       float3 c=lerp(video*1.02,glassTint,.13+.36*edge+.10*frost);
       float sheen=exp(-pow((p.x*.52+p.y*.24+.11)*5.2,2.0));
       c+=glassTint*sheen*.20;
       c+=glassTint*max(0.,n2(uv*float2(190,380)+_Time.y*.02)-.72)*.32*_Frost;
       float body=saturate(.20+.34*_GlassAlpha+.20*edge+.12*frost+.16*saturate(luma)+.10*sheen);
       float a=inside*body*_Ready;
       // Luminous rim just outside the pane.
       float rim=mask(abs(door+.012)-.018);
       c=lerp(c,aura,rim*.85);
       a+=rim*.28*_Ready;
       // Bright frosted edge of the glass itself.
       float border=mask(abs(door+.0015)-.0035);
       c=lerp(c,float3(.92,.97,1.0),border*.60);
       a=max(a,border*.58*_Ready);
       // Quiet preview progress line along the bottom of the pane.
       float bar=(p.y+.452);
       float track=mask(abs(bar)-.0042)*mask(abs(p.x)-.355);
       float fill=mask(abs(bar)-.0042)*mask(abs(p.x)-.355)*step(p.x,(_Playback-.5)*.71);
       c=lerp(c,float3(.86,.93,1.0),fill*.78);
       a=max(a,track*.26*_Ready);
       a=max(a,fill*.55*_Ready);
       if(_Expand>0)
       {
           // Opening the album cuts a growing hole through the pane. The hole lets the
           // dormant room splats (and, before that, the film) show through; the rim lights up.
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
