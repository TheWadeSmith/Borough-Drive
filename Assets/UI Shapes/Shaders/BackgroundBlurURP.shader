// Background blur (frosted glass) for UIShape - URP and HDRP (both SRPs use this shader).
// The Built-in pipeline uses the separate BackgroundBlur.shader (GrabPass);
// UIShape.BackgroundBlurShader picks by active pipeline.
//
// SRPs have no GrabPass: this samples the global _UIShapesBackground texture published by
// UIShapesBackgroundBlurFeature (URP) or UIShapesBackgroundBlurCustomPass (HDRP) - one
// shared per-camera copy taken after post-processing, so overlapping panels all blur the
// same finished world image. UI drawn by the camera itself is not in the capture
// (documented SRP limitation vs Built-in).
Shader "UI Shapes/BackgroundBlurURP"
{
    Properties
    {
        // Set per MATERIAL (per-panel blur instance + the mask's clip shape); an undeclared name is
        // dropped by Material.SetFloat/SetVector and never reaches the GPU (see UIShape.shader).
        [HideInInspector] _SquircleExponent ("Squircle Exponent", Float) = 2
        [HideInInspector] _CoverOpacity ("Cover Opacity", Float) = 0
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
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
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
        ColorMask RGB

        Pass
        {
            Name "BlurComposeURP"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile __ UNITY_UI_CLIP_RECT
            // blur quality (tap count), enabled at runtime on the per-panel material - must be
            // multi_compile so build stripping keeps all three (no keyword = High/32)
            #pragma multi_compile_local __ UISHAPES_BLUR_TAPS16 UISHAPES_BLUR_TAPS8
            // blur filter (UIShape.backgroundBlurFilter), set on the same per-panel material: no
            // keyword = Stable. multi_compile for the same stripping reason as the quality line.
            #pragma multi_compile_local __ UISHAPES_BLUR_SMOOTH
            #include "BackgroundBlurShared.cginc"

            // per-camera background published by UIShapesBackgroundBlurFeature
            sampler2D _UIShapesBackground;
            // xy = uv per texel of the capture, published explicitly by the capture pass next to
            // the texture itself. It is NOT the engine's automatic _TexelSize - that one is not
            // dependable for a globally bound target, and the tap prefilter and corner snap both
            // break loudly on a wrong value. The capture is downscaled, so this cannot be derived
            // from screen derivatives the way the Built-in shader does.
            float4 _UIShapesBackgroundTexel;

            v2f vert(appdata_t v) { return BlurVertCommon(v, 0.0); }
            fixed4 frag(v2f IN) : SV_Target
            {
                return BlurFragCommon(IN, _UIShapesBackground, _UIShapesBackgroundTexel);
            }
            ENDCG
        }
    }
}
