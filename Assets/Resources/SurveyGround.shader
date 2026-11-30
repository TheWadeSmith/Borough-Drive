Shader "Borough/Survey ground" {
 Properties { _MainTex ("Aerial photograph", 2D) = "white" {} }
 SubShader {
 Tags {"RenderType"="Opaque"}
 CGPROGRAM
 #pragma surface surf Lambert
 sampler2D _MainTex;
 struct Input {float2 uv_MainTex;};
 void surf(Input i,inout SurfaceOutput o){o.Albedo=tex2D(_MainTex,i.uv_MainTex).rgb;o.Alpha=1;}
 ENDCG
 }
 Fallback "Diffuse"
}
