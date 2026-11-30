// Signed distance field of a sprite's alpha, built once per sprite by jump flooding.
// Never drawn to the screen: UIShapeFieldCache blits these passes into an offscreen target,
// and the effect slots then sample the result in place of their analytic shape distance.
//
// Pass order, as the cache runs them:
//   0 Extract     the sprite's rect out of its (atlas) texture, alpha into every channel
//   1 Downsample  one exact halving, 2x2 box
//   2 Seed        the sub-texel edge position of every boundary texel
//   3 Flood       one jump-flood step at _StepSize
//   4 Resolve     signed distance to the nearest seed
//   5 ExtractSliced  Extract, with the sprite laid out as a 9-slice over the destination
//
// The ping-pong targets are ARGBHalf and MUST be point filtered: rg carries a nearest-seed
// UV, and a bilinear blend of two seed coordinates names a third point that is not a seed.
// The resolved field is bilinear, because a distance interpolates correctly.
//
// The resolved field is two channels. R is the distance, in texels divided by the field width.
// G is the alpha the distance was built from, which is what an effect drawn ON the picture has to
// use for its own coverage: artwork edges ramp over two or three texels, and a crisp isoline would
// leave that ramp showing past the effect as a pale rim.
Shader "UI Shapes/Field"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always
        Blend Off

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        float4 _MainTex_TexelSize;

        // The sprite's rect inside its texture, as (uMin, vMin, uSize, vSize). Identity for
        // every pass after Extract, which reads one of our own full targets.
        float4 _SrcRect;
        // Where the picture sits in Extract's DESTINATION, same layout. Identity fills the target.
        // Smaller leaves an empty band around the picture, which is what gives an effect that
        // reaches past the sprite a real distance to read instead of a repeated border texel.
        float4 _DstRect;
        // Target size in texels. Turns a UV delta into an isotropic texel delta, so a field
        // that is not square still measures distance correctly.
        float2 _FieldSize;
        // One jump-flood step, in target UV.
        float2 _StepSize;
        // 9-slice, for ExtractSliced only. Border widths as (left, bottom, right, top): _SliceDst
        // as fractions of the DESTINATION picture, _SliceSrc as fractions of the source rect.
        float4 _SliceDst;
        float4 _SliceSrc;
        // 0 hollows the middle cell out, so the field grows an inner boundary as well.
        float _SliceFillCenter;

        struct v2f
        {
            float4 pos : SV_POSITION;
            float2 uv  : TEXCOORD0;
        };

        v2f vert(appdata_img v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = v.texcoord;
            return o;
        }

        // One axis of the 9-slice: the two border cells map straight across, and the middle
        // stretches. d0/d1 are that axis' borders in the destination, s0/s1 in the source.
        // A zero border collapses its cell, which the guards turn into a plain clamp.
        float SliceMap(float t, float d0, float d1, float s0, float s1)
        {
            float low = d0 > 1e-6 ? t / d0 * s0 : 0.0;
            float high = d1 > 1e-6 ? 1.0 - (1.0 - t) / d1 * s1 : 1.0;
            float mid = s0 + (t - d0) / max(1.0 - d0 - d1, 1e-6) * max(1.0 - s0 - s1, 0.0);
            return t < d0 ? low : (t > 1.0 - d1 ? high : mid);
        }

        float SeedSqDist(float2 uv, float2 seed)
        {
            float2 d = (uv - seed) * _FieldSize;
            return dot(d, d);
        }
        ENDCG

        Pass // 0 Extract
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float2 t = (i.uv - _DstRect.xy) / max(_DstRect.zw, 1e-6);
                // Saturate before sampling and mask after: the source is an ATLAS, so a coordinate
                // outside the sprite's own rect would read the artwork next to it.
                float a = tex2D(_MainTex, _SrcRect.xy + saturate(t) * _SrcRect.zw).a;
                float inside = all(t == saturate(t)) ? 1.0 : 0.0;
                return (a * inside).xxxx;
            }
            ENDCG
        }

        Pass // 1 Downsample
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                // Exactly halving, so the four source texel centres of this target texel sit
                // half a source texel away on each diagonal.
                float2 o = _MainTex_TexelSize.xy * 0.5;
                float a = tex2D(_MainTex, i.uv + float2(-o.x, -o.y)).a
                        + tex2D(_MainTex, i.uv + float2( o.x, -o.y)).a
                        + tex2D(_MainTex, i.uv + float2(-o.x,  o.y)).a
                        + tex2D(_MainTex, i.uv + float2( o.x,  o.y)).a;
                return (a * 0.25).xxxx;
            }
            ENDCG
        }

        Pass // 2 Seed
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float2 ts = _MainTex_TexelSize.xy;
                float a  = tex2D(_MainTex, i.uv).a;
                float aR = tex2D(_MainTex, i.uv + float2(ts.x, 0)).a;
                float aL = tex2D(_MainTex, i.uv - float2(ts.x, 0)).a;
                float aU = tex2D(_MainTex, i.uv + float2(0, ts.y)).a;
                float aD = tex2D(_MainTex, i.uv - float2(0, ts.y)).a;
                bool inside = a >= 0.5;

                // Put the seed where alpha actually crosses 0.5, not on the texel centre: a seed
                // snapped to the centre quantises the silhouette to whole texels, and a crisp
                // outline then shows stair steps however large the field is.
                //
                // Interpolate between THIS texel and the neighbour that straddles 0.5, rather
                // than dividing by a central-difference gradient. Artwork edges ramp over about
                // one texel, so a neighbour is usually clamped at 0 or 1; that flattens the
                // gradient and throws the seed up to a texel and a half out of place.
                float bestF = 2.0;              // above 1 means this texel is not on the boundary
                float2 bestDir = float2(0, 0);
                float4 an = float4(aR, aL, aU, aD);
                float4 dx = float4(1, -1, 0, 0);
                float4 dy = float4(0, 0, 1, -1);
                [unroll] for (int e = 0; e < 4; e++)
                {
                    float den = an[e] - a;
                    // The guard is what keeps a non-crossing neighbour from dividing by zero.
                    float f = ((an[e] >= 0.5) != inside && abs(den) > 1e-6) ? (0.5 - a) / den : 2.0;
                    if (f < bestF) { bestF = f; bestDir = float2(dx[e], dy[e]); }
                }

                // b carries this texel's own alpha through the flood, which is what gives the
                // resolved distance its sign. Flood must copy it from the centre, never from
                // the neighbour it takes the seed from.
                float2 seed = i.uv + bestDir * bestF * ts;
                return bestF <= 1.0 ? float4(seed, a, 1) : float4(-1, -1, a, 0);
            }
            ENDCG
        }

        Pass // 3 Flood
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                float2 best = c.rg;
                float bestD = best.x < 0.0 ? 1e18 : SeedSqDist(i.uv, best);

                // Clamped sampling past an edge returns that edge's texel, whose seed is a
                // real seed, so an out-of-range neighbour is redundant rather than wrong.
                [unroll] for (int y = -1; y <= 1; y++)
                {
                    [unroll] for (int x = -1; x <= 1; x++)
                    {
                        float2 s = tex2D(_MainTex, i.uv + float2(x, y) * _StepSize).rg;
                        if (s.x < 0.0) continue;
                        float d = SeedSqDist(i.uv, s);
                        if (d < bestD) { bestD = d; best = s; }
                    }
                }
                return float4(best, c.b, 1);
            }
            ENDCG
        }

        Pass // 4 Resolve
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                // No seed anywhere means the sprite is uniformly opaque or uniformly clear.
                // Both are valid: the sign then covers the whole field and every consumer
                // reads "far inside" or "far outside", which is what those sprites mean.
                float d = c.r < 0.0 ? 1e4 : length((i.uv - c.rg) * _FieldSize);
                d *= c.b >= 0.5 ? -1.0 : 1.0;
                return float4(d / max(_FieldSize.x, 1.0), c.b, 0, 1);
            }
            ENDCG
        }
        Pass // 5 ExtractSliced
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                // Extract, with one step added: the destination coordinate goes through the
                // 9-slice before it reads the source, so the field describes the silhouette the
                // shape actually draws instead of the sprite's own. Everything downstream (seed,
                // flood, resolve) is layout-blind and needs no change.
                float2 t = (i.uv - _DstRect.xy) / max(_DstRect.zw, 1e-6);
                float inside = all(t == saturate(t)) ? 1.0 : 0.0;
                t = saturate(t);

                // Fill Center off leaves a hole, and the hole is a real boundary: the flood seeds
                // it like any other, so effects trace the inner edge too.
                if (_SliceFillCenter < 0.5
                    && t.x > _SliceDst.x && t.x < 1.0 - _SliceDst.z
                    && t.y > _SliceDst.y && t.y < 1.0 - _SliceDst.w) inside = 0.0;

                float2 st = float2(
                    SliceMap(t.x, _SliceDst.x, _SliceDst.z, _SliceSrc.x, _SliceSrc.z),
                    SliceMap(t.y, _SliceDst.y, _SliceDst.w, _SliceSrc.y, _SliceSrc.w));
                // The source is an ATLAS, so clamp before sampling, exactly as Extract does.
                float a = tex2D(_MainTex, _SrcRect.xy + saturate(st) * _SrcRect.zw).a;
                return (a * inside).xxxx;
            }
            ENDCG
        }
    }

    Fallback Off
}
