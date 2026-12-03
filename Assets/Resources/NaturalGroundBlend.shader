Shader "Borough/Natural ground blend"
{
    Properties {
        _Cover ("Natural cover weights", 2D) = "black" {}
        _Soil ("Soil", 2D) = "white" {}
        _Grass ("Grass", 2D) = "white" {}
        _Sand ("Sand", 2D) = "white" {}
        _SoilTint ("Soil tint", Color) = (1,1,1,1)
        _GrassTint ("Grass tint", Color) = (1,1,1,1)
        _SandTint ("Sand tint", Color) = (1,1,1,1)
        _InverseSize ("Inverse district size", Vector) = (1,1,0,0)
        _BaseLayer ("Mesh surface", Vector) = (1,0,0,0)
    }
    SubShader {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma surface surf Standard
        #pragma target 3.0
        sampler2D _Cover,_Soil,_Grass,_Sand;
        float4 _Soil_ST,_Grass_ST,_Sand_ST,_InverseSize,_BaseLayer;
        fixed4 _SoilTint,_GrassTint,_SandTint;
        struct Input { float3 worldPos; };
        void surf(Input IN,inout SurfaceOutputStandard o){
            float2 p=IN.worldPos.xz;
            float2 uv=p*_InverseSize.xy+.5;
            float3 w=tex2D(_Cover,uv).rgb;
            float sum=dot(w,float3(1,1,1));
            // A mesh retains its own finish outside the survey and beside hard surfaces.
            w=lerp(_BaseLayer.xyz,w/max(.0001,sum),smoothstep(.15,.75,sum)*step(0,min(uv.x,uv.y))*step(max(uv.x,uv.y),1));
            // Narrow lawns may be smaller than a blurred mask texel. Keep at
            // least the boundary mix on the lawn side, including distant mips.
            if (_BaseLayer.y>.5 && w.y<.5)
                w=lerp(_BaseLayer.xyz,w,.5/max(.5,1-w.y));
            fixed3 soil=tex2D(_Soil,p*_Soil_ST.xy+_Soil_ST.zw).rgb*_SoilTint.rgb;
            fixed3 grass=tex2D(_Grass,p*_Grass_ST.xy+_Grass_ST.zw).rgb*_GrassTint.rgb;
            fixed3 sand=tex2D(_Sand,p*_Sand_ST.xy+_Sand_ST.zw).rgb*_SandTint.rgb;
            o.Albedo=soil*w.x+grass*w.y+sand*w.z;
            o.Smoothness=.08;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
