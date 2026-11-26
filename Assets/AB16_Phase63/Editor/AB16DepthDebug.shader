// AB16 Phase 6.3 — depth debug visualisation for occlusion experiments.
// Blits the URP _CameraDepthTexture and linearises it to a 0..1 grey ramp so that
// gaussian depth writes (GaussianDepthWrite / DepthPass in both URP features) can be
// inspected against mesh depth.
Shader "Hidden/AB16/DepthDebug"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Name "DepthDebug"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            float _NearV;
            float _FarV;

            Varyings vert(Attributes i)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(i.positionOS.xyz);
                o.uv = i.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float raw = SampleSceneDepth(i.uv);
                float eye = LinearEyeDepth(raw, _ZBufferParams);
                float span = max(1e-4, _FarV - _NearV);
                float n = saturate((eye - _NearV) / span);
                return half4(n, n, n, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
