Shader "Borough/MaritimeSky" {
 SubShader { Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" } Cull Off ZWrite Off
 Pass { CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 struct app {float4 vertex:POSITION;};struct outp {float4 pos:SV_POSITION;float3 dir:TEXCOORD0;};
 outp vert(app v){outp o;o.pos=UnityObjectToClipPos(v.vertex);o.dir=v.vertex.xyz;return o;}
 #include "../Drive/MaritimeSky.cginc"
 fixed4 frag(outp i):SV_Target{return float4(BoroughSky(normalize(i.dir)),1);}
 ENDCG } } Fallback Off
}

