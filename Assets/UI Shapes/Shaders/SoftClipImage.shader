// Standard UI Image shader plus an analytic rounded-rect soft clip. The clip shape arrives as
// global uniforms (_RoundedClipRect = center.xy + halfSize.zw, _RoundedClipRadii = TL TR BR BL),
// published by a UIShape with Soft Mask enabled. Because the shape is global, every Image and
// RawImage using this material shares it and keeps batching - no per-child material, no RenderTexture.
// Coordinates are the canvas-local space UGUI already bakes into each vertex (axis-aligned).
Shader "UI Shapes/SoftClipImage"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        // Declared, not just used as uniforms: the mask sets these per MATERIAL, and
        // Material.SetVector drops any name the shader does not declare (see UIShape.shader).
        [HideInInspector] _RoundedClipRect ("Clip Rect", Vector) = (0, 0, 0, 0)
        [HideInInspector] _RoundedClipRadii ("Clip Radii", Vector) = (0, 0, 0, 0)
        [HideInInspector] _RoundedClipStyle ("Clip Corner Style", Float) = 0
        [HideInInspector] _RoundedClipExponent ("Clip Squircle Exponent", Float) = 2
        [HideInInspector] _RoundedClipSkew ("Clip Skew", Vector) = (0, 0, 0, 0)
        [HideInInspector] _RoundedClipSoftness ("Clip Softness", Vector) = (0, 0, 0, 0)

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "SoftClipImage"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            fixed4 _TextureSampleAdd;
            float4 _ClipRect;
            float4 _MainTex_ST;

            #include "UIShapesCommon.cginc"

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPosition = v.vertex;
                OUT.vertex = UnityObjectToClipPos(OUT.worldPosition);
                OUT.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                OUT.color = v.color * _Color;
                return OUT;
            }

            fixed4 frag(v2f IN) : SV_Target
            {
                half4 color = (tex2D(_MainTex, IN.texcoord) + _TextureSampleAdd) * IN.color;

            #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
            #endif

                // analytic soft clip: one SDF eval, anti-aliased via fwidth, no texture/RT. Inverse-shear
                // into the mask's un-skewed frame and match its corner style (rounded or octagon).
                if (_RoundedClipRect.z > 0.0)
                {
                    float2 p = IN.worldPosition.xy - _RoundedClipRect.xy;
                    p.x -= _RoundedClipSkew.x * p.y;
                    p.y -= _RoundedClipSkew.y * p.x;
                    // A tapered mask is a trapezoid, so undoing the shear is not enough - the across-edge
                    // coordinate is also scaled by w, which varies along the shape. Same inverse as the main
                    // shader's DesignCoord, and skipped entirely when the mask is an ordinary sheared rect.
                    if (_RoundedClipSkew.z != 0.0)
                    {
                        bool clipHoriz = _RoundedClipSkew.w < 0.5;
                        float clipSlide = clipHoriz ? p.y : p.x;
                        float clipHalfU = max(clipHoriz ? _RoundedClipRect.z : _RoundedClipRect.w, 0.0001);
                        float clipW = 1.0 + _RoundedClipSkew.z * clipSlide / clipHalfU;
                        // guarded like DesignCoord: this runs on fragments OUTSIDE the mask rect too, where the
                        // denominator really can reach zero, and an unguarded divide there is a NaN seam
                        clipW = (clipW < 0.0 ? -1.0 : 1.0) * max(abs(clipW), 0.02);
                        if (clipHoriz) p.x /= clipW; else p.y /= clipW;
                    }
                    float4 radii = min(_RoundedClipRadii, min(_RoundedClipRect.z, _RoundedClipRect.w));
                    float d = ClipShapeSDF(p, _RoundedClipRect.zw, radii);
                    color.a *= min(saturate(0.5 - d / max(fwidth(d), 0.0001)),
                                   ClipSoftnessFade(p, _RoundedClipRect.zw));
                }

            #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001);
            #endif

                return color;
            }
            ENDCG
        }
    }
}