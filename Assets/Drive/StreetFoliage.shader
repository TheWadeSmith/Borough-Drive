Shader "Borough/Street foliage" {
 Properties { _MainTex ("Leaf spray",2D)="white"{} _Cutoff("Cutout",Range(0,1))=.36 }
 SubShader {
 Tags {"Queue"="AlphaTest" "RenderType"="TransparentCutout"} Cull Off
 CGPROGRAM
 #pragma surface surf Lambert vertex:sway alphatest:_Cutoff addshadow noforwardadd
 #pragma target 3.0
 sampler2D _MainTex;float _BDNight;
 struct Input {float2 uv_MainTex;float4 color:COLOR;};
 void sway(inout appdata_full v){
    float3 w=mul(unity_ObjectToWorld,v.vertex).xyz;
    float gust=.052*sin(dot(w.xz,float2(.146,.083))+_Time.y*1.35)+.021*sin(w.z*.71+_Time.y*2.7);
    v.vertex.xz+=float2(gust,gust*.52)*v.texcoord.y*v.texcoord.y;
 }
 void surf(Input i,inout SurfaceOutput o){
    fixed4 leaf=tex2D(_MainTex,i.uv_MainTex);
    half edge=smoothstep(.15,.85,i.uv_MainTex.y);
    o.Albedo=leaf.rgb*float3(.91,.84,.80)*i.color.rgb*lerp(.90,1.01,edge)*lerp(1,.48,_BDNight);
    o.Emission=o.Albedo*lerp(.009,.022,edge)*(1-_BDNight);o.Alpha=leaf.a;
 }
 ENDCG
 }
 Fallback "Transparent/Cutout/VertexLit"
}

