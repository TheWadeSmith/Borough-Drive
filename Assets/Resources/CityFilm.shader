Shader "Hidden/Borough/CityFilm" {
 Properties { _MainTex("Scene",2D)="white"{} }
 SubShader { Cull Off ZWrite Off ZTest Always
 CGINCLUDE
 #include "UnityCG.cginc"
 #include "../Drive/MaritimeSky.cginc"
 sampler2D _MainTex,_LightBuffer,_BoundaryDistance;float4 _MainTex_TexelSize,_BlurAxis,_SunScreen,_Parameters,_Look;
 float _Fringing, _BDAirDensity;
 float4 _LandmarkMin[32],_LandmarkMax[32]; int _LandmarkCount;
 float4 _MapEdge, _MappedWater;
 float4 _Exits[6];int _ExitCount;
 float3 _ViewRight,_ViewUp,_ViewForward,_EyeWorld;
 UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
 float2 depthUV(float2 uv){
 #if UNITY_UV_STARTS_AT_TOP
 if(_MainTex_TexelSize.y<0)uv.y=1-uv.y;
 #endif
 return uv;
 }
 float depthAt(float2 uv){return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,depthUV(uv)));}
 float luma(float3 a){return dot(a,float3(.25,.63,.12));}
 float4 extract(v2f_img i):SV_Target {
    float3 c=tex2D(_MainTex,i.uv).rgb;
    float brightness=max(c.r,max(c.g,c.b));float threshold=lerp(.76,.64,_SunScreen.w);
    float peak=smoothstep(threshold,1.1,brightness);
    float sky=Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,depthUV(i.uv)));
    return float4(c*peak,smoothstep(.985,.999,sky));
 }
 float4 blur(v2f_img i):SV_Target {
    float2 d=_BlurAxis.xy*1.55;
    return tex2D(_MainTex,i.uv)*.28+(tex2D(_MainTex,i.uv+d*1.25)+tex2D(_MainTex,i.uv-d*1.25))*.24+(tex2D(_MainTex,i.uv+d*3.1)+tex2D(_MainTex,i.uv-d*3.1))*.12;
 }
 float occluder(float center,float sampleDepth){float dz=center-sampleDepth;return smoothstep(.06,.50,dz)*(1-smoothstep(.7,2.5,dz));}
 float4 composite(v2f_img i):SV_Target{
    float2 uv=i.uv,px=abs(_MainTex_TexelSize.xy);float3 c=tex2D(_MainTex,uv).rgb;
    if(_Fringing>.5){
        float2 radial=uv*2-1;
        float2 fringe=radial*dot(radial,radial)*px*(_Fringing==1?.60:1.30)*min(_Look.w,1.8);
        c.r=tex2D(_MainTex,saturate(uv+fringe)).r;c.b=tex2D(_MainTex,saturate(uv-fringe)).b;
    }
    float z=depthAt(uv);
    if(_Parameters.y>.5){
        // Keep cockpit, car and the immediate driving corridor in focus.
        float coc=smoothstep(_Look.x+8,_Look.x*2.30+20,z)*(_Parameters.y==1?1.30:2.80)*min(_Look.w,1.7);
        if(coc>.09){float3 sum=c;float wt=1;
            [unroll] for(int k=0;k<6;k++){
                float a=k*1.0472;float2 q=uv+px*float2(cos(a),sin(a))*coc;
                float d=depthAt(q);float w=saturate(1-abs(d-z)/max(5,z*.22));sum+=tex2D(_MainTex,q).rgb*w;wt+=w;
            }c=sum/wt;
        }
    }
    if(_Look.y>.5&&z>2.0&&z<65){
        float2 d=px*clamp(55/max(z,1),1.2,6)*min(_Look.w,1.5);
        float o=occluder(z,depthAt(uv+float2(d.x,0)))+occluder(z,depthAt(uv-float2(d.x,0)))+occluder(z,depthAt(uv+float2(0,d.y)))+occluder(z,depthAt(uv-float2(0,d.y)));
        c*=1-o*.039*saturate(1-z/70);
    }
    float4 light=tex2D(_LightBuffer,uv);
    c+=light.rgb*(_Parameters.w==1?.050:_Parameters.w==2?.12:0)*lerp(1,1.5,_SunScreen.w);
    if(_SunScreen.z>.1){
        float2 dir=_SunScreen.xy-uv;float ray=0;
        [unroll] for(int j=1;j<=12;j++){
            float t=j/13.0;float2 q=uv+dir*t*.92;
            float inside=step(.002,q.x)*step(q.x,.998)*step(.002,q.y)*step(q.y,.998);
            ray+=tex2D(_LightBuffer,saturate(q)).a*(1-t*.52)*inside;
        }
        float radial=exp(-dot(dir*float2(_Look.z,1),dir*float2(_Look.z,1))*2.9);
        float veil=(ray/12)*radial*(1-light.a*.83)*smoothstep(3,22,z);
        c+=float3(1,.78,.49)*veil*(_SunScreen.z==1?.14:.25);
    }
    if(abs(_MapEdge.w)>.5){
        float2 ndc=depthUV(uv)*2-1;
        float3 ray=_ViewForward+ndc.x*_ViewRight+ndc.y*_ViewUp;
        // Integrate towards the edge in view. A street parallel to a boundary stays clear.
        // Use the same daylight horizon for traffic, foliage and masonry. Leave the near block clear.
        float range=z*length(ray);
        float air=(1-exp2(-max(0,range-24)*_BDAirDensity))*smoothstep(24,58,range);
        float3 horizonTint=lerp(float3(.75,.79,.80),float3(.81,.84,.85),_BDMaritime);
        horizonTint+=pow(saturate(dot(normalize(ray),normalize(_BDSunDirection))),6)*float3(.07,.044,.014);
        float3 mist=lerp(horizonTint,float3(.103,.135,.185),_SunScreen.w);
        if(z<_ProjectionParams.z*.999) c=lerp(c,mist,air*lerp(.60,.32,_SunScreen.w));
        float2 exitDepth=(_MapEdge.xy-sign(ray.xz)*_EyeWorld.xz)/max(abs(ray.xz),.0001);
        float boundaryDepth=min(exitDepth.x,exitDepth.y);
        float remaining=boundaryDepth-z;
        if(_MapEdge.w>1.5){
            float2 projected=(_EyeWorld.xz+ray.xz*z)/(2*_MapEdge.xy)+.5;
            float distanceToEdge=tex2D(_BoundaryDistance,saturate(projected)).r*127.5;
            remaining=min(remaining,distanceToEdge/max(.75,length(ray.xz)));
        }
        float scenicHaze=0;
        if(remaining<_MapEdge.z&&_ExitCount>0){
            float2 crossing=_EyeWorld.xz+ray.xz*boundaryDepth;
            float extension=0;
            for(int e=0;e<_ExitCount;e++){
                float aperture=1-smoothstep(16,38,distance(crossing,_Exits[e].xy));
                float outward=dot(ray.xz,_Exits[e].zw);
                extension=max(extension,aperture*smoothstep(.15,.65,outward)*47/max(outward,.5));
            }
            scenicHaze=.32*smoothstep(-4,32,-remaining)*saturate(extension/25);
            remaining+=extension;
        }
        float edge=_MapEdge.w>0?max(scenicHaze,1-smoothstep(.8,_MapEdge.z,remaining)):0;
        if(edge>.0001){
            float3 dir=normalize(ray);
            float horizon=1-smoothstep(.025,.29,dir.y);
            float3 haze=mist;
            if(z>=_ProjectionParams.z*.999){
                c=lerp(c,haze,edge*horizon);
            }else{
                float3 distant=lerp(BoroughSky(dir),haze,horizon);
                float nearEnd=1-smoothstep(.3,4,remaining);
                // Outside the street backdrop, resolved geometry is a geographic skyline.
                float3 world=_EyeWorld+ray*z;
                float skyline=0;
                for(int site=0;site<_LandmarkCount;site++){
                    if((_LandmarkMin[site].w<.5||z-boundaryDepth>55)&&all(world>=_LandmarkMin[site].xyz)&&all(world<=_LandmarkMax[site].xyz)){
                        skyline=1;break;
                    }
                }
                float waterPixel=_MappedWater.x*(1-smoothstep(.2,.55,abs(_EyeWorld.y+ray.y*z-_MappedWater.y)));
                skyline=max(skyline,waterPixel);
                float extinction=lerp(1,clamp(z/13500,.14,.56),skyline);
                c=lerp(c,distant,edge*max(nearEnd,smoothstep(.8,12,z))*extinction);
            }
        }
    }
    if(_Parameters.x>.5){
        float y=luma(c),shadows=saturate(1-y*2);
        c=lerp(y.xxx,c,_Parameters.x==1?1.075:1.11);
        c=(c-.43)*1.035+.43;
        c+=shadows*float3(.005,.012,.020);
        c*=lerp(float3(1.018,1.004,.978),float3(1.054,1.013,.956),_Parameters.x-1);
        c-=max(c-.88,0)*.18;
    }
    float2 center=(uv-.5)*float2(1,.91);
    c*=1-smoothstep(.17,.52,dot(center,center))*(_Parameters.z==1?.13:_Parameters.z==2?.25:0);
    return float4(max(c,0),1);
 }
 ENDCG
 Pass { CGPROGRAM
 #pragma target 3.0
 #pragma vertex vert_img
 #pragma fragment extract
 ENDCG }
 Pass { CGPROGRAM
 #pragma target 3.0
 #pragma vertex vert_img
 #pragma fragment blur
 ENDCG }
 Pass { CGPROGRAM
 #pragma target 3.0
 #pragma vertex vert_img
 #pragma fragment composite
 ENDCG }
 } Fallback Off
}
