// Procedural UI fill, shadow, glow and outline. Renders a rounded rect with per-corner radii
// analytically in the fragment shader, with no blur passes and no render textures.
// Shadow math based on Evan Wallace's "Fast Rounded Rectangle Shadows".
//
// Corner radii order throughout: x = top-left, y = top-right, z = bottom-right, w = bottom-left.
//
// Per-effect parameters arrive in vertex TexCoords ONLY, never the normal or tangent, so same-mode
// quads share a static material and batch. The canvas needs TexCoord1-3 in additionalShaderChannels.
//   uv0  xy: position relative to the rect center (SDF space), zw: rect half size. Under a taper
//            the slanted component carries u * w, not u; see DesignCoord.
//   uv1  corner radii (TL, TR, BR, BL). The squircle variant packs its squareness into x. Drop
//        shadow, inner shadow and mode 7 pack the Axis's x/y scale into y and z. A traced
//        quad carries the field's region instead, with that scale pair in x once it is >= 1.
//   uv2  x: packed code. Mode in the low 3 bits (0 drop shadow, 1 inner, 2 outline, 3 fill,
//           4 bevel, 6 glow, 7 fill with inner shadow merged; 5 is the Background Blur slot, which
//           has its own shader), then knockout, alpha factor, soft-clip flag, gradient angle,
//           progress origin, clockwise and method, corner style, skew axis and texture grayscale.
//           Unpack TOP FIELD FIRST, or a higher field leaks into a lower one.
//        y: sigma (outline: width, mode 3: sprite uMin)
//        z: spread (outline: softness, mode 3: sprite vMin)
//        w: intensity as x200 fixed point + progress amount * 2048. Mode 3 has no intensity of its
//           own, so its low field carries the skew shear tangent instead.
//   uv3  xy: shadow offset (outline: x = edge offset, mode 3: sprite uSize/vSize, glow: the
//            Axis's x/y scale)
//        zw: gradient end color, two 8-bit gamma-space channels per float (lo + hi * 256), with
//            the skew taper in the spare high bits. Peel the taper off before decoding the color.
//            A single color packs the start color twice, so the fragment lerp needs no branch.
//            Its alpha already carries any parent CanvasGroup's alpha, which the canvas applies
//            to the vertex color alone; the renderer folds the same factor in when it packs.
//
// Mode 3 is shared by two slots, Fill and Texture. Both are plain rounded-rect fills here, and
// differ only in which CanvasRenderer's _MainTex and vertex data they carry.
// The effect mode is also a multi_compile_local keyword, so the packed mode field is written for
// reference but the fragment stage no longer dispatches on it.
//
// Skew: the shared shear is baked into the vertex positions (affine, so uv0 interpolates exactly).
// When the two slanted edges DISAGREE the shape is a trapezoid, which is projective, and uv0 then
// carries u * w for the fragment to divide back out (DesignCoord).
//
// Progress (optional, off by default) is an analytic wipe that reveals a fraction of the shape,
// like Image.fillAmount. Amount 1 short-circuits, so untargeted slots cost one compare.
//
// Gradients blend in GAMMA space, like design tools and CSS, because linear-space blending lets
// the lighter color visually overpower. Both endpoints reach the fragment as gamma values and the
// fragment converts the blended result to linear. Mismatched endpoint spaces render a flat grey
// instead of a gradient, so keep the conversions exactly paired.
//
// Output is premultiplied alpha (Blend One OneMinusSrcAlpha). The Multiply material instead uses
// Blend Zero OneMinusSrcColor with _Multiply = 1.
Shader "UI Shapes/UIShape"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        [HideInInspector] _SrcBlend ("Src Blend", Float) = 1    // One (premultiplied alpha)
        [HideInInspector] _DstBlend ("Dst Blend", Float) = 10   // OneMinusSrcAlpha
        [HideInInspector] _SrcBlendA ("Src Blend Alpha", Float) = 1
        [HideInInspector] _DstBlendA ("Dst Blend Alpha", Float) = 10
        [HideInInspector] _Multiply ("Multiply Blend", Float) = 0
        [HideInInspector] _AlphaClip ("Alpha Clip Threshold", Float) = 0
        [HideInInspector] _EdgeSoftness ("Fill Edge Softness", Float) = 1

        // The soft mask's shape, pushed on by SoftClipContext. These MUST be declared as
        // properties even though the fragment could read them as plain uniforms: a soft mask sets
        // them per MATERIAL, and Material.SetVector silently drops any name the shader does not
        // declare, so the values never reach the GPU and the mask clips nothing.
        // Defaults are the inactive clip (_RoundedClipRect.z == 0 is the "no mask" gate).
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
        Blend [_SrcBlend] [_DstBlend], [_SrcBlendA] [_DstBlendA]
        ColorMask [_ColorMask]

        Pass
        {
            Name "UIShape"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile __ UNITY_UI_CLIP_RECT
            #pragma multi_compile __ UNITY_UI_ALPHACLIP

            // Mode-specialized variants: one static material per effect mode (see
            // UIShapeRenderer.GetSharedMaterial), so each variant compiles only its own effect's
            // math. A single uber-shader lets the worst-case path set the register allocation, and
            // therefore the GPU occupancy, for every fragment of every effect. Same-mode effects
            // still batch across shapes, so a canvas gains at most one draw call per mode in use.
            // multi_compile, NOT shader_feature: the keywords are enabled at runtime on
            // runtime-created materials, so build-time stripping must be prevented. SoftClipTMP
            // follows the same rule.
            // UISHAPES_MODE_FILLINNER is the fill with the inner shadow composited into it (see
            // UIShape.IsInnerShadowMerged): one quad, one anti-aliased edge. Two independently
            // blended layers cannot compose to a covered pixel, so the shadow has to live inside
            // the fill's fragment rather than sit on top of it in a quad of its own.
            #pragma multi_compile_local UISHAPES_MODE_FILL UISHAPES_MODE_SHADOW UISHAPES_MODE_INNER UISHAPES_MODE_OUTLINE UISHAPES_MODE_BEVEL UISHAPES_MODE_GLOW UISHAPES_MODE_FILLINNER UISHAPES_MODE_GLOWAXIS UISHAPES_MODE_SHADOWAXIS UISHAPES_MODE_INNERAXIS
            // An effect with an Axis: the plain effect plus the Axis math (UISHAPES_AXIS), as its own
            // mode so an effect without one compiles none of it. The merged fill + inner shadow always
            // carries it, because whether a shape merges must not depend on an animatable value.
            #if defined(UISHAPES_MODE_GLOWAXIS)
                #define UISHAPES_MODE_GLOW 1
                #define UISHAPES_AXIS 1
            #elif defined(UISHAPES_MODE_SHADOWAXIS)
                #define UISHAPES_MODE_SHADOW 1
                #define UISHAPES_AXIS 1
            #elif defined(UISHAPES_MODE_INNERAXIS)
                #define UISHAPES_MODE_INNER 1
                #define UISHAPES_AXIS 1
            #elif defined(UISHAPES_MODE_FILLINNER)
                #define UISHAPES_AXIS 1
            #endif
            // Skew axis, THREE states (see UIShape.skewCorrection):
            //   __              upright shapes, and every plain shear and non-uniform scale, since
            //                   the correction is opt-in. All skew and taper corrections compile
            //                   out and the output is bit-identical, because every correction
            //                   factor is exactly 1 there and a shear is delivered by the sheared
            //                   QUAD, not by the fragment.
            //   UISHAPES_TAPER  a trapezoid with the correction off. A taper is PROJECTIVE, so the
            //                   fragment still divides the width factor back out of uv0
            //                   (DesignCoord) and blurs the real trapezoid. That is geometry, not a
            //                   correction. Everything else runs the upright math.
            //   UISHAPES_SKEW   the correction is on: bands and gaussians are measured in CANVAS
            //                   space, so a stroke keeps a uniform thickness and a blur stays
            //                   circular all the way around a slanted shape. This is the expensive
            //                   variant; the whole max-of-lower-bounds corner construction lives
            //                   behind this keyword.
            #pragma multi_compile_local __ UISHAPES_SKEW UISHAPES_TAPER
            // Both non-upright variants need the projective coordinate recovery and the taper's
            // structural fixes (the analytic Jacobian, TaperShadow, the glow's apex cap); only
            // UISHAPES_SKEW compiles the correction math itself. So every block below that is
            // STRUCTURE is gated on UISHAPES_PROJECTIVE and every block that is CORRECTION stays on
            // UISHAPES_SKEW. The correction helpers reduce to the plain upright expressions under
            // #ifndef UISHAPES_SKEW, which is what makes the taper variant fall out of the existing
            // code instead of needing a third body.
            #if defined(UISHAPES_SKEW) || defined(UISHAPES_TAPER)
                #define UISHAPES_PROJECTIVE 1
            #endif
            // Corner style: Rounded, Octagonal and Sharp ride the packed style bit in uv2.x and
            // share one variant. The SQUIRCLE gets its own, for the same occupancy reason as the
            // modes above: its superellipse math would otherwise raise the register footprint of
            // the shader every other shape runs.
            #pragma multi_compile_local __ UISHAPES_SQUIRCLE

            // Effects that follow a sprite's own outline. The silhouette then comes from a signed
            // distance field of the sprite's alpha, bound as this quad's main texture, instead of
            // the analytic rounded-rect SDF. Its own variant so a shape that follows nothing
            // compiles none of it, and because uv1 changes meaning here (see below).
            #pragma multi_compile_local __ UISHAPES_TRACE_TEX

            // How many refinement passes the corner distance takes (see SquircleArc and the skew
            // branch of SkewCorrectedSDF). One pass puts the zero set exactly on the shape, which
            // is all a silhouette, an anti-aliased edge, a knockout and the inner shadow's mask
            // need. The second pass keeps level sets far from the shape parallel to it, which only
            // a WIDE BAND can see: the outline's stroke, the bevel's band, and the glow, whose
            // falloff reads the field a full radius out from the silhouette.
        #if defined(UISHAPES_MODE_OUTLINE) || defined(UISHAPES_MODE_BEVEL) || defined(UISHAPES_MODE_GLOW)
            #define UISHAPES_CORNER_PASSES 2
        #else
            #define UISHAPES_CORNER_PASSES 1
        #endif

            // Fast path for the refinement chain, on by default. Every direction handed to
            // SkewSupportBoundSP is already a unit vector, and on the circular-corner path the
            // support value of a unit direction is exactly 1 with gradient s, so the length and
            // the divide are waste. The squircle path is untouched: its support value is the dual
            // L-m norm, which is not 1 on a unit vector, so it keeps its pow chain.
            // INVARIANT: anything added to the chain must pass a UNIT direction, or set this to 0.
            // Set to 0 to restore the literal arithmetic.
            #define UISHAPES_SKEW_UNITDIR 1

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float4 texcoord0 : TEXCOORD0;
                float4 texcoord1 : TEXCOORD1;
                float4 texcoord2 : TEXCOORD2;
                float4 texcoord3 : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                fixed4 color2 : COLOR1;     // gradient end color (equals color for single color)
                float4 p : TEXCOORD0;       // xy: pos rel center, zw: rect half size
                float4 radii : TEXCOORD1;   // corner radii TL TR BR BL
                float4 params0 : TEXCOORD2; // sigma along y, sigma along x (or outline width), spread (or softness),
                                             // intensity (mode 3: the skew shear tangent instead - see vert)
                float4 params1 : TEXCOORD3; // offset xy (outline: edge offset in x), z: skew taper, w: skew axis
                float4 params2 : TEXCOORD4; // corner style (0 round/1 octagon; UISHAPES_SQUIRCLE: the
                                             // superellipse exponent instead, the style being implicit
                                             // in the variant), knockout (mode 3: texture grayscale
                                             // flag instead - see vert), alpha factor, soft-clip flag
                float4 worldPosition : TEXCOORD5; // xy: canvas position, zw: gradient direction
                float4 prog : TEXCOORD6;    // progress: x amount 0-1, y method (0 linear/1 radial), z origin 0-3, w clockwise
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex; // optional Texture-slot sprite; "white" (untinted) for every other slot
            // xy = 1/size, zw = size. Only the traced variant reads it, to turn a field value into
            // design units.
            float4 _MainTex_TexelSize;
            fixed4 _Color;
            float4 _ClipRect;
            float _Multiply;
            float _AlphaClip;
            float _EdgeSoftness;

            // set by the Canvas when "Vertex Color Always In Gamma Space" is enabled (Unity 6+);
            // absent/0 on 2022.3 and when the option is off, so the branch below is a no-op there
            uniform int _UIVertexColorAlwaysGammaSpace;

            #include "UIShapesCommon.cginc"

            // two 8-bit channels packed into one float by the renderer (lo + hi * 256)
            // The skew taper rides in the spare high bits of these two floats, so peel the TOP field
            // off first - the same rule the uv2.x code follows, and for the same reason: a higher
            // field left in place leaks straight into the one below it. Here that would corrupt the
            // gradient's end color, which is exactly where this asset's subtlest bugs have lived.
            float2 DecodeColorPair(float f)
            {
                f -= floor(f / 65536.0) * 65536.0;   // drop the taper bits
                float hi = floor(f / 256.0);
                return float2(f - hi * 256.0, hi) / 255.0;
            }

            // exact sRGB transfer functions (not UnityCG's polynomial approximations): the
            // gamma<->linear roundtrip must reproduce the engine's CPU-side conversion of
            // Color32 vertex colors bit for bit, or a single-color fill shows a faint
            // 1/255 step between its two gradient endpoints
            float3 SRGBToLinearExact(float3 c)
            {
                return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
            }

            float3 LinearToSRGBExact(float3 c)
            {
                return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1.0 / 2.4) - 0.055;
            }

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.vertex = UnityObjectToClipPos(v.vertex);
                // Both gradient endpoints travel to the fragment in GAMMA space and the lerp
                // runs there: gamma-space blending is what design tools and CSS do - blending
                // in linear makes the lighter color visually overpower the darker one.
                // The packed end color (uv3.zw) is authored gamma bytes. The start color
                // arrives as the vertex color: the engine converts it to linear in linear
                // projects, so convert it back - UNLESS the Canvas "Vertex Color Always In
                // Gamma Space" option is on, in which case the engine already left it gamma
                // (converting again would brighten it, making a solid color read as a gradient).
                // The fragment converts the blended result to linear. Alpha is never touched.
                OUT.color = v.color * _Color;
                float4 packedColor = float4(DecodeColorPair(v.texcoord3.z), DecodeColorPair(v.texcoord3.w));
            #ifndef UNITY_COLORSPACE_GAMMA
                if (_UIVertexColorAlwaysGammaSpace == 0)
                {
                    OUT.color.rgb = LinearToSRGBExact(OUT.color.rgb);
                    // That trip cost the start color precision: the canvas keeps a linear vertex
                    // color in EIGHT BITS, a coarse grid in the darks, while the packed pair
                    // arrives exact. Two ends of one color then differ and the fragment's lerp
                    // draws a ramp across the shape. Round the packed color onto the same grid,
                    // so both ends feed LinearToSRGBExact the same linear step. Keep this in
                    // float: half puts the darkest levels on the wrong side of a rounding step.
                    packedColor.rgb = floor(SRGBToLinearExact(packedColor.rgb) * 255.0 + 0.5) / 255.0;
                    packedColor.rgb = LinearToSRGBExact(packedColor.rgb);
                }
            #endif
                OUT.color2 = packedColor * _Color;
                OUT.p = v.texcoord0;
                OUT.radii = v.texcoord1;
            #ifdef UISHAPES_SQUIRCLE
            #ifndef UISHAPES_TRACE_TEX
                // The squircle's squareness has no room in the uv2.x code (that field is full), so it
                // rides the spare HIGH bits of the packed TL radius in uv1.x - the same convention the
                // skew taper uses in the packed colour floats, and peeled off TOP FIELD FIRST for the
                // same reason. Radius is quantized to 1/16 of a canvas unit, squareness to 128 steps.
                // MUST match UIShapeRenderer.PackSquircleRadii.
                float squarenessQ = floor(OUT.radii.x / 65536.0);
                OUT.radii.x = (OUT.radii.x - squarenessQ * 65536.0) / 16.0;
                float squareness = squarenessQ / 127.0;
            #else
                float squareness = 0.0; // a traced quad sends the field's region, never packed radii
            #endif
            #endif
                // The Axis as x and y scales, 1 wherever it is not packed. One of the two is always 1,
                // which is what lets the fragment recover both from the two sigmas alone.
                // MUST match UIShapeRenderer.PackRadiusScale.
                float2 radiusScale = float2(1.0, 1.0);
            #if defined(UISHAPES_AXIS) && !defined(UISHAPES_MODE_GLOW)
            #ifdef UISHAPES_TRACE_TEX
                // x + y * 128 in place of the field's uMin, which is always under 1. uMin is rebuilt
                // from the width, because the region is centred on the shape: MUST match
                // UIShape.ComputeTraceRect.
                if (OUT.radii.x >= 1.0)
                {
                    float scaleQY = floor(OUT.radii.x / 128.0);
                    radiusScale = 1.0 - float2(OUT.radii.x - scaleQY * 128.0, scaleQY) / 127.0;
                    OUT.radii.x = (1.0 - OUT.radii.z) * 0.5;
                }
            #else
                // (1 - scale) in the high bits of the TR and BR radii, which stay raw while it is 0
                float2 scaleQ = floor(OUT.radii.yz / 65536.0);
                OUT.radii.y = scaleQ.x > 0.0 ? (OUT.radii.y - scaleQ.x * 65536.0) / 16.0 : OUT.radii.y;
                OUT.radii.z = scaleQ.y > 0.0 ? (OUT.radii.z - scaleQ.y * 65536.0) / 16.0 : OUT.radii.z;
                radiusScale = 1.0 - scaleQ / 127.0;
            #endif
            #elif defined(UISHAPES_MODE_GLOWAXIS)
                radiusScale = v.texcoord3.xy; // the glow has no offset, so the scale travels raw there
            #endif
                // unpack uv2.x code, TOP FIELD FIRST so higher bits can never leak into a lower field:
                //   grayscale*4194304 + skewAxis*2097152 + cornerStyle*1048576 + method*524288
                //   + clockwise*262144 + origin*65536 + angleDeg*128 + softClip*64 + alphaFactor*32
                //   + (knockout+1)*8 + mode
                float code = v.texcoord2.x;
                float grayF = floor(code / 4194304.0); code -= grayF * 4194304.0;
                float axisF = floor(code / 2097152.0); code -= axisF * 2097152.0;
                float styleF = floor(code / 1048576.0); code -= styleF * 1048576.0;
                float methodF = floor(code / 524288.0); code -= methodF * 524288.0;
                float cwF = floor(code / 262144.0); code -= cwF * 262144.0;
                float originF = floor(code / 65536.0); code -= originF * 65536.0;
                float angleCode = floor(code / 128.0); code -= angleCode * 128.0;
                float clipF = floor(code / 64.0); code -= clipF * 64.0;
                float alphaF = floor(code / 32.0); code -= alphaF * 32.0;
                float knockF = floor(code / 8.0); code -= knockF * 8.0;
                // uv2.w = intensity (x200 fixed-point) in the low field + progress amount * 2048.
                // Mode 3 (`code` at this point) has no intensity of its own, so its low field instead
                // carries the skew shear tangent (quantized like the taper, signed around an exact
                // midpoint - see UIShapeRenderer.TanTextureHalfSteps) that the fragment stage uses to
                // reconstruct the canvas-space sample coordinate for the sprite (params0.w below). Fill
                // quads carry this too, harmlessly - they never bind a non-white _MainTex, so the
                // reconstructed coordinate only ever feeds a no-op sample.
                float packedW = v.texcoord2.w;
                float amountQ = floor(packedW / 2048.0);
                float lowField = packedW - amountQ * 2048.0;
                float fillFlag = step(2.5, code) * step(code, 3.5);
                float intensity = lowField / 200.0;
                float tanFill = (lowField - 1023.0) / 1023.0 * 5.67128182; // MaxSkewTan, tan(80 degrees)
                // x: the blur's sigma along the shape's y axis, y: along x (outline: width, mode 3:
                // sprite uMin). The fragment never reads the mode, so x is free for the second sigma.
                OUT.params0 = float4(v.texcoord2.y * radiusScale.y, v.texcoord2.y * radiusScale.x,
                    v.texcoord2.z, lerp(intensity, tanFill, fillFlag));
                // params1.zw held a raw copy of the packed end color, which nothing read (the vertex
                // stage decodes it into color2 above); it now carries the skew taper and axis.
                OUT.params1 = float4(v.texcoord3.xy,
                    DecodeTaper(v.texcoord3.z, v.texcoord3.w), axisF);
                // params2.y is knockout, which only the shadow and bevel variants read - so mode 3
                // borrows it for the texture grayscale flag, the same hijack the skew tangent makes
                // of uv2.w's low field above. Costs no interpolator and no extra vertex channel.
            #ifdef UISHAPES_SQUIRCLE
                // this variant IS the squircle, so params2.x carries the exponent instead of the style
                // flag (2 = the circular arc; MUST match UIShape.MinSquircleExponent /
                // MaxSquircleExponent on the CPU, which publishes the same number to the clip shaders)
                float styleOrExp = lerp(2.0, 8.0, squareness);
            #else
                float styleOrExp = styleF;
            #endif
                OUT.params2 = float4(styleOrExp, lerp(knockF - 1.0, grayF, fillFlag), alphaF, clipF); // x: corner style (0 round / 1 octagon)
                OUT.prog = float4(amountQ / 2047.0, methodF, originF, cwF);
                // gradient direction from the packed integer degrees (0-360 -> -180..180)
                float gs, gc;
                sincos((angleCode - 180.0) * 0.0174532925, gs, gc);
                OUT.worldPosition = float4(v.vertex.xy, gc, gs);
                return OUT;
            }

            float4 ClampRadii(float4 r, float2 halfSize)
            {
                return min(r, min(halfSize.x, halfSize.y));
            }

            // normalize that never returns NaN: degenerate vectors resolve toward zero, so a
            // downstream lerp cannot be poisoned (0 * NaN is NaN - weights don't protect you)
            float2 SafeNormalize(float2 v)
            {
                return v * rsqrt(max(dot(v, v), 1e-8));
            }

            // How far off a screen axis an edge runs, as a smooth 1 (axis-aligned) to 0 (15 degrees
            // or more off). `grad` is the field's SCREEN gradient, whose direction IS the edge
            // normal, so rotation and skew resolve themselves and no vertex data is needed - which
            // matters, because uv0-uv3 are full and a per-quad flag could not be packed.
            // The blur panel inlines this into BlurEdgeCoverage; keep the two in sync.
            float EdgeAxisFactor(float2 grad)
            {
                float g = length(grad);
                // degenerate only deep inside the shape (a kink), where coverage is saturated anyway
                float axis = g > 1e-6 ? max(abs(grad.x), abs(grad.y)) / g : 1.0;
                return smoothstep(0.9659258, 1.0, axis);   // cos(15 degrees)
            }

            // Anti-aliased coverage for an edge that a NEIGHBOURING shape can butt up against.
            //
            // The plain centred ramp saturate(0.5 - d/fw) only reaches full strength half a pixel
            // INSIDE the silhouette, so two shapes sharing an edge each paint the boundary pixel
            // partially and whatever is behind them shows through what they leave: independently
            // blended layers composite to 1-(1-a)(1-b), which is never 1. That is the same
            // conflation the outline's sink/lift and UIShape.EdgeNudgeUnits fight WITHIN a shape,
            // and between two shapes there is nothing to separate - so the ramp itself has to move.
            //
            // Seamlessness requires coverage to be exactly 1 wherever the pixel CENTRE is inside:
            // the neighbour's distance is then the negation, so it is fully opaque on the other
            // side and nothing can show through. (Necessary as well as sufficient - at d = 0 both
            // neighbours read the same value, so it must be 1.) This also holds against a plain
            // Image or a TMP glyph, whose hard pixel-centre rule is the limiting case of the same
            // family.
            //
            // Saturating at the centre does TWO things: it biases the silhouette a quarter pixel
            // outward, and it halves the ramp. Only the second would coarsen a large rounded corner,
            // so only the second follows the edge's orientation. The BIAS is constant on every crisp
            // silhouette, curves included.
            //
            // Letting the bias follow orientation as well is the mistake this shape used to make.
            // A rounded rect's sides are axis-aligned and its arcs are not, so the silhouette
            // stepped a quarter pixel inward over the first 15 degrees of every corner: the join
            // read as a faint corner of its own, and a shape that turned swelled and settled as the
            // gate opened and closed. A constant bias has no step to read and nothing to swell.
            // The whole shape sits a quarter pixel out, which is what its straight edges always did.
            //
            // Both ramps are saturate(0.5 + (mid - x) / (2*hw)) over x = d/fw in pixels:
            //   crisp, off axis   mid 0.25  hw 0.5    -> saturate(0.75 - x)
            //   crisp, on axis    mid 0.25  hw 0.25   -> saturate(1 - 2x)      (seam-free)
            //   feathered         mid 0     hw 0.5    -> saturate(0.5 - x)     (centred)
            // MUST stay in sync with BlurEdgeCoverage in BackgroundBlurShared.cginc.
            //
            // What the residual is, and why there is no better answer: a linear ramp exactly one
            // pixel wide is a partition of unity on the pixel grid, so the coverage it integrates is
            // the same at any sub-pixel offset. The seam-free ramp is half a pixel wide and cannot
            // tile the grid, so an on-axis edge still changes weight slightly as it slides. Making it
            // a full pixel wide AND seam-free forces mid to 0.5 - half a pixel of dilation on every
            // shape. Seam-free, phase-exact and undilated cannot all hold at once.
            //
            // t sets the ramp WIDTH (0 centred, 1 seam-free); m gates the BIAS. Callers that are not
            // a drawn silhouette pass both as 1 - see the inner shadow's mask, which has no
            // orientation to test because it is matching another layer's coverage rather than
            // antialiasing an edge of its own.
            float EdgeCoverageT(float d, float fw, float t, float m)
            {
                float mid = 0.25 * m;
                float hw = lerp(0.5, 0.25, t);
                return saturate(0.5 + (mid - d / fw) / (2.0 * hw));
            }

            float EdgeCoverage(float d, float fw, float2 grad, float softness)
            {
                // A feathered edge (the mask rim's _EdgeSoftness) is MEANT to be soft: saturating it
                // would eat half the feather, so softness drops BOTH terms. The bias would be wrong
                // there twice over - it is denominated in fw, and fw here is the softened width, so
                // it would move the feather by a quarter of its own size rather than of a pixel.
                float crisp = step(softness, 1.0001);
                float t = EdgeAxisFactor(grad) * crisp;
                return EdgeCoverageT(d, fw * softness, t, crisp);
            }

            // FIRST-ORDER field for a box whose corners are a superellipse with PER-AXIS radii rA
            // (equal in design space; unequal once each axis has been scaled into canvas units - see
            // SkewCorrectedSDF). Scaling by rA turns the corner into the UNIT L-n ball, so the
            // ordinary rounded-box decomposition still applies: the interior takes the winning axis,
            // an edge reduces to that edge's own distance, and only the corner runs the norm.
            // `dirQ` comes back as the unit gradient, which is the direction of the nearest point.
            float SquircleFirstOrder(float2 q, float2 rA, float expN, out float2 dirQ)
            {
                // clamped: far from the shape the exact value stops mattering (no band reaches there)
                // and a tiny radius would otherwise raise a huge ratio to the 8th power
                float2 uv = min(q / rA, 1e4);
                float2 muv = max(uv, 0.0);
                float ax = pow(muv.x, expN);
                float ay = pow(muv.y, expN);
                float sum = ax + ay;
                float f = sum > 0.0 ? pow(sum, 1.0 / expN) : 0.0;
                float dUV = min(max(uv.x, uv.y), 0.0) + f - 1.0;
                float2 gUV = sum > 0.0
                    ? float2(ax / max(muv.x, 1e-6), ay / max(muv.y, 1e-6)) * (f / sum)
                    : (uv.x > uv.y ? float2(1.0, 0.0) : float2(0.0, 1.0));
                float2 gQ = gUV / rA;              // gradient in the metric the answer is wanted in
                float gl = max(length(gQ), 1e-6);
                dirQ = gQ / gl;
                return dUV / gl;
            }

            // The SECOND support-plane bound on the same corner, the one that is exact FAR from the
            // curve. Together with SquircleFirstOrder it is what keeps a wide band's level sets
            // parallel to the shape.
            //
            // The corner is convex, so its signed distance is the maximum over unit directions t of
            // (dot(u, t) - h(t)), h being the support function. ANY single t therefore gives a valid
            // LOWER bound, and that bound is exactly right wherever t happens to be the footpoint's
            // own normal. SquircleFirstOrder is the bound at t = the normal of the RADIAL projection
            // of u: exact on and near the curve, and increasingly short further out.
            //
            // This one takes t = u itself, which IS the footpoint normal once the point is far
            // compared with the corner, and whose support value has a closed form: the support
            // function of the unit L-n ball is the dual L-m norm, m = n/(n-1). So
            //     d = |u| - |u|_m / |u|
            // which at n = 2 collapses to |u| - 1, the exact circle, keeping squareness 0 identical
            // to the Rounded style.
            //
            // Costs three pow, the same as one SquircleFirstOrder, and REPLACES the second pass
            // rather than adding to it. Returned in the scaled (unit-ball) space, so the caller
            // multiplies by the corner radius; every call site passes an isotropic rA, which is what
            // makes that one multiply the whole conversion.
            //
            // A max of two LOWER bounds is the load-bearing choice: it can only ever read short,
            // never long. A Newton step along the first-order gradient can over-estimate far from
            // the curve, which pulls the outer edge of a thick stroke into a spike at every corner
            // diagonal.
            float SquircleFarBound(float2 q, float2 rA, float expN)
            {
                float2 muv = max(min(q / rA, 1e4), 0.0);
                float L = length(muv);
                if (L <= 1e-6) return -1e6;   // at the arc centre; the radial bound owns this
                float m = expN / max(expN - 1.0, 1e-4);
                float h = pow(pow(muv.x, m) + pow(muv.y, m), 1.0 / m);
                return L - h / L;
            }

            // The ARC term alone, plus the surface normal at the (approximate) nearest point. Split
            // out because the skew path has to convert this into canvas units along that normal,
            // while the edge planes convert by their own axis factors - two different metrics that
            // must not be mixed before the convex max below.
            //
            // One pass (fill, shadow, inner shadow) is the radial bound alone: it places the zero set
            // exactly, which is all a silhouette, an anti-aliased edge, a knockout or a 1.5 px mask
            // ever reads. Two passes (outline, bevel) add the far-field bound above, because only a
            // WIDE band can see the level sets away from the shape.
            float SquircleArc(float2 q, float2 rA, float expN, out float2 nD)
            {
                float2 dir;
                float d0 = SquircleFirstOrder(q, rA, expN, dir);
                nD = dir;
            #if UISHAPES_CORNER_PASSES > 1
                // rA is isotropic at every call site, so the scaled space is a uniform scale and the
                // bound converts back with a single multiply
                return max(d0, SquircleFarBound(q, rA, expN) * rA.x);
            #else
                return d0;
            #endif
            }

            float SquircleSDF(float2 q, float2 rA, float expN)
            {
                float2 nD;
                float dArc = SquircleArc(q, rA, expN, nD);
                // ...and the corner term alone is still not a distance DEEP inside, where the nearest
                // boundary point is on a straight EDGE, not on the arc. The arc term keeps running
                // more and more negative there, so on its own it eroded the corners into a concave
                // star - and an erosion of a convex shape is convex, so that was provably wrong.
                // The shape is convex, so its signed distance is simply the largest of its pieces'
                // signed distances: the two edge planes and the arc. Near the arc the arc still wins
                // (it is the closest boundary), along an edge the arc term already equals that edge's
                // own distance, and deep inside the edges take over - which is exactly the fix.
                float2 e = q - rA;   // signed distance to each edge plane, in the same metric
                return max(max(e.x, e.y), dArc);
            }


            // ---------- the sheared corner, as a convex SUPPORT problem ----------
            //
            // Under a shear the shape a fragment really has to measure against is the AFFINE IMAGE of
            // the authored box: an inner parallelogram grown by an ellipse (or, for a squircle, by a
            // sheared superellipse). That body is convex, so its signed distance is
            //     max over unit canvas directions t of  ( dot(C, t) - h(t) )
            // with h the support function - and crucially EVERY single t already gives a valid LOWER
            // bound, exact wherever t happens to be the footpoint's own normal.
            //
            // Writing t through the design covector s = J^T t makes both halves computable from what
            // SkewCorrectedSDF already holds, with no matrix inverse anywhere: the numerator is the
            // design-space support expression (inner half size + corner ball), and the canvas length
            // of t is |J^-T s| = |s.x * gU + s.y * gV|. The ratio is homogeneous in s, so s never has
            // to be normalized.
            //
            // A max of LOWER bounds cannot over-shoot by construction, which is why the corner is
            // built this way. A Newton march along the design normal converges only near the
            // surface, and a stroke a hundred units wide is not near it: far out it over-estimates
            // and notches the outer edge of every thick outline.

            // Support value of the UNIT corner ball for direction s. For the circular corner that
            // is |s|; for a superellipse it is the dual L-m norm, m = n/(n-1), since the support
            // function of the unit L-n ball IS the L-m norm.
            float CornerSupport(float2 s, float expN)
            {
            #ifdef UISHAPES_SQUIRCLE
                float m = expN / max(expN - 1.0, 1e-4);
                float2 a = float2(pow(abs(s.x), m), pow(abs(s.y), m));
                return pow(max(a.x + a.y, 1e-30), 1.0 / m);
            #else
                return length(s);
            #endif
            }

            // `sLen` is |s|, passed in because the arc search knows it in closed form. The circular
            // corner's support value IS |s|, so on that branch the whole helper carries no square
            // root of its own - which matters when sixteen of these run per fragment.
            //
            // No guard on `gl`: gc = J^-T s with s non-zero and J non-singular, so it cannot vanish.
            // The old early-out returned a sentinel, which flattens to a compare and a select on
            // every evaluation for a case that cannot arise.
            float SkewSupportBound(float2 p, float2 s, float sLen, float2 innerHalf, float rb,
                                   float2 gU, float2 gV, float expN)
            {
            #ifdef UISHAPES_SQUIRCLE
                float h = CornerSupport(s, expN);
            #else
                float h = sLen;
            #endif
                float2 gc = s.x * gU + s.y * gV;              // = J^-T s
                // length + divide, NOT rsqrt + multiply. The rsqrt form looks free (one
                // transcendental instead of two, same statement count) but runs slower on mobile
                // GPUs. Do not re-try it without a device to measure on.
                return (dot(p, s) - dot(innerHalf, abs(s)) - rb * h) / max(length(gc), 1e-9);
            }

            // Same bound, but also returning the boundary point the direction supports (which is the
            // support value's own gradient, so it costs nothing extra). Only the refinement chain
            // needs it, and the chain is seven evaluations against the arc search's twelve - keeping
            // them apart is why the cheap form above exists.
            float SkewSupportBoundSP(float2 p, float2 s, float2 innerHalf, float rb,
                                     float2 gU, float2 gV, float expN, out float2 sp)
            {
                float h;
            #ifdef UISHAPES_SQUIRCLE
                float m = expN / max(expN - 1.0, 1e-4);
                float2 a = float2(pow(abs(s.x), m), pow(abs(s.y), m));
                float sum = max(a.x + a.y, 1e-30);
                h = pow(sum, 1.0 / m);
                // grad|s|_m = (|s.x|^(m-1) sign(s.x), ...) / |s|_m^(m-1), and |s.x|^(m-1) = a.x/|s.x|
                // while |s|_m^(m-1) = sum / h - so no further pow is needed
                sp = float2(a.x / max(abs(s.x), 1e-6), a.y / max(abs(s.y), 1e-6))
                   * float2(s.x >= 0.0 ? 1.0 : -1.0, s.y >= 0.0 ? 1.0 : -1.0) * (h / sum);
            #else
            #if UISHAPES_SKEW_UNITDIR
                // |s| == 1 at every call site, so both of these are exact, not approximations.
                h = 1.0;
                sp = s;
            #else
                h = length(s);
                sp = h > 1e-9 ? s / h : float2(1.0, 0.0);
            #endif
            #endif
                float2 gc = s.x * gU + s.y * gV;
                // length + divide, NOT rsqrt + multiply. The rsqrt form looks free (one
                // transcendental instead of two, same statement count) but runs slower on mobile
                // GPUs. Do not re-try it without a device to measure on.
                return (dot(p, s) - dot(innerHalf, abs(s)) - rb * h) / max(length(gc), 1e-9);
            }

            // The next support direction to try: take the boundary point this one supports, then the
            // direction from THERE to the fragment - the footpoint condition - pulled back into design
            // covector space by A^-1, A = (gU.gU, gU.gV, gV.gV). A^-1 is J^T J, the design-space metric
            // of the canvas map, which is why no J is ever formed. Averaged with the incoming direction
            // rather than replacing it: the raw fixed point oscillates once the fragment sits CLOSE to
            // the surface, which is exactly where it is not needed. Damping keeps it monotone, and a
            // direction that diverges anyway can only fail to improve the max.
            // A genuine unit vector, or `fallback` if v vanishes. SafeNormalize is NOT a substitute:
            // its 1e-8 clamp returns a SHORT vector for any |v| below 1e-4, which the degree-0
            // support bound tolerates but the UNITDIR fast path does not. Both places that can
            // produce a near-cancelling sum (SkewNextDir's damping, and the two bisectors) go
            // through this.
            float2 UnitDir(float2 v, float2 fallback)
            {
                float l2 = dot(v, v);
                return l2 > 1e-12 ? v * rsqrt(l2) : fallback;
            }

            float2 SkewNextDir(float2 p, float2 s, float2 sp, float2 innerHalf, float rb, float3 metric)
            {
                float2 F = innerHalf * float2(s.x >= 0.0 ? 1.0 : -1.0, s.y >= 0.0 ? 1.0 : -1.0)
                         + rb * sp;                          // design-space support point
                float2 d = p - F;
                float2 sN = float2(metric.z * d.x - metric.y * d.y,
                                  -metric.y * d.x + metric.x * d.y);   // A^-1 d, up to its determinant
            #if UISHAPES_SKEW_UNITDIR
                // `s` arrives unit at every call site, so its SafeNormalize is a no-op. The OUTER
                // one is not: at the obtuse corners this sum nearly cancels, which is the two-cycle
                // the bisector candidates exist for, and below |sum| = 1e-4 SafeNormalize's clamp
                // returns a SHORT vector. The bound is homogeneous of degree 0, so that does not
                // matter until h = 1 downstream makes it matter. Normalize for real, and fall back
                // to `s` if the sum truly vanishes.
                return UnitDir(SafeNormalize(sN) + s, s);
            #else
                return SafeNormalize(SafeNormalize(sN) + SafeNormalize(s));
            #endif
            }

            // Rotate `a` by 2*atan(t), written rationally so a search over the direction needs no
            // trigonometry: (cos, sin) of that angle is ((1-t^2), 2t) up to a positive factor, and
            // SkewSupportBound is HOMOGENEOUS in s (numerator and |J^-T s| are both degree 1), so the
            // result is deliberately left unnormalized. t in [-tan(67.5 deg), +tan(67.5 deg)] sweeps
            // the full +-135 degree arc, densest near the anchor - which is where the answer usually
            // sits, so the non-uniform spacing is a feature.
            #define UISHAPES_ARC_T 2.41421356

            float2 SkewArcDir(float2 a, float t)
            {
                return a * (1.0 - t * t) + float2(-a.y, a.x) * (2.0 * t);
            }

            // Golden-section search for the best support direction on that arc. A BRACKETED search
            // is required here. A refinement chain that steps a fixed point derived from the
            // OUTSIDE footpoint condition is worthless inside the shape: an interior point's
            // stationarity carries the opposite sign, and flipping it does not rescue the
            // iteration, because the design-space step is antiparallel to s by construction, so at
            // the interior fixed point the map turns the WRONG way. The symptom is a thick INSIDE
            // outline flattening into a straight facet where the arc hands over to the edge.
            //
            // Every evaluation is a valid lower bound, so the search can only ever raise the max -
            // it cannot overshoot the true distance, and it cannot move the upright case, where
            // candidate A is already exact and wins outright.
            float SkewArcSearch(float2 p, float2 anchor, float2 innerHalf, float rb,
                                float2 gU, float2 gV, float expN, int evals)
            {
                float lo = -UISHAPES_ARC_T, hi = UISHAPES_ARC_T;
                const float g = 0.61803399;
                float x1 = hi - g * (hi - lo);
                float x2 = lo + g * (hi - lo);
                // |SkewArcDir(unit, t)| is exactly 1 + t*t: the map is a rotation scaled by that
                float f1 = SkewSupportBound(p, SkewArcDir(anchor, x1), 1.0 + x1 * x1, innerHalf, rb, gU, gV, expN);
                float f2 = SkewSupportBound(p, SkewArcDir(anchor, x2), 1.0 + x2 * x2, innerHalf, rb, gU, gV, expN);
                float best = max(f1, f2);
                [unroll]
                for (int i = 0; i < 10; ++i)
                {
                    if (i >= evals - 2) break;
                    if (f1 < f2)
                    {
                        lo = x1; x1 = x2; f1 = f2;
                        x2 = lo + g * (hi - lo);
                        f2 = SkewSupportBound(p, SkewArcDir(anchor, x2), 1.0 + x2 * x2, innerHalf, rb, gU, gV, expN);
                        best = max(best, f2);
                    }
                    else
                    {
                        hi = x2; x2 = x1; f2 = f1;
                        x1 = hi - g * (hi - lo);
                        f1 = SkewSupportBound(p, SkewArcDir(anchor, x1), 1.0 + x1 * x1, innerHalf, rb, gU, gV, expN);
                        best = max(best, f1);
                    }
                }
                return best;
            }

            // Signed distance to the shape measured in CANVAS space - the metric you actually see -
            // for a quad the CPU has sheared. `duvdx`/`duvdy` are the screen derivatives of the
            // un-sheared uv0 coord, i.e. the shear Jacobian J; `scale` comes back as uv0 units per
            // pixel, so dividing the result by it gives a distance in PIXELS.
            //
            // Shear correction, PER AXIS. A band has to stay a uniform canvas-space thickness on the
            // slanted edges, and the factor for that is |J^T n| - but n must NOT be evaluated per
            // fragment. An analytic normal hard-flips at a corner, and a normal recovered from the
            // field's gradient turns to noise on the SDF's interior crease (finite differences
            // straddling the kink point anywhere), which speckled a dotted diagonal across the band
            // and stepped the corners. The shape is a box, so there are only ever two edge directions,
            // and both factors are CONSTANT over the quad: convert each axis' distance into canvas
            // units up front and let the ordinary box SDF combine them. The corner join then falls out
            // of the SDF itself - correctly mitered on the inside, rounded on the outside - with
            // nothing varying per fragment. Both factors are exactly 1 when unskewed, so an upright
            // shape is bit-identical.
            //
            // `allowMiter` picks the join used at a zero-radius corner. The outline passes 1: a sharp
            // corner must stay sharp, and the miter is what does that. A band that only reaches a
            // pixel or two past the silhouette (the inner shadow's mask) passes 0 and keeps the round
            // join - at a steep skew the corner's interior angle is (90 - skew), so a miter there runs
            // to 1/sin((90-skew)/2) of the band width, which for a 1.5-pixel mask is a ~6-pixel spike
            // poking out of each corner. Rounding a 1.5-pixel cap is invisible; the spike is not.
            float SkewCorrectedSDF(float2 p, float2 halfSize, float4 radii,
                                   float2 duvdx, float2 duvdy, float2 du0dx, float2 du0dy,
                                   float style, float allowMiter,
                                   float taperW, float taper, float axis, float expN, out float scale)
            {
            #ifndef UISHAPES_SKEW
                // Upright variant: every correction factor is EXACTLY 1 (that pin is a
                // documented invariant of the full body), so the whole function reduces to
                // the plain rounded/chamfer box plus the zero-radius miter blend. Only
                // `scale` (canvas units per pixel, for the pixel-sized windows downstream)
                // still needs the derivatives.
                float detJu = duvdx.x * duvdy.y - duvdx.y * duvdy.x;
            #ifdef UISHAPES_TAPER
                // A taper scales design-space area by 1/w, so the design determinant is NOT the
                // canvas-to-screen one and the sqrt would absorb a stray sqrt(w) into `scale` -
                // which is what the pixel-sized windows downstream are denominated in. uv0's own
                // determinant says it directly (uv0 is a unit shear of the canvas frame, so it
                // preserves area), the same substitution the corrected branch below makes. The
                // plain upright variant never compiles this and stays bit-identical.
                float detJ0u = du0dx.x * du0dy.y - du0dx.y * du0dy.x;
                scale = taper != 0.0 ? sqrt(max(abs(detJ0u), 1e-12))
                                     : sqrt(max(abs(detJu), 1e-12));
            #else
                scale = sqrt(max(abs(detJu), 1e-12));
            #endif
                float rbu = p.x > 0.0 ? (p.y > 0.0 ? radii.y : radii.z)
                                      : (p.y > 0.0 ? radii.x : radii.w);
                float2 qu = float2(abs(p.x) - halfSize.x, abs(p.y) - halfSize.y) + rbu;
                float miterKU = allowMiter * (1.0 - step(0.5, style))
                              * (1.0 - saturate(rbu / max(scale, 1e-6)));
                float dMiterU = max(qu.x, qu.y) - rbu;
            #ifdef UISHAPES_SQUIRCLE
                // the superellipse replaces the circular arc; the zero-radius miter blend still
                // applies (and is where the exponent has dropped back to 2 anyway), and the octagon's
                // facet does not exist in this variant, so it compiles out entirely
                float2 rAU = max(rbu.xx, 1e-3);
                float dSquircleU = SquircleSDF(abs(p) - halfSize + rbu, rAU, expN);
                return lerp(dSquircleU, dMiterU, miterKU);
            #else
                float dRoundU = min(max(qu.x, qu.y), 0.0) + length(EaseCornerQ(qu, halfSize, rbu)) - rbu;
                float dFacetU = (abs(p.x) + abs(p.y) - (halfSize.x + halfSize.y - rbu)) * 0.70710678;
                float2 eU = qu - rbu;
                float dChamferU = max(max(eU.x, eU.y), dFacetU);
                return style < 0.5 ? lerp(dRoundU, dMiterU, miterKU) : dChamferU;
            #endif
            #else
                float detJ = duvdx.x * duvdy.y - duvdx.y * duvdy.x;
                // CANVAS units per pixel. The determinant above is of the design-space derivatives, so
                // it only equals the canvas one when the map preserves area - true for a shear, but a
                // taper scales area by 1/w, so the sqrt below would otherwise absorb a stray sqrt(w)
                // into every correction factor. That is not cosmetic: it thins the band on one
                // horizontal edge and fattens the other, symmetrically. Multiplying it back out
                // makes corrX/corrY the true
                // canvas-space gradients again. taperW is exactly 1 without a taper, so a sheared or
                // upright shape multiplies by 1.0 and is bit-identical.
                // Taken from uv0's OWN determinant, which is the canvas-to-screen area factor times
                // exactly 1 (uv0 is a unit shear of the canvas frame, so it preserves area). The
                // design-space determinant needs the stray taper factor multiplied back out to say
                // the same thing, and it inherits whatever the analytic Jacobian above got wrong.
                // Identical to that form, bit for bit, whenever there is no taper.
                float detJ0 = du0dx.x * du0dy.y - du0dx.y * du0dy.x;
                scale = taper != 0.0 ? sqrt(max(abs(detJ0), 1e-12))
                                     : sqrt(max(abs(detJ) * abs(taperW), 1e-12));
                float2 gU = float2(duvdx.x, duvdy.x) / scale;  // canvas-space gradient of design x
                float2 gV = float2(duvdx.y, duvdy.y) / scale;  // ... and of design y
                float corrX = length(gU);  // across the vertical edges
                float corrY = length(gV);  // across the horizontal edges

                // The two edge families, as CANVAS distances. Without a taper these are just the
                // design distances divided by their own axis factor, which is what the whole
                // per-axis correction is for.
                float2 eDesign = float2(abs(p.x) - halfSize.x, abs(p.y) - halfSize.y);
                float2 eCanvas = float2(eDesign.x / corrX, eDesign.y / corrY);

                // A taper needs one more correction, and only on the axis it slants. A shear's level
                // sets are parallel, so |grad| is the same everywhere and the factor above is exact.
                // A taper's FAN OUT toward the point the two edges would meet at, so |grad| keeps
                // shrinking as the band runs inward, so the stroke closes early, thinning smoothly
                // with the angle.
                //
                // The band is anchored at the EDGE, so evaluate the factor there instead of at the
                // fragment. Writing the gradient as (1/w) * (1, -A) with A = m + u * taper / hu, the
                // edge value is just A with u pushed out to +-hu - which needs no extra vertex data,
                // since A comes back out of the derivatives and taper is already here. The result no
                // longer varies across the band, and reduces to |grad| exactly when taper is 0.
                //
                // THE PINCHED END IS TWO PLANES, NOT ONE. w is FLOORED (TaperW), so past the pinch
                // the two slanted edges stop converging and run PARALLEL, one floor-width apart.
                // Both are exact planes, and the shape's half width there is the MAX of them, so the
                // side is the UNION of the two half-planes and its exact signed distance is the MIN
                // of the two plane distances. Taking the floored numerator with the SLANTED
                // denominator instead shrinks every distance out at the tip by up to the slant
                // factor and paints a slab of outline or shadow across the apex. The min is exact
                // and continuous through the pinch; a single switch there is not, because the
                // numerator is non-zero anywhere off the edge, so the denominators would jump.
                //
                // BOTH planes are built DIRECTLY, as affine functions of uv0. Each edge is a
                // straight line whose equation in the (uv0-across, slide) frame is exact, so its
                // canvas distance is that function over the length of its own canvas gradient, and
                // both come straight out of uv0's raw screen derivatives, which are clean because
                // uv0 is linear in screen position by construction. Do NOT recover the edge slope
                // from the DESIGN coordinate's gradient and extrapolate it out to the edge: the
                // recovered slope is exact only where the design coordinate is well behaved, and
                // under a taper it is not. The extrapolation matches the true edge slope only ON the
                // edge, so the band closes up to half its width against the silhouette and opens out
                // again further away.
                if (taper != 0.0)
                {
                    bool horizontal = axis < 0.5;
                    float uc0 = horizontal ? p.x * taperW : p.y * taperW;   // the uv0 across coord
                    float slide = horizontal ? p.y : p.x;
                    float hu = max(horizontal ? halfSize.x : halfSize.y, 0.0001);
                    float hs = horizontal ? halfSize.y : halfSize.x;
                    float wMinv = TaperWMin(hu, hs);
                    float sgnU = uc0 < 0.0 ? -1.0 : 1.0;
                    // canvas-space gradients of the two uv0 channels
                    float2 gA = (horizontal ? float2(du0dx.x, du0dy.x) : float2(du0dx.y, du0dy.y)) / scale;
                    float2 gS = (horizontal ? float2(du0dx.y, du0dy.y) : float2(du0dx.x, du0dy.x)) / scale;
                    // the slanted edge:  sgnU * across - hu - taper * slide = 0
                    float2 gSlant = sgnU * gA - taper * gS;
                    float dSlant = (sgnU * uc0 - hu - taper * slide) / max(length(gSlant), 1e-6);
                    // the floored, parallel edge past the pinch:  sgnU * across - hu * wMin = 0
                    float corrFlat = max(length(gA), 1e-6);
                    float dFlat = (sgnU * uc0 - hu * wMinv) / corrFlat;
                    float eTaper = min(dSlant, dFlat);
                    // the band factor for this axis is the slanted edge's own gradient length
                    float corr = max(length(gSlant), 1e-6);
                    if (horizontal) { corrX = corr; eCanvas.x = eTaper; }
                    else            { corrY = corr; eCanvas.y = eTaper; }
                }
                // The corner is converted along ITS OWN normal (below), which interpolates between
                // these two axis gradients, so the taper's corrected magnitude has to ride on them.
                // Without a taper this multiplies by exactly 1.0 (x/x), so nothing moves.
                gU *= corrX / max(length(gU), 1e-6);
                gV *= corrY / max(length(gV), 1e-6);

                float rb = p.x > 0.0 ? (p.y > 0.0 ? radii.y : radii.z)
                                     : (p.y > 0.0 ? radii.x : radii.w);

                // ---- the corner, as a max of canvas-space SUPPORT BOUNDS ----
                // Shared by both corner styles: the only thing that differs is CornerSupport itself,
                // which is already a compile-time branch on the squircle variant. A zero-radius corner
                // has no arc, so its exponent drops back to 2 (and the miter blend below takes over).
                // A TAPER IS PROJECTIVE, AND THESE BOUNDS ASSUME AN AFFINE IMAGE. Under a taper the
                // candidates run on the shape's LOCAL AFFINE CROSS-SECTION at this fragment's slide:
                // the design rect scaled across by this fragment's w. Its corner is the ellipse
                // (rb*w, rb), which passes through the true outline on this slice, so the zero set
                // stays exact. The candidates keep the design coordinates and the circle, and the
                // across gradient (per uv0 unit above) is divided by w: the same map, with the
                // circle's unit support value intact.
                float2 wEase = 1.0;   // design units to cross-section units, per axis
                if (taper != 0.0)
                {
                    if (axis < 0.5) { gU /= taperW; wEase.x = taperW; }
                    else            { gV /= taperW; wEase.y = taperW; }
                }
                float2 sgnC = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
                float2 e0 = float2(abs(p.x) - halfSize.x, abs(p.y) - halfSize.y);
                // the edge planes: exact at any distance (an affine map takes a plane to a plane),
                // and they are what takes over deep inside, past the shape's own medial crease
                float dEdges = max(eCanvas.x, eCanvas.y);
                float2 innerHalf = max(halfSize - rb, 0.0);
                float nExp = rb > 1e-4 ? expN : 2.0;

                // Candidate A: the design-space normal AT the fragment. Its bound is identically the
                // exact design SDF divided by |J^-T n| - the value this function has always returned
                // on a single pass - and it is what pins the zero set exactly on the shape (the design
                // distance is 0 there, so no conversion can move it, and every other candidate is a
                // lower bound of 0). The one-pass modes (fill, shadow, inner shadow) stop here, so
                // this direction alone decides every skewed silhouette; only the wide bands buy the
                // refinements below.
                float2 qA = e0 + rb;
                float2 mA = max(qA, 0.0);
            #ifdef UISHAPES_SQUIRCLE
                // For a SUPERELLIPSE the radial direction is not the normal, and the bound is only
                // exact where its direction IS the footpoint's normal. Using the radial one leaves
                // the zero set short at the corners of a skewed squircle. The fill runs one pass and
                // stops there, while the outline runs two and recovers most of it, so an Inside
                // stroke draws a hairline of itself OUTSIDE the fill's silhouette around every
                // corner - worst at middling squareness, and exactly zero at squareness 0, where the
                // two directions coincide.
                //
                // The level set's normal is the L-n gradient, (m.x^(n-1), m.y^(n-1)). Scaled by the
                // larger component first: only the direction matters, and m runs to many times the
                // half size in a taper's padding ring, where the 7th power would overflow to
                // infinity and normalize to NaN. n <= 2 takes the radial form unchanged, so
                // squareness 0 stays pixel-identical to Rounded.
                float mxA = max(max(mA.x, mA.y), 1e-20);
                float2 nA = nExp > 2.0 ? pow(mA / mxA, nExp - 1.0) : mA;
            #else
                float2 nA = mA;
            #endif
                float lmA = length(nA);
                float2 sA = (lmA > 1e-6 ? nA / lmA
                                        : (qA.x > qA.y ? float2(1.0, 0.0) : float2(0.0, 1.0))) * sgnC;
                float2 spA;
                float dCorner = SkewSupportBoundSP(p, sA, innerHalf, rb, gU, gV, nExp, spA);
            #if UISHAPES_CORNER_PASSES > 1
                float3 metric = float3(dot(gU, gU), dot(gU, gV), dot(gV, gV));
                float2 spB, spC, spD, spT;
                // one refinement of A, which is the direction that is strongest close to the surface
                float2 sB = SkewNextDir(p, sA, spA, innerHalf, rb, metric);
                dCorner = max(dCorner, SkewSupportBoundSP(p, sB, innerHalf, rb, gU, gV, nExp, spB));
                // ...and a second seed from the FAR-field direction (the fragment's own canvas
                // bearing, A^-1 p, which is the footpoint normal once it is far compared with the
                // corner), refined twice. Between them the two seeds cover the whole range: a 110-unit
                // stroke on a 90-unit corner at 40 degrees of skew lands within a unit of the true
                // distance everywhere, against 24 units of over-estimate before.
                float2 sCraw = float2(metric.z * p.x - metric.y * p.y,
                                     -metric.y * p.x + metric.x * p.y);
            #if UISHAPES_SKEW_UNITDIR
                // vanishes for a fragment at the shape's centre, where SafeNormalize would clamp
                float2 sC = UnitDir(sCraw, sA);
            #else
                float2 sC = SafeNormalize(sCraw);
            #endif
                dCorner = max(dCorner, SkewSupportBoundSP(p, sC, innerHalf, rb, gU, gV, nExp, spC));
                float2 sD = SkewNextDir(p, sC, spC, innerHalf, rb, metric);
                dCorner = max(dCorner, SkewSupportBoundSP(p, sD, innerHalf, rb, gU, gV, nExp, spD));
                float2 sE = SkewNextDir(p, sD, spD, innerHalf, rb, metric);
                dCorner = max(dCorner, SkewSupportBoundSP(p, sE, innerHalf, rb, gU, gV, nExp, spT));
                // Finally the BISECTOR of each consecutive pair. Where the refinement converges these
                // add nothing, but at the obtuse corners its fixed point is repelling and it settles
                // into a two-cycle that straddles the answer instead of reaching it, and the
                // midpoint is then almost exactly right. Without these a Centre or Inside stroke
                // keeps a visible step where the arc hands over to the edge on the obtuse side.
                // Two more bounds, no extra refinement.
            #if UISHAPES_SKEW_UNITDIR
                // Only the (A,B) bisector survives. The (D,E) one contributes nothing outside the
                // shape, bit for bit, while costing accuracy inside, where the arc search below is
                // an order of magnitude stronger anyway.
                dCorner = max(dCorner, SkewSupportBoundSP(p, UnitDir(sA + sB, sA),
                                                         innerHalf, rb, gU, gV, nExp, spT));
            #else
                dCorner = max(dCorner, SkewSupportBoundSP(p, SafeNormalize(sA + sB),
                                                         innerHalf, rb, gU, gV, nExp, spT));
            #endif

                // INSIDE the shape the chain above adds almost nothing, because every one of its
                // directions is built from the OUTSIDE footpoint condition (see SkewArcSearch), so a
                // thick Inside outline on a big-radius skewed shape flattens into a straight facet
                // where the arc hands over to the edge. One bracketed search covers that, anchored
                // on the FAR-FIELD direction sC.
                //
                // The search is ADDED to the chain, not a replacement: the two cover different
                // regimes, and since every term is a lower bound, keeping both can only raise the
                // max. It is gated to the interior, and both paths agree exactly at the zero set, so
                // there is no seam where the branch flips.
                //
                // sC is the right anchor because it is the ONLY direction here not built from the
                // fragment's own quadrant, and under shear the true optimum routinely leaves that
                // quadrant. That is what defeats every quadrant-bounded search. Do not re-anchor
                // this on sA or an edge normal.
                if (dEdges < 0.0 && dCorner < 0.0)
                    dCorner = max(dCorner, SkewArcSearch(p, sC, innerHalf, rb, gU, gV, nExp, 8));
            #endif

            #ifdef UISHAPES_SQUIRCLE
                float dSquircle = max(dEdges, dCorner);
                // zero-radius corners still miter to a point (see the note below); the octagon's
                // 45-degree facet has no counterpart here, so that whole block compiles out
                float miterKS = allowMiter * (1.0 - saturate(rb / max(scale, 1e-6)));
                return lerp(dSquircle, dEdges, miterKS);
            #else
                float rEff = rb * rsqrt(max(corrX * corrY, 1e-6));   // sheared arc, isotropic approx
                // eCanvas, not e0 / corr: past a taper's pinch the across term is the min of two
                // planes (see above), and the octagon facet and the zero-radius miter both have to
                // stand on the same edge distances the fill's silhouette does.
                float2 qc = eCanvas + rEff;
                // Rounded: the corner comes from the shared support-bound block above, where it is
                // exactly the authored circle carried through the canvas metric. The isotropic rEff
                // form this replaced solved it in the per-axis-scaled space instead. That space's
                // metric is canvas distance only ALONG THE TWO AXES, so both the curve and the width
                // came out wrong on the corners: the stroke drifted off the fill's silhouette (a
                // sheared circle is an ellipse; an isotropically scaled circle is a different
                // ellipse) and swelled in the acute corners, where the metric error peaks. rEff
                // survives only for the two expressions below that are NOT the arc - the octagon's
                // flat facet position and the zero-radius miter.
                // The support bounds carry the plain circle. The corner ease is a small design-space
                // offset near each join, so it is converted by the edge it bends: the top and
                // bottom joins by corrY, the side joins by corrX. It holds only near the silhouette
                // (off it, the design point no longer maps to the canvas footpoint), so it fades out
                // over a quarter of the radius; that far out the two curves differ by far less.
                float dCircle = max(dEdges, dCorner);
                float lA = length(mA);
                float2 eA = EaseCornerQ(qA, halfSize, rb);
                float dEase = (length(float2(eA.x, mA.y)) - lA) * wEase.y / corrY
                            + (length(float2(mA.x, eA.y)) - lA) * wEase.x / corrX;
                float rEaseC = 0.25 * rb * wEase.x * wEase.y * rsqrt(max(corrX * corrY, 1e-6));
                float dRound = dCircle + dEase * saturate(1.0 - abs(dCircle) / max(rEaseC, 1e-4));

                // Octagon: the same max-of-half-planes as ChamferBoxSDF, but each plane's
                // distance converted to canvas units by ITS OWN correction factor.
                //
                // The per-axis correction above is exact for the box, whose two edge families
                // have uv0 normals of exactly x and y. An octagon has a THIRD edge direction -
                // the 45-degree facet - and it needs its own |J^T n|. Folding through abs(),
                // that normal is (sign(px), sign(py))/sqrt(2), and the two diagonal families do
                // NOT share a factor under shear: J^T(1,1) and J^T(1,-1) have different lengths.
                // Deriving the facet from the two axis factors instead (the old
                // (e.x + e.y + rEff) * cos(45) form) forces both diagonals to the same result,
                // which is why the sheared facets came out too long on one diagonal and too
                // short on the other while their angles still looked right.
                //
                // BOTH diagonal families are evaluated, not just the one this quadrant sits in.
                // Selecting per quadrant is right INSIDE the shape, where the other facets never win
                // the max - but a band that reaches outside sees them, and the two families have
                // DIFFERENT correction factors under skew, so the selection made the field jump
                // across the axes. A wide Outside stroke on a big-chamfer octagon then grew a thin
                // horizontal spike out of each side, exactly where the quadrant flips. Both terms
                // fold their own sign through abs(), so four facets cost two evaluations, and
                // unskewed the two factors are equal and |px-py| <= |px+py| inside each quadrant -
                // the extra term can never win there, which keeps an upright octagon bit-identical.
                float2 ndA = float2(0.70710678, 0.70710678);    // the TR / BL facets
                float2 ndB = float2(0.70710678, -0.70710678);   // the BR / TL facets
                float corrDA = length(float2(dot(duvdx, ndA), dot(duvdy, ndA))) / scale;
                float corrDB = length(float2(dot(duvdx, ndB), dot(duvdy, ndB))) / scale;
                // The facet's plane sits at an exact uv0 position, so it takes the raw rb, not
                // rEff (rEff is the isotropic approximation for the ARC and does not apply to a
                // flat cut); only its perpendicular distance needs converting. Both planes take
                // this quadrant's rb, matching how ChamferBoxSDF (and therefore the fill) defines
                // the shape when the four corners carry different chamfer sizes.
                float cutD = halfSize.x + halfSize.y - rb;
                float dFacet = max((abs(p.x + p.y) - cutD) * 0.70710678 / max(corrDA, 1e-6),
                                   (abs(p.x - p.y) - cutD) * 0.70710678 / max(corrDB, 1e-6));
                float2 eC = qc - rEff;
                // Offsetting a half-plane intersection miters the facet joins, which is the
                // correct behaviour for offsetting a polygon (and what the fill edge implies).
                // All three terms are exact canvas-space distances, so the zero level set is the
                // sheared octagon exactly - the same shape the fill draws - at any skew angle.
                float dChamfer = max(max(eC.x, eC.y), dFacet);

                // Zero-radius corners miter to a point instead of curving, rounded style only (the
                // octagon cuts its corner as a facet by design), faded in over the last pixel of
                // radius so it cannot pop. A real radius must keep its Euclidean arc - an outer
                // radius of radius+width is what design tools draw.
                // NO MITER LIMIT: a sharp-cornered shape must keep sharp corners at every skew
                // angle. The acute interior angle of a sheared rect is (90 - skew), so the miter
                // reaches 1/sin((90-skew)/2) of the width, which crosses the usual SVG limit of 4 at
                // about 62 degrees of skew and would visibly round the corners past that.
                // The miter is therefore unbounded and a steep skew grows a long point (11.5x the
                // width at 80 degrees) - that IS the sharp corner, and it is what is wanted here.
                // The quad has room for it: padding scales by the shear's largest singular value,
                // and for a pure shear corrX <= sMax exactly, so the tip can never be clipped.
                float miterK = allowMiter * (1.0 - step(0.5, style))
                             * (1.0 - saturate(rb / max(scale, 1e-6)));
                float dMiterC = max(qc.x, qc.y) - rEff;
                // miterK is already zero for the octagon style, but select explicitly so the
                // chamfer never routes through the rounded/miter blend.
                return style < 0.5 ? lerp(dRound, dMiterC, miterK) : dChamfer;
            #endif
            #endif
            }

            float Gaussian(float x, float sigma)
            {
                return exp(-(x * x) / (2.0 * sigma * sigma)) / (2.50662827463 * sigma); // sqrt(2*pi)
            }

            // approximation of the error function, used for the exact 1D box blur integral
            float2 Erf(float2 x)
            {
                float2 s = sign(x);
                float2 a = abs(x);
                x = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
                x *= x;
                return s - s / (x * x);
            }

            // The smallest blur, in pixels: the standard deviation of a one-pixel box filter, so an
            // edge with no blur of its own still gets the fill's own anti-aliasing.
            #define UISHAPES_MIN_SIGMA_PX 0.28867513

            // UISHAPES_MIN_SIGMA_PX of a pixel in design units (the square root of the Jacobian's area).
            float ShadowSigmaFloor(float2 duvdx, float2 duvdy)
            {
                return UISHAPES_MIN_SIGMA_PX * sqrt(abs(duvdx.x * duvdy.y - duvdx.y * duvdy.x));
            }

            // Blur radii that render isotropic in canvas space under skew: the desired uv0 covariance is
            // sigma^2 * S^-1 S^-T (S = shear); recover its diagonal from uv0's screen derivatives (J). Exactly
            // `sigma` when unskewed, and never under minSigma (see ShadowSigmaFloor).
            float2 ShadowSigma(float2 sigma, float2 duvdx, float2 duvdy, float minSigma)
            {
            #ifndef UISHAPES_SKEW
                // upright: the metric is isotropic, so the blur radii are just the two sigmas
                return max(sigma, minSigma);
            #else
                float inv = 1.0 / max(abs(duvdx.x * duvdy.y - duvdx.y * duvdy.x), 1e-12);
                float2 px2 = float2(duvdx.x * duvdx.x + duvdy.x * duvdy.x, duvdx.y * duvdx.y + duvdy.y * duvdy.y);
                return max(sigma * sqrt(max(px2, 0.0) * inv), minSigma);
            #endif
            }

            // ---------- the Axis of a distance falloff (glow, and the traced shadows) ----------
            // An Axis scales the effect by f (one component 1, the other down to 0): the shape grows by
            // spread * f, then blurs by sigma * g, where g is f floored so no axis blurs by less than
            // a fraction of a pixel (which is what anti-aliases an axis scaled to nothing). The
            // falloff's argument is how far the grown shape must grow again by the (g.x, g.y) ellipse
            // to reach the point. For any direction n, (dot(p, n) - h_shape(n)) / h_ellipse(n) is a
            // LOWER bound on it and the best n is exact, so every estimate below is a max of bounds.

            // How far the (f.x, f.y) ellipse reaches along direction g (shape axes, any length). Exact
            // on a straight edge; the fallback wherever the shape's own support is unknown.
            float AxisReach(float2 f, float2 g)
            {
                float gg = dot(g, g);
                return gg > 1e-24 ? sqrt(dot(f * f, g * g) / gg) : max(f.x, f.y);
            }

            // A field's direction in shape axes from its SCREEN gradient, mapped back through
            // duvdx/duvdy (the adjugate of the Jacobian, which gives the direction up to a scale).
            float2 AxisDirection(float2 gScreen, float2 duvdx, float2 duvdy)
            {
                return float2(duvdy.y * gScreen.x - duvdx.y * gScreen.y, duvdx.x * gScreen.y - duvdy.x * gScreen.x);
            }

            // Keeps an inner shadow's sample point inside the line where the fill's coverage is complete,
            // so a partly covered edge pixel never samples the shadow at full strength past the edge.
            // dx/dy: screen derivatives of the coordinate the offset is added to. Zero inside that line.
            float2 InnerShadowEdgeShift(float d, float fw, float2 grad, float2 dx, float2 dy, float softness)
            {
                float push = max(d + 0.5 * fw * max(softness, 1.0), 0.0);
                float2 adj = AxisDirection(grad, dx, dy);
                return -push * (dx.x * dy.y - dx.y * dy.x) * adj / max(dot(adj, adj), 1e-12);
            }

            // Under a skew or taper the glow is in CANVAS units and the ellipse is J diag(f) J^-1 of a
            // circle (J: design to canvas): the circle at (1, 1), a segment along a design axis at 0.
            // Covector m bounds the level by (dot(m, p) - h(m) - spread |J^-T (f m)|) / |J^-T (g m)|.
            float AxisSkewBound(float2 m, float support, float2 p, float2 duvdx, float2 duvdy,
                                float unitsPerPixel, float2 f, float2 g, float spread)
            {
                float2 fm = f * m;
                float2 gm = g * m;
                float2 kf = float2(dot(duvdx, fm), dot(duvdy, fm)); // J^-T (f m), in pixels
                float2 kg = float2(dot(duvdx, gm), dot(duvdy, gm));
                return ((dot(m, p) - support) * unitsPerPixel - spread * length(kf)) / max(length(kg), 1e-12);
            }

            // The support of the box with circular or squircle corners along m (any length).
            float AxisSupport(float2 m, float2 halfSize, float rb, float dualM)
            {
                float2 am = abs(m);
                float corner = dualM == 2.0 ? length(m) : pow(pow(am.x, dualM) + pow(am.y, dualM), 1.0 / dualM);
                return dot(am, halfSize - rb) + rb * corner;
            }

            // AxisDistance for a skew or taper, in canvas units: the max of AxisSkewBound over the
            // edges, the octagon's cut, the field's gradient, the radial direction and the corner
            // direction Chatfield's iteration proposes where the blur ellipse is a unit circle.
            float AxisDistanceSkewed(float2 p, float2 halfSize, float4 r, float2 f, float2 g, float spread,
                                     float style, float expN, float2 gDesign, float2 duvdx, float2 duvdy,
                                     float unitsPerPixel, float apexCanvas, float2 apexDir)
            {
                float rb = p.x > 0.0 ? (p.y > 0.0 ? r.y : r.z) : (p.y > 0.0 ? r.x : r.w);
                float2 sg = float2(p.x < 0.0 ? -1.0 : 1.0, p.y < 0.0 ? -1.0 : 1.0);
            #ifdef UISHAPES_SQUIRCLE
                float dualM = expN / max(expN - 1.0, 1e-4);
            #else
                float dualM = 2.0;
            #endif
                // where the design axes land on screen: the columns of the inverse Jacobian
                float det = duvdx.x * duvdy.y - duvdy.x * duvdx.y;
                float2 ex = float2(duvdy.y, -duvdx.y) / det;
                float2 ey = float2(-duvdy.x, duvdx.x) / det;

                float u = max(AxisSkewBound(float2(sg.x, 0.0), halfSize.x, p, duvdx, duvdy, unitsPerPixel,
                                            f, g, spread),
                              AxisSkewBound(float2(0.0, sg.y), halfSize.y, p, duvdx, duvdy, unitsPerPixel,
                                            f, g, spread));
                float2 mGrad = gDesign * sign(dot(gDesign, p - sg * (halfSize - rb)) + 1e-12);
                u = max(u, AxisSkewBound(mGrad, AxisSupport(mGrad, halfSize, rb, dualM), p, duvdx, duvdy,
                                         unitsPerPixel, f, g, spread));
                float cut = AxisSkewBound(sg, halfSize.x + halfSize.y - rb, p, duvdx, duvdy, unitsPerPixel,
                                          f, g, spread);

                // the corner: A = J diag(1 / g) maps design units to where the blur ellipse is a unit
                // circle; the corner circle becomes the ellipse A * rb, solved in its eigen-frame
                float2 cx = ex * (unitsPerPixel / g.x);
                float2 cy = ey * (unitsPerPixel / g.y);
                float2x2 A = float2x2(cx.x, cy.x, cx.y, cy.y);
                float2 q = p - sg * (halfSize - rb);
                float2 mRad = q;
                u = max(u, AxisSkewBound(mRad, AxisSupport(mRad, halfSize, rb, dualM), p, duvdx, duvdy,
                                         unitsPerPixel, f, g, spread));
                // a taper's apex cap: a canvas distance along a screen direction, as the covector
                // whose screen gradient is that direction
                float2 mApex = float2(dot(ex, apexDir), dot(ey, apexDir));
                u = max(u, AxisSkewBound(mApex, dot(mApex, p) - apexCanvas * length(apexDir) / unitsPerPixel, p,
                                         duvdx, duvdy, unitsPerPixel, f, g, spread));
                float sa = dot(A[0], A[0]);
                float sb = dot(A[0], A[1]);
                float sd = dot(A[1], A[1]);
                float hd = 0.5 * (sa - sd);
                float disc = sqrt(hd * hd + sb * sb);
                float l1 = 0.5 * (sa + sd) + disc;
                float l2 = max(0.5 * (sa + sd) - disc, 0.0);
                float2 v1 = sa >= sd ? float2(l1 - sd, sb) : float2(sb, l1 - sa);
                v1 = dot(v1, v1) > 1e-24 ? normalize(v1) : float2(1.0, 0.0);
                float2 v2 = float2(-v1.y, v1.x);
                float2 w = mul(A, q);
                float2 wr = float2(dot(v1, w), dot(v2, w));
                float2 P = abs(wr);
                float2 ab = max(rb * sqrt(float2(l1, l2)), 1e-6);
                float2 kk = (ab.x * ab.x - ab.y * ab.y) * float2(1.0 / ab.x, -1.0 / ab.y);
                float2 t = float2(0.70710678, 0.70710678);
                [unroll]
                for (int i = 0; i < 3; i++)
                {
                    float2 e = kk * t * t * t;
                    float2 qv = P - e;
                    t = saturate((qv * (length(ab * t - e) / max(length(qv), 1e-12)) + e) / ab);
                    t *= rsqrt(max(dot(t, t), 1e-12));
                }
                float2 nr = sign(wr + 1e-12) * t / ab;          // the ellipse's normal, eigen-frame
                float2 nu = v1 * nr.x + v2 * nr.y;               // ...in the unit-circle space
                float2 mArc = mul(transpose(A), nu);             // ...as a design covector
                float arc = AxisSkewBound(mArc, AxisSupport(mArc, halfSize, rb, dualM), p, duvdx, duvdy,
                                          unitsPerPixel, f, g, spread);
                return max(u, style < 0.5 ? arc : cut);
            }

            // One corner direction's bound, the direction written as m = (1 - s^2, 2 s) for s in 0..1
            // (the half-angle tangent; no trigonometry). q is the point from the corner's centre, rb
            // the corner radius and dualM the squircle's dual exponent.
            float AxisArcBound(float2 q, float rb, float2 f, float s, float dualM)
            {
                float2 m = float2(1.0 - s * s, 2.0 * s);
                float support = pow(pow(m.x, dualM) + pow(m.y, dualM), 1.0 / dualM);
                return (dot(q, m) - rb * support) / length(f * m);
            }

            // The upright Axis distance, as a max of bounds: the edges, then the octagon's cut or the
            // corner arc. A circle arc takes the normal Chatfield's iteration finds on its stretched
            // ellipse; a squircle arc is a golden-section search plus its normal at the point's height.
            #define UISHAPES_AXIS_STEPS 3
            float AxisDistance(float2 p, float2 halfSize, float4 r, float2 f, float2 g, float spread,
                               float style, float expN)
            {
                float rb = p.x > 0.0 ? (p.y > 0.0 ? r.y : r.z) : (p.y > 0.0 ? r.x : r.w);
                float2 a = abs(p);
                // Spread grows each side by spread * f. A corner takes the smaller scale, which is
                // exact when the scales are equal or one is 0 and keeps it round in between.
                float2 grown = max(halfSize + spread * f, 0.001);
                float rbGrown = clamp(rb + spread * min(f.x, f.y), 0.0, min(grown.x, grown.y));
                float2 edges = (a - grown) / g;
                float u = max(edges.x, edges.y);
                float2 q = a - (grown - rbGrown); // from the corner's centre; unclamped, so bounds stay bounds
                float2 qp = max(q, 0.0);
            #ifndef UISHAPES_SQUIRCLE
                // the octagon's cut moves out by spread along its own normal
                float cut = (a.x + a.y - (halfSize.x + halfSize.y - rb) - spread * length(f)) / length(g);
                // the arc in the stretched space: point qp / g, ellipse semi-axes rbGrown / g
                float2 P = qp / g;
                float2 ab = max(rbGrown / g, 1e-6);
                float2 k = (ab.x * ab.x - ab.y * ab.y) * float2(1.0 / ab.x, -1.0 / ab.y);
                float2 t = float2(0.70710678, 0.70710678);
                [unroll]
                for (int i = 0; i < 3; i++)
                {
                    float2 e = k * t * t * t; // the evolute
                    float2 qv = P - e;
                    t = saturate((qv * (length(ab * t - e) / max(length(qv), 1e-12)) + e) / ab);
                    t *= rsqrt(max(dot(t, t), 1e-12));
                }
                float2 n = t / ab; // the ellipse's normal there; its support is |t| = 1
                float arc = (dot(P, n) - 1.0) * rsqrt(max(dot(n, n), 1e-24));
                return max(u, style < 0.5 ? arc : cut);
            #else
                float dualM = expN / max(expN - 1.0, 1e-4);
                float2 nShape = pow(qp / max(max(qp.x, qp.y), 1e-8), max(expN - 1.0, 1.0));
                float2 nEllipse = qp / (g * g);
                // the arc point at the point's own height (x keeps more reach) or width
                bool byRow = g.y < g.x;
                float along = min(byRow ? qp.y : qp.x, rbGrown);
                float across = rbGrown * pow(max(1.0 - pow(along / max(rbGrown, 1e-4), expN), 0.0), 1.0 / expN);
                float2 onArc = byRow ? float2(across, along) : float2(along, across);
                float2 nLine = pow(onArc / max(max(onArc.x, onArc.y), 1e-8), max(expN - 1.0, 1.0));

                float sA = nShape.y / (length(nShape) + nShape.x + 1e-12);
                float sB = nEllipse.y / (length(nEllipse) + nEllipse.x + 1e-12);
                float sC = nLine.y / (length(nLine) + nLine.x + 1e-12);
                float lo = min(sA, sB);
                float hi = max(sA, sB);
                float best = max(max(AxisArcBound(q, rbGrown, g, lo, dualM), AxisArcBound(q, rbGrown, g, hi, dualM)),
                                 AxisArcBound(q, rbGrown, g, sC, dualM));

                const float golden = 0.61803399;
                float x1 = hi - golden * (hi - lo);
                float x2 = lo + golden * (hi - lo);
                float f1 = AxisArcBound(q, rbGrown, g, x1, dualM);
                float f2 = AxisArcBound(q, rbGrown, g, x2, dualM);
                [unroll]
                for (int i = 0; i < UISHAPES_AXIS_STEPS; i++)
                {
                    bool right = f1 < f2; // the maximum lies in [x1, hi]
                    lo = right ? x1 : lo;
                    hi = right ? hi : x2;
                    float xn = right ? lo + golden * (hi - lo) : hi - golden * (hi - lo);
                    float fn = AxisArcBound(q, rbGrown, g, xn, dualM);
                    float nx1 = right ? x2 : xn;
                    float nf1 = right ? f2 : fn;
                    x2 = right ? xn : x1;
                    f2 = right ? fn : f1;
                    x1 = nx1;
                    f1 = nf1;
                }
                return max(u, max(best, max(f1, f2)));
            #endif
            }

            // blurred coverage along x for one horizontal slice of the shape at height y.
            // The gaussian is exact in x for ANY per-slice extent, so the corner style only
            // changes how that extent tapers: a rounded corner follows the circular arc, an
            // octagon's 45-degree facet tapers linearly. The chamfer form collapses to
            // halfSize.x + delta (delta <= 0), since halfSize.x - r + (r + delta) cancels r.
            //
            // `taper` scales the whole design slice across by the fill's width factor w (floored at
            // `wMin`), corner term included, so the blurred shape is exactly the tapered fill.
            // taper 0 with wMin 0 gives w = 1 exactly, so non-tapered shapes are untouched.
            float ShadowX(float x, float y, float sigmaX, float4 r, float2 halfSize, float style,
                          float taper, float wMin, float expN)
            {
                float rL = y > 0.0 ? r.x : r.w; // radius of this slice's left corner
                float rR = y > 0.0 ? r.y : r.z; // radius of this slice's right corner
                float deltaL = min(halfSize.y - rL - abs(y), 0.0);
                float deltaR = min(halfSize.y - rR - abs(y), 0.0);
                float w = max(1.0 + taper * y / halfSize.x, wMin); // must match TaperW
                float baseW = halfSize.x * w;
            #ifdef UISHAPES_SQUIRCLE
                // The squircle's slice extent is as exact as the circle's, and for the same reason:
                // the gaussian is exact in x for ANY per-slice extent, so the corner style only picks
                // how that extent tapers. Solving |x|^n + |y|^n = r^n for x gives
                // r * (1 - |delta/r|^n)^(1/n) - the circle when n = 2, and flatter (a wider slice for
                // the same delta, which is exactly what a squarer corner is) as n rises.
                float tL = saturate(abs(deltaL) / max(rL, 1e-4));
                float tR = saturate(abs(deltaR) / max(rR, 1e-4));
                float curvedL = baseW - w * rL + w * rL * pow(max(1.0 - pow(tL, expN), 0.0), 1.0 / expN);
                float curvedR = baseW - w * rR + w * rR * pow(max(1.0 - pow(tR, expN), 0.0), 1.0 / expN);
            #else
                float curvedL = style < 0.5
                    ? baseW - w * rL + w * sqrt(max(0.0, rL * rL - deltaL * deltaL))
                    : baseW + w * deltaL;
                float curvedR = style < 0.5
                    ? baseW - w * rR + w * sqrt(max(0.0, rR * rR - deltaR * deltaR))
                    : baseW + w * deltaR;
            #endif
                float2 e = Erf(float2(x + curvedL, x - curvedR) * (0.70710678 / sigmaX));
                return 0.5 * (e.x - e.y);
            }

            // Number of y-samples in RoundedShadow's quadrature.
            //
            // The integrand is not smooth, so this converges at only about O(N^-1.4): the slice
            // extent has a SQUARE-ROOT ramp at the shape's tips (at |y| = halfSize.y - e a rounded
            // corner contributes sqrt(e*(2r-e))), and the integration range ends hard there. Too few
            // samples displace the blurred edge, and the error swings as the sample grid slides past
            // the corner, so the band SWELLS AND PINCHES around every rounded or squircle corner
            // while staying clean along the axis-aligned edges. It is worst where the +-3 sigma
            // window straddles a corner.
            //
            // PER MODE, like UISHAPES_CORNER_PASSES, so only the INNER modes pay for the extra
            // samples. The drop shadow and glow run the same maths and carry the same error, but it
            // does not SHOW on them: a drop shadow is a soft falloff onto the background with no hard
            // reference edge beside it, so a sub-unit displacement of a gradient reads as nothing.
            // The inner shadow's band sits directly against the fill's hard edge and is multiplied by
            // Intensity, which turns the same error into a visible bulge.
            //
            // A sample is roughly 37 statements upright and 77 skewed, the skew figure doubled by the
            // taper branch, which Unity's flattened output never skips. Lower this if that cost
            // matters more than the corner quality; do not raise it lightly. Judge any change against
            // an UNTRUNCATED reference: the uniform rule's error partly cancels the +-3 sigma mass
            // loss, so a rule that fits the truncated integral better can be worse in practice.
            #if defined(UISHAPES_MODE_INNER) || defined(UISHAPES_MODE_FILLINNER)
                #define UISHAPES_SHADOW_SAMPLES 6
            #else
                #define UISHAPES_SHADOW_SAMPLES 4
            #endif

            // gaussian blur of a rounded / chamfered rect: exact in x, numerically integrated in y.
            // sigmaX/sigmaY may differ so the blur can be pre-stretched in uv0 to render ISOTROPIC
            // after the skew shear (an axis-aligned-ellipse approximation - it drops the shear's
            // cross term / tilt). style: 0 rounded / 1 octagon, forwarded to the slice extent.
            // taper, wMin: 0 for a rectangle / parallelogram; non-zero blurs the real tapered shape
            // (see ShadowX).
            float RoundedShadow(float2 p, float2 halfSize, float4 r, float sigmaX, float sigmaY,
                                float style, float taper, float wMin, float expN)
            {
                float low = p.y - halfSize.y;
                float high = p.y + halfSize.y;
                float start = clamp(-3.0 * sigmaY, low, high);
                float end = clamp(3.0 * sigmaY, low, high);

                float dy = (end - start) / UISHAPES_SHADOW_SAMPLES;
                float y = start + dy * 0.5;
                float value = 0.0;
                [unroll]
                for (int i = 0; i < UISHAPES_SHADOW_SAMPLES; i++)
                {
                    value += ShadowX(p.x, p.y - y, sigmaX, r, halfSize, style, taper, wMin, expN) * Gaussian(y, sigmaY) * dy;
                    y += dy;
                }
                return value;
            }

            // Drop-shadow / glow / inner-shadow of a tapered shape, blurred in the un-sheared uv0 frame
            // where the shape is a symmetric TRAPEZOID and the map to canvas is a pure shear (which the
            // anisotropic sigma handles exactly). This blurs the actual pointed shape - like the octagon
            // path does with its chamfer - instead of warping a rectangle's shadow, whose tip pinched
            // thin. Well-conditioned: uv0 is linear in screen, so no metric blow-up at the tip.
            //   uv0    fragment position in the un-sheared frame (== IN.p.xy relative to center)
            //   d0x/d0y  screen derivatives of uv0 (clean); carry the pure shear for ShadowSigma
            //   offset   the shadow's canvas-space Distance offset (un-sheared here)
            float TaperShadow(float2 uv0, float2 halfSize, float4 radii, float2 sigma,
                              float2 d0x, float2 d0y, float style, float taper, float axis,
                              float2 offset, float expN, float minSigma)
            {
                float2 sg = ShadowSigma(sigma, d0x, d0y, minSigma);

                // The two axes are the SAME integral with x and y swapped, so they SELECT their
                // arguments and share one RoundedShadow call. Two calls compile the quadrature loop
                // twice, and Unity's Metal output is fully flattened, so every fragment runs both.
                // With the taper branch below that is three copies of the loop in every skewed
                // variant. The selects are on `axis`, a per-quad constant.
                bool horizontal = axis < 0.5; // horizontal: sides slant, integrate over y as usual

                // recover the shear from uv0's derivatives (uv0 = M^-1 * canvas, M = [[1,shear],[0,1]],
                // so d0y = M^-1*(0,k) = (-shear*k, k)); un-shear the canvas offset into the uv0 frame
                float shear = horizontal
                    ? -d0y.x / (abs(d0y.y) > 1e-6 ? d0y.y : 1e-6)
                    : -d0x.y / (abs(d0x.x) > 1e-6 ? d0x.x : 1e-6);
                float2 e = horizontal
                    ? uv0 - float2(offset.x - shear * offset.y, offset.y)
                    : uv0 - float2(offset.x, offset.y - shear * offset.x);

                // vertical: sides slant along y, so transpose - swap x/y (coord, half size, sigma). The
                // swap is a mirror, not a rotation: TL and BR trade places, TR and BL stay.
                float2 ep = horizontal ? e : e.yx;
                float2 hs = horizontal ? halfSize : halfSize.yx;
                float4 rr = horizontal ? radii : radii.zyxw;
                float2 sxy = horizontal ? sg : sg.yx;
                return RoundedShadow(ep, hs, rr, sxy.x, sxy.y, style, taper, TaperWMin(hs.x, hs.y), expN);
            }

            // RoundedShadow sampled along whichever axis blurs LESS (`order`: the blur before skew
            // correction; equal keeps the plain orientation). Slices sharp across and far apart show
            // as steps around a corner.
            float AxisShadow(float2 p, float2 halfSize, float4 r, float2 sigma, float2 order,
                             float style, float expN)
            {
            #ifdef UISHAPES_AXIS
                // transposed: swap x and y, and the corners TL TR BR BL become BR TR TL BL
                bool swap = order.x < order.y;
                return RoundedShadow(swap ? p.yx : p, swap ? halfSize.yx : halfSize,
                    swap ? r.zyxw : r, swap ? sigma.y : sigma.x, swap ? sigma.x : sigma.y,
                    style, 0.0, 0.0, expN);
            #else
                return RoundedShadow(p, halfSize, r, sigma.x, sigma.y, style, 0.0, 0.0, expN);
            #endif
            }

            // params2.x means one of two things depending on the variant, so read it through these
            // rather than directly: outside UISHAPES_SQUIRCLE it is the packed style flag (0 rounded /
            // 1 octagon) and the exponent is the constant 2 (which every squircle-aware branch is
            // compiled out of anyway); inside it, the style is known and the slot carries the
            // exponent. Both forms substitute literally, so the non-squircle variants keep compiling
            // exactly the expressions they always did.
        #ifdef UISHAPES_SQUIRCLE
            #define SHAPE_STYLE 0.0
            #define SHAPE_EXP   IN.params2.x
        #else
            #define SHAPE_STYLE IN.params2.x
            #define SHAPE_EXP   2.0
        #endif

        #ifdef UISHAPES_TRACE_TEX
            // The picture's own signed distance at a design-space point, in design units.
            //
            // The field holds texels divided by its own width, so one unit of it is that many
            // texels, and a texel is a known number of design units: the span the field covers over
            // its resolution. The geometric mean of the two axes keeps a sprite drawn at a stretched
            // aspect even-handed, and is exact whenever it is not stretched.
            //
            // Do NOT normalise by the screen gradient of the sampled value instead. Past the rect
            // every fragment clamps to the same border texel, so that gradient collapses to zero and
            // the distance runs away, which cuts every effect off at the rect's edge.
            // The signed distance to the picture's silhouette, in design units.
            float TraceDistance(float2 pp, float2 halfSize, float4 rect)
            {
                float2 uv = rect.xy + (pp / (2.0 * halfSize) + 0.5) * rect.zw;
                float2 cl = clamp(uv, 0.0, 1.0);
                // Explicit level 0: the field carries no mips, and the two call sites sample at
                // different coordinates, where an implicit derivative would be meaningless.
                float raw = tex2Dlod(_MainTex, float4(cl, 0, 0)).r;

                float2 span = 2.0 * halfSize / max(abs(rect.zw), 1e-6);
                float2 size = max(_MainTex_TexelSize.zw, 1.0);
                float d = raw * sqrt(span.x * span.y * size.x / size.y);

                // Past the field's own rect the sampler can only repeat its border, so add the step
                // back from the clamped point. Exact whenever the nearest part of the picture lies
                // inside that rect.
                d += length((uv - cl) * span);

                // The picture is drawn clipped to the shape's rect, so the silhouette an effect
                // follows is the picture INTERSECTED with that rect. Corners are not included: a
                // traced quad spends uv1 on the field's region and carries no radii.
                float2 q = abs(pp) - halfSize;
                return max(d, min(max(q.x, q.y), 0.0) + length(max(q, 0.0)));
            }

            // The field's design-space direction at pp for AxisReach, as a forward difference from its
            // value d0 there. Never use ddx/ddy: a bilinear field's screen derivative jumps between
            // texels, which reads as a dotted edge wherever the two axes blur differently.
            float2 TraceDirection(float2 pp, float d0, float2 halfSize, float4 rect, float unitsPerPixel)
            {
                float2 span = 2.0 * halfSize / max(abs(rect.zw), 1e-6);
                float2 size = max(_MainTex_TexelSize.zw, 1.0);
                float step = max(2.0 * sqrt(span.x * span.y / (size.x * size.y)), 2.0 * unitsPerPixel);
                return float2(TraceDistance(pp + float2(step, 0.0), halfSize, rect),
                              TraceDistance(pp + float2(0.0, step), halfSize, rect)) - d0;
            }
        #endif

            fixed4 frag(v2f IN) : SV_Target
            {
                float2 baseHalf = max(IN.p.zw, 0.001);
            #ifdef UISHAPES_TRACE_TEX
                // uv1 carries the field's region on the shape's rect, as (uMin, vMin, uSize, vSize):
                // a traced quad takes its silhouette from the field and has no corner radii to send.
                float4 traceRect = IN.radii;
                float4 baseRadii = float4(0, 0, 0, 0);
            #else
                float4 baseRadii = ClampRadii(IN.radii, baseHalf);
            #endif
            #ifdef UISHAPES_AXIS
                float2 sigmaRaw = IN.params0.yx; // the blur along the shape's x and y axes
            #else
                float2 sigmaRaw = IN.params0.yy; // no Axis: one blur, so the compiler can share work
            #endif
                float2 sigma2 = max(sigmaRaw, 0.0001);
                // the Axis as x/y scales (one of them is 1) and the full blur they scale
                float sigmaFull = max(sigma2.x, sigma2.y);
                // Divide the UNFLOORED sigmas: the floor above opens a closed axis at Radius 0. The
                // result is floored so the stretched corner stays within what AxisDistance solves in float.
                float2 axisF = max(sigmaRaw / sigmaFull, 0.005);
                float spread = IN.params0.z;

            #ifndef UISHAPES_PROJECTIVE
                // Upright variant: uv0 IS the design coordinate (no taper to divide out) and the
                // shear Jacobian is the identity - the whole DesignCoord / taper-derivative block
                // compiles away. The raw screen derivatives are kept: they are nearly free and the
                // outline / fwidth clamps below still read them.
                float taperW = 1.0;
                float2 p = IN.p.xy;
                float2 du0dx = ddx(IN.p.xy);
                float2 du0dy = ddy(IN.p.xy);
                float2 duvdx = du0dx;
                float2 duvdy = du0dy;
            #else
                // The design-space coordinate every SDF below is written in. Identical to uv0 for an
                // untapered shape; a trapezoid has to divide the taper back out here rather than let
                // uv0 interpolate, since a trapezoid is projective and linear interpolation creases
                // it along the quad's diagonal. Computed ONCE - every effect reads p, so they all
                // follow from this single line.
                float taperW;
                float2 p = DesignCoord(IN.p.xy, baseHalf, IN.params1.z, IN.params1.w, taperW);

                // screen derivatives of the design coord carry the skew metric, used by the outline,
                // bevel and shadow to keep their band / blur a uniform canvas-space thickness.
                //
                // For a plain shear (taper 0) the design coord IS uv0, so ddx/ddy of it are fine and
                // constant per quad. Under a taper it is uv0 / w, and w is FLOORED (TaperW) - a kink -
                // so a finite difference ddx(p) straddling that kink reports a wildly stretched metric.
                // The shadow / glow derive their blur radius from it (ShadowSigma), and a single
                // over-large sigma on the kink band smeared the gaussian into a striated fan straight
                // up out of the tip, worse the higher the Intensity. So build the Jacobian ANALYTICALLY
                // instead: uv0 is linear in screen, so its own derivatives are clean, and the taper's
                // contribution is the exact quotient rule, with dw = 0 where w sits on its floor. This
                // is the true metric everywhere - no kink spike - and reduces to ddx/ddy(uv0) exactly
                // when there is no taper, so a shear (up to the full 80-degree slant) is untouched.
                float2 du0dx = ddx(IN.p.xy);
                float2 du0dy = ddy(IN.p.xy);
                float2 duvdx, duvdy;
                if (IN.params1.z != 0.0)
                {
                    bool horiz = IN.params1.w < 0.5;
                    float halfU = max(horiz ? baseHalf.x : baseHalf.y, 0.0001);
                    float wMinv = horiz ? TaperWMin(baseHalf.x, baseHalf.y)
                                        : TaperWMin(baseHalf.y, baseHalf.x);
                    float slide = horiz ? IN.p.y : IN.p.x;
                    float natural = 1.0 + IN.params1.z * slide / halfU;
                    // d(w)/d(slide): the taper's slope where w is live, zero where it rests on the floor
                    float dwds = natural > wMinv ? IN.params1.z / halfU : 0.0;
                    float w2 = taperW * taperW;
                    if (horiz)
                    {
                        duvdx = float2((du0dx.x * taperW - IN.p.x * dwds * du0dx.y) / w2, du0dx.y);
                        duvdy = float2((du0dy.x * taperW - IN.p.x * dwds * du0dy.y) / w2, du0dy.y);
                    }
                    else
                    {
                        duvdx = float2(du0dx.x, (du0dx.y * taperW - IN.p.y * dwds * du0dx.x) / w2);
                        duvdy = float2(du0dy.x, (du0dy.y * taperW - IN.p.y * dwds * du0dy.x) / w2);
                    }
                }
                else
                {
                    duvdx = du0dx; // == ddx(p), ddy(p) with no taper (p == uv0)
                    duvdy = du0dy;
                }
            #endif

            #ifdef UISHAPES_TRACE_TEX
                float dTrace = TraceDistance(p, baseHalf, traceRect);
                // One screen pixel in design units. A normalised distance field steps by exactly
                // that per pixel, so every ramp below is denominated in it.
                float traceUnitsPerPixel =
                    sqrt(max(abs(duvdx.x * duvdy.y - duvdx.y * duvdy.x), 1e-12));

                // The picture's own coverage, read SEPARATELY and with tex2D rather than an explicit
                // level. An effect drawn ON the picture has to fade as the picture fades, or the
                // rest of the picture's edge shows past the effect as a pale rim. The picture goes
                // through the sprite's mip chain whenever the shape is smaller than the sprite, so
                // the field's coverage goes through its own by the same derivatives. The DISTANCE
                // must not: a blurred distance rounds off every corner.
                float2 traceCoverRaw = traceRect.xy + (p / (2.0 * baseHalf) + 0.5) * traceRect.zw;
                float2 traceCoverUV = clamp(traceCoverRaw, 0.0, 1.0);
                float2 traceCoverQ = abs(p) - baseHalf;
                float traceAlpha = tex2D(_MainTex, traceCoverUV).g
                                 * step(max(traceCoverQ.x, traceCoverQ.y), 0.0)
                                 * step(length(traceCoverRaw - traceCoverUV), 1e-6);

                // The same coverage reaching a pixel further out, for the effects that FILL the
                // picture rather than sit on its edge. The picture is drawn from the sprite and an
                // effect from the field, and the two ramps never agree to the last fraction, so a
                // mask cut at the picture's own coverage falls short and leaves that rim. Covering
                // it is the safe direction: what spills lands on background the effect is already
                // fading over.
                float traceFill = max(traceAlpha,
                    1.0 - smoothstep(-0.5 * traceUnitsPerPixel, 0.5 * traceUnitsPerPixel,
                                     dTrace - traceUnitsPerPixel));
            #endif

            #if defined(UISHAPES_MODE_SHADOW) || defined(UISHAPES_MODE_FILL) || defined(UISHAPES_MODE_BEVEL) \
             || defined(UISHAPES_MODE_GLOW) || defined(UISHAPES_MODE_FILLINNER)
                // gradient ops must stay outside the branches; mode is constant per quad anyway.
                // corner style (params2.x) picks a rounded arc or a 45-degree chamfer (octagon), or,
                // in the squircle variant, a superellipse arc of the exponent that slot carries; the
                // single dBase feeds fill AA, the shadow knockout and the bevel band. The inner
                // shadow and outline variants build their own SDFs and skip this block entirely.
            #ifdef UISHAPES_SQUIRCLE
                // refined: dBase also drives the bevel's band, which is wide enough to see the
                // first-order field's bowing (see SquircleSDF)
                float rbBase = p.x > 0.0 ? (p.y > 0.0 ? baseRadii.y : baseRadii.z)
                                         : (p.y > 0.0 ? baseRadii.x : baseRadii.w);
                float2 rABase = max(rbBase.xx, 1e-3);
                float dBase = SquircleSDF(abs(p) - baseHalf + rbBase, rABase, SHAPE_EXP);
            #else
                float dBase = IN.params2.x < 0.5
                    ? RoundedBoxSDF(p, baseHalf, baseRadii)
                    : ChamferBoxSDF(p, baseHalf, baseRadii);
            #endif

                // dBase above is a DESIGN-space distance, and its edge ramp divides by fwidth to get
                // pixels. That works for a shear, whose metric is uniform, but a taper stretches
                // design space by 1/w - about 30x per pixel near a steep tip. Both dBase and its
                // fwidth blow up there, and the ratio does NOT cancel: fwidth is dominated by the
                // stretched axis while the distance is dominated by the un-stretched one, so
                // saturate(0.5 - d / fw) came back around 0.4 for pixels that are several pixels
                // clear of the shape - a faint smear off each corner of the tip. (Not the corner
                // radius: it showed identically at radius 0 and radius 6.)
                //
                // Measure in CANVAS space instead, which is the metric the ramp is denominated in:
                // the same treatment, and for the same reason, as the inner shadow's mask.
                // Gated on taper != 0, so a shear or an upright shape keeps the exact previous field.
                //
                // The measure is the GRADIENT MAGNITUDE, not fwidth. fwidth is |ddx| + |ddy|, which
                // is the true magnitude only when the edge runs along a screen axis and over-reads it
                // by up to sqrt(2) at 45 degrees - so every ramp denominated in it is widest exactly
                // on a corner arc and narrowest on the straight edge that arc joins. That shows up
                // three ways at once: an outline reads thinner and softer around its corners than
                // along its sides, a corner's anti-aliasing is softer than the edge it meets, and a
                // shape's edges pulse in and out of softness as it turns. length() is the same value
                // at every orientation, and costs one rsqrt over fwidth.
                //
                // The gradient is also a finite difference, so where the SDF KINKS the 2x2 quad
                // straddles the crease and reports a slope larger than the field really has. The
                // field is a distance function, so its design-space gradient is at most 1, which
                // bounds the true per-pixel change by |duvdx| + |duvdy|; clamping to that is a no-op
                // on every straight edge and arc and only bites on the crease.
                float2 gBase = float2(ddx(dBase), ddy(dBase));
                float fwBase = max(min(length(gBase), length(duvdx) + length(duvdy)), 0.0001);
            #ifdef UISHAPES_PROJECTIVE
            #if defined(UISHAPES_MODE_GLOW) && defined(UISHAPES_SKEW)
                // The glow's falloff is denominated in CANVAS units, so its distance has to be too -
                // and unlike the coverage consumers below, that is true for a plain shear and not
                // only for a taper. Design-space distance under a 45-degree shear is stretched by
                // up to sMax, which would render the glow visibly wider on the slanted edges.
                {
            #else
                if (IN.params1.z != 0.0)
                {
            #endif
                    float scaleBase;
                    dBase = SkewCorrectedSDF(p, baseHalf, baseRadii, duvdx, duvdy, du0dx, du0dy,
                                             SHAPE_STYLE, 0.0, taperW, IN.params1.z, IN.params1.w, SHAPE_EXP, scaleBase);
                    fwBase = max(scaleBase, 0.0001);   // one pixel, in canvas units
                    gBase = float2(ddx(dBase), ddy(dBase));
                }
            #endif
            #ifdef UISHAPES_TRACE_TEX
                // Hand the picture's distance to everything downstream. dBase is the single field
                // the glow's falloff, the shadow and glow knockout and the bevel's band all read,
                // so replacing it here is what makes them follow the picture. The screen-derivative
                // normalisation already put it in design units, and a normalised field's step per
                // pixel IS the size of a pixel, so fwBase comes from the same factor rather than
                // from fwidth, whose second difference would be noisy.
                dBase = dTrace;
                fwBase = max(traceUnitsPerPixel, 0.0001);
                gBase = float2(ddx(dBase), ddy(dBase));
            #endif
                // The bevel band's outer trim, and the ONLY consumer of this. It has to be the
                // coverage the FILL draws with, not a centred ramp of its own: the fill's edge
                // carries a constant quarter-pixel bias (see EdgeCoverageT), so a centred ramp ends
                // a quarter pixel short of it and the outermost partly covered pixel gets fill and
                // no bevel - a rim of bare fill colour outside the band, worst where the bevel is
                // most contrasted. Matching the fill exactly leaves nothing between them.
                //
                // This does NOT shift the band, which comes from dBase and the bevel width; it only
                // says where the band stops. Do not narrow the ramp instead - that would harden the
                // trim without closing the gap.
                float insideBase = EdgeCoverage(dBase, fwBase, gBase, _EdgeSoftness);
            #ifdef UISHAPES_TRACE_TEX
                insideBase = traceFill;    // fade the band with the picture, not with an isoline
            #endif
            #if defined(UISHAPES_MODE_SHADOW) || defined(UISHAPES_MODE_GLOW)
                // Knockout mask for the drop shadow and the glow - NOT insideBase, and this is the
                // whole reason the two are separate values.
                //
                // The knockout erases the effect behind the shape so a transparent fill cannot show
                // it through. Its ramp must NOT be insideBase, the coverage the fill draws with:
                // the two quads blend INDEPENDENTLY, so on a partly covered edge pixel the fill
                // contributes c and the effect only (1 - c) of its own colour on top of whatever is
                // behind, and the two never add back to a covered pixel. That leaves a sub-pixel
                // band along every silhouette where neither layer is fully present and the
                // background shows through: a thin dark line between the shape and its glow or drop
                // shadow, worst on curves and slants. The perceptual premultiply then multiplies the
                // damage, because a knockout alpha is gamma-premultiplied along with the artistic
                // opacity.
                //
                // So the knockout must not begin until the fill's own coverage is COMPLETE. The fill
                // saturates at the pixel centre on an axis-aligned edge (EdgeCoverage) and half a
                // pixel in on every other edge, so the ramp starts at the later of the two, half a
                // pixel inside, and finishes a pixel in. Everything it erases is behind solid fill,
                // and the effect stays whole wherever the fill is partial.
                //
                // The cost is that a see-through fill shows the effect through its outermost pixel,
                // fading out over the next half. That is the safe direction to be wrong in, because
                // it paints onto the SHAPE rather than onto the BACKGROUND, where it would read as
                // an unwanted outline. Do not push this mask back out to the edge; that restores the
                // seam.
                float knockBase = saturate(-2.0 * dBase / fwBase - 1.0);
            #endif
                // Screen gradient of the FINAL field (after any skew correction), for the seam-free
                // edge rule - see EdgeCoverage. gBase was retaken alongside every override above, so
                // it reads the same dBase every consumer below does and the derivatives are paid for
                // once; each of those overrides is uniform per quad, so the 2x2 derivative quad is
                // never split.
                float2 gradBase = gBase;
            #endif // dBase consumers (shadow / fill / bevel)

                // linear color gradient across the rect: project onto the direction, normalized by
                // the rect's extent along it. Single color arrives as two identical colors.
                float2 gdir = IN.worldPosition.zw;
                float gext = max(dot(abs(gdir), baseHalf), 0.0001);
                float gt = saturate(0.5 + 0.5 * dot(p, gdir) / gext);
                // endpoints arrive in gamma space (see vert); blend there and keep tint.rgb in
                // gamma all the way to the premultiply below (converted to linear at the end)
            #ifdef UISHAPES_MODE_FILLINNER
                // The packed pair (uv3.zw) carries ONE colour, and this mode has two to deliver, so
                // it carries whichever of them the shape actually needs: the inner shadow's own
                // colour when the fill is solid, or the fill's gradient end colour when the fill is
                // a gradient - in which case the shadow is opaque black and needs no channel at all
                // (UIShape.IsInnerShadowMerged refuses to merge anything else). params2.y is the
                // knockout slot, which this mode does not use, and says which one arrived.
                // The channel-less shadow reads its alpha from the vertex colour, which is the only
                // route a parent CanvasGroup's alpha takes into the shader. The merge gate requires
                // an opaque gradient start alongside an opaque black shadow, so that alpha is 1
                // times the group's, and a shape under no group gets exactly 1.
                float shadowInPair = IN.params2.y;
                fixed4 fillEnd = lerp(IN.color2, IN.color, shadowInPair);
                fixed4 tint = lerp(IN.color, fillEnd, gt);
                fixed4 shadowCol = lerp(fixed4(0, 0, 0, IN.color.a), IN.color2, shadowInPair);
                float mergedS;
            #else
                fixed4 tint = lerp(IN.color, IN.color2, gt);
            #endif

                float alpha;
                // Spread offset shared by the two shadow modes: the half size moves by exactly
                // `spread` for either corner style, but the corner term does not - offsetting a
                // circular arc grows its radius 1:1, while offsetting a 45-degree chamfer moves
                // the cut plane out by spread*sqrt(2), a chamfer size of r + spread*(2 - sqrt(2)).
                // A squircle takes the 1:1 growth: the true offset curve of a superellipse is not
                // itself a superellipse, and matching its radius at the axes (where the arc meets the
                // straight edges, and where any mismatch would show as a kink) is the right
                // first-order fit - the same kind of approximation rEff makes for the sheared arc.
            #if defined(UISHAPES_MODE_SHADOW) || defined(UISHAPES_MODE_INNER) || defined(UISHAPES_MODE_FILLINNER)
            #ifdef UISHAPES_SQUIRCLE
                float rSpread = spread;
            #else
                float rSpread = spread * lerp(1.0, 0.58578644, IN.params2.x);
            #endif
            #ifdef UISHAPES_AXIS
                // An Axis scales the spread per side; the corners take the smaller scale, which keeps
                // them round rather than reproducing the ellipse the true growth would give.
                float2 spreadXY = spread * axisF;
                rSpread *= min(axisF.x, axisF.y);
            #else
                float2 spreadXY = spread.xx;
            #endif
                // blur radii kept isotropic in canvas space (the skew variant corrects them; the
                // upright variant reduces to (sigma, sigma) - see ShadowSigma)
                float sigmaFloor = ShadowSigmaFloor(duvdx, duvdy);
                float2 shadowSigma = ShadowSigma(sigma2, duvdx, duvdy, sigmaFloor);
            #endif
            #ifdef UISHAPES_MODE_GLOW
                {
                    // Distance-field glow: a uniform OFFSET of the silhouette rather than a
                    // gaussian blur of it, so the falloff's level sets stay parallel to the shape at
                    // every corner radius and corner style.
                    //
                    // Along a straight edge this is not an approximation of a blur, it IS the blur:
                    // 0.5 * erfc(d / (sigma * sqrt2)) is exactly the gaussian-blurred step edge, so
                    // edges render identically and only corners move. A blur pulls a CONVEX boundary
                    // inward by about sigma^2 * k / 2 (k = the corner's curvature), which is zero
                    // along an edge but not at a corner, and reads as "the glow is a rounder shape
                    // than the fill", worst wherever Intensity > 1 saturates the edges but not the
                    // corners.
                    //
                    // Spread is an exact dilation here, which also retires the first-order rSpread
                    // fit the blur path needs for the octagon and the squircle.
                    //
                    // dBase is already the shape's distance (the knockout below needs it) and the
                    // glow has no Distance offset of its own, so the whole effect is one Erf on a
                    // value the fragment had computed anyway.
                    float dGlow = dBase;
                    float apexCanvas = -1e9;        // the taper's apex cap, as a canvas distance...
                    float2 apexDir = float2(0.0, 1.0); // ...along this screen direction
            #ifdef UISHAPES_PROJECTIVE
                    if (IN.params1.z != 0.0)
                    {
                        // Cap the shape at the taper's APEX. TaperW is FLOORED, so past the pinch the
                        // two slanted edges stop converging and run parallel one floor-width apart -
                        // the distance field therefore contains a thin sliver continuing out beyond
                        // the tip. The fill never shows it (its coverage is cut there), and no band
                        // before this one was wide enough to reach it, but the glow reads the field a
                        // full radius out and rendered that sliver as a hairline spike straight out of
                        // the apex, at any taper steep enough to pinch (clean at 20 degrees, visible
                        // at 45 and 70).
                        //
                        // The body lies entirely on one side of the line through the apex, so that
                        // line's distance is a valid LOWER bound everywhere - exactly the same
                        // discipline as the corner candidates, and therefore incapable of pushing the
                        // field out past the shape anywhere else. Beyond the apex it is the value that
                        // wins, which caps the sliver; on the shape it is negative and inert.
                        //
                        // `natural` is the UNFLOORED width factor (0 exactly at the apex), rebuilt
                        // here the same way the Jacobian block above rebuilds it. Its screen gradient
                        // comes from uv0's RAW derivatives, which are clean by construction - never
                        // from the recovered design coordinate, whose slope is only right on the edge.
                        bool tHoriz = IN.params1.w < 0.5;
                        float tHalfU = max(tHoriz ? baseHalf.x : baseHalf.y, 0.0001);
                        float tSlide = tHoriz ? IN.p.y : IN.p.x;
                        float natural = 1.0 + IN.params1.z * tSlide / tHalfU;
                        // Distance from the apex plane in design SLIDE units, NEGATIVE on the shape
                        // and positive beyond the apex. abs() on the taper is load-bearing: natural
                        // rises away from the apex whichever way the shape leans, so dividing by the
                        // SIGNED taper flips the whole test for a negative one - which read as the
                        // glow vanishing entirely on every shape tapering the other way.
                        float dSlide = -natural * tHalfU / abs(IN.params1.z);
                        // ...converted to canvas units: the slide coordinate's screen gradient gives
                        // pixels, and fwBase is one pixel in canvas units (scaleBase, set above).
                        float2 slideGrad = tHoriz ? float2(du0dx.y, du0dy.y) : float2(du0dx.x, du0dy.x);
                        float slideLen = max(length(slideGrad), 1e-6);
                        dGlow = max(dGlow, dSlide / slideLen * fwBase);
                        apexCanvas = dSlide / slideLen * fwBase;
                        apexDir = slideGrad;
                    }
            #endif
            #ifndef UISHAPES_AXIS
                    float sigmaGlow = max(sigmaFull, UISHAPES_MIN_SIGMA_PX * fwBase);
                    float2 tGlow = ((dGlow - spread) / (1.41421356 * sigmaGlow)).xx;
                    alpha = saturate(0.5 * (1.0 - Erf(tGlow).x));
            #else
                    // An Axis grows the shape by an ellipse instead of a circle (see AxisDistance). A
                    // traced glow has no shape to take a support from, so it scales by the ellipse's
                    // reach along the field's direction, which is exact on straight edges only.
                    float2 blurF = max(axisF, UISHAPES_MIN_SIGMA_PX * fwBase / sigmaFull);
            #if defined(UISHAPES_TRACE_TEX) || defined(UISHAPES_PROJECTIVE)
            #ifdef UISHAPES_TRACE_TEX
                    float2 glowDir = TraceDirection(p, dTrace, baseHalf, traceRect, traceUnitsPerPixel);
            #else
                    float2 glowDir = AxisDirection(gBase, duvdx, duvdy);
            #endif
            #ifdef UISHAPES_TRACE_TEX
                    float dAxis = (dGlow - spread * AxisReach(axisF, glowDir)) / AxisReach(blurF, glowDir);
            #else
                    float dAxis = AxisDistanceSkewed(p, baseHalf, baseRadii, axisF, blurF, spread, SHAPE_STYLE,
                        SHAPE_EXP, glowDir, duvdx, duvdy, fwBase, apexCanvas, apexDir);
            #endif
            #else
                    float dAxis = AxisDistance(p, baseHalf, baseRadii, axisF, blurF, spread, SHAPE_STYLE, SHAPE_EXP);
            #endif
                    float2 tAxis = (dAxis / sigmaFull / 1.41421356).xx;
                    alpha = saturate(0.5 * (1.0 - Erf(tAxis).x));
            #endif
                    // automatic knockout: erase the part behind the (unfilled) shape, starting
                    // where the fill is already solid (see knockBase)
                    alpha *= 1.0 - knockBase * IN.params2.y;
                }
            #elif defined(UISHAPES_MODE_SHADOW) // drop shadow
                {
            #ifdef UISHAPES_TRACE_TEX
                    // Following the picture turns the shadow into a uniform OFFSET of its silhouette,
                    // which is the erfc falloff the glow already runs, so no gaussian quadrature is
                    // needed. Distance moves the sample; Spread is then an exact dilation.
                    float dShadow = TraceDistance(p - IN.params1.xy, baseHalf, traceRect);
            #ifndef UISHAPES_AXIS
                    float sigmaShadow = max(sigmaFull, UISHAPES_MIN_SIGMA_PX * fwBase);
                    alpha = saturate(0.5 * (1.0 - Erf(((dShadow - spread) / (1.41421356 * sigmaShadow)).xx).x));
            #else
                    float2 shadowDir = TraceDirection(p - IN.params1.xy, dShadow, baseHalf, traceRect,
                        traceUnitsPerPixel);
                    float2 shadowBlurF = max(axisF, UISHAPES_MIN_SIGMA_PX * fwBase / sigmaFull);
                    float2 tShadowAxis = ((dShadow - spread * AxisReach(axisF, shadowDir))
                        / (1.41421356 * sigmaFull * AxisReach(shadowBlurF, shadowDir))).xx;
                    alpha = saturate(0.5 * (1.0 - Erf(tShadowAxis).x));
            #endif
            #else
                    float2 halfSize = max(baseHalf + spreadXY, 0.001);
                    float4 radii = ClampRadii(max(baseRadii + rSpread, 0.0), halfSize);
            #ifdef UISHAPES_PROJECTIVE
                    // A tapered shape blurs the real trapezoid in uv0 space (well-conditioned, a proper
                    // pointed-tip cap); a plain rect / parallelogram keeps the original warped path.
                    alpha = IN.params1.z == 0.0
                        ? AxisShadow(p - IN.params1.xy, halfSize, radii,
                            shadowSigma, sigma2, SHAPE_STYLE, SHAPE_EXP)
                        : TaperShadow(IN.p.xy, halfSize, radii, sigma2, du0dx, du0dy,
                            SHAPE_STYLE, IN.params1.z, IN.params1.w, IN.params1.xy, SHAPE_EXP, sigmaFloor);
            #else
                    alpha = AxisShadow(p - IN.params1.xy, halfSize, radii,
                        shadowSigma, sigma2, SHAPE_STYLE, SHAPE_EXP);
            #endif
            #endif
                    // automatic knockout: erase the part behind the (unfilled) shape, starting
                    // where the fill is already solid (see knockBase)
                    alpha *= 1.0 - knockBase * IN.params2.y;
                }
            #elif defined(UISHAPES_MODE_INNER) // inner shadow
                {
            #ifdef UISHAPES_TRACE_TEX
                    // The same offset silhouette as the traced drop shadow, kept inside the picture
                    // by the picture's own coverage. Spread SHRINKS an inner shadow, so it adds to
                    // the distance here where the drop shadow subtracts.
                    float dInner = TraceDistance(p - IN.params1.xy, baseHalf, traceRect);
            #ifndef UISHAPES_AXIS
                    float sigmaInner = max(sigmaFull, UISHAPES_MIN_SIGMA_PX * traceUnitsPerPixel);
                    float shadow = saturate(0.5 * (1.0 - Erf(((dInner + spread) / (1.41421356 * sigmaInner)).xx).x));
            #else
                    float2 innerDir = TraceDirection(p - IN.params1.xy, dInner, baseHalf, traceRect,
                        traceUnitsPerPixel);
                    float2 innerBlurF = max(axisF, UISHAPES_MIN_SIGMA_PX * traceUnitsPerPixel / sigmaFull);
                    float2 tInnerAxis = ((dInner + spread * AxisReach(axisF, innerDir))
                        / (1.41421356 * sigmaFull * AxisReach(innerBlurF, innerDir))).xx;
                    float shadow = saturate(0.5 * (1.0 - Erf(tInnerAxis).x));
            #endif
                    alpha = (1.0 - shadow) * traceFill;
            #else
                    // The mask's edge field, measured in CANVAS space, not in the un-sheared uv0 that
                    // dBase lives in. The ramp is denominated in PIXELS; dBase / fwBase only means
                    // that where the uv0 metric is the screen metric. Under skew it does not: dBase's
                    // level sets are circles around the corner POINT in uv0, and the shear maps those
                    // to ellipses stretched by up to sMax^2, so the ramp reaches several pixels
                    // sideways out of each sharp corner - a stray dot, saturated to full colour by the
                    // shadow's intensity. Only the four corners show it: along an edge the two metrics
                    // agree. Round join (allowMiter = 0), see SkewCorrectedSDF.
                    float maskScale;
                    float dMask = SkewCorrectedSDF(p, baseHalf, baseRadii, duvdx, duvdy, du0dx, du0dy,
                                                   SHAPE_STYLE, 0.0, taperW, IN.params1.z, IN.params1.w, SHAPE_EXP, maskScale);
                    // In uv0 units: p equals uv0 wherever AxisShadow runs, and TaperShadow reads uv0.
                    float2 edgeShift = InnerShadowEdgeShift(dMask, maskScale, float2(ddx(dMask), ddy(dMask)),
                                                            du0dx, du0dy, 1.0);

                    float2 innerHalf = max(baseHalf - spreadXY, 0.001);
                    float4 innerRadii = ClampRadii(max(baseRadii - rSpread, 0.0), innerHalf);
            #ifdef UISHAPES_PROJECTIVE
                    float shadow = IN.params1.z == 0.0
                        ? AxisShadow(p + edgeShift - IN.params1.xy, innerHalf, innerRadii,
                            shadowSigma, sigma2, SHAPE_STYLE, SHAPE_EXP)
                        : TaperShadow(IN.p.xy + edgeShift, innerHalf, innerRadii, sigma2, du0dx, du0dy,
                            SHAPE_STYLE, IN.params1.z, IN.params1.w, IN.params1.xy, SHAPE_EXP, sigmaFloor);
            #else
                    float shadow = AxisShadow(p + edgeShift - IN.params1.xy, innerHalf, innerRadii,
                        shadowSigma, sigma2, SHAPE_STYLE, SHAPE_EXP);
            #endif
                    // The mask is the SAME coverage the fill draws with (EdgeCoverage), so the shadow
                    // stops exactly where the shape does.
                    //
                    // Do NOT let it overhang the edge. An overhanging mask (full strength half a
                    // pixel outside the edge, fading 1.5 pixels out) answers a real problem: sharing
                    // the fill's own ramp leaves both layers about 50% covered on the rim, and two
                    // independently blended half-covered layers composite to about 0.75, so a ring of
                    // FILL colour shows through the shadow. But the overhanging pixel has no fill
                    // under it at all, so it draws the shadow at full strength straight onto the
                    // background: a hard 1px dark ring that reads as an unwanted outline, and with
                    // Fill off, an oversized silhouette with no anti-aliasing on it whatever.
                    //
                    // EdgeCoverage removes the reason for the overhang. The fill reaches FULL
                    // coverage at the pixel centre, so the band where it is partial spans 0 to +0.5px
                    // instead of -0.5 to +0.5. Matching that curve puts the shadow on opaque fill
                    // over the whole interior and leaves at most a sub-pixel rim where both are
                    // partial. If that rim ever shows, the fix is to shrink the FILL rect half a
                    // pixel under an opaque inner shadow (UIShape.EdgeNudgeUnits already does this
                    // for outlines), NOT to push this mask back out.
                    // t = 1 UNCONDITIONALLY - no orientation test, unlike the fill. The gate exists to
                    // protect the AA quality of a drawn silhouette, and this mask is not one: it only
                    // decides how far the shadow reaches, and its job is to be opaque wherever the
                    // fill is. Saturating at the pixel centre on every edge is what does that, and it
                    // roughly halves the fill-colour rim on curved and slanted edges (where the fill
                    // keeps its centred ramp, so the two no longer coincide).
                    //
                    // The cost is that with Fill OFF - when this mask IS the silhouette - the shadow
                    // reads a quarter pixel wider on curves. Accepted: an inner shadow with no fill is
                    // the rare case, and a quarter pixel is far below the 1px ring an overhanging
                    // mask leaves.
                    //
                    float insideOuter = EdgeCoverageT(dMask, maskScale, 1.0, 1.0);
                    alpha = (1.0 - shadow) * insideOuter;
            #endif
                }
            #elif defined(UISHAPES_MODE_OUTLINE) // outline: width/softness in sigma/spread, edge offset in params1.x
                {
            #ifdef UISHAPES_TRACE_TEX
                    // Only the silhouette changes: Placement, Width, Softness and Distance all read
                    // the band code below, which needs a distance in design units and the size of a
                    // pixel in the same units.
                    float scale = traceUnitsPerPixel;
                    float dShape = dTrace;
            #else
                    float scale;
                    float dShape = SkewCorrectedSDF(p, baseHalf, baseRadii, duvdx, duvdy, du0dx, du0dy,
                                                    SHAPE_STYLE, 1.0, taperW, IN.params1.z, IN.params1.w, SHAPE_EXP, scale);
            #endif
                    // Gradient magnitude, not fwidth - the stroke's softness is denominated in this,
                    // and fwidth over-reads a slanted edge, so a corner's ramp came out wider than
                    // the straight side's. A narrow stroke never reached full strength there and read
                    // thinner than the sides. See fwBase above.
                    float fwShape = max(length(float2(ddx(dShape), ddy(dShape))), 0.0001);

                    // dShape is already in canvas units, so width / softness / offset need no scaling
                    float offs = IN.params1.x;                  // +w/2 inside, -w/2 outside, minus Distance
                    float halfW = IN.params0.y * 0.5;
                    float soft = IN.params0.z + fwShape * 0.5;

                    // Keep the band's ramps off the fill's silhouette ramp: where one coincides, two
                    // independently blended half-covered layers composite to ~0.75 coverage instead of
                    // 1 - background bleeding through (Outside) or fill colour bleeding out past the
                    // stroke (Inside). Outside sinks its inner ramp into solid fill, Inside lifts its
                    // outer ramp past the fill, Center needs neither. One screen pixel is `scale` in
                    // canvas units. A band held off by Distance keeps its gap.
                    //
                    // This is the FALLBACK. Wherever the stroke is opaque enough to hide the move,
                    // the FILL steps its edge aside instead (params1.y = 1, see UIShape.EdgeNudgeUnits)
                    // and the band stays exactly where its placement puts it - which is what keeps an
                    // Outside stroke out of the area a mask clips its children to, and an Inside
                    // stroke from reaching a pixel past everything else the mask clipped.
                    float held = 1.0 - IN.params1.y;
                    float innerEdge = -(IN.params1.x + IN.params0.y * 0.5);
                    float outerEdge = -(IN.params1.x - IN.params0.y * 0.5);
                    // Measured from the FILL's edge, which is not at d = 0: a crisp silhouette
                    // carries a constant quarter-pixel bias (see EdgeCoverageT), so the window that
                    // decides "is this boundary sitting on the fill's ramp" has to move with it.
                    // One constant is right at every orientation only because that bias is constant.
                    float ti = innerEdge / scale - 0.25;
                    float to = outerEdge / scale - 0.25;
                    float sink = saturate(ti + 1.0) * (1.0 - saturate(ti)) * scale * held;
                    float lift = saturate(to + 1.0) * (1.0 - saturate(to)) * scale * held;

            #ifdef UISHAPES_TRACE_TEX
                    // Build the stroke from its two BOUNDARIES rather than from one band, so that
                    // whichever of them sits ON the silhouette can take the PICTURE's own coverage.
                    //
                    // Artwork edges ramp over two or three pixels. A boundary cut at the field's
                    // isoline stops part way along that ramp, and the rest of the picture keeps
                    // showing past the stroke as a pale rim: the whole reported defect. The other
                    // boundary is nowhere near the silhouette and keeps its distance ramp, which is
                    // what leaves an Outside stroke free to draw on the background.
                    //
                    // sink and lift are deliberately absent. They exist to hold a band's ramp off a
                    // ramp it would otherwise coincide with; here the two are made the SAME ramp.
                    float bOuter = halfW - offs;      // the outer boundary, in shape distance
                    float bInner = -halfW - offs;     // the inner one
                    float softT = max(soft, fwShape * 0.5);
                    // 1 only while that boundary lies on the silhouette. A Distance of its own
                    // moves it off, and then it is measured like any other boundary.
                    float onOuter = saturate(1.0 - bOuter / fwShape);
                    float onInner = saturate(1.0 + bInner / fwShape);

                    // The OUTER boundary is pushed a pixel past the silhouette when it sits on it.
                    // It cannot simply stop at the picture's own coverage: the picture is drawn from
                    // the sprite and the stroke from the field, and the two ramps never agree to the
                    // last fraction, so any shortfall leaves the rest of the picture's edge showing
                    // past the stroke as a pale rim. Covering it is the safe direction, and the
                    // overhang lands on background the stroke is already anti-aliasing over.
                    float covOuter = 1.0 - smoothstep(-softT, softT, dShape - (bOuter + fwShape * onOuter));
                    // The INNER boundary takes the picture's coverage instead. An Outside stroke
                    // starts exactly where the picture ends, and there is nothing past it to cover.
                    float covInner = 1.0 - smoothstep(-softT, softT, dShape - bInner);
                    covInner = lerp(covInner, traceAlpha, onInner);
                    alpha = saturate(covOuter - covInner);
            #else
                    float d = dShape + offs + sink - lift;
                    alpha = 1.0 - smoothstep(halfW - soft, halfW + soft, abs(d));
            #endif
                }
            #elif defined(UISHAPES_MODE_FILL) // fill (and the Texture slot - same mode)
                {
                    // _EdgeSoftness widens the anti-aliased edge (1 = crisp). Used by the mask fill
                    // to feather the visible rim over the stencil cut, softening the masked edge.
                    //
                    // The Fill and Texture slots are what a neighbouring shape butts up against, so
                    // this is the one coverage that takes the seam-free rule. The bevel's trim
                    // (insideBase) is this same call, so the band stops exactly where the fill does.
                    // The shadow and glow knockout deliberately does NOT share it - see knockBase.
                    alpha = EdgeCoverage(dBase, fwBase, gradBase, _EdgeSoftness);
                }
            #elif defined(UISHAPES_MODE_FILLINNER) // the fill with the inner shadow composited in
                {
                    // Exactly the fill's coverage - ONE anti-aliased edge for the pair, which is the
                    // entire reason this mode exists. As two quads the fill and the inner shadow
                    // blended independently, and two partly covered layers deliver
                    // 1 - (1 - c)(1 - s), never 1: a quarter of the worst edge pixel stayed whatever
                    // lay behind the shape, showing as a rim of FILL COLOUR around every rounded,
                    // squircle and octagon corner (an axis-aligned edge lands on pixel boundaries and
                    // hides it). No mask on a separate shadow quad can fix that - matching the
                    // background's coefficient requires the shadow's own alpha to be zero - so the
                    // shadow is computed HERE and composited into the fill BEFORE coverage is
                    // applied. See the premultiply at the end of this function.
                    //
                    // Note what is NOT here: the second SkewCorrectedSDF the standalone inner shadow
                    // runs to build its mask. The fill's own edge IS that mask now, so this fragment
                    // is cheaper than the two it replaces, before the saved overdraw is counted.
                    alpha = EdgeCoverage(dBase, fwBase, gradBase, _EdgeSoftness);
                    // In uv0 units: p equals uv0 wherever AxisShadow runs, and TaperShadow reads uv0.
                    float2 edgeShift = InnerShadowEdgeShift(dBase, fwBase, gradBase, du0dx, du0dy, _EdgeSoftness);

                    float2 innerHalf = max(baseHalf - spreadXY, 0.001);
                    float4 innerRadii = ClampRadii(max(baseRadii - rSpread, 0.0), innerHalf);
            #ifdef UISHAPES_PROJECTIVE
                    float shadow = IN.params1.z == 0.0
                        ? AxisShadow(p + edgeShift - IN.params1.xy, innerHalf, innerRadii,
                            shadowSigma, sigma2, SHAPE_STYLE, SHAPE_EXP)
                        : TaperShadow(IN.p.xy + edgeShift, innerHalf, innerRadii, sigma2, du0dx, du0dy,
                            SHAPE_STYLE, IN.params1.z, IN.params1.w, IN.params1.xy, SHAPE_EXP, sigmaFloor);
            #else
                    float shadow = AxisShadow(p + edgeShift - IN.params1.xy, innerHalf, innerRadii,
                        shadowSigma, sigma2, SHAPE_STYLE, SHAPE_EXP);
            #endif
                    // Intensity (params0.w) rides uv2.w's low field on the ordinary x200 encoding:
                    // this is not mode 3, so nothing hijacks that field for a texture shear tangent.
                    // Saturated here, before the shadow's own alpha multiplies in below, so an
                    // Intensity above 1 clips at exactly the point the two-quad path clips it.
                    mergedS = saturate((1.0 - shadow) * IN.params0.w);
                }
            #else // bevel: lit edge band inside the shape (two quads: params2.y = +1 lit side, -1 shadow side)
                {
                    // Outward normal of the shape in canvas space (no derivatives).
                    //
                    // Inside a convex shape the SDF is the MAX of its faces' signed plane distances,
                    // so the normal that lights the band is the normal of whichever face currently
                    // wins - and it switches ABRUPTLY wherever two faces tie: along the diagonal
                    // medial line of every square corner, and at both ends of every octagon facet.
                    // Softness therefore has to act on the SELECTION, not on the individual normals.
                    //
                    // So blend the candidate faces by how close each one comes to winning: the
                    // leader weighs 1 and a face `soften` design units behind it weighs 0, on a
                    // smoothstep. Every seam then rotates smoothly and none of them needs its own
                    // special case. On an exact tie the tied normals average, which is precisely
                    // what a crease should shade like; at softness 0 only the leader survives and
                    // the hard select comes back exactly. The falloff is deliberately compact
                    // rather than an exponential softmax - a face further than `soften` behind
                    // contributes exactly nothing, so an octagon's facets keep a flat, readable
                    // middle instead of being pulled on by the edges all the way across.
                    //
                    // This replaced a construction that softened each normal separately (a corner
                    // radius inflated by `soften`, plus two hand-blended edge/arc normals). That one
                    // left the octagon's facet seams completely hard, pinched a bright wedge into
                    // rounded and sharp corners, and - because its edge/arc blend keyed off
                    // min(qx, qy), which dips near both axes of a circle - painted a blurry plus
                    // across any Round-border shape.
                    float rb = p.x > 0.0 ? (p.y > 0.0 ? baseRadii.y : baseRadii.z)
                                            : (p.y > 0.0 ? baseRadii.x : baseRadii.w);
                    float soften = IN.params0.z;
                    // half a pixel keeps the tie line anti-aliased at softness 0 (still a crisp
                    // chisel, just not a stair-stepped one)
                    float k = max(soften, fwBase * 0.5);

                    float2 aP = abs(p);
                    float2 sgn = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
                    float dxC = aP.x - baseHalf.x;   // the two vertical faces
                    float dyC = aP.y - baseHalf.y;   // the two horizontal faces

                    // Third candidate: the octagon's 45-degree cut plane (the same dd as
                    // ChamferBoxSDF). The rounded style has no third FACE - its corner is an arc,
                    // handled exactly below - so it drops the candidate out with a distance nothing
                    // can lose to.
                    //
                    // Both flat candidates take a sign that ramps over k rather than flipping. It
                    // equals sgn everywhere except within k of an axis - where the two opposing
                    // faces tie and the outward direction is genuinely undefined - so it costs
                    // nothing and keeps a hard mirror seam from running up the middle of a facet
                    // (the chamfer plane's own weight is still ~8% of the leader's there) or across
                    // a band wide enough to reach the shape's own center.
                    float2 ss = clamp(p / k, -1.0, 1.0);
            #ifdef UISHAPES_SQUIRCLE
                    // a squircle has no flat third face either, so the candidate drops out as a
                    // compile-time constant and its whole term folds away
                    float dC = -1e6;
            #else
                    bool rounded = IN.params2.x < 0.5;

                    float dC = rounded ? -1e6
                        : (aP.x + aP.y - (baseHalf.x + baseHalf.y - rb)) * 0.70710678;
            #endif

                    float dMax = max(max(dxC, dyC), dC);
                    float3 t = saturate((dMax - float3(dxC, dyC, dC)) / k);
                    float3 wgt = 1.0 - t * t * (3.0 - 2.0 * t);   // smoothstep, leader-relative

                    // WEIGHTED AVERAGE, NOT normalize - this is the whole reason softness reads as
                    // soft. A unit 2D normal cannot say "the surface is flatter here", so a
                    // normalized blend always swings the direction through the exact bisector and
                    // lights it at dot = 1, i.e. BRIGHTER than either face it sits between: a hard
                    // bright ray shooting up every corner's diagonal that got worse, not better, as
                    // softness rose. The average shortens instead of rotating - two tied faces give
                    // |n| = cos(45) - which is exactly what blurring a height field does to a crease,
                    // and because dot() is linear it makes the seam shade as the plain interpolation
                    // between the two faces' own brightnesses. No overshoot, nothing to clamp.
                    //
                    // Flat faces are untouched (a lone leader has weight 1 and the losers 0, so
                    // |n| = 1), and at softness 0 the tie line simply antialiases the two facets
                    // together instead of inventing a highlight along a feature with no area.
                    float wSum = wgt.x + wgt.y + wgt.z;      // >= 1: the leader's weight is exactly 1
                    float2 nFaces = (float2(ss.x, 0.0) * wgt.x
                                   + float2(0.0, ss.y) * wgt.y
                                   + ss * (0.70710678 * wgt.z)) / wSum;

                    // Rounded corners: a rounded box is the sharp box of half size (h - rb) grown by
                    // rb, so its exact outward gradient is v = p - clamp(p, -(h - rb), +(h - rb)) -
                    // radial around the arc, axial along the edges, and crease-free through the join
                    // because the two axes are independent. It is exact for the whole outer rb of the
                    // shape and undefined only deeper in, where it collapses to zero and the face
                    // blend above (the shape's real medial crease, softened) has to take over.
                    //
                    // |v| is how far out of that inner box the fragment sits, so it doubles as the
                    // handover ramp: the arc fades in linearly from zero over k, which makes the
                    // whole expression continuous even though v / |v| alone is not. Blending on |v|
                    // rather than switching on a region test is the point - an earlier version fed
                    // the arc in as a third softmax candidate, and because that candidate duplicates
                    // a face's normal along the edges, its weight appearing at the inner box boundary
                    // double-counted that face and stamped a visible rectangular step into every
                    // corner. A sharp corner has rb = 0, so v is identically zero and this whole
                    // term costs one lerp against a zero weight.
            #ifdef UISHAPES_SQUIRCLE
                    float2 v = max(aP - baseHalf + rb, 0.0) * sgn;
            #else
                    // eased like the fill's corner term, so the light follows the same curve
                    float2 v = EaseCornerQ(aP - baseHalf + rb, baseHalf, rb) * sgn;
            #endif
                    float lv = length(v);
            #ifdef UISHAPES_SQUIRCLE
                    // Same construction, superellipse arc: the outward direction is the gradient of
                    // the L-n norm, (|vx|^(n-1), |vy|^(n-1)) with the quadrant's signs. It reduces to
                    // the axis normal along the edges exactly as the circular one does, so the join
                    // stays crease-free, and rb = 0 leaves v zero and the term inert. The handover
                    // still rides |v| (how far outside the inner box the fragment is) and the result
                    // still keeps its LENGTH - shortening at the medial crease is what makes softness
                    // read as soft, and normalizing here would put the bright corner ray back.
                    float arcExp = max(SHAPE_EXP - 1.0, 1.0);
                    float2 vDir = SafeNormalize(
                        float2(pow(abs(v.x), arcExp), pow(abs(v.y), arcExp)) * sgn);
                    float2 n = lerp(nFaces, vDir, saturate(lv / k));
            #else
                    float2 n = rounded ? lerp(nFaces, v / max(lv, 1e-6), saturate(lv / k)) : nFaces;
            #endif

                    // Skew: light with the CANVAS-space normal normalize(Transpose(J)*n) (J =
                    // d(uv0)/d(screen)) so the shading follows the sheared (elliptical) corner instead of
                    // the un-sheared circular normal - reduces to n when unskewed. The band itself is left
                    // uniform in uv0 (it shears WITH the shape): a per-normal width correction would swing
                    // ~2x around a rounded corner and lobe the band into crooked blobs there.
                    //
                    // The shear correction is a DIRECTION fix, so it has to hand back the length it
                    // was given - n is deliberately shorter than 1 wherever the shading flattens
                    // (see the blend above), and normalizing here would throw that away and put the
                    // bright corner ray straight back, skewed shapes only.
                    float lenN = length(n);
                    float2 nCanvas = SafeNormalize(float2(dot(duvdx, n), dot(duvdy, n))) * lenN;
            #ifdef UISHAPES_TRACE_TEX
                    // Following the picture replaces the whole face construction: the field's own
                    // gradient IS the outward normal, at every point of any silhouette.
                    //
                    // Its LENGTH does the same job the weighted average of faces does. A distance
                    // field steps by a full step where the surface is smooth and by less along a
                    // crease, where the interpolated field flattens, so the same shortening that
                    // keeps a corner from lighting brighter than the faces beside it is measured
                    // rather than constructed.
                    //
                    // Take the difference over a real step, NOT with ddx/ddy. The field is read
                    // through a bilinear filter, whose screen derivative is constant within a texel
                    // and jumps at every texel boundary: as a lit normal that is a fan of radial
                    // streaks across the whole band. One step covers at least a texel and at least a
                    // pixel, so neither the field's resolution nor the shape's on-screen size can
                    // put the two samples inside one cell.
                    float2 bevelSpan = 2.0 * baseHalf / max(abs(traceRect.zw), 1e-6);
                    float2 bevelSize = max(_MainTex_TexelSize.zw, 1.0);
                    float bevelStep = max(2.0 * sqrt(bevelSpan.x * bevelSpan.y / (bevelSize.x * bevelSize.y)),
                                          2.0 * traceUnitsPerPixel);
                    float2 traceGrad = float2(
                        TraceDistance(p + float2(bevelStep, 0), baseHalf, traceRect) -
                        TraceDistance(p - float2(bevelStep, 0), baseHalf, traceRect),
                        TraceDistance(p + float2(0, bevelStep), baseHalf, traceRect) -
                        TraceDistance(p - float2(0, bevelStep), baseHalf, traceRect));
                    // Same conversion the face normal takes: the difference above is in DESIGN
                    // space, and the shear correction and the handedness flip below both expect it
                    // to have been through the Jacobian already.
                    float2 traceN = SafeNormalize(traceGrad);
                    nCanvas = SafeNormalize(float2(dot(duvdx, traceN), dot(duvdy, traceN)))
                            * saturate(length(traceGrad) / (2.0 * bevelStep));
            #endif

                    // ddy runs DOWN the render target on D3D/Metal/Vulkan, so Transpose(J)*n comes
                    // back with its y mirrored and the shading read as lit from the opposite side
                    // (Angle 90 lit the bottom edge, not the top the tooltip promises). The sign of
                    // det(J) is exactly that handedness flip - a shear preserves it and the taper's
                    // width factor is floored positive, so it never changes with skew - and undoing
                    // it in y restores canvas orientation on every platform, y-up targets included.
                    float detJ = duvdx.x * duvdy.y - duvdx.y * duvdy.x;
                    nCanvas.y = detJ < 0.0 ? -nCanvas.y : nCanvas.y;

                    // band: full strength at the shape edge, fading out at its inner boundary;
                    // uv2.y = band width, uv3.xy = unit light direction
                    float bandWidth = max(IN.params0.y, 0.01);
                    float bandSoften = soften + fwBase * 0.5;
                    float band = 1.0 - smoothstep(bandWidth - bandSoften, bandWidth + bandSoften, -dBase);
                    float lit = saturate(dot(nCanvas, IN.params1.xy) * IN.params2.y);
                    alpha = lit * band * insideBase; // depth arrives as intensity (final multiply)
                }
            #endif // mode dispatch

            #ifdef UISHAPES_MODE_FILL
                // optional Texture-slot sprite: remap the shape's 0-1 UV into the sprite's atlas rect
                // (packed in mode 3's unused sigma/spread/offset slots) and sample _MainTex. A Fill
                // quad (also mode 3, but always bound to the shared white main texture - see
                // UIShapeRenderer.mainTexture) reads back (1,1,1,1) here, a no-op. The other modes
                // never sample at all - their variants compile the fetch out entirely.
                //
                // Sampled at the CANVAS-space coordinate, not the design coordinate `p`: `p` has the
                // skew shear undone (see DesignCoord), so mapping it straight to UV would drag the
                // texture along with the shear (a parallelogram-warped image) - the defect this fixes.
                // Re-adding the shear tangent recovers the true on-screen position exactly, including
                // under a taper: uv0 already carries u*w (see UIShapeRenderer.AddCorner), and the shear
                // term is added independently on top of that in both the vertex position and here, so
                // `IN.p + tan * slide` reconstructs the canvas position whether or not the shape tapers.
                // tanFill is 0 for an unskewed shape and for an Aspect Fit panel (already unskewed),
                // so the sample coordinate is untouched (== p) in both cases.
                float tanFill = IN.params0.w;
                bool fillHorizAxis = IN.params1.w < 0.5;
                float2 pc = fillHorizAxis ? float2(IN.p.x + tanFill * IN.p.y, IN.p.y)
                                          : float2(IN.p.x, IN.p.y + tanFill * IN.p.x);
                float2 shapeUV = pc / (2.0 * baseHalf) + 0.5;
                float2 atlasUV = float2(IN.params0.y, IN.params0.z) + shapeUV * IN.params1.xy;
                fixed4 texSample = tex2D(_MainTex, atlasUV);

                // optional grayscale (params2.y for mode 3): strip the sample's color BEFORE the tint
                // multiplies in below, so a colored tint recolors the image through that one hue (a
                // brown tint gives sepia) instead of merely darkening what's already there. Rec.709
                // luma, applied in whatever space the sampler delivers - linear in a linear project,
                // matching how the texture already multiplies in (like Image). A lerp rather than a
                // branch, so the flag could become a 0-1 amount without touching this line. Alpha is
                // untouched, and a Fill quad (also mode 3) samples white, where this is a no-op.
                float3 texLuma = dot(texSample.rgb, float3(0.2126, 0.7152, 0.0722)).xxx;
                texSample.rgb = lerp(texSample.rgb, texLuma, IN.params2.y);

                // Geometric COVERAGE (anti-aliasing, progress trim, mask cuts) is tracked apart from
                // the artistic OPACITY: the premultiply below needs them in different spaces.
                // params0.w is mode 3's re-purposed skew tangent (see above), not an intensity -
                // neither Fill nor Texture has one of their own, so coverage is the bare alpha.
                float cov = saturate(alpha);
            #elif defined(UISHAPES_MODE_FILLINNER)
                // The merged fill never has a Texture slot (that slot needs mode 3's spare channels
                // for its atlas rect, which is why UIShape.IsInnerShadowMerged refuses to merge with
                // one), so there is no sample to take. params0.w is the inner shadow's Intensity,
                // already consumed above - coverage is the bare fill alpha, as in mode 3.
                fixed4 texSample = fixed4(1, 1, 1, 1);
                float cov = saturate(alpha);
            #else
                fixed4 texSample = fixed4(1, 1, 1, 1);
                float cov = saturate(alpha * IN.params0.w); // params0.w = the effect's Intensity
            #endif
                float op = tint.a;

                // optional progress wipe (amount 1 = no-op); trims every mode uniformly
                cov *= ProgressCoverage(p, baseHalf, IN.prog);

                // rounded soft mask: clip flagged quads (params2.w) against the global clip shape.
                // The branch condition is uniform, so the fwidth inside is well-defined.
                if (_RoundedClipRect.z > 0.0)
                {
                    // inverse-shear into the mask's un-skewed frame, then match its corner style
                    float2 cp = IN.worldPosition.xy - _RoundedClipRect.xy;
                    cp.x -= _RoundedClipSkew.x * cp.y;
                    cp.y -= _RoundedClipSkew.y * cp.x;
                    // A tapered mask is a trapezoid, so undoing the shear is not enough - the across-edge
                    // coordinate is also scaled by w, which varies along the shape. Same inverse as the main
                    // shader's DesignCoord, and skipped entirely when the mask is an ordinary sheared rect.
                    if (_RoundedClipSkew.z != 0.0)
                    {
                        bool clipHoriz = _RoundedClipSkew.w < 0.5;
                        float clipSlide = clipHoriz ? cp.y : cp.x;
                        float clipHalfU = max(clipHoriz ? _RoundedClipRect.z : _RoundedClipRect.w, 0.0001);
                        float clipHalfS = max(clipHoriz ? _RoundedClipRect.w : _RoundedClipRect.z, 0.0001);
                        // floored exactly like the shape's own TaperW: this runs on fragments OUTSIDE the mask
                        // rect too, where an unfloored w reaches zero and then goes negative - a NaN seam and a
                        // folded clip region respectively
                        float clipWMin = min(max(1.0 / max(clipHalfU, 1.0), 1.0 / max(clipHalfS, 1.0)), 0.5);
                        float clipW = max(1.0 + _RoundedClipSkew.z * clipSlide / clipHalfU, clipWMin);
                        if (clipHoriz) cp.x /= clipW; else cp.y /= clipW;
                    }
                    float4 cr = min(_RoundedClipRadii, min(_RoundedClipRect.z, _RoundedClipRect.w));
                    float dClip = ClipShapeSDF(cp, _RoundedClipRect.zw, cr);
                    float clipA = saturate(0.5 - dClip / max(fwidth(dClip), 0.0001));
                    clipA = min(clipA, ClipSoftnessFade(cp, _RoundedClipRect.zw));
                    cov *= lerp(1.0, clipA, IN.params2.w);
                }

            #ifdef UNITY_UI_CLIP_RECT
                cov *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
            #endif

                float a = cov * op;

            #ifdef UNITY_UI_ALPHACLIP
                // The mask's stencil quad clips at the 50% coverage line, so the cut sits on the
                // shape's geometric edge. That quad draws nothing (blend Zero One), so this is a
                // stencil boundary only - the visible fill is a separate, fully anti-aliased child.
                clip(a - _AlphaClip);
            #endif

                // Perceptual (gamma-space) alpha: premultiply in gamma, THEN convert to linear.
                // This makes a colour->transparent fade read as an even perceptual fade instead
                // of letting bright colours linger (which straight linear-space compositing does
                // - a=0.5 white would otherwise show ~74% brightness, not 50%). Opaque pixels are
                // unchanged (a=1 gives the same result as converting the colour directly).
                // fold the sprite's alpha into coverage, then tint its rgb by the fill colour. The
                // texture multiplies in linear (like Image) while the colour keeps its perceptual
                // gamma premultiply; a white texture leaves everything below exactly unchanged.
            #ifdef UISHAPES_MODE_FILLINNER
                // ONE layer, composited before coverage: the shadow replaces part of the FILL's own
                // contribution instead of blending over whatever the fill left behind. That is the
                // whole fix - see the mode branch above.
                //
                // Wherever coverage is 1 this is algebraically identical to the two-quad blend
                // (src + dst*(1 - a) with src = lin(colour * a), the perceptual premultiply the
                // inner shadow has always used), so the shape's interior cannot change; only the
                // anti-aliased rim does, and there it is the two-quad version that was wrong.
                // The fill half keeps the LINEAR coverage premultiply - premultiplying coverage in
                // gamma re-opens the dark seam the outline rules describe.
                float sEff = saturate(mergedS * shadowCol.a);
                float3 fillPm = tint.rgb * op;
                float3 shadPm = shadowCol.rgb * sEff;
            #ifndef UNITY_COLORSPACE_GAMMA
                fillPm = SRGBToLinearExact(fillPm);
                shadPm = SRGBToLinearExact(shadPm);
            #endif
                // alpha of the merged layer: the shadow over the fill, both inside the silhouette,
                // so a see-through fill keeps showing exactly as much background as before
                float opLayer = sEff + op * (1.0 - sEff);
                return fixed4((shadPm + fillPm * (1.0 - sEff)) * cov, cov * opLayer * IN.params2.z);
            #endif

                float aTex = a * texSample.a;
                // Coverage must premultiply in LINEAR even though opacity premultiplies in gamma.
                // Alpha blending only round-trips when the premultiply happens in the blend's own
                // space, so a gamma premultiply breaks the "same colour over same colour = same
                // colour" identity on any partly covered pixel: the outline's anti-aliased inner
                // edge lying on an identically coloured fill rendered as a thin dark seam (mid-grey
                // 128 came out 111). Splitting them keeps the perceptual fade AND kills the seam.
                // Only fill and outline (modes 2-3) carry true geometric coverage; the shadow, glow
                // and bevel alphas are soft falloffs, so those stay on the original perceptual path
                // and render byte-identical to before.
            #if defined(UISHAPES_MODE_FILL) || defined(UISHAPES_MODE_OUTLINE)
                const float perceptual = 0.0; // true geometric coverage: linear-space premultiply
            #else
                const float perceptual = 1.0; // soft falloff alpha: stays on the perceptual path
            #endif
                float3 pmNormal = tint.rgb * lerp(op, aTex, perceptual);
            #ifndef UNITY_COLORSPACE_GAMMA
                pmNormal = SRGBToLinearExact(pmNormal);
            #endif
                pmNormal *= lerp(cov * texSample.a, 1.0, perceptual);
                pmNormal *= texSample.rgb;
                // premultiplied output; params2.z zeroes the alpha channel for additive quads
                fixed4 col = fixed4(pmNormal, aTex * IN.params2.z);
                // multiply material (Blend Zero OneMinusSrcColor): dst *= 1 - a * (1 - color).
                // Kept in linear (unchanged look for bevel shadows and other Multiply effects).
                // A uniform branch, not a lerp: _Multiply is a material constant, so the shared
                // PMA material (_Multiply 0) never runs this second 3-channel exact-sRGB pow
                // chain - it was a per-fragment cost paid by every non-Multiply effect.
                UNITY_BRANCH
                if (_Multiply > 0.5)
                {
                    float3 tintLinear = tint.rgb;
                #ifndef UNITY_COLORSPACE_GAMMA
                    tintLinear = SRGBToLinearExact(tint.rgb);
                #endif
                    tintLinear *= texSample.rgb;
                    col = fixed4((1.0 - tintLinear) * aTex, 0.0);
                }
                return col;
            }
            ENDCG
        }
    }
}