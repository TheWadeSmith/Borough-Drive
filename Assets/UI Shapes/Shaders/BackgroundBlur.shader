// Background blur (frosted glass) for UIShape - Built-in render pipeline.
// URP uses the separate BackgroundBlurURP.shader; UIShape.BackgroundBlurShader picks by
// active pipeline (two SubShaders in one shader + GrabPass crashes 2022.3 - see the cginc).
//
// Capture strategy: an UNNAMED GrabPass captures the screen fresh for every blur panel,
// including the 3D world, all UI drawn behind the panel - same-canvas elements included -
// and any blur panels drawn earlier this frame. That per-panel freshness is what makes
// overlapping blur panels compose correctly: a named (shared once-per-frame) grab would
// hand later panels a capture that predates the earlier ones. Each panel also needs its
// own material instance (see UIShapeRenderer) so UGUI never batches two panels into one
// draw, which would collapse their grabs into one stale capture.
Shader "UI Shapes/BackgroundBlur"
{
    Properties
    {
        // Every one of these is set per MATERIAL (the blur owns a private instance per panel, and a
        // soft mask above it pushes its clip shape on) - Material.SetFloat/SetVector drops any name
        // the shader does not declare as a property, so leaving them as bare uniforms means the
        // panel neither squircles its own corners nor clips to the mask (see UIShape.shader).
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

        // fresh capture of everything rendered behind THIS panel (unnamed = per panel)
        GrabPass { }

        Pass
        {
            Name "BlurCompose"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile __ UNITY_UI_CLIP_RECT
            // blur quality (tap count), enabled at runtime on the per-panel material - must be
            // multi_compile so build stripping keeps all three (no keyword = High/32)
            #pragma multi_compile_local __ UISHAPES_BLUR_TAPS16 UISHAPES_BLUR_TAPS8
            #include "BackgroundBlurShared.cginc"

            sampler2D _GrabTexture;

            v2f vert(appdata_t v) { return BlurVertCommon(v, 1.0); }
            // Zero texel size: the grab is always full screen resolution, so the fragment derives
            // it from the screen derivatives. _GrabTexture_TexelSize is NOT usable here (see the
            // note in BlurFragCommon). A GrabPass texture also has no mips, so the tap prefilter
            // is a no-op on Built-in and only the texel-corner snap applies.
            fixed4 frag(v2f IN) : SV_Target
            {
                return BlurFragCommon(IN, _GrabTexture, 0.0);
            }
            ENDCG
        }
    }
}
