// SPDX-License-Identifier: MIT
// Adapted from the project's RenderGaussianSplats. Only the album scene uses this material.
Shader "SplatFX/RoomFromFilm"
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
   float4x4 _AlbumPlane;
   float4 _AlbumClock; // x: hide the finished room when 0. y: frame expansion, 0 while the album is only a picture
   float _AlbumSpan;
   struct V { float4 position:SV_POSITION; float2 q:TEXCOORD0; half4 color:COLOR0; };
   V vert(uint vid:SV_VertexID,uint iid:SV_InstanceID)
   {
       V o=(V)0;
       o.position=asfloat(0x7fc00000);
       uint id=_OrderBuffer[iid];
       SplatViewData view=_SplatViewData[id];
       float4 pos=view.pos;
       float2 q=(float2(vid&1,(vid>>1)&1)*2-1)*2;
       float2 screenSize=_Gaussian4DTargetSize.x>0?_Gaussian4DTargetSize.xy:_ScreenParams.xy;
       float2 axes=q.x*view.axis1+q.y*view.axis2;
       half4 color=half4(f16tof32(view.color.x>>16),f16tof32(view.color.x),f16tof32(view.color.y>>16),f16tof32(view.color.y));
       if(_AlbumClock.x>.5)
       {
           // Outside the door, the dorm is visible only through the doorway.
           float open=_AlbumClock.y;
           float3 center=mul(_AlbumPlane,float4(0,0,0,1)).xyz;
           float3 right=mul(_AlbumPlane,float4(.5,0,0,0)).xyz;
           float3 lift=mul(_AlbumPlane,float4(0,.5,0,0)).xyz;
           float3 fwd=normalize(mul(_AlbumPlane,float4(0,0,1,0)).xyz);
           float side=dot(_WorldSpaceCameraPos-center,fwd);
           if(side<.12)
           {
               if(open<.02) return o;
               float3 target=mul(unity_ObjectToWorld,float4(LoadSplatPos(id),1)).xyz;
               float3 dir=target-_WorldSpaceCameraPos;
               float denom=dot(dir,fwd);
               if(abs(denom)<1e-4) return o;
               float hitT=dot(center-_WorldSpaceCameraPos,fwd)/denom;
               if(hitT<-.02 || hitT>1.05) return o;
               float3 rel=_WorldSpaceCameraPos+dir*hitT-center;
               float u=dot(rel,right)/max(dot(right,right),1e-4);
               float v=dot(rel,lift)/max(dot(lift,lift),1e-4);
               if(abs(u)>open || abs(v)>open) return o;
           }
       }
       if(pos.w<=.001)return o;
       o.q=q;
       o.color=color;
       o.position=pos;
       o.position.xy+=axes*2/screenSize*pos.w;
       FlipProjectionIfBackbuffer(o.position);
       if(_GaussianSplatFlipY>.5)o.position.y=-o.position.y;
       return o;
   }
   struct Output { half4 col:SV_Target0; float depth:SV_Target1; };
   Output frag(V i)
   {
       Output o;
       half a=saturate(exp(-dot(i.q,i.q))*i.color.a);
       clip(a-1./255.);
       o.col=half4(i.color.rgb*a,a);
       o.depth=a>(_GaussianSplatDepthAlphaThreshold>.001?_GaussianSplatDepthAlphaThreshold:.5)?i.position.z:0;
       return o;
   }
   ENDCG
  }
 }
}
