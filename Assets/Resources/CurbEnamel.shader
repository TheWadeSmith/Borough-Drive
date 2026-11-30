Shader "Borough/Curb enamel" {
 SubShader {
 Tags { "RenderType"="Opaque" }
 CGPROGRAM
 #pragma surface surf Standard fullforwardshadows
 struct Input {float4 color:COLOR;};
 void surf(Input i,inout SurfaceOutputStandard o){o.Albedo=i.color.rgb;o.Smoothness=.24;o.Metallic=.13;}
 ENDCG
 }
 Fallback "Diffuse"
}
