// SPDX-License-Identifier: MIT
// Based on the project's Gaussian Splatting/Render Splats.
// Clip the actual ellipse fragments to a world-space opening, not their centres.
Shader "SplatFX/Portal/Room"
{
 SubShader
 {
  Tags { "RenderType"="Transparent" "Queue"="Transparent" }
  Pass
  {
   ZWrite Off
   Blend 0 OneMinusDstAlpha One
   Blend 1 One One
   BlendOp 1 Max
   Cull Off
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma require compute
   #pragma use_dxc
   #include "UnityCG.cginc"
   #include "Packages/com.frenchtouchfactory.ithaca-4dgs/Shaders/GaussianSplatting.hlsl"

   StructuredBuffer<uint> _OrderBuffer;
   StructuredBuffer<SplatViewData> _SplatViewData;
   float4 _Gaussian4DTargetSize;
   float _GaussianSplatFlipY, _GaussianSplatDepthAlphaThreshold;
   float4x4 _DPWorldToGate;
   float4 _DPGate; // half-width, half-height, radius, 1+aperture / 0=immersive

   struct V
   {
       float4 position:SV_POSITION;
       half4 color:COLOR0;
       float2 q:TEXCOORD0;
       float3 aperture:TEXCOORD1;
   };
   V vert(uint vid:SV_VertexID,uint iid:SV_InstanceID)
   {
       V o=(V)0;
       o.position=asfloat(0x7fc00000);
       SplatViewData view=_SplatViewData[_OrderBuffer[iid]];
       if(view.pos.w<=.001)return o;
       o.q=(float2(vid&1,(vid>>1)&1)*2-1)*2;
       float2 screenSize=_Gaussian4DTargetSize.x>0?_Gaussian4DTargetSize.xy:_ScreenParams.xy;
       float2 axes=o.q.x*view.axis1+o.q.y*view.axis2;
       float4 p=view.pos;
       p.xy+=axes*2/screenSize*p.w;
       if(_DPGate.w>.5)
       {
           // Perspective ray scaled to the splat's view depth. The numerator
           // and denominator are linear across the quad, so no screen mask,
           // second camera, stencil buffer or per-pixel depth texture is needed.
           float3 eye=mul(_DPWorldToGate,float4(_WorldSpaceCameraPos,1)).xyz;
           float2 xy=(p.xy+float2(UNITY_MATRIX_P._m02,UNITY_MATRIX_P._m12)*p.w)
                   /float2(UNITY_MATRIX_P._m00,UNITY_MATRIX_P._m11);
           float3 ray=mul((float3x3)_DPWorldToGate,mul(float3(xy,-p.w),(float3x3)UNITY_MATRIX_V));
           if(eye.z>=0 || ray.z < -eye.z-.015) return o;
           o.aperture=float3(eye.xy*ray.z-ray.xy*eye.z,ray.z);
       }
       o.position=p;
       o.color=half4(f16tof32(view.color.x>>16),f16tof32(view.color.x),f16tof32(view.color.y>>16),f16tof32(view.color.y));
       FlipProjectionIfBackbuffer(o.position);
       if(_GaussianSplatFlipY>.5)o.position.y=-o.position.y;
       return o;
   }
   struct Output { half4 col:SV_Target0; float depth:SV_Target1; };
   Output frag(V i)
   {
       if(_DPGate.w>.5)
       {
           float2 pointOnPlane=i.aperture.xy/max(.0001,i.aperture.z);
           // Keep splat depth off the two moving film leaves, including any
           // very broad scan fragments whose centres are outside the opening.
           clip(_DPGate.x*(_DPGate.w-1)*1.035-abs(pointOnPlane.x));
           float2 q=abs(pointOnPlane)-_DPGate.xy+_DPGate.z;
           clip(_DPGate.z-length(max(q,0)));
       }
       half a=saturate(exp(-dot(i.q,i.q))*i.color.a);
       clip(a-1./255.);
       Output o;
       o.col=half4(i.color.rgb*a,a);
       o.depth=a>(_GaussianSplatDepthAlphaThreshold>.001?_GaussianSplatDepthAlphaThreshold:.5)?i.position.z:0;
       return o;
   }
   ENDCG
  }
 }
}
