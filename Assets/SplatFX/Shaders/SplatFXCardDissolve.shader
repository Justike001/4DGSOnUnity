// SplatFX Phase 4.3 — UI dissolve for the video card.
// Unlit, premultiplied-friendly alpha; pixels are removed by a two-octave value
// noise threshold. The band at the threshold is tinted with a glowing edge.
// Used on the RawImage(s) of the card; the frame/text fade with a CanvasGroup.

Shader "SplatFX/UI/CardDissolve"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Dissolve ("Dissolve", Range(0,1)) = 0
        _EdgeWidth ("Edge Width", Range(0.001,0.3)) = 0.07
        _EdgeColor ("Edge Color", Color) = (0.65,0.92,1,1)
        _EdgeIntensity ("Edge Intensity", Range(0,4)) = 1.4
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask RGBA

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 texcoord : TEXCOORD0;
            };

            sampler2D _MainTex;
            fixed4 _Color;
            float _Dissolve;
            float _EdgeWidth;
            fixed4 _EdgeColor;
            float _EdgeIntensity;

            v2f vert(appdata_t v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.texcoord = v.texcoord;
                o.color = v.color * _Color;
                return o;
            }

            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float valueNoise(float2 uv)
            {
                float2 g = uv * float2(26.0, 46.0);
                float2 id = floor(g);
                float2 f = frac(g);
                f = f * f * (3.0 - 2.0 * f);
                float n00 = hash21(id);
                float n10 = hash21(id + float2(1.0, 0.0));
                float n01 = hash21(id + float2(0.0, 1.0));
                float n11 = hash21(id + float2(1.0, 1.0));
                return lerp(lerp(n00, n10, f.x), lerp(n01, n11, f.x), f.y);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.texcoord) * i.color;
                float n = valueNoise(i.texcoord) * 0.72 + valueNoise(i.texcoord * 2.37 + 17.0) * 0.28;
                float th = _Dissolve * 1.04 - 0.02;
                float keep = n - th;
                clip(keep);
                float edge = 1.0 - smoothstep(0.0, max(_EdgeWidth, 1e-4), keep);
                c.rgb = lerp(c.rgb, _EdgeColor.rgb * _EdgeIntensity, edge);
                return c;
            }
            ENDCG
        }
    }
    Fallback Off
}
