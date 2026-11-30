Shader "Borough/Enamel" {
 Properties { _CoatReflection("Clearcoat reflection",Range(0,1))=1 _BDNoseDent("Front impact deformation",Range(0,1))=0 _Color("Paint",Color)=(1,1,1,1) _Gloss("Gloss",Range(0,1))=.3 _Emit("Lamp emission",Range(0,1))=0 }
 SubShader { Tags { "RenderType"="Opaque" }
 Pass { Tags { "LightMode"="ForwardBase" }
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #pragma target 3.0
 #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
 #include "UnityCG.cginc"
 #include "AutoLight.cginc"
 #include "Lighting.cginc"
 #include "../Drive/NightLighting.cginc"
 struct app {float4 vertex:POSITION;float3 normal:NORMAL;};
 float4x4 _BDPanelToCar;int _BDMarkCount;float4 _BDMarks[8];samplerCUBE _BDStreetProbe;float _BDProbeWeight;
 struct vout {float4 pos:SV_POSITION;float3 p:TEXCOORD0;float3 n:TEXCOORD1;SHADOW_COORDS(2) float3 panel:TEXCOORD3;};
 fixed4 _Color;float _BDNoseDent,_CoatReflection;float _Gloss,_Emit,_BDNatural;
 vout vert(app v){vout o;
 float3 rest=mul(_BDPanelToCar,v.vertex).xyz;
 float fold=_BDNoseDent*smoothstep(.88,2.06,rest.z)*smoothstep(.35,.72,rest.y);
 v.vertex.xyz+=mul((float3x3)unity_WorldToObject,float3(0,fold*.12,0));
 o.pos=UnityObjectToClipPos(v.vertex);o.p=mul(unity_ObjectToWorld,v.vertex).xyz;o.n=UnityObjectToWorldNormal(v.normal);o.panel=mul(_BDPanelToCar,v.vertex).xyz;TRANSFER_SHADOW(o);return o;}
 float hashCell(float2 p){float3 q=frac(float3(p.xyx)*.1031);q+=dot(q,q.yzx+33.33);return frac((q.x+q.y)*q.z);}
 float spray(float2 uv,float density){
    float2 cell=floor(uv);
    float2 center=.27+.45*float2(hashCell(cell),hashCell(cell+7.8));
    float radius=lerp(.08,.40,hashCell(cell+16.2))*density;
    return 1-smoothstep(max(0,radius-.035),radius+.035,length((frac(uv)-center)*float2(1.12,.82)));
 }
 float coating(float3 p){
    float mask=0;
    for(int k=0;k<_BDMarkCount;k++){
        float3 d=(p-_BDMarks[k].xyz)*float3(1.38,1.82,1.04);
        float influence=1-smoothstep(.22,1.02,length(d));
        if(influence>.01){
            float2 uv=float2(p.x+p.y*.83,p.z+p.y*1.47)+_BDMarks[k].w;
            float core=1-smoothstep(.09,.32,length(d)+.06*sin(uv.x*63)*sin(uv.y*41));
            mask=max(mask,max(core,max(spray(uv*9,influence),spray(uv*27,influence*.75)))*influence);
        }
    }
    return mask;
 }
 fixed4 frag(vout i):SV_Target {float3 n=normalize(i.n),l=normalize(_WorldSpaceLightPos0.xyz),view=normalize(_WorldSpaceCameraPos-i.p);
 float3 c=_Color.rgb*lerp(float3(.65,.73,.78),float3(1.09,1.04,.94),saturate(dot(n,l)*.82+.30));
 float rim=pow(1-saturate(dot(n,view)),3);c+=_Gloss*(rim*float3(.15,.22,.24)+.34*pow(saturate(dot(n,normalize(view+l))),30));
 float shadow=SHADOW_ATTENUATION(i);
 c*=lerp(float3(.65,.73,.85),float3(1,1,1),shadow);
 if(_BDNatural>.5){
    float ndl=saturate(dot(n,l));
    float3 diffuse=lerp(float3(.44,.43,.42),float3(.72,.78,.83),n.y*.5+.5);
    c=_Color.rgb*(diffuse+.64*ndl*shadow*_LightColor0.rgb);
    float ndh=saturate(dot(n,normalize(view+l)));
    c+=_LightColor0.rgb*(_Gloss*.12*pow(ndh,14)+_Gloss*_Gloss*.85*pow(ndh,100))*shadow;
 }
 c*=lerp(float3(1,1,1),float3(.30,.36,.49),_BDNight);
 float3 reflection=texCUBElod(_BDStreetProbe,float4(reflect(-view,n),lerp(3.3,.9,_Gloss))).rgb;
 float weight=_BDProbeWeight*_CoatReflection*_Gloss*(.27+rim*.63);
 c=lerp(c,reflection,weight);
 c+=_Color.rgb*BoroughLocalLight(i.p,n)+_Color.rgb*_Emit;
 if(_BDMarkCount>0)c=lerp(c,float3(.37,.045,.047)*lerp(.57,1,shadow)*lerp(1,.48,_BDNight),coating(i.panel)*.94);
 return fixed4(c,1);}
 ENDCG
 } UsePass "Legacy Shaders/VertexLit/SHADOWCASTER" } FallBack "Diffuse"
}

