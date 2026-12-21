// SplatFX - Rendu des particules independantes (Phase 3.6)
//
// Billboards lus depuis un StructuredBuffer. Aucun GameObject, aucun Mesh :
// dessin par Graphics.RenderPrimitives, 6 sommets x N instances.
//
// UN SEUL PASS, TROIS MODES DE RENDU
// Le melange est pre-multiplie (Blend One OneMinusSrcAlpha). Cela permet d'obtenir
// a la fois l'alpha classique et l'additif en changeant seulement ce qu'ecrit le
// fragment, sans second pass ni changement d'etat :
//
//   Debug Solid   : couleur unie a fort contraste, alpha pre-multiplie
//   Original Color: RGB d'origine (decode depuis l'asset), alpha pre-multiplie
//   Emissive      : RGB teinte, ecrit (rgb*a, 0) => contribution purement additive
//
// LIMITE DE TRI (a documenter) : en mode Original Color (alpha pre-multiplie), les
// particules ne sont PAS triees. L'alpha blending est donc dependant de l'ordre.
// Le rendu additif (Emissive) et le Debug Solid sont, eux, insensibles a l'ordre.
// Aucune correction de tri n'est faite ici : ce prototype assume la limite.

Shader "SplatFX/ParticleDraw"
{
    Properties
    {
        _AlphaGain ("Alpha Gain", Float) = 0.4
        _Opacity ("Opacity", Float) = 1.0
        _Softness ("Softness", Float) = 1.0
        _Extract ("Extract style", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }

        Pass
        {
            Name "ParticleBillboard"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing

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
            struct StreamSample
            {
                float3 motion;
                float progress;
                float3 source;
                float characterMix;
            };
            StructuredBuffer<StreamSample> _CardSamples;

            float _Stream;
            float _Extract;
            float _AlphaGain;
            float _Opacity;
            float _Softness;
            float _PixelScale;     // screenWidth * P00 / 2
            float4 _TargetSize;    // (w, h, 0, 0)
            uint  _RenderMode;     // 0 debug solid, 1 original color, 2 emissive
            uint  _UseTint;        // 1 : remplacer le RGB par _ColorTint
            float4 _ColorTint;
            float4 _DebugColor;

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            struct Attributes { uint vertexID : SV_VertexID; uint instanceID : SV_InstanceID; };
            v2f vert (Attributes input)
            {
                v2f o = (v2f)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint vtxID = input.vertexID;
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                    uint instID = unity_InstanceID;
                #else
                    uint instID = input.instanceID;
                #endif
                Particle p = _Particles[instID];

                // Morte : degenerer en NaN pour que le rasterizer la jette.
                if (p.life <= 0.0 || p.size <= 0.0)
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
                if (_Stream > .5)
                    ndc = quad * max(p.size*float2(UNITY_MATRIX_P._m00,abs(UNITY_MATRIX_P._m11))/clip.w,
                                     2.0/max(_TargetSize.xy,1.0));
                StreamSample sampleData=(StreamSample)0;
                if (_Extract>.5 && _Stream>.5)
                {
                    sampleData=_CardSamples[instID];
                    float4 prev=mul(UNITY_MATRIX_VP,float4(p.pos-sampleData.motion,1));
                    float2 motion=(clip.xy/clip.w-prev.xy/max(.05,prev.w))*_TargetSize.xy*.5;
                    float len=length(motion);
                    float2 along=len>.001?motion/len:float2(1,0);
                    float2 across=float2(-along.y,along.x);
                    float radius=max(1.05,p.size*abs(UNITY_MATRIX_P._m11)*_TargetSize.y*.5/clip.w);
                    float streak=min(10.,len)*(.24+.76*p.seed);
                    float2 pixels=along*((radius+streak)*quad.x-streak*.8)+across*radius*quad.y;
                    ndc=pixels*2/max(_TargetSize.xy,1);
                }
                clip.xy += ndc * clip.w;
                o.vertex = clip;

                // Fondu de fin de vie + alpha de la gaussienne source.
                float fadeT = saturate(p.life / max(p.lifeMax, 1e-4));
                float fade = smoothstep(0.0, 0.25, fadeT);

                float3 rgb = p.rgb;
                if (_UseTint != 0u) rgb = _ColorTint.rgb;

                if (_Stream > .5)
                {
                    float glint = frac(p.seed*71.37);
                    if (_Extract > .5)
                    {
                        // Match Gaussian4DComposite: gamma-coded SH colour must
                        // be linearized before it is blended into a linear target.
                        float3 actor=GammaToLinearSpace(max(p.rgb,0));
                        float t=sampleData.progress;
                        float spin=4*t*(1-t);
                        rgb=lerp(sampleData.source,actor,sampleData.characterMix*smoothstep(.015,.32,t));
                        rgb*=1+spin*(.10+.85*pow(glint,5));
                        fade=(.30+.63*glint)*(.52+.48*smoothstep(.34,.98,t))*saturate(p.life);
                    }
                    else
                    {
                        float3 light = lerp(float3(.39,.88,1),float3(1,.61,.25),step(.52,glint));
                        rgb = lerp(rgb, light, .28 + .62*glint) * (1.35 + .68*glint);
                        fade = .34 + .56*glint;
                    }
                }
                o.color = float4(rgb, fade * _AlphaGain * _Opacity);
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float r2 = dot(i.uv, i.uv);
                if (r2 > 1.0) discard;
                float a = exp(-r2 * 3.0 * max(_Softness, 0.05)) * i.color.a;

                float3 rgb = i.color.rgb;
                if (_RenderMode == 0u) rgb = _DebugColor.rgb;

                if (_Stream > .5 && _Extract > .5) return float4(rgb*a, a);
                if (_Stream > .5) return float4(rgb*a, a*.85);
                if (_RenderMode == 2u)
                    return float4(rgb * a, 0.0);        // additif pur : pas de contribution alpha
                return float4(rgb * a, a);              // alpha pre-multiplie
            }
            ENDHLSL
        }
    }
    Fallback Off
}
