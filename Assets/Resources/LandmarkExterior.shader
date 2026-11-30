Shader "Borough/Landmark exterior" {
    Properties {
        _MainTex ("Exterior", 2D) = "white" {}
        _TowerGlass ("Faceted curtain wall", Float) = 0
        _TowerBase ("Tower base elevation", Float) = 0
        _Cutoff ("Cutout", Range(0,1)) = 0.4
    }
    SubShader {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" }
        Cull Off
        Pass {
            Name "EXTERIOR"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            #include "../Drive/MaritimeSky.cginc"
            
            struct Vertex { float4 vertex:POSITION; float3 normal:NORMAL; float2 uv:TEXCOORD0; fixed4 color:COLOR; };
            struct Varyings { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; float3 normal:TEXCOORD1; fixed4 color:COLOR; float3 world:TEXCOORD2; };
            sampler2D _MainTex;
            float _Cutoff, _TowerGlass, _TowerBase;
            Varyings vert(Vertex v) {
                Varyings o;
                o.pos=UnityObjectToClipPos(v.vertex);
                o.uv=v.uv;
                o.normal=UnityObjectToWorldNormal(v.normal);
                o.color=v.color;
                o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
                
                return o;
            }
            fixed4 frag(Varyings i, fixed facing:VFACE):SV_Target {
                fixed4 texel=tex2D(_MainTex,i.uv);
                clip(texel.a-_Cutoff);
                float3 n=normalize(i.normal)*(facing>=0?1:-1);
                float lit=saturate(dot(n,normalize(_BDSunDirection+float3(0,.001,0))));
                float3 light=lerp(float3(.48,.49,.50),float3(.66,.69,.73),saturate(n.y*.5+.5));
                light+=.29*lit;
                float3 color=texel.rgb*i.color.rgb*light*lerp(1,.43,_BDNight);
                if(_TowerGlass>.5){
                    float height=i.world.y-_TowerBase;
                    float pane=smoothstep(55,61,height)*(1-smoothstep(415,419,height));
                    float3 reflected=reflect(normalize(i.world-_WorldSpaceCameraPos),n);
                    float3 glazing=BoroughSky(reflected)*float3(.46,.69,.82);
                    color=lerp(color,glazing*(.50+.50*texel.rgb),pane*.82);
                }
                return fixed4(color,1);
            }
            ENDCG
        }

        // The camera depth texture feeds the street-boundary and atmospheric effects.
        // Sample the same alpha mask in this pass to preserve the tower lattice.
        Pass {
            Name "SHADOWCASTER"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"
            struct DepthOutput { V2F_SHADOW_CASTER; float2 uv:TEXCOORD1; };
            sampler2D _MainTex;
            float _Cutoff;
            DepthOutput vertDepth(appdata_base v) {
                DepthOutput o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv=v.texcoord.xy;
                return o;
            }
            float4 fragDepth(DepthOutput i):SV_Target {
                clip(tex2D(_MainTex,i.uv).a-_Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    FallBack Off
}
