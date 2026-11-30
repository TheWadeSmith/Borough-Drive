Shader "Borough/Storefront glass" {
    SubShader {
        Tags {"Queue"="Transparent" "RenderType"="Transparent"}
        Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            samplerCUBE _BDStreetProbe;
            float _BDProbeWeight, _BDNight;
            struct Varyings { float4 pos:SV_POSITION; float3 world:TEXCOORD0; float3 normal:TEXCOORD1; };
            Varyings vert(appdata_base v){
                Varyings o; o.pos=UnityObjectToClipPos(v.vertex);
                o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
                o.normal=UnityObjectToWorldNormal(v.normal); return o;
            }
            fixed4 frag(Varyings i):SV_Target {
                float3 view=normalize(_WorldSpaceCameraPos-i.world);
                float3 normal=normalize(i.normal);
                float edge=pow(1-abs(dot(view,normal)),3);
                float3 sky=texCUBE(_BDStreetProbe,reflect(-view,normal)).rgb;
                float3 pane=lerp(float3(.43,.58,.62),sky,saturate(_BDProbeWeight)*.78);
                return fixed4(pane*lerp(1,.33,_BDNight),.13+.48*edge);
            }
            ENDCG
        }
    }
}
