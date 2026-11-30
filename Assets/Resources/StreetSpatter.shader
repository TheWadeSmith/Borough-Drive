Shader "Borough/Street Spatter" {
 Properties { _Splatter("HIVEMIND surface mask",2D)="white" {} _Airborne("Airborne",Float)=0 }
 SubShader {
  Tags { "Queue"="AlphaTest+15" "RenderType"="TransparentCutout" }
  Pass {
   Tags { "LightMode"="ForwardBase" }
   ZWrite Off Cull Off Offset -1,-2
   CGPROGRAM
   #pragma target 3.0
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
   #include "UnityCG.cginc"
   #include "AutoLight.cginc"
   #include "../Drive/NightLighting.cginc"
   float _Airborne; sampler2D _Splatter;
   struct app { float4 vertex:POSITION; float2 uv:TEXCOORD0; float2 mark:TEXCOORD1; };
   struct vout { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; float2 mark:TEXCOORD1; float3 world:TEXCOORD2; SHADOW_COORDS(3) };
   vout vert(app v){
     vout o;o.pos=UnityObjectToClipPos(v.vertex);o.uv=v.uv*2-1;o.mark=v.mark;
     o.world=mul(unity_ObjectToWorld,v.vertex).xyz;TRANSFER_SHADOW(o);return o;
   }
   fixed4 frag(vout i):SV_Target{
     float age=max(0,_Time.y-i.mark.x);
     float drying=(_Airborne>.5)?0:smoothstep(8,85,age);
     float remain=(_Airborne>.5)?1:1-smoothstep(145,180,age);
     float angle=atan2(i.uv.y,i.uv.x),seed=i.mark.y*25;
     float radius=.55+.085*sin(angle*3+seed)+.055*sin(angle*7-seed)+.045*sin(angle*11+seed);
     radius+=.20*pow(saturate(cos(angle*5+seed)),9);
     if (_Airborne > .5) clip(radius-length(i.uv));
     else {
         float mask=tex2D(_Splatter,i.uv*.5+.5).r;
         clip(mask*remain-.075);
     }
     float3 pigment=lerp(float3(.56,.052,.049),float3(.29,.065,.055),drying);
     pigment*=lerp(.79,1.08,i.mark.y);
     float lit=SHADOW_ATTENUATION(i);
     return float4(pigment*(lerp(.65,1,lit)*lerp(1,.41,_BDNight)+BoroughLocalLight(i.world,float3(0,1,0))*.55),1);
   }
   ENDCG
  }
 }
}
