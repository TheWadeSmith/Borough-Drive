Shader "Borough/Pistol surface" {
 Properties { _MainTex("Finish atlas",2D)="white"{} }
 SubShader { Tags {"RenderType"="Opaque"}
 CGPROGRAM
 #pragma surface surf Standard fullforwardshadows
 #pragma target 3.0
 sampler2D _MainTex;float _BDNight;
 struct Input {float2 uv_MainTex;};
 void surf(Input i,inout SurfaceOutputStandard o){
     float2 tile=floor(i.uv_MainTex*float2(4,2));
     float metal=(tile.y>0&&tile.x<1)||(tile.y>0&&tile.x>2)||(tile.y<1&&tile.x<1);
     o.Albedo=tex2D(_MainTex,i.uv_MainTex).rgb;
     o.Metallic=metal*.52;o.Smoothness=lerp(.27,.49,metal);
     o.Emission=o.Albedo*lerp(.10,.035,_BDNight);
 }
 ENDCG } Fallback "Diffuse"
}
