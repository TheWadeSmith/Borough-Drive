Shader "Borough/Regulatory sign" {
 Properties{_MainTex("Sign artwork",2D)="white"{}}
 SubShader{Tags{"Queue"="AlphaTest" "RenderType"="TransparentCutout"} Cull Off
 Pass{CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 sampler2D _MainTex;float4 _MainTex_ST;float _BDNight;
 struct vertexOut{float4 vertex:SV_POSITION;float2 uv:TEXCOORD0;};
 vertexOut vert(appdata_base v){vertexOut o;o.vertex=UnityObjectToClipPos(v.vertex);o.uv=TRANSFORM_TEX(v.texcoord,_MainTex);return o;}
 fixed4 frag(vertexOut i,float facing:VFACE):SV_Target{fixed4 c=tex2D(_MainTex,i.uv);clip(c.a-.45);return fixed4((facing>0?c.rgb:float3(.5,.52,.52))*lerp(1,.62,_BDNight),1);}
 ENDCG}}}
