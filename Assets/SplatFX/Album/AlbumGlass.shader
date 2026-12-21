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
  _Release("Portrait pulse",Vector)=(0,0,0,0)
  _Iris("Aperture centre and half extents",Vector)=(0,0,0,0)
  _Lens("Aperture radius, clock, contact",Vector)=(0,0,0,0)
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
       // The surface responds where the ray or pinch landed. A tight meniscus
       // moves with the cut; nothing is drawn beyond the album's outside edge.
       float reveal=sdBox(p-_Iris.xy,_Iris.zw,_Lens.x);
       float irisPulse=sin(aperture*3.14159265);
       float2 irisDirection=(p-_Iris.xy)/max(.001,length(p-_Iris.xy));
       float lipWave=exp(-abs(reveal)*8)*irisPulse;
       float dTap=length(p-_Lens.zw)-_Lens.y*3.4;
       float tapWave=sin(_Lens.y*3.14159)*exp(-abs(dTap)*15);
       float peel=0;
       if(_Release.y>.5 && _Release.x<1.4)
       {
           float2 filmUV=uv+.5;
           float2 dir=(filmUV-_Release.zw)*float2(.563,1);
           float front=.54*length(dir)+.65*(1-filmUV.y)-_Release.x;
           peel=exp(-abs(front)*22)*(1-smoothstep(.32,.54,abs(filmUV.x-.5)));
           uv+=.012*peel*normalize(dir+.0001)*sin(front*46);
       }
       // A refracted copy of the film compresses into the edge of the lens.
       // Pull the rest gently towards the viewer as the room comes into focus.
       uv*=1-.16*irisPulse;
       uv+=(irisDirection*(.079*lipWave*sin(9*reveal+.54)+.015*tapWave)
            +view.xy*.028*lipWave)/max(h,.1);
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
       if(_Lens.y<=0)
       {
           float hairline=mask(abs(inner+.0009)-.00085,px);
           float reflectance=.035+hover*.15+.09*saturate(i.uv.y);
           float3 rgb=lerp(picture,1,hairline*reflectance);
           float feather=soft*smoothstep(.02,.5,distanceFromImage);
           float a=mask(inner,px)*fade*(1-.46*feather);
           // A travelling lift of the original colours, no dissolve and no
           // tinted glow. Only the moving particles leave the frame.
           rgb+=peel*(.39*rgb+.052);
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
       float edgeDist=abs(reveal);
       float lensRim=mask(edgeDist-.0035,px);
       float caustic=exp(-edgeDist*47);
       float2 spectral=irisDirection*.003*lipWave;
       float red=tex2D(_MainTex,uv+spectral).r;
       float blue=tex2D(_MainTex,uv-spectral).b;
       picture=lerp(picture,float3(red,picture.g,blue),lipWave);
       picture=lerp(picture,frosted,.32*lipWave);
       float interference=pow(.5+.5*cos(93*reveal-9*_Lens.y),8);
       picture+=silver*(tapWave*.32+(.035*lipWave+caustic*.39+.15*lipWave*interference)*irisPulse);
       float reflection=pow(saturate(.5+.5*cos(atan2(irisDirection.y,irisDirection.x+.00001)*3-14*_Lens.y)),5);
       picture=lerp(picture,lerp(.64*silver,1,reflection),lensRim*irisPulse);
       float width=max(px*2,.127*irisPulse);
       float cover=aperture>.0001 ? smoothstep(-.43*width,width,reveal):1;
       float3 c=lerp(metal,picture,onScreen);
       a=lerp(a,cover,onScreen);
       return float4(max(0,c),saturate(a)*fade);
   }
   ENDCG
  }
 }
}
