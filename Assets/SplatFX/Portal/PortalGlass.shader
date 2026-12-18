Shader "SplatFX/Portal/Glass"
{
 Properties {
    _MainTex("Film",2D)="black"{}
    _Pane("Half-size and roundness",Vector)=(.855,.481,.056,0)
    _Metrics("Quad and focus",Vector)=(2.33,1.66,0,0)
    _Life("Opacity and playback",Vector)=(1,0,0,0)
    _RightAxis("Reflection axis",Vector)=(1,0,0,0)
    _Paused("Paused",Float)=0
 }
 SubShader
 {
  Tags {"Queue"="Transparent+24" "RenderType"="Transparent" "IgnoreProjector"="True"}
  Pass
  {
   ZWrite Off Cull Off ZTest LEqual
   Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma target 3.5
   #pragma multi_compile_instancing
   #include "UnityCG.cginc"
   struct In {float4 p:POSITION;float2 uv:TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct V {float4 pos:SV_POSITION; float2 uv:TEXCOORD0;float3 view:TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO};
   V vert(In i)
   {
       V o;
       UNITY_SETUP_INSTANCE_ID(i);
       UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
       o.pos=UnityObjectToClipPos(i.p);
       o.uv=i.uv;
       o.view=_WorldSpaceCameraPos-mul(unity_ObjectToWorld,i.p).xyz;
       return o;
   }
   sampler2D _MainTex;
   CBUFFER_START(UnityPerMaterial)
   float4 _Pane;    // opening half-size, radius, expansion
   float4 _Life;    // opacity, aperture, playback, seconds
   float4 _Metrics; // quad size xy, floor flag, focus
   float4 _RightAxis;
   float _Paused;
   CBUFFER_END
   float sd(float2 p,float2 h,float r)
   {
       float2 q=abs(p)-h+r;
       return length(max(q,0))+min(max(q.x,q.y),0)-r;
   }
   float aa(float d,float px){return 1-smoothstep(-px,px,d);}
   float hash(float2 p)
   {
       float3 v=frac(p.xyx*float3(.1031,.103,.0973));
       v+=dot(v,v.yzx+33.33);
       return frac((v.x+v.y)*v.z);
   }
   float4 frag(V i):SV_Target
   {
       UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
       float2 p=(i.uv-.5)*_Metrics.xy;
       float t=_Life.w, morph=_Pane.w, opening=_Life.y;
       float3 ice=float3(.34,.79,1), amber=float3(1,.70,.39);
       if(_Metrics.z>.5)
       {
           // Light falling on the floor, local to the sill.
           float2 q=abs(p);
           float a=exp(-q.y*3.1)*exp(-pow(q.x/.69,4))*.27;
           a+=.48*exp(-q.y*33)*smoothstep(.67,.54,q.x);
           a+=.29*exp(-abs(q.x-.59)*37-q.y*5);
           return float4(lerp(ice,amber,.46+.42*p.x),a*_Life.x*opening*smoothstep(1.18,.76,q.y));
       }
       float px=max(.00065,.64*max(fwidth(p.x),fwidth(p.y)));
       float2 halfSize=_Pane.xy;
       float2 filmPt=p-float2(0,.046*(1-morph));
       float inner=sd(filmPt,halfSize,_Pane.z);
       float2 bevel=lerp(float2(.033,.079),float2(.035,.035),morph);
       float outer=sd(p,halfSize+bevel,_Pane.z+.030);
       float2 uv=filmPt/(2*halfSize)+.5;
       // Fit the 16:9 film to a progressively narrower glass pane, without stretching it.
       uv.x=.5+(uv.x-.5)*min(1,halfSize.x/(halfSize.y*1.7777778));
       float view=dot(normalize(i.view),_RightAxis.xyz);
       float hi=pow(.5+.5*sin(4*p.x+2.5*p.y+view*3+t*.62),6);
       float3 tint=lerp(ice,amber,smoothstep(-.82,.93,p.x+.74*p.y));
       float3 frost=tex2Dlod(_MainTex,float4(saturate(uv*.87+.066),0,6.5)).rgb;
       float luminance=dot(frost,float3(.25,.62,.13));
       float3 glass=lerp(frost,luminance.xxx,.35)*.48+float3(.048,.077,.118);
       glass+=tint*(.07+.13*hi)+.027*(hash(floor(p*1230))-.5);
       glass=lerp(glass,.12+.30*tint,morph);
       // Opposing bevels give the glass edge thickness. Reflection shifts with eye position.
       float rim=aa(abs(outer+.002)-.00125,px);
       float lip=aa(abs(inner-.002)-.0013,px);
       float3 c=glass+rim*(.41+.64*hi)+lip*(.18+.75*hi);
       c+=tint*exp(-abs(outer)*128)*(.18+.33*hi);
       float alpha=aa(outer,px)*(.87-.19*morph);
       float2 field=p*float2(16,15)-float2(.17*sin(t+p.y*3),t*.46);
       float seed=hash(floor(field));
       float2 offset=abs(frac(field)-.5-.76*(float2(hash(floor(field)+6),hash(floor(field)+12))-.5));
       float dust=exp(-length(offset)*18)*step(.80,seed)*(.53+.47*cos(t*2+seed*42));
       float fall=1-smoothstep(.04,.267,outer);
       if(outer>0)
       {
           float halo=exp(-outer*19)*(.08+.10*hi+.14*opening+.03*_Metrics.w);
           c=tint*(.66+.3*hi)+dust;
           alpha=fall*(halo+.82*dust)+.45*rim;
       }
       float filmMask=aa(inner,px);
       if(filmMask>0)
       {
           float3 rgb=tex2D(_MainTex,clamp(uv,.001,.999)).rgb;
           // The photograph splits at the centre. Two fine caustics slide into the jambs.
           float x=abs(filmPt.x)/halfSize.x;
           float gap=x-opening*1.035;
           float glint=exp(-abs(gap)*48)*sin(opening*3.141593);
           float coverage=smoothstep(-.009,.009,gap+.013*(1-opening));
           rgb+=glint*tint*1.8;
           c=lerp(c,rgb,filmMask);
           alpha=lerp(alpha,coverage,filmMask);
       }
       if(morph<.78)
       {
           // Minimal film transport etched into the wide lower rail.
           float2 v=p+float2(0,.496);
           float track=aa(sd(v,float2(.704,.0025),.002),px);
           float cursor=(_Life.z-.5)*1.408;
           float ink=track*lerp(.34,1,step(v.x,cursor));
           ink=max(ink,aa(length(v-float2(cursor,0))-.009,px));
           float2 k=v+float2(.787,0);
           float pauseIcon=sd(float2(abs(k.x)-.009,k.y),float2(.0045,.017),.002);
           float playIcon=max(-k.x-.012,abs(k.y)+.59*k.x-.011);
           ink=max(ink,aa(lerp(pauseIcon,playIcon,_Paused),px));
           float2 g=v-float2(.787,0);
           ink=max(ink,aa(abs(sd(g,float2(.017,.022),.004))-.002,px));
           ink=max(ink,aa(abs(g.x+.005)-.002,px)*aa(abs(g.y)-.021,px));
           ink*=1-smoothstep(0,.24,morph);
           c=lerp(c,1,ink); alpha=max(alpha,ink);
       }
       return float4(c,saturate(alpha)*_Life.x);
   }
   ENDCG
  }
 }
}
