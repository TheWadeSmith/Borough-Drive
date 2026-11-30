Shader "Borough/PrintedSign"
{
    Properties { _MainTex("Printed face",2D)="white" {} }
    SubShader {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Cull Back ZWrite On ZTest LEqual
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct app {float4 vertex:POSITION;float2 uv:TEXCOORD0;float3 normal:NORMAL;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct output {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float3 world:TEXCOORD1;float tone:TEXCOORD2;};
            sampler2D _MainTex;float _BDNight;
            output vert(app v){
                UNITY_SETUP_INSTANCE_ID(v);
                output o;o.pos=UnityObjectToClipPos(v.vertex);o.uv=v.uv;
                o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
                o.tone=.89+.11*saturate(dot(UnityObjectToWorldNormal(v.normal),normalize(float3(.5,.7,-.3))));
                return o;
            }
            fixed4 frag(output i):SV_Target {
                fixed4 print=tex2D(_MainTex,i.uv);
                clip(print.a-.35);
                float3 col=print.rgb*i.tone*lerp(float3(1,1,1),float3(.38,.43,.50),_BDNight);
                return fixed4(col,1);
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
