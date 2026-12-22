Shader "SplatFX/AlbumFistWave"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            float3 _Origin, _Chest;
            float4 _Travel;
            TEXTURE2D_X(_AlbumExposures);
            float4 density(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_AlbumExposures,sampler_LinearClamp,uv,0);
            }

            float2 projectUV(float3 world)
            {
                float4 h=TransformWorldToHClip(world);
                float2 uv=h.xy/max(.025,h.w);
                #if UNITY_UV_STARTS_AT_TOP
                    uv.y=-uv.y;
                #endif
                return uv*.5+.5;
            }
            half3 scene(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture,sampler_LinearClamp,uv,0).rgb;
            }
            half4 Frag(Varyings i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float t=_Travel.x;
                float2 uv=i.texcoord;
                float2 aspect=float2(_ScaledScreenParams.x/_ScaledScreenParams.y,1);
                float2 end=projectUV(_Chest);
                float2 coord=(uv-end)*aspect;
                float scale=abs(UNITY_MATRIX_P._m11)*.5/max(.35,-TransformWorldToView(_Chest).z);
                float2 distortion=0;
                float light=0;
                float opacity=0;
                float coverage=0,edge=0,nearPose=0,facet=0;
                if(_Travel.w>.5)
                {
                    // The crest is projected separately for each eye. Slower
                    // departure compensates for perspective near the fist.
                    float progress=t*(.19+.81*t);
                    float3 centre=lerp(_Origin,_Chest,progress);
                    float2 crestUV=projectUV(centre);
                    float2 direction=(end-projectUV(_Origin))*aspect;
                    direction=dot(direction,direction)>.0001?normalize(direction):float2(0,1);
                    float2 normal=float2(-direction.y,direction.x);
                    float2 offset=(uv-crestUV)*aspect;
                    float radius=.034+.119*sin(3.141593*t);
                    float y=dot(offset,normal)/radius;
                    float x=dot(offset,direction)/radius;
                    clip(1.9-abs(y));
                    float bow=x+.42*y*y+.14*sin(3*y+5*t)*y;
                    float fade=(1-smoothstep(.38,1.58,abs(y)))*smoothstep(-1.7,-.1,bow)*(1-smoothstep(.02,.45,bow));
                    clip(fade-.001);
                    float fold=bow+.31+.09*sin(4*y-6*t);
                    float rim=exp2(-630*bow*bow)+.36*exp2(-950*fold*fold);
                    float wake=exp2(-4*bow*bow);
                    float twist=(.56+.44*cos(4*y+5*t));
                    float2 bend=direction+normal*(y+.42*sin(5*y+7*t));
                    distortion=radius*bend*(.36*bow*wake+.085*sin(8*fold)*exp2(-4*fold*fold));
                    distortion+=normal*radius*.043*sin(y*4+t*6)*wake;
                    light=rim*(.12+.7*twist)+.11*wake*twist;
                    opacity=fade*lerp(.49,1,smoothstep(0,.16,t));
                }
                else
                {
                    // The room flexes locally as the pulse reaches the actor.
                    // Keep the eyes and the centre of the pose sharp.
                    float a=saturate(_Travel.z/.68);
                    float2 local=coord/scale;
                    clip(2.45-max(abs(local.x),abs(local.y)));
                    float r=length(local*float2(.94,1.07));
                    float d=r-(.12+1.62*(1-(1-a)*(1-a)));
                    float falloff=smoothstep(.10,.42,abs(local.x))*(1-smoothstep(.4,1.,a));
                    float front=exp2(-18*d*d);
                    float2 texel=_BlitTexture_TexelSize.xy*1.4;
                    float4 mask=density(uv);
                    float4 a1=density(uv+float2(texel.x,0)),a2=density(uv-float2(texel.x,0));
                    float4 b1=density(uv+float2(0,texel.y)),b2=density(uv-float2(0,texel.y));
                    mask=.38*mask+.155*(a1+a2+b1+b2);
                    float3 deltaX=a1.rgb-a2.rgb,deltaY=b1.rgb-b2.rgb;
                    float3 rim=sqrt(deltaX*deltaX+deltaY*deltaY);
                    facet=saturate(mask.a*.91);
                    float3 age=_Travel.z*1.19-float3(.053,.035,.017);
                    float3 strength=smoothstep(0,.29,age)*(1-smoothstep(.4,.9,age-local.y*.28));
                    strength*=float3(.54,.62,.72);
                    coverage=saturate(dot(mask.rgb,strength));
                    edge=saturate(dot(rim,strength));
                    nearPose=mask.b*strength.b;
                    float2 gradient=float2(dot(deltaX,strength),dot(deltaY,strength));
                    // A soft travelling glint catches the raised hand first.
                    float sheen=exp2(-18*pow(abs(local.y+.28*local.x-(1.64-3.5*_Travel.z)),2));
                    opacity=saturate(front*falloff*.62+coverage*.94+edge*.76);
                    clip(opacity-.003);
                    distortion=coord/max(.04,r)*(.029*sin(9*d)*front);
                    distortion+=scale*(gradient*.024+float2(.027,.016)*(coverage-.83*facet));
                    light=.032*front+.14*sheen*coverage+edge*(.072+.18*sheen+.43*pow(saturate(.5+gradient.y-gradient.x),4));
                }
                // Preserve chroma-key background. It has no camera pixels for
                // refraction, so only the specular edge is visible there.
                half3 base=scene(uv);
                half3 rgb=scene(uv+distortion);
                rgb.r=scene(uv+distortion*1.075).r;
                rgb.b=scene(uv+distortion*.925).b;
                if(min(base.r,base.b)-base.g>.75 || min(rgb.r,rgb.b)-rgb.g>.75)
                    return half4(.82,.925,1,saturate((light+.29*coverage)*opacity));
                float grey=dot(rgb,float3(.22,.71,.07));
                float3 ice=lerp(float3(.008,.022,.043),float3(.66,.81,.97),saturate(.23*grey+facet*.75));
                rgb=lerp(rgb,ice*.91+float3(.045,.051,.065)*nearPose,coverage);
                float3 glint=lerp(float3(.69,.88,1),float3(1,.96,.90),_Travel.y);
                return half4(rgb+glint*light,saturate(opacity));
            }
            ENDHLSL
        }
    }
}
