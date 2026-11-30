using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Builds and shares the signed distance fields that let effects follow a sprite's shape.
    /// </summary>
    /// <remarks>
    /// One field per (sprite region, size), shared by every shape that asks for it and released when
    /// the last one lets go. Nothing is written to disk and no import setting is required: the field
    /// is rendered from the sprite with UIShapeField.shader and lives only in memory.
    ///
    /// Generation needs no render feature and no custom pass, on any pipeline, because it never
    /// reads the camera. Keep it that way: an offscreen Graphics.Blit is what makes this portable.
    ///
    /// It must also never run WHILE something is rendering: a blit issued inside a repaint
    /// retargets the surface being drawn and tears the frame. Pump is the only entry point that
    /// blits, and it enforces that itself. Acquire, which a canvas pass DOES reach, only registers
    /// the work.
    /// </remarks>
    internal static class UIShapeFieldCache
    {
        // A field only has to describe the silhouette at the size the shape is drawn, so its
        // resolution follows the shape and never the source. A 4096-pixel sprite on a small icon
        // costs exactly what a 256-pixel one costs.
        const int MinLongSide = 64;
        const int MaxLongSide = 512;
        // The first reduction is bilinear, so anything past this would alias. Larger sources take
        // one extra halving instead.
        const int MaxExtractLongSide = 2048;
        // Above this, the halving chain advances one step per frame so a very large sprite cannot
        // stall a single frame.
        const int SpreadLongSide = 1024;
        // An empty band around the picture, as a fraction of the long side, on each side. The field
        // is grown to carry it, so the picture keeps its own resolution. Without it the field stops
        // where the sprite stops, and an effect that reaches past a silhouette which touches that
        // edge has only a repeated border texel to read: its distance is then right straight out
        // from the edge and too small to the sides, which flattens a cap into a kinked bar.
        // Costs 1.25x per axis of memory and of the seed/flood/resolve work.
        const float MarginFraction = 0.125f;

        /// <summary>
        /// Lays the sprite out as a 9-slice over the field instead of filling it, so the field
        /// describes the silhouette a Sliced shape actually draws. Default means "not sliced".
        /// </summary>
        /// <remarks>
        /// Both border sets are (left, bottom, right, top): Dst as fractions of the field's own
        /// picture, Src as fractions of the sprite's UV rect. They are what makes this layout
        /// DIFFERENT per shape size, so they belong in the key: two panels of different sizes
        /// share a sprite but not a field.
        /// </remarks>
        internal readonly struct SliceLayout : IEquatable<SliceLayout>
        {
            internal readonly bool Sliced;
            internal readonly bool FillCenter;
            internal readonly Vector4 Dst;
            internal readonly Vector4 Src;

            internal SliceLayout(Vector4 dst, Vector4 src, bool fillCenter)
            {
                Sliced = true;
                FillCenter = fillCenter;
                Dst = dst;
                Src = src;
            }

            public bool Equals(SliceLayout other) =>
                Sliced == other.Sliced && FillCenter == other.FillCenter
                && Dst == other.Dst && Src == other.Src;

            public override bool Equals(object obj) => obj is SliceLayout other && Equals(other);

            public override int GetHashCode()
            {
                if (!Sliced) return 0;
                int h = Dst.GetHashCode();
                h = (h * 397) ^ Src.GetHashCode();
                h = (h * 397) ^ (FillCenter ? 1 : 0);
                return h;
            }
        }

        internal readonly struct FieldKey : IEquatable<FieldKey>
        {
            readonly UIShapeObjectId _textureId;
            readonly Vector4 _uvRect;
            readonly int _longSide;
            // The picture's own size in texels. Derived from (pixelSize, longSide), so it is
            // redundant for a plain field and load-bearing for a sliced one: there the picture
            // takes the SHAPE's aspect, which longSide alone does not pin down.
            readonly Vector2Int _picture;
            readonly SliceLayout _slice;

            internal FieldKey(UIShapeObjectId textureId, Vector4 uvRect, int longSide,
                Vector2Int picture, SliceLayout slice)
            {
                _textureId = textureId;
                _uvRect = uvRect;
                _longSide = longSide;
                _picture = picture;
                _slice = slice;
            }

            internal bool IsValid => _textureId.IsValid;
            internal int LongSide => _longSide;
            internal Vector4 UvRect => _uvRect;
            internal SliceLayout Slice => _slice;

            /// <summary>
            /// Whether two keys describe the same sprite region, differing only in resolution or
            /// layout. A shape may keep showing an old field while a replacement builds ONLY then:
            /// across a sprite change the old silhouette belongs to a picture no longer drawn.
            /// </summary>
            internal bool SameSource(FieldKey other) =>
                _textureId == other._textureId && _uvRect == other._uvRect;

            public bool Equals(FieldKey other) =>
                _textureId == other._textureId && _uvRect == other._uvRect
                && _longSide == other._longSide && _picture == other._picture
                && _slice.Equals(other._slice);

            public override bool Equals(object obj) => obj is FieldKey other && Equals(other);

            public override int GetHashCode()
            {
                int h = _textureId.GetHashCode();
                h = (h * 397) ^ _uvRect.GetHashCode();
                h = (h * 397) ^ _longSide;
                h = (h * 397) ^ _picture.GetHashCode();
                h = (h * 397) ^ _slice.GetHashCode();
                return h;
            }
        }

        class Entry
        {
            public RenderTexture Field;      // the resolved field; null until Ready
            public int Users;
            public bool Ready;
            public bool Failed;              // unsupported formats: stop retrying, draw nothing

            // Halving chain state, carried across frames for a large source.
            public RenderTexture Chain;
            public Vector2Int Target;      // the picture's own size, which the halving chain aims at
            public Vector2Int Padded;      // the field's size: the picture plus a band on each side
            public int Margin;             // that band, in texels
            public Vector4 UvRect;
            public Vector2 PixelSize;
            public int LongSide;
            public Texture Source;
            public Shader Shader;
            public SliceLayout Slice;
        }

        static readonly Dictionary<FieldKey, Entry> s_entries = new Dictionary<FieldKey, Entry>();
        // The entries that still owe a step this frame. Pump refills it once per frame and drains
        // it; Acquire appends to it, so work registered after Update is still served this frame.
        static readonly List<Entry> s_todo = new List<Entry>();
        static Material s_material;
        static int s_pumpedFrame = -1;
        // How deeply we are inside a render, and the frame that count belongs to. A caller can
        // enable UI from a camera or pipeline callback, so Pump has to know for itself; the frame
        // stamp lets a count an exception left standing heal on the next frame rather than stop
        // every field from ever building.
        static int s_renderDepth;
        static int s_renderFrame = -1;

        static readonly int SrcRectId = Shader.PropertyToID("_SrcRect");
        static readonly int DstRectId = Shader.PropertyToID("_DstRect");
        static readonly int FieldSizeId = Shader.PropertyToID("_FieldSize");
        static readonly int StepSizeId = Shader.PropertyToID("_StepSize");
        static readonly int SliceDstId = Shader.PropertyToID("_SliceDst");
        static readonly int SliceSrcId = Shader.PropertyToID("_SliceSrc");
        static readonly int SliceFillCenterId = Shader.PropertyToID("_SliceFillCenter");

        const int PassExtract = 0;
        const int PassDownsample = 1;
        const int PassSeed = 2;
        const int PassFlood = 3;
        const int PassResolve = 4;
        const int PassExtractSliced = 5;

        /// <summary>
        /// Identifies the field a shape needs. Default (invalid) when there can be no field.
        /// </summary>
        /// <remarks>
        /// uvRect MUST be the region UIShape.SpriteUVRect produced for the same sprite: the field
        /// has to cover exactly the region the Texture slot samples, or the silhouette the effects
        /// follow sits somewhere other than the picture. A sprite meshed Tight has a textureRect
        /// smaller than its rect, which is what makes deriving the region here wrong.
        ///
        /// pixelSize is the PICTURE's size in source texels, which for a plain field is that same
        /// sprite's pixel size. A SLICED field instead passes the shape measured in sprite pixels,
        /// and that one substitution is what makes the two lines below serve both: the picture
        /// takes the shape's aspect, and the resolution lands at about one texel per sprite pixel
        /// in the borders, which is where a 9-slice keeps its detail.
        /// </remarks>
        internal static FieldKey KeyFor(Texture texture, Vector4 uvRect, Vector2 pixelSize,
            float shapeLongSide, SliceLayout slice = default)
        {
            if (texture == null || pixelSize.x < 1f || pixelSize.y < 1f) return default;
            if (uvRect.z <= 0f || uvRect.w <= 0f) return default;

            int want = Mathf.NextPowerOfTwo(Mathf.Max(1, Mathf.CeilToInt(shapeLongSide)));
            int sourceLong = Mathf.NextPowerOfTwo(Mathf.CeilToInt(Mathf.Max(pixelSize.x, pixelSize.y)));
            int longSide = Mathf.Clamp(Mathf.Min(want, sourceLong), MinLongSide, MaxLongSide);
            FieldSizes(pixelSize, longSide, out Vector2Int picture, out int _, out Vector2Int _);
            return new FieldKey(UIShapeObjectId.Of(texture), uvRect, longSide, picture, slice);
        }

        /// <summary>
        /// The picture's size in texels, the band around it, and the field size that carries both.
        /// </summary>
        /// <remarks>
        /// The ONE place these sizes are worked out. Begin builds from it and PictureRect reports
        /// from it: two copies of this arithmetic drifting apart would put every traced effect a
        /// texel off the picture, on the sprites that hit the minimum clamp and nowhere else.
        /// </remarks>
        static void FieldSizes(Vector2 pixelSize, int longSide,
            out Vector2Int picture, out int margin, out Vector2Int padded)
        {
            float scale = longSide / Mathf.Max(pixelSize.x, pixelSize.y);
            picture = new Vector2Int(
                Mathf.Max(8, Mathf.RoundToInt(pixelSize.x * scale)),
                Mathf.Max(8, Mathf.RoundToInt(pixelSize.y * scale)));
            margin = Mathf.Max(1, Mathf.RoundToInt(longSide * MarginFraction));
            padded = new Vector2Int(picture.x + margin * 2, picture.y + margin * 2);
        }

        /// <summary>
        /// Where the picture sits inside its field, as (uMin, vMin, uSize, vSize).
        /// </summary>
        /// <remarks>
        /// The field is larger than the picture (see MarginFraction), so a shape that maps its own
        /// rect onto the field has to go through this. Answers from the key alone, because UIShape
        /// needs it in the same pass that acquires the field, before the entry exists.
        /// </remarks>
        internal static Vector4 PictureRect(FieldKey key, Vector2 pixelSize)
        {
            if (!key.IsValid || pixelSize.x < 1f || pixelSize.y < 1f) return new Vector4(0f, 0f, 1f, 1f);
            FieldSizes(pixelSize, key.LongSide, out Vector2Int picture, out int margin,
                out Vector2Int padded);
            return new Vector4(
                (float)margin / padded.x, (float)margin / padded.y,
                (float)picture.x / padded.x, (float)picture.y / padded.y);
        }

        /// <summary>Takes a reference on a field, starting its generation if it is the first.</summary>
        internal static void Acquire(FieldKey key, Texture texture, Vector2 pixelSize, Shader shader)
        {
            if (!key.IsValid || texture == null) return;
            if (s_entries.TryGetValue(key, out Entry entry))
            {
                entry.Users++;
                return;
            }

            entry = new Entry
            {
                Users = 1,
                Source = texture,
                UvRect = key.UvRect,
                PixelSize = pixelSize,
                LongSide = key.LongSide,
                Slice = key.Slice
            };
            entry.Shader = shader;
            s_entries.Add(key, entry);
            s_todo.Add(entry);   // lets Pump serve work that arrived after Update, in the same frame
        }

        /// <summary>Gives a reference back, freeing the field once nothing uses it.</summary>
        internal static void Release(FieldKey key)
        {
            if (!key.IsValid || !s_entries.TryGetValue(key, out Entry entry)) return;
            if (--entry.Users > 0) return;
            Dispose(entry);
            s_entries.Remove(key);
        }

        /// <summary>The field for a key, or null while it is still being built.</summary>
        internal static Texture Field(FieldKey key)
        {
            if (!key.IsValid || !s_entries.TryGetValue(key, out Entry entry)) return null;
            // A lost device frees render textures without telling us. Disposing puts the entry back
            // in the state Pump rebuilds from; the alternative is effects that silently read black.
            if (entry.Ready && (entry.Field == null || !entry.Field.IsCreated()))
            {
                Dispose(entry);
                s_todo.Add(entry);   // outstanding work again, so serve it in this frame
            }
            return entry.Ready ? entry.Field : null;
        }

        /// <summary>
        /// Whether a field has finished one way or the other: built, or given up on.
        /// </summary>
        /// <remarks>
        /// A shape swapping one field for another keeps showing the old one until this says the
        /// replacement has settled. Failed counts, or a field that can never build would leave the
        /// old one held for the life of the shape.
        /// </remarks>
        internal static bool Settled(FieldKey key) =>
            key.IsValid && s_entries.TryGetValue(key, out Entry entry) && (entry.Ready || entry.Failed);

        /// <summary>Marks the start of a render, during which Pump does nothing.</summary>
        /// <remarks>
        /// The pipeline's own callbacks are hooked below. UIShape adds the canvas pass, which is a
        /// render this class cannot see from a camera callback. Always pair this with EndRender in
        /// a finally.
        /// </remarks>
        internal static void BeginRender()
        {
            if (s_renderFrame != Time.frameCount) { s_renderFrame = Time.frameCount; s_renderDepth = 0; }
            s_renderDepth++;
        }

        /// <summary>Marks the end of a render begun with BeginRender.</summary>
        internal static void EndRender()
        {
            if (s_renderDepth > 0) s_renderDepth--;
        }

        static bool InRender => s_renderDepth > 0 && s_renderFrame == Time.frameCount;

        /// <summary>
        /// Renders whatever generation is outstanding. The ONLY place that blits.
        /// </summary>
        /// <remarks>
        /// UIShape drives it from Update, from OnEnable so a shape switched on after Update still
        /// gets its field in the same frame, and an editor hook drives it while the editor is idle.
        /// A call that lands inside a render is dropped rather than obeyed: see the class remarks.
        /// Nothing is lost by that, because Update pumps again on the next frame.
        ///
        /// It may therefore run SEVERAL times in one frame, but it costs only what the outstanding
        /// entries cost: the table is walked once a frame to fill the drain list, and an entry
        /// leaves that list as soon as it has stepped. That one step per frame is what keeps a very
        /// large source from running its whole halving chain in a single frame.
        /// </remarks>
        internal static void Pump()
        {
            if (s_entries.Count == 0 || InRender) return;
            if (s_pumpedFrame != Time.frameCount)
            {
                s_pumpedFrame = Time.frameCount;
                s_todo.Clear();
                foreach (KeyValuePair<FieldKey, Entry> pair in s_entries)
                {
                    Entry pending = pair.Value;
                    if (!pending.Ready && !pending.Failed) s_todo.Add(pending);
                }
            }
            if (s_todo.Count == 0) return;

            // Graphics.Blit LEAVES its destination bound, so the last blit below would otherwise
            // keep a field bound for as long as it lives. Releasing a bound texture is what Unity
            // warns about ("Releasing render texture that is set to be RenderTexture.active!"), and
            // it is raised at the disposal, far from the blit that caused it. Restoring what the
            // caller had bound also keeps this out of anyone else's rendering: the class contract
            // is an offscreen build that touches nothing else.
            RenderTexture bound = RenderTexture.active;
            try
            {
                // By index and re-reading Count: Acquire appends here, and must be able to do so
                // even if it is ever reached from inside this loop.
                for (int i = 0; i < s_todo.Count; i++)
                {
                    Entry entry = s_todo[i];
                    // Users drops to zero when the last shape let go, which also removed the entry
                    // from the table. Stepping it now would build a field nothing will ever free.
                    if (entry.Ready || entry.Failed || entry.Users <= 0) continue;
                    if (entry.Chain == null) Begin(entry, entry.Shader);
                    else Step(entry, entry.Shader);
                }
            }
            finally
            {
                s_todo.Clear();
                RenderTexture.active = bound;
            }
        }

        static Material GetMaterial(Shader shader)
        {
            if (shader == null) return null;
            if (s_material == null || s_material.shader != shader)
            {
                if (s_material != null) DestroyObject(s_material);
                s_material = new Material(shader)
                {
                    name = "UI Shape Field",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            return s_material;
        }

        static void Begin(Entry entry, Shader shader)
        {
            Material mat = GetMaterial(shader);
            Texture tex = entry.Source;
            if (mat == null || tex == null
                || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
            {
                entry.Failed = true;
                return;
            }

            Vector2 px = entry.PixelSize;
            // Target is the PICTURE's size: the halving chain, the extract cap and the frame
            // spreading all aim at it. The band is added by Finish, at the last step.
            FieldSizes(px, entry.LongSide, out Vector2Int picture, out int margin, out Vector2Int padded);
            entry.Target = picture;
            entry.Margin = margin;
            entry.Padded = padded;

            // Pull the sprite's own region out of its (atlas) texture first, so nothing that
            // follows has to know about atlases. One bilinear step, capped so it never skips
            // more than a factor of two.
            //
            // A SLICED entry composes the 9-slice in that same step, so the chain holds the layout
            // the shape draws rather than the sprite. Its own reduction is per cell, so the cap
            // measures the worst cell instead of the whole picture; everything after this point
            // is layout-blind, and halving a composed picture is just a smaller version of the
            // same layout, so Step and Finish need to know nothing about any of it.
            Vector2Int start;
            if (entry.Slice.Sliced)
            {
                // Grow the composition until the worst cell reduces by no more than two, then let
                // the halving chain take it back down to Target.
                float grow = Mathf.Clamp(Mathf.Ceil(WorstSliceReduction(entry, px) * 0.5f), 1f, 8f);
                start = new Vector2Int(
                    Mathf.Clamp(Mathf.RoundToInt(entry.Target.x * grow), entry.Target.x, MaxExtractLongSide),
                    Mathf.Clamp(Mathf.RoundToInt(entry.Target.y * grow), entry.Target.y, MaxExtractLongSide));
            }
            else
            {
                float extract = Mathf.Min(1f, MaxExtractLongSide / Mathf.Max(px.x, px.y));
                start = new Vector2Int(
                    Mathf.Max(entry.Target.x, Mathf.RoundToInt(px.x * extract)),
                    Mathf.Max(entry.Target.y, Mathf.RoundToInt(px.y * extract)));
            }

            mat.SetVector(SrcRectId, entry.UvRect);
            mat.SetVector(DstRectId, new Vector4(0f, 0f, 1f, 1f));   // fill it: the band comes later
            if (entry.Slice.Sliced)
            {
                mat.SetVector(SliceDstId, entry.Slice.Dst);
                mat.SetVector(SliceSrcId, entry.Slice.Src);
                mat.SetFloat(SliceFillCenterId, entry.Slice.FillCenter ? 1f : 0f);
            }

            entry.Chain = NewTarget(start, RenderTextureFormat.ARGBHalf, FilterMode.Bilinear);
            Graphics.Blit(tex, entry.Chain, mat, entry.Slice.Sliced ? PassExtractSliced : PassExtract);

            // A small sprite finishes here and now; a large one gives the halvings a frame each.
            if (Mathf.Max(start.x, start.y) <= SpreadLongSide) Step(entry, shader);
        }

        /// <summary>
        /// How much the most minified cell of a 9-slice shrinks its source, at the picture's own
        /// size. 1 or less means no cell is minified and the composition can be read straight.
        /// </summary>
        static float WorstSliceReduction(Entry entry, Vector2 px)
        {
            Vector4 d = entry.Slice.Dst, src = entry.Slice.Src;
            // px is the SPRITE's pixel size here, not the picture's: the cells read the sprite.
            float sw = Mathf.Max(px.x, 1f), sh = Mathf.Max(px.y, 1f);
            float worst = 1f;
            worst = Mathf.Max(worst, Band(src.x, d.x, sw, entry.Target.x));   // left border
            worst = Mathf.Max(worst, Band(src.z, d.z, sw, entry.Target.x));   // right border
            worst = Mathf.Max(worst, Band(src.y, d.y, sh, entry.Target.y));   // bottom border
            worst = Mathf.Max(worst, Band(src.w, d.w, sh, entry.Target.y));   // top border
            worst = Mathf.Max(worst,
                Band(1f - src.x - src.z, 1f - d.x - d.z, sw, entry.Target.x)); // middle column
            worst = Mathf.Max(worst,
                Band(1f - src.y - src.w, 1f - d.y - d.w, sh, entry.Target.y)); // middle row
            return worst;
        }

        // Source pixels behind one band, against the destination texels it has to fill. A collapsed
        // band reduces nothing, because it is never sampled.
        static float Band(float srcFraction, float dstFraction, float sourcePixels, int targetTexels)
        {
            if (dstFraction <= 1e-4f || srcFraction <= 0f) return 1f;
            return srcFraction * sourcePixels / (dstFraction * Mathf.Max(targetTexels, 1));
        }

        static void Step(Entry entry, Shader shader)
        {
            Material mat = GetMaterial(shader);
            if (mat == null) { entry.Failed = true; return; }

            // Halve until the next halving would undershoot, then let Resolve's own bilinear
            // step land the last (at most 2x) reduction exactly on the target.
            while (entry.Chain.width >= entry.Target.x * 2 && entry.Chain.height >= entry.Target.y * 2)
            {
                var half = new Vector2Int(entry.Chain.width / 2, entry.Chain.height / 2);
                RenderTexture next = NewTarget(half, RenderTextureFormat.ARGBHalf, FilterMode.Bilinear);
                Graphics.Blit(entry.Chain, next, mat, PassDownsample);
                ReleaseTarget(ref entry.Chain);
                entry.Chain = next;
                if (Mathf.Max(half.x, half.y) > SpreadLongSide) return; // one step this frame
            }

            Finish(entry, mat);
        }

        static void Finish(Entry entry, Material mat)
        {
            // Everything from here on runs at the PADDED size: the flood has to reach into the band
            // for the band to hold real distances, and the resolved field's own units follow from
            // the size the flood ran at.
            Vector2Int size = entry.Padded;
            mat.SetVector(FieldSizeId, new Vector4(size.x, size.y, 0f, 0f));

            // Seed and flood carry seed COORDINATES, which must never be blended: a bilinear mix
            // of two seed positions names a third point that is not a seed.
            RenderTexture a = NewTarget(size, RenderTextureFormat.ARGBHalf, FilterMode.Point);
            RenderTexture b = NewTarget(size, RenderTextureFormat.ARGBHalf, FilterMode.Point);

            // Unconditional: this blit is what lands the picture on its final size AND sets it into
            // the band. Extract reads empty outside the destination rect, which is the band.
            mat.SetVector(SrcRectId, new Vector4(0f, 0f, 1f, 1f));
            mat.SetVector(DstRectId, new Vector4(
                (float)entry.Margin / size.x, (float)entry.Margin / size.y,
                (float)entry.Target.x / size.x, (float)entry.Target.y / size.y));
            {
                RenderTexture exact = NewTarget(size, RenderTextureFormat.ARGBHalf, FilterMode.Bilinear);
                Graphics.Blit(entry.Chain, exact, mat, PassExtract);
                ReleaseTarget(ref entry.Chain);
                entry.Chain = exact;
            }
            mat.SetVector(DstRectId, new Vector4(0f, 0f, 1f, 1f));   // the passes below fill their target

            Graphics.Blit(entry.Chain, a, mat, PassSeed);
            ReleaseTarget(ref entry.Chain);

            // Jump flooding: halve the step each pass until neighbours are one texel apart. Every
            // texel then holds the nearest seed anywhere in the field, in log2(size) passes.
            for (int step = Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y)) / 2; step >= 1; step /= 2)
            {
                mat.SetVector(StepSizeId, new Vector4((float)step / size.x, (float)step / size.y, 0f, 0f));
                Graphics.Blit(a, b, mat, PassFlood);
                (a, b) = (b, a);
            }

            // Mips on the FIELD only. The picture is drawn through the sprite's own mip chain
            // whenever the shape is smaller than the sprite, so its edge is filtered by the same
            // amount; a field sampled without mips gives an effect a narrower ramp than the picture
            // it sits on, and the rest of the picture's ramp then shows past the effect as a pale
            // rim. Only the coverage channel reads them (see UIShape.shader).
            RenderTexture field = NewTarget(size, FieldFormat(), FilterMode.Bilinear, mips: true);
            field.name = "UIShape Field";
            Graphics.Blit(a, field, mat, PassResolve);
            field.GenerateMips();

            ReleaseTarget(ref a);
            ReleaseTarget(ref b);
            entry.Field = field;
            entry.Ready = true;
        }

        // Two channels: the distance and the alpha it came from (see UIShapeField.shader).
        static RenderTextureFormat FieldFormat() =>
            SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)
                ? RenderTextureFormat.RGHalf
                : RenderTextureFormat.ARGBHalf;

        static RenderTexture NewTarget(Vector2Int size, RenderTextureFormat format, FilterMode filter,
            bool mips = false)
        {
            var rt = new RenderTexture(size.x, size.y, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "UIShape Field (work)",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = filter,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = mips,
                autoGenerateMips = false
            };
            rt.Create();
            return rt;
        }

        static void ReleaseTarget(ref RenderTexture rt)
        {
            if (rt == null) return;

            // Never release the bound target. Pump restores the binding it found, so this should
            // not happen — but a disposal can also come from Field() after a lost device, at a
            // moment this class did not choose, and the warning it raises names neither the shape
            // nor the blit that bound it.
            if (RenderTexture.active == rt) RenderTexture.active = null;

            rt.Release();
            DestroyObject(rt);
            rt = null;
        }

        static void Dispose(Entry entry)
        {
            ReleaseTarget(ref entry.Chain);
            RenderTexture field = entry.Field;
            ReleaseTarget(ref field);
            entry.Field = null;
            entry.Ready = false;
        }

        internal static void DestroyObject(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        // Both pipelines, hooked once. The callbacks are static methods, so subscribing allocates
        // nothing per frame, and the -= before each += keeps a domain reload from doubling them.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void HookRender()
        {
            Camera.onPreCull -= CameraBegin;
            Camera.onPreCull += CameraBegin;
            Camera.onPostRender -= CameraEnd;
            Camera.onPostRender += CameraEnd;
            RenderPipelineManager.beginContextRendering -= ContextBegin;
            RenderPipelineManager.beginContextRendering += ContextBegin;
            RenderPipelineManager.endContextRendering -= ContextEnd;
            RenderPipelineManager.endContextRendering += ContextEnd;
        }

        static void CameraBegin(Camera camera) => BeginRender();
        static void CameraEnd(Camera camera) => EndRender();
        static void ContextBegin(ScriptableRenderContext context, List<Camera> cameras) => BeginRender();
        static void ContextEnd(ScriptableRenderContext context, List<Camera> cameras) => EndRender();

        /// <summary>Frees every field. Shapes rebuild the ones they still need on the next render.</summary>
        internal static void Clear()
        {
            foreach (KeyValuePair<FieldKey, Entry> pair in s_entries) Dispose(pair.Value);
            s_entries.Clear();
            s_todo.Clear();
            if (s_material != null) { DestroyObject(s_material); s_material = null; }
            s_pumpedFrame = -1;
        }

    #if UNITY_EDITOR
        // Native render textures outlive a domain reload but their managed owners do not, which
        // Unity reports as leaked objects. Free them while the dictionary is still there.
        //
        // The editor also drives Pump: outside play mode a shape's Update runs only when the editor
        // ticks it, and a field left half built until then is a field a shape draws with.
        [UnityEditor.InitializeOnLoadMethod]
        static void HookEditor()
        {
            HookRender();   // edit mode renders too, and gets no RuntimeInitializeOnLoadMethod
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Clear;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Clear;
            UnityEditor.EditorApplication.update -= EditorPump;
            UnityEditor.EditorApplication.update += EditorPump;
        }

        static void EditorPump()
        {
            if (s_entries.Count == 0) return;
            // A tick is neither a player-loop frame nor a render, and Time.frameCount can sit still
            // for many ticks, so clear both guards rather than wait for a frame to heal them.
            s_pumpedFrame = -1;
            s_renderDepth = 0;
            Pump();
        }
    #endif
    }
}
