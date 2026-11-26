// AB16 Phase 6.5e — harness diagnostics only.
// Pass 0 "AddBlit"  : additive accumulation into a float RT (Blend One One, no clear, no clamping).
// Pass 1 "ScaleBlit": multiply by _Scale (used for the /64 normalisation stage).
// Never part of the production gaussian path.
Shader "Hidden/AB16/HarnessBlit"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Scale ("Scale", Float) = 1.0
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "AddBlit"
            Blend One One          // pure addition, no alpha blending, no clamp
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAdd
            #pragma target 5.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata_img v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            // exact texel fetch, no filtering, no sRGB conversion
            float4 fragAdd(v2f i) : SV_Target
            {
                int2 px = int2(i.uv * _MainTex_TexelSize.zw + 0.5);
                return tex2Dlod(_MainTex, float4((px + 0.5) * _MainTex_TexelSize.xy, 0, 0));
            }
            ENDCG
        }

        Pass
        {
            Name "ScaleBlit"
            Blend Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragScale
            #pragma target 5.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _Scale;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata_img v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            float4 fragScale(v2f i) : SV_Target
            {
                int2 px = int2(i.uv * _MainTex_TexelSize.zw + 0.5);
                return tex2Dlod(_MainTex, float4((px + 0.5) * _MainTex_TexelSize.xy, 0, 0)) * _Scale;
            }
            ENDCG
        }
    }
    Fallback Off
}
