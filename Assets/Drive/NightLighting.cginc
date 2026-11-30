#ifndef BOROUGH_LIGHTING
#define BOROUGH_LIGHTING
float _BDNight;
sampler2D _BDLampGrid, _BDBulbs;
float4 _BDLampGridRect;
float4 _BDHeadPos[4];
float4 _BDHeadDir[4];
float3 BoroughLocalLight(float3 p,float3 n)
{
    float3 light=0;
    if (_BDNight>.5) {
        float2 uv=(p.xz-_BDLampGridRect.xy)*_BDLampGridRect.zw;
        float4 indices=round(tex2Dlod(_BDLampGrid,float4(uv,0,0))*255);
        [unroll] for(int k=0;k<4;k++){
            float4 lamp=tex2Dlod(_BDBulbs,float4((indices[k]+.5)/256,.5,0,0));
            float3 d=lamp.xyz-p;
            float r=length(d);float fall=saturate(1-r/19);
            float down=saturate(d.y/max(r,.01)*1.6);
            light+=float3(1.0,.71,.38)*lamp.w*fall*fall*down*(.2+.8*saturate(dot(n,d/max(r,.01))))*2.4;
        }
    }
    [unroll] for(int j=0;j<4;j++){
        float3 delta=p-_BDHeadPos[j].xyz;float d=length(delta);
        float3 ray=delta/max(d,.01);float beam=smoothstep(.895,.979,dot(ray,_BDHeadDir[j].xyz));
        float decay=saturate(1-d/60);
        light+=_BDHeadPos[j].w*float3(1,.93,.76)*beam*decay*decay*(.42+.58*saturate(dot(n,-ray)))*lerp(.22,1.25,_BDNight);
    }
    return light;
}
#endif
