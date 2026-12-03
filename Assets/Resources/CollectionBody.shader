Shader "Borough/Collection body" {
 Properties { _Paintable("Paint mask",Float)=0 _BaseColor("Source color",Color)=(1,1,1,1)  _MainTex("Body atlas",2D)="white"{} _Glazing("Glass mask",2D)="black"{} _Tires("Tires",2D)="white"{} _Lamps("Lamp atlas",2D)="black"{} _BDLampZones("Lens depth gates",Vector)=(0,0,0,0)
 _BDBrakeTurn("Driving light state",Vector)=(0,0,0,0) _BDReverse("Reverse lens state",Float)=0 _BodyTint("Paint",Color)=(1,1,1,1) _Dents("Panel damage",Vector)=(0,0,0,0) _Flats("Flat tires",Vector)=(0,0,0,0) }
 SubShader { Tags {"RenderType"="Opaque" "DisableBatching"="True"}
 CGINCLUDE
 #include "UnityCG.cginc"
 float4 _Dents,_Flats,_BDSteering;float _RestLength;
 struct app{float4 vertex:POSITION;float3 normal:NORMAL;float2 uv:TEXCOORD0;float3 rest:TEXCOORD1;fixed4 color:COLOR;};
 float3 crush(float3 p){
   float z=p.z/(_RestLength>.01?_RestLength:1);
   float side=(p.x<0?_Dents.z:_Dents.w)*smoothstep(.46,.85,abs(p.x))*(1-smoothstep(1.10,2.18,abs(z)));
   return float3(smoothstep(.84,2.05,z)*_Dents.x,smoothstep(.98,2.05,-z)*_Dents.y,side)*(1-smoothstep(1.15,1.9,p.y));
 }
 float3 ApplyVehicleWear(inout app v){
 if(v.color.r>.5 && _BDSteering.w!=0){
   float s,c;sincos(_BDSteering.w,s,c);
   float3 axis=normalize(float3(0,-.2,1));
   float3 d=v.vertex.xyz-_BDSteering.xyz;
   v.vertex.xyz=_BDSteering.xyz+d*c+cross(axis,d)*s+axis*dot(axis,d)*(1-c);
   v.normal=v.normal*c+cross(axis,v.normal)*s+axis*dot(axis,v.normal)*(1-c);
 }
 float3 d=crush(v.rest)*v.color.b;
 v.vertex.z+=(d.y*.34-d.x*.36);
 v.vertex.y+=d.x*(.13+.055*cos(v.rest.x*6))-d.y*.09+d.z*.035;
 v.vertex.x-=sign(v.rest.x)*(d.z*.23+(d.x+d.y)*.07);
 float wheelFlat=v.rest.z>0?(v.rest.x<0?_Flats.x:_Flats.y):(v.rest.x<0?_Flats.z:_Flats.w);
 float flatten=wheelFlat*(1-v.color.b);
 float axle=sign(v.rest.z)*1.29*(_RestLength>.01?_RestLength:1);
 float2 radial=v.rest.yz-float2(.335,axle);
 float radius=max(length(radial),.001);
 float3 worldRadial=mul((float3x3)unity_ObjectToWorld,float3(0,radial));
 float bottom=saturate(-worldRadial.y/max(length(worldRadial),.001));
 float rubber=saturate((radius-.185)/.15)*flatten;
 v.vertex.yz-=radial/radius*lerp(.024,.103,bottom*bottom)*rubber;
 v.vertex.x+=sign(v.rest.x)*.024*bottom*rubber;
 if(_RestLength>.01)v.vertex.y-=.10*flatten;
 return d;}
 ENDCG
 Pass { Tags {"LightMode"="ForwardBase"} Cull Off
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #pragma target 3.0
 #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
 #include "Lighting.cginc"
 #include "AutoLight.cginc"
 #include "../Drive/NightLighting.cginc"
 sampler2D _MainTex,_Tires,_Lamps,_Glazing; samplerCUBE _BDStreetProbe, _BDVehicleStreet; float4 _BDVehicleStreetOrigin;
 float _BDWrecked,_BDReverse;float _Paintable;float4 _BaseColor,_BodyTint,_BDBrakeTurn,_BDLampZones;float _BDProbeWeight;
 int _BDMarkCount;float4 _BDMarks[8];
 struct vout{float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float3 n:TEXCOORD1;float3 p:TEXCOORD2;float3 panel:TEXCOORD3;fixed4 flags:COLOR;SHADOW_COORDS(4)};
 vout vert(app v){vout o;
 float3 d=ApplyVehicleWear(v);
 o.pos=UnityObjectToClipPos(v.vertex);o.uv=v.uv;o.n=UnityObjectToWorldNormal(v.normal);
 o.p=mul(unity_ObjectToWorld,v.vertex).xyz;o.panel=v.rest;o.flags=v.color;
 o.flags.a=max(d.x,max(d.y,d.z));TRANSFER_SHADOW(o);return o;}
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

 fixed4 frag(vout i):SV_Target{
 float3 n=normalize(i.n),view=normalize(_WorldSpaceCameraPos-i.p);
 float4 tex=tex2D(_MainTex,i.uv);
 // The supplier atlas stores repaint coverage in alpha. Grilles, rims, seats
 // and lamp lenses retain their own RGB even when the body color changes.
 float body=saturate(i.flags.b)*(1-saturate(i.flags.g));
 float paint=tex.a*_Paintable*body;
 // The fixed police livery has no repaint channel. Its exterior retains its markings.
 float fixedFinish=(1-_Paintable)*body*smoothstep(.12,.52,max(tex.r,max(tex.g,tex.b)));
 float clearcoat=max(paint,fixedFinish*.84);
 float3 base=tex.rgb*lerp(float3(1,1,1),_BodyTint.rgb,paint);
 // Scorched paint stays with the wreck until repair, including distant traffic meshes.
 if(_BDWrecked>.5){
    float2 uv=(i.panel.xz+i.panel.y*float2(.61,.42))*2.3;
    float2 cell=floor(uv),blend=smoothstep(0,1,frac(uv));
    float ash=lerp(lerp(hashCell(cell),hashCell(cell+float2(1,0)),blend.x),
                   lerp(hashCell(cell+float2(0,1)),hashCell(cell+1),blend.x),blend.y);
    float soot=saturate(.50+.22*i.panel.z+.42*ash);
    base=lerp(base,base*.12+float3(.045,.031,.025),soot);
 }
 // Green vertex flags mark the unpainted underside of a folded exterior panel.
 if(i.flags.g>.5){
    float rib=smoothstep(.72,.95,abs(sin(i.panel.x*9+i.panel.z*4)));
    base=lerp(float3(.13,.145,.15),float3(.23,.24,.235),rib);
 }
 float windows=0;

 float wear=i.flags.a;
 if(wear>.32){
    float2 abrasionUV=float2(i.panel.z+i.panel.x*.73,i.panel.y);
    float grain=spray(abrasionUV*float2(3,23),.96)*.62+spray(abrasionUV*float2(6,46),.7)*.38;
    float scuff=smoothstep(.32,.83,wear)*grain*(1-windows);
    base=lerp(base,float3(.26,.27,.27),scuff*.61);
 }
 float axleZ=abs(i.panel.z)/(_RestLength>.01?_RestLength:1);
 float wheelDistance=length(float2(axleZ-1.29,i.panel.y-.335));
 float arch=(1-smoothstep(.33,.55,wheelDistance))*smoothstep(.48,.74,abs(i.panel.x));
 base*=1-.40*arch*i.flags.b*(1-windows);
 float shadow=SHADOW_ATTENUATION(i);
 float3 lit=base*(lerp(.64,.80,n.y*.5+.5)+.56*saturate(dot(n,normalize(_WorldSpaceLightPos0.xyz)))*shadow*_LightColor0.rgb);
 lit*=lerp(float3(1,1,1),float3(.36,.42,.57),_BDNight);
 // One shared street panorama supplies nearby cars. Project onto a local box
 // so reflected windows travel over the paint as a car moves down the street.
 float3 ray=reflect(-view,n);
 float3 delta=i.p-_BDVehicleStreetOrigin.xyz;
 float localWeight=_BDVehicleStreetOrigin.w*(1-smoothstep(10,27,length(delta)));
 float3 extent=float3(15,12,15);
 float3 safeRay=lerp(-1,1,step(0,ray))*max(abs(ray),.001);
 float3 hit=(sign(safeRay)*extent-clamp(delta,-extent+.01,extent-.01))/safeRay;
 float3 projected=delta+ray*min(hit.x,min(hit.y,hit.z));
 float clean=(1-saturate(_BDWrecked))*(1-saturate(i.flags.g))*(1-.78*wear);
 float neutral=saturate(1-3*(max(tex.r,max(tex.g,tex.b))-min(tex.r,min(tex.g,tex.b))));
 float brightMetal=neutral*smoothstep(.43,.84,dot(tex.rgb,float3(.21,.72,.07)))*(1-clearcoat);
 float polish=max(clearcoat,brightMetal*.44)*clean;
 float mip=lerp(3.5,1.0,polish);
 float3 farStreet=texCUBElod(_BDStreetProbe,float4(ray,mip)).rgb;
 float3 nearStreet=texCUBElod(_BDVehicleStreet,float4(projected,mip)).rgb;
 float3 environment=lerp(farStreet*_BDProbeWeight,nearStreet,localWeight);
 float grazing=pow(1-saturate(dot(n,view)),4);
 float strength=polish*(.22+.46*grazing);
 lit=lit*(1-strength*.68)+environment*strength;
 float3 halfVector=normalize(view+normalize(_WorldSpaceLightPos0.xyz));
 float sunGloss=pow(saturate(dot(n,halfVector)),104)*saturate(dot(n,normalize(_WorldSpaceLightPos0.xyz))*5);
 lit+=_LightColor0.rgb*sunGloss*polish*shadow*(1-_BDNight)*.64;
 if(_BDLampZones.w>.5&&_BDWrecked<.5&&dot(abs(_BDBrakeTurn),float4(1,1,1,1))+_BDReverse>0){
    float4 lens=tex2D(_Lamps,i.uv);
    float front=step(_BDLampZones.x,i.panel.z);
    float rear=step(i.panel.z,_BDLampZones.y);
    float signal=i.panel.x<0?_BDBrakeTurn.y:_BDBrakeTurn.z;
    float flash=max(0,signal);
    float runningTail=_BDBrakeTurn.w*.51;
    float tail=max(runningTail,_BDBrakeTurn.x*1.22);
    if(signal!=0&&_BDLampZones.z<.5&&abs(i.panel.x)>.35)
       tail=max(runningTail,flash*1.22);
    lit+=lens.r*front*_BDBrakeTurn.w*float3(1,.93,.78);
    lit+=lens.g*rear*tail*float3(1,.075,.035);
    lit+=lens.b*max(front,rear)*flash*float3(1,.51,.07);
    lit+=lens.a*rear*_BDReverse*float3(.95,.96,1);
 }
 lit+=base*BoroughLocalLight(i.p,n);
 if(_BDMarkCount>0)lit=lerp(lit,float3(.34,.035,.04)*lerp(.55,1,shadow),coating(i.panel)*.92);
 return fixed4(lit,1);}
 ENDCG }
 Pass { Name "ShadowCaster" Tags {"LightMode"="ShadowCaster"} Cull Off ZWrite On ZTest LEqual
 CGPROGRAM
 #pragma vertex shadowVert
 #pragma fragment shadowFrag
 #pragma target 3.0
 #pragma multi_compile_shadowcaster
 struct shadowOutput {V2F_SHADOW_CASTER;};
 shadowOutput shadowVert(app v){
     ApplyVehicleWear(v);
     shadowOutput o;TRANSFER_SHADOW_CASTER_NORMALOFFSET(o);return o;
 }
 float4 shadowFrag(shadowOutput i):SV_Target{SHADOW_CASTER_FRAGMENT(i)}
 ENDCG } } Fallback "Diffuse"
}
