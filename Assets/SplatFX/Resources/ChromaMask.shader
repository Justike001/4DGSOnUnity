// SplatFX — solid chroma-key silhouette for tracked hands.
//
// PICO Connect's VST chroma key replaces key-coloured pixels from the streamed
// image with the headset camera feed. Rendering the tracked hand mesh in a
// single flat key colour therefore exposes the real hand at exactly the
// tracked screen position, while the rest of the 3DGS dorm stays opaque.
//
// The normal offset shrinks the silhouette a little so the keyed window never
// spills outside the real hand into the surrounding real room.
Shader "SplatFX/ChromaMask"
{
    Properties
    {
        _Color ("Key Colour", Color) = (1, 0, 1, 1)
        _Inset ("Inset (object-space metres)", Range(0, 0.02)) = 0.002
    }
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ChromaMask"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual
            Blend Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Inset;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float len2 = dot(v.normal, v.normal);
                float3 n = len2 > 1e-8 ? v.normal * rsqrt(len2) : float3(0, 0, 1);
                v.vertex.xyz -= n * _Inset;
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return fixed4(_Color.rgb, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
