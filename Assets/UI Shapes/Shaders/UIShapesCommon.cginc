// Shape helpers shared by every UI Shapes shader: the soft-clip uniforms and shape SDFs, the skew
// taper decode and inverse, and the progress wipe. Each shader includes this once.
#ifndef UISHAPES_COMMON_INCLUDED
#define UISHAPES_COMMON_INCLUDED

// global rounded soft-clip shape published by a UIShape soft mask (zero half size = off),
// expressed in root-canvas space
float4 _RoundedClipRect;
float4 _RoundedClipRadii;
float _RoundedClipStyle;    // 0 rounded / 1 octagon / 2 squircle
float _RoundedClipExponent; // squircle only: superellipse exponent (2 = a circle)
float4 _RoundedClipSkew;    // xy: canvas-space skew tangents (x horizontal, y vertical)
                            // z: taper (0 = a plain shear), w: which axis the taper slants
float4 _RoundedClipSoftness; // per-side clip falloff (x left, y right, z top, w bottom)

// 14 bits of signed taper, 7 from each packed-color float, around an exact integer midpoint so an
// untapered shape decodes to exactly 0. Must match UIShapeRenderer.TaperHalfSteps and MaxSkewTan.
float DecodeTaper(float lo, float hi)
{
    float q = floor(lo / 65536.0) + floor(hi / 65536.0) * 128.0;
    return (q - 8191.0) / 8191.0 * 5.67128182;   // tan(80 degrees)
}

// Smallest width factor the taper may reach. Must match UIShape.TaperWMin on the CPU.
float TaperWMin(float halfAcross, float halfAlong)
{
    return min(max(1.0 / max(halfAcross, 1.0), 1.0 / max(halfAlong, 1.0)), 0.5);
}

// The taper's width factor. Must match UIShape.TaperW on the CPU, which shears the vertices with
// it. The floor keeps the quad from folding through w = 0.
float TaperW(float taper, float slide, float halfAcross, float halfAlong)
{
    return max(1.0 + taper * slide / max(halfAcross, 0.0001),
               TaperWMin(halfAcross, halfAlong));
}

// Undo the taper: under a taper uv0 carries u * w, which interpolates exactly across the quad, so
// divide w back out to recover the design-space coordinate the SDFs are written in. `w` is the
// map's area factor, exactly 1 without a taper (which returns uv untouched).
float2 DesignCoord(float2 uv, float2 halfSize, float taper, float axis, out float w)
{
    w = 1.0;
    if (taper == 0.0) return uv;

    bool horizontal = axis < 0.5;
    float slide = horizontal ? uv.y : uv.x;     // the coordinate the edges slide along
    w = horizontal ? TaperW(taper, slide, halfSize.x, halfSize.y)
                   : TaperW(taper, slide, halfSize.y, halfSize.x);
    return horizontal ? float2(uv.x / w, uv.y) : float2(uv.x, uv.y / w);
}

// C2 stand-in for max(x, 0) over [-w, w] (an integrated smoothstep); w = 0 is max(x, 0).
float2 EaseRamp(float2 x, float2 w)
{
    float2 ws = max(w, 1e-5);
    float2 t = saturate(x * (0.5 / ws) + 0.5);
    float2 eased = ws * t * t * t * (2.0 - t);
    return lerp(eased, x, step(ws, x));
}

// Stands in for max(q, 0) in the rounded corner term, so the curvature rises smoothly from 0 at
// each straight edge instead of stepping to 1/r at the join. q = abs(p) - halfSize + rr.
float2 EaseCornerQ(float2 q, float2 halfSize, float rr)
{
    // Each axis eases only along its own straight edge, so a Round pill's tip and a
    // circle keep their exact arc.
    float2 w = min(0.4 * rr, 0.5 * max(halfSize - rr, 0.0));
    // Full ease near the arc, none deep inside, where both components are small and the
    // ramp would otherwise bend the inner level sets of a wide band.
    float2 wt = saturate(q.yx * (1.0 / max(0.3 * rr, 1e-5)) - 0.8333333);
    return lerp(max(q, 0.0), EaseRamp(q, w), wt);
}

// signed distance to a rounded box centered at the origin, with per-corner radii (TL TR BR BL)
float RoundedBoxSDF(float2 p, float2 halfSize, float4 r)
{
    float rr = p.x > 0.0 ? (p.y > 0.0 ? r.y : r.z) : (p.y > 0.0 ? r.x : r.w);
    float2 q = abs(p) - halfSize + rr;
    return min(max(q.x, q.y), 0.0) + length(EaseCornerQ(q, halfSize, rr)) - rr;
}

// octagon: the box with a 45-degree chamfer of size r cut off each corner. Exact inside and on
// every facet; only slightly underestimates far outside a convex vertex.
float ChamferBoxSDF(float2 p, float2 halfSize, float4 r)
{
    float rr = p.x > 0.0 ? (p.y > 0.0 ? r.y : r.z) : (p.y > 0.0 ? r.x : r.w);
    float2 a = abs(p);
    float dx = a.x - halfSize.x;
    float dy = a.y - halfSize.y;
    float dd = (a.x + a.y - (halfSize.x + halfSize.y - rr)) * 0.70710678; // 45-degree cut
    return max(max(dx, dy), dd);
}

// Squircle corner term: how far outside the superellipse arc |x|^n + |y|^n = rr^n the point m sits
// (m = the corner-relative coordinate, clamped at 0). The L-n norm is divided by its gradient to
// make it a first-order distance; a zero-radius corner drops back to n = 2 (Euclidean).
float SquircleCornerDistance(float2 m, float rr, float expN)
{
    float n = rr > 1e-4 ? expN : 2.0;
    float ax = pow(m.x, n);
    float ay = pow(m.y, n);
    float S = ax + ay;
    // along an edge / in the interior one or both components are 0, the norm reduces to
    // the surviving component (its gradient is exactly 1 there) and this returns -rr,
    // which is what the rounded form does too
    if (S <= 0.0) return -rr;
    float f = pow(S, 1.0 / n);
    float g = length(float2(ax / max(m.x, 1e-6), ay / max(m.y, 1e-6)) * (f / S));
    return (f - rr) / max(g, 1e-4);
}

float SquircleBoxSDF(float2 p, float2 halfSize, float4 r, float expN)
{
    float rr = p.x > 0.0 ? (p.y > 0.0 ? r.y : r.z) : (p.y > 0.0 ? r.x : r.w);
    float2 q = abs(p) - halfSize + rr;
    return min(max(q.x, q.y), 0.0) + SquircleCornerDistance(max(q, 0.0), rr, expN);
}

// The mask's own shape, whichever corner style it uses. The style is a uniform, so the branch is
// uniform across the whole draw. A child cannot know its mask's style when its material is picked,
// so this one case cannot be keyworded away: every variant compiles all three cases.
float ClipShapeSDF(float2 p, float2 halfSize, float4 r)
{
    return _RoundedClipStyle < 0.5 ? RoundedBoxSDF(p, halfSize, r)
         : _RoundedClipStyle < 1.5 ? ChamferBoxSDF(p, halfSize, r)
         : SquircleBoxSDF(p, halfSize, r, _RoundedClipExponent);
}

// Per-side soft-mask falloff: four half-plane ramps, min-combined, so a side with softness 0 stays
// hard and two adjacent soft sides never darken each other in the corner. p is the mask's
// un-sheared, un-tapered coordinate, so the fade follows a slanted edge.
float ClipSoftnessFade(float2 p, float2 halfSize)
{
    if (!any(_RoundedClipSoftness)) return 1.0;
    float4 dist = float4(p.x + halfSize.x, halfSize.x - p.x,
                         halfSize.y - p.y, p.y + halfSize.y); // left, right, top, bottom
    float4 f = saturate(dist / max(_RoundedClipSoftness, 0.0001));
    return min(min(f.x, f.y), min(f.z, f.w));
}

// Analytic coverage of the progress wipe: 1 = fully shown, 0 = hidden. prog: x amount, y method
// (0 linear / 1 radial), z origin (0 top, 1 right, 2 bottom, 3 left), w clockwise. amount is
// constant per quad, so the early returns cannot split a derivative quad. Linear: an axis-aligned
// edge, 1px anti-aliased. Radial: a pie built from two center rays - intersection when the sweep
// is <=180 degrees, union when it is reflex - so there is no atan2 wrap seam.
float ProgressCoverage(float2 p, float2 halfSize, float4 prog)
{
    float amount = prog.x;
    if (amount >= 0.9995) return 1.0;
    if (amount <= 0.0005) return 0.0;

    float origin = prog.z; // 0 top, 1 right, 2 bottom, 3 left

    if (prog.y < 0.5) // linear
    {
        float2 n = p / max(halfSize, 0.0001);        // -1..1 across the rect
        float t = origin < 0.5 ? 0.5 - n.y * 0.5     // top
                : origin < 1.5 ? 0.5 - n.x * 0.5     // right
                : origin < 2.5 ? 0.5 + n.y * 0.5     // bottom
                :                0.5 + n.x * 0.5;    // left
        return saturate((amount - t) / max(fwidth(t), 1e-5) + 0.5);
    }

    // radial: sweep from the origin angle; clockwise reverses the direction
    const float PI = 3.14159265;
    float a0 = origin < 0.5 ? PI * 0.5               // top
             : origin < 1.5 ? 0.0                    // right
             : origin < 2.5 ? -PI * 0.5              // bottom
             :                PI;                    // left
    float dir = prog.w > 0.5 ? -1.0 : 1.0;
    float sweep = amount * 2.0 * PI;
    float a1 = a0 + dir * sweep;
    float s0, c0, s1, c1;
    sincos(a0, s0, c0);
    sincos(a1, s1, c1);
    float2 n0 = dir * float2(-s0, c0);   // start-ray normal, pointing into the sector
    float2 n1 = -dir * float2(-s1, c1);  // end-ray normal, pointing back into the sector
    float d0 = dot(p, n0);
    float d1 = dot(p, n1);
    float e0 = saturate(d0 / max(fwidth(d0), 1e-5) + 0.5);
    float e1 = saturate(d1 / max(fwidth(d1), 1e-5) + 0.5);
    return sweep <= PI ? min(e0, e1) : max(e0, e1);
}

#endif // UISHAPES_COMMON_INCLUDED
