#ifndef BOROUGH_DAMP_STREET_LIGHTING
#define BOROUGH_DAMP_STREET_LIGHTING

int _BDShopCount;
float4 _BDShopPos[6], _BDShopShape[6];
sampler2D _BDCoverHeight;
float4 _BDCoverRect;

float BoroughStreetExposure(float3 p)
{
    float exposure = 1;
    UNITY_BRANCH if (_BDCoverRect.w > .5)
    {
        float2 uv = (p.xz - _BDCoverRect.xy) * _BDCoverRect.z;
        if (all(uv >= 0) && all(uv < 1))
        {
            float soffit = tex2Dlod(_BDCoverHeight, float4(uv, 0, 0)).r;
            exposure = 1 - smoothstep(.35, .80, soffit - p.y);
        }
    }
    return exposure;
}

float3 BoroughShopTint(float warmth)
{
    return lerp(float3(.86, .92, 1), float3(1, .75, .49), warmth);
}

// The panes are small area emitters. Yaw gates spill to the street side of
// the aperture, and their width reduces falloff directly beneath the display.
float3 BoroughShopSpill(float3 p, float3 normal)
{
    float night = smoothstep(.10, .75, _BDNight);
    float3 spill = 0;
    UNITY_BRANCH if (_BDShopCount > 0 && night > 0)
    {
        [loop] for (int k = 0; k < min(_BDShopCount, 6); k++)
        {
            float4 source = _BDShopPos[k];
            float4 shape = _BDShopShape[k];
            float3 gap = p - source.xyz;
            float front = dot(gap.xz, shape.xy);
            float across = abs(dot(gap.xz, float2(-shape.y, shape.x)));
            float fall = saturate(1 - length(float2(max(0, across - source.w * .7), front)) / 9);
            float aim = smoothstep(-.42, .70, front);
            float incidence = saturate(dot(normal, -gap * rsqrt(max(dot(gap,gap), .06))));
            spill += BoroughShopTint(shape.w) * shape.z * aim * fall * fall * saturate(1 - abs(gap.y) / 5)
                * (.32 + .68 * incidence);
        }
    }
    return min(spill, 1.0) * night * .92;
}

float3 BoroughDampHighlights(float3 p, float3 normal, float3 view, float wet, float roughness)
{
    float night = smoothstep(.16, .88, _BDNight);
    float3 reflected = reflect(-view, normal);
    float grazing = 1 - saturate(dot(normal, view));
    float shine = 0;
    float3 shop = 0;
    [unroll] for (int j = 0; j < 4; j++)
    {
        UNITY_BRANCH if (_BDHeadPos[j].w > .001)
        {
            float3 delta = p - _BDHeadPos[j].xyz;
            float lengthSq = max(dot(delta, delta), .04);
            float3 ray = delta * rsqrt(lengthSq);
            float beam = smoothstep(.897, .979, dot(ray, _BDHeadDir[j].xyz));
            float fall = saturate(1 - sqrt(lengthSq) / 53);
            float spot = pow(saturate(dot(reflected, -ray)), lerp(30, 10, roughness));
            // Wide-angle scatter remains visible inside the lit footprint
            // when viewing from behind the emitting car.
            float scatter = grazing * grazing * .34;
            shine += _BDHeadPos[j].w * beam * fall * fall * (2.4 * spot + scatter);
        }
    }
    [loop] for (int k = 0; k < min(_BDShopCount, 6); k++)
    {
        float4 source = _BDShopPos[k];
        float4 shape = _BDShopShape[k];
        float2 tangent = float2(-shape.y, shape.x);
        float3 gap = p - source.xyz;
        float front = dot(gap.xz, shape.xy);
        float along = clamp(dot(gap.xz, tangent), -source.w, source.w);
        float3 toward = -gap + float3(tangent.x * along, 0, tangent.y * along);
        float distanceSq = max(dot(toward, toward), .06);
        float fall = saturate(1 - sqrt(distanceSq) / 15);
        float angle = saturate(dot(reflected, toward * rsqrt(distanceSq)));
        shop += BoroughShopTint(shape.w) * shape.z * smoothstep(-.22, .90, front) * fall * fall
            * pow(angle, lerp(21, 7, roughness));
    }
    return wet * night * (float3(1, .94, .81) * min(shine, 1.25)
        + min(shop, .85));
}

#endif
