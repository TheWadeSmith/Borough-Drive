using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Internal graphic spawned and driven by UIShape - not meant to be added by hand.
    /// Draws a single quad padded around the source element's rect for one effect slot. Every effect
    /// parameter travels in vertex channels (uv0-uv3), so all effects of the same KIND across the
    /// canvas share one static material and UGUI batches them (premultiplied alpha covers Normal and
    /// Additive; Multiply uses its own blend state). The material is per effect MODE - see s_shared -
    /// so each quad's fragment shader contains only its own effect's math; a canvas
    /// costs at most one draw call per distinct mode in use, and same-mode effects still batch. The
    /// Texture slot with a sprite assigned is the exception: it binds the sprite as its main texture,
    /// so UGUI gives it its own draw call by texture, just like Image.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public class UIShapeRenderer : MaskableGraphic, ICanvasRaycastFilter
    {
        public const string ShaderName = "UI Shapes/UIShape";

        // Only TexCoord channels: normal and tangent are NOT reliable for packed data - URP/HDRP
        // regenerate them per-vertex during UI batching, corrupting anything stored there (a black
        // fill decoded to blue). All effect params live in uv0-uv3.
        const AdditionalCanvasShaderChannels RequiredChannels =
            AdditionalCanvasShaderChannels.TexCoord1 |
            AdditionalCanvasShaderChannels.TexCoord2 |
            AdditionalCanvasShaderChannels.TexCoord3;

        static readonly int SrcBlendId = Shader.PropertyToID("_SrcBlend");
        static readonly int DstBlendId = Shader.PropertyToID("_DstBlend");
        static readonly int SrcBlendAId = Shader.PropertyToID("_SrcBlendA");
        static readonly int DstBlendAId = Shader.PropertyToID("_DstBlendA");
        static readonly int MultiplyId = Shader.PropertyToID("_Multiply");
        static readonly int AlphaClipId = Shader.PropertyToID("_AlphaClip");
        static readonly int EdgeSoftnessId = Shader.PropertyToID("_EdgeSoftness");
        // background blur only: the panel's own superellipse exponent (2 = the circular arc, which is
        // also what a rounded / octagonal / sharp panel publishes, so the blur shader takes its
        // existing path unless this rises above 2)
        static readonly int SquircleExponentId = Shader.PropertyToID("_SquircleExponent");
        static readonly int CoverOpacityId = Shader.PropertyToID("_CoverOpacity");

        // Per-variant static materials:
        // [mode 0-10] x [normal/multiply blend] x [skew level 0-2] x [other corner styles/squircle].
        // Each enables one UISHAPES_MODE_* keyword (plus UISHAPES_SKEW when the shape asks for the
        // corrections, or UISHAPES_TAPER when it needs only the projective coordinate recovery, and
        // UISHAPES_SQUIRCLE for a superellipse corner), so every quad runs a
        // fragment shader containing only its own effect's math - the uber-shader's worst-case
        // register footprint was throttling GPU occupancy for ALL fragments on mobile. Same-material
        // quads still batch across shapes; a canvas gains at most one draw call per distinct
        // (mode, blend, skew, squircle) combination in use.
        //
        // The squircle is a KEYWORD rather than another packed style bit for exactly the occupancy
        // reason above: its superellipse math (powers, and the gradient normalization that keeps band
        // widths uniform) would otherwise sit in the shader every non-squircle shape runs. This way
        // those variants compile byte-identical code and cost nothing at all.
        // A quad under a soft mask uses a table of the same shape owned by that MASK instead (see
        // SoftClipContext): the clip shape rides on the material, so masks cannot share one. Unmasked
        // quads keep using these statics and batch exactly as they always have.
        internal const int SkewLevels = 3;   // upright / taper / corrected - see SkewLevel
        internal const int SharedCount = ModeCount * 2 * SkewLevels * 2 * 2;
        internal const int MaskFillCount = SkewLevels * 2;
        static readonly Material[] s_shared = new Material[SharedCount];
        static readonly Material[] s_maskFill = new Material[MaskFillCount]; // [skew level] x [.., squircle]
        Material _blurMaterial;
        SoftClipContext _blurClipContext; // the mask currently keeping _blurMaterial's clip in sync
        Material _ownStencilMaterial; // stencil clone we allocated ourselves (see GetModifiedMaterial)
        // Whether this quad follows the sprite's outline. Cached from the last Apply, because UGUI
        // asks for mainTexture outside it.
        bool _trace;

        // indexed by EffectParams.mode (0 drop shadow, 1 inner, 2 outline, 3 fill, 4 bevel, 6 glow,
        // 7 fill + inner shadow); names must match the multi_compile_local sets in UIShape.shader.
        //
        // Slot 5 is deliberately null: mode 5 is the Background Blur slot, which runs its own shader
        // and never reaches this table. The glow took 6 rather than reusing 5 so the packed uv2.x mode
        // field stays unambiguous (that field is 3 bits wide - values 0-7 - so 6 costs nothing).
        //
        // The glow is its OWN mode, not a variation of the drop shadow: it is a distance-field
        // falloff rather than a gaussian blur, so its corners stay parallel to the shape instead of
        // rounding off. The drop shadow keeps the blur (see UIShape.shader).
        //
        // Mode 7 is the fill with the inner shadow composited into it (see
        // UIShape.IsInnerShadowMerged): a MODE rather than a keyword axis on the fill, because 7 is
        // the last value the 3-bit packed mode field can hold and it costs 4 more compiled variants
        // where a fourth multi_compile set would have cost 24.
        //
        // Slots 8-10 are the glow, drop shadow and inner shadow with an Axis (see MaterialMode). They
        // pick a material only: their quads still pack modes 6, 0 and 1, so the packed field needs no
        // fourth bit, and an effect without an Axis keeps its plain variant and batches with every
        // other plain one.
        static readonly string[] ModeKeywords =
        {
            "UISHAPES_MODE_SHADOW", "UISHAPES_MODE_INNER", "UISHAPES_MODE_OUTLINE",
            "UISHAPES_MODE_FILL", "UISHAPES_MODE_BEVEL", null, "UISHAPES_MODE_GLOW",
            "UISHAPES_MODE_FILLINNER", "UISHAPES_MODE_GLOWAXIS", "UISHAPES_MODE_SHADOWAXIS",
            "UISHAPES_MODE_INNERAXIS"
        };
        const int ModeCount = 11;

        // The material slot for a quad: its packed mode, or the Axis slot of a glow, drop shadow or
        // inner shadow whose Axis reaches one packing step (RadiusScaleQ); below that the shadows pack
        // no scale at all. The merged fill + inner shadow (7) always carries the Axis.
        static int MaterialMode(in UIShape.EffectParams p)
        {
            if (RadiusScaleQ(p.radiusScale.x) == 0 && RadiusScaleQ(p.radiusScale.y) == 0) return p.mode;
            return p.mode == 6 ? 8 : p.mode == 0 ? 9 : p.mode == 1 ? 10 : p.mode;
        }
        // indexed by SkewLevel; level 0 enables neither keyword (the upright variant)
        static readonly string[] SkewKeywords = { null, "UISHAPES_TAPER", "UISHAPES_SKEW" };
        static readonly string[] SkewSuffix = { "", " Taper", " Skew" };
        const string SquircleKeyword = "UISHAPES_SQUIRCLE";
        // Effects that follow a sprite read its distance field in place of the analytic shape SDF.
        // A keyword, not a packed bit: the uv2.x mode field is full, and this way a shape that does
        // not follow anything compiles none of it.
        const string TraceKeyword = "UISHAPES_TRACE_TEX";

        // Squircle packing: the squareness has no room in the uv2.x code (that field is full), so it
        // rides the spare high bits of the packed corner radius in uv1.x, the same convention the skew
        // taper uses in the packed colour floats. Radius quantized to 1/16 of a canvas unit (well under
        // a pixel at any sane canvas scale, and only ever applied to a squircle quad), squareness to
        // 128 steps - smooth enough that a state transition cannot band. Max packed value
        // 65535 + 127 * 65536 = 2^23 - 1, which stays exact in the float32 vertex stream.
        const float SquircleRadiusScale = 16f;
        const float SquircleRadiusMax = 65535f / SquircleRadiusScale;   // ~4095 canvas units
        const int SquarenessSteps = 127;
        const int SquircleSquarenessShift = 65536;

        // Radius scale packing, in the squircle's format: (1 - scale) in 128 steps in the high bits of
        // the TR and BR radii, left raw while it is 0. Traced quads send x + y * 128 in uv1.x in place
        // of uMin (always >= 1 then); the glow sends both raw in uv3.xy. MUST match UIShape.shader's vert.
        const int RadiusScaleSteps = 127;
        const float RawRadiusMax = 65535f;

        [SerializeField, HideInInspector] UIShape source;
        [SerializeField, HideInInspector] EffectSlot slot;

        Shader _shader;

        public UIShape Source => source;

        /// <summary>
        /// Restricts this quad's hit area to the shape actually drawn (corner radius, octagon chamfer,
        /// slant and taper included) by forwarding to the owning shape's test.
        /// </summary>
        /// <remarks>
        /// The filter lives HERE and not on UIShape deliberately. Graphic.Raycast collects filters by
        /// walking up the parent chain, so a filter on the UIShape component gates every Graphic
        /// parented under the shape - child buttons, images, labels, nested shapes - and not just this
        /// quad. A renderer has no children, so its filter can only ever gate itself. Whether the shape
        /// is clickable at all is a separate question, already answered by this graphic's own
        /// raycastTarget (set from EffectParams.raycast in Apply).
        /// </remarks>
        public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
        {
            return source == null || source.IsRaycastLocationValid(screenPoint, eventCamera);
        }
        internal EffectSlot Slot => slot;

        Texture _lastMainTexture;

        // The Texture slot exposes its optional sprite's texture so UGUI binds it to _MainTex and
        // batches by it (different textures get their own draw call, like Image). Every other slot -
        // including Fill, and a Texture module with no sprite assigned - stays on the white texture and
        // keeps sharing the one static material.
        public override Texture mainTexture
        {
            get
            {
                if (source != null && slot == EffectSlot.Texture)
                {
                    Sprite sprite = source.EffectiveTextureSprite;
                    if (sprite != null && sprite.texture != null) return sprite.texture;
                }
                // A traced effect samples the sprite's distance field, not the sprite itself.
                if (source != null && _trace)
                {
                    Texture field = source.TextureField;
                    if (field != null) return field;
                }
                return base.mainTexture;
            }
        }

        /// <summary>
        /// Keeps the soft-clip shape alive through Unity's stencil masking.
        /// </summary>
        /// <remarks>
        /// A Mask (MaskingMode.Simple, or any Unity Mask above us) does not render the material we
        /// bound: MaskableGraphic swaps in a CACHED STENCIL CLONE of it via StencilMaterial.Add. The
        /// clone does not carry the soft-clip values, because those are per-mask MATERIAL properties
        /// (a global would reach any clone for free). Without this, a
        /// stencil mask nested inside a soft mask rendered its contents completely unclipped (a
        /// dropdown list inside a scroll view is the case to test).
        ///
        /// Borrowed, not owned: the clone belongs to StencilMaterial's cache, so the mask only keeps
        /// its values up to date and never destroys it. The cache is keyed by base material, and base
        /// materials are already per-mask, so two masks can never share one clone.
        /// </remarks>
        public override Material GetModifiedMaterial(Material baseMaterial)
        {
            Material result = ExcludeOwnStencilMask()
                ? StencilMaterialAboveSource(baseMaterial)
                : base.GetModifiedMaterial(baseMaterial);
            if (result != baseMaterial && source != null) source.ClipContext?.Borrow(result);
            return result;
        }

        /// <summary>
        /// True when this quad must ignore the stencil written by its OWN shape's Mask.
        /// </summary>
        /// <remarks>
        /// A shape that is itself a Simple mask hosts its on-top effects (outline, bevel, inner
        /// shadow, texture) as its own CHILDREN, so Unity clips them against the mask like any other
        /// content: an Outside outline was cut off at the shape's edge, i.e. the mask erased the very
        /// stroke that draws its own border. The shape's effects are part of the shape, not content
        /// inside it, so they must not be clipped by it - while any mask ABOVE the shape still has to
        /// clip them, which rules out simply switching `maskable` off (that also opts the quad out of
        /// every RectMask2D). Behind-slots are hosted as siblings of the shape and are already
        /// outside the mask's subtree; the self-hosted Fill IS the mask's shape.
        /// </remarks>
        bool ExcludeOwnStencilMask()
        {
            if (source == null || !maskable) return false;
            if (gameObject == source.gameObject) return false;      // the mask's own fill
            if (transform.parent != source.transform) return false; // behind-slot sibling
            Mask mask = source.GetComponent<Mask>();
            return mask != null && mask.MaskEnabled();
        }

        /// <summary>
        /// The stencil-read clone MaskableGraphic would have produced had our own shape's Mask not
        /// been in the hierarchy: the depth is measured from the SHAPE, and GetStencilDepth counts
        /// from its parent upwards, so the shape's own Mask drops out while every mask above it still
        /// counts. Depth 0 (no outer mask) needs no clone at all.
        /// </summary>
        Material StencilMaterialAboveSource(Material baseMaterial)
        {
            Transform root = MaskUtilities.FindRootSortOverrideCanvas(source.transform);
            int depth = MaskUtilities.GetStencilDepth(source.transform, root);
            Material added = null;
            if (depth > 0)
            {
                int id = (1 << depth) - 1;
                added = StencilMaterial.Add(baseMaterial, id, StencilOp.Keep, CompareFunction.Equal,
                    ColorWriteMask.All, id, 0);
            }
            // Add first, then release: the pool may hand back the very material we already hold, and
            // removing it first would drop its last reference and destroy it.
            StencilMaterial.Remove(_ownStencilMaterial);
            _ownStencilMaterial = added;
            return added != null ? added : baseMaterial;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            StencilMaterial.Remove(_ownStencilMaterial);
            _ownStencilMaterial = null;
        }

        /// <summary>
        /// A parent CanvasGroup's alpha is baked into the mesh (see OnPopulateMesh), so a change to
        /// it has to rebuild the quad. The canvas re-tints the vertex colours on its own and would
        /// otherwise leave the packed colour at the old alpha.
        /// </summary>
        protected override void OnCanvasGroupChanged()
        {
            base.OnCanvasGroupChanged();
            SetVerticesDirty();
        }

        // In play mode only Instantiate and Duplicate make a quad that wakes already naming its shape. Park
        // the copy until its shape adopts it through Init. The stencil quad on the shape's own object draws
        // nothing, so it stays on and a sibling Mask clips from the first frame.
        protected override void Awake()
        {
            base.Awake();
            if (Application.isPlaying && source != null && gameObject != source.gameObject) enabled = false;
        }

        internal void Init(UIShape effectSource, EffectSlot effectSlot, Shader shader)
        {
            source = effectSource;
            slot = effectSlot;
            _shader = shader;
            useGUILayout = false;
            canvasRenderer.cullTransparentMesh = true;
            Apply();
        }

        /// <summary>
        /// Rebuild immediately when this quad stops being culled, instead of one frame later.
        /// </summary>
        /// <remarks>
        /// UGUI skips vertex rebuilds while a graphic is culled (Graphic.Rebuild early-returns on
        /// canvasRenderer.cull), and the soft mask's cull pass runs at the END of willRenderCanvases -
        /// after CanvasUpdateRegistry has already rebuilt everything for this frame. So a quad coming
        /// back into view would draw one frame of whatever mesh it had when it was culled, which can
        /// predate the soft-clip flag in its uv2.x code (that flag is only known once a mask has
        /// published, i.e. never on the first frame) or any parameter changed while it was off-screen.
        /// The visible symptom is a scroll-view row flashing UNCLIPPED for a single frame the first
        /// time it scrolls in - once per row, because the rebuild below then sticks.
        /// MaskableGraphic.UpdateCull has just called SetVerticesDirty, and cull is already false
        /// here, so this rebuild regenerates the mesh with the current parameters.
        /// </remarks>
        public override void OnCullingChanged()
        {
            base.OnCullingChanged();
            if (canvasRenderer != null && !canvasRenderer.cull) Rebuild(CanvasUpdate.PreRender);
        }

        /// <summary>Pulls the source's current settings; parameters are baked into the quad's vertices.</summary>
        public void Apply()
        {
            if (source == null) return;
            // _shader is a plain runtime field while `source` and `slot` are serialized, so a
            // renderer can arrive here fully identified but with no shader: an orphan re-adopted
            // after a domain reload (UIShape.OnEnable claims it directly, without going through
            // Init), and every copy Duplicate / Copy-Paste makes of these hidden children - the
            // pasteboard carries the serialized fields and nothing else. Bailing out there made
            // Apply a silent no-op FOREVER, so the quad froze on whatever geometry it happened to
            // hold and no inspector edit could move it again; only entering Play mode fixed it,
            // because a play-mode UIShape only ever takes a quad into use through Init.
            // Re-resolve instead. Never null in practice: UIShape keeps a serialized reference.
            if (_shader == null) _shader = source.EffectShader;
            if (_shader == null) return;

            UIShape.EffectParams p = source.GetParams(slot);
            color = p.color; // vertex color; the setter marks vertices dirty
            raycastTarget = p.raycast;

            // A slanted or tapered shape overhangs its own rect (the wide end of a trapezoid reaches
            // well past halfWidth), but UGUI gates the raycast on the graphic's plain rectangle before
            // it ever calls UIShape.IsRaycastLocationValid - so the overhang was unclickable while the
            // narrow end worked. Grow the raycast rectangle by that overhang with a NEGATIVE
            // raycastPadding (positive insets, negative expands); the precise shape test then runs
            // inside it. Overhang is (|shear| + |taper|) * the perpendicular half-extent, the same
            // figure the soft-clip cull margin uses. Zero for an upright or unskewed shape.
            if (p.raycast)
            {
                Rect rr = rectTransform.rect;
                // the SHAPE's tangents, not this slot's: a slot may zero its own (Aspect Fit, and the
                // hit-test quad that stands in when there is no Fill), and the hit area must still
                // cover the real silhouette
                source.RaycastSkew(out float shear, out float taper, out SkewAxis skewAxis);
                float lean = Mathf.Abs(shear) + Mathf.Abs(taper);
                Vector4 pad;
                if (skewAxis == SkewAxis.Horizontal)
                {
                    float over = lean * rr.height * 0.5f;
                    pad = new Vector4(-over, 0f, -over, 0f);
                }
                else
                {
                    float over = lean * rr.width * 0.5f;
                    pad = new Vector4(0f, -over, 0f, -over);
                }
                // A state that moves the shape hit-tests the union of its resting and current
                // silhouettes, and the resting half reaches outside this rect just like a slant does.
                // Both demands are negative, so the larger one per side wins.
                pad = Vector4.Min(pad, source.RaycastRestingPadding);
                if (raycastPadding != pad) raycastPadding = pad;
            }
            maskable = source.maskable;
            // the canvas culls the whole quad when the graphic color's alpha is 0 - wrong for
            // a gradient fading in from a transparent start color while the rest of it shows.
            // A multi-stop ramp can also be transparent at BOTH ends and opaque in the middle,
            // so every stop is checked, not just the far endpoint.
            // Never for the quad carrying the raycast: a culled graphic is skipped by UGUI's raycaster
            // as well as by the renderer, so the cull would silently make an invisible-but-clickable
            // shape - the hit-test quad, or a fill faded out to zero alpha - stop catching pointers.
            canvasRenderer.cullTransparentMesh =
                (p.color.a > 0.001f || MaxRampAlpha(p) <= 0.001f) && !p.raycast;

            // the stencil quad hosted on the source's own object is a sibling Mask's shape: an
            // alpha-clipping material so the rounded corners carve the stencil, not the full quad
            bool isMaskFill = slot == EffectSlot.MaskShape && gameObject == source.gameObject;
            _trace = p.trace;
            Material shared;
            if (slot == EffectSlot.BackgroundBlur)
            {
                shared = GetBackgroundBlurMaterial(source.BackgroundBlurShader);
                // tap-count quality keywords live on the per-panel material instance (no keyword
                // = High/32, so a material carried over from an older version keeps that look)
                if (shared != null)
                {
                    shared.SetKeyword(new LocalKeyword(shared.shader, "UISHAPES_BLUR_TAPS8"),
                        p.blurQuality == BlurQuality.Low);
                    shared.SetKeyword(new LocalKeyword(shared.shader, "UISHAPES_BLUR_TAPS16"),
                        p.blurQuality == BlurQuality.Medium);
                    // Only the URP/HDRP shader declares the filter: the Built-in GrabPass has no mips
                    // FindKeyword, not the LocalKeyword constructor: the constructor logs an error
                    // for a keyword the shader does not declare
                    var smooth = shared.shader.keywordSpace.FindKeyword("UISHAPES_BLUR_SMOOTH");
                    if (smooth.isValid) shared.SetKeyword(smooth, p.blurFilter == BlurFilter.Smooth);
                    // A squircle panel takes its exponent as a plain uniform: the blur material is a
                    // per-panel instance anyway (it must never batch - see GetBackgroundBlurMaterial),
                    // so nothing has to be packed into the vertex stream for it. 2 = the circular arc,
                    // which is what every other corner style wants.
                    shared.SetFloat(SquircleExponentId,
                        IsSquircle(p) ? UIShape.SquircleExponent(p.squareness) : UIShape.MinSquircleExponent);
                    shared.SetFloat(CoverOpacityId, p.coverOpacity);
                    // A blur panel inside a soft mask clips too, and its material is already a private
                    // per-panel instance, so the mask's shape is written straight onto it - no table
                    // needed. Borrowed, not owned: the material belongs to the panel and outlives the
                    // mask, but it must still follow a mask that moves or resizes.
                    SoftClipContext blurClip = source.ClipContext;
                    if (blurClip != _blurClipContext)
                    {
                        _blurClipContext?.Release(shared);
                        _blurClipContext = blurClip;
                    }
                    blurClip?.Borrow(shared);
                }
            }
            // A quad under a soft mask renders with that mask's OWN materials, which carry its clip
            // shape; outside any mask this is null and the process-wide static tables are used, so
            // unmasked content batches exactly as it did before soft masks became per-mask.
            else if (isMaskFill)
                shared = GetMaskFillMaterial(_shader, SkewLevel(p), IsSquircle(p), source.ClipContext);
            else
                shared = GetSharedMaterial(_shader, MaterialMode(p), p.blend == EffectBlendMode.Multiply,
                    SkewLevel(p), IsSquircle(p), p.trace, source.ClipContext);
            if (shared != null && material != shared) material = shared;

            // rebind the sprite texture when it changes (UGUI reads mainTexture only on a material rebuild)
            Texture tex = mainTexture;
            if (tex != _lastMainTexture)
            {
                _lastMainTexture = tex;
                SetMaterialDirty();
            }

            EnsureCanvasChannels();
            SetVerticesDirty();
        }

        // Which of the shader's three skew variants this quad runs: 0 upright, 1 taper, 2 the full
        // correction. See the multi_compile block in UIShape.shader.
        //
        // A shear (and a non-uniform scale, which stretches the canvas metric the same way) is
        // delivered entirely by the SHEARED QUAD, so with Skew Correction off it needs nothing from
        // the fragment shader at all and runs the plain upright variant - a slanted shape then costs
        // exactly what an upright one costs. With the correction on it takes the expensive variant,
        // where bands and gaussians are converted into canvas space per fragment.
        //
        // A TAPER is the exception in both directions: it is a projective map, so even with the
        // correction off the fragment has to divide the width factor back out of uv0 and blur the
        // real trapezoid. That is level-1, which carries the structure without the correction math.
        //
        // Best-effort for scale: Apply only runs when the shape is dirtied, so an animated scale
        // caught mid-tween keeps whichever variant it last resolved to - the same staleness the quad
        // geometry itself already has.
        // A squircle corner selects its own variant, where the superellipse math replaces the
        // rounded/chamfer branch. Every other style leaves that variant's keyword off, so it pays
        // nothing for the squircle math.
        static bool IsSquircle(UIShape.EffectParams p) =>
            p.cornerStyle == CornerStyle.Squircle;

        /// <summary>
        /// Squircle only: the four radii with the shape's squareness folded into the TL one's spare
        /// high bits. The squircle variant's vertex shader peels the high field off first (the same
        /// top-field-first rule the uv2.x code and the packed taper follow) and rebuilds both values.
        /// </summary>
        static Vector4 PackSquircleRadii(Vector4 radii, float squareness)
        {
            int radiusQ = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Min(radii.x, SquircleRadiusMax) * SquircleRadiusScale), 0, 65535);
            int squarenessQ = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Clamp01(squareness) * SquarenessSteps), 0, SquarenessSteps);
            radii.x = radiusQ + squarenessQ * (float)SquircleSquarenessShift;
            return radii;
        }

        static int RadiusScaleQ(float scale) =>
            Mathf.Clamp(Mathf.RoundToInt((1f - Mathf.Clamp01(scale)) * RadiusScaleSteps), 0, RadiusScaleSteps);

        static float PackScaledRadius(float radius, int scaleQ)
        {
            // a raw radius must stay under the first high step, or it would decode as a scale
            if (scaleQ == 0) return Mathf.Min(radius, RawRadiusMax);
            int radiusQ = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Min(radius, SquircleRadiusMax) * SquircleRadiusScale), 0, 65535);
            return radiusQ + scaleQ * (float)SquircleSquarenessShift;
        }

        static Vector4 PackRadiusScale(Vector4 uv1, in UIShape.EffectParams p)
        {
            if (p.mode != 0 && p.mode != 1 && p.mode != 7) return uv1;
            int qx = RadiusScaleQ(p.radiusScale.x);
            int qy = RadiusScaleQ(p.radiusScale.y);
            if (p.trace)
            {
                if (qx != 0 || qy != 0) uv1.x = qx + qy * (RadiusScaleSteps + 1);
                return uv1;
            }
            uv1.y = PackScaledRadius(uv1.y, qx);
            uv1.z = PackScaledRadius(uv1.z, qy);
            return uv1;
        }

        int SkewLevel(UIShape.EffectParams p)
        {
            if (p.skewCorrection && (p.skewTan != 0f || p.skewTaper != 0f)) return 2;
            if (p.skewTaper != 0f) return 1;
            if (p.skewCorrection)
            {
                Vector3 ls = transform.lossyScale;
                float mx = Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y));
                if (mx > 0f && Mathf.Abs(ls.x - ls.y) > 1e-4f * mx) return 2;
            }
            return 0;
        }

        // premultiplied fill with alpha clip enabled: transparent pixels are discarded, so a Mask
        // using this graphic writes the stencil only inside the rounded shape.
        static Material GetMaskFillMaterial(Shader shader, int skewLevel, bool squircle, SoftClipContext clip)
        {
            Material[] table = s_maskFill;
            if (clip != null)
                table = clip.maskFillMaterials ?? (clip.maskFillMaterials = new Material[MaskFillCount]);
            int i = skewLevel + (squircle ? SkewLevels : 0);
            if (table[i] == null)
            {
                var m = new Material(shader)
                {
                    name = $"UIShape (MaskShape{(squircle ? " Squircle" : "")}{SkewSuffix[skewLevel]})",
                    hideFlags = HideFlags.HideAndDontSave
                };
                // Writes the stencil and NOTHING else: Zero/One leaves the colour buffer exactly as
                // it was, whatever Unity's Mask decides about showMaskGraphic (its stencil clone
                // overrides the colour mask, but never the blend). The visible fill is an ordinary
                // child quad, which is what keeps its edge properly anti-aliased - see
                // EffectSlot.MaskShape.
                m.SetFloat(SrcBlendId, (float)BlendMode.Zero);
                m.SetFloat(DstBlendId, (float)BlendMode.One);
                m.SetFloat(SrcBlendAId, (float)BlendMode.Zero);
                m.SetFloat(DstBlendAId, (float)BlendMode.One);
                m.SetFloat(MultiplyId, 0f);
                // clip at the 50% coverage line, so the stencil cut sits on the shape's geometric edge
                m.SetFloat(AlphaClipId, 0.5f);
                m.SetFloat(EdgeSoftnessId, 1f);
                m.EnableKeyword("UNITY_UI_ALPHACLIP");
                m.EnableKeyword(ModeKeywords[3]); // fill
                if (SkewKeywords[skewLevel] != null) m.EnableKeyword(SkewKeywords[skewLevel]);
                if (squircle) m.EnableKeyword(SquircleKeyword);
                table[i] = clip != null ? clip.Track(m) : m;
            }
            return table[i];
        }

        // the blur has its own GrabPass shader and deliberately does NOT share a material:
        // each panel's GrabPass must capture the panels drawn before it, and UGUI would batch
        // same-material quads into one draw, collapsing their grabs into a single stale capture
        // (overlapping panels would then show the background through each other's corners)
        Material GetBackgroundBlurMaterial(Shader shader)
        {
            if (shader == null) return null;
            if (_blurMaterial == null)
            {
                _blurMaterial = new Material(shader)
                {
                    name = "UIShape (BackgroundBlur)",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            return _blurMaterial;
        }

        static Material GetSharedMaterial(Shader shader, int mode, bool multiply, int skewLevel,
            bool squircle, bool trace, SoftClipContext clip)
        {
            // clip == null is the ordinary case: the process-wide table, shared by every unmasked quad
            // in the scene. Under a soft mask the same table is built per mask instead, because each
            // one's materials carry that mask's clip shape - lazily, so a mask only ever creates the
            // combinations its own children use.
            Material[] table = s_shared;
            if (clip != null)
                table = clip.shapeMaterials ?? (clip.shapeMaterials = new Material[SharedCount]);
            mode = Mathf.Clamp(mode, 0, ModeCount - 1);
            if (ModeKeywords[mode] == null) mode = 0; // mode 5 never reaches here (see ModeKeywords)
            int i = mode + (multiply ? ModeCount : 0) + skewLevel * ModeCount * 2
                  + (squircle ? ModeCount * 2 * SkewLevels : 0)
                  + (trace ? ModeCount * 2 * SkewLevels * 2 : 0);
            if (table[i] == null)
            {
                string modeName = ModeKeywords[mode].Substring("UISHAPES_MODE_".Length);
                var m = new Material(shader)
                {
                    name = $"UIShape ({modeName}{(multiply ? " Multiply" : "")}"
                         + $"{(squircle ? " Squircle" : "")}{(trace ? " Trace" : "")}{SkewSuffix[skewLevel]})",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (multiply)
                {
                    // dst *= 1 - a * (1 - color); the shader outputs a * (1 - color) in rgb
                    m.SetFloat(SrcBlendId, (float)BlendMode.Zero);
                    m.SetFloat(DstBlendId, (float)BlendMode.OneMinusSrcColor);
                    m.SetFloat(SrcBlendAId, (float)BlendMode.Zero);
                    m.SetFloat(DstBlendAId, (float)BlendMode.One);
                    m.SetFloat(MultiplyId, 1f);
                }
                else
                {
                    // premultiplied alpha lets Normal and Additive share one blend state
                    // (additive quads simply write 0 to the alpha channel)
                    m.SetFloat(SrcBlendId, (float)BlendMode.One);
                    m.SetFloat(DstBlendId, (float)BlendMode.OneMinusSrcAlpha);
                    m.SetFloat(SrcBlendAId, (float)BlendMode.One);
                    m.SetFloat(DstBlendAId, (float)BlendMode.OneMinusSrcAlpha);
                    m.SetFloat(MultiplyId, 0f);
                }
                m.EnableKeyword(ModeKeywords[mode]);
                if (SkewKeywords[skewLevel] != null) m.EnableKeyword(SkewKeywords[skewLevel]);
                if (squircle) m.EnableKeyword(SquircleKeyword);
                if (trace) m.EnableKeyword(TraceKeyword);
                table[i] = clip != null ? clip.Track(m) : m;
            }
            return table[i];
        }

        protected override void OnDestroy()
        {
            if (_blurMaterial != null)
            {
                _blurClipContext?.Release(_blurMaterial);
                _blurClipContext = null;
                UIShapeFieldCache.DestroyObject(_blurMaterial);
                _blurMaterial = null;
            }
            StencilMaterial.Remove(_ownStencilMaterial);
            _ownStencilMaterial = null;
            base.OnDestroy();
        }

        // A new quad runs Init, and so Apply, before its shape parents it under the canvas. Add the
        // channels when it lands there, or a quad that is never applied again draws without uv1-uv3.
        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            EnsureCanvasChannels();
        }

        // the params ride in uv1-uv3; the canvas must be told to upload those channels
        void EnsureCanvasChannels()
        {
            Canvas c = canvas;
            if (c != null && (c.additionalShaderChannels & RequiredChannels) != RequiredChannels)
                c.additionalShaderChannels |= RequiredChannels;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (source == null) return;

            UIShape.EffectParams p = source.GetParams(slot);
            // A parent CanvasGroup's alpha reaches the shader through the VERTEX COLOUR only, and the
            // second colour rides a packed TexCoord instead, so fold the same factor in here. Without
            // it the fragment's endpoint lerp runs between a faded colour and an unfaded one, which
            // draws a gradient across every shape. Take it from the CanvasRenderer, so this and the
            // canvas can never use different numbers. It belongs to the PACKED value alone: the
            // authored alphas still drive culling and the raycast.
            // The renderer's OWN alpha joins it because the inherited one leaves it out, and a quad
            // hosted behind the element carries the shape's group there (see UIShape.SyncPlacement).
            float groupAlpha = canvasRenderer.GetInheritedAlpha() * canvasRenderer.GetAlpha();
            Rect r = rectTransform.rect;
            float pad = p.padding;
            Vector2 center = r.center;
            Vector2 halfSize;
            Vector2 min, max;
            // Aspect Fit: the Texture quad itself shrinks to the fitted, centered, un-sheared panel
            // (source.GetParams already zeroed p.skewTan/skewTaper for this case) instead of the
            // element's own rect - every other mode/slot keeps the exact original computation.
            if (p.texturePanelOverride)
            {
                halfSize = p.texturePanelHalfSize;
                min = new Vector2(center.x - halfSize.x - pad, center.y - halfSize.y - pad);
                max = new Vector2(center.x + halfSize.x + pad, center.y + halfSize.y + pad);
            }
            else
            {
                halfSize = r.size * 0.5f;
                // quadOffset shifts the whole padded quad (the drop shadow rides its Distance
                // offset); uv0 below stays relative to the true rect center, so the SDF and
                // every effect read the same design coordinates as an unshifted quad
                min = new Vector2(r.xMin - pad + p.quadOffset.x, r.yMin - pad + p.quadOffset.y);
                max = new Vector2(r.xMax + pad + p.quadOffset.x, r.yMax + pad + p.quadOffset.y);
            }

            // Fill / Texture: the silhouette steps one pixel out from (or into) the element's rect
            // so that it no longer shares an anti-aliased edge with the outline's band - the moved
            // edge is always the one hiding under the stroke. See UIShape.EdgeNudgeUnits.
            //
            // Deliberately GEOMETRY rather than a shader parameter: the mode-3 vertex channels are
            // full, and moving the rect leaves every consumer downstream (the SDF, its AA, the skew
            // and taper map, the ramp bands) working exactly as it always has. The padding ring
            // travels with it, so an outward step does not eat into the room the AA needs.
            float nudge = p.edgeNudge;
            if (nudge != 0f)
            {
                // never turn a tiny shape inside out
                nudge = Mathf.Max(nudge, 0.5f - Mathf.Min(halfSize.x, halfSize.y));
                halfSize += new Vector2(nudge, nudge);
                min -= new Vector2(nudge, nudge);
                max += new Vector2(nudge, nudge);
            }

            // All the small discrete params ride in one packed integer code in uv2.x: mode (0-7),
            // knockout (-1/0/1), alpha factor (normal/additive), soft-clip flag, the gradient
            // direction as integer degrees (0-360), then the progress origin (0-3), clockwise flag
            // and method (linear/radial), corner style, skew axis and the texture grayscale flag in
            // the high fields. Kept in a TexCoord because tangent/normal are corrupted by URP/HDRP
            // batching. The shader unpacks top field first, so the progress bits above the angle
            // never leak into it.
            // Max 8,369,271 - still exact in a float32 stream (integers are exact to 2^23 =
            // 8,388,608), but this field is now FULL: another flag would not survive the stream.
            int angleCode = Mathf.Clamp(Mathf.RoundToInt(p.gradientAngle) + 180, 0, 360);
            int code = p.mode
                + (Mathf.RoundToInt(p.knockout) + 1) * 8
                + (p.blend == EffectBlendMode.Additive ? 0 : 32)
                + (p.softClip > 0.5f ? 64 : 0)
                + angleCode * 128
                + (int)p.progressOrigin * 65536
                + (p.progressClockwise ? 262144 : 0)
                + (int)p.progressMethod * 524288
                // ONE BIT WIDE: 0 rounded / 1 octagon. The squircle is a shader VARIANT, not a packed
                // style, so it packs as rounded here - the closest fallback for anything that reads
                // this bit positionally. Writing its enum value straight in would overflow the field
                // into the skew-axis bit above it, which makes a tapered squircle taper along the
                // wrong axis. Every other case survives that, because the axis only matters once a
                // taper makes the quad projective.
                + (p.cornerStyle == CornerStyle.Octagonal ? 1 : 0) * 1048576
                + (int)p.skewAxis * 2097152    // 0 horizontal / 1 vertical
                + (p.grayscale > 0.5f ? 4194304 : 0); // texture desaturation; top field

            // uv2.w carries intensity AND the progress amount as an x200 fixed-point pair:
            // intensityQ (0-2047) + amountQ (0-2047) * 2048. The x200 scale keeps round intensities
            // exact (1 -> 200, depth 3 -> 600, shadow 10 -> 2000), so pairing progress in costs the
            // existing effects no visible precision. The sum stays < 2^23 - exact in float32.
            //
            // Mode 3 (shared by the Fill and Texture slots) has no intensity of its own, so it hijacks
            // that same low field to carry the skew shear tangent instead - quantized like the taper,
            // signed around an exact midpoint so an unskewed shape (or an Aspect Fit panel, always
            // unskewed) decodes to exactly 0. The fragment shader re-adds this to the un-sheared design
            // coordinate to recover the true canvas position for sampling, which is what keeps the
            // texture upright instead of shearing with the shape (see UIShape.shader). Gated on the
            // MODE, not the slot: the shader dispatches on mode alone (it has no notion of "slot"), so
            // Fill's own quad must carry the same encoding or the fragment stage would misinterpret its
            // low field as a bogus tangent - harmless today only because Fill always samples the shared
            // 1x1 white texture (any coordinate reads the same texel), but relying on that would be
            // fragile. Kept in sync with DecodeTaper's sibling in the vertex shader.
            // A SLICED quad packs 0 there on purpose: the shader then samples the design coordinate
            // instead of the canvas one, so the picture shears with the shape rather than staying
            // upright. That is what keeps each cell's art inside the cell the grid cut for it - a
            // slanted cell whose sampling stayed upright would reach into its neighbour's slice.
            float packTan = p.textureSliced ? 0f : p.skewTan;
            int lowFieldQ = p.mode == 3
                ? TanTextureHalfSteps + Mathf.Clamp(
                    Mathf.RoundToInt(packTan / MaxSkewTan * TanTextureHalfSteps), -TanTextureHalfSteps, TanTextureHalfSteps)
                : Mathf.Clamp(Mathf.RoundToInt(p.intensity * 200f), 0, 2047);
            int amountQ = Mathf.Clamp(Mathf.RoundToInt(p.progress * 2047f), 0, 2047);
            float packedW = lowFieldQ + amountQ * 2048;

            // The gradient end color rides in uv3.zw as two 8-bit channel pairs per float. The
            // bytes are gamma-space values like Color32 vertex colors; the shader converts to
            // linear (the engine converts vertex colors on upload, packed floats arrive raw -
            // without the matching conversion a solid grey renders as a fake gradient). Single
            // color packs the start color again, so the shader lerp is a no-op.
            // The taper (how much the two slanted edges disagree; 0 = a plain shear) rides in the
            // spare HIGH bits of the two packed-color floats. Each holds at most 65535, and the
            // packings here are kept exact in float32 by staying under 2^23, which leaves 7 bits free
            // in each - 14 bits total. Quantized over the tangent range of the +-80 degree slider,
            // that is a step of 0.0007, i.e. under a fifth of a pixel of edge movement on a 400px-tall
            // shape. Max packed value 65535 + 127 * 65536 = 2^23 - 1, matching the uv2.x convention.
            // The shader must peel these off BEFORE decoding the color, top field first (see
            // DecodeColorPair) - the same rule the uv2.x code follows.
            int taperQ = TaperHalfSteps + Mathf.Clamp(
                Mathf.RoundToInt(p.skewTaper / MaxSkewTan * TaperHalfSteps), -TaperHalfSteps, TaperHalfSteps);

            UIVertex v = UIVertex.simpleVert;
            v.color = color;
            // per-corner radii TL TR BR BL - the Aspect Fit panel clamps against its own (smaller) size
            Vector4 cornerRadii = source.GetCornerRadii(p.texturePanelOverride ? halfSize * 2f : r.size);
            // The corners follow the nudged rect: offsetting a circular (or superellipse) arc grows
            // its radius 1:1, while a 45-degree chamfer's cut point moves by nudge * sqrt(2) along
            // the diagonal - the same correction the shadow's spread makes.
            if (nudge != 0f)
            {
                float step = p.cornerStyle == CornerStyle.Octagonal ? nudge * 0.58578644f : nudge;
                float rMax = Mathf.Min(halfSize.x, halfSize.y);
                cornerRadii = new Vector4(
                    Mathf.Clamp(cornerRadii.x + step, 0f, rMax), Mathf.Clamp(cornerRadii.y + step, 0f, rMax),
                    Mathf.Clamp(cornerRadii.z + step, 0f, rMax), Mathf.Clamp(cornerRadii.w + step, 0f, rMax));
            }
            // A squircle additionally folds its squareness into the TL radius' spare high bits (the
            // uv2.x code has no room left; see the packing constants). Every other corner style writes
            // the radii raw, exactly as before.
            // Background Blur is deliberately NOT packed: it is the one slot that does not run
            // UIShape.shader, so nothing would ever peel the squareness back off, and the packed
            // TL radius (radius * 16 + squareness * 65536) reached the blur shader as a raw radius
            // - clamped to the half size, which rounded ONLY the top-left corner of the blurred
            // region far wider than the panel it was drawn behind. That slot takes its exponent as
            // a plain uniform (_SquircleExponent, set in Apply), so it needs no packing at all.
            // A traced quad takes its silhouette from the field, so it has no corner radii to send
            // and uv1's four floats carry the field region instead (uMin, vMin, uSize, vSize).
            v.uv1 = PackRadiusScale(p.trace
                ? p.traceRect
                : (IsSquircle(p) && slot != EffectSlot.BackgroundBlur
                    ? PackSquircleRadii(cornerRadii, p.squareness) : cornerRadii), p);
            v.uv2 = new Vector4(code, p.sigma, p.spread, packedW); // packed code + params + intensity/progress pair
            Vector2 offsetXY = p.mode == 6 ? p.radiusScale : p.offset; // the glow has no offset of its own
            v.uv3 = new Vector4(offsetXY.x, offsetXY.y,                // offset (or outline offset)
                PackColorPair(p.color2.r, p.color2.g) + (taperQ & 127) * 65536f,        // + gradient end
                PackColorPair(p.color2.b, p.color2.a * groupAlpha) + (taperQ >> 7) * 65536f); // color + taper

            // One hole for the pair of quads that meet at it: the merged fill+inner-shadow ring and
            // the FillCore quad that fills its middle (see EffectSlot.FillCore). Reading it once is
            // what makes the two agree on all four points - two independently clipped edges agree
            // only to within an ulp, and a sub-pixel crack is precisely the class of seam this
            // codebase keeps paying for.
            bool hasHole = TryComputeHole(p, r, min, max, cornerRadii,
                out Vector2 cMin, out Vector2 cMax);

            // The core of that ring. Nothing to draw when the shape is too small for a hole: the
            // ring covers the whole shape then and draws the middle itself.
            if (slot == EffectSlot.FillCore)
            {
                if (!hasHole) return;
                // A band-delivered ramp reaches the middle the same way the ring does, cut by the
                // same planes, so the colors match across the seam and the boundary vertices are
                // shared rather than merely collinear.
                if (p.rampUsesBands)
                {
                    RampBands(vh, ref v, p, center, halfSize, cMin, cMax, angleCode, taperQ,
                        groupAlpha, false, cMin, cMax);
                    return;
                }
                AddCorner(vh, ref v, new Vector2(cMin.x, cMin.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                AddCorner(vh, ref v, new Vector2(cMin.x, cMax.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                AddCorner(vh, ref v, new Vector2(cMax.x, cMax.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                AddCorner(vh, ref v, new Vector2(cMax.x, cMin.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                vh.AddTriangle(0, 1, 2);
                vh.AddTriangle(2, 3, 0);
                return;
            }

            // Fill carrying a ramp the two endpoint colors cannot express, or a merged one that has
            // given the packed pair to the inner shadow: split the quad into bands between the stops
            // and let the rasterizer interpolate (see RampBands). It takes the knockout hole too, so
            // a merged gradient keeps the shadow quadrature off the shape's interior. Every other
            // case - including a plain two-stop gradient - falls through to the single quad below and
            // renders bit-identically to before multi-stop ramps existed.
            if (p.rampUsesBands
                && RampBands(vh, ref v, p, center, halfSize, min, max, angleCode, taperQ, groupAlpha,
                    hasHole, cMin, cMax))
                return;

            // Sliced: nine cells instead of one quad, each folding its own atlas rect (see
            // SlicedQuads). Falls through to the plain quad if the grid degenerates.
            if (p.textureSliced && SlicedQuads(vh, ref v, p, center, halfSize, min, max, pad)) return;

            AddCorner(vh, ref v, new Vector2(min.x, min.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis, pad);
            AddCorner(vh, ref v, new Vector2(min.x, max.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis, pad);
            AddCorner(vh, ref v, new Vector2(max.x, max.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis, pad);
            AddCorner(vh, ref v, new Vector2(max.x, min.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis, pad);

            // Knockout ring (drop shadow / glow / inner shadow, and the merged fill + inner shadow):
            // the effect's output is provably zero deep inside the shape - for the merged fill,
            // "output equals the plain fill", which is what FillCore draws on the other side of the
            // seam (see EffectParams.holeInset), so the mesh leaves a HOLE
            // there and the interior fragments are never rasterized - on a big panel that interior
            // was most of the quad. The hole is the shape's rect inset by holeInset plus the
            // corner-inscription term, clamped strictly inside the outer quad (the drop shadow's
            // quad rides its offset, and a Distance larger than the padding would otherwise drag
            // the hole outside it - the clamp only ever SHRINKS the hole, which is always safe).
            // Vertices go through AddCorner like the outer ones, so skew/taper shear the ring
            // consistently and every interpolant stays exact; the four strips share diagonals at
            // the corners, so no pixel is covered twice (double cover would double additive and
            // multiply effects). Degenerate holes fall back to the plain quad above.
            if (hasHole)
            {
                AddCorner(vh, ref v, new Vector2(cMin.x, cMin.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                AddCorner(vh, ref v, new Vector2(cMin.x, cMax.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                AddCorner(vh, ref v, new Vector2(cMax.x, cMax.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                AddCorner(vh, ref v, new Vector2(cMax.x, cMin.y), center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
                vh.AddTriangle(0, 1, 5); vh.AddTriangle(5, 4, 0); // left strip
                vh.AddTriangle(1, 2, 6); vh.AddTriangle(6, 5, 1); // top strip
                vh.AddTriangle(2, 3, 7); vh.AddTriangle(7, 6, 2); // right strip
                vh.AddTriangle(3, 0, 4); vh.AddTriangle(4, 7, 3); // bottom strip
                return;
            }

            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(2, 3, 0);
        }

        /// <summary>
        /// The rect of the hole a ring quad may leave, in the element's rect space. False when the
        /// slot has no hole or it degenerates, in which case the caller draws a plain quad.
        /// </summary>
        /// <remarks>
        /// One function because two quads read it: the ring itself, and - for a merged fill + inner
        /// shadow - the FillCore quad that fills the hole. They must land on the SAME four points,
        /// which is guaranteed here only because every input is identical (UIShape.GetParams gives
        /// the two slots the same padding, edge nudge, radii and skew for exactly this reason).
        /// </remarks>
        static bool TryComputeHole(in UIShape.EffectParams p, Rect r, Vector2 min, Vector2 max,
            Vector4 radii, out Vector2 hMin, out Vector2 hMax)
        {
            hMin = hMax = Vector2.zero;
            if (p.holeInset <= 0f) return false;
            // the RAW radii, never v.uv1 - a squircle quad's uv1.x carries the packed squareness.
            // A squircle corner cuts less deeply than the circular arc the 0.5r term is sized for,
            // so the inscribed hole stays strictly inside it for that style too.
            float inset = p.holeInset
                + 0.5f * Mathf.Max(Mathf.Max(radii.x, radii.y), Mathf.Max(radii.z, radii.w));
            hMin = new Vector2(r.xMin + inset, r.yMin + inset);
            hMax = new Vector2(r.xMax - inset, r.yMax - inset);
            hMin = Vector2.Max(hMin, min + Vector2.one);
            hMax = Vector2.Min(hMax, max - Vector2.one);
            return hMax.x - hMin.x > 1f && hMax.y - hMin.y > 1f;
        }

        // ---------- multi-stop fill ramp ----------
        //
        // A Gradient with more than two stops cannot ride the vertex channels: they are full, and the
        // stop count varies per shape. Rather than push the ramp into a texture (a sampler in the
        // fragment shader, on the mode whose register budget is the tightest), the
        // quad is split into bands between consecutive stops and the colors are handed to the
        // rasterizer, which interpolates them for free. Nothing about the shader changes: each band
        // vertex carries the same color in BOTH the vertex color and the packed uv3.zw pair, so the
        // fragment's existing lerp between them is a no-op wherever it lands.
        //
        // Coverage still comes entirely from the SDF, so corner radii, the octagon chamfer, progress
        // and soft clip are untouched by the tessellation - the bands only deliver color.
        //
        // Adjacent bands MUST share their boundary vertices exactly. That is why the sweep below
        // splits one polygon at a time and hands the same computed intersection point to both sides,
        // instead of clipping each band out of the rect independently (which agrees only to within
        // an ulp, and a sub-pixel crack along every band edge is exactly the class of seam this
        // codebase keeps paying for).

        // Scratch buffers for the band sweep. Static because the mesh build is main-thread only and
        // must not allocate: OnPopulateMesh runs every frame while a shape animates.
        const int MaxRampCuts = UIShape.MaxRampStops * 2 * (TaperSubdivisions + 1) + 2;
        const int TaperSubdivisions = 3; // extra cuts per band when the shape is tapered (see below)
        static readonly float[] s_cuts = new float[MaxRampCuts];
        static readonly Vector2[] s_polyA = new Vector2[16];
        static readonly Vector2[] s_polyB = new Vector2[16];
        static readonly Vector2[] s_band = new Vector2[16];

        // Highest alpha anywhere in the effect's colors: the far endpoint for a plain two-color
        // effect, or the most visible stop of a multi-stop ramp (which can be transparent at both
        // ends). Used only to decide whether the canvas may cull a transparent quad.
        static float MaxRampAlpha(in UIShape.EffectParams p)
        {
            if (p.rampStopCount == 0) return p.color2.a;
            float a = Mathf.Max(UIShape.RampColor(p, 0f).a, UIShape.RampColor(p, 1f).a);
            for (int i = 0; i < p.rampStopCount; i++)
                a = Mathf.Max(a, UIShape.RampColor(p, p.rampStops[i]).a);
            return a;
        }

        /// <summary>
        /// Emits the fill quad as a strip of bands, one per gradient stop interval, each vertex
        /// colored by evaluating the ramp at its own position along the gradient direction.
        /// Returns false (emitting nothing) if the geometry degenerates, so the caller can fall
        /// back to the plain quad.
        /// </summary>
        bool RampBands(VertexHelper vh, ref UIVertex v, in UIShape.EffectParams p,
            Vector2 center, Vector2 halfSize, Vector2 min, Vector2 max, int angleCode, int taperQ,
            float groupAlpha, bool hasHole, Vector2 hMin, Vector2 hMax)
        {
            // Same quantized angle the shader receives, so the two paths can never disagree
            // about which way the gradient runs.
            float rad = (angleCode - 180) * Mathf.Deg2Rad;
            Vector2 g = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
            // half-extent of the rect along the gradient direction - the shader's `gext`. Always the
            // SHAPE's half size, so a piece cut out of the rect still measures t on the shape's scale.
            float gext = Mathf.Max(Mathf.Abs(g.x) * halfSize.x + Mathf.Abs(g.y) * halfSize.y, 0.0001f);

            int cutCount = BuildCuts(p, p.skewTaper != 0f);
            if (cutCount == 0) return false;

            // Work in rect-local coordinates: the cut planes are defined against the same centered
            // design coordinate the fragment shader reconstructs, and AddCorner re-centers anyway.
            Vector2 lo = min - center, hi = max - center;
            if (!hasHole)
                return SweepBands(vh, ref v, p, new Vector2(lo.x, lo.y), new Vector2(lo.x, hi.y),
                    new Vector2(hi.x, hi.y), new Vector2(hi.x, lo.y),
                    center, halfSize, g, gext, cutCount, taperQ, groupAlpha);

            // The knockout ring, as the same four strips the plain quad builds, each swept on its
            // own. They meet along the corner diagonals, and a strip's cuts land on those shared
            // edges, so the crossings have to come out identical from both sides - see Crossing.
            Vector2 kLo = hMin - center, kHi = hMax - center;
            Vector2 o0 = new Vector2(lo.x, lo.y), o1 = new Vector2(lo.x, hi.y);
            Vector2 o2 = new Vector2(hi.x, hi.y), o3 = new Vector2(hi.x, lo.y);
            Vector2 i0 = new Vector2(kLo.x, kLo.y), i1 = new Vector2(kLo.x, kHi.y);
            Vector2 i2 = new Vector2(kHi.x, kHi.y), i3 = new Vector2(kHi.x, kLo.y);
            bool emitted = SweepBands(vh, ref v, p, o0, o1, i1, i0, center, halfSize, g, gext, cutCount, taperQ, groupAlpha);
            emitted |= SweepBands(vh, ref v, p, o1, o2, i2, i1, center, halfSize, g, gext, cutCount, taperQ, groupAlpha);
            emitted |= SweepBands(vh, ref v, p, o2, o3, i3, i2, center, halfSize, g, gext, cutCount, taperQ, groupAlpha);
            emitted |= SweepBands(vh, ref v, p, o3, o0, i0, i3, center, halfSize, g, gext, cutCount, taperQ, groupAlpha);
            return emitted;
        }

        /// <summary>
        /// Cuts one convex quad into bands along the gradient and emits them. Returns false, having
        /// emitted nothing, when the geometry degenerates.
        /// </summary>
        /// <remarks>
        /// Every piece of one shape is cut by the SAME planes in the same order, so two pieces that
        /// share an edge see the same crossings on it and their bands stay welded.
        /// </remarks>
        bool SweepBands(VertexHelper vh, ref UIVertex v, in UIShape.EffectParams p,
            Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 center, Vector2 halfSize,
            Vector2 g, float gext, int cutCount, int taperQ, float groupAlpha)
        {
            s_polyA[0] = a;
            s_polyA[1] = b;
            s_polyA[2] = c;
            s_polyA[3] = d;
            int polyCount = 4;
            Vector2[] poly = s_polyA, spare = s_polyB;

            float bandLo = -1f; // t at the outer edge of the padding; Evaluate clamps below 0 anyway
            bool emitted = false;
            for (int i = 0; i <= cutCount; i++)
            {
                float bandHi = i < cutCount ? s_cuts[i] : 2f;
                int bandCount;
                if (i < cutCount)
                {
                    // split off everything below this cut; the remainder feeds the next iteration
                    float dist = (s_cuts[i] * 2f - 1f) * gext;
                    if (!SplitConvex(poly, polyCount, g, dist, s_band, out bandCount,
                            spare, out int restCount))
                        return false;
                    Vector2[] rest = spare;
                    spare = poly;
                    poly = rest;
                    polyCount = restCount;
                }
                else
                {
                    for (int k = 0; k < polyCount; k++) s_band[k] = poly[k];
                    bandCount = polyCount;
                }

                if (bandCount >= 3)
                {
                    EmitBand(vh, ref v, p, s_band, bandCount, center, halfSize, g, gext,
                        bandLo, bandHi, taperQ, groupAlpha);
                    emitted = true;
                }
                bandLo = bandHi;
            }
            return emitted;
        }

        // Collects the band boundaries in t. Under a taper the design-to-screen mapping is
        // projective, so a color that is linear in design space is NOT linear on screen and a wide
        // band bows slightly; extra cuts shorten each band until the error disappears. A plain shear
        // (and every unskewed shape) is affine, where vertex interpolation is exact and no
        // subdivision is needed.
        static int BuildCuts(in UIShape.EffectParams p, bool subdivide)
        {
            int n = 0;
            float prev = 0f;
            for (int i = 0; i < p.rampStopCount; i++)
            {
                float t = p.rampStops[i];
                if (subdivide && i > 0)
                {
                    for (int s = 1; s <= TaperSubdivisions && n < MaxRampCuts; s++)
                        s_cuts[n++] = Mathf.Lerp(prev, t, s / (float)(TaperSubdivisions + 1));
                }
                if (n < MaxRampCuts) s_cuts[n++] = t;
                prev = t;
            }
            return n;
        }

        /// <summary>
        /// Splits a convex polygon by the line dot(point, g) == d. Each crossing point is computed
        /// ONCE and appended to both halves, so the two sides share their boundary vertices exactly
        /// and the bands cannot crack apart.
        /// </summary>
        static bool SplitConvex(Vector2[] poly, int count, Vector2 g, float d,
            Vector2[] below, out int belowCount, Vector2[] above, out int aboveCount)
        {
            belowCount = 0;
            aboveCount = 0;
            for (int i = 0; i < count; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % count];
                float da = Vector2.Dot(a, g) - d;
                float db = Vector2.Dot(b, g) - d;

                if (da <= 0f)
                {
                    if (belowCount >= below.Length) return false;
                    below[belowCount++] = a;
                }
                if (da >= 0f)
                {
                    if (aboveCount >= above.Length) return false;
                    above[aboveCount++] = a;
                }
                if ((da < 0f && db > 0f) || (da > 0f && db < 0f))
                {
                    Vector2 x = Crossing(a, b, da, db);
                    if (belowCount >= below.Length || aboveCount >= above.Length) return false;
                    below[belowCount++] = x;
                    above[aboveCount++] = x;
                }
            }
            return true;
        }

        /// <summary>Where the edge a-b meets the cut plane, computed in a fixed endpoint order.</summary>
        /// <remarks>
        /// Two pieces sharing an edge walk it in OPPOSITE directions, and lerping in from either end
        /// gives the same point only to within an ulp. Sorting the pair first makes both land on the
        /// identical float, which is what welds a ring's strips to each other and to its core quad.
        /// </remarks>
        static Vector2 Crossing(Vector2 a, Vector2 b, float da, float db)
        {
            if (b.x < a.x || (b.x == a.x && b.y < a.y))
            {
                (a, b) = (b, a);
                (da, db) = (db, da);
            }
            return Vector2.LerpUnclamped(a, b, da / (da - db));
        }

        // One band: color each vertex by its own position along the gradient, then fan-triangulate.
        void EmitBand(VertexHelper vh, ref UIVertex v, in UIShape.EffectParams p,
            Vector2[] poly, int count, Vector2 center, Vector2 halfSize, Vector2 g, float gext,
            float bandLo, float bandHi, int taperQ, float groupAlpha)
        {
            // Evaluate just INSIDE the band rather than on its boundary. For a Fixed ramp the two
            // sides of a stop are different colors and the boundary itself is ambiguous; nudging in
            // picks this band's own color and keeps the hard edge hard. For a Blend ramp the offset
            // is far below one 8-bit color step.
            float eps = Mathf.Min(1e-4f, (bandHi - bandLo) * 0.25f);
            float clampLo = bandLo + eps, clampHi = bandHi - eps;

            // mode 7 with knockout 1 means uv3.zw arrived carrying the inner shadow's colour rather
            // than a fill end colour - the same test UIShape.ApplyMergedInnerShadow packed it under
            bool mergedPair = p.mode == 7 && p.knockout != 0f;

            int first = vh.currentVertCount;
            for (int i = 0; i < count; i++)
            {
                Vector2 local = poly[i];
                float t = 0.5f + 0.5f * Vector2.Dot(local, g) / gext;
                Color c = UIShape.RampColor(p, Mathf.Clamp01(Mathf.Clamp(t, clampLo, clampHi)));

                v.color = c;
                // Normally the same color goes in the packed pair too, so the fragment's lerp
                // between the two channels resolves to this color wherever it lands (see the note
                // above) - which is exactly what makes the pair REDUNDANT on a band. The merged
                // fill + inner shadow claims it for the shadow's own colour on that account, so
                // leave what GetParams packed there alone; the lerp still resolves to `c`, because
                // that mode reads the pair as the shadow and takes the fill from the vertex colour.
                Color pair = mergedPair ? p.color2 : c;
                v.uv3 = new Vector4(p.offset.x, p.offset.y,
                    PackColorPair(pair.r, pair.g) + (taperQ & 127) * 65536f,
                    PackColorPair(pair.b, pair.a * groupAlpha) + (taperQ >> 7) * 65536f);
                AddCorner(vh, ref v, local + center, center, halfSize, p.skewTan, p.skewTaper, p.skewAxis);
            }

            for (int i = 2; i < count; i++) vh.AddTriangle(first, first + i - 1, first + i);
        }

        // ---------- 9-slice (TextureFit.Sliced) ----------

        // Scratch for the slice grid. Static because the mesh build is main-thread only, like the
        // ramp-band buffers above. Six floats per axis: a low and a high value for each of 3 cells.
        static readonly float[] s_sliceEdge = new float[4];   // the 4 cuts along one axis
        static readonly float[] s_sliceAtlas = new float[4];  // the atlas coordinate at each cut
        static readonly float[] s_sliceGX = new float[6], s_sliceAX = new float[6], s_sliceUX = new float[6];
        static readonly float[] s_sliceGY = new float[6], s_sliceAY = new float[6], s_sliceUY = new float[6];

        /// <summary>
        /// Emits the Texture quad as a 9-slice grid: the four corner cells keep the sprite's
        /// authored border size while the edge and middle cells stretch. Returns false, having
        /// emitted nothing, when the grid degenerates, so the caller falls back to the plain quad.
        /// </summary>
        /// <remarks>
        /// No shader support is involved. The fragment stage maps atlasUV = uvMin + shapeUV *
        /// uvSize, and both come from the vertex, so each cell packs the pair that makes that one
        /// map cover its own slice - extrapolated across the whole rect, since the cell only
        /// rasterizes its own part of it. Same trick as the fill's ramp bands: tessellate, pack per
        /// piece, leave the shader alone.
        /// </remarks>
        bool SlicedQuads(VertexHelper vh, ref UIVertex v, in UIShape.EffectParams p,
            Vector2 center, Vector2 halfSize, Vector2 min, Vector2 max, float pad)
        {
            float x0 = center.x - halfSize.x, x1 = center.x + halfSize.x;
            float y0 = center.y - halfSize.y, y1 = center.y + halfSize.y;
            float w = x1 - x0, h = y1 - y0;
            if (w <= 0.0001f || h <= 0.0001f) return false;

            // The identity sprite rect: Sliced leaves it un-fitted and slices it here instead.
            Vector4 b = p.textureSliceBorder;  // left, bottom, right, top - design units
            Vector4 ub = p.textureSliceUv;     // the same four as fractions of the sprite's UV rect
            int nx = SliceAxis(x0, x1, pad, b.x, b.z, p.sigma, p.offset.x, ub.x, ub.z,
                s_sliceGX, s_sliceAX, s_sliceUX, out int midX);
            int ny = SliceAxis(y0, y1, pad, b.y, b.w, p.spread, p.offset.y, ub.y, ub.w,
                s_sliceGY, s_sliceAY, s_sliceUY, out int midY);
            if (nx == 0 || ny == 0) return false;

            bool horizontal = p.skewAxis == SkewAxis.Horizontal;
            bool emitted = false;
            for (int iy = 0; iy < ny; iy++)
            {
                int yLo = iy * 2, yHi = yLo + 1;
                float t0 = (s_sliceAY[yLo] - y0) / h, t1 = (s_sliceAY[yHi] - y0) / h;
                if (t1 - t0 <= 1e-6f) continue;
                float vSize = (s_sliceUY[yHi] - s_sliceUY[yLo]) / (t1 - t0);
                float vMin = s_sliceUY[yLo] - t0 * vSize;

                for (int ix = 0; ix < nx; ix++)
                {
                    // A frame with nothing in the middle: drop the one cell that stretches both ways.
                    if (!p.textureFillCenter && ix == midX && iy == midY) continue;

                    int xLo = ix * 2, xHi = xLo + 1;
                    float s0 = (s_sliceAX[xLo] - x0) / w, s1 = (s_sliceAX[xHi] - x0) / w;
                    if (s1 - s0 <= 1e-6f) continue;
                    float uSize = (s_sliceUX[xHi] - s_sliceUX[xLo]) / (s1 - s0);
                    float uMin = s_sliceUX[xLo] - s0 * uSize;

                    // Only the atlas rect differs per cell; the packed code, colour pair and taper
                    // the caller wrote are the same for all of them.
                    v.uv2.y = uMin;
                    v.uv2.z = vMin;
                    v.uv3.x = uSize;
                    v.uv3.y = vSize;

                    // taperPad belongs to the OUTER boundary of the across axis only. An interior
                    // seam must come out identical from both cells that share it, and AddCorner's
                    // extra shifts along that axis, so handing it to a seam would tear one open at
                    // the pinched end of a taper.
                    float tpLo = 0f, tpHi = 0f;
                    if (horizontal)
                    {
                        if (ix == 0) tpLo = pad;
                        if (ix == nx - 1) tpHi = pad;
                    }
                    else
                    {
                        if (iy == 0) tpLo = pad;
                        if (iy == ny - 1) tpHi = pad;
                    }

                    float gx0 = s_sliceGX[xLo], gx1 = s_sliceGX[xHi];
                    float gy0 = s_sliceGY[yLo], gy1 = s_sliceGY[yHi];
                    int first = vh.currentVertCount;
                    AddCorner(vh, ref v, new Vector2(gx0, gy0), center, halfSize,
                        p.skewTan, p.skewTaper, p.skewAxis, tpLo);
                    AddCorner(vh, ref v, new Vector2(gx0, gy1), center, halfSize,
                        p.skewTan, p.skewTaper, p.skewAxis, horizontal ? tpLo : tpHi);
                    AddCorner(vh, ref v, new Vector2(gx1, gy1), center, halfSize,
                        p.skewTan, p.skewTaper, p.skewAxis, tpHi);
                    AddCorner(vh, ref v, new Vector2(gx1, gy0), center, halfSize,
                        p.skewTan, p.skewTaper, p.skewAxis, horizontal ? tpHi : tpLo);
                    vh.AddTriangle(first, first + 1, first + 2);
                    vh.AddTriangle(first + 2, first + 3, first);
                    emitted = true;
                }
            }

            return emitted;
        }

        /// <summary>
        /// Splits one axis of the grid into up to three cells. Fills, per surviving cell, the
        /// geometry span (g), the design span the atlas map is anchored on (a), and the atlas range
        /// it samples (u), and reports which cell is the stretching middle one. Returns the count.
        /// </summary>
        /// <remarks>
        /// The four cuts are computed ONCE and both cells that meet on one read the same float, so
        /// their shared vertices land on the identical position and cannot crack apart - the rule
        /// SplitConvex follows for the same reason.
        ///
        /// A zero border collapses its cell, and the padding ring then goes to whichever cell takes
        /// over that outer end, so an anti-aliased edge never loses the room it needs.
        /// </remarks>
        static int SliceAxis(float lo, float hi, float pad, float border0, float border1,
            float uMin, float uSize, float uBorder0, float uBorder1,
            float[] g, float[] a, float[] u, out int mid)
        {
            mid = -1;
            float c0 = lo + border0, c1 = hi - border1;
            // The two borders met or crossed: no middle is left, so both cuts land on one point.
            if (c1 < c0) c0 = c1 = (c0 + c1) * 0.5f;

            s_sliceEdge[0] = lo;
            s_sliceEdge[1] = c0;
            s_sliceEdge[2] = c1;
            s_sliceEdge[3] = hi;
            s_sliceAtlas[0] = uMin;
            s_sliceAtlas[1] = uMin + uSize * uBorder0;
            s_sliceAtlas[2] = uMin + uSize * (1f - uBorder1);
            s_sliceAtlas[3] = uMin + uSize;

            int n = 0;
            for (int i = 0; i < 3; i++)
            {
                float a0 = s_sliceEdge[i], a1 = s_sliceEdge[i + 1];
                if (a1 - a0 <= 0.0001f) continue;
                if (i == 1) mid = n;
                a[n * 2] = a0;
                a[n * 2 + 1] = a1;
                u[n * 2] = s_sliceAtlas[i];
                u[n * 2 + 1] = s_sliceAtlas[i + 1];
                g[n * 2] = a0;
                g[n * 2 + 1] = a1;
                n++;
            }

            if (n == 0) return 0;
            g[0] -= pad;
            g[(n - 1) * 2 + 1] += pad;
            return n;
        }

        // Taper quantization: 14 bits (7 in each packed-color float) spanning +-tan(80 degrees), the
        // widest the angle sliders allow. Signed around an EXACT integer midpoint, so a taper of 0
        // encodes to the midpoint and decodes back to exactly 0 - anything else would give every
        // unskewed shape a hair of taper, push it onto the projective path, and cost the bit-identity
        // the whole design rests on. Kept in sync with DecodeTaper in UIShapesCommon.cginc.
        internal const int TaperHalfSteps = 8191;                       // midpoint; 2 * 8191 = 16382 < 2^14
        internal const float MaxSkewTan = 5.67128182f;                  // tan(80 degrees)

        // Fill-slot skew-tan quantization: 11 bits (the low field of uv2.w, shared with intensity on
        // every other slot), signed around an exact midpoint so tan 0 decodes to exactly 0. Range
        // 0-2046; step ~0.0055, under a fifth of a pixel of edge movement even on a tall shape - the
        // same margin the taper's own quantization budgets. Kept in sync with UIShape.shader's vertex stage.
        internal const int TanTextureHalfSteps = 1023;

        // lo + hi * 256 as 8-bit levels; integers up to 65535 are exact in a float32 vertex stream
        static float PackColorPair(float lo, float hi)
        {
            return Mathf.Round(Mathf.Clamp01(lo) * 255f) + Mathf.Round(Mathf.Clamp01(hi) * 255f) * 256f;
        }

        static void AddCorner(VertexHelper vh, ref UIVertex v, Vector2 pos, Vector2 center, Vector2 halfSize,
            float skewTan, float skewTaper, SkewAxis skewAxis, float taperPad = 0f)
        {
            // The slant, for a shape whose design-space (un-slanted) coordinate is (u, v):
            //
            //     x = u * (1 + taper * v / hu) + shear * v          y = v
            //
            // With taper 0 that is the plain affine shear every version before 0.15 did: uv0 below
            // carries u unchanged, and because a shear is affine, uv0 interpolates exactly across the
            // two triangles, so the SDF and its anti-aliasing are untouched.
            //
            // A non-zero taper makes the shape a TRAPEZOID, which is projective, not affine - the two
            // triangles no longer agree on u in their interior, and interpolating it directly creases
            // the SDF along the shared diagonal: outline width swings around the shape and the inner
            // shadow bands asymmetrically. So uv0 instead carries the product
            //
            //     u * w   where w = 1 + taper * v / hu
            //
            // which equals (x - shear * v) and is therefore LINEAR in the on-screen position - it
            // interpolates exactly, whatever the taper. The fragment shader divides by w (which it
            // rebuilds from v and the taper) to recover u exactly. See DesignCoord in UIShapesCommon.cginc.
            //
            // With taper 0 the product is u times 1, so this writes the identical float as before:
            // Parallel skew and unskewed shapes are bit-identical, not merely close.
            Vector2 local = new Vector2(pos.x - center.x, pos.y - center.y);
            bool horizontal = skewAxis == SkewAxis.Horizontal;
            // u is the coordinate ACROSS the slanted edges, v the one along which they slide
            float u = horizontal ? local.x : local.y;
            float slide = horizontal ? local.y : local.x;
            float halfU = Mathf.Max(horizontal ? halfSize.x : halfSize.y, 0.0001f);
            float halfSlide = horizontal ? halfSize.y : halfSize.x;
            // Floored, and the fragment shader floors it identically - see UIShape.TaperW. The floor
            // matters most out here in the PADDING ring, where `slide` runs past the rect's own half
            // extent and an unfloored w would go negative, folding the padded quad through itself.
            float w = UIShape.TaperW(skewTaper, slide, halfU, halfSlide);

            // PADDING AT THE PINCHED END. `pos` arrives padded in DESIGN space, and the map above
            // multiplies the across coordinate by w, so at the tip of a steep taper, where w sits on
            // its floor (about 1/250 of a 500-unit shape), a 90-unit padding ring shrinks to well
            // under a unit and every outward effect is sliced flat across the apex. Re-add that
            // padding in CANVAS units instead: the across coordinate is scaled by 1/w so that u * w
            // comes out as (core * w + pad), which is the room the effect actually needs. It only
            // ever GROWS the quad - max(1/w, 1) keeps the wide end, where w > 1, exactly as it was.
            //
            // Two things make this safe, and BOTH are load-bearing. The quad's silhouette stays
            // valid: (core * w + pad * max(w, 1)) is a max of linear functions of `slide`, so it is
            // convex, and the chord the rasterizer draws between two corners lies ABOVE it, which
            // means the padded region is always covered. And the fragment shader measures the pinched
            // end against BOTH of its planes (see the taper block in SkewCorrectedSDF), so the
            // recovered design coordinate running to many times the half size out here no longer
            // collapses every distance toward zero. Without that second plane this padding paints a
            // slab across the apex.
            float uExtra = 0f;
            if (taperPad > 0f && skewTaper != 0f)
                uExtra = (u < 0f ? -taperPad : taperPad) * (Mathf.Max(1f / w, 1f) - 1f);

            // Written as a displacement FROM pos, not rebuilt from center: with taper 0, u * (w - 1)
            // is exactly 0 and uExtra is exactly 0, so this reduces to the literal upright
            // expression `pos + shear * slide` rather than to `center + (pos - center) + ...`, which
            // can round by an ulp.
            float across = (u + uExtra) * w;
            float offset = across - u + skewTan * slide;

            float px = horizontal ? pos.x + offset : pos.x;
            float py = horizontal ? pos.y : pos.y + offset;
            v.position = new Vector3(px, py, 0f);
            v.uv0 = horizontal
                ? new Vector4(across, local.y, halfSize.x, halfSize.y)
                : new Vector4(local.x, across, halfSize.x, halfSize.y);
            vh.AddVert(v);
        }
    }
}
