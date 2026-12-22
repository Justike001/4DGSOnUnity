Shader "SplatFX/DormTimeLight"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            float4 _Clock,_Pull;
            half4 scene(float2 uv){return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture,sampler_LinearClamp,uv,0);}
            half4 Frag(Varyings i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 uv=i.texcoord;
                float2 ndc=uv*2-1;
                float edge=smoothstep(.11,1.38,dot(ndc,ndc));
                float2 origin=float2(_Pull.x,-_Pull.y)*abs(float2(UNITY_MATRIX_P._m00,UNITY_MATRIX_P._m11));
                float r=length(ndc-origin);
                float crest=r-_Pull.z*4;
                float strength=exp2(-32*crest*crest)*_Clock.w*(1-smoothstep(.25,.52,_Pull.z));
                float speed=abs(_Clock.z);
                float2 bias=float2(.013*_Clock.z*edge,.0);
                float2 at=uv+.004*(ndc-origin)*strength;
                half4 base=scene(uv);
                float3 c=scene(at).rgb;
                if(speed*edge>.01)
                {
                    c=.46*c+.25*scene(at+bias).rgb+.18*scene(at+2*bias).rgb+.11*scene(at+3*bias).rgb;
                }
                float luma=dot(c,float3(.2126,.7152,.0722));
                float3 silver=lerp(c,luma.xxx,.48+.24*edge);
                silver=lerp(silver,silver*float3(.75,.98,1.14)+float3(.004,.013,.024),.68+.28*edge);
                silver*=1-.33*edge;
                silver+=float3(.13,.22,.27)*strength;
                silver+=float3(.045,.12,.16)*edge*saturate(ndc.x*_Clock.z);
                return half4(lerp(base.rgb,silver,_Clock.y),base.a);
            }
            ENDHLSL
        }
    }
}
