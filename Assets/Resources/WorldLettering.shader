Shader "Borough/World lettering" {
    Properties { _MainTex ("Font atlas", 2D) = "white" {} }
    SubShader {
        Tags {"Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True"}
        Pass {
            ZTest LEqual ZWrite Off Cull Back
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct Input {float4 pos:POSITION;float2 uv:TEXCOORD0;fixed4 color:COLOR;};
            struct Output {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;fixed4 color:COLOR;};
            sampler2D _MainTex;
            Output vert(Input v){
                Output o;o.pos=UnityObjectToClipPos(v.pos);o.uv=v.uv;o.color=v.color;return o;
            }
            fixed4 frag(Output i):SV_Target{
                return fixed4(i.color.rgb,i.color.a*tex2D(_MainTex,i.uv).a);
            }
            ENDCG
        }
    }
}
