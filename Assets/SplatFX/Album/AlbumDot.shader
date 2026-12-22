// The existing AlbumDot asset now draws the glass ornaments and the sill.
Shader "SplatFX/AlbumDot"
{
 Properties {
    _MainTex("Film",2D)="black"{}
    _Size("Quad XY, half extent ZW",Vector)=(1,1,.5,.5)
    _State("Opacity, kind, focus, overview",Vector)=(1,0,0,0)
    _Film("Progress, paused, highlight, active zone",Vector)=(0,0,0,-1)
    _Release("Dissolve sweep",Vector)=(0,0,0,0)
    _GlassAlpha("Glass",Float)=.58
 }
 SubShader
 {
  Tags {"Queue"="Transparent+25" "RenderType"="Transparent"}
  Pass
  {
   Cull Off ZTest LEqual ZWrite Off
   Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma target 3.5
   #pragma multi_compile_instancing
   #include "AlbumSurface.hlsl"
   float4 frag(V i):SV_Target
   {
       UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
       float2 p=(i.uv-.5)*_Size.xy;
       float2 h=_Size.zw;
       float px=aaWidth(p);
       float kind=_State.y,hover=_State.z;
       if(kind>9.5)
       {
           float2 at=i.uv-.5;
           float dist=length(at);
           float w=aaWidth(at);
           float ring=mask(abs(dist-.31)-.052,w);
           float core=mask(dist-.145,w);
           float ink=max(core,ring*hover);
           return float4(lerp(.014,1.,ink).xxx,_State.x*mask(dist-.41,w)*(.46+.54*ink));
       }
       if(kind>8.5)
       {
           float beamMask=1-smoothstep(.04,.5,abs(i.uv.x-.5));
           float fade=smoothstep(.02,.26,i.uv.y)*(1-smoothstep(.93,1.,i.uv.y));
           return float4(.89,.95,1.,_State.x*beamMask*fade*(.24+.58*i.uv.y));
       }
       if(kind>7.5)
       {
           // Frosted disc, with a larger invisible hit area. Isometric cube
           // drawn in UV space keeps its stroke independent of album scale.
           float2 q=(i.uv-.5)*(1.32-.14*hover+.10*_Film.y);
           float aa=px/_Size.x;
           float d=length(q)-.37;
           float3 tint=blurFilm(float2(.88,.12)+q*.09,normalize(i.view).xy);
           float3 glass=tint*.21+float3(.019,.024,.033)+.033*saturate(.5+q.y);
           glass+=exp(-abs(d)*64)*(.13+.27*saturate(q.y+.5));
           float2 a=abs(q);
           float bevel=.866025*a.y+.5*a.x;
           float shell=max(a.x,bevel)-.161;
           float seam=min(abs(.866025*q.y-.5*a.x),length(float2(q.x,max(0,q.y))));
           float ink=mask(min(abs(shell),max(seam,shell))-.014,aa);
           float ring=mask(abs(d+.032)-.009,aa)*_Film.y;
           float active=saturate(hover+.6*_Film.y);
           glass=lerp(glass,float3(.89,.94,1),active);
           float3 glyph=lerp(.83+.17*_Film.x,.025,active);
           return float4(lerp(glass,glyph,max(ink,ring)),mask(d,aa)*_State.x*max(.79+.18*active,ink));
       }
       if(kind>5.5)
       {
           // Room ornaments: the summon dock and its pause companion. Both share
           // the album's brushed glass, with a compact engraved glyph.
           float2 hh=float2(.050+.0012*hover,.017+.0008*hover);
           float d=sdBox(p,hh,hh.y);
           float2 view2=normalize(i.view).xy;
           float3 col=float3(.034,.041,.055)+float3(.11,.15,.21)*(.28+.46*saturate(.5+p.y/hh.y*.8+.16*view2.x));
           col+=float3(.64,.75,.94)*(.045+.15*hover)*smoothstep(-.9,.9,p.y/hh.y);
           float rim=exp(-abs(d)*150.);
           col+=float3(.70,.82,1.)*rim*(.20+.32*hover);
           float alpha=mask(d,px)*(.72+.18*_GlassAlpha+.10*hover);
           float ink=0;
           if(kind>6.5)
           {
               // Pause bars.
               float2 bp=p;
               float bar=sdBox(float2(abs(bp.x)-.0085,bp.y),float2(.0036,.014),.0032);
               ink=mask(bar,px);
           }
           else
           {
               // Photographs: two stacked cards, only the front carries a dot.
               float2 o=p-float2(.002,-.001);
               float2 back=o-float2(-.0085,.0033);
               float2 front=o-float2(.0048,-.0026);
               float backBox=sdBox(back,float2(.0115,.013),.0034);
               float frontBox=sdBox(front,float2(.0115,.013),.0034);
               float stroke=.00145;
               float backInk=mask(abs(backBox)-stroke,px)*step(.0015,frontBox);
               float frontInk=mask(abs(frontBox)-stroke,px);
               float sun=mask(length(front-float2(-.0036,.0040))-.0027,px);
               float ground=mask(front.y+.0040+.22*(front.x+.003),px)*mask(abs(front.x+.003)-.0072,px*.6);
               ink=max(backInk*.72,max(frontInk,max(sun*.85,ground*.55)));
           }
           col=lerp(col,float3(.94,.97,1.),ink*(.86+.12*hover));
           return float4(col,alpha*_State.x);
       }
       if(kind>4.5)
       {
           float depth=i.uv.y;
           float v=dot(normalize(i.view),float3(.55,.62,-.43));
           float streak=pow(.5+.5*cos(12.566*i.uv.x+v*3-_Time.y*.8),8);
           float rim=exp(-min(depth,1-depth)*36);
           float3 wall=lerp(float3(.025,.034,.056),float3(.46,.56,.71),streak*.52+.49*rim);
           return float4(wall,_State.x*(.67+.25*rim));
       }
       if(kind>3.5)
       {
           float2 q=abs(p);
           float glow=exp(-q.y*4.5)*exp(-pow(q.x/.68,6))*.19;
           glow+=exp(-q.y*75)*(1-smoothstep(.60,.66,q.x))*.43;
           glow+=exp(-abs(q.x-.628)*50-q.y*4.7)*.26;
           return float4(.69,.79,.94,glow*_State.x*(1-smoothstep(.6,.98,q.y)));
       }
       if(kind>.5 && kind<1.5)
       {
           // A light, borderless grabber, with a larger invisible hit area.
           float d=sdBox(p,float2(.155+.021*hover,.007+.003*hover),.007);
           return float4(1,1,1,mask(d,px)*_State.x*(.24+.61*hover));
       }
       float d=sdBox(p,h,kind>2.5?.074:h.y);
       float2 view=normalize(i.view).xy;
       // Soft tint of the lower part of the film refracted across the capsule.
       float3 sampleColor=blurFilm(float2(.5+p.x*.49,.09+p.y*.61),view);
       float3 col=sampleColor*.33+float3(.037,.036,.035);
       float skim=saturate(.43+.52*p.y/h.y-.15*view.x);
       col+=.038*skim+.12*skim*exp(-abs(d)*260);
       float alpha=mask(d,px)*(.63+.32*_GlassAlpha);
       if(kind<.5)
       {
           // Rounded transport glyphs. Each skip and the play/pause control
           // are separate hit regions on one sheet, never separate plates.
           float ink=0;
           float2 v=p+float2(.437,0);
           float pause=sdBox(float2(abs(v.x)-.011,v.y),float2(.006,.022),.004);
           float play=max(-v.x-.015,abs(v.y)+v.x*.58-.014);
           ink=mask(lerp(pause,play,_Film.y),px);
           float2 a=float2(abs(v.x)-.115,v.y);
           float skip=max(-a.x-.014,abs(a.y)+a.x*.71-.010);
           skip=min(skip,sdBox(a-float2(.015,0),float2(.0029,.017),.0025));
           ink=max(ink,mask(skip,px));
           float2 dots=float2(abs(p.x-.544),p.y);
           ink=max(ink,mask(length(float2(min(dots.x,abs(dots.x-.021)),dots.y))-.0055,px));
           float progress=lerp(-.226,.426,saturate(_Film.x));
           float rail=sdBox(p-float2(.1,0),float2(.326,.006+.002*_Film.z),.006);
           float filled=1-smoothstep(-px,px,p.x-progress);
           col=lerp(col,lerp(.018,1,filled),mask(rail,px)*.84);
           ink=max(ink,mask(length(p-float2(progress,0))-.012,px)*_Film.z);
           col+=hover*.083*mask(length(p-float2(_Film.w,0))-.047,px*2);
           col=lerp(col,1,ink);
           alpha=max(alpha,ink*_State.x);
       }
       return float4(col,alpha*_State.x);
   }
   ENDCG
  }
 }
}
