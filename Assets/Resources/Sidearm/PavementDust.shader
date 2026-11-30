Shader "Borough/Pavement dust" {
 SubShader {Tags {"Queue"="Transparent" "RenderType"="Transparent"}
 Pass {Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 float _BDNight;
 struct app {float4 vertex:POSITION;float2 uv:TEXCOORD0;fixed4 color:COLOR;};
 struct varying {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;fixed4 color:COLOR;};
 varying vert(app v){varying o;o.pos=UnityObjectToClipPos(v.vertex);o.uv=v.uv*2-1;o.color=v.color;return o;}
 fixed4 frag(varying i):SV_Target{
     float2 p=i.uv;
     float edge=length(p)+.085*sin(p.x*9+p.y*4)*cos(p.y*7);
     return fixed4(i.color.rgb*lerp(1,.32,_BDNight),i.color.a*(1-smoothstep(.06,1,edge)));
 }
 ENDCG } } }
