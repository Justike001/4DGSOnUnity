Shader "SplatFX/AlbumGlass"
{
 Properties
 {
  _MainTex("Media",2D)="black"{}
  _Size("Quad XY, inner half-extent ZW",Vector)=(1,1,.46,.46)
  _Crop("UV crop",Vector)=(0,0,1,1)
  _State("Opacity, focus, hover, mini",Vector)=(1,1,0,0)
  _Film("Aspect, playhead, paused, playback controls",Vector)=(1,0,0,0)
  _Gate("Morph, aperture, time, radius",Vector)=(0,0,0,.05)
  _Release("Dissolve sweep",Vector)=(0,0,0,0)
  _GlassAlpha("Glass",Float)=.58
 }
 SubShader
 {
  Tags { "Queue"="Transparent+15" "RenderType"="Transparent" }
  Pass
  {
   Cull Off ZTest Always ZWrite Off
   Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma target 3.5
   #pragma multi_compile_instancing
   #include "AlbumSurface.hlsl"
   #include "../Shaders/MemorySweep.hlsl"
   float4 frag(V i):SV_Target
   {
       UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
       float2 p=(i.uv-.5)*_Size.xy;
       float2 h=_Size.zw;
       float fade=_State.x, focus=_State.y, hover=_State.z, mini=_State.w;
       float morph=_Gate.x, aperture=_Gate.y, time=_Gate.z, radius=_Gate.w;
       float px=aaWidth(p);
       float inner=sdBox(p,h,radius);
       float3 view=normalize(i.view);
       float2 uv=p/(2*h);
       float aspect=h.x/h.y/max(.05,_Film.x);
       // The filmstrip has no glass backing, outline or selection ring. Only
       // the outermost thumbnails dissolve into the environment.
       if(mini>.99)
       {
           float2 tc=saturate(uv*min(float2(aspect,1/aspect),1)+.5);
           float3 rgb=tex2D(_MainTex,lerp(_Crop.xy,_Crop.zw,tc)).rgb;
           float edgeFade=1-smoothstep(.487,.694,abs(_Film.w+p.x));
           float vivid=.88+.12*focus+.09*hover;
           return float4(rgb*vivid,mask(inner,px)*fade*edgeFade);
       }
       // Portrait media retain their full height. Extend the colours into the
       // soft peripheral area, with a progressive increase in blur at the edge.
       float wing=saturate((aspect-1)*5)*(1-mini)*(1-morph);
       float2 fit=uv*float2(aspect,1);
       float distanceFromImage=abs(fit.x)-.5;
       float soft=smoothstep(-.089,.033,distanceFromImage)*wing;
       float2 baseUV=uv*min(float2(aspect,1/aspect),1);
       // Continue the border tone into a peripheral field, never mirror
       // faces or repeat vertical lines from the original photograph.
       fit.x=clamp(fit.x,-.499,.499);
       uv=lerp(baseUV,fit,wing);
       float frame=lerp(.0014,.041,morph);
       float outer=inner-frame;
       float stroke=lerp(.0005,.0024,morph);
       // A narrow moving seam splits the selected frame. The picture compresses
       // very slightly as each half folds towards its jamb.
       float side=abs(p.x)/h.x;
       float split=side-aperture*1.035;
       float bend=sin(aperture*3.14159)*exp(-abs(split)*5.5);
       uv.x-=sign(uv.x)*bend*.076;
       uv.y*=1-.054*bend;
       uv=lerp(_Crop.xy,_Crop.zw,saturate(uv+.5));

       float3 picture=tex2D(_MainTex,uv).rgb;
       if(soft>.001)
       {
           float blur=smoothstep(-.058,.25,distanceFromImage);
           float2 sampleUV=clamp(uv,_Crop.xy+.025,_Crop.zw-.025);
           float2 spread=float2(.024,.044)*(.28+blur);
           float3 peripheral=0;
           // Filter between mip levels explicitly, including on bilinear
           // photo imports. Clamp taps inside the portrait's clean aperture.
           [unroll] for(int n=0;n<9;n++)
           {
               float angle=2.399963*n;
               float2 delta=float2(cos(angle),sin(angle))*sqrt(n/8.)*spread;
               float2 tap=clamp(sampleUV+delta,_Crop.xy+.022,_Crop.zw-.022);
               float3 nearColor=tex2Dlod(_MainTex,float4(tap,0,4)).rgb;
               float3 farColor=tex2Dlod(_MainTex,float4(tap,0,6)).rgb;
               peripheral+=lerp(nearColor,farColor,blur);
           }
           picture=lerp(picture,peripheral/9.*(.96-.14*blur),soft);
       }
       if(morph<.001)
       {
           float hairline=mask(abs(inner+.0009)-.00085,px);
           float reflectance=.035+hover*.15+.09*saturate(i.uv.y);
           float3 rgb=lerp(picture,1,hairline*reflectance);
           float feather=soft*smoothstep(.02,.5,distanceFromImage);
           float a=mask(inner,px)*fade*(1-.46*feather);
           float lift=max(_Release.y,0);
           if(lift>0.0001)
           {
               float rimMask=mask(abs(inner+.0011)-.0011,px);
               rgb+=float3(.74,.86,1.)*rimMask*(.10+.42*lift);
               a=max(a,rimMask*(.30+.45*lift)*fade);
           }
           float release=_Release.x;
           if(release>0.0001)
           {
               // The pane peels off in the same order the GPU stream launches
               // its coloured particles (clean portrait aperture, top to bottom).
               float2 sweep=saturate(fit+.5);
               float k=launchOrder(sweep)-release;
               rgb+=float3(.72,.84,1.)*(exp(-abs(k)*36.)*1.55+exp(-max(k,0.)*7.)*.10);
               a*=smoothstep(-.013,.010,k);
           }
           return float4(rgb,a);
       }
       float3 frosted=blurFilm(uv,view.xy);
       float onScreen=mask(inner,px);
       float3 silver=float3(.73,.81,.97);
       float2 normal=normalize(sign(p)*max(abs(p)-h+radius,0)+.00001);
       float spec=pow(saturate(.5+.5*dot(normal,normalize(float2(-.39,.95)+view.xy*.36))),4);
       float sheen=pow(saturate(.5+.5*cos(p.y*4.1+p.x*2.8+dot(view.xy,float2(1,-2))-.45*time)),7);
       float edge=mask(abs(outer+.001)-stroke,px);
       float lip=mask(abs(inner-.0015)-stroke,px);
       float u=saturate(inner/frame);
       float3 metal=float3(.021,.026,.037)+frosted*.43;
       metal+=silver*(.024+.083*spec+.070*sheen+.035*hover);
       metal+=silver*(spec*.55+.115)*edge+silver*lip*(.076+.21*(1-spec));
       // Continuous inset rail and opposing highlights, confined to the rim.
       float groove=exp(-abs(u-.29)*24);
       float ridge=exp(-abs(u-.66)*19);
       float tracer=pow(saturate(.5+.5*cos(p.y*3.7+normal.x*.71+time*2.4)),16);
       // Trace both sides from the crown to the sill as the door lands.
       float path=(h.x+p.y*-1+h.y)/max(.01,2*(h.x+h.y));
       if(abs(normal.y)>.5)
           path=p.y>0 ? abs(p.x)/(2*(h.x+h.y)) : 1-abs(p.x)/(2*(h.x+h.y));
       float pulse=exp(-abs(path-(-.11+1.24*saturate(.65*morph+.35*aperture)))*12);
       metal+=morph*silver*(ridge*(.38+.66*tracer)-groove*.09+.20*pow(1-u,4));
       metal+=morph*sheen*edge*.57+silver*pulse*(.44+ridge+edge)*morph;
       metal+=silver*(.032+.075*sin(3.14159*u))*morph;
       float a=mask(outer,px)*lerp(.45+_GlassAlpha*.42,.95,morph);
       // No coloured emission outside the plate.
       float band=exp(-abs(split)*68)*sin(aperture*3.14159);
       picture=lerp(picture,frosted,.025*(1-focus));
       picture*=lerp(.78,1,focus);
       float prism=abs(split-.024*sin(3.14159*aperture));
       picture+=silver*(band*1.60+bend*.24+exp(-prism*112)*bend*.47);
       float glimmer=exp(-abs((p.y+.35*p.x)/h.y-(morph*3.4-1.65))*7);
       picture+=silver*.32*glimmer*sin(morph*3.14159);
       float cover=smoothstep(-.009,.009,split+.014*(1-aperture));
       float3 c=lerp(metal,picture,onScreen);
       a=lerp(a,cover,onScreen);
       return float4(max(0,c),saturate(a)*fade);
   }
   ENDCG
  }
 }
}
