Shader "SplatFX/UI/DormMemory"
{
    Properties
    {
        [PerRendererData] _MainTex ("Portrait", 2D) = "white" {}
        _Dissolve ("Release", Range(0,1)) = 0
        _Hover ("Focus", Float) = 0
        _Badge ("Playback cue", Float) = 0
        _GalleryStyle ("Neutral gallery frame", Float) = 0
        _Playing ("Playing", Float) = 0
        _Progress ("Progress", Float) = 0
        _Crop ("Crop", Vector) = (0,0,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "MemorySweep.hlsl"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct varyings
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            sampler2D _MainTex;
            float4 _Crop;
            float _Badge, _Dissolve, _Hover, _Playing, _Progress, _GalleryStyle;

            varyings vert(appdata v)
            {
                varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = ((v.uv-_Crop.xy)/_Crop.zw-.5)*float2(1.62,1.35)+.5;
                return o;
            }
            float mask(float d, float aa) { return 1-smoothstep(-aa,aa,d); }

            float4 frag(varyings i) : SV_Target
            {
                if (_Badge > .5)
                {
                    float2 offset = abs((i.uv-.5)/float2(1.62,1.35)*float2(5.9375,1));
                    offset.x = max(0,offset.x-2.46);
                    float radius = length(offset);
                    float edgeAA = max(fwidth(radius),.002);
                    return float4(lerp(float3(.009,.022,.031),float3(.61,.83,.87),
                                  .42*smoothstep(.44,.49,radius)),.83*mask(radius-.48,edgeAA))*i.color;
                }
                float2 uv = i.uv;
                float2 p = (uv-.5)*float2(1,1.778);
                float2 q = abs(p)-float2(.424,.813);
                float d = length(max(q,0)) + min(max(q.x,q.y),0) - .076;
                float aa = max(fwidth(d)*.70,.0012);
                float clock = _Time.y;
                float3 gold = float3(1,.71,.35), ice = float3(.42,.89,1);
                float3 rim = lerp(gold,ice,smoothstep(-.48,.48,p.x-p.y*.45));
                float shine = pow(.5+.5*cos(clock*1.9+p.y*4+p.x*3),6);
                float focus = _Hover + shine*.56;
                float face = mask(d,aa);
                float3 rgb = tex2D(_MainTex,_Crop.xy+saturate(uv)*_Crop.zw).rgb;
                float shade = (1-smoothstep(0,.17,uv.y))*.94 + smoothstep(.86,1,uv.y)*.52;
                rgb *= 1-shade;
                float a = face;
                if (d > 0 && _GalleryStyle < .5)
                {
                    // Halo, floating points and occasional four-point glints.
                    float2 grid = (p+float2(.025*sin(clock+p.y*4),-clock*.048))*7.0;
                    float2 cell = floor(grid);
                    float h = memoryHash(cell);
                    float2 delta = abs(frac(grid)-.5-.6*(float2(h,memoryHash(cell+7))-.5));
                    float sparkle = pow(.5+.5*sin(6.28*h+clock*(.9+h)),2);
                    float dotLight = exp(-dot(delta,delta)*235);
                    float star = exp(-min(delta.x,delta.y)*52-length(delta)*8)*step(.7,h);
                    float dust = (dotLight+star)*sparkle*(1-smoothstep(.06,.29,d));
                    a = saturate(a + dust + (.44+focus*.28)*exp(-19*d));
                    rgb = rim*(.88+dust);
                }
                float border = mask(abs(d+.004)-.005,aa);
                if (_GalleryStyle > .5)
                {
                    float3 glass = lerp(float3(.31,.34,.39),float3(.82,.88,.98),saturate(.33+shine*.43+_Hover*.27));
                    float rail = mask(abs(d-.005)-.009,aa);
                    a = max(face,rail*.9);
                    rgb = lerp(rgb,glass,rail);
                    gold = float3(.74,.84,1);
                }
                else
                {
                    rgb = lerp(rgb, rim*(1.18+focus),border);
                    a = max(a,border);
                    rgb += rim*exp(-abs(d)*42)*(.12+.19*focus);
                }

                // Frosted play control, then a single elapsed-time indicator.
                float2 b = (p-float2(0,-.08))/(1+.065*_Hover);
                float radius = length(b);
                float icon = 1-_Playing;
                rgb = lerp(rgb,float3(.015,.033,.042),.66*icon*mask(radius-.128,aa));
                rgb = lerp(rgb,1,icon*mask(abs(radius-.125)-.005,aa));
                float tri = max(-b.x-.031,abs(b.y)+.60*b.x-.036);
                rgb = lerp(rgb,1,icon*mask(tri-.004,aa));
                float track = mask(abs(p.y+.705)-.006,aa)*mask(abs(p.x)-.415,aa);
                rgb = lerp(rgb,1,track*_Playing*lerp(.25,1,step(p.x,(_Progress-.5)*.83)));
                if (_Dissolve > 0)
                {
                    float k = launchOrder(saturate(uv)) - _Dissolve;
                    a *= smoothstep(-.013,.01,k)*lerp(1,1-smoothstep(0,.25,_Dissolve),step(.01,d));
                    rgb += (gold+float3(.25,.20,.12)) * exp(-abs(k)*36)*1.7;
                }
                return float4(rgb,a)*i.color;
            }
            ENDCG
        }
    }
}
