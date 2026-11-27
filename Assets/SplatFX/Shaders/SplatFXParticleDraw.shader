// SplatFX - Rendu des particules independantes (Phase 3.5)
//
// Billboards additifs lus depuis un StructuredBuffer. Aucun GameObject, aucun
// Mesh : dessin par Graphics.RenderPrimitives, 6 sommets x N instances.
//
// MELANGE ADDITIF : le rendu additif est insensible a l'ordre. C'est un choix
// deliberé pour ce prototype — des particules additives n'ont pas besoin d'etre
// triees, donc il ne peut pas y avoir d'erreur de tri entre particules. En
// contrepartie elles s'accumulent en luminance (pas de vraie occlusion entre
// particules). ZTest LEqual conserve l'occlusion correcte par la scene 3DGS/opaque.
//
// Falloff gaussien dans le quad pour que les particules restent douces et ne
// ressemblent pas a des carres.

Shader "SplatFX/ParticleDraw"
{
    Properties
    {
        _AlphaGain ("Alpha Gain", Float) = 1.0
        _Softness ("Softness", Float) = 1.0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }

        Pass
        {
            Name "ParticleBillboard"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            #include "UnityCG.cginc"

            struct Particle
            {
                float3 pos;
                float size;
                float3 vel;
                float life;
                float3 target;
                float lifeMax;
                float3 rgb;
                float seed;
            };

            StructuredBuffer<Particle> _Particles;

            float _AlphaGain;
            float _Softness;
            float _PixelScale;     // screenWidth * P00 / 2
            float4 _TargetSize;    // (w, h, 0, 0)

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            v2f vert (uint vtxID : SV_VertexID, uint instID : SV_InstanceID)
            {
                v2f o = (v2f)0;
                Particle p = _Particles[instID];

                // Morte : degenerer en NaN pour que le rasterizer la jette.
                if (p.life <= 0.0)
                {
                    o.vertex = asfloat(0x7fc00000);
                    o.color = 0;
                    o.uv = 0;
                    return o;
                }

                // Quad [-1,1]^2 (2 triangles, 6 sommets non indexes).
                // Sommets 0=(-1,-1) 1=(1,-1) 2=(-1,1) 3=(1,1) ; triangles (0,1,2) et (2,1,3).
                uint k = vtxID % 6u;
                uint corner = k == 0u ? 0u
                            : k == 1u ? 1u
                            : k == 2u ? 2u
                            : k == 3u ? 2u
                            : k == 4u ? 1u
                                      : 3u;
                float2 quad = float2((corner & 1u) ? 1.0 : -1.0, (corner & 2u) ? 1.0 : -1.0);
                o.uv = quad;

                float4 clip = mul(UNITY_MATRIX_VP, float4(p.pos, 1.0));
                if (clip.w <= 0.0)
                {
                    o.vertex = asfloat(0x7fc00000);
                    o.color = 0;
                    return o;
                }

                // Taille en pixels = taille monde * focale / profondeur
                float pixPerMeter = _PixelScale / max(clip.w, 1e-4);
                float pixRadius = max(p.size * pixPerMeter, 1.0);
                float2 ndc = quad * (pixRadius * 2.0) / max(_TargetSize.xy, float2(1, 1));
                clip.xy += ndc * clip.w;
                o.vertex = clip;

                // Fondu de fin de vie + alpha de la gaussienne source.
                float fadeT = saturate(p.life / max(p.lifeMax, 1e-4));
                float fade = smoothstep(0.0, 0.25, fadeT);
                o.color = float4(p.rgb, fade * _AlphaGain);
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float r2 = dot(i.uv, i.uv);
                if (r2 > 1.0) discard;
                float a = exp(-r2 * 3.0 * max(_Softness, 0.05));
                return float4(i.color.rgb * i.color.a * a, i.color.a * a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
