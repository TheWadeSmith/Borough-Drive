Shader "Borough/Pulse trail"{ SubShader{ Tags{"Queue"="Transparent" "RenderType"="Transparent"} Pass{Blend SrcAlpha One ZWrite Off Cull Off
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 struct v{float4 vertex:POSITION;float4 color:COLOR;};struct o{float4 p:SV_POSITION;float4 c:COLOR;};
 o vert(v i){o r;r.p=UnityObjectToClipPos(i.vertex);r.c=i.color;return r;}fixed4 frag(o i):SV_Target{return i.c;}
 ENDCG }}}
