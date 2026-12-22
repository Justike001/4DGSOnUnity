Shader "SplatFX/DormTimeRibbon"
{
    Properties { _GlassAlpha("Glass",Float)=1 }
    SubShader
    {
        Tags { "Queue"="Overlay" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZTest Always ZWrite Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _Clock,_Pull;
            struct App {float4 p:POSITION; float2 uv:TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct V {float4 p:SV_POSITION;float2 uv:TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO};
            V vert(App v)
            {
                V o=(V)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.p=UnityObjectToClipPos(v.p);
                o.uv=v.uv;
                return o;
            }
            float stroke(float x,float r,float aa){return 1-smoothstep(r-aa,r+aa,abs(x));}
            half4 frag(V i):SV_Target
            {
                float2 p=(i.uv-.5)*float2(1.72,.29);
                float aa=max(.00019,.54*fwidth(p.y));
                float x=p.x;
                float a=abs(x);
                float open=_Clock.z;
                float pull=_Clock.y;
                float glow=exp2(-a*a*240);
                float taper=1-smoothstep(.07,.69,a/max(.01,open));
                float bow=.024*(1-exp2(-a*a*68))+.027*x*x;
                float y=p.y+bow+.035*pull*x*exp2(-x*x*24);
                float3 white=float3(.94,.98,1);
                float3 frost=float3(.26,.78,1);
                float3 ink=lerp(frost,white,.39+.61*smoothstep(-.015,.035,x));
                float shade=.68*exp2(-y*y*640)*taper+.79*exp2(-92*p.x*p.x-730*(p.y-.06)*(p.y-.06));
                float3 rgb=float3(.009,.017,.026)*shade;
                float alpha=saturate(shade);
                // Tick pitch is in seconds. At a grab the same instant sits
                // under the hand, and earlier times always remain to the left.
                float clock=_Clock.x+x*4.2;
                float cell=round(clock*10);
                float dx=abs(clock*10-cell)/42;
                float major=1-step(.01,abs(frac(cell*.1+.5)-.5));
                float halfSec=1-step(.01,abs(frac(cell*.2+.5)-.5));
                float h=.006+.005*halfSec+.010*major;
                float ticks=stroke(dx,.00087+.00032*major,aa)*stroke(y-h*.5-.003,h*.5,aa);
                float fade=(1-smoothstep(.34,.53,a))*taper;
                float original=stroke(x+_Pull.x/4.2,.001,aa)*stroke(y+.006,.005,aa)*smoothstep(.1,.28,abs(_Pull.x));
                float hair=stroke(y,.00104,aa);
                float twin=stroke(y+.003+.015*(1-glow),.00039,aa);
                float knot=stroke(x,.00143,aa)*stroke(y-.002,.022,aa);
                float bead=1-smoothstep(.004-aa,.004+aa,length(float2(x,y)));
                float strand=hair*taper*(.76+.22*glow)+twin*taper*.47;
                float graph=ticks*fade*(.68+.26*major+.16*halfSec)*(1-glow*.65);
                // Light tension travels away from the captured point. A
                // narrow, coloured section shows the distance already pulled.
                float covered=step(x*(x+_Pull.x/4.2),0)*smoothstep(.015,.08,abs(_Pull.x));
                float tension=sin(32*x-3*_Pull.x)*pull*exp2(-13*a*a);
                float filament=stroke(y+.007+.014*tension,.0009,aa)*fade;
                rgb+=frost*(filament*.33+covered*exp2(-4200*y*y)*.23)*fade;
                ink=lerp(ink,float3(.36,.92,1),covered);
                float signal=max(knot,bead);
                float w=saturate(strand+graph+original*taper*.83);
                rgb=lerp(rgb,ink,w);
                rgb+=frost*(.094+.26*abs(pull))*glow*exp2(-y*y*4100);
                rgb=lerp(rgb,white,signal);
                alpha=max(alpha,max(signal,w));
                // A tiny split chevron moves with the scrub direction.
                float2 q=float2((a-.094)*sign(x)*sign(pull),p.y-.062);
                float chevron=stroke(q.x+.71*abs(q.y),.001,aa)*stroke(q.y,.0063,aa);
                chevron*=smoothstep(.09,.61,pull*sign(x));
                rgb+=chevron*white;
                alpha=max(alpha,chevron);
                return half4(rgb,alpha)*open;
            }
            ENDHLSL
        }
    }
}
