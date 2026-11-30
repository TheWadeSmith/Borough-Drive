// Shared logic for the two Background Blur shaders (frosted glass):
//   BackgroundBlur.shader     - Built-in RP, unnamed per-panel GrabPass
//   BackgroundBlurURP.shader  - URP, samples the capture published by
//                               UIShapesBackgroundBlurFeature
// They are deliberately SEPARATE shader assets selected by UIShape.BackgroundBlurShader:
// combining them as two SubShaders of one shader crashed 2022.3 (the canvas renderer
// resolves GrabPass data from the first SubShader, so a tagged URP SubShader in front of
// the GrabPass one dereferences null once RenderPipeline-tag filtering is in play).
//
// The blur is a single-pass importance-sampled Vogel disk (golden-angle spiral): per-pixel
// spiral rotation + per-tap golden-ratio radial stratification turn the sparse taps into
// smooth glass instead of a ghost lattice (see DiskBlur). Single-pass means
// nothing is ever written outside the shape's coverage, so the composite is a plain
// alpha blend and the rounded corners never touch the backdrop.
//
// Parameters ride the same vertex channels as UIShape.shader:
//   uv0 xy: pos rel rect center, zw: rect half size   uv1: corner radii (TL TR BR BL)
//       Under a skew TAPER uv0.xy carries u * w rather than the plain rect coordinate - see
//       DesignCoord, which must undo it before any SDF here is evaluated.
//   uv2 x: packed code (the soft-clip flag * 64, progress origin * 65536, clockwise * 262144,
//          progress method * 524288, corner style * 1048576 and skew axis * 2097152),
//       y: blur radius (canvas units), w: blur opacity (x200 fixed-point in the low field, progress
//          amount in the high field - the same pairing UIShape.shader uses for intensity)
//   The progress fields are the ones every slot's vertex data already carries, so the wipe needed
//   no new channel here; the vertex stage parks them in params0.x/z, which this shader never used.
//   uv3 zw: spare high bits (>= 65536) carry 7 bits each of the skew taper
#include "UnityCG.cginc"
#include "UnityUI.cginc"
#include "UIShapesCommon.cginc"

// Tap count from the per-material quality keywords (UIShape.blurQuality; both shaders
// declare the multi_compile). No keyword = High (32), which is the default.
#if defined(UISHAPES_BLUR_TAPS8)
    #define UISHAPES_BLUR_TAPS 8
#elif defined(UISHAPES_BLUR_TAPS16)
    #define UISHAPES_BLUR_TAPS 16
#else
    #define UISHAPES_BLUR_TAPS 32
#endif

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
    float4 screenPos : TEXCOORD0;   // background-texture coordinates (perspective divide in frag)
    float4 p : TEXCOORD1;           // xy: pos rel rect center (canvas units), zw: half size
    float4 radii : TEXCOORD2;       // corner radii TL TR BR BL
    float4 params0 : TEXCOORD3;     // y: blur radius, w: blur opacity
    float4 params2 : TEXCOORD4;     // x: corner style (0 round/1 octagon), y: skew taper,
                                    // z: skew axis, w: soft-clip flag
    float4 worldPosition : TEXCOORD5;
    UNITY_VERTEX_OUTPUT_STEREO
};

float4 _ClipRect;

// the PANEL's own superellipse exponent, set per panel material (the blur material is never
// shared, so this needs no vertex packing); 2 for every other corner style, which is exactly the
// circular arc and keeps those panels on the branch they always took
float _SquircleExponent;
// opacity of the fill drawn over this panel, 0 without one (per panel material, see Coverage)
float _CoverOpacity;

// Per-pixel jitter seed for the tap pattern. Sparse taps at large radii otherwise render as a
// lattice of ghost images. A structure-free hash (no sines, mobile-safe) seeds the golden-ratio
// sequence that stratifies each tap's radius. (The spiral's ROTATION uses interleaved gradient
// noise instead - see DiskBlur; a white-noise rotation is what made the blur look grainy.)
float HashNoise(float2 px)
{
    float2 p = frac(px * float2(0.1031, 0.1030));
    p += dot(p, p.yx + 33.33);
    return frac((p.x + p.y) * p.x);
}

// grabConvention: 1 = GrabPass texture coordinates, 0 = plain screen coordinates
v2f BlurVertCommon(appdata_t v, float grabConvention)
{
    v2f OUT;
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
    // z is free (only xy is read): it carries the CanvasGroup alpha for the cover term in Coverage
    OUT.worldPosition = float4(v.vertex.xy, v.color.a, v.vertex.w);
    OUT.vertex = UnityObjectToClipPos(v.vertex);
    OUT.screenPos = grabConvention > 0.5
        ? ComputeGrabScreenPos(OUT.vertex)
        : ComputeScreenPos(OUT.vertex);
    OUT.p = v.texcoord0;
    OUT.radii = v.texcoord1;
    OUT.params0 = v.texcoord2;
    // uv2.w pairs blur opacity (x200) in the low field with the progress amount above it; split the
    // two apart (the same x200 pairing UIShape.shader uses for intensity + progress).
    // The vertex colour joins it here because the panel's coverage is the only thing this shader
    // outputs, and the vertex colour is the one channel a parent CanvasGroup's alpha travels in.
    // The blur quad is authored opaque white, so this is a no-op wherever no group applies.
    float amountQ = floor(v.texcoord2.w / 2048.0);
    OUT.params0.w = (v.texcoord2.w - amountQ * 2048.0) / 200.0 * v.color.a;
    // The optional progress wipe. It rides slots this shader never used: params0.x held a raw copy
    // of the packed code (nothing read it) and params0.z the effect Spread (the blur slot has none),
    // so the wipe needs no extra interpolator and no extra vertex channel. The origin, direction and
    // method are one small integer - the fragment splits them apart only when a wipe is actually on.
    OUT.params0.x = amountQ / 2047.0;
    OUT.params0.z = fmod(floor(v.texcoord2.x / 65536.0), 4.0)          // origin 0-3
                  + fmod(floor(v.texcoord2.x / 262144.0), 2.0) * 4.0   // clockwise
                  + fmod(floor(v.texcoord2.x / 524288.0), 2.0) * 8.0;  // method (0 linear/1 radial)
    // params2.x = corner style (the * 1048576 bit), params2.w = soft-clip flag (the * 64 bit).
    // Isolate each single bit with fmod rather than a bare floor (higher fields sit above them).
    // params2.y/z carry the skew taper and its axis: uv0 stops being the plain rect coordinate as
    // soon as the two slanted edges disagree, so the panel has to undo the taper the same way
    // UIShape.shader does or it blurs a differently-shaped region than the one it draws.
    OUT.params2 = float4(fmod(floor(v.texcoord2.x / 1048576.0), 2.0),
                         DecodeTaper(v.texcoord3.z, v.texcoord3.w),
                         fmod(floor(v.texcoord2.x / 2097152.0), 2.0),
                         fmod(floor(v.texcoord2.x / 64.0), 2.0));
    return OUT;
}

// rounded-shape coverage x blur opacity x rect clip x rounded soft mask
// Seam-free edge coverage: EdgeAxisFactor and EdgeCoverage from UIShape.shader, merged into one
// function because both want the gradient's magnitude. KEEP THE TWO IN SYNC, or a panel whose fill
// and blur share an edge antialiases it two different ways. The full reasoning lives on the
// originals; in short, coverage has to reach 1 at the pixel CENTRE so a neighbouring shape is fully
// opaque wherever this one is partial, and that rule is confined to screen-axis-aligned straight
// edges (the only ones that can abut) so curves keep the centred ramp. The blur has no
// _EdgeSoftness, so the softness argument is dropped here, and the pixel measure is the gradient's
// magnitude rather than fwidth - see fwBase in UIShape.shader.
float BlurEdgeCoverage(float d, float2 grad)
{
    float g = length(grad);
    // degenerate only deep inside the shape (a kink), where coverage is saturated anyway
    float axis = g > 1e-6 ? max(abs(grad.x), abs(grad.y)) / g : 1.0;
    float t = smoothstep(0.9659258, 1.0, axis);   // cos(15 degrees)
    g = max(g, 0.0001);
    // The bias is CONSTANT and only the ramp width follows orientation - see EdgeCoverageT. The
    // panel has no _EdgeSoftness, so there is no feathered case to gate it off for.
    float hw = lerp(0.5, 0.25, t);
    return saturate(0.5 + (0.25 - d / g) / (2.0 * hw));
}

float Coverage(v2f IN)
{
    float2 halfSize = max(IN.p.zw, 0.001);
    float4 radii = min(IN.radii, min(halfSize.x, halfSize.y));
    // The panel's own shape: rounded arc or 45-degree chamfer (params2.x), or a superellipse arc
    // when the material's exponent says so - a squircle panel packs its style bit as Rounded, since
    // the exponent uniform is what actually distinguishes it (and 2 IS the circular arc, so every
    // other style keeps the exact branch it took before). A shared SHEAR rides in via the sheared
    // vertex positions and leaves uv0 as the plain rect coordinate, but a TAPER does not - uv0 then
    // carries u * w, so undo it here exactly as UIShape.shader does. Without this the panel blurs an
    // untapered rectangle while drawing a trapezoid.
    float taperW;
    float2 p = DesignCoord(IN.p.xy, halfSize, IN.params2.y, IN.params2.z, taperW);
    float d = _SquircleExponent > 2.0001 ? SquircleBoxSDF(p, halfSize, radii, _SquircleExponent)
        : IN.params2.x < 0.5
        ? RoundedBoxSDF(p, halfSize, radii)
        : ChamferBoxSDF(p, halfSize, radii);
    // Seam-free edge (see BlurEdgeCoverage): a blur panel is a filling effect like Fill and Texture,
    // so it has to reach the edge the same way or a panel abutting a shape would seam. The gradient
    // is taken in uniform control flow - Coverage runs for every fragment, and nothing here may
    // early out (a divergent return splits the derivative quad; see BlurFragCommon).
    float coverage = BlurEdgeCoverage(d, float2(ddx(d), ddy(d)));

    coverage *= IN.params0.w; // blur opacity (sharp <-> blurred mix)

    // Optional progress wipe, when the panel is one of the Progress module's Targets. The amount is
    // constant across the quad, so this branch is uniform and cannot split a derivative quad - which
    // is what lets the fwidth calls inside run safely. An untargeted panel (amount 1) pays one
    // compare, and the wipe never reduces the tap work below: alpha 0 still means the taps ran.
    if (IN.params0.x < 0.9995)
    {
        float progCode = IN.params0.z;
        float method = floor(progCode / 8.0);
        float cw = floor(fmod(progCode, 8.0) / 4.0);
        float origin = fmod(progCode, 4.0);
        coverage *= ProgressCoverage(p, halfSize, float4(IN.params0.x, method, origin, cw));
    }

#ifdef UNITY_UI_CLIP_RECT
    coverage *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
#endif

    // nested in a soft mask: inverse-shear into the mask frame and match its corner style
    if (_RoundedClipRect.z > 0.0)
    {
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
            float clipW = 1.0 + _RoundedClipSkew.z * clipSlide / clipHalfU;
            // guarded like DesignCoord: this runs on fragments OUTSIDE the mask rect too, where the
            // denominator really can reach zero, and an unguarded divide there is a NaN seam
            clipW = (clipW < 0.0 ? -1.0 : 1.0) * max(abs(clipW), 0.02);
            if (clipHoriz) cp.x /= clipW; else cp.y /= clipW;
        }
        float4 cr = min(_RoundedClipRadii, min(_RoundedClipRect.z, _RoundedClipRect.w));
        float dc = ClipShapeSDF(cp, _RoundedClipRect.zw, cr);
        float clipA = saturate(0.5 - dc / max(fwidth(dc), 0.0001));
        clipA = min(clipA, ClipSoftnessFade(cp, _RoundedClipRect.zw));
        coverage = lerp(coverage, coverage * clipA, IN.params2.w);
    }

    // Leave room for the fill drawn over this panel. Both anti-alias the same edge, and a fill of
    // coverage c and opacity a passes (1 - c*a) of whatever lies under it, so the panel's share of
    // an edge pixel must be c*(1 - a)/(1 - c*a) or the blurred picture shows through as a rim.
    float coverA = _CoverOpacity * IN.worldPosition.z;
    float coverC = saturate(coverage / max(IN.params0.w, 1e-4));
    coverage *= (1.0 - coverA) / max(1.0 - coverC * coverA, 1e-4);
    return coverage;
}

// single-pass IMPORTANCE-SAMPLED Vogel disk over the background texture.
//
// Why not weighted taps: weighting an area-uniform disk by a gaussian spends almost all of the
// tap budget on samples that barely contribute. With sigma = radius/3 the innermost of 8 strata
// carried 43% of the total weight, so the estimator's effective sample count was 3.57 of 8
// (7.0 of 16, 13.9 of 32) - the missing samples ARE the grain, worst at Low quality.
//
// Instead the taps are drawn FROM the kernel, so every tap carries weight exactly 1 and the
// effective sample count equals the tap count (a 2.24x variance cut at 8 taps, 2.3x at 32).
// The kernel that makes the inverse CDF cheap is the smooth parabolic profile
//     w(r) = 1 - (r/re)^2,  r <= re
// whose radial CDF in t = (r/re)^2 is F(t) = 2t - t^2, i.e. t = 1 - sqrt(1 - u). Stratifying u
// into equal-probability bands puts BOTH band edges at compile-time constants after [unroll],
// so a tap costs one lerp + one sqrt and no weight multiply - strictly cheaper than the
// weighted version it replaces, with no exp and no running weight sum.
//
// The profile falls to zero at its own edge (no truncation ring, unlike the clipped gaussian),
// and re is scaled so the kernel keeps the same second moment as a truncated gaussian - identical
// perceived blur strength for a given Blur Radius, just without the noise.
#define UISHAPES_BLUR_TAPS_F ((float)UISHAPES_BLUR_TAPS)

// Prefilter width as a fraction of the taps' mean spacing (see the LOD block in DiskBlur).
// Half a spacing keeps the added filter well inside the kernel's own width: it widens the
// effective blur by under 3% at Low quality, less at higher tap counts.
#define UISHAPES_BLUR_PREFILTER (0.5 * sqrt(3.14159265 / UISHAPES_BLUR_TAPS_F))

half3 DiskBlur(sampler2D tex, float2 uv, float2 uvPerCanvas, float radius, float2 pixel,
               float2 texelUV)
{
    // Rotation of the whole spiral. The estimator's error is a SMOOTH function of this ONE
    // scalar, so any spatial structure in the seed is reproduced directly in the output image.
    // The rotation must be WHITE NOISE, not a low-discrepancy sequence. Every
    // `frac(dot(pixel, k))` sequence is a plane wave, so it always lays down a lattice here, and on
    // a noisy high-contrast backdrop that shows as a fine diagonal weave across the whole panel.
    // A low-discrepancy seed is the right tool for a dither THRESHOLD, not for a continuous angle.
    // White noise has no structure to reproduce. It looks grainy only when each tap point samples a
    // single texel; the prefilter below is what changes that
    // trade: it cuts the error by roughly an order of magnitude, and grain that small reads as
    // smooth where a lattice of any amplitude still reads as stripes.
    //
    // The seed is shared by the whole 2x2 QUAD and only OFFSET per lane (see the quad share at
    // the end of this function): the four lanes' spirals interleave into one pattern of 4*N taps
    // instead of four independent patterns of N, so averaging lanes gains stratification on top
    // of the plain variance cut.
    float2 ip = floor(pixel);
    float2 lane = fmod(ip, 2.0);                 // this fragment's 0/1 position inside the quad
    float laneIdx = lane.x + 2.0 * lane.y;       // 0..3
    float2 quadId = floor(ip * 0.5);
    float rot = (HashNoise(quadId) + laneIdx / (4.0 * UISHAPES_BLUR_TAPS_F)) * 6.2831853;
    // The RADIAL seed is a second hash, and it must stay DECORRELATED from the rotation above -
    // hence the swizzle and the offset. Feeding both from one value would collapse the two
    // degrees of freedom back into one and bring the structure straight back. The per-lane
    // quarter offset splits each equal-probability band four ways across the quad, which is the
    // radial half of the same interleave.
    float hr = frac(HashNoise(quadId.yx + 173.7) + laneIdx * 0.25);
    // ONE sincos per fragment: after [unroll], each tap's golden angle (i * 2.3999632) is a
    // literal, so its sincos folds to a compile-time constant direction and the per-pixel
    // rotation is applied as a 2x2 rotation of that constant.
    float rs, rc;
    sincos(rot, rs, rc);

    // sqrt(3 * E[r^2]) of a truncated gaussian: matches the two kernels' second moments.
    float re = radius * 0.79559;

    // PREFILTER (the variance fix). Each tap stands in for 1/N of the disk's area, so the taps
    // sit a mean distance re * sqrt(pi/N) apart, yet each one POINT-samples a single texel of
    // the region it represents. Against a noisy high-contrast backdrop that is where essentially
    // all of the visible noise comes from, and no amount of reseeding removes it - the estimator
    // simply has too little information. Sampling a mip level whose texels are about that spacing
    // turns every tap into an average of its whole neighbourhood, cutting the variance by roughly
    // the filter's area for ZERO extra taps and no extra per-tap cost (tex2Dlod already takes an
    // explicit LOD). The spacing is the same for every tap - equal-probability stratification
    // makes the annuli equal-area - so this is computed once per fragment, not once per tap.
    //
    // Sampling a mip is also more cache-coherent than scattered LOD-0 taps, so this is expected
    // to be perf-neutral at worst on tiled mobile GPUs.
    //
    // texelUV is the source's uv-per-texel. The Built-in pipeline's GrabPass texture has NO mips,
    // so the LOD is silently ignored there and Built-in relies on the corner snap below instead.
    // min() over the two axes keeps the filter conservative under an anisotropic capture: it can
    // only ever under-filter, never over-blur one axis.
    float2 texelsPerCanvas = uvPerCanvas / max(texelUV, 1e-8);
    float footprint = re * UISHAPES_BLUR_PREFILTER * min(texelsPerCanvas.x, texelsPerCanvas.y);
    // clamped at 6: past that a mip covers so much of the screen that a large-radius panel would
    // start pulling in colour from far outside its own kernel.
    float lod = clamp(log2(max(footprint, 1.0)), 0.0, 6.0);

#if defined(UISHAPES_BLUR_SMOOTH)
    // Filter = Smooth: read one mip level coarser (less grain; the larger mip blocks step visibly
    // under a moving background). A mip at footprint F adds about F*F/4 of variance per axis, so
    // shrink the kernel until kernel plus prefilter keep the Stable spread.
    lod = min(lod + 1.0, 6.0);
    re *= sqrt(1.0 - 1.125 * 3.14159265 / UISHAPES_BLUR_TAPS_F);
#endif

    // Texel dimensions for the corner snap in the loop.
    float2 texelDim = 1.0 / max(texelUV, 1e-8);

    half3 col = half3(0, 0, 0);
    [unroll]
    for (int i = 0; i < UISHAPES_BLUR_TAPS; i++)
    {
        float sn, cs;
        sincos(i * 2.3999632, sn, cs);                       // literal angle: folds away
        float2 dir = float2(cs * rc - sn * rs, sn * rc + cs * rs);
        // this tap's equal-probability band in t = (r/re)^2; both bounds fold to literals
        float t0 = 1.0 - sqrt(1.0 - i / UISHAPES_BLUR_TAPS_F);
        float t1 = 1.0 - sqrt(1.0 - (i + 1) / UISHAPES_BLUR_TAPS_F);
        // stratified jitter inside the band (what keeps sparse taps from rendering as a
        // lattice of ghost images), then back to a radius
        float rr = sqrt(lerp(t0, t1, frac(hr + i * 0.618034))) * re;
        float2 tuv = uv + dir * rr * uvPerCanvas;
        // Snap to the NEAREST texel CORNER, where the bilinear filter weights all four
        // surrounding texels equally - so one fetch returns a 2x2 average instead of point
        // sampling a single texel. Free (two ALU), and it is the only variance reduction the
        // Built-in pipeline can take, since a GrabPass texture has no mips for the LOD above.
        // `round`, not `floor`: flooring would bias every tap half a texel the same way, which
        // is a uniform sub-pixel shift of the whole blurred image. The residual position error
        // is under half a texel - orders of magnitude below the kernel width - and the
        // per-fragment rotation and radial jitter dither the quantisation away.
        tuv = round(tuv * texelDim) * texelUV;
        // tex2Dlod: explicit LOD, so the prefilter level is chosen analytically above rather
        // than from screen-space derivatives (which are meaningless for scattered taps).
        col += tex2Dlod(tex, float4(tuv, 0.0, lod)).rgb;
    }
    col /= UISHAPES_BLUR_TAPS_F;

    // QUAD SHARE. Averaging the finished result with its neighbours is normally just a slower way
    // of taking more taps - the neighbours have to be computed either way. The exception is the
    // 2x2 quad the GPU is ALREADY shading in lockstep: those three neighbours are computed no
    // matter what, and ddx/ddy hand them over for no fetch at all. Combined with the per-lane
    // interleave in the seeds above, the four lanes form one 4*N-tap stratified pattern, so this
    // buys roughly a 3x variance cut - about 1.7x less grain - for a few ALU.
    //
    // The reconstruction is EXACT under both derivative modes, which is what makes it safe to
    // ship on hardware we cannot test. Take the x neighbour: under COARSE derivatives every lane
    // sees ddx = b - a, so lane a computes a + ddx = b and lane b computes b - ddx = a. Under
    // FINE derivatives the bottom row instead sees ddx = d - c, and lanes c and d recover each
    // other the same way. Either way the value added is a true neighbour, never an extrapolation.
    // The only difference is WHICH three each lane averages: coarse gives all four lanes the same
    // trio (so a 2x2 block shares one value), fine gives each lane its own. Both are correct; the
    // coarse case is merely flatter, and only where neighbours actually differ - which is exactly
    // where the grain is, so it self-limits. On URP/HDRP, where the prefilter has already removed
    // the grain, neighbours are near-identical and this is close to a no-op.
    //
    // Safe at the shape's edge for the same reason the fragment never early-outs on coverage:
    // every fragment of the padded quad runs the full blur, so no lane in any quad is dead and
    // no derivative reads garbage.
    half3 dx = ddx(col);
    half3 dy = ddy(col);
    half3 nx = col + (lane.x < 0.5 ? dx : -dx);
    half3 ny = col + (lane.y < 0.5 ? dy : -dy);
    return (col + nx + ny) * (1.0 / 3.0);
}

// the whole fragment shader; tex is the pipeline-specific background source and texelSize.xy is
// its uv-per-texel (1/width, 1/height), which the prefilter and the corner snap both need.
// Pass zero to derive it from the screen derivatives instead - correct whenever the source is a
// full-resolution capture, which is what the Built-in GrabPass always is.
fixed4 BlurFragCommon(v2f IN, sampler2D tex, float4 texelSize)
{
    float2 uv = IN.screenPos.xy / IN.screenPos.w;

    // Per-pixel rates of change as full gradients, never a single ddx or ddy. The screen axes are
    // not always the texture axes: Android pre-rotation renders a landscape frame into a portrait
    // framebuffer, and a panel can be rotated on its canvas. A lone ddx(uv.x) is then ~0, which
    // makes the corner snap below put every tap on one line of texels.
    float2 uvRate = float2(length(float2(ddx(uv.x), ddy(uv.x))),
                           length(float2(ddx(uv.y), ddy(uv.y))));
    // canvas units per pixel from the Jacobian determinant, which no rotation changes
    float canvasPerPixel = sqrt(abs(ddx(IN.p.x) * ddy(IN.p.y) - ddy(IN.p.x) * ddx(IN.p.y)));

    // canvas units -> background UVs per axis, valid under any scaler/resolution.
    float2 uvPerCanvas = uvRate / max(canvasPerPixel, 1e-5);

    // Screen-pixel-sized texels when the caller passes zero. This is EXACT for the Built-in
    // GrabPass, which always captures at full resolution. Do NOT try to read the engine's
    // `<texture>_TexelSize` here instead: `_GrabTexture_TexelSize` is not populated usefully, and
    // feeding its value into the corner snap below quantised every tap to a grid coarser than the
    // kernel itself - the panel rendered as a flat, banded slab. The SRP shader passes an explicit
    // texel size published by its capture pass, because that capture IS downscaled.
    float2 texelUV = texelSize.x > 0.0 ? texelSize.xy : uvRate;

    float coverage = Coverage(IN);

    // No early-out for coverage <= 0: a `return` on the fragments just outside the shape
    // splits the 2x2 derivative quads straddling the edge, so the surviving edge fragments'
    // texture sampling reads garbage screen-space derivatives and mis-samples a bright 1px
    // rim (which aliased into dashes along curved edges). Blurring every fragment of the quad
    // keeps all lanes live; the padding is only ~2px, so the extra work is negligible.
    // Zero coverage still writes nothing: alpha 0 under SrcAlpha blending leaves the backdrop.
    float radius = max(IN.params0.y, 0.01);
    half3 col = DiskBlur(tex, uv, uvPerCanvas, radius, IN.vertex.xy, texelUV);
    return fixed4(col, coverage);
}
