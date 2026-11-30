Shader "Borough/Tire contact" {
 SubShader { Tags {"Queue"="Transparent-10" "RenderType"="Transparent" "DisableBatching"="True"}
 Pass { Cull Front ZWrite Off ZTest Always Blend SrcAlpha OneMinusSrcAlpha
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #pragma multi_compile_instancing
 #include "UnityCG.cginc"
 UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
 struct vertex {float4 position:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID};
 struct varying {float4 pos:SV_POSITION; float4 screen:TEXCOORD0; float3 ray:TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID};
 varying vert(vertex v){
     varying o;
     UNITY_SETUP_INSTANCE_ID(v); UNITY_TRANSFER_INSTANCE_ID(v,o);
     o.pos=UnityObjectToClipPos(v.position);
     o.screen=ComputeScreenPos(o.pos);
     o.ray=mul(unity_ObjectToWorld,v.position).xyz-_WorldSpaceCameraPos;
     return o;
 }
 fixed4 frag(varying i):SV_Target {
     UNITY_SETUP_INSTANCE_ID(i);
     float depth=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture,UNITY_PROJ_COORD(i.screen)));
     float3 ground=_WorldSpaceCameraPos+i.ray*(depth/i.screen.w);
     float3 p=mul(unity_WorldToObject,float4(ground,1)).xyz;
     float2 offset=(abs(p.xz)-float2(.798,1.29))/float2(.30,.46);
     float footprint=saturate(1-dot(offset,offset));
     float height=(1-smoothstep(.11,.34,-p.y))*(1-smoothstep(.14,.24,p.y));
     float3 normal=cross(ddx(ground),ddy(ground));
     float floorFacing=smoothstep(.45,.82,abs(normal.y)*rsqrt(max(dot(normal,normal),1e-16)));
     return fixed4(.025,.023,.025,footprint*footprint*height*floorFacing*.52);
 }
 ENDCG } }
}
