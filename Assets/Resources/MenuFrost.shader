Shader "Hidden/Borough/MenuFrost" {
 Properties { _MainTex ("Scene",2D)="white" {} }
 SubShader { Cull Off ZWrite Off ZTest Always
 CGINCLUDE
 #include "UnityCG.cginc"
 sampler2D _MainTex; float4 _MainTex_TexelSize, _Panel;
 half3 gaussian(float2 uv,float2 axis){
     half3 color=tex2D(_MainTex,uv).rgb*.227027;
     color+=.316216*(tex2D(_MainTex,uv+1.384615*axis).rgb+tex2D(_MainTex,uv-1.384615*axis).rgb);
     return color+.070270*(tex2D(_MainTex,uv+3.230769*axis).rgb+tex2D(_MainTex,uv-3.230769*axis).rgb);
 }
 half4 across(v2f_img i):SV_Target{
     return half4(gaussian(i.uv,float2(_MainTex_TexelSize.x,0)),1);
 }
 half4 finish(v2f_img i):SV_Target{
     half3 c=gaussian(i.uv,float2(0,_MainTex_TexelSize.y));
     float2 q=abs((i.uv-.5)*_Panel.xy)-(_Panel.xy*.5-_Panel.zz);
     float distance=length(max(q,0))+min(max(q.x,q.y),0)-_Panel.z;
     float aa=max(1,fwidth(distance));
     half luminance=dot(c,half3(.2126,.7152,.0722));
     half3 tint=lerp(half3(.023,.045,.109),half3(.034,.116,.209),saturate(i.uv.y*.8+i.uv.x*.2));
     half3 glass=tint+.34*lerp(luminance.xxx,saturate(c),.72)*half3(.71,.88,1);
     half rim=1-smoothstep(.15,2.1,abs(distance+1.15));
     return half4(lerp(glass,half3(.57,.77,.89),rim*.52),1-smoothstep(-aa*.55,aa*.55,distance));
 }
 ENDCG
 Pass {
 CGPROGRAM
 #pragma vertex vert_img
 #pragma fragment across
 ENDCG
 }
 Pass {
 CGPROGRAM
 #pragma vertex vert_img
 #pragma fragment finish
 ENDCG
 }
 }
}

