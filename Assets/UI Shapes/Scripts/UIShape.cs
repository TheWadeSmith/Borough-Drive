using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Composable procedural UI image: enable any combination of Fill, Texture, Drop Shadow,
    /// Inner Shadow, Glow, Outline, Bevel and Background Blur on one component - no sprites
    /// needed. Each enabled effect draws a single quad with an analytic rounded-rect gaussian
    /// shader (no blur passes, no render textures). The shape is a rounded or octagonal rect
    /// driven by Border Mode (uniform, auto circle/pill, or per-corner radii), optionally
    /// skewed/tapered; it does not trace arbitrary sprite silhouettes. Progress can wipe the
    /// shape like Image.fillAmount. Can also sit next to a regular Image with Fill disabled to
    /// add just shadow/glow/outline around it.
    ///
    /// Button transitions are built in: assign Selectable Button and override any subset of
    /// properties per state (Highlighted / Pressed / Selected / Disabled). The base setup above
    /// acts as the Normal state; unchecked properties inherit it. Assigning a Selectable in the
    /// inspector sets its own Transition and Navigation to None automatically. State precedence
    /// matches Unity's Selectable and the Disabled state follows Selectable.IsInteractable().
    /// Inspector layout lives in Editor/UIShapeEditor.cs.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    [AddComponentMenu("UI/UI Shape")]
    public partial class UIShape : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler,
        ISelectHandler, IDeselectHandler, ISerializationCallbackReceiver, ILayoutSelfController
    {
        // The enums every setting uses live at namespace level, in UIShapeEnums.cs - that is what
        // lets the script API expose an ordinary property per setting instead of a Set... method.

        // Squircle exponent range: squareness 0 -> 2 (a circle, bit-for-bit the Rounded arc),
        // 1 -> MaxSquircleExponent. MUST match the constants in UIShape.shader, SoftClipImage,
        // SoftClipTMP and BackgroundBlurShared (the CPU packs squareness, the shaders rebuild the
        // exponent from it; a disagreement warps the corner).
        internal const float MinSquircleExponent = 2f;
        internal const float MaxSquircleExponent = 8f;

        /// <summary>Superellipse exponent for a squareness value (2 = circular arc).</summary>
        internal static float SquircleExponent(float squareness) =>
            Mathf.Lerp(MinSquircleExponent, MaxSquircleExponent, Mathf.Clamp01(squareness));

        internal const int SlotCount = 12;

        /// <summary>
        /// One side of the Fill module's color ramp: either a full <see cref="Gradient"/> or a plain
        /// solid color. Wrapping both lets the renderer evaluate a solid and a gradient through the
        /// same call, so fading between them (a state transition, or a module being switched off)
        /// needs no special case.
        /// </summary>
        /// <remarks>
        /// <see cref="Gradient.Evaluate"/> allocates nothing, so this is safe to call per vertex in
        /// the mesh build. Reading Gradient.colorKeys is NOT - see UIShape's stop-time cache.
        /// </remarks>
        internal readonly struct Ramp
        {
            readonly Gradient _gradient;
            readonly Color _solid;

            internal Ramp(Gradient gradient) { _gradient = gradient; _solid = Color.white; }
            internal Ramp(Color solid) { _gradient = null; _solid = solid; }

            internal Gradient Gradient => _gradient;
            internal Color Evaluate(float t) => _gradient != null ? _gradient.Evaluate(t) : _solid;
        }

        // everything a renderer needs to draw one effect quad
        internal struct EffectParams
        {
            // shader mode index: 0 shadow, 1 inner, 2 outline, 3 fill, 4 bevel, 5 background blur (its own
            // shader), 6 glow, 7 fill with the inner shadow merged in
            public int mode;
            internal Color color;
            public Color color2;        // gradient end color; equals color for single-color effects
            public float gradientAngle; // gradient direction in degrees (0 = color2 right, 90 = up)
            // Fill only: the multi-stop ramp, plus the transition source it is cross-fading from.
            // The renderer evaluates both per vertex and lerps by rampBlend, so a state change
            // cross-fades gradients of different stop counts (and gradient-to-solid) for free.
            // rampStops holds the union of both sides' stop times, cached by UIShape - the renderer
            // must never read Gradient.colorKeys itself (it allocates). Count 0 = the plain
            // single-color path, which is what every non-Fill slot leaves behind.
            internal Ramp ramp;
            internal Ramp rampFrom;
            internal bool rampCrossFade;
            internal float rampBlend;
            internal float[] rampStops;
            internal int rampStopCount;
            // Whether the ramp has to be delivered as tessellated bands. Decided by UIShape (see
            // RampIsTwoStopBlend), never re-derived here: the mesh, the slot table and the merge
            // gate all have to agree about it.
            internal bool rampUsesBands;
            public float rampOpacity;   // multiplies every evaluated stop's alpha (fillOpacity)
            internal EffectBlendMode blend;
            // Outline reuses sigma/spread/offset for its width/softness/edge-offset, and the
            // Texture slot (mode 3) reuses them for the sprite's atlas UV rect (uMin, vMin, uSize,
            // vSize) - neither has a blur or positional offset of its own, so every param stays in
            // uv0-uv3.
            internal float sigma;
            // The Axis as 0-1 scales along the shape's x and y (see AxisScale). Drop shadow, inner
            // shadow and glow only; (1, 1) on every other slot.
            internal Vector2 radiusScale;
            internal Vector2 offset;
            internal float spread;
            internal float intensity;
            public float knockout; // 1 = erase the shadow inside the shape (drop shadow with no fill)
            public float softClip; // 1 = clip this quad against the active rounded soft mask
            // 1 = desaturate the sampled texture before the tint multiplies in. Texture slot only;
            // Fill's mode-3 quad must still pack it (as 0), since the shader dispatches on mode.
            internal float grayscale;
            internal float padding;
            // Rigid shift of the whole padded quad, in the element's rect space. The drop shadow
            // uses it to follow its Distance offset instead of padding every side by |distance|:
            // the shadow only exists around the OFFSET silhouette, so an unshifted quad pays for
            // rows of fragments on the far side that always come out transparent. Zero elsewhere.
            internal Vector2 quadOffset;
            internal bool raycast;
            // Progress wipe: amount 1 = untrimmed (the shader's uniform early-out then skips the math,
            // so non-targeted slots and disabled progress cost nothing). method/origin/clockwise are
            // shape-global; they only matter when amount < 1.
            internal float progress;
            internal ProgressMethod progressMethod;
            internal ProgressOrigin progressOrigin;
            internal bool progressClockwise;
            // Shape geometry: octagon corners are a shader SDF branch; skew is applied to the quad's
            // vertices by the renderer. The two slanted edges have tangents tL and tR, carried here as
            // their mean and half-difference:
            //   skewTan   = (tL + tR) / 2  - the shared shear. On its own (skewTaper 0) the shape stays
            //               a parallelogram and the quad's local coordinate stays rectangular, so the
            //               SDF is unaffected - the Parallel mode, and what every version before 0.15
            //               could do.
            //   skewTaper = (tR - tL) / 2  - how much the two edges DISAGREE. Non-zero makes the shape
            //               a trapezoid, which is not an affine map, so the shader has to undo it per
            //               fragment (see UIShape.shader's DesignCoord) instead of relying on uv0
            //               interpolating exactly.
            internal CornerStyle cornerStyle;
            // Squircle only: how square the superellipse corner is (0 = the circular arc). Unlike
            // cornerStyle this does NOT ride the packed uv2.x code, which is full - it rides the
            // spare high bits of the packed corner radius in uv1.x, and only in the squircle
            // variant (see UIShapeRenderer.PackSquircleRadius).
            internal float squareness;
            internal SkewAxis skewAxis;
            internal float skewTan;
            internal float skewTaper;
            // Whether this quad wants the CANVAS-space corrections (a stroke of even thickness, a
            // circular blur) or plain transform semantics - render the shape and its effects
            // upright, then shear the result, which is what oblique type and a design tool's
            // "scale strokes and effects" switch do, and what a non-uniform scale on a UGUI element
            // has always done. Only this flag decides whether the renderer picks the expensive
            // UISHAPES_SKEW variant; a plain shear with it off runs the upright fragment shader
            // unchanged, so it costs exactly what an upright shape costs.
            internal bool skewCorrection;
            public BlurQuality blurQuality; // BackgroundBlur slot only: kernel tap count
            public BlurFilter blurFilter;   // BackgroundBlur slot only: prefilter mip level
            internal float coverOpacity;    // BackgroundBlur slot only: see BlurCoverOpacity
            // > 0: the quad may leave a HOLE this far inside the shape's rect, because the effect's
            // output is provably zero there - the drop shadow / glow knock the interior out, and the
            // inner shadow saturates to nothing deep inside. The renderer builds an 8-vertex ring
            // instead of a quad, skipping the interior fragments entirely (the whole point: a big
            // panel's shadow was paying for a screenful of erased pixels). The value EXCLUDES the
            // corner-radius term - the renderer adds 0.5 * maxRadius, the inset at which an
            // axis-aligned rect is inscribed in the rounded/chamfered corner (0.5r covers both:
            // chamfer needs r/2 exactly, the arc needs r*(1-1/sqrt2) ~ 0.3r). Design-space units;
            // the ring's vertices go through AddCorner, so skew and taper shear it like any quad.
            internal float holeInset;
            // Texture / Aspect Fit only: the quad's own geometry shrinks to an upright panel matching
            // the sprite's aspect (see ComputeTextureFit), instead of the sprite UV remap every other
            // fit mode uses. skewTan/skewTaper above are zeroed for this slot when set, so the panel
            // renders un-sheared - the letterbox is simply not drawn (transparent), rather than clipped
            // in-shader.
            internal bool texturePanelOverride;
            internal Vector2 texturePanelHalfSize;
            // Texture / Sliced only: draw the quad as a 9-slice grid rather than one quad, so the
            // corners keep their authored size while the edges and the middle stretch. The atlas
            // rect above is left at the identity here - the renderer folds a separate one per cell
            // (see UIShapeRenderer.SlicedQuads). Border widths are in design units, as
            // left/bottom/right/top, and sliceUv carries the same widths as fractions of the
            // sprite's own UV rect. fillCenter drops the middle cell for a frame-only sprite.
            internal bool textureSliced;
            internal Vector4 textureSliceBorder;
            internal Vector4 textureSliceUv;
            internal bool textureFillCenter;
            // Fill / Texture only: move this quad's silhouette out (+) or in (-) by this much, in
            // design units, so that it does not share an anti-aliased edge with the outline's band.
            // Always one screen pixel, and only ever applied where an opaque stroke covers the
            // moved edge - see EdgeNudgeUnits.
            internal float edgeNudge;
            // 1 = this quad reads the texture's distance field instead of the rounded-rect SDF, so
            // the effect follows the picture. The field is bound as the quad's main texture and
            // uv1 carries traceRect instead of the corner radii, which a traced quad never uses.
            internal bool trace;
            internal Vector4 traceRect;  // the field region to sample: uMin, vMin, uSize, vSize
        }

        [Tooltip("Uniform: one radius for all corners. Round: always a circle or a pill. " +
                 "Free: a separate radius per corner.")]
        [SerializeField] internal BorderMode borderMode = BorderMode.Uniform;

        [Tooltip("Radius of all four corners, in canvas units.")]
        [Min(0f)] [SerializeField] internal float cornerRadius = 20f;

        [Tooltip("Radius of the top-left corner, in canvas units.")]
        [Min(0f)] [FormerlySerializedAs("topLeftRadius")] [SerializeField] internal float cornerRadiusTopLeft = 20f;
        [Tooltip("Radius of the top-right corner, in canvas units.")]
        [Min(0f)] [FormerlySerializedAs("topRightRadius")] [SerializeField] internal float cornerRadiusTopRight = 20f;
        [Tooltip("Radius of the bottom-right corner, in canvas units.")]
        [Min(0f)] [FormerlySerializedAs("bottomRightRadius")] [SerializeField] internal float cornerRadiusBottomRight = 20f;
        [Tooltip("Radius of the bottom-left corner, in canvas units.")]
        [Min(0f)] [FormerlySerializedAs("bottomLeftRadius")] [SerializeField] internal float cornerRadiusBottomLeft = 20f;

        [Tooltip("Sharp: a plain rectangle. Rounded: circular corners. Octagonal: a 45-degree cut. " +
                 "Squircle: the smoother iOS-style curve.")]
        [SerializeField] internal CornerStyle cornerStyle = CornerStyle.Sharp;

        [Tooltip("Squircle only. How square the corners look. 0 matches Rounded, around 0.5 is the " +
                 "familiar iOS look.")]
        [Range(0f, 1f)] [FormerlySerializedAs("squareness")] [SerializeField] internal float cornerSquareness = 0.5f;

        [Tooltip("Slant the whole shape along one axis, like italic text.")]
        [SerializeField] internal bool skew;
        [Tooltip("How far the shape slants, in degrees. 0 is upright.")]
        [Range(-80f, 80f)] [SerializeField] internal float skewAngle = 45f;
        [Tooltip("Horizontal slides the top edge sideways. Vertical slides the right edge up and down.")]
        [SerializeField] internal SkewAxis skewAxis = SkewAxis.Horizontal;
        [Tooltip("Parallel: both edges slant the same way (a parallelogram). Mirrored: a symmetric " +
                 "trapezoid. Custom: each edge gets its own angle.")]
        [SerializeField] internal SkewMode skewMode = SkewMode.Parallel;
        [Tooltip("Angle of the second slanted edge, in degrees. Used only in Custom mode.")]
        [Range(-80f, 80f)] [SerializeField] internal float skewAngle2;
        [Tooltip("Keep outlines, shadows and glows an even thickness all the way around the slanted " +
                 "shape. Costs noticeably more to draw. Off, the effects slant with the shape, the way " +
                 "italic text slants its own strokes.")]
        [SerializeField] internal bool skewCorrection;

        [SerializeField] internal bool fill = true;
        [Tooltip("Single color, or a gradient across the shape.")]
        [SerializeField] internal GradientMode fillGradient = GradientMode.None;
        [SerializeField] internal Color fillColor = Color.white;
        [Tooltip("Colors across the shape. Add as many color and alpha stops as you need.")]
        [SerializeField] internal Gradient fillGradientColors = UIShapeStyle.NewDefaultGradient();
        [Tooltip("Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.")]
        [Range(-180f, 180f)] [SerializeField] internal float fillGradientAngle = 45f;
        [Tooltip("Fades this effect out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float fillOpacity = 1f;
        [Tooltip("Whether this shape catches pointer clicks. Hit-testing follows the visible " +
                 "outline, not the bounding box.")]
        [SerializeField] internal bool raycastTarget = true;
        // Only used when this shape is a "secondary" (its Selectable is on a different UI Shape); a
        // standalone shape uses raycastTarget instead. The inspector shows whichever one applies.
        [Tooltip("This shape's Selectable sits on another UI Shape.\n\n" +
                 "Follow: no clicks of its own, but it matches that shape's highlighted, pressed " +
                 "and selected looks.\n" +
                 "On: catches clicks on its own area and has its own states.\n" +
                 "Off: catches nothing and follows nothing.")]
        [SerializeField] internal RaycastMode raycastMode = RaycastMode.Follow;

        [Tooltip("Draws a sprite on top of the fill, clipped to the shape's corners, with its own " +
                 "blend mode and opacity.")]
        [SerializeField] internal bool texture;
        [Tooltip("The sprite to draw. With none assigned the module draws a plain white shape.")]
        [SerializeField] internal Sprite textureSprite;
        [Tooltip("How the sprite fits when its aspect doesn't match the shape. The sprite never " +
                 "slants, even when the shape does.")]
        [SerializeField] internal TextureFit textureFit = TextureFit.Stretch;
        [Tooltip("Constant Size and Sliced only. Higher values make the tile, or each sliced " +
                 "border, smaller.")]
        [Min(0.01f)] [SerializeField] internal float texturePixelsPerUnitMultiplier = 1f;
        [Tooltip("Sliced only. Draws the sprite's stretched middle. Turn it off for an empty frame.")]
        [SerializeField] internal bool textureFillCenter = true;
        [Tooltip("Single tint color, or a tint gradient across the shape.")]
        [SerializeField] internal GradientMode textureGradient = GradientMode.None;
        [Tooltip("Tints the sprite. White leaves it untouched.")]
        [SerializeField] internal Color textureColor = Color.white;
        [Tooltip("Tint color the gradient ends on. White leaves the sprite untouched.")]
        [SerializeField] internal Color textureColor2 = Color.white;
        [Tooltip("Direction the tint gradient runs, in degrees. 0 = end color on the " +
                 "right, 90 = on top.")]
        [Range(-180f, 180f)] [SerializeField] internal float textureGradientAngle = -90f;
        [Tooltip("Drops the sprite's own colors before tinting. On its own it greys the " +
                 "image, with a tint it recolors it (brown gives sepia).")]
        [SerializeField] internal bool textureGrayscale;
        [Tooltip("How this effect combines with what is behind it.")]
        [SerializeField] internal EffectBlendMode textureBlendMode = EffectBlendMode.Normal;
        [Tooltip("Fades this effect out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float textureOpacity = 1f;

        // Shape-global, like the progress fields below: read straight from `this` in GetParams and
        // deliberately kept out of UIShapeStyle. A per-state sprite swap needs no per-state flag,
        // because following tracks whichever sprite the state composed.
        [Tooltip("Outline, shadows, glow and bevel trace the sprite's own shape instead of the " +
                 "rectangle. Needs a sprite with a see-through background.")]
        [SerializeField] internal bool textureFollow;
        [Tooltip("Which effects follow the picture. Unticked effects keep the shape's outline.")]
        [SerializeField] internal TextureFollowTargets textureFollowTargets = TextureFollowTargets.Everything;
        // Whether the inspector has already made its one automatic decision about textureFollow for
        // the sprite above. It is what stops the tick coming back after the user has cleared it, and
        // it resets whenever a different sprite is assigned. Serialized: unserialized, a domain
        // reload would forget the decision and make it again.
        [SerializeField, HideInInspector] internal bool textureFollowSeeded;

        [SerializeField] internal bool dropShadow = false;
        [Tooltip("Single color, or a gradient across the shape.")]
        [FormerlySerializedAs("shadowGradient")] [SerializeField] internal GradientMode dropShadowGradient = GradientMode.None;
        [FormerlySerializedAs("shadowColor")] [SerializeField] internal Color dropShadowColor = Color.black;
        [FormerlySerializedAs("shadowColor2")] [SerializeField] internal Color dropShadowColor2 = Color.black;
        [Tooltip("Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.")]
        [Range(-180f, 180f)] [FormerlySerializedAs("shadowGradientAngle")] [SerializeField] internal float dropShadowGradientAngle = 45f;
        [Tooltip("Fades this effect out. 1 is fully visible.")]
        [Range(0f, 1f)] [FormerlySerializedAs("shadowOpacity")] [SerializeField] internal float dropShadowOpacity = 1f;
        [Tooltip("How this effect combines with what is behind it.")]
        [FormerlySerializedAs("shadowBlendMode")] [SerializeField] internal EffectBlendMode dropShadowBlendMode = EffectBlendMode.Normal;
        [Tooltip("How far the shadow fades out, in canvas units.")]
        [Min(0f)] [FormerlySerializedAs("shadowRadius")] [SerializeField] internal float dropShadowRadius = 60f;
        [Tooltip("How far the shadow is offset from the shape, in canvas units.")]
        [FormerlySerializedAs("shadowDistance")] [SerializeField] internal float dropShadowDistance = 20f;
        [Tooltip("Direction the shadow is cast, in degrees. 0 = right, 90 = up, -90 = down.")]
        [Range(-180f, 180f)] [FormerlySerializedAs("shadowAngle")] [SerializeField] internal float dropShadowAngle = -60f;
        [Tooltip("Grows (+) or shrinks (-) the shadow before it is blurred.")]
        [FormerlySerializedAs("shadowSpread")] [SerializeField] internal float dropShadowSpread;
        [Tooltip("Makes the shadow denser without spreading it further. 1 leaves it as is.")]
        [Range(0.1f, 10f)] [FormerlySerializedAs("shadowIntensity")] [SerializeField] internal float dropShadowIntensity = 1f;
        [Tooltip("Limits the effect to one axis. X keeps it left and right, Y above and below.")]
        [AxisSlider] [SerializeField] internal float dropShadowAxis;

        [SerializeField] internal bool innerShadow;
        [Tooltip("Single color, or a gradient across the shape.")]
        [SerializeField] internal GradientMode innerShadowGradient = GradientMode.None;
        [SerializeField] internal Color innerShadowColor = Color.black;
        [SerializeField] internal Color innerShadowColor2 = Color.black;
        [Tooltip("Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.")]
        [Range(-180f, 180f)] [SerializeField] internal float innerShadowGradientAngle = 45f;
        [Tooltip("Fades this effect out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float innerShadowOpacity = 1f;
        [Tooltip("How this effect combines with what is behind it.")]
        [SerializeField] internal EffectBlendMode innerShadowBlendMode = EffectBlendMode.Normal;
        [Tooltip("How far the shadow fades out, in canvas units.")]
        [Min(0f)] [SerializeField] internal float innerShadowRadius = 30f;
        [Tooltip("How far the shadow is offset inside the shape, in canvas units.")]
        [SerializeField] internal float innerShadowDistance = 10f;
        [Tooltip("Direction the shadow is cast, in degrees. 0 = right, 90 = up, -90 = down.")]
        [Range(-180f, 180f)] [SerializeField] internal float innerShadowAngle = -60f;
        [Tooltip("Grows (+) or shrinks (-) the shadow before it is blurred.")]
        [SerializeField] internal float innerShadowSpread;
        [Tooltip("Makes the shadow denser without spreading it further. 1 leaves it as is.")]
        [Range(0.1f, 10f)] [SerializeField] internal float innerShadowIntensity = 1f;
        [Tooltip("Limits the effect to one axis. X keeps it left and right, Y above and below.")]
        [AxisSlider] [SerializeField] internal float innerShadowAxis;

        [SerializeField] internal bool glow;
        [Tooltip("Single color, or a gradient across the shape.")]
        [SerializeField] internal GradientMode glowGradient = GradientMode.None;
        [SerializeField] internal Color glowColor = Color.white;
        [SerializeField] internal Color glowColor2 = Color.white;
        [Tooltip("Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.")]
        [Range(-180f, 180f)] [SerializeField] internal float glowGradientAngle = 45f;
        [Tooltip("Fades this effect out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float glowOpacity = 1f;
        [Tooltip("How this effect combines with what is behind it.")]
        [SerializeField] internal EffectBlendMode glowBlendMode = EffectBlendMode.Additive;
        [Tooltip("How far the glow reaches out, in canvas units.")]
        [Min(0f)] [SerializeField] internal float glowRadius = 50f;
        [Tooltip("Grows (+) or shrinks (-) the glow before it is blurred.")]
        [SerializeField] internal float glowSpread;
        [Tooltip("Makes the glow denser without spreading it further. 1 leaves it as is.")]
        [Range(0.1f, 10f)] [SerializeField] internal float glowIntensity = 1f;
        [Tooltip("Limits the effect to one axis. X keeps it left and right, Y above and below.")]
        [AxisSlider] [SerializeField] internal float glowAxis;

        [SerializeField] internal bool outline;
        [Tooltip("Single color, or a gradient across the shape.")]
        [SerializeField] internal GradientMode outlineGradient = GradientMode.None;
        [SerializeField] internal Color outlineColor = Color.black;
        [SerializeField] internal Color outlineColor2 = Color.black;
        [Tooltip("Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.")]
        [Range(-180f, 180f)] [SerializeField] internal float outlineGradientAngle = 45f;
        [Tooltip("Fades this effect out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float outlineOpacity = 1f;
        [Tooltip("How this effect combines with what is behind it.")]
        [SerializeField] internal EffectBlendMode outlineBlendMode = EffectBlendMode.Normal;
        [Tooltip("Where the stroke sits relative to the shape's edge.")]
        [SerializeField] internal OutlinePlacement outlinePlacement = OutlinePlacement.Inside;
        [Tooltip("Moves the stroke off the edge, on top of Placement. Positive pushes it " +
                 "outward, negative inward.")]
        [SerializeField] internal float outlineDistance;
        [Tooltip("Stroke width, in canvas units.")]
        [Min(0f)] [SerializeField] internal float outlineWidth = 5f;
        [Tooltip("How soft the stroke's edges are, in canvas units. 0 is crisp.")]
        [Min(0f)] [SerializeField] internal float outlineSoftness;

        [SerializeField] internal bool bevel;
        [Tooltip("Width of the shaded edge band, in canvas units.")]
        [Min(0f)] [SerializeField] internal float bevelWidth = 10f;
        [Tooltip("How strong the shading is. 1 is the standard look.")]
        [Range(0f, 3f)] [SerializeField] internal float bevelDepth = 1f;
        [Tooltip("Softens the shading and rounds the transitions between edges, in canvas " +
                 "units. 0 is a crisp chisel.")]
        [Min(0f)] [SerializeField] internal float bevelSoftness = 3f;
        [Tooltip("Direction the light comes from, in degrees. 0 = right, 90 = up.")]
        [Range(-180f, 180f)] [SerializeField] internal float bevelAngle = 135f;
        [Tooltip("Flips the lighting so the shape looks pressed in instead of raised.")]
        [SerializeField] internal bool bevelInvert;
        [Tooltip("Color of the lit edges.")]
        [SerializeField] internal Color bevelHighlightColor = Color.white;
        [Tooltip("Fades the lit edges out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float bevelHighlightOpacity = 0.75f;
        [Tooltip("How the lit edges combine with what is behind them.")]
        [SerializeField] internal EffectBlendMode bevelHighlightBlendMode = EffectBlendMode.Additive;
        [Tooltip("Color of the shaded edges.")]
        [SerializeField] internal Color bevelShadowColor = Color.black;
        [Tooltip("Fades the shaded edges out. 1 is fully visible.")]
        [Range(0f, 1f)] [SerializeField] internal float bevelShadowOpacity = 0.75f;
        [Tooltip("How the shaded edges combine with what is behind them.")]
        [SerializeField] internal EffectBlendMode bevelShadowBlendMode = EffectBlendMode.Normal;

        [Tooltip("Frosted-glass blur of whatever renders behind this shape. Check the manual's " +
                 "performance notes before using it on mobile.")]
        [SerializeField] internal bool backgroundBlur;
        [Tooltip("How strong the blur is, in canvas units.")]
        [Range(0f, 200f)] [FormerlySerializedAs("blurRadius")] [SerializeField] internal float backgroundBlurRadius = 50f;
        [Tooltip("Mix between the sharp and the blurred background. 1 is fully blurred.")]
        [Range(0f, 1f)] [FormerlySerializedAs("blurOpacity")] [SerializeField] internal float backgroundBlurOpacity = 1f;
        [Tooltip("How many samples the blur takes. Lower settings cost less on mobile; the " +
                 "difference shows most on busy, high-contrast backgrounds.")]
        [FormerlySerializedAs("blurQuality")] [SerializeField] internal BlurQuality backgroundBlurQuality = BlurQuality.High;
        [Tooltip("Smooth shows less grain but can ripple on a moving background. Stable stays steady " +
                 "at the same cost.")]
        [SerializeField] internal BlurFilter backgroundBlurFilter = BlurFilter.Stable;

        [Tooltip("None: no masking. Simple: clip children to this shape with a Unity Mask component " +
                 "(hard edges). Soft: smooth rounded clipping of child images, shapes and text, with " +
                 "off-screen children skipped. One soft mask can be active at a time.")]
        [FormerlySerializedAs("masking")] [SerializeField] internal MaskingMode maskingMode = MaskingMode.None;

        [Tooltip("Soft mask only. Shrinks the clip area per side, in canvas units (X left, Y " +
                 "right, Z top, W bottom). Negative values let children spill out.")]
        [FormerlySerializedAs("maskPadding")] [SerializeField] internal Vector4 maskingPadding = Vector4.zero;

        [Tooltip("Soft mask only. Fades the clip out over this distance per side, in canvas " +
                 "units (X left, Y right, Z top, W bottom). 0 leaves that side a hard edge.")]
        [FormerlySerializedAs("maskSoftness")] [SerializeField] internal Vector4 maskingSoftness = Vector4.zero;

        [Tooltip("Let this shape's effects be clipped by a parent Mask or RectMask2D. Turn off so " +
                 "big shadows or glows can spill out.")]
        [SerializeField] internal bool maskable = true;

        [Tooltip("Reveal only part of the shape, like an Image's Fill Amount. Drive Amount from " +
                 "script or the Animator.")]
        [SerializeField] internal bool progress;
        [Tooltip("Linear: a straight wipe along one edge. Radial: a sweep around the center, " +
                 "like a clock.")]
        [SerializeField] internal ProgressMethod progressMethod = ProgressMethod.Radial;
        [Tooltip("Linear: the edge the shape fills from. Radial: the angle the sweep starts at.")]
        [SerializeField] internal ProgressOrigin progressOrigin = ProgressOrigin.Top;
        [Tooltip("Radial only. Sweep clockwise instead of counter-clockwise.")]
        [SerializeField] internal bool progressClockwise = true;
        [Tooltip("How much of the shape is shown, from 0 to 1.")]
        [Range(0f, 1f)] [SerializeField] internal float progressAmount = 0.66f;
        [Tooltip("Which effects the wipe trims. Unticked effects always draw in full.")]
        [SerializeField] internal ProgressTargets progressTargets = ProgressTargets.Fill | ProgressTargets.Texture;

        [Tooltip("Drive the state looks below from this Selectable. Its own Transition and " +
                 "Navigation are set to None when you assign it.")]
        [SerializeField] internal Selectable selectableButton;

        // The Normal state's transition settings, and the default every other state falls back to.
        // A state describes how it is ENTERED, so these run whenever the shape settles back to Normal.
        [Tooltip("Cross-fade time into this state, in seconds. 0 switches instantly.")]
        [Range(0f, 3f)] [SerializeField] internal float transitionDuration = 0.1f;
        [Tooltip("Shape of the cross-fade over time. Linear is a steady rate; the others start or " +
                 "end slower, and Back, Elastic and Bounce carry the shape past its target and back.")]
        [SerializeField] internal EasingMethod easingMethod = EasingMethod.Linear;
        [Tooltip("How strong the easing is. 3 is the classic curve for every method, lower is " +
                 "gentler and higher is more extreme.")]
        [Range(UIShapeEasing.MinStrength, UIShapeEasing.MaxStrength)]
        [SerializeField] internal int easingStrength = UIShapeEasing.DefaultStrength;

        // Per-state transform overrides. These are DELTAS on top of whatever the Rect Transform holds,
        // so the Normal state is always neutral (no move, no resize, no turn, scale 1) and re-laying out the
        // object never invalidates a state. Applied to the Rect Transform in ApplyStateTransform, which
        // only takes ownership while the composed values are non-neutral.
        [Tooltip("Moves the shape in this state, in canvas units. The Rect Transform holds the " +
                 "resting position; this is added to it.")]
        [SerializeField] internal Vector2 transformOffset;
        [Tooltip("Widens and heightens the shape in this state, in canvas units. Added to the Rect " +
                 "Transform's own size, and grows away from the pivot.")]
        [SerializeField] internal Vector2 transformSize;
        [Tooltip("Turns the shape in this state, in degrees. Added to the Rect Transform's own rotation.")]
        [SerializeField] internal float transformRotation;
        [Tooltip("Scales the shape in this state, effects and children with it. 1 is its resting " +
                 "size; 1.05 is five percent bigger.")]
        [SerializeField] internal Vector2 transformScale = Vector2.one;
        // Version bit for the offset, rotation and scale above (see UIShapeStyle.transformFieldsInit):
        // data written before they existed reads false, and its transformScale reads (0,0) - which would
        // collapse every shape in an existing scene. OnAfterDeserialize repairs this object and its
        // style blocks.
        [SerializeField] internal bool transformFieldsInit = true;

        // ---------- Text Transitions ----------
        // Applies the state changes to the TextMeshPro labels on and under this shape, so a button
        // whose fill inverts on hover can invert its label with it. Nothing here fades: every value
        // snaps the moment the state changes, while the shape behind it keeps cross-fading.
        //
        // Authored PER LABEL, which is why none of it lives in UIShapeStyle: every label under the
        // shape gets its own block per state, so a caption and a hint next to it can react
        // differently. Normal holds nothing - an undriven label simply keeps its own look.
        [SerializeField] internal List<TextLabelSettings> textLabels = new List<TextLabelSettings>();

        // ---------- Events and Sound ----------
        // Both stores are built only when a state switches its module on, because an empty
        // UnityEvent still costs memory and a decorative shape has no Selectable to react to. There
        // is no shape-wide enable for either: the enable sits on each block, so a state tab's header
        // checkbox is that state's own, exactly as it is for every look module.
        [SerializeField] internal UIShapeStateEvent[] stateEvents;
        [SerializeField] internal UIShapeStateSound[] stateSounds;

        [SerializeField] internal UIShapeStyle highlighted = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle pressed = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle selected = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle disabled = new UIShapeStyle();
        // Toggle-only checked column. `on` is the On/Normal resting look, merged over the base when
        // the assigned Selectable is a Toggle and isOn; the per-state On blocks then merge over THAT
        // (base ⊕ on ⊕ onX), replacing the Off-state blocks entirely while checked.
        [SerializeField] internal UIShapeStyle on = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle onHighlighted = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle onPressed = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle onSelected = new UIShapeStyle();
        [SerializeField] internal UIShapeStyle onDisabled = new UIShapeStyle();

        // Authoring-only links to saved style assets, one per inspector tab. Loading copies the
        // asset's values onto this component; while linked, the editor overwrites the asset with
        // further edits and re-applies it to other linked shapes. Never read at runtime.
        [Tooltip("Saved style loaded on the Normal tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset normalStyleAsset;
        [Tooltip("Saved style loaded on the Highlighted tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset highlightedStyleAsset;
        [Tooltip("Saved style loaded on the Pressed tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset pressedStyleAsset;
        [Tooltip("Saved style loaded on the Selected tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset selectedStyleAsset;
        [Tooltip("Saved style loaded on the Disabled tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset disabledStyleAsset;
        [Tooltip("Saved style loaded on the On/Normal tab (Toggles). Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset onStyleAsset;
        [Tooltip("Saved style loaded on the On/Highlighted tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset onHighlightedStyleAsset;
        [Tooltip("Saved style loaded on the On/Pressed tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset onPressedStyleAsset;
        [Tooltip("Saved style loaded on the On/Selected tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset onSelectedStyleAsset;
        [Tooltip("Saved style loaded on the On/Disabled tab. Edits overwrite the asset while loaded.")]
        [SerializeField] internal UIShapeStyleAsset onDisabledStyleAsset;

        [SerializeField, HideInInspector] Shader effectShader;
        // serialized so player builds can't strip the soft-clip shaders (Shader.Find alone would
        // return null in a build for a shader nothing references). softClipTMPShader is assigned
        // unconditionally so the serialized layout is identical with or without TMP installed.
        [SerializeField, HideInInspector] Shader softClipShader;
        [SerializeField, HideInInspector] Shader softClipTMPShader;
        // two separate blur shader assets, picked by active pipeline: combining them as two
        // SubShaders of one shader (GrabPass + a RenderPipeline-tagged SubShader) crashes 2022.3.
        // The "URP" shader serves HDRP too - both SRP captures publish _UIShapesBackground.
        [SerializeField, HideInInspector] Shader backgroundBlurShader;
        [SerializeField, HideInInspector] Shader backgroundBlurUrpShader;
        [SerializeField, HideInInspector] Shader textureFieldShader;

        // The serialized effect shader, for a renderer that has to re-resolve its own (non-serialized)
        // reference - see UIShapeRenderer.Apply. Kept as the serialized field rather than Shader.Find
        // so the shader is still reachable in a player build.
        internal Shader EffectShader =>
            effectShader != null ? effectShader : Shader.Find(UIShapeRenderer.ShaderName);

        internal Shader BackgroundBlurShader =>
            GraphicsSettings.currentRenderPipeline == null
                ? (backgroundBlurShader != null
                    ? backgroundBlurShader : Shader.Find(BackgroundBlurShaderName))
                : (backgroundBlurUrpShader != null
                    ? backgroundBlurUrpShader : Shader.Find(BackgroundBlurURPShaderName));

        // Normal has no overrides: merging it yields the base look authored on this component
        static readonly UIShapeStyle NormalStyle = new UIShapeStyle();

        readonly UIShapeRenderer[] _renderers = new UIShapeRenderer[SlotCount];
        Graphic _targetGraphic;
        bool _dirty = true;

        // A CanvasGroup on THIS object, whose alpha the quads hosted behind the element have to be
        // told about (see SyncPlacement). Cached rather than looked up per frame; Unity delivers
        // OnCanvasGroupChanged to the object the group is on, which is what keeps it current.
        CanvasGroup _ownGroup;

        // the self-hosted Fill we last handed to a sibling Mask (see BindMaskGraphic); a plain
        // reference compare keeps the wiring off the per-frame path
        UIShapeRenderer _maskBound;
        // scratch for the component scans below - these run off the per-frame path, but the
        // non-alloc overloads cost nothing extra and the platform rule is blanket
        static readonly List<UIShapeRenderer> s_selfRenderers = new List<UIShapeRenderer>();
        static readonly List<Graphic> s_graphicScratch = new List<Graphic>();

        /// <summary>
        /// The user's own Graphic on this object (typically an Image behind the effects), whose
        /// visibility the effect quads mirror.
        /// </summary>
        /// <remarks>
        /// It must never resolve to one of OUR renderers, and a plain GetComponent&lt;Graphic&gt; can:
        /// Simple masking hosts the Fill on this very GameObject. Taking that as the target makes
        /// `visible` self-referential - it then reads the fill's own enabled flag, so a single frame
        /// with the fill disabled (a parked mask fill, a slot rebuild, Scene Visibility) latches every
        /// slot off permanently, since nothing can ever re-enable it again.
        /// </remarks>
        Graphic ResolveTargetGraphic()
        {
            GetComponents(s_graphicScratch);
            Graphic found = null;
            for (int i = 0; i < s_graphicScratch.Count; i++)
                if (!(s_graphicScratch[i] is UIShapeRenderer))
                {
                    found = s_graphicScratch[i];
                    break;
                }
            s_graphicScratch.Clear();
            return found;
        }

        // soft mask: the clip shape and the materials carrying it are owned per mask by a
        // SoftClipContext, so any number of soft masks can be active at once. Publishing them as
        // global shader uniforms instead lets the last mask to publish clip the whole scene.
        public const string SoftClipShaderName = "UI Shapes/SoftClipImage";
        public const string SoftClipTMPShaderName = "UI Shapes/SoftClipTMP";
        public const string BackgroundBlurShaderName = "UI Shapes/BackgroundBlur";
        public const string BackgroundBlurURPShaderName = "UI Shapes/BackgroundBlurURP";
        public const string TextureFieldShaderName = "UI Shapes/Field";

        // this mask's own clip state, created on demand while maskingMode is Soft
        SoftClipContext _clipOwned;
        // the nearest soft mask ABOVE us, whose materials our quads render with (null = unmasked, and
        // then the renderers use the process-wide static tables and batch exactly as they always did)
        SoftClipContext _clipAbove;
        UIShape _clipAboveMask;     // the shape _clipAbove belongs to, for change detection
        bool _clipAboveResolved;    // false forces a parent-chain walk on the next frame

        internal SoftClipContext ClipContext => _clipAbove;

        SoftClipContext OwnedClipContext => _clipOwned ?? (_clipOwned = new SoftClipContext());

        struct SoftClipTarget
        {
            internal MaskableGraphic graphic;
            internal Material originalMaterial;
            internal bool originalMaskable;
        }
        readonly List<SoftClipTarget> _softClipTargets = new List<SoftClipTarget>();
        static readonly List<Image> s_imageScratch = new List<Image>(); // reused scan buffer, keeps the per-frame path allocation-free
        static readonly List<RawImage> s_rawImageScratch = new List<RawImage>(); // RawImage is a sibling of Image, scanned separately
        static readonly List<UIShape> s_shapeScratch = new List<UIShape>(); // descendant shapes, for clip-cache invalidation
        readonly Vector3[] _worldCorners = new Vector3[4];
        int _softClipChildCount = -1;
        int _softClipRawCount = -1;
        bool _softClipped;     // this element sits under a soft mask; baked into the uv2.x code
        bool _wasSoftMasking;  // last frame's maskingMode == Soft, to catch the transition
        Canvas _pixelCanvas;   // cached for PixelSizeUnits; cleared when we are reparented
        Canvas _pixelRootCanvas;
        float _pixelUnits = 1f;
        int _pixelUnitsFrame = -1;

    #if UISHAPES_TMP
        // TMP adoption, compiled only when a TMP package is present (UISHAPES_TMP via asmdef
        // versionDefines: com.unity.textmeshpro, or com.unity.ugui 2.x). Clipping is injected
        // through IMaterialModifier - the text's serialized material is never touched, so the
        // user's material preset survives scene saves, play mode and prefab workflows.
        struct SoftClipTMPTarget
        {
            internal TMPro.TextMeshProUGUI text;
            internal SoftClipTMPModifier modifier;
            internal bool originalMaskable;
        }
        readonly List<SoftClipTMPTarget> _softClipTMPTargets = new List<SoftClipTMPTarget>();
        static readonly List<TMPro.TextMeshProUGUI> s_tmpScratch = new List<TMPro.TextMeshProUGUI>();
        int _softClipTMPCount = -1;

        // the modifier component itself lives in SoftClipTMPModifier.cs (top-level class so it
        // survives editor duplication - see the note there)

        // called by SoftClipTMPModifier to tell an adopted modifier from a stale duplicate
        internal bool TracksTMPModifier(SoftClipTMPModifier modifier)
        {
            for (int i = 0; i < _softClipTMPTargets.Count; i++)
                if (ReferenceEquals(_softClipTMPTargets[i].modifier, modifier)) return true;
            return false;
        }
    #endif

        // transition runtime
        bool _pointerInside;
        bool _pointerDown;
        bool _hasSelection;
        bool _hasState;
        VisualState _state;
        bool _stateOn; // committed Toggle.isOn, coherent with _state (never read live in compose)
        // cached derivations of selectableButton, refreshed only when the reference changes (alloc-free):
        // _toggle = it as a Toggle; _primary = the UIShape on its GameObject when that's a DIFFERENT
        // shape (this shape is then a "secondary" that follows _primary's interaction state).
        Toggle _toggle;
        UIShape _primary;
        // Resolved on the first state sound and kept. Re-resolves on its own when the component is
        // removed, because a destroyed reference compares equal to null.
        AudioSource _audioSource;
        bool _audioSourceWarned;
        // Set while the shape is moving off Pressed, which is what Skip After Press tests.
        bool _afterPress;
        Selectable _toggleSource;
        // The Selectable this shape is registered under in s_sharedGroups, or null when it belongs to
        // no group. See ShouldShareGroup for what a shared group is.
        Selectable _groupKey;
        // Shapes that share ONE Selectable living on a plain object (no primary UIShape to mirror),
        // grouped by that Selectable. Members cannot see each other's pointer, so they pool it here.
        static readonly Dictionary<Selectable, List<UIShape>> s_sharedGroups =
            new Dictionary<Selectable, List<UIShape>>();

        // Rendering reads _output only. It is (re)composed from the live fields each dirty frame, so
        // the Animator can drive the serialized fields freely and its values always reach the shader.
        //   _output   = what the renderers draw: authored/animated base ⊕ active-state overrides (⊕ blend)
        //   _baseScratch = the authored/animated base captured fresh from the fields
        //   _target   = the fully composed active look (the blend destination)
        //   _stateScratch/_onScratch = intermediates for the checked On-column stack
        //   _from     = snapshot of _output when a transition began (the blend source)
        readonly UIShapeStyle _output = new UIShapeStyle();
        readonly UIShapeStyle _baseScratch = new UIShapeStyle();
        readonly UIShapeStyle _target = new UIShapeStyle();
        readonly UIShapeStyle _stateScratch = new UIShapeStyle();
        readonly UIShapeStyle _onScratch = new UIShapeStyle(); // 2nd intermediate for the On-column stack
        readonly UIShapeStyle _from = new UIShapeStyle();
        // _elapsed is the fade's own clock, 0 to 1. _t is that clock eased and held inside 0 to 1,
        // which is what every blend reads. _tOver is the same eased value UNCLAMPED, and only the
        // per-state transform takes it, so Back, Elastic and Bounce can carry the shape past its
        // target while colors, radii, widths and opacities stay in their own range.
        float _elapsed;
        float _t;
        float _tOver;
        bool _animating;
        // The destination state's transition settings, read once when the fade starts and held for
        // its whole run: a state describes how it is ENTERED, so a fade must not pick up the settings
        // of a state that has since been left, or of a later edit.
        float _fadeDuration;
        EasingMethod _fadeMethod;
        int _fadeStrength;

#if UNITY_EDITOR
        // Editor state-preview only: the previewed state's composed look is layered onto _output
        // WITHOUT ever writing the serialized base fields. Writing the preview into the fields and
        // restoring it afterwards is not safe - entering play mode snapshots the scene before the
        // inspector gets a chance to restore, which permanently captured the previewed state as the
        // base; on a prefab instance an object-reference write additionally sticks as an override.
        [System.NonSerialized] UIShapeStyle _editorPreviewStyle;
        [System.NonSerialized] bool _editorPreviewActive;
        // Which state tab is previewed, in the inspector's slot map. Text Transitions are authored per
        // label rather than in the style, so the preview has to carry the slot as well as the style.
        [System.NonSerialized] int _editorPreviewSlot = -1;

        /// <summary>Editor-only: used by the inspector to preview a button state without touching any
        /// serialized field. Pass active: false to end the preview. Not part of the runtime API.</summary>
        internal void SetEditorPreviewStyle(UIShapeStyle style, bool active, int slot = -1)
        {
            _editorPreviewStyle = style;
            _editorPreviewActive = active && style != null;
            _editorPreviewSlot = _editorPreviewActive ? slot : -1;
            _dirty = true;
            // A previewed state can move the Rect Transform, which - unlike every other previewed
            // value - IS serialized scene data. Hand it back IMMEDIATELY when the preview ends rather
            // than waiting for the next canvas pass: the inspector also ends the preview from scene
            // save, prefab save, assembly reload and play-mode enter, where "next frame" is too late.
            // The labels' font style, size, spacing and margins are serialized for the same reason.
            if (!_editorPreviewActive) { ReleaseStateTransform(); ReleaseTexts(); }
        }

        // ---------- editor preview across a whole control ----------
        //
        // A control built from the menu is several shapes on one Selectable, and at runtime they react
        // together. The inspector previews a state on the whole control the same way: the shape it is
        // pointed at drives every peer, and each peer composes its OWN look through ComposeStateInto,
        // which is the chain play mode uses. Nothing here composes a second time anywhere else.

        // The style this shape composes a preview into. Owned per shape, because SetEditorPreviewStyle
        // keeps the reference and reads it at render time: one shared scratch cannot serve several.
        [System.NonSerialized] UIShapeStyle _previewOwned;
        [System.NonSerialized] UIShapeStyle _previewFromScratch;
        [System.NonSerialized] UIShapeStyle _previewToScratch;
        // Peers resolved from the Selectable, and the ones actually pushed to. Clearing walks the
        // second list, so a peer that has since left the set is still handed back.
        [System.NonSerialized] List<UIShape> _previewPeers;
        [System.NonSerialized] List<UIShape> _previewPushed;
        [System.NonSerialized] Selectable _previewPeerKey;

        /// <summary>Previews one state tab on this shape and every shape sharing its Selectable.</summary>
        internal void SetEditorPreviewSlot(int slot)
        {
            foreach (UIShape peer in PreviewPeers())
            {
                if (!peer.PreviewTakesSlot(slot)) { peer.SetEditorPreviewStyle(null, false); continue; }
                SlotToState(slot, out VisualState state, out bool isOn);
                peer.ComposeStateInto(state, isOn, peer.PreviewStyle());
                peer.SetEditorPreviewStyle(peer._previewOwned, true, slot);
                Pushed(peer);
            }
        }

        /// <summary>
        /// Previews a transition part way through, on the whole control. Each shape blends its own two
        /// looks, so a sub-part with its own state colours crosses between its own values.
        /// </summary>
        internal void SetEditorPreviewBlend(int fromSlot, int toSlot, float t, float tOver)
        {
            foreach (UIShape peer in PreviewPeers())
            {
                bool takesFrom = peer.PreviewTakesSlot(fromSlot);
                bool takesTo = peer.PreviewTakesSlot(toSlot);
                if (!takesFrom && !takesTo) { peer.SetEditorPreviewStyle(null, false); continue; }

                // a peer that only reacts to one end of the transition simply rests at the other end,
                // which is its base look, so it blends between that and the state it does take
                peer._previewFromScratch ??= new UIShapeStyle();
                peer._previewToScratch ??= new UIShapeStyle();
                SlotToState(takesFrom ? fromSlot : 0, out VisualState fromState, out bool fromOn);
                SlotToState(takesTo ? toSlot : 0, out VisualState toState, out bool toOn);
                peer.ComposeStateInto(fromState, fromOn, peer._previewFromScratch);
                peer.ComposeStateInto(toState, toOn, peer._previewToScratch);
                UIShapeStyle.ApplyBlend(peer._previewFromScratch, peer._previewToScratch, t, tOver,
                    peer.PreviewStyle());
                peer.SetEditorPreviewStyle(peer._previewOwned, true, takesTo ? toSlot : 0);
                Pushed(peer);
            }
        }

        /// <summary>Ends the preview on every shape this one drove, and forgets them.</summary>
        internal void ClearEditorPreview()
        {
            if (_previewPushed == null) return;
            for (int i = 0; i < _previewPushed.Count; i++)
            {
                UIShape peer = _previewPushed[i];
                if (peer != null) peer.SetEditorPreviewStyle(null, false);
            }
            _previewPushed.Clear();
        }

        /// <summary>
        /// The transition settings a state tab would fade in with, resolved through the same override
        /// chain the shape itself uses. The player latches these when it starts, so an edit part way
        /// through cannot change a fade that is already running.
        /// </summary>
        internal void EditorSlotTiming(int slot, out float duration, out EasingMethod method,
            out int strength)
        {
            _previewToScratch ??= new UIShapeStyle();
            SlotToState(slot, out VisualState state, out bool isOn);
            ComposeStateInto(state, isOn, _previewToScratch);
            duration = _previewToScratch.transitionDuration;
            method = _previewToScratch.easingMethod;
            strength = _previewToScratch.easingStrength;
        }

        /// <summary>Marks the peer set stale, e.g. after the hierarchy under the control changed.</summary>
        internal void InvalidateEditorPreviewPeers() => _previewPeerKey = null;

        UIShapeStyle PreviewStyle() => _previewOwned ??= new UIShapeStyle();

        void Pushed(UIShape peer)
        {
            _previewPushed ??= new List<UIShape>();
            if (!_previewPushed.Contains(peer)) _previewPushed.Add(peer);
        }

        /// <summary>The inverse of CurrentTextSlot: the inspector's slot map back to a state.</summary>
        static void SlotToState(int slot, out VisualState state, out bool isOn)
        {
            state = StateOf(slot);
            isOn = slot >= OnNormalSlot;
        }

        /// <summary>
        /// Whether this shape would really be in the given state when the control is. Disabled and the
        /// checked column reach every shape on the Selectable, because interactable and isOn are
        /// properties of the control itself. Highlighted, Pressed and Selected only reach the shapes
        /// that mirror the whole control: a secondary set to On hit-tests its own area instead.
        /// </summary>
        bool PreviewTakesSlot(int slot)
        {
            SlotToState(slot, out VisualState state, out bool _);
            if (state == VisualState.Normal || state == VisualState.Disabled) return true;
            ResolveSelectable();
            return _primary == null || raycastMode == RaycastMode.Follow;
        }

        /// <summary>
        /// Every shape driven by this shape's Selectable, this one included. Searched from the
        /// Selectable downward rather than from here, so selecting a sub-part previews the whole
        /// control. Cached: the transition player asks once a frame and the search allocates.
        /// </summary>
        /// <remarks>
        /// A shape pointing at a Selectable outside its own hierarchy is not found. Reaching those
        /// means scanning the scene, which is too slow to repeat while the player animates.
        /// </remarks>
        List<UIShape> PreviewPeers()
        {
            _previewPeers ??= new List<UIShape>();
            bool stale = !ReferenceEquals(_previewPeerKey, selectableButton) || _previewPeers.Count == 0;
            for (int i = 0; !stale && i < _previewPeers.Count; i++)
                if (_previewPeers[i] == null) stale = true;
            if (!stale) return _previewPeers;

            _previewPeerKey = selectableButton;
            _previewPeers.Clear();
            if (selectableButton == null) { _previewPeers.Add(this); return _previewPeers; }

            selectableButton.GetComponentsInChildren(true, _previewPeers);
            for (int i = _previewPeers.Count - 1; i >= 0; i--)
                if (_previewPeers[i].selectableButton != selectableButton) _previewPeers.RemoveAt(i);
            if (!_previewPeers.Contains(this)) _previewPeers.Add(this);
            return _previewPeers;
        }
#endif

        public VisualState CurrentState => _state;

        void OnEnable()
        {
            _targetGraphic = ResolveTargetGraphic();
            TryGetComponent(out _ownGroup);
            Canvas.willRenderCanvases += OnWillRenderCanvases;
            _dirty = true;
            _pointerInside = false;
            _pointerDown = false;
            _hasSelection = false;
            _hasState = false;
            _afterPress = false;
            if (Application.isPlaying && selectableButton != null) EvaluateState();
    #if UNITY_EDITOR
            // A domain reload clears _renderers while the DontSave renderer objects survive it. The
            // render loop below re-adopts the orphans of ENABLED slots, but a slot that is off has
            // nothing to re-adopt it - its orphan then keeps drawing forever, unowned. Claim every
            // orphan here so the loop can destroy the ones whose slot is disabled. Edit mode only:
            // the objects never survive into a player or a play-mode reload.
            if (!Application.isPlaying)
                for (int i = 0; i < SlotCount; i++)
                    if (_renderers[i] == null) _renderers[i] = FindOrphanedRenderer((EffectSlot)i);
    #endif
            // after the claim above, so a fill this mode still wants is never mistaken for a stray
            DiscardStrayMaskFill();
            RefreshTextTargets(); // labels can have come and gone while we were disabled

            // Build the distance field HERE rather than waiting for the first canvas pass, so a
            // shape whose effects follow a sprite never spends a frame drawing the wrong
            // silhouette. Acquire only registers the work and Pump renders it, so both are needed:
            // Update's own Pump has already run for a shape switched on from a coroutine or from
            // another script's Update, and has not run at all for one enabled during scene load.
            //
            // Pump blits, and must never do that while a canvas pass is running, so it is skipped
            // if this enable came from inside one. A source too large to finish in one step still
            // spreads its halving chain over frames.
            //
            // textureFollow is a component field, never a style one, so no state, style asset or
            // Animator clip can raise it after the compose: the guard is exact, and every other
            // shape skips a compose whose result nothing would read.
            if (Application.isPlaying && textureFollow)
            {
                ComposeOutput();   // UpdateShapeField reads _output; _dirty stays set for the pass
                UpdateShapeField();
                UIShapeFieldCache.Pump();   // the cache drops this itself if a render is running
            }
        }

        void OnDisable()
        {
            Canvas.willRenderCanvases -= OnWillRenderCanvases;
            LeaveSharedGroup();
            _animating = false;
            ReleaseStateTransform(); // hand the Rect Transform back if a state was moving the shape
            ReleaseTexts();          // and every claimed label its own font style and colours
            for (int i = 0; i < SlotCount; i++) DestroySlot(i);

            RestoreSoftClipTargets();
    #if UISHAPES_TMP
            RestoreSoftClipTMPTargets();
    #endif
    #if UISHAPES_HDRP
            UIShapesBackgroundBlurCustomPass.Unregister(this);
    #endif
    #if UISHAPES_URP
            UIShapesBackgroundBlurFeature.Unregister(this);
    #endif
            // after the restores above, so adopted children hold their own materials again before
            // ours are destroyed
            ReleaseOwnedClipContext();
            ReleaseShapeField();
            _clipAboveResolved = false; // re-resolve the mask above us when we come back
        }

        void FindMissingShaders()
        {
            if (effectShader == null) effectShader = Shader.Find(UIShapeRenderer.ShaderName);
            if (softClipShader == null) softClipShader = Shader.Find(SoftClipShaderName);
            if (softClipTMPShader == null) softClipTMPShader = Shader.Find(SoftClipTMPShaderName);
            if (backgroundBlurShader == null) backgroundBlurShader = Shader.Find(BackgroundBlurShaderName);
            if (backgroundBlurUrpShader == null)
                backgroundBlurUrpShader = Shader.Find(BackgroundBlurURPShaderName);
            if (textureFieldShader == null) textureFieldShader = Shader.Find(TextureFieldShaderName);
        }

        void OnValidate()
        {
            FindMissingShaders();
            _dirty = true; // _output is recomposed from the fields on the next render
            InvalidateTextTargets(); // a label entry or one of its state checkboxes may have changed
    #if UNITY_EDITOR
            // In edit / prefab mode an inspector change doesn't reliably trigger a canvas render, so the
            // renderer sync (host swaps for fill-as-mask, mask notify) can lag until the stage is
            // re-entered. Run it deterministically on the next editor tick and force a repaint.
            if (!Application.isPlaying) UnityEditor.EditorApplication.delayCall += EditorSyncNow;
    #endif
        }

    #if UNITY_EDITOR
        /// <summary>Editor-only: recompose the renderers and repaint immediately. Also called by the
        /// inspector when ending a state preview - unlike editing a value, unticking Preview changes no
        /// serialized field, so nothing else drives OnValidate and the Scene View would otherwise stay
        /// stale until the next mouse-over. Not part of the runtime API.</summary>
        internal void EditorSyncNow()
        {
            if (this == null || Application.isPlaying || !isActiveAndEnabled) return;
            // Force the push even when _output is already composed: an editor-driven canvas pass can
            // consume _dirty (recomposing correctly) at a point where the graphic rebuild it registers
            // is never flushed - edit mode has no next frame to catch it. The inspector then shows the
            // new values while the Scene View keeps the old mesh, per slot, until something else
            // dirties that quad. Re-running Apply is cheap and idempotent.
            _dirty = true;
            OnWillRenderCanvases(); // recompose, re-host, push params AND flush the rebuild (below)
            UnityEditor.SceneView.RepaintAll();
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate(); // repaint game view / prefab stage
        }

    #endif

        /// <summary>
        /// Turns this pass's Apply calls into finished geometry immediately.
        /// </summary>
        /// <remarks>
        /// Apply only marks the quads dirty; the rebuild is serviced by CanvasUpdateRegistry, which
        /// subscribes to Canvas.willRenderCanvases in its static constructor - i.e. AHEAD of every
        /// UIShape - so anything we dirty here is one canvas update behind.
        ///
        /// That costs a FRAME on the pass a slot is created, because the quad exists with no mesh
        /// and draws nothing: a shape was invisible for its whole first frame, which reads as a
        /// pop-in wherever the first frame of a scene is a slow one. So a creation pass flushes too,
        /// not just the editor. Only that pass - a steady-state frame dirties nothing here and the
        /// idle cost stays a null check per slot.
        ///
        /// The editor flushes unconditionally for a different reason: it only updates canvases when
        /// something asks it to repaint, so the Scene View can sit on the stale mesh indefinitely,
        /// and there is no guaranteed next update at all. Flushing there rather than only from
        /// EditorSyncNow covers the triggers that change no serialized value and so never reach
        /// OnValidate: Duplicate, Copy-Paste, an undo, a prefab revert, a drag in the hierarchy.
        /// </remarks>
        void FlushRendererRebuilds()
        {
            for (int i = 0; i < SlotCount; i++)
            {
                var r = _renderers[i];
                if (r != null && r.isActiveAndEnabled && !r.canvasRenderer.cull)
                    r.Rebuild(CanvasUpdate.PreRender); // regenerates geometry + material from _output
            }
        }

        void Reset()
        {
            FindMissingShaders();
            selectableButton = GetComponent<Selectable>();
        }

        void Update()
        {
            // Fields are rendered here, never from the canvas render callback: a blit issued inside
            // a repaint retargets the surface being drawn and tears the frame.
            UIShapeFieldCache.Pump();
            if (!Application.isPlaying || selectableButton == null) return;
            EvaluateState(); // catches interactable / CanvasGroup changes without extra events
            if (_animating) StepTransition();
        }

        // Called by Unity right after the animation system writes animated fields to this component.
        // Marking dirty is what lets Animator clips actually reach the shader (fields alone don't).
        void OnDidApplyAnimationProperties()
        {
            _dirty = true;
        }

        /// <summary>
        /// A resize changes the params, so the renderers have to be re-applied, not just re-meshed.
        /// </summary>
        /// <remarks>
        /// The hidden quads stretch with this rect, so Unity already marks their VERTICES dirty and
        /// they rebuild from fresh params. Their MATERIAL does not: the shader variant, the keywords
        /// and the bound main texture are only ever chosen in UIShapeRenderer.Apply, which runs on
        /// this flag. Nothing in Apply used to depend on the size, which is why a plain shape never
        /// needed this; a shape whose effects follow its texture binds a distance field whose size
        /// and mapping BOTH follow the rect, so a resize left the quads meshed for one silhouette
        /// and bound to another.
        /// </remarks>
        void OnRectTransformDimensionsChange()
        {
            _dirty = true;
        }

        /// <summary>Call after changing settings from code so they get pushed to the shader.</summary>
        public void SetDirty()
        {
            _dirty = true;
        }

        internal UIShapeStyle GetStyle(VisualState state)
        {
            switch (state)
            {
                case VisualState.Highlighted: return highlighted;
                case VisualState.Pressed: return pressed;
                case VisualState.Selected: return selected;
                case VisualState.Disabled: return disabled;
                default: return NormalStyle;
            }
        }

        /// <summary>The checked (Toggle isOn) column's override block for a state; Normal = On/Normal.</summary>
        internal UIShapeStyle GetOnStyle(VisualState state)
        {
            switch (state)
            {
                case VisualState.Highlighted: return onHighlighted;
                case VisualState.Pressed: return onPressed;
                case VisualState.Selected: return onSelected;
                case VisualState.Disabled: return onDisabled;
                default: return on;
            }
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        /// <summary>
        /// Repairs data written before the per-state transform fields existed. Such data reads
        /// transformScale as (0,0), which composes to a zero scale and makes the shape vanish; the
        /// version bit tells the two apart (it defaults true on a fresh object, and is absent - so
        /// false - in older YAML). Runs on a serialization thread, so it touches nothing but fields.
        /// </summary>
        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            if (!transformFieldsInit)
            {
                transformOffset = Vector2.zero;
                transformRotation = 0f;
                transformScale = Vector2.one;
                transformFieldsInit = true;
            }
            highlighted?.RepairTransformFields(); pressed?.RepairTransformFields();
            selected?.RepairTransformFields();    disabled?.RepairTransformFields();
            on?.RepairTransformFields();          onHighlighted?.RepairTransformFields();
            onPressed?.RepairTransformFields();   onSelected?.RepairTransformFields();
            onDisabled?.RepairTransformFields();
        }

        // reads the composed output, so a state override (or a fade) can enable/disable a slot
        internal bool IsSlotEnabled(EffectSlot slot)
        {
            switch (slot)
            {
                case EffectSlot.DropShadow: return _output.dropShadow;
                case EffectSlot.Glow: return _output.glow;
                case EffectSlot.BackgroundBlur:
                    if (!_output.backgroundBlur) return false;
                    // Built-in: the GrabPass shader needs no setup
                    if (GraphicsSettings.currentRenderPipeline == null) return true;
#if UISHAPES_URP
                    // URP: needs the UIShapesBackgroundBlurFeature on the renderer to publish
                    // the background capture; until then the slot stays off (instead of
                    // rendering a broken panel)
                    if (GraphicsSettings.currentRenderPipeline
                        is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)
                        return UIShapesBackgroundBlurFeature.CaptureActive;
#endif
#if UISHAPES_HDRP
                    // HDRP: the capture volume is created automatically (see
                    // UIShapesBackgroundBlurCustomPass), so no setup gate is needed
                    if (GraphicsSettings.currentRenderPipeline
                        is UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset)
                        return true;
#endif
                    return false; // unknown SRP: stay hidden rather than render broken
                case EffectSlot.MaskShape: return maskingMode == MaskingMode.Simple;
                case EffectSlot.Fill:
                    // The stencil quad is invisible whatever this flag says, and it is a separate
                    // quad from the fill, so honour the flag here.
                    if (maskingMode == MaskingMode.Simple && !ShowsMaskGraphic()) return false;
                    return _output.fill;
                // Only exists while the fill has swallowed the inner shadow: the merged quad is a
                // ring, and this fills the hole it leaves. Both quads take that hole from one
                // TryComputeHole on identical inputs, so they can never disagree about where it is.
                case EffectSlot.FillCore: return IsInnerShadowMerged(_output);
                case EffectSlot.Texture: return _output.texture;
                case EffectSlot.HitTest:
                    // Last resort only: a clickable shape with NOTHING enabled (every module off, or
                    // only ones that appear on hover) has no quad to carry the pointer test. Any other
                    // shape hands the job to a quad it was drawing anyway - see RaycastHostSlot.
                    return ResolveRaycast() && RaycastHostSlot() == EffectSlot.HitTest;
                case EffectSlot.BevelShadow: return _output.bevel;
                case EffectSlot.BevelHighlight: return _output.bevel;
                // no quad of its own once the fill draws it (see IsInnerShadowMerged)
                case EffectSlot.InnerShadow: return _output.innerShadow && !IsInnerShadowMerged(_output);
                case EffectSlot.Outline: return _output.outline;
                default: return false;
            }
        }

        internal static bool RendersBehind(EffectSlot slot) => slot <= EffectSlot.Glow;

        /// <summary>Every slot, back to front. This - not the enum's values - is the render order.</summary>
        /// <remarks>
        /// The two were the same thing until FillCore, which had to be APPENDED to the enum rather
        /// than slotted in beside Fill: the slot index is serialized on the hidden DontSave
        /// renderers, and those survive a domain reload, so renumbering strands the quads of every
        /// scene that is already open (see EffectSlot). Anything ordered by draw order walks this.
        /// </remarks>
        internal static readonly EffectSlot[] DrawOrder =
        {
            EffectSlot.DropShadow, EffectSlot.Glow,        // behind the element (hosted as siblings)
            EffectSlot.BackgroundBlur,
            EffectSlot.FillCore, EffectSlot.Fill,          // the two halves of a merged fill
            EffectSlot.Texture,
            EffectSlot.BevelShadow, EffectSlot.BevelHighlight,
            EffectSlot.InnerShadow, EffectSlot.Outline,
            EffectSlot.MaskShape, EffectSlot.HitTest       // draw nothing; order is immaterial
        };

        // "no quad carries the raycast" - a fill-less decorative shape. Never equals a real slot, so
        // the two places that compare against the host simply find no match.
        const EffectSlot NoRaycastHost = (EffectSlot)(-1);

        /// <summary>
        /// The one slot whose quad carries <c>raycastTarget</c>: Fill when it is drawn, otherwise the
        /// first enabled effect on top of the element (or <see cref="EffectSlot.HitTest"/>) for a shape
        /// that drives a Selectable, and nothing at all for one that does not.
        /// </summary>
        /// <remarks>
        /// Fill is not a required module - a Texture-only shape, a bare outline or inner shadow, and a
        /// Simple mask told not to show its graphic all have to catch pointers, and Fill's quad is
        /// not there to do it. Any on-top quad can do
        /// the job: they all share the shape's rect, they all forward the pointer test to
        /// IsRaycastLocationValid, and they are all CHILDREN of the shape, so the event bubbles up to
        /// its Selectable. Behind-slots (drop shadow, glow) are hosted as SIBLINGS, so a hit on one
        /// would never reach the Selectable - they can never host. MaskShape is skipped as well: it is
        /// a Unity Mask's stencil graphic, which comes with a rect-clipping raycast filter of its own.
        ///
        /// Reusing a quad the shape already draws is what keeps this free: no extra GameObject, no
        /// extra vertices, and - because an added quad would sit between two shapes' same-material
        /// quads - no extra draw calls from a broken batch.
        ///
        /// WHICH EFFECTS MAKE A SHAPE A POINTER BLOCKER IS A DELIBERATE RULE, NOT AN ACCIDENT.
        /// An effect hosts on its own only if it PAINTS THE SHAPE'S INTERIOR - Fill, Texture and
        /// Background Blur. That matches UGUI: an Image blocks clicks wherever it is drawn, with no
        /// interaction wiring, which is exactly what a darkened popup backdrop relies on. Outline,
        /// Inner Shadow and Bevel only draw near the EDGES, so letting them host would turn every
        /// decorative frame into a click blocker over its whole rect - hit-testing is the shape's
        /// area, not the stroke it happens to draw. That is not theoretical: an outline-only
        /// 2000x1500 frame drawn over a window ate every button under it, and since raycastTarget
        /// defaults to ON, real scenes are full of such frames, borders and highlights.
        ///
        /// The Selectable clause is the other half: a CONTROL has to be clickable everywhere it is
        /// shown, even when its look is only an outline, only an inner shadow, or appears on hover.
        /// Wiring a Selectable is the user saying "this shape is the control", so an edge-only effect
        /// (or no effect at all - see EffectSlot.HitTest) may host for it.
        /// </remarks>
        EffectSlot RaycastHostSlot()
        {
            // The interior effects, Fill first: it is the common case, and unlike Background Blur -
            // whose slot only goes live once URP publishes a capture - it never appears or disappears
            // mid-session, so the host does not move about under a shape that draws both.
            if (IsSlotEnabled(EffectSlot.Fill)) return EffectSlot.Fill;
            if (IsSlotEnabled(EffectSlot.Texture)) return EffectSlot.Texture;
            if (IsSlotEnabled(EffectSlot.BackgroundBlur)) return EffectSlot.BackgroundBlur;

            // Nothing paints the interior: only a control falls back to an edge-only quad.
            if (selectableButton == null) return NoRaycastHost;
            foreach (var slot in DrawOrder)
            {
                // FillCore is never reached: it only exists while Fill does, which returned above
                if (RendersBehind(slot) || slot == EffectSlot.MaskShape || slot == EffectSlot.HitTest)
                    continue;
                if (IsSlotEnabled(slot)) return slot;
            }
            return EffectSlot.HitTest;
        }

        // A Mask's showMaskGraphic, defaulting to true when there is no Mask yet (the slot is created
        // at render time, which can be long before the user adds the component).
        bool ShowsMaskGraphic()
        {
            var mask = GetComponent<Mask>();
            return mask == null || mask.showMaskGraphic;
        }

        /// <summary>Effective per-corner radii (top-left, top-right, bottom-right, bottom-left) for a rect size.</summary>
        internal Vector4 GetCornerRadii(Vector2 size)
        {
            // Sharp is a plain rectangle: radius 0 everywhere, whatever the border mode says.
            // This single early-out is what makes Sharp work across every consumer - fill,
            // effects, soft clip, raycast filter and the texture panel all read radii here.
            if (_output.cornerStyle == CornerStyle.Sharp) return Vector4.zero;
            if (_output.borderMode == BorderMode.Round)
            {
                float r = Mathf.Min(size.x, size.y) * 0.5f;
                return new Vector4(r, r, r, r);
            }

            Vector4 radii = _output.borderMode == BorderMode.Free
                ? new Vector4(_output.cornerRadiusTopLeft, _output.cornerRadiusTopRight,
                    _output.cornerRadiusBottomRight, _output.cornerRadiusBottomLeft)
                : new Vector4(_output.cornerRadius, _output.cornerRadius,
                    _output.cornerRadius, _output.cornerRadius);

            // CSS-style constraint: scale all radii down so adjacent corners never overlap along an edge
            float scale = 1f;
            scale = Mathf.Min(scale, size.x / Mathf.Max(radii.x + radii.y, 0.0001f)); // top edge
            scale = Mathf.Min(scale, size.x / Mathf.Max(radii.w + radii.z, 0.0001f)); // bottom edge
            scale = Mathf.Min(scale, size.y / Mathf.Max(radii.x + radii.w, 0.0001f)); // left edge
            scale = Mathf.Min(scale, size.y / Mathf.Max(radii.y + radii.z, 0.0001f)); // right edge
            return scale < 1f ? radii * scale : radii;
        }

        /// <summary>One screen pixel, expressed in this shape's own design units.</summary>
        /// <remarks>
        /// The fragment shader gets this exactly, from uv0's screen derivatives. On the CPU it is a
        /// reconstruction: scaleFactor converts canvas units to pixels, and the shape's own scale
        /// relative to the root canvas covers any nested scaling. Exact for Screen Space - Overlay
        /// and Camera, which is where the value is used; a World Space canvas has no fixed pixel
        /// size at all, and a rotated or non-uniformly scaled shape is approximated by its x axis.
        /// Nothing breaks if the estimate is off - the value only decides how far the fill's edge
        /// hides underneath the stroke, and both ends of that are covered (see EdgeNudgeUnits).
        /// </remarks>
        float PixelSizeUnits()
        {
            // Memoized per frame: up to three slots ask for this on the same rebuild, and each answer
            // costs two lossyScale decompositions. A value one frame stale can only ever change how
            // far the fill's edge hides under the stroke, by a fraction of a pixel.
            if (_pixelUnitsFrame == Time.frameCount) return _pixelUnits;
            _pixelUnitsFrame = Time.frameCount;
            _pixelUnits = ComputePixelSizeUnits();
            return _pixelUnits;
        }

        float ComputePixelSizeUnits()
        {
            if (_pixelCanvas == null)
            {
                _pixelCanvas = GetComponentInParent<Canvas>();
                _pixelRootCanvas = null;   // the root is resolved from it, so it re-resolves too
            }
            if (_pixelCanvas == null) return 1f;
            Canvas root = ResolveRootCanvas();
            float rootScale = Mathf.Abs(root.transform.lossyScale.x);
            float ownScale = Mathf.Abs(transform.lossyScale.x);
            float pxPerUnit = root.scaleFactor * (rootScale > 1e-6f ? ownScale / rootScale : 1f);
            return pxPerUnit > 1e-6f ? Mathf.Clamp(1f / pxPerUnit, 0.0001f, 1000f) : 1f;
        }

        /// <summary>The OUTERMOST canvas above this shape, found by walking the parents.</summary>
        /// <remarks>
        /// Not Canvas.rootCanvas: a DISABLED nested canvas reports itself as its own root, with a
        /// scaleFactor of 1 and its own transform. The two scales in ComputePixelSizeUnits then
        /// cancel and the real canvas scale factor is lost, which reads as a much smaller pixel.
        /// Cached with _pixelCanvas, because only a reparent can change the answer.
        /// </remarks>
        Canvas ResolveRootCanvas()
        {
            if (_pixelRootCanvas != null) return _pixelRootCanvas;
            _pixelRootCanvas = _pixelCanvas;
            for (Transform t = _pixelCanvas.transform.parent; t != null; t = t.parent)
            {
                Canvas c = t.GetComponent<Canvas>();
                if (c != null) _pixelRootCanvas = c;
            }
            return _pixelRootCanvas;
        }

        /// <summary>
        /// How far the Fill and Texture quads move their edge so it stops sharing the outline's
        /// anti-aliased edge: outward under an Outside stroke, inward under an Inside one, and 0
        /// whenever the stroke would not cover the move.
        /// </summary>
        /// <remarks>
        /// Two independently blended layers whose ramps coincide composite to about 0.75 coverage,
        /// not 1 - background bleeds through an Outside stroke, fill colour leaks past an Inside
        /// one. The separation has to be geometric (no alpha the outline could pick fixes it: the
        /// fill has already blended background into the pixel).
        ///
        /// Do NOT move the OUTLINE instead. That puts an Outside stroke a pixel inside the true
        /// silhouette and an Inside stroke a pixel outside it, so masked children, clipped on the
        /// true edge, overlap the stroke, and an Inside stroke leaves a hairline outside everything
        /// else the mask clips.
        ///
        /// Moving the FILL instead puts the shifted edge under the stroke, where it cannot be seen,
        /// and leaves the outline exactly where the user asked for it. That only holds while the
        /// stroke really does cover it, hence the gates: an opaque, crisp, normally blended stroke
        /// sitting directly on the edge (a Distance of its own already separates the two ramps, and
        /// the shader's own fallback handles everything the width gate turns away).
        ///
        /// The width gate covers the moved edge AND ITS RAMP, which is why it is not simply one
        /// pixel. The ramp reaches half a pixel past the edge it is drawn on, and a crisp silhouette
        /// carries a further quarter pixel of bias outward (see EdgeCoverageT in the shader). A
        /// stroke exactly a pixel wide therefore had its own inner boundary land on the fill's moved
        /// ramp - two half-covered layers that do not add back to 1, so the background showed
        /// through at the corners, worst on an Inside stroke.
        ///
        /// An INSIDE stroke also scales the move for skew, because a rect inset is a DESIGN-space
        /// distance and a slanted edge travels less than that perpendicular to itself. See the
        /// comment on the calculation.
        ///
        /// A shape whose effects TRACE the picture never moves: there the drawn edge is the
        /// sprite's own silhouette, and the stroke follows it, so the two ramps do not coincide and
        /// there is nothing to hide. Moving the rect would only scale the artwork, which the eye
        /// reads as the picture stepping in or out of size the moment a stroke crosses the width
        /// gate: smaller under an Inside stroke, larger under an Outside one.
        /// </remarks>
        float EdgeNudgeUnits(UIShapeStyle s)
        {
            if (FollowsTexture) return 0f;   // the stroke follows the picture, not the rect
            if (!s.outline || s.outlinePlacement == OutlinePlacement.Center) return 0f;
            if (s.outlineDistance != 0f || s.outlineSoftness > 0f) return 0f;
            if (s.outlineBlendMode != EffectBlendMode.Normal) return 0f;
            float alpha = s.outlineOpacity * s.outlineColor.a;
            if (s.outlineGradient != GradientMode.None) alpha = Mathf.Min(alpha, s.outlineColor2.a);
            if (alpha < 0.99f) return 0f;
            float px = PixelSizeUnits();
            // The move is a rect inset, a DESIGN-space distance, but what has to hide under the
            // stroke is how far the edge travels PERPENDICULAR to itself. On a slanted edge those
            // differ: an inset of d shifts an edge of tangent t by only d / sqrt(1 + t*t), so a
            // plain pixel of inset retreated half a pixel at a 60 degree slant, the fill's ramp
            // stayed inside the stroke's own outermost pixel, and the fill tinted the stroke along
            // the slanted sides and nowhere else. Scaling by sqrt(1 + t*t) makes those edges move a
            // true pixel; the un-slanted ones then move further than they need to, which is why it
            // is taken only when the stroke is wide enough to hide the whole of it.
            //
            // A plain pixel is the FLOOR, not a fallback to nothing: it is what an unskewed shape
            // needs and what this has always done, and dropping to zero would hand a narrow stroke
            // back to the shader's sink/lift, which is weaker here. So the correction can only ever
            // move the edge further under a stroke that provably covers it.
            //
            // INSIDE only. An Inside stroke shrinks the fill, so a larger move carries the corner
            // arcs further in, away from the stroke's outer boundary, and the stroke covers the lot.
            // An Outside stroke grows it, and there a larger move carries those arcs OUT past the
            // stroke's own arc - measured worse than leaving it alone, so it keeps the plain pixel.
            // the move plus the moved ramp: half a pixel of ramp and a quarter of bias past it
            if (s.outlineWidth < px * 1.75f) return 0f;
            float move = px;
            if (s.outlinePlacement == OutlinePlacement.Inside)
            {
                SkewTangents(s, out float shear, out float taper);
                taper = ClampTaper(taper, s.skewAxis);
                float slant = Mathf.Abs(shear) + Mathf.Abs(taper);
                float want = px * Mathf.Sqrt(1f + slant * slant);
                if (s.outlineWidth >= want + px * 0.75f) move = want;
            }
            return s.outlinePlacement == OutlinePlacement.Outside ? move : -move;
        }

        // reads from the composed output (_output); raycastTarget stays a component field (interaction)
        internal EffectParams GetParams(EffectSlot slot)
        {
            var s = _output;
            var p = new EffectParams
            {
                blend = EffectBlendMode.Normal,
                intensity = 1f,
                radiusScale = Vector2.one,
                softClip = _softClipped ? 1f : 0f
            };

            // shape geometry, computed up front so the Texture slot's fitting can use it too (the AABB
            // it fits against, and Aspect Fit's un-skewed panel).
            SkewTangents(s, out float skewTan, out float skewTaper);
            skewTaper = ClampTaper(skewTaper, s.skewAxis);

            switch (slot)
            {
                // Identical geometry, identical colour: the only difference is that Fill may be
                // upgraded to the merged mode 7 below (ApplyMergedInnerShadow), which turns it into
                // a ring, while FillCore always stays a plain mode-3 fill and draws that ring's
                // hole. Everything the hole is computed from - padding, edge nudge, corner radii,
                // skew - therefore has to match exactly, which is why this shares Fill's case.
                case EffectSlot.FillCore:
                case EffectSlot.Fill:
                    p.mode = 3;
                    p.color = s.fillColor;
                    p.color.a *= s.fillOpacity;
                    p.padding = 2f; // room for edge anti-aliasing
                    // hide this edge under the outline's stroke rather than making the stroke dodge
                    // it - the raycast, the mask and the soft-clip publish all keep the true rect
                    p.edgeNudge = EdgeNudgeUnits(s);
                    break;
                case EffectSlot.MaskShape:
                    // The Unity Mask's graphic: same mode-3 geometry as the fill, at the shape's TRUE
                    // size (no edge nudge - the stencil cut is what children clip against, and every
                    // other consumer measures from the same edge). It draws nothing; its material
                    // blends Zero One and alpha-clips at the 50% coverage line, which is where the
                    // stencil takes the shape's corners. Opaque white so that coverage IS the clip
                    // value - the fill's own colour and opacity have no say in where children clip.
                    p.mode = 3;
                    p.color = Color.white;
                    p.padding = 2f;
                    break;
                case EffectSlot.HitTest:
                    // The pointer target for a shape that draws nothing at all (see RaycastHostSlot).
                    // It is still real geometry rather than an empty mesh: Unity's raycaster skips a
                    // graphic the canvas has never drawn (Graphic.depth == -1). A transparent 2x2 quad
                    // at the shape's center satisfies that for free - the pointer test uses the Rect
                    // Transform and IsRaycastLocationValid, never this mesh - so an invisible hit area
                    // costs no fill, however large the shape is.
                    p.mode = 3;
                    p.color = Color.clear;
                    p.padding = 0f;
                    // the same quad override Aspect Fit uses, so this rides the existing (well-defined)
                    // path through the mesh builder and the shader instead of a special case
                    p.texturePanelOverride = true;
                    p.texturePanelHalfSize = Vector2.one;
                    break;
                case EffectSlot.Texture:
                    // Shares Fill's shader mode (3) - the same edge-AA/corner-radii/AspectFit-panel
                    // math - but its own enable, blend mode, opacity and tint. The tint multiplies the
                    // sampled texture in the fragment (like Image's Color), so the default white lets
                    // the texture's own colors show through unmodified.
                    p.mode = 3;
                    p.color = s.textureColor;
                    p.color.a *= s.textureOpacity;
                    p.blend = s.textureBlendMode;
                    // desaturates the sample before the tint multiplies in, so grayscale + a colored
                    // tint recolors the image through that hue (brown = sepia)
                    p.grayscale = s.textureGrayscale ? 1f : 0f;
                    p.padding = 2f; // room for edge anti-aliasing
                    // Optional sprite (composed, so per-state swaps apply): pack its atlas UV rect into
                    // the unused sigma/spread/offset slots; the shader remaps the shape's 0-1 UV into
                    // it and samples _MainTex (the sprite's texture, bound per-renderer). No sprite ->
                    // (0,0,1,1) + a white main texture, so an empty Texture module draws a solid white
                    // rect at Opacity - same as any other module before it's configured.
                    // textureFit reshapes that mapping (and, for Aspect Fit, the quad geometry itself)
                    // - see ComputeTextureFit.
                    SpriteUVRect(s.textureSprite, out Vector2 spriteUVMin, out Vector2 spriteUVSize,
                        out Vector2 spriteFitSize);
                    ComputeTextureFit(s, skewTan, skewTaper, spriteUVMin, spriteUVSize, spriteFitSize,
                        out Vector2 fitUVMin, out Vector2 fitUVSize, out p.texturePanelOverride,
                        out p.texturePanelHalfSize, out TextureSlices slices);
                    p.sigma = fitUVMin.x;                  // uMin
                    p.spread = fitUVMin.y;                 // vMin
                    p.offset = fitUVSize;                  // uSize, vSize
                    // Sliced draws a 9-cell grid instead of one quad and folds its own atlas rect
                    // per cell, so the values above stay at the identity for it.
                    p.textureSliced = slices.valid;
                    p.textureSliceBorder = slices.border;
                    p.textureSliceUv = slices.uv;
                    p.textureFillCenter = s.textureFillCenter;
                    // move the edge with the fill, so the two mode-3 quads keep the same silhouette.
                    // An Aspect Fit panel is a smaller, letterboxed rect that the stroke does not
                    // follow, so it keeps its own geometry.
                    if (!p.texturePanelOverride) p.edgeNudge = EdgeNudgeUnits(s);
                    break;
                case EffectSlot.DropShadow:
                    p.mode = 0;
                    p.color = s.dropShadowColor;
                    p.color.a *= s.dropShadowOpacity;
                    p.blend = s.dropShadowBlendMode;
                    p.sigma = SigmaFrom(s.dropShadowRadius);
                    p.radiusScale = AxisScale(s.dropShadowAxis);
                    p.offset = Vector2.Scale(OffsetFrom(s.dropShadowAngle, s.dropShadowDistance), p.radiusScale);
                    p.spread = s.dropShadowSpread;
                    p.intensity = s.dropShadowIntensity;
                    // drop shadows exist only outside the shape: always cut the interior, so
                    // transparent and semi-transparent fills (glass panels) don't show the
                    // shadow through them. Under an opaque fill this is invisible either way.
                    p.knockout = 1f;
                    p.padding = s.dropShadowRadius + Mathf.Max(s.dropShadowSpread, 0f) + 2f;
                    // The quad shifts with the shadow instead of padding all four sides by
                    // |distance| - fewer wasted fragments on the sides the shadow never reaches.
                    // Only while the shape has no taper: the taper path un-shears the offset
                    // (see TaperShadow), so the shadow's design-space center is not the raw
                    // offset there and the rigid shift could clip it. A plain shear is fine -
                    // the non-taper shader path centers the shadow at the raw offset in the
                    // same rect space this shift is applied in.
                    if (skewTaper == 0f)
                        p.quadOffset = p.offset;
                    else
                        p.padding += Mathf.Abs(s.dropShadowDistance);
                    // knockout always erases the interior, so the quad can skip it (see holeInset).
                    // 8 units of AA margin: the knockout saturates to exactly 1 once dBase is a
                    // pixel inside (knockBase), and a pixel is
                    // at most a few canvas units under extreme scalers.
                    p.holeInset = 8f;
                    break;
                case EffectSlot.Glow:
                    // Mode 6, not the drop shadow's 0: the glow is a distance-field falloff rather
                    // than a gaussian blur, so its corners stay parallel to the shape instead of
                    // rounding off (see UIShape.shader). Its own mode means its own shared material,
                    // so a canvas using BOTH a drop shadow and a glow costs one more draw call.
                    // Glows still batch with each other across shapes.
                    p.mode = 6;
                    p.color = s.glowColor;
                    p.color.a *= s.glowOpacity;
                    p.blend = s.glowBlendMode;
                    p.sigma = SigmaFrom(s.glowRadius);
                    p.radiusScale = AxisScale(s.glowAxis);
                    p.spread = s.glowSpread;
                    p.intensity = s.glowIntensity;
                    p.knockout = 1f; // like the drop shadow: the glow only renders outside the shape
                    p.padding = s.glowRadius + Mathf.Max(s.glowSpread, 0f) + 2f;
                    p.holeInset = 8f; // knocked-out interior, same as the drop shadow
                    break;
                case EffectSlot.BackgroundBlur:
                    p.mode = 5;                  // has its own shader; mode is informational
                    p.color = Color.white;
                    p.sigma = s.backgroundBlurRadius;      // uv2.y in the blur shader
                    p.intensity = s.backgroundBlurOpacity; // uv2.w
                    p.blurQuality = s.backgroundBlurQuality; // tap-count keyword on the per-panel material
                    p.blurFilter = s.backgroundBlurFilter;   // prefilter keyword, same material
                    p.padding = 2f;              // room for edge anti-aliasing
                    // The panel is a FILLING effect, like Fill and Texture, so it takes the same
                    // step aside from the outline's band. Without it the panel kept painting the
                    // boundary pixel the stroke was drawing on, the two half-covered layers added
                    // to more than one, and the edge read a shade wide and pale - visible on a blur
                    // shape only, because a blur panel is the one filler that can be there when
                    // Fill is off. Its own coverage already matches the fill's (BlurEdgeCoverage).
                    p.edgeNudge = EdgeNudgeUnits(s);
                    p.coverOpacity = BlurCoverOpacity(s);
                    break;
                case EffectSlot.BevelHighlight:
                case EffectSlot.BevelShadow:
                {
                    bool lit = slot == EffectSlot.BevelHighlight;
                    p.mode = 4;
                    p.color = lit ? s.bevelHighlightColor : s.bevelShadowColor;
                    p.color.a *= lit ? s.bevelHighlightOpacity : s.bevelShadowOpacity;
                    p.blend = lit ? s.bevelHighlightBlendMode : s.bevelShadowBlendMode;
                    p.sigma = s.bevelWidth;                  // band width
                    p.spread = s.bevelSoftness;              // inner-boundary softness
                    p.intensity = s.bevelDepth;              // applied by the shader's final multiply
                    // invert = light from the opposite side: the shape reads as pressed in
                    p.offset = OffsetFrom(s.bevelAngle + (s.bevelInvert ? 180f : 0f), 1f);
                    p.knockout = lit ? 1f : -1f;             // lit side, or the side away from the light
                    p.padding = 0f;                          // the band only draws inside the rect
                    break;
                }
                case EffectSlot.InnerShadow:
                    p.mode = 1;
                    p.color = s.innerShadowColor;
                    p.color.a *= s.innerShadowOpacity;
                    p.blend = s.innerShadowBlendMode;
                    p.sigma = SigmaFrom(s.innerShadowRadius);
                    p.radiusScale = AxisScale(s.innerShadowAxis);
                    p.offset = Vector2.Scale(OffsetFrom(s.innerShadowAngle, s.innerShadowDistance), p.radiusScale);
                    p.spread = s.innerShadowSpread;
                    p.intensity = s.innerShadowIntensity;
                    // the band draws inside the rect, but its mask is extended one pixel past the
                    // edge so it fully covers the fill's own anti-aliased rim (see UIShape.shader)
                    p.padding = 2f;
                    // deep inside the shape the (offset, spread-shrunk) inner rect's gaussian
                    // coverage saturates to 1, so alpha = (1 - shadow) * mask falls to exactly 0:
                    // the interior past radius (= 3 sigma) + spread + the offset's reach + margin
                    // contributes nothing and the quad can skip it. Only pays off for shapes larger
                    // than ~2x that inset - the renderer keeps a plain quad otherwise.
                    p.holeInset = s.innerShadowRadius + Mathf.Max(s.innerShadowSpread, 0f)
                        + Mathf.Max(Mathf.Abs(p.offset.x), Mathf.Abs(p.offset.y)) + 6f;
                    break;
                case EffectSlot.Outline:
                    p.mode = 2;
                    p.color = s.outlineColor;
                    p.color.a *= s.outlineOpacity;
                    p.blend = s.outlineBlendMode;
                    // outline packs width/softness/edge-offset into the sigma/spread/offset slots
                    p.sigma = s.outlineWidth;
                    p.spread = s.outlineSoftness;
                    float half = s.outlineWidth * 0.5f;
                    float placementOffset = s.outlinePlacement == OutlinePlacement.Inside ? half
                        : s.outlinePlacement == OutlinePlacement.Outside ? -half : 0f;
                    // shader shifts the band by this offset; + distance = outward (more negative offset)
                    float outlineOffset = placementOffset - s.outlineDistance;
                    // uv3.y is spare on an outline quad (it is the shadow's offset y elsewhere), so
                    // it carries the one bit the band needs: whether the fill moved its edge out of
                    // the way. When it did, the band drops the pixel of clearance it otherwise takes
                    // for itself and draws exactly where the placement says (see UIShape.shader).
                    p.offset = new Vector2(outlineOffset, EdgeNudgeUnits(s) != 0f ? 1f : 0f);
                    p.padding = Mathf.Max(half - outlineOffset + s.outlineSoftness, 0f) + 2f;
                    break;
            }
            if (slot == EffectSlot.Fill || slot == EffectSlot.FillCore) ApplyFillRamp(ref p, s);
            else ApplyGradient(ref p, slot, s);
            // Must run AFTER the ramp: whether the packed colour pair is free for the shadow's own
            // colour depends on whether that ramp turned out to be a gradient.
            if (slot == EffectSlot.Fill || slot == EffectSlot.FillCore)
                ApplyMergedInnerShadow(ref p, s, slot);

            // Exactly one quad catches pointers, whichever effect happens to be drawing it (see
            // RaycastHostSlot). Every other quad stays transparent to the pointer, so a shape is
            // never hit twice, and a slot that renders behind the element can never be the target.
            p.raycast = slot == RaycastHostSlot() && ResolveRaycast();

            // Progress is a shape-global modifier read straight from the component (like raycastTarget),
            // not from the composed style. A non-targeted slot (or progress off) gets amount 1 = untrimmed.
            p.progress = progress && SlotTakesProgress(slot) ? Mathf.Clamp01(progressAmount) : 1f;
            p.progressMethod = progressMethod;
            p.progressOrigin = progressOrigin;
            p.progressClockwise = progressClockwise;

            // shape geometry (composed, so states/animation reach it): corner style rides the shader
            // code, skew is baked into the quad vertices by the renderer. Sharp packs as Rounded -
            // the vertex code has ONE style bit, and with the radii zeroed (GetCornerRadii) the two
            // are pixel-identical, so no third encoding is needed. Squircle is carried through here
            // as itself, but it never reaches that bit either: it picks a shader VARIANT, and the
            // renderer packs the bit as Rounded for it (the closest fallback for anything reading the
            // bit positionally, like the blur shaders).
            p.cornerStyle = s.cornerStyle == CornerStyle.Octagonal ? CornerStyle.Octagonal
                : s.cornerStyle == CornerStyle.Squircle ? CornerStyle.Squircle
                : CornerStyle.Rounded;
            p.squareness = Mathf.Clamp01(s.cornerSquareness);
            p.skewAxis = s.skewAxis;
            p.skewTan = skewTan;
            p.skewTaper = skewTaper;
            p.skewCorrection = s.skew && s.skewCorrection;

            // The shear stretches distances, and the effects widen with it (the outline scales its
            // band by the same metric so the stroke keeps a uniform canvas-space thickness, the
            // gaussians get an anisotropic sigma). The padded quad is sheared too, so unless it grows
            // by the shear's largest stretch the widened band runs off the quad and gets clipped -
            // which reads as a THINNER stroke on the slanted edges, worse the steeper the slant.
            // Largest singular value of the shear: (sqrt(k^2+4)+|k|)/2.
            // A taper has no single shear matrix - the slant varies across the shape - so feed the
            // formula the steepest edge, max(|tL|,|tR|) = |mean| + |half-difference|. That over-pads
            // the shallower side, which is the safe direction (an over-padded quad only costs fill).
            float kMax = Mathf.Abs(p.skewTan) + Mathf.Abs(p.skewTaper);
            if (p.padding > 0f && kMax != 0f)
                p.padding *= 0.5f * (Mathf.Sqrt(kMax * kMax + 4f) + kMax);

            // Aspect Fit already renders an upright, correctly-proportioned panel (ComputeTextureFit
            // shrinks it to fit inside the sheared silhouette); its own quad must not be sheared again
            // on top of that, so this slot's shear/taper are zeroed only now, after they've done their
            // job above (the padding scale). The hit-test quad takes the same override and the same
            // zeroing - it is a placeholder, not a silhouette. Every other slot is untouched.
            // Nothing reads these for the RAYCAST rectangle (see UIShapeRenderer.Apply, which asks the
            // shape for its own skew), so a zeroed slot can still be the pointer target.
            if (p.texturePanelOverride)
            {
                p.skewTan = 0f;
                p.skewTaper = 0f;
            }

            // Following the picture replaces the whole silhouette, so it is applied last and it
            // overrules the geometry above. The knockout ring goes with it: the hole is cut where
            // the shape is opaque, and only the field knows where that is, so a traced quad has to
            // draw its interior.
            if (Traced(slot))
            {
                p.trace = true;
                p.traceRect = _traceRect;
                p.holeInset = 0f;
            }
            return p;
        }

        // The two slanted edges' tangents, expressed as the pair the renderer and shader want:
        // shear = their mean, taper = their half-difference. Both are 0 when skew is off.
        //
        // For a Horizontal skew the two edges are left and right; for Vertical, bottom and top.
        // Parallel is the single-shear case and MUST come out as taper exactly 0. That is what keeps
        // the quad affine, lets uv0 interpolate exactly, and keeps the upright render path
        // bit-identical.
        internal static void SkewTangents(UIShapeStyle s, out float shear, out float taper)
        {
            if (!s.skew)
            {
                shear = 0f;
                taper = 0f;
                return;
            }

            float t1 = Mathf.Tan(s.skewAngle * Mathf.Deg2Rad);
            float t2;
            switch (s.skewMode)
            {
                case SkewMode.Mirrored: t2 = -t1; break;
                case SkewMode.Custom: t2 = Mathf.Tan(s.skewAngle2 * Mathf.Deg2Rad); break;
                default: t2 = t1; break; // Parallel: both edges share the angle
            }
            shear = (t1 + t2) * 0.5f;
            taper = (t2 - t1) * 0.5f;
        }

        /// <summary>
        /// The taper's width factor at a point <paramref name="slide"/> along the slanted edges: the
        /// shape's half-width there is halfAcross * w. Floored so the shape can pinch down to a
        /// near-point but never through it.
        /// </summary>
        /// <remarks>
        /// MUST stay identical to TaperW in UIShapesCommon.cginc - the CPU
        /// shears the vertices with it and the fragment shader divides it back out, so any
        /// disagreement warps the shape.
        ///
        /// The floor exists because w = 0 is a singularity, and both of the things that happen there
        /// are visible:
        ///  - Past it w goes NEGATIVE and the quad folds through itself (the bowtie).
        ///  - Approaching it, the recovered coordinate u = uv0 / w and its screen derivatives both
        ///    blow up. They blow up at different rates, and the fill's own edge test
        ///    saturate(0.5 - d / fwidth(d)) tends to halfAlong * w - so once halfAlong * w drops
        ///    below 0.5 the whole ROW lights up at ~50% coverage. That is the pale line seen
        ///    shooting out sideways from the tip, with the outline and the shadows following it.
        /// Flooring w at max(1/halfAcross, 1/halfAlong) answers both: the tip stays about one canvas
        /// unit wide (sub-pixel at normal canvas scales) and halfAlong * w stays >= 1, which puts
        /// saturate(0.5 - 1) firmly at zero.
        /// </remarks>
        internal static float TaperW(float taper, float slide, float halfAcross, float halfAlong)
        {
            return Mathf.Max(1f + taper * slide / Mathf.Max(halfAcross, 0.0001f),
                             TaperWMin(halfAcross, halfAlong));
        }

        /// <summary>Smallest width factor the taper may reach. Identical in both shaders.</summary>
        internal static float TaperWMin(float halfAcross, float halfAlong)
        {
            return Mathf.Min(Mathf.Max(1f / Mathf.Max(halfAcross, 1f), 1f / Mathf.Max(halfAlong, 1f)), 0.5f);
        }

        /// <summary>
        /// Caps the taper so the shape narrows to exactly the floor above at its far end - as close to
        /// a triangle as it can get without the singularity.
        /// </summary>
        /// <remarks>
        /// Deliberately different from the outline's miter, which is left UNBOUNDED so a sharp corner
        /// stays sharp at any angle: an over-long miter is still the shape the user asked for, whereas
        /// a crossed-over quad is not - it is a shape nothing downstream can draw. Clamping here also
        /// keeps the angle sliders usable on any aspect ratio instead of having a jagged range that
        /// depends on the rect.
        /// </remarks>
        float ClampTaper(float taper, SkewAxis axis)
        {
            if (taper == 0f) return 0f;

            Rect r = ((RectTransform)transform).rect;
            float across = (axis == SkewAxis.Horizontal ? r.width : r.height) * 0.5f;
            float along = (axis == SkewAxis.Horizontal ? r.height : r.width) * 0.5f;
            if (along <= 0.0001f) return taper;

            float limit = (1f - TaperWMin(across, along)) * across / along;
            return Mathf.Clamp(taper, -limit, limit);
        }

        /// <summary>
        /// Hit-tests the pointer against the shape actually drawn - corner radius, octagon chamfer,
        /// slant and taper all included - instead of the upright rectangle.
        /// </summary>
        /// <remarks>
        /// UGUI reaches this through <see cref="ICanvasRaycastFilter"/>, which is implemented by
        /// <see cref="UIShapeRenderer"/> - NOT by this component - and forwarded here. That placement
        /// is load-bearing: Graphic.Raycast walks UP the parent chain collecting filters, so a filter
        /// on this component would gate every Graphic parented under the shape (child buttons, images,
        /// labels, nested shapes) as well as its own quad. With raycastTarget off it vetoed all of
        /// their clicks; with it on it still cut them against this shape's corners. The renderer has no
        /// children, so a filter there can only ever gate the quad it belongs to. The on/off decision
        /// needs no part in this test - it is already applied as the raycastTarget of the one quad that
        /// carries it (the Fill slot, or the hit-test slot standing in when there is no fill; see
        /// GetParams / UIShapeRenderer.Apply), so a disabled shape is never hit in the first place.
        ///
        /// The test runs in the SAME design space the shader draws in - undo the slant, then evaluate
        /// the same signed distance field - so the clickable area tracks the visible outline by
        /// construction rather than by a second, drifting approximation of it. Effects that reach
        /// outside the shape (drop shadow, glow) are deliberately not clickable, and neither is the
        /// anti-aliased rim: the boundary is the SDF's zero level set.
        /// </remarks>
        public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
        {
            var rt = (RectTransform)transform;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screenPoint, eventCamera,
                    out Vector2 local))
                return false;

            // The UNION of where the shape rests and where a state has moved it (see the map above).
            // A shape at rest never runs the second test, so its hit area is unchanged.
            return ContainsLocalPoint(local, rt.rect)
                || (_raycastUndoActive
                    && ContainsLocalPoint(MapCurrentToResting(local), RestingRect()));
        }

        /// <summary>
        /// The drawn-shape test itself, in the Rect Transform's local (pivot-origin) coordinates.
        /// </summary>
        /// <remarks>
        /// The rect is passed in rather than read: a state that changes the SIZE draws the resting
        /// shape at a rect the component no longer has, and the corner radii are derived from whatever
        /// rect arrives here, so the resting half of the union tests against the resting rect.
        /// </remarks>
        bool ContainsLocalPoint(Vector2 local, Rect r)
        {
            Vector2 half = r.size * 0.5f;
            if (half.x <= 0.0001f || half.y <= 0.0001f) return false;
            Vector2 p = local - r.center;

            // Undo the slant, exactly inverting what UIShapeRenderer.AddCorner applies: the drawn
            // position is u * w + shear * slide across the edges, and unchanged along them.
            SkewTangents(_output, out float shear, out float taper);
            taper = ClampTaper(taper, _output.skewAxis);
            if (shear != 0f || taper != 0f)
            {
                bool horizontal = _output.skewAxis == SkewAxis.Horizontal;
                float slide = horizontal ? p.y : p.x;
                float w = horizontal ? TaperW(taper, slide, half.x, half.y)
                                     : TaperW(taper, slide, half.y, half.x);
                if (horizontal) p.x = (p.x - shear * slide) / w;
                else            p.y = (p.y - shear * slide) / w;
            }

            Vector4 radii = GetCornerRadii(r.size);
            float rr = p.x > 0f ? (p.y > 0f ? radii.y : radii.z)
                                : (p.y > 0f ? radii.x : radii.w);
            rr = Mathf.Min(rr, Mathf.Min(half.x, half.y));

            Vector2 q = new Vector2(Mathf.Abs(p.x) - half.x + rr, Mathf.Abs(p.y) - half.y + rr);
            float d;
            if (_output.cornerStyle == CornerStyle.Octagonal)
            {
                // octagon: the two edge half-planes intersected with the 45-degree cut
                d = Mathf.Max(Mathf.Max(Mathf.Abs(p.x) - half.x, Mathf.Abs(p.y) - half.y),
                    (Mathf.Abs(p.x) + Mathf.Abs(p.y) - (half.x + half.y - rr)) * 0.70710678f);
            }
            else if (_output.cornerStyle == CornerStyle.Squircle)
            {
                // squircle: the rounded-box form with the corner's Euclidean length replaced by the
                // superellipse (Lp) norm, exactly as the shader draws it. The shader additionally
                // divides by the norm's gradient to keep band widths and anti-aliasing uniform;
                // that factor is strictly positive, so it cannot move the zero level set and this
                // test - which only needs the SIGN - can skip it.
                float n = SquircleExponent(_output.cornerSquareness);
                float mx = Mathf.Max(q.x, 0f);
                float my = Mathf.Max(q.y, 0f);
                float f = Mathf.Pow(Mathf.Pow(mx, n) + Mathf.Pow(my, n), 1f / n);
                d = Mathf.Min(Mathf.Max(q.x, q.y), 0f) + f - rr;
            }
            else
            {
                d = Mathf.Min(Mathf.Max(q.x, q.y), 0f)
                  + new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude - rr;
            }
            return d <= 0f;
        }

        // bevel's two slots share the one Bevel flag; background blur is never a progress target
        bool SlotTakesProgress(EffectSlot slot)
        {
            switch (slot)
            {
                // the stencil follows the fill's own trim, so a wiped mask clips its children to what
                // is actually drawn
                case EffectSlot.MaskShape:
                // the core is the same fill, just the part of it the merged ring leaves out
                case EffectSlot.FillCore:
                case EffectSlot.Fill: return (progressTargets & ProgressTargets.Fill) != 0;
                case EffectSlot.Texture: return (progressTargets & ProgressTargets.Texture) != 0;
                case EffectSlot.Outline: return (progressTargets & ProgressTargets.Outline) != 0;
                case EffectSlot.Glow: return (progressTargets & ProgressTargets.Glow) != 0;
                case EffectSlot.DropShadow: return (progressTargets & ProgressTargets.DropShadow) != 0;
                case EffectSlot.InnerShadow: return (progressTargets & ProgressTargets.InnerShadow) != 0;
                case EffectSlot.BevelHighlight:
                case EffectSlot.BevelShadow: return (progressTargets & ProgressTargets.Bevel) != 0;
                // The blur runs its own shader, so the wipe had to be ported there separately - but
                // the data reaches it through the vertex channels every slot already carries, so
                // nothing extra is packed for it here.
                case EffectSlot.BackgroundBlur:
                    return (progressTargets & ProgressTargets.BackgroundBlur) != 0;
                default: return false;
            }
        }

        // resolves the effect's gradient setup into the end color + direction the shader lerps
        // toward. Single color sends the start color twice, so the shader needs no branch; effects
        // without gradient support (bevel, blur) fall through to that same solid path.
        // Fill is NOT handled here - it carries a full multi-stop ramp instead (see ApplyFillRamp).
        static void ApplyGradient(ref EffectParams p, EffectSlot slot, UIShapeStyle s)
        {
            GradientMode mode = GradientMode.None;
            Color color2 = Color.white;
            float opacity = 1f, angle = 0f;
            switch (slot)
            {
                case EffectSlot.Texture:
                    mode = s.textureGradient; color2 = s.textureColor2;
                    opacity = s.textureOpacity; angle = s.textureGradientAngle;
                    break;
                case EffectSlot.DropShadow:
                    mode = s.dropShadowGradient; color2 = s.dropShadowColor2;
                    opacity = s.dropShadowOpacity; angle = s.dropShadowGradientAngle;
                    break;
                case EffectSlot.InnerShadow:
                    mode = s.innerShadowGradient; color2 = s.innerShadowColor2;
                    opacity = s.innerShadowOpacity; angle = s.innerShadowGradientAngle;
                    break;
                case EffectSlot.Glow:
                    mode = s.glowGradient; color2 = s.glowColor2;
                    opacity = s.glowOpacity; angle = s.glowGradientAngle;
                    break;
                case EffectSlot.Outline:
                    mode = s.outlineGradient; color2 = s.outlineColor2;
                    opacity = s.outlineOpacity; angle = s.outlineGradientAngle;
                    break;
            }

            if (mode == GradientMode.None)
            {
                p.color2 = p.color;
                p.gradientAngle = 0f;
                return;
            }

            color2.a *= opacity;
            p.color2 = color2;
            p.gradientAngle = UIShapeStyle.EffectiveAngle(mode, angle, angle);
        }

        // ---------- Fill color ramp ----------

        // Gradient allows 8 color + 8 alpha keys, so one ramp can contribute at most 16 distinct
        // stop times; a cross-fade merges two of them.
        internal const int MaxRampStops = 16;

        // Flattened stop times of the Fill ramp, rebuilt ONLY when a gradient's content changes.
        // Gradient.colorKeys allocates a fresh array on every read, so nothing in the per-frame
        // render path may touch it - but Gradient.Equals is content-based AND allocation-free, so
        // it gates the rebuild. During a transition both sides' contents are constant, which is what
        // keeps an animating shape at zero allocations per frame.
        // NOTE: Gradient's == operator is REFERENCE equality. Only .Equals compares content.
        readonly Gradient _rampShadowTo = new Gradient();
        readonly Gradient _rampShadowFrom = new Gradient();
        readonly float[] _rampStopsTo = new float[MaxRampStops];
        readonly float[] _rampStopsFrom = new float[MaxRampStops];
        readonly float[] _rampStops = new float[MaxRampStops * 2];
        int _rampCountTo = -1, _rampCountFrom = -1;   // -1 = never flattened, so the first pass always runs

        // The resolved ramp for this compose, filled by RefreshFillRampShape and read by both
        // ApplyFillRamp and IsInnerShadowMerged - which is the whole reason it is resolved early.
        Ramp _rampTo, _rampSideFrom;
        int _rampStopCount;
        bool _rampCrossFade;
        bool _rampIsGradient;      // either cross-fade side is a real gradient
        bool _fillUsesRampBands;   // and it needs tessellated bands rather than two endpoint colors

        /// <summary>
        /// Resolves the Fill slot's color ramp: the gradient direction, the ramp itself, the
        /// transition source it is cross-fading from, and the union of both sides' stop times.
        /// </summary>
        /// <remarks>
        /// The two endpoint colors are still written to <c>p.color</c>/<c>p.color2</c>, which keeps
        /// the renderer's two-stop fast path (and the transparent-mesh cull test) working exactly as
        /// it did before multi-stop gradients existed.
        /// </remarks>
        // Which of the two styles the fill's colour ramp comes from, and whether either side is a
        // real gradient. While a transition runs, the composed style's mode is forced to Angle so
        // the DIRECTION can lerp - which loses whether each side was a gradient or a solid color -
        // so the sides are read from the un-blended target and source styles. Shared with
        // IsInnerShadowMerged, which has to know whether the packed colour pair (uv3.zw) is going
        // to be spoken for by a gradient end colour before the ramp itself is resolved.
        void FillRampSides(UIShapeStyle s, out UIShapeStyle toStyle, out bool toRamp, out bool fromRamp)
        {
            toStyle = _animating ? _target : s;
            toRamp = toStyle.fill && toStyle.fillGradient != GradientMode.None
                     && toStyle.fillGradientColors != null;
            fromRamp = _animating && _from.fill && _from.fillGradient != GradientMode.None
                       && _from.fillGradientColors != null;
        }

        /// <summary>
        /// Resolves the fill's ramp - both cross-fade sides, their union of stop times, and whether
        /// it has to be delivered as tessellated bands - into the fields below.
        /// </summary>
        /// <remarks>
        /// Runs from ComposeOutput rather than from ApplyFillRamp, because IsInnerShadowMerged needs
        /// the band answer and IsSlotEnabled asks it BEFORE any EffectParams exist. Recomputing it
        /// from the style at that point is not an option: the test needs the flattened stop times,
        /// and reading Gradient.colorKeys allocates on every frame it runs.
        ///
        /// Cheap to run here because RefreshStops is gated on its own shadow copy, so a ramp that
        /// has not changed costs one Gradient.Equals. ApplyFillRamp then only copies the answers.
        /// </remarks>
        void RefreshFillRampShape(UIShapeStyle s)
        {
            FillRampSides(s, out UIShapeStyle toStyle, out bool toRamp, out bool fromRamp);
            _rampIsGradient = toRamp || fromRamp;
            _rampCrossFade = false;
            _rampStopCount = 0;
            _fillUsesRampBands = false;
            if (!_rampIsGradient) return;

            // An off side holds the other's colors - the same rule BlendColor follows - so a hue
            // never swings mid-fade, it just fades out through the opacity.
            _rampTo = toStyle.fill ? RampFor(toStyle) : RampFor(_from);
            if (toRamp)
            {
                _rampCountTo = RefreshStops(_rampShadowTo, toStyle.fillGradientColors,
                    _rampStopsTo, _rampCountTo);
                System.Array.Copy(_rampStopsTo, _rampStops, _rampCountTo);
                _rampStopCount = _rampCountTo;
            }

            // ApplyBlend deliberately does NOT bake a blended Gradient (the 8-key cap makes a union
            // impossible in general), so both ramps travel to the mesh build and are lerped per
            // vertex there - which is also what makes differing stop counts, and gradient-to-solid,
            // work without a special case.
            if (_animating)
            {
                _rampSideFrom = _from.fill ? RampFor(_from) : _rampTo;
                if (fromRamp)
                {
                    _rampCountFrom = RefreshStops(_rampShadowFrom, _from.fillGradientColors,
                        _rampStopsFrom, _rampCountFrom);
                    _rampStopCount = MergeStops(_rampStopsFrom, _rampCountFrom, _rampStops, _rampStopCount);
                }
                _rampCrossFade = true;
            }

            // A merged fill gives uv3.zw to the inner shadow, so its own ramp cannot come from the
            // packed pair any more and has to be carried by band vertices instead. A two-endpoint
            // ramp does not NEED bands to be drawn correctly - that is what RampIsTwoStopBlend
            // means - but it does need them to give the pair up, and one band across the quad
            // reproduces the endpoint lerp exactly: the pair is decoded in the vertex stage, so
            // both paths interpolate the same gamma-space colours over the same affine coordinate.
            // Verified on the worst pair a gradient can hold, black to white: 1/255.
            _fillUsesRampBands = (_rampStopCount > 0 && !RampIsTwoStopBlend())
                                 || (_rampIsGradient && IsInnerShadowMerged(s));
        }

        /// <summary>
        /// True when the resolved ramp is a plain blend between one stop at each end, which the two
        /// endpoint colors express exactly - so the quad needs no tessellation.
        /// </summary>
        /// <remarks>
        /// The single owner of this rule. The renderer reads the answer through
        /// EffectParams.rampUsesBands, and IsInnerShadowMerged reads _fillUsesRampBands, so the
        /// mesh, the slot table and the merge gate can never disagree about it.
        ///
        /// A Fixed ramp holds each key's color up to the next one, which two interpolated endpoints
        /// cannot express even with the stops at 0 and 1.
        /// </remarks>
        bool RampIsTwoStopBlend()
        {
            if (_rampStopCount != 2 || _rampStops[0] != 0f || _rampStops[1] != 1f) return false;
            return !RampIsFixed(_rampTo) && (!_rampCrossFade || !RampIsFixed(_rampSideFrom));
        }

        static bool RampIsFixed(Ramp r) =>
            r.Gradient != null && r.Gradient.mode == UnityEngine.GradientMode.Fixed;

        void ApplyFillRamp(ref EffectParams p, UIShapeStyle s)
        {
            p.rampOpacity = s.fillOpacity;

            if (!_rampIsGradient)
            {
                // single color on both sides: color2 == color keeps the shader's lerp a no-op, as before
                p.color2 = p.color;
                p.gradientAngle = 0f;
                return;
            }

            p.gradientAngle = UIShapeStyle.EffectiveAngle(s.fillGradient, s.fillGradientAngle,
                s.fillGradientAngle);

            // resolved once per compose - see RefreshFillRampShape
            p.ramp = _rampTo;
            if (_rampCrossFade)
            {
                p.rampFrom = _rampSideFrom;
                p.rampCrossFade = true;
                p.rampBlend = _t;
            }

            p.rampStops = _rampStops;
            p.rampStopCount = _rampStopCount;
            p.rampUsesBands = _fillUsesRampBands;

            // endpoint colors for the two-stop fast path, resolved the same way the mesh build does
            p.color = RampColor(p, 0f);
            p.color2 = RampColor(p, 1f);
        }

        /// <summary>
        /// Whether the inner shadow is drawn by the Fill quad itself (shader mode 7) instead of
        /// getting a quad of its own.
        /// </summary>
        /// <remarks>
        /// TWO ANTI-ALIASED LAYERS CANNOT COMPOSITE TO A COVERED PIXEL. The fill and the inner
        /// shadow blend independently, so on a partly covered edge pixel the pair delivers
        /// 1 - (1 - c)(1 - s), which is short of 1 whenever both are partial - 25% short at the
        /// worst pixel. What showed through was FILL COLOUR, in a rim around every rounded,
        /// squircle and octagon corner (an axis-aligned edge hides it: those land on pixel
        /// boundaries). It is the same family as the outline seam and the drop-shadow knockout,
        /// but neither of their fixes carries over. Separating the two ramps geometrically is
        /// provably impossible here, not merely awkward: matching the background's coefficient
        /// requires the shadow's own alpha to be zero. Shrinking the fill instead only moves the
        /// exposure to the other layer - at Spread 0 the shadow's edge is only half strength, so it
        /// paints onto the background and the shape grows a dark outline, which is exactly the
        /// defect an outward mask produces.
        ///
        /// So the two are composited in ONE fragment, before edge coverage is applied, and the
        /// shape draws one quad where it drew two. Inside the shape the result is identical to the
        /// two-quad blend by construction (see UIShape.shader), so only the rim changes.
        ///
        /// The conditions are all "does the merged quad have room / does it keep today's look":
        /// a Texture slot needs mode 3's spare channels for its atlas rect; a bevel draws BETWEEN
        /// the fill and the inner shadow, and a merged layer necessarily sits below it; Multiply
        /// and a shadow gradient have nowhere to go. The colour rule is the interesting one - the
        /// packed pair in uv3.zw carries either the fill's gradient end colour or the shadow's own
        /// colour, never both.
        ///
        /// EVERY CONDITION HERE IS STATIC. That is not an accident and must stay true: this gate
        /// decides how many quads the shape draws, and the two composites differ at the rim, so a
        /// condition an Animator or a tween can cross makes the shape visibly STEP part way through
        /// a fade. That is what the old opacity thresholds did, and why they are gone.
        /// </remarks>
        internal bool IsInnerShadowMerged(UIShapeStyle s)
        {
            if (!s.fill || !s.innerShadow) return false;
            if (s.texture || s.bevel) return false;
            if (s.innerShadowBlendMode != EffectBlendMode.Normal) return false;
            if (s.innerShadowGradient != GradientMode.None) return false;
            // the fill is not drawn at all here, so there is nothing to merge into
            if (maskingMode == MaskingMode.Simple && !ShowsMaskGraphic()) return false;
            // one quad carries one wipe: merging a trimmed fill with an untrimmed shadow (or the
            // other way round) would trim both
            if (progress && SlotTakesProgress(EffectSlot.Fill) != SlotTakesProgress(EffectSlot.InnerShadow))
                return false;

            // A gradient fill no longer restricts the merge at all. It used to: uv3.zw was carrying
            // the gradient's end colour, so only a shadow needing no channel could merge - opaque
            // black, over an opaque gradient start - and those were four hard thresholds on
            // animatable values. A tween crossing one made the shape STEP between the two
            // composites mid-fade, which is worse than the rim the merge exists to avoid.
            //
            // The way out is that a BAND-delivered ramp does not use the pair: each band vertex
            // already carries its own colour in the vertex colour, and the fragment's endpoint lerp
            // resolves to that same colour, so the pair is a duplicate there. RefreshFillRampShape
            // therefore switches a merging gradient to bands whatever its stop count, and the
            // shadow takes the pair - any colour, any opacity, nothing to cross.
            return true;
        }

        /// <summary>
        /// Turns the Fill quad into the merged fill + inner shadow (mode 7) and gives both it and
        /// the FillCore quad the hole that keeps the gaussian off the shape's interior.
        /// </summary>
        void ApplyMergedInnerShadow(ref EffectParams p, UIShapeStyle s, EffectSlot slot)
        {
            if (!IsInnerShadowMerged(s)) return;

            Vector2 radiusScale = AxisScale(s.innerShadowAxis);
            Vector2 offset = Vector2.Scale(OffsetFrom(s.innerShadowAngle, s.innerShadowDistance), radiusScale);
            // Same inset the InnerShadow slot's own ring uses, and for the same reason: past
            // radius (= 3 sigma) + spread + the offset's reach the gaussian saturates, so the
            // shadow term is exactly zero and the merged quad renders the plain fill. That is what
            // makes the ring's inner boundary a seam with nothing to see at it - FillCore draws the
            // same plain fill on the other side of it.
            p.holeInset = s.innerShadowRadius + Mathf.Max(s.innerShadowSpread, 0f)
                + Mathf.Max(Mathf.Abs(offset.x), Mathf.Abs(offset.y)) + 6f;
            // The core is an ordinary fill; only the ring runs the shadow maths.
            if (slot == EffectSlot.FillCore) return;

            p.mode = 7;
            p.sigma = SigmaFrom(s.innerShadowRadius);
            p.radiusScale = radiusScale;
            p.spread = s.innerShadowSpread;
            p.offset = offset;
            // Rides uv2.w's low field on the ordinary x200 intensity encoding - mode 7 is not mode
            // 3, so it does not hijack that field for the texture's shear tangent (it has no
            // texture), and the fragment reads it exactly as the two-quad inner shadow does.
            p.intensity = s.innerShadowIntensity;

            // uv3.zw always carries the shadow's own colour on this mode, and knockout - free here -
            // says so to the fragment. A solid fill never wanted the pair; a gradient one is
            // switched to bands by RefreshFillRampShape precisely so it does not either, and
            // EmitBand then leaves what is packed here alone. So there is no second case to encode,
            // and no value the shadow cannot express.
            p.color2 = s.innerShadowColor;
            // the shadow's Opacity folds into its alpha, exactly as the two-quad path does
            p.color2.a *= s.innerShadowOpacity;
            p.knockout = 1f;
        }

        /// <summary>
        /// The lowest opacity the fill drawn over the blur panel reaches, or 0 when no fill covers it.
        /// </summary>
        /// <remarks>
        /// The panel leaves room for the fill on the edge pixels the two share (see Coverage in
        /// BackgroundBlurShared.cginc). An opacity below the true one only leaves part of the
        /// blurred rim in place, so every uncertain case sends the lower value.
        /// </remarks>
        float BlurCoverOpacity(UIShapeStyle s)
        {
            if (!IsSlotEnabled(EffectSlot.Fill)) return 0f;
            // a fill trimmed where the panel is not would stop covering it
            if (progress && SlotTakesProgress(EffectSlot.Fill) != SlotTakesProgress(EffectSlot.BackgroundBlur))
                return 0f;
            if (!_rampIsGradient) return s.fillColor.a * s.fillOpacity;
            EffectParams p = default;
            ApplyFillRamp(ref p, s);
            float a = Mathf.Min(RampColor(p, 0f).a, RampColor(p, 1f).a);
            for (int i = 0; i < p.rampStopCount; i++)
                a = Mathf.Min(a, RampColor(p, p.rampStops[i]).a);
            return a;
        }

        static Ramp RampFor(UIShapeStyle s)
        {
            return s.fillGradient != GradientMode.None && s.fillGradientColors != null
                ? new Ramp(s.fillGradientColors)
                : new Ramp(s.fillColor);
        }

        /// <summary>Evaluates the composed ramp (both cross-fade sides) at t, with opacity applied.</summary>
        internal static Color RampColor(in EffectParams p, float t)
        {
            Color c = p.ramp.Evaluate(t);
            if (p.rampCrossFade) c = Color.Lerp(p.rampFrom.Evaluate(t), c, p.rampBlend);
            c.a *= p.rampOpacity;
            return c;
        }

        // Re-flattens `source`'s stop times into `into` only when its content differs from the
        // shadow copy of the last flatten. Returns the stop count. Reading colorKeys/alphaKeys
        // allocates, which is exactly why it sits behind the Equals gate.
        static int RefreshStops(Gradient shadow, Gradient source, float[] into, int cached)
        {
            if (cached >= 0 && shadow.Equals(source)) return cached;

            GradientColorKey[] colorKeys = source.colorKeys;
            GradientAlphaKey[] alphaKeys = source.alphaKeys;
            int n = 0;
            for (int i = 0; i < colorKeys.Length; i++) n = InsertStop(into, n, colorKeys[i].time);
            for (int i = 0; i < alphaKeys.Length; i++) n = InsertStop(into, n, alphaKeys[i].time);

            shadow.SetKeys(colorKeys, alphaKeys);
            shadow.mode = source.mode;
            return n;
        }

        // sorted insert, skipping duplicates. Key times are quantized to 16 bits by Gradient itself,
        // so a color and an alpha key authored at the same position compare exactly equal here.
        static int InsertStop(float[] stops, int count, float time)
        {
            time = Mathf.Clamp01(time);
            int i = 0;
            while (i < count && stops[i] < time) i++;
            if (i < count && stops[i] == time) return count;
            if (count >= stops.Length) return count;
            for (int j = count; j > i; j--) stops[j] = stops[j - 1];
            stops[i] = time;
            return count + 1;
        }

        static int MergeStops(float[] src, int count, float[] dst, int dstCount)
        {
            for (int i = 0; i < count; i++) dstCount = InsertStop(dst, dstCount, src[i]);
            return dstCount;
        }

        // sigma chosen so the visual falloff ends roughly `radius` units past the shape edge (3 sigma)
        static float SigmaFrom(float radius) => Mathf.Max(radius, 0.01f) / 3f;

        // An effect's Axis (-1 to 1) as its x and y scale. One axis always keeps 1 (the shader relies
        // on it) and the other shrinks toward 0 at the ends. Scales only ever shrink the effect, so
        // the padding, cull bounds and knockout holes sized from the full values stay valid.
        static Vector2 AxisScale(float axis)
        {
            axis = Mathf.Clamp(axis, -1f, 1f);
            return axis < 0f ? new Vector2(1f, 1f + axis) : new Vector2(1f - axis, 1f);
        }

        static Vector2 OffsetFrom(float angle, float distance)
        {
            float rad = angle * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * distance;
        }

        // The composed Texture-module sprite the renderers draw (base sprite ⊕ active-state override).
        // The renderer binds this as its main texture, so a per-state sprite swap follows button states.
        internal Sprite EffectiveTextureSprite => _output.textureSprite;

        // ---------- effects that follow the texture's outline ----------

        [System.NonSerialized] UIShapeFieldCache.FieldKey _fieldKey;
        // The replacement being built while _fieldKey stays on screen, and the key asked for on the
        // previous pass. See UpdateShapeField for what the pair buys.
        [System.NonSerialized] UIShapeFieldCache.FieldKey _pendingKey;
        [System.NonSerialized] UIShapeFieldCache.FieldKey _lastWantKey;
        // The picture size the BOUND field was built from, which is what places it on the rect.
        // A sliced field's differs from the sprite's, and it has to outlive the pass that made it.
        [System.NonSerialized] Vector2 _fieldPixelSize = Vector2.one;
        [System.NonSerialized] Vector2 _pendingPixelSize = Vector2.one;
        [System.NonSerialized] Texture _field;
        [System.NonSerialized] Vector4 _traceRect = new Vector4(0f, 0f, 1f, 1f);

        internal Shader TextureFieldShader =>
            textureFieldShader != null ? textureFieldShader : Shader.Find(TextureFieldShaderName);

        /// <summary>The composed sprite's distance field, or null while there is none to draw with.</summary>
        internal Texture TextureField => _field;

        /// <summary>Whether this shape's effects can follow its picture at all.</summary>
        /// <remarks>
        /// Constant Size tiles the sprite, so its outline repeats and there is no single silhouette
        /// to follow. (Sliced cuts the sprite into nine pieces, which no single trace rect could
        /// place either, so its field is built from the laid-out silhouette instead - see
        /// UIShapeFieldCache.SliceLayout.) A SKEWED shape is refused for a different reason: the
        /// picture never slants, so
        /// a traced effect must not either, but the picture is still CLIPPED by the slanted panel,
        /// and telling a traced quad where that clip runs needs a shear tangent no free vertex
        /// channel can carry. Without it an effect draws around parts of the picture the shape has
        /// already cut away. The inspector hides the toggle in both cases; this is the runtime half.
        /// </remarks>
        bool FollowsTexture =>
            textureFollow && _output.texture && _output.textureSprite != null
            && _output.textureSprite.texture != null && _output.textureFit != TextureFit.ConstantSize
            && !_output.skew;

        /// <summary>
        /// Whether this slot's quad traces the picture rather than the shape's rectangle.
        /// </summary>
        /// <remarks>
        /// Fill, Texture and Background Blur are never traced: all three paint the shape's interior,
        /// so they ARE the rectangle. Only the edge and halo effects can follow something else.
        /// </remarks>
        bool Traced(EffectSlot slot)
        {
            if (_field == null) return false;
            TextureFollowTargets t = textureFollowTargets;
            switch (slot)
            {
                case EffectSlot.DropShadow: return (t & TextureFollowTargets.DropShadow) != 0;
                case EffectSlot.Glow: return (t & TextureFollowTargets.Glow) != 0;
                case EffectSlot.InnerShadow: return (t & TextureFollowTargets.InnerShadow) != 0;
                case EffectSlot.Outline: return (t & TextureFollowTargets.Outline) != 0;
                case EffectSlot.BevelShadow:
                case EffectSlot.BevelHighlight: return (t & TextureFollowTargets.Bevel) != 0;
                default: return false;
            }
        }

        /// <summary>
        /// Keeps this shape's distance field in step with its sprite and size. Returns true when the
        /// field appeared or went away, which the renderers have to be re-applied for.
        /// </summary>
        bool UpdateShapeField()
        {
            UIShapeFieldCache.FieldKey want = default;
            Texture source = null;
            Vector2 spritePixels = Vector2.one;
            Vector2 pixelSize = Vector2.one;
            Vector2 uvMin = Vector2.zero, uvSize = Vector2.one;

            if (FollowsTexture)
            {
                Sprite sprite = _output.textureSprite;
                source = sprite.texture;
                SpriteUVRect(sprite, out uvMin, out uvSize, out spritePixels);
                // The field covers the whole sprite; the fit only decides where it lands on the
                // shape, which traceRect carries separately.
                var spriteRect = new Vector4(uvMin.x, uvMin.y, uvSize.x, uvSize.y);
                Rect rect = ((RectTransform)transform).rect;
                pixelSize = spritePixels;

                // Sliced is the exception: no single rect can place nine pieces, so the LAYOUT is
                // composed into the field instead and the field then describes what the shape
                // actually draws. pixelSize becomes the shape measured in sprite pixels, which is
                // what gives the picture the shape's aspect and lands about one texel per sprite
                // pixel in the borders, where a 9-slice keeps its detail.
                UIShapeFieldCache.SliceLayout slice = default;
                if (_output.textureFit == TextureFit.Sliced && rect.width > 0.0001f && rect.height > 0.0001f
                    && TryComputeSlices(_output, rect.size * 0.5f, spritePixels, out TextureSlices slices))
                {
                    float units = Mathf.Max(TexelScale(_output), 0.0001f);
                    pixelSize = new Vector2(Mathf.Max(rect.width / units, 8f),
                        Mathf.Max(rect.height / units, 8f));
                    var dst = new Vector4(slices.border.x / rect.width, slices.border.y / rect.height,
                        slices.border.z / rect.width, slices.border.w / rect.height);
                    slice = new UIShapeFieldCache.SliceLayout(dst, slices.uv, _output.textureFillCenter);
                }

                want = UIShapeFieldCache.KeyFor(source, spriteRect, pixelSize,
                    Mathf.Max(rect.width, rect.height), slice);
            }

            UpdateFieldKeys(want, source, pixelSize);

            if (_fieldKey.IsValid)
            {
                // Against the BOUND key and the size it was built at, never the pending one: while
                // a replacement builds, the effects have to line up with the field on screen.
                SkewTangents(_output, out float skewTan, out float skewTaper);
                ComputeTraceRect(_output, skewTan, ClampTaper(skewTaper, _output.skewAxis),
                    uvMin, uvSize, spritePixels, _fieldPixelSize, out _traceRect, _fieldKey);
            }

            Texture now = _fieldKey.IsValid ? UIShapeFieldCache.Field(_fieldKey) : null;
            bool changed = now != _field;
            _field = now;
            return changed;
        }

        /// <summary>
        /// Moves this shape onto the field it now wants, keeping the one on screen until the
        /// replacement has something to show.
        /// </summary>
        /// <remarks>
        /// Two rules, and both exist to stop a resizing shape flickering. The swap waits for the
        /// new field to settle, so the silhouette never drops back to the shape's rectangle. And
        /// the replacement is not even started until the same field has been asked for twice
        /// running, because a rect that animates asks for a different one every frame, and building
        /// one per frame to throw it away is the whole cost this avoids.
        ///
        /// Holding applies ONLY across a resize or a layout change of the SAME sprite region. A
        /// different sprite binds at once: its old silhouette belongs to a picture no longer drawn.
        /// So does the first field of all, which is what keeps a shape enabled this frame drawing
        /// its silhouette on the first canvas pass.
        /// </remarks>
        void UpdateFieldKeys(UIShapeFieldCache.FieldKey want, Texture source, Vector2 pixelSize)
        {
            bool held = _fieldKey.IsValid && want.IsValid && want.SameSource(_fieldKey);

            if (!want.Equals(_fieldKey))
            {
                if (!held)
                {
                    ReleaseKey(ref _pendingKey);
                    ReleaseKey(ref _fieldKey);
                    _fieldKey = want;
                    _fieldPixelSize = pixelSize;
                    if (want.IsValid) UIShapeFieldCache.Acquire(want, source, pixelSize, TextureFieldShader);
                }
                else if (!want.Equals(_pendingKey) && want.Equals(_lastWantKey))
                {
                    ReleaseKey(ref _pendingKey);
                    _pendingKey = want;
                    _pendingPixelSize = pixelSize;
                    UIShapeFieldCache.Acquire(want, source, pixelSize, TextureFieldShader);
                }
            }
            else
            {
                ReleaseKey(ref _pendingKey);   // the request came back to what is already bound
            }

            _lastWantKey = want;

            if (_pendingKey.IsValid && UIShapeFieldCache.Settled(_pendingKey))
            {
                ReleaseKey(ref _fieldKey);
                _fieldKey = _pendingKey;
                _fieldPixelSize = _pendingPixelSize;
                _pendingKey = default;
            }
        }

        static void ReleaseKey(ref UIShapeFieldCache.FieldKey key)
        {
            if (key.IsValid) UIShapeFieldCache.Release(key);
            key = default;
        }

        /// <summary>
        /// Where the field sits on the shape's 0-1 rect, as (uMin, vMin, uSize, vSize). The shader
        /// maps its own rect coordinate through this, so an effect lines up with the drawn picture
        /// under every fit mode.
        /// </summary>
        /// <remarks>
        /// spriteFitSize measures the SPRITE, which is what the fit is worked out against;
        /// fieldPixelSize measures the field's own picture, which is what places it. The two differ
        /// only for Sliced, whose field is built at the shape's proportions rather than the
        /// sprite's.
        ///
        /// Every path keeps the region centred on the rect, uMin = (1 - uSize) / 2 (the field's own
        /// margin is symmetric too). MUST match UIShape.shader's vertex stage, which rebuilds uMin
        /// from uSize on a traced quad with an Axis.
        /// </remarks>
        void ComputeTraceRect(UIShapeStyle s, float skewTan, float skewTaper, Vector2 spriteUvMin,
            Vector2 spriteUvSize, Vector2 spriteFitSize, Vector2 fieldPixelSize, out Vector4 traceRect,
            UIShapeFieldCache.FieldKey key)
        {
            ComputeTextureFit(s, skewTan, skewTaper, spriteUvMin, spriteUvSize, spriteFitSize,
                out Vector2 fitUvMin, out Vector2 fitUvSize, out bool panelOverride,
                out Vector2 panelHalfSize, out TextureSlices slices);

            if (slices.valid)
            {
                // A sliced field already HAS the layout composed into it, at the shape's own
                // proportions, so there is nothing left to remap: the picture is the rect.
                traceRect = new Vector4(0f, 0f, 1f, 1f);
                RebaseOntoField(ref traceRect, key, fieldPixelSize);
                return;
            }

            if (panelOverride)
            {
                // Aspect Fit shrinks the Texture quad instead of remapping UVs, and an effect quad
                // cannot shrink with it (it has to cover the halo), so express the same panel as a
                // remap of the shape's rect.
                Rect rect = ((RectTransform)transform).rect;
                float kx = panelHalfSize.x > 0.0001f ? rect.width * 0.5f / panelHalfSize.x : 1f;
                float ky = panelHalfSize.y > 0.0001f ? rect.height * 0.5f / panelHalfSize.y : 1f;
                traceRect = new Vector4(0.5f - 0.5f * kx, 0.5f - 0.5f * ky, kx, ky);
                RebaseOntoField(ref traceRect, key, fieldPixelSize);
                return;
            }

            // Every other fit mode already remapped the atlas UVs. Rebase them onto the field, whose
            // own 0-1 covers exactly the sprite region.
            float sx = spriteUvSize.x > 1e-6f ? spriteUvSize.x : 1f;
            float sy = spriteUvSize.y > 1e-6f ? spriteUvSize.y : 1f;
            traceRect = new Vector4((fitUvMin.x - spriteUvMin.x) / sx, (fitUvMin.y - spriteUvMin.y) / sy,
                fitUvSize.x / sx, fitUvSize.y / sy);
            RebaseOntoField(ref traceRect, key, fieldPixelSize);
        }

        /// <summary>
        /// Turns a rect measured against the SPRITE into one measured against the FIELD.
        /// </summary>
        /// <remarks>
        /// The field is larger than the sprite: it carries an empty band so an effect that reaches
        /// past a silhouette touching the sprite's edge still reads a real distance. Everything
        /// above works in the sprite's own 0-1, so this is the last step, and it has to be taken on
        /// every path out of ComputeTraceRect.
        /// </remarks>
        void RebaseOntoField(ref Vector4 traceRect, UIShapeFieldCache.FieldKey key, Vector2 pixelSize)
        {
            Vector4 pic = UIShapeFieldCache.PictureRect(key, pixelSize);
            traceRect = new Vector4(
                pic.x + traceRect.x * pic.z,
                pic.y + traceRect.y * pic.w,
                traceRect.z * pic.z,
                traceRect.w * pic.w);
        }

        void ReleaseShapeField()
        {
            ReleaseKey(ref _fieldKey);
            ReleaseKey(ref _pendingKey);
            _lastWantKey = default;
            _field = null;
        }

        // A sprite's rect within its (atlas) texture, as (uMin, vMin, uSize, vSize). Full texture
        // (0,0,1,1) when there's no sprite - paired with the renderer's white main texture that reads
        // as "untinted". GetOuterUV handles atlas sub-sprites (the same lookup Image uses).
        /// <summary>
        /// The sprite's atlas UV rect plus the pixel size that rect represents (the two must always
        /// describe the SAME region, or every fit mode distorts). Mesh Type: Tight - the importer
        /// default - trims transparent borders, so the sprite's textureRect (what GetOuterUV covers)
        /// can be smaller than its rect; this expands the UVs back over the full rect so the trimmed
        /// border is drawn as transparency, exactly like Image does with GetPadding.
        /// </summary>
        static void SpriteUVRect(Sprite sprite, out Vector2 uvMin, out Vector2 uvSize, out Vector2 fitSize)
        {
            if (sprite == null)
            {
                uvMin = Vector2.zero;
                uvSize = Vector2.one;
                fitSize = Vector2.one;
                return;
            }

            Vector4 o = UnityEngine.Sprites.DataUtility.GetOuterUV(sprite); // xMin, yMin, xMax, yMax
            uvMin = new Vector2(o.x, o.y);
            uvSize = new Vector2(o.z - o.x, o.w - o.y);
            Rect texRect = sprite.textureRect;
            fitSize = texRect.size;

            Vector4 pad = UnityEngine.Sprites.DataUtility.GetPadding(sprite); // left, bottom, right, top (px)
            if (pad.x == 0f && pad.y == 0f && pad.z == 0f && pad.w == 0f) return; // nothing trimmed

            // A packed atlas physically does not contain the trimmed-away pixels, so the UVs cannot be
            // expanded there - keep fitting the trimmed content instead, which at least leaves the
            // aspect undistorted (the border is simply not drawn).
            Texture tex = sprite.texture;
            if (sprite.packed || tex == null || tex.width <= 0 || tex.height <= 0) return;

            Vector2 full = sprite.rect.size;
            uvMin = new Vector2((texRect.xMin - pad.x) / tex.width, (texRect.yMin - pad.y) / tex.height);
            uvSize = new Vector2(full.x / tex.width, full.y / tex.height);
            fitSize = full;
        }

        /// <summary>
        /// The 9-slice geometry <see cref="TextureFit.Sliced"/> resolves to: the four border widths
        /// in design units (left, bottom, right, top) and the same four as fractions of the sprite's
        /// own UV rect. Invalid whenever the fit is not Sliced or the sprite carries no border.
        /// </summary>
        internal struct TextureSlices
        {
            internal bool valid;
            internal Vector4 border;
            internal Vector4 uv;
        }

        /// <summary>
        /// Resolves <see cref="UIShapeStyle.textureFit"/> into the sprite atlas-rect floats the shader
        /// samples (identity = an un-fitted, full-texture sample) and, for Aspect Fit only, an upright
        /// panel half-size that overrides the Texture quad's own geometry - the visible texture panel
        /// is then sized/centered at the correct aspect and never itself skews (the caller zeroes this
        /// slot's shear/taper once the override is set). Null sprite or a degenerate rect leave the
        /// mapping at the identity fold. skewTan/skewTaper are the shape's actual (already-clamped)
        /// geometry, computed once by the caller and reused here for the AABB every non-Stretch mode
        /// fits against under skew. Sliced is the one mode that leaves the atlas rect at the identity
        /// and reports through <paramref name="slices"/> instead: its mapping is not one rect, so the
        /// renderer folds a separate one per cell.
        /// </summary>
        void ComputeTextureFit(UIShapeStyle s, float skewTan, float skewTaper, Vector2 spriteUvMin, Vector2 spriteUvSize,
            Vector2 texSize, out Vector2 uvMin, out Vector2 uvSize, out bool panelOverride, out Vector2 panelHalfSize,
            out TextureSlices slices)
        {
            uvMin = spriteUvMin;
            uvSize = spriteUvSize;
            panelOverride = false;
            panelHalfSize = Vector2.zero;
            slices = default;

            Rect rect = ((RectTransform)transform).rect;
            Vector2 rectHalf = rect.size * 0.5f;
            if (s.textureSprite == null || rectHalf.x <= 0.0001f || rectHalf.y <= 0.0001f) return;

            // texSize is the pixel size of the UV region above (SpriteUVRect keeps the two paired) -
            // never sprite.rect.size on its own: a trimmed sprite's rect is bigger than its UVs cover.
            if (texSize.x <= 0.0001f || texSize.y <= 0.0001f) return;

            float kMax = Mathf.Abs(skewTan) + Mathf.Abs(skewTaper);
            bool horizontal = s.skewAxis == SkewAxis.Horizontal;

            // The sheared shape's on-screen AABB, over-estimated the same way padding/culling do
            // elsewhere (kMax is the steepest of the two edges) - equals rectHalf exactly when unskewed.
            Vector2 aabbHalf = rectHalf;
            if (kMax > 0f)
            {
                if (horizontal) aabbHalf.x = rectHalf.x + kMax * rectHalf.y;
                else aabbHalf.y = rectHalf.y + kMax * rectHalf.x;
            }

            switch (s.textureFit)
            {
                case TextureFit.AspectFit:
                {
                    // Inscribe an upright rect inside the sheared parallelogram first (shrink the
                    // across-skew axis by the worst-case sideways drift), then fit the texture's
                    // aspect inside THAT, so the panel can never poke past the silhouette.
                    Vector2 fitHalf = rectHalf;
                    if (kMax > 0f)
                    {
                        if (horizontal) fitHalf.x = Mathf.Max(rectHalf.x - kMax * rectHalf.y, 0.5f);
                        else fitHalf.y = Mathf.Max(rectHalf.y - kMax * rectHalf.x, 0.5f);
                    }
                    float texAspect = texSize.x / texSize.y;
                    float boxAspect = fitHalf.x / Mathf.Max(fitHalf.y, 0.0001f);
                    panelHalfSize = texAspect > boxAspect
                        ? new Vector2(fitHalf.x, fitHalf.x / Mathf.Max(texAspect, 0.0001f))
                        : new Vector2(fitHalf.y * texAspect, fitHalf.y);
                    panelOverride = true;
                    // uvMin/uvSize stay identity: the panel itself already matches the texture's aspect
                    break;
                }
                case TextureFit.AspectFill:
                {
                    Vector2 aabbSize = aabbHalf * 2f;
                    float coverScale = Mathf.Max(aabbSize.x / texSize.x, aabbSize.y / texSize.y);
                    Vector2 frac = new Vector2(aabbSize.x / (texSize.x * coverScale),
                        aabbSize.y / (texSize.y * coverScale));
                    Vector2 a = new Vector2(frac.x * rectHalf.x / aabbHalf.x, frac.y * rectHalf.y / aabbHalf.y);
                    FoldSpriteUVRect(spriteUvMin, spriteUvSize, a, out uvMin, out uvSize);
                    break;
                }
                case TextureFit.ConstantSize:
                {
                    Vector2 tileSize = texSize * TexelScale(s);
                    if (tileSize.x <= 0.0001f || tileSize.y <= 0.0001f) return;
                    Vector2 a = new Vector2(rectHalf.x * 2f / tileSize.x, rectHalf.y * 2f / tileSize.y);
                    FoldSpriteUVRect(spriteUvMin, spriteUvSize, a, out uvMin, out uvSize);
                    break;
                }
                case TextureFit.Sliced:
                {
                    // uvMin/uvSize stay at the identity: a 9-slice is not ONE mapping, so the
                    // renderer folds a separate atlas rect per cell out of `slices`. No AABB
                    // correction either - a sliced quad packs a skew tangent of 0, so the shader
                    // samples the design coordinate, which already spans exactly the rect.
                    if (TryComputeSlices(s, rectHalf, texSize, out slices)) break;
                    // Nothing to slice (no border, or a border that swallows the whole sprite):
                    // draw it exactly as Stretch would, down to the AABB fold.
                    goto default;
                }
                default: // Stretch
                {
                    Vector2 a = new Vector2(rectHalf.x / aabbHalf.x, rectHalf.y / aabbHalf.y);
                    FoldSpriteUVRect(spriteUvMin, spriteUvSize, a, out uvMin, out uvSize);
                    break;
                }
            }
        }

        /// <summary>
        /// Design units per sprite pixel: what Constant Size sizes a tile by and what Sliced sizes
        /// its borders by, so the Pixels Per Unit Multiplier means the same thing in both.
        /// </summary>
        /// <remarks>
        /// Reads the COMPOSED style (s.), not the raw component field, so per-state overrides and
        /// Animator-driven changes to the multiplier actually reach the geometry.
        /// </remarks>
        float TexelScale(UIShapeStyle s)
        {
            Canvas canvas = GetComponentInParent<Canvas>();
            float referencePPU = canvas != null ? canvas.referencePixelsPerUnit : 100f;
            float spritePPU = Mathf.Max(s.textureSprite.pixelsPerUnit, 0.01f);
            float multiplier = Mathf.Max(s.texturePixelsPerUnitMultiplier, 0.01f);
            return referencePPU / (spritePPU * multiplier);
        }

        /// <summary>
        /// Turns the sprite's own Border into the 9-slice geometry, or reports false when there is
        /// nothing to slice and the caller should fall back to Stretch.
        /// </summary>
        bool TryComputeSlices(UIShapeStyle s, Vector2 rectHalf, Vector2 texSize, out TextureSlices slices)
        {
            slices = default;
            // left, bottom, right, top - in SPRITE pixels, measured against sprite.rect, which is
            // exactly the region texSize describes (SpriteUVRect expands a Tight-mesh sprite's UVs
            // back over the full rect), so the two divide into each other with no trimming case.
            Vector4 b = s.textureSprite.border;
            float bl = Mathf.Max(b.x, 0f), bb = Mathf.Max(b.y, 0f);
            float br = Mathf.Max(b.z, 0f), bt = Mathf.Max(b.w, 0f);
            if (bl <= 0f && bb <= 0f && br <= 0f && bt <= 0f) return false;

            // The UV slices come from the ART and never shrink: the border the user drew is the
            // border that gets sampled, whatever the shape does.
            slices.uv = new Vector4(bl / texSize.x, bb / texSize.y, br / texSize.x, bt / texSize.y);
            // A border that leaves no middle has no stretchable region, so the edges would smear a
            // zero-width strip. Treat it as unsliceable rather than draw that.
            if (slices.uv.x + slices.uv.z >= 0.999999f || slices.uv.y + slices.uv.w >= 0.999999f) return false;

            float scale = TexelScale(s);
            float l = bl * scale, bo = bb * scale, r = br * scale, t = bt * scale;
            // Borders too big for the shape shrink IN PROPORTION until they just meet, so the frame
            // stays whole and only gets smaller. Letting them overlap instead would draw the corner
            // art twice down the middle.
            float w = rectHalf.x * 2f, h = rectHalf.y * 2f;
            if (l + r > w)
            {
                float k = w / (l + r);
                l *= k;
                r *= k;
            }
            if (bo + t > h)
            {
                float k = h / (bo + t);
                bo *= k;
                t *= k;
            }

            slices.border = new Vector4(l, bo, r, t);
            slices.valid = true;
            return true;
        }

        // The shader maps atlasUV = uvMin + shapeUV * uvSize (shapeUV spans 0-1 across the rect), so
        // folding a per-axis scale `a` (1 = identity, the full un-fitted texture) around the rect's
        // center is: uvSize *= a, uvMin = spriteMin + spriteSize * 0.5 * (1 - a).
        static void FoldSpriteUVRect(Vector2 spriteMin, Vector2 spriteSize, Vector2 a,
            out Vector2 uvMin, out Vector2 uvSize)
        {
            uvSize = new Vector2(spriteSize.x * a.x, spriteSize.y * a.y);
            uvMin = spriteMin + new Vector2(spriteSize.x * 0.5f * (1f - a.x), spriteSize.y * 0.5f * (1f - a.y));
        }

        // ---------- button state transitions ----------

        public void OnPointerEnter(PointerEventData eventData)
        {
            _pointerInside = true;
            PointerFlagChanged();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _pointerInside = false;
            PointerFlagChanged();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            _pointerDown = true;
            PointerFlagChanged();
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            _pointerDown = false;
            PointerFlagChanged();
        }

        // Recompute now for a standalone shape, so its own look reacts to its own pointer without a
        // frame of lag. A group member instead waits for the Update poll: the pooled state is only
        // coherent AFTER every member's enter and exit for the frame has run. When the pointer crosses
        // from one member to another, UGUI fires the leaving member's exit BEFORE the arriving member's
        // enter, so the group reads empty for an instant; reacting to that would flick the shape to
        // Normal and straight back.
        void PointerFlagChanged()
        {
            if (selectableButton == null || _groupKey != null) return;
            EvaluateState();
        }

        public void OnSelect(BaseEventData eventData)
        {
            _hasSelection = true;
            if (selectableButton != null) EvaluateState();
        }

        public void OnDeselect(BaseEventData eventData)
        {
            _hasSelection = false;
            if (selectableButton != null) EvaluateState();
        }

        // same precedence as Unity's Selectable.currentSelectionState
        VisualState ComputeState()
        {
            // A Follow secondary calls this on its PRIMARY, which is only guaranteed to host the
            // Selectable - it need not drive itself from one (a sub-part can point at a control whose
            // own shape is purely decorative). Nothing to mirror in that case, so rest at Normal.
            if (selectableButton == null) return VisualState.Normal;
            if (!selectableButton.IsInteractable()) return VisualState.Disabled;

            bool inside = _pointerInside, down = _pointerDown, selected = _hasSelection;
            // a shared-group member reflects the whole group. Selection lands on the Selectable's own
            // object, not on any shape, so read it from the EventSystem rather than this shape's flag.
            if (_groupKey != null)
            {
                SharedGroupPointer(_groupKey, out inside, out down);
                EventSystem es = EventSystem.current;
                selected = es != null && es.currentSelectedGameObject == selectableButton.gameObject;
            }
            if (down) return VisualState.Pressed;
            if (selected) return VisualState.Selected;
            if (inside) return VisualState.Highlighted;
            return VisualState.Normal;
        }

        // refresh the cached selectableButton derivations when the reference changes (alloc-free)
        void ResolveSelectable()
        {
            if (ReferenceEquals(selectableButton, _toggleSource)) return;
            _toggleSource = selectableButton;
            _toggle = selectableButton as Toggle;
            _primary = PrimaryOf(this);
        }

        // The UIShape that hosts this shape's Selectable, when that is a different shape. This shape is
        // then a "secondary" that follows it. Null for a standalone shape.
        internal static UIShape PrimaryOf(UIShape shape)
        {
            UIShape host = shape.selectableButton != null ? shape.selectableButton.GetComponent<UIShape>() : null;
            return host != shape ? host : null;
        }

        // effective raycast-target. A secondary (Selectable on another UI Shape) obeys raycastMode:
        // only On makes it a target (Follow/Off do not). A standalone shape uses the raycastTarget bool.
        bool ResolveRaycast()
        {
            ResolveSelectable();
            return _primary != null ? raycastMode == RaycastMode.On : raycastTarget;
        }

        // true when this shape should mirror its primary's interaction state (secondary + Follow mode)
        bool ShouldFollowPrimary()
        {
            ResolveSelectable();
            return _primary != null && raycastMode == RaycastMode.Follow;
        }

        // A shared group is the shapes pointing at the SAME Selectable that lives on a plain object, so
        // there is no primary UIShape to mirror (raycastMode is not even shown for them). UGUI sends a
        // pointer event to the hit object and its parents, never a sibling, so each member sees only its
        // own pointer; the group pools them so every member reacts to the whole button at once.
        bool ShouldShareGroup()
        {
            ResolveSelectable();
            return _primary == null && selectableButton != null
                && selectableButton.gameObject != gameObject;
        }

        // Keep this shape's group registration current. Runs each EvaluateState; O(1) and alloc-free
        // while membership is unchanged.
        void RefreshSharedGroupMembership()
        {
            Selectable want =
                isActiveAndEnabled && Application.isPlaying && ShouldShareGroup() ? selectableButton : null;
            if (ReferenceEquals(want, _groupKey)) return;
            LeaveSharedGroup();
            _groupKey = want;
            if (want == null) return;
            if (!s_sharedGroups.TryGetValue(want, out List<UIShape> list))
                s_sharedGroups[want] = list = new List<UIShape>();
            list.Add(this);
        }

        void LeaveSharedGroup()
        {
            if (_groupKey == null) return;
            if (s_sharedGroups.TryGetValue(_groupKey, out List<UIShape> list))
            {
                list.Remove(this);
                if (list.Count == 0) s_sharedGroups.Remove(_groupKey);
            }
            _groupKey = null;
        }

        // OR of the group's pointer flags: whichever member the pointer hit records it, the rest read
        // it back here.
        static void SharedGroupPointer(Selectable key, out bool inside, out bool down)
        {
            inside = false;
            down = false;
            if (!s_sharedGroups.TryGetValue(key, out List<UIShape> list)) return;
            for (int i = 0; i < list.Count; i++)
            {
                UIShape s = list[i];
                if (s == null) continue;
                if (s._pointerInside) inside = true;
                if (s._pointerDown) down = true;
            }
        }

        void EvaluateState()
        {
            if (!Application.isPlaying || selectableButton == null) return;

            ResolveSelectable();
            RefreshSharedGroupMembership();
            // a Follow secondary mirrors its primary's interaction state (so a child checkmark tracks
            // the whole parent, not just the cursor over its smaller bounds). ComputeState stays local,
            // so the one hop can't recurse.
            VisualState next = ShouldFollowPrimary() ? _primary.ComputeState() : ComputeState();
            Toggle toggle = _toggle;
            bool nextOn = toggle != null && toggle.isOn;
            if (_hasState && next == _state && nextOn == _stateOn) return;

            // The slot being left, or -1 on the first evaluation, which calls nothing: the shape has
            // to arm on the state it starts in.
            int fromSlot = _hasState ? SlotOf(_state, _stateOn) : -1;
            int toSlot = SlotOf(next, nextOn);

            // Whether this change is part of a release. It has to survive one more hop than the
            // obvious test allows: a Toggle commits isOn only on the click, which lands AFTER the
            // release, so the shape reaches the unchecked state first and moves to the checked copy
            // of that SAME state a frame later. A change that only flips the checked column
            // therefore carries the flag forward; anything else clears it.
            _afterPress = fromSlot >= 0
                && (StateOf(fromSlot) == VisualState.Pressed
                    || (_afterPress && StateOf(fromSlot) == StateOf(toSlot)));

            // The state being ENTERED owns the fade, so resolve it before anything else and latch its
            // settings: the snapshot below rebuilds _target for the state being LEFT.
            ComposeStateInto(next, nextOn, _target);
            _fadeDuration = _target.transitionDuration;
            _fadeMethod = _target.easingMethod;
            _fadeStrength = _target.easingStrength;

            // first evaluation (or zero duration) snaps; later changes cross-fade
            if (!_hasState || _fadeDuration <= 0f)
            {
                _state = next;
                _stateOn = nextOn;
                _hasState = true;
                _animating = false;
                SetTextFromSlot(-1);
                _dirty = true;
                PlayStateSound(fromSlot, toSlot); // before the events, which may destroy us
                FireStateEvents(fromSlot, toSlot); // last: a listener can disable or destroy the shape
                return;
            }

            // snapshot the current on-screen look, then blend from it to the new state
            ComposeOutput();          // _output reflects the state we're leaving
            _from.SetValues(_output);
            // the labels have no composed snapshot to blend from - they are authored per label - so
            // they blend between the two SLOTS instead, which is the same two looks
            SetTextFromSlot(CurrentTextSlot());
            _state = next;
            _stateOn = nextOn;
            _elapsed = 0f;
            _t = 0f;
            _tOver = 0f;
            _animating = true;
            _dirty = true;
            PlayStateSound(fromSlot, toSlot); // before the events, which may destroy us
            FireStateEvents(fromSlot, toSlot); // last: a listener can disable or destroy the shape
        }

        void StepTransition()
        {
            _elapsed += Time.unscaledDeltaTime / Mathf.Max(_fadeDuration, 0.0001f);
            if (_elapsed >= 1f)
            {
                _elapsed = 1f;
                _animating = false;
            }
            // Every easing method returns exactly 1 at 1, so the last frame lands on the target and
            // the transform is handed back neutral.
            _tOver = _fadeMethod == EasingMethod.Linear
                ? _elapsed
                : UIShapeEasing.Evaluate(_fadeMethod, _fadeStrength, _elapsed);
            _t = Mathf.Clamp01(_tOver);
            _dirty = true; // recompose the blended output this frame
        }

        /// <summary>
        /// Composes one state's full look onto the authored/animated base. Takes the state rather
        /// than reading the live one, so a state about to be entered can be resolved before the
        /// shape is in it.
        /// </summary>
        void ComposeStateInto(VisualState state, bool isOn, UIShapeStyle result)
        {
            _baseScratch.CopyFrom(this);                                 // authored/animated base

            // Normal IS the base - there is no UIShapeStyle behind it, so it must not be merged
            // against a blank one. Module enables are applied straight from the state (no override
            // flag), and a blank style's enables are the UIShapeStyle defaults, so merging would
            // switch every effect off in the Normal state.
            // A checked Toggle layers the ON COLUMN on top of the same Off state, so an On-state
            // value inherits down this chain: On/state override > On/Normal (if it overrides) >
            // Off/state (same state, itself falling back to base). Concretely the stack is
            // base ⊕ Off/state ⊕ On/Normal ⊕ On/state (Normal has no Off block: base ⊕ On/Normal).
            if (isOn)
            {
                if (state == VisualState.Normal) UIShapeStyle.Merge(_baseScratch, on, result);
                else
                {
                    UIShapeStyle.Merge(_baseScratch, GetStyle(state), _stateScratch); // ⊕ Off/state
                    UIShapeStyle.Merge(_stateScratch, on, _onScratch);                // ⊕ On/Normal
                    UIShapeStyle.Merge(_onScratch, GetOnStyle(state), result);        // ⊕ On/state
                }
            }
            else if (state == VisualState.Normal) result.SetValues(_baseScratch);
            else UIShapeStyle.Merge(_baseScratch, GetStyle(state), result); // ⊕ state overrides
        }

        // Builds _output (what the renderers draw) from the live fields plus the active state.
        // Called at the render sync point, after the Animator has written its values for the frame,
        // so animation drives the base and state overrides layer on top with priority.
        void ComposeOutput()
        {
            // no transitions (or edit mode): output is exactly the authored/animated base
            if (!Application.isPlaying || selectableButton == null || !_hasState)
            {
                _output.CopyFrom(this);
            }
            else
            {
                ComposeStateInto(_state, _stateOn, _target);

                if (_animating) UIShapeStyle.ApplyBlend(_from, _target, _t, _tOver, _output);
                else _output.SetValues(_target);
            }

#if UNITY_EDITOR
            // editor state preview is layered on here rather than through the serialized fields
            if (_editorPreviewActive) _output.SetValues(_editorPreviewStyle);
#endif

            // after the preview, so it resolves the ramp that is actually going to be drawn, and
            // before IsSlotEnabled asks IsInnerShadowMerged about it
            RefreshFillRampShape(_output);

            ApplyStateTransform();
            ApplyStateTexts();
        }

        // ---------- per-state transform (offset / Z rotation / XY scale) ----------

        // The Rect Transform's authored values, captured the moment a state first moves the shape.
        // NonSerialized on purpose: this is a runtime/preview restore point, never scene data.
        [System.NonSerialized] bool _transformOwned;
        [System.NonSerialized] Vector2 _transformBasePosition;
        [System.NonSerialized] float _transformBaseRotation;
        [System.NonSerialized] Vector3 _transformBaseScale;
        [System.NonSerialized] Vector2 _transformBaseSizeDelta;
        // What the last frame ADDED to the size. The resting rect is the current one minus this, so a
        // parent that resizes the shape mid-fade cannot make the resting size drift.
        [System.NonSerialized] Vector2 _transformAppliedSize;

        // What we last WROTE, per property. Anything the Rect Transform holds that is not this came
        // from another writer, and RebaseFromForeignWrites treats it as the new resting value.
        [System.NonSerialized] Vector2 _lastPosition;
        [System.NonSerialized] Vector2 _lastSizeDelta;
        [System.NonSerialized] Vector3 _lastScale;
        [System.NonSerialized] float _lastRotation;

        /// <summary>
        /// Pushes the composed transform deltas onto the Rect Transform, or hands it back when they
        /// are neutral. The component only OWNS the transform while a state actually moves the shape;
        /// at rest it never writes, so layout groups, Animators and tweens keep full control and the
        /// authored values stay the baseline the deltas are measured from.
        /// </summary>
        void ApplyStateTransform()
        {
            Vector2 offset = _output.transformOffset;
            Vector2 size = _output.transformSize;
            float rotation = _output.transformRotation;
            Vector2 scale = _output.transformScale;
            bool neutral = offset == Vector2.zero && size == Vector2.zero
                           && rotation == 0f && scale == Vector2.one;

            if (neutral)
            {
                ReleaseStateTransform();
                return;
            }

            var rt = (RectTransform)transform;
            if (!_transformOwned)
            {
                // first frame of ownership: remember what to hand back. While owned the baseline is
                // NOT re-read - reading it back would fold our own delta in and compound it per frame.
                _transformBasePosition = rt.anchoredPosition;
                _transformBaseRotation = rt.localEulerAngles.z;
                _transformBaseScale = rt.localScale;
                _transformBaseSizeDelta = rt.sizeDelta;
                _transformAppliedSize = Vector2.zero;
                _lastPosition = _transformBasePosition;
                _lastSizeDelta = _transformBaseSizeDelta;
                _lastScale = _transformBaseScale;
                _lastRotation = _transformBaseRotation;
                _transformOwned = true;
            }
            else RebaseFromForeignWrites(rt);

            // The rect grows away from the PIVOT on its own, with no correction here: anchoredPosition
            // holds the pivot against the anchor, so widening only moves the edges the pivot is not on
            // (pivot.x 0 keeps the left edge still). True under stretch anchors as well, where sizeDelta
            // is the size ON TOP of the anchored span. A shrink past the resting size would turn the
            // rect inside out, so it clamps - an Elastic or Back undershoot reaches here.
            Vector2 resting = rt.rect.size - _transformAppliedSize;
            size = new Vector2(Mathf.Max(size.x, -resting.x), Mathf.Max(size.y, -resting.y));

            Vector2 position = _transformBasePosition + offset;
            Vector2 sizeDelta = _transformBaseSizeDelta + size;
            float angle = _transformBaseRotation + rotation;
            var target = new Vector3(_transformBaseScale.x * scale.x,
                _transformBaseScale.y * scale.y, _transformBaseScale.z);

            // only write on a real change: an unchanged state must not dirty the transform (which
            // would re-run layout) every frame
            if (rt.anchoredPosition != position) rt.anchoredPosition = position;
            if (rt.sizeDelta != sizeDelta) rt.sizeDelta = sizeDelta;
            _transformAppliedSize = size;
            if (rt.localScale != target) rt.localScale = target;
            Vector3 euler = rt.localEulerAngles;
            if (!Mathf.Approximately(Mathf.DeltaAngle(euler.z, angle), 0f))
                rt.localEulerAngles = new Vector3(euler.x, euler.y, angle);

            // Read the values BACK rather than storing what we asked for. anchoredPosition is derived
            // from localPosition and the parent's anchor rect, so it does not always return bit for
            // bit what was written, and euler angles round trip through a quaternion. Storing the
            // request made RebaseFromForeignWrites read that noise as somebody else's write, which
            // folded the state's own offset into the baseline: the shape then jumped by one offset,
            // several times a second, on a shape that was moving AND resizing inside a layout group.
            // Comparing like with like removes the whole class of false positives, with no tolerance
            // to tune and no real write missed however small it is.
            _lastPosition = rt.anchoredPosition;
            _lastSizeDelta = rt.sizeDelta;
            _lastScale = rt.localScale;
            _lastRotation = rt.localEulerAngles.z;

            BuildRaycastUndo(offset, rotation, scale);
        }

        /// <summary>
        /// Hands the baseline back to whatever else has written the Rect Transform since our last
        /// write. A layout group rewrites the position and size it controls every time it re-runs; an
        /// Animator, a tween or the user can move the shape as well. That value IS the shape's new
        /// resting value, so the state's delta is measured from it instead of from a stale capture.
        /// </summary>
        /// <remarks>
        /// Per component, and against the values read back after our own last write (see there), so a
        /// difference can only be somebody else's write. Rotation still compares with a tolerance,
        /// because an angle read back can also be the same direction a turn away. An axis whose size
        /// was overwritten has none of our delta left in the rect any more, which is what
        /// _transformAppliedSize measures, so it is cleared with it.
        /// </remarks>
        void RebaseFromForeignWrites(RectTransform rt)
        {
            Vector2 pos = rt.anchoredPosition;
            if (pos.x != _lastPosition.x) _transformBasePosition.x = pos.x;
            if (pos.y != _lastPosition.y) _transformBasePosition.y = pos.y;

            Vector2 sizeDelta = rt.sizeDelta;
            if (sizeDelta.x != _lastSizeDelta.x)
            {
                _transformBaseSizeDelta.x = sizeDelta.x;
                _transformAppliedSize.x = 0f;
            }
            if (sizeDelta.y != _lastSizeDelta.y)
            {
                _transformBaseSizeDelta.y = sizeDelta.y;
                _transformAppliedSize.y = 0f;
            }

            Vector3 scale = rt.localScale;
            if (scale != _lastScale) _transformBaseScale = scale;

            float z = rt.localEulerAngles.z;
            if (Mathf.Abs(Mathf.DeltaAngle(z, _lastRotation)) > 0.001f) _transformBaseRotation = z;
        }

        /// <summary>
        /// Called by Unity's layout system, never by you: it re-applies the state's transform on top of
        /// whatever a parent layout group has just written.
        /// </summary>
        /// <remarks>
        /// uGUI runs the layout controllers on a parent BEFORE the ones on its children, so this lands
        /// after the group has placed and sized the shape, in every layout pass including
        /// ForceRebuildLayoutImmediate.
        ///
        /// The canvas pass alone could not hold the shape in place, because it only composes while
        /// _dirty is set. A group rewrites the rect whenever anything in its list changes, and once a
        /// transition has settled nothing marks the shape dirty again, so the group's values simply
        /// stood: permanently for an offset, which changes no rect and so raises no dimensions-changed
        /// callback at all, and as a one-frame flicker for a size, which does. That is the reported
        /// bug. This hook re-applies on every layout pass instead, dirty or not.
        ///
        /// Writing here also puts the new rect in place BEFORE the graphic rebuild of the same pass,
        /// so the effect quads mesh to the size they are about to be drawn at. It does NOT stop the
        /// canvas pass from marking the layout dirty as a shape animates: a rect that moves every frame
        /// still queues one layout root per frame, exactly as it did before. Measured, not assumed.
        ///
        /// ILayoutSelfController rather than a plain ILayoutController: a shape that is ALSO a layout
        /// group has to settle its own rect before that group measures its children against it.
        /// </remarks>
        public void SetLayoutHorizontal()
        {
            if (_transformOwned) ApplyStateTransform();
        }

        /// <inheritdoc cref="SetLayoutHorizontal"/>
        public void SetLayoutVertical()
        {
            if (_transformOwned) ApplyStateTransform();
        }

        // ---------- keeping the hit area still while a state moves the shape ----------

        // Maps a point in the shape's CURRENT local space back to where it sits in the shape's RESTING
        // local space, as a 2x2 matrix plus a translation. Only valid while _raycastUndoActive.
        [System.NonSerialized] bool _raycastUndoActive;
        [System.NonSerialized] float _undoM00, _undoM01, _undoM10, _undoM11;
        [System.NonSerialized] Vector2 _undoTranslation;
        [System.NonSerialized] Vector4 _raycastRestingPadding;

        /// <summary>
        /// How far the resting shape reaches outside the CURRENT rect, per side, as a Graphic
        /// raycastPadding (left, bottom, right, top; components are always &lt;= 0, which GROWS the
        /// rect). UGUI gates the raycast on the plain rect before any filter runs, so without this the
        /// resting half of the union would be rejected before the shape test ever sees it.
        /// </summary>
        internal Vector4 RaycastRestingPadding => _raycastRestingPadding;

        /// <summary>
        /// The shape's own composed shear and taper, for the renderer that carries the raycast.
        /// </summary>
        /// <remarks>
        /// Asked for here rather than read off the hosting slot's EffectParams: a slot may legitimately
        /// zero its own tangents (Aspect Fit and the hit-test quad both do), and the raycast rectangle
        /// has to grow by the shape's REAL overhang whichever slot happens to be the pointer target.
        /// </remarks>
        internal void RaycastSkew(out float shear, out float taper, out SkewAxis axis)
        {
            SkewTangents(_output, out shear, out taper);
            axis = _output.skewAxis;
            taper = ClampTaper(taper, axis);
        }

        /// <summary>
        /// Builds the current-to-resting map from the captured baseline and the composed delta.
        /// </summary>
        /// <remarks>
        /// A local point L sits at localPosition + R(angle)*S(scale)*L in the parent. Writing that for
        /// the resting and the moved transform and equating the two parent positions gives
        /// L_rest = S(sB)^-1*R(-thetaB)*offset + S(sB)^-1*R(rotDelta)*S(sB*scaleDelta) * L_cur.
        /// The offset is an anchoredPosition delta, which is a plain parent-space translation, so it
        /// carries over unchanged. A size delta has no part in the map: the rect grows away from the
        /// pivot, which IS the local origin, so both spaces still share it - only the extents differ,
        /// and those reach the test through RestingRect. A zero base scale is not invertible; the map
        /// is then dropped and hit-testing falls back to the current shape alone.
        /// </remarks>
        void BuildRaycastUndo(Vector2 offset, float rotation, Vector2 scale)
        {
            float bsx = _transformBaseScale.x, bsy = _transformBaseScale.y;
            if (Mathf.Abs(bsx) < 1e-6f || Mathf.Abs(bsy) < 1e-6f)
            {
                ClearRaycastUndo();
                return;
            }

            float cd = Mathf.Cos(rotation * Mathf.Deg2Rad), sd = Mathf.Sin(rotation * Mathf.Deg2Rad);
            // S(sB)^-1 * R(rotDelta) * S(sB * scaleDelta)
            _undoM00 = (cd * bsx * scale.x) / bsx;
            _undoM01 = (-sd * bsy * scale.y) / bsx;
            _undoM10 = (sd * bsx * scale.x) / bsy;
            _undoM11 = (cd * bsy * scale.y) / bsy;

            // S(sB)^-1 * R(-thetaB) * offset
            float cb = Mathf.Cos(-_transformBaseRotation * Mathf.Deg2Rad);
            float sb = Mathf.Sin(-_transformBaseRotation * Mathf.Deg2Rad);
            _undoTranslation = new Vector2((cb * offset.x - sb * offset.y) / bsx,
                                           (sb * offset.x + cb * offset.y) / bsy);
            _raycastUndoActive = true;
            _raycastRestingPadding = ComputeRestingPadding();
        }

        void ClearRaycastUndo()
        {
            _raycastUndoActive = false;
            _raycastRestingPadding = Vector4.zero;
        }

        /// <summary>
        /// Where the shape RESTS, in its own local space: the current rect with a state's size delta
        /// taken back out. Built the way Unity builds rect itself, and equal to it at rest.
        /// </summary>
        Rect RestingRect()
        {
            var rt = (RectTransform)transform;
            Vector2 size = rt.rect.size - _transformAppliedSize;
            Vector2 pivot = rt.pivot;
            return new Rect(-pivot.x * size.x, -pivot.y * size.y, size.x, size.y);
        }

        Vector2 MapCurrentToResting(Vector2 local) => new Vector2(
            _undoTranslation.x + _undoM00 * local.x + _undoM01 * local.y,
            _undoTranslation.y + _undoM10 * local.x + _undoM11 * local.y);

        /// <summary>
        /// The resting rect's four corners pushed back into current local space (the inverse of
        /// <see cref="MapCurrentToResting"/>), reduced to how far their bounds overhang the rect.
        /// </summary>
        Vector4 ComputeRestingPadding()
        {
            float det = _undoM00 * _undoM11 - _undoM01 * _undoM10;
            if (Mathf.Abs(det) < 1e-9f) return Vector4.zero;
            float i00 = _undoM11 / det, i01 = -_undoM01 / det;
            float i10 = -_undoM10 / det, i11 = _undoM00 / det;

            Rect r = ((RectTransform)transform).rect;   // where the shape is drawn now
            Rect rest = RestingRect();                  // and where it rests: the same rect unless a
                                                        // state changes the size
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                float rx = (i == 0 || i == 1) ? rest.xMin : rest.xMax;
                float ry = (i == 0 || i == 3) ? rest.yMin : rest.yMax;
                float dx = rx - _undoTranslation.x, dy = ry - _undoTranslation.y;
                float cx = i00 * dx + i01 * dy, cy = i10 * dx + i11 * dy;
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cy < minY) minY = cy;
                if (cy > maxY) maxY = cy;
            }

            // padding insets the rect, so an overhang has to come out negative
            return new Vector4(Mathf.Min(0f, minX - r.xMin), Mathf.Min(0f, minY - r.yMin),
                               Mathf.Min(0f, r.xMax - maxX), Mathf.Min(0f, r.yMax - maxY));
        }

        /// <summary>
        /// Restores the authored Rect Transform values and drops ownership. Safe to call at any time:
        /// it does nothing unless a state actually moved the shape.
        /// </summary>
        internal void ReleaseStateTransform()
        {
            ClearRaycastUndo();
            if (!_transformOwned) return;
            _transformOwned = false;
            _transformAppliedSize = Vector2.zero;
            if (this == null) return;
            var rt = (RectTransform)transform;
            rt.anchoredPosition = _transformBasePosition;
            rt.sizeDelta = _transformBaseSizeDelta;
            rt.localScale = _transformBaseScale;
            Vector3 euler = rt.localEulerAngles;
            rt.localEulerAngles = new Vector3(euler.x, euler.y, _transformBaseRotation);
        }

        // ---------- soft mask (analytic rounded clip of child Images) ----------

        /// <summary>
        /// This mask's clip material for adopted Images and RawImages. One per mask, not one per
        /// scene: it carries the mask's own shape as material properties.
        /// </summary>
        public Material SoftClipMaterial
        {
            get
            {
                Shader shader = softClipShader != null ? softClipShader : Shader.Find(SoftClipShaderName);
                return shader == null ? null : OwnedClipContext.ImageMaterial(shader);
            }
        }

        // hand this element's rounded shape to its own clip context, which pushes it onto the
        // materials its clipped children render with. UGUI bakes vertex positions into the ROOT
        // canvas's local space (the same space RectMask2D clips in - verified against
        // RectMask2D.canvasRect), so the shape is expressed there: correct across CanvasScaler
        // scaling and nested canvases, unlike world or nearest-canvas.
        void PublishSoftClip()
        {
            Canvas root = GetComponentInParent<Canvas>();
            if (root == null) return;
            Transform ct = root.rootCanvas.transform;

            var rt = (RectTransform)transform;
            rt.GetWorldCorners(_worldCorners);
            Vector2 min = ct.InverseTransformPoint(_worldCorners[0]);
            Vector2 max = min;
            for (int i = 1; i < 4; i++)
            {
                Vector2 p = ct.InverseTransformPoint(_worldCorners[i]);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            Vector2 center = (min + max) * 0.5f;
            Vector2 half = (max - min) * 0.5f;

            Vector2 localSize = rt.rect.size;
            float scaleX = localSize.x > 0.0001f ? (half.x * 2f) / localSize.x : 1f; // local -> root-canvas units
            float scaleY = localSize.y > 0.0001f ? (half.y * 2f) / localSize.y : 1f;

            // Padding insets the clip area per side (positive = inset, like RectMask2D; negative grows
            // it). Asymmetric padding shifts the centre as well as shrinking the half size. It is folded
            // into the published rect here, BEFORE the radii, skew and cull rect are derived, so all of
            // them inherit it for free - and so a padded mask needs no extra shader work at all.
            // The half size must never reach 0: `_RoundedClipRect.z > 0` is the "clip active" gate in
            // every consumer, so a fully collapsed rect would switch masking OFF instead of hiding
            // everything. Clamp to a hair above zero.
            if (maskingPadding != Vector4.zero)
            {
                float px = (maskingPadding.x + maskingPadding.y) * 0.5f * scaleX;
                float py = (maskingPadding.z + maskingPadding.w) * 0.5f * scaleY;
                center.x += (maskingPadding.x - maskingPadding.y) * 0.5f * scaleX;
                center.y += (maskingPadding.w - maskingPadding.z) * 0.5f * scaleY;
                half.x = Mathf.Max(half.x - px, 0.0001f);
                half.y = Mathf.Max(half.y - py, 0.0001f);
            }

            Vector4 radii = GetCornerRadii(localSize) * scaleX;

            // publish the mask's corner style and skew so child Images / TMP / UIShapes clip to the
            // actual chamfered / squircled / slanted shape. Skew is a shear in the mask's LOCAL space;
            // expressed in the axis-aligned root-canvas space the clip runs in, the tangent scales by
            // scaleX/scaleY. The squircle publishes its exponent alongside the style - a uniform, so
            // the clip consumers need no packing (contrast the shape's own quads, which carry the
            // squareness in uv1.x).
            float style = _output.cornerStyle == CornerStyle.Octagonal ? 1f
                : _output.cornerStyle == CornerStyle.Squircle ? 2f : 0f;
            SkewTangents(_output, out float localTan, out float localTaper);
            localTaper = ClampTaper(localTaper, _output.skewAxis);
            // The taper is a RATIO (half-width per half-width), so unlike the shear tangent it is
            // already scale-free - it needs no scaleX/scaleY conversion, only a sign. z carries it,
            // and w says which axis it applies to, so the clip blocks can undo the same trapezoid the
            // mask draws. z stays 0 for a plain shear, which keeps every existing mask on the old
            // two-line inverse-shear path.
            Vector4 skew = _output.skewAxis == SkewAxis.Horizontal
                ? new Vector4(localTan * scaleX / Mathf.Max(scaleY, 0.0001f), 0f, localTaper, 0f)
                : new Vector4(0f, localTan * scaleY / Mathf.Max(scaleX, 0.0001f), localTaper, 1f);

            SoftClipContext ctx = OwnedClipContext;
            // per-side falloff, converted to the same root-canvas units the clip runs in. Negative
            // values are meaningless (a fade cannot start outside the clip), so they clamp to 0.
            ctx.SetPayload(
                new Vector4(center.x, center.y, half.x, half.y),
                radii,
                style,
                SquircleExponent(_output.cornerSquareness),
                skew,
                new Vector4(
                    Mathf.Max(maskingSoftness.x, 0f) * scaleX, Mathf.Max(maskingSoftness.y, 0f) * scaleX,
                    Mathf.Max(maskingSoftness.z, 0f) * scaleY, Mathf.Max(maskingSoftness.w, 0f) * scaleY));

            // cache the mask's rect in the SAME root-canvas local space MaskableGraphic.Cull tests
            // against, so children fully outside the mask can be culled like RectMask2D does. A skewed
            // mask renders as a parallelogram that overhangs its upright rect, so grow the rect to the
            // parallelogram's AABB (overhang = |canvas tangent| * the perpendicular half-extent) - never
            // cull a child that sits in the slanted overhang. Octagon corners cut inward, so the upright
            // rect is already a safe over-estimate there.
            // A taper leans the two edges by different amounts, so the overhang has to assume the
            // steeper of them: |shear| + |taper|, matching the padding and the child cull margin.
            float ohx = (Mathf.Abs(skew.x) + (skew.w < 0.5f ? Mathf.Abs(localTaper) : 0f)) * half.y;
            float ohy = (Mathf.Abs(skew.y) + (skew.w < 0.5f ? 0f : Mathf.Abs(localTaper))) * half.x;
            ctx.cullRect = new Rect(center.x - half.x - ohx, center.y - half.y - ohy,
                (half.x + ohx) * 2f, (half.y + ohy) * 2f);
            ctx.cullRectValid = true;
        }

        // this mask stops masking: restore its adopted children first (they must get their own
        // materials back before ours are destroyed), then release everything it created. Per-mask
        // materials are unbounded over a session, unlike the renderer's process-wide static tables,
        // so skipping this leaks on every closed dropdown and every domain reload.
        void ReleaseOwnedClipContext()
        {
            if (_clipOwned == null) return;
            _clipOwned.Dispose();
            _clipOwned = null;
        }

        // Assign the shared soft-clip material to descendant graphics of one type (skipping
        // custom-material ones), so they are clipped analytically instead of by a stencil. A cheap
        // re-scan runs only when the descendant count changed. RawImage is a sibling of Image, not a
        // subclass, so it needs its own scan; the material samples _MainTex for both.
        void ScanSoftClip<T>(List<T> scratch, ref int count) where T : MaskableGraphic
        {
            GetComponentsInChildren(true, scratch);
            if (scratch.Count != count)
            {
                Material mat = SoftClipMaterial;
                if (mat != null)
                {
                    count = scratch.Count;
                    foreach (T g in scratch) AdoptSoftClipTarget(g, mat);
                }
            }
            scratch.Clear(); // do not hold component references between frames
        }

        // swap one graphic's default material for the soft-clip material (both Image and RawImage);
        // custom-material graphics are skipped - the clip works by replacing the material
        void AdoptSoftClipTarget(MaskableGraphic g, Material mat)
        {
            if (IsSoftClipped(g)) return; // already handled
            Material existing = g.material;
            // Already carrying OUR clip material but not tracked: an orphan left by a domain reload,
            // an undo, or an editor duplicate. Re-track it rather than reading it as a custom-material
            // graphic and skipping - skipping leaves it clipped with nothing able to restore it.
            // Adoption only ever happens on a graphic that had no custom material, so null (meaning
            // "use defaultMaterial") is by construction the right original to record.
            bool orphan = existing == mat;
            if (orphan) existing = null;
            // only adopt graphics with no custom material (material getter returns defaultMaterial then)
            else if (existing != null && existing != g.defaultMaterial) return;

            _softClipTargets.Add(new SoftClipTarget
            {
                graphic = g,
                originalMaterial = existing,
                // an orphan's maskable was already forced false by the adoption we lost track of, so
                // reading it back would record OUR value as the original; true is both the default and
                // what adoption always overwrote
                originalMaskable = orphan || g.maskable
            });
            g.material = mat;
            // The soft clip normally replaces stencil clipping, so maskable goes off to avoid a hard
            // double-clip. NOT when a stencil mask sits between this graphic and us, though: that mask
            // is a separate, closer clip the content genuinely needs, and switching maskable off makes
            // Unity ignore it. A dropdown (Simple mask) inside a scroll view (Soft mask) is the case -
            // its rows stopped being clipped to the open list.
            if (!HasStencilMaskBetween(g.transform)) g.maskable = false;
        }

        // Any enabled Mask / RectMask2D between `child` and this shape.
        // Deliberately tests the COMPONENT, not Mask.MaskEnabled(): that also requires the GameObject
        // to be active, and the case this exists for is a dropdown template, which is inactive until
        // it opens. Reading it as "no mask here" switched maskable off on the template's contents, and
        // every row cloned from it then inherited that and ignored the mask once the list did open.
        bool HasStencilMaskBetween(Transform child)
        {
            for (Transform t = child; t != null && t != transform; t = t.parent)
            {
                if (t.TryGetComponent(out Mask m) && m.enabled) return true;
                if (t.TryGetComponent(out RectMask2D r) && r.enabled) return true;
            }
            return false;
        }

        bool IsSoftClipped(MaskableGraphic g)
        {
            for (int i = 0; i < _softClipTargets.Count; i++)
                if (_softClipTargets[i].graphic == g) return true;
            return false;
        }

        void RestoreSoftClipTargets()
        {
            foreach (SoftClipTarget t in _softClipTargets)
            {
                if (t.graphic == null) continue;
                t.graphic.material = t.originalMaterial;
                t.graphic.maskable = t.originalMaskable;
                Uncull(t.graphic); // it renders normally outside the mask again
            }
            _softClipTargets.Clear();
            _softClipChildCount = -1;
            _softClipRawCount = -1;
        }

    #if UISHAPES_TMP
        // ---------- TMP soft clip (compiled only when a TMP package is present) ----------

        // a clip variant inherits atlas, properties and keywords from the text's material by
        // name; cached per source material so texts sharing a preset batch. Cached variants are
        // re-synced on every render-material resolve, so live edits to a preset carry over.
        // The cache lives on THIS mask's clip context, so two masks give the same source material two
        // variants - that is the point, each carries its own mask's shape.
        internal Material GetTMPClipVariant(Material original)
        {
            if (original == null) return null;
            // Already a clip variant: either ours (this mask resolving the same text twice) or another
            // mask's. Either way, substituting again would clone a variant into a variant, so leave it.
            // A text has at most one modifier component, so the only way to get here is a nested mask
            // also claiming this text - the inner one wins, matching the nearest-ancestor rule.
            if (original.shader != null && original.shader.name == SoftClipTMPShaderName)
                return original;

            Shader clipShader = softClipTMPShader != null
                ? softClipTMPShader
                : Shader.Find(SoftClipTMPShaderName);
            return OwnedClipContext.TMPVariant(original, clipShader);
        }

        void RefreshSoftClipTMPTargets(List<TMPro.TextMeshProUGUI> texts)
        {
            _softClipTMPCount = texts.Count;
            foreach (TMPro.TextMeshProUGUI text in texts)
            {
                if (IsTMPClipped(text)) continue;

                // Reuse a modifier already on the object instead of stacking a second one. Its
                // presence also means this text was adopted before and we lost track of it (a
                // domain reload, an undo, an editor duplicate) - the modifier is the TMP side's
                // orphan marker, exactly like the swapped material is on the Image side.
                SoftClipTMPModifier modifier = AttachTMPModifier(text, out bool orphan);

                _softClipTMPTargets.Add(new SoftClipTMPTarget
                {
                    text = text,
                    modifier = modifier,
                    // an orphan's maskable was already forced false by the adoption we lost track
                    // of, so reading it back would record OUR value as the original - and restoring
                    // it would then latch the text out of every Mask and RectMask2D for good. True
                    // is both the default and the only value adoption ever overwrites.
                    originalMaskable = orphan || text.maskable
                });
                // same rule as AdoptSoftClipTarget: keep maskable when a nearer stencil mask needs it
                if (!HasStencilMaskBetween(text.transform)) text.maskable = false;
                text.SetMaterialDirty(); // re-resolve the render material through the modifier
            }
        }

        // the text's modifier, reused when one is already on the object, claimed by this mask
        SoftClipTMPModifier AttachTMPModifier(TMPro.TextMeshProUGUI text, out bool existed)
        {
            existed = text.gameObject.TryGetComponent(out SoftClipTMPModifier modifier);
            if (!existed) modifier = text.gameObject.AddComponent<SoftClipTMPModifier>();
            modifier.owner = this;
            modifier.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
            return modifier;
        }

        bool IsTMPClipped(TMPro.TextMeshProUGUI text)
        {
            for (int i = 0; i < _softClipTMPTargets.Count; i++)
                if (_softClipTMPTargets[i].text == text) return true;
            return false;
        }

        void RestoreSoftClipTMPTargets()
        {
            foreach (SoftClipTMPTarget t in _softClipTMPTargets)
            {
                if (t.modifier != null) DestroyTMPModifier(t.modifier);
                if (t.text == null) continue;
                t.text.maskable = t.originalMaskable;
                Uncull(t.text); // un-cull before the rebuild so a scrolled-off text reappears
                t.text.SetMaterialDirty();
            }
            _softClipTMPTargets.Clear();
            _softClipTMPCount = -1;
        }

        static void DestroyTMPModifier(SoftClipTMPModifier modifier)
        {
            if (Application.isPlaying)
            {
                // destroyed end of frame; until then the variant renders unclipped because the
                // mask has already cleared the clip globals, so there is no visible pop
                Destroy(modifier);
                return;
            }
    #if UNITY_EDITOR
            // deferred: immediate destroy is illegal while the hierarchy is being (de)activated
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (modifier == null) return;
                Graphic graphic = modifier.GetComponent<Graphic>();
                DestroyImmediate(modifier);
                if (graphic != null) graphic.SetMaterialDirty();
            };
    #endif
        }

    #if UNITY_EDITOR
        // The inline material editor shown for a selected soft-masked text binds to the runtime
        // clip variant (that's what the CanvasRenderer carries). TMP's shader GUI raises this
        // event on every material edit; write the change through to the source material so it
        // lands in the user's preset (and isn't stomped by the next forward re-sync).
        [UnityEditor.InitializeOnLoadMethod]
        static void HookTMPMaterialEdits()
        {
            TMPro.TMPro_EventManager.MATERIAL_PROPERTY_EVENT.Add(OnTMPMaterialEdited);
        }

        static void OnTMPMaterialEdited(bool changed, Material mat)
        {
            Material source = SoftClipContext.FindTMPSource(mat);
            if (source == null) return;
            source.CopyPropertiesFromMaterial(mat);
            source.shaderKeywords = mat.shaderKeywords;
            UnityEditor.EditorUtility.SetDirty(source); // persist edits into the preset asset
        }
    #endif
    #endif

    #if UNITY_EDITOR
        // An undo/redo restores the SERIALIZED state of the scene - including the `material` field we
        // swapped onto every adopted child - but it cannot touch our runtime bookkeeping, which still
        // lists those children as adopted. AdoptSoftClipTarget then skips them (IsSoftClipped short-
        // circuits), so the swap is never re-applied and the mask silently stops clipping until the
        // child count happens to change. Re-assert the adoption after every undo/redo instead.
        [UnityEditor.InitializeOnLoadMethod]
        static void HookUndoRedo()
        {
            UnityEditor.Undo.undoRedoPerformed -= ReassertSoftClipAfterUndo;
            UnityEditor.Undo.undoRedoPerformed += ReassertSoftClipAfterUndo;
        }

        static void ReassertSoftClipAfterUndo()
        {
            // editor-only and once per undo, so the allocating scan is fine here
            foreach (UIShape s in Resources.FindObjectsOfTypeAll<UIShape>())
            {
                if (s == null || !s.gameObject.scene.IsValid()) continue; // skip prefab-asset copies
                s.ReassertSoftClipTargets();
            }
        }

        void ReassertSoftClipTargets()
        {
            // forget the cached scan counts as well, so children the undo added or removed are picked
            // up on the next frame even when the count happens to come out the same
            _softClipChildCount = -1;
            _softClipRawCount = -1;
        #if UISHAPES_TMP
            _softClipTMPCount = -1;
        #endif
            _dirty = true;

            if (maskingMode != MaskingMode.Soft) return;
            Material mat = SoftClipMaterial;
            if (mat == null) return;
            for (int i = _softClipTargets.Count - 1; i >= 0; i--)
            {
                MaskableGraphic g = _softClipTargets[i].graphic;
                if (g == null) { _softClipTargets.RemoveAt(i); continue; } // undone into non-existence
                // originalMaterial was captured at adoption and stays valid, so restoring still works
                if (g.material != mat) g.material = mat;
                if (g.maskable) g.maskable = false;
            }

        #if UISHAPES_TMP
            // Same hole on the TMP side: RefreshSoftClipTMPTargets skips any text already in the list,
            // so if an undo rewinds the object's component list and takes the hidden (DontSave)
            // modifier with it - or just restores maskable - that text silently stops being clipped
            // and never recovers. Put the modifier back rather than re-adopting, so the recorded
            // originalMaskable stays the one captured before we ever touched it.
            for (int i = _softClipTMPTargets.Count - 1; i >= 0; i--)
            {
                SoftClipTMPTarget t = _softClipTMPTargets[i];
                if (t.text == null) { _softClipTMPTargets.RemoveAt(i); continue; }
                if (t.modifier == null)
                {
                    t.modifier = AttachTMPModifier(t.text, out bool _);
                    _softClipTMPTargets[i] = t;
                }
                else if (t.modifier.owner != this)
                {
                    t.modifier.owner = this;
                }
                if (t.text.maskable) t.text.maskable = false;
                t.text.SetMaterialDirty(); // re-resolve the render material through the modifier
            }
        #endif
        }

        // `maskable` is a SERIALIZED field, so the value adoption forces off is written into the
        // scene or prefab the next time it is saved - and then it outlives the mask. On reload the
        // orphan markers are gone (the clip material is HideAndDontSave and comes back null, the
        // TMP modifier is DontSave and is simply not there), so the next adoption reads our own
        // false back as "the original" and restoring never turns masking on again: the graphic
        // silently stops responding to every Mask and RectMask2D - which is how a soft-masked TMP
        // ends up ignoring Simple masking. Put the originals back for the duration of the save so
        // the flag never reaches disk. Nothing else adoption touches is serializable, and maskable
        // is inert while a graphic is soft-clipped, so this is invisible.
        [UnityEditor.InitializeOnLoadMethod]
        static void HookSaves()
        {
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving -= OnSceneSaving;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += OnSceneSaving;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
            UnityEditor.SceneManagement.PrefabStage.prefabSaving -= OnPrefabSaving;
            UnityEditor.SceneManagement.PrefabStage.prefabSaving += OnPrefabSaving;
            UnityEditor.SceneManagement.PrefabStage.prefabSaved -= OnPrefabSaved;
            UnityEditor.SceneManagement.PrefabStage.prefabSaved += OnPrefabSaved;
        }

        static void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path) => BeforeSave();
        static void OnSceneSaved(UnityEngine.SceneManagement.Scene scene) => AfterSave();
        static void OnPrefabSaving(GameObject root) => BeforeSave();
        static void OnPrefabSaved(GameObject root) => AfterSave();

        // Everything that has written a SERIALIZED field on somebody else's component hands it back
        // for the duration of the save, so our value can never reach disk and become their baseline.
        static void BeforeSave()
        {
            SetAdoptedMaskable(true);
            SetTextsSuspendedAll(true);
        }

        // Text Transitions own the labels' fontStyle, which is serialized - the same hazard maskable
        // has. A save is synchronous, so nothing renders while the labels sit on their own values.
        static void SetTextsSuspendedAll(bool suspended)
        {
            foreach (UIShape s in Resources.FindObjectsOfTypeAll<UIShape>())
                if (s != null) s.SetTextsSuspended(suspended);
        }

        // Restore our maskable values, then hand every mask its clip shape back: the save resets the
        // TMP clip variant's properties to the shader defaults (see SoftClipContext.RepublishAll), and
        // nothing dirties the text afterwards, so without this a soft-masked label renders unclipped
        // until something else happens to re-resolve its material.
        static void AfterSave()
        {
            SetAdoptedMaskable(false);
            SetTextsSuspendedAll(false);
            SoftClipContext.RepublishAll();
        }

        // restore: hand every adopted child its own maskable back; otherwise re-force ours. Applied
        // to all masks rather than just the scene being written - a save is synchronous, so nothing
        // renders in between, and it keeps a mask that spans scenes (or a prefab stage) from
        // slipping through. Editor-only and once per save, so the allocating scan is fine here.
        static void SetAdoptedMaskable(bool restore)
        {
            foreach (UIShape s in Resources.FindObjectsOfTypeAll<UIShape>())
            {
                if (s == null) continue;
                // The re-force must apply the SAME rule adoption does, not a blanket false: a child
                // that sits under a nested stencil mask keeps its maskable, and stamping it off here
                // silently undid that on the next scene save.
                for (int i = 0; i < s._softClipTargets.Count; i++)
                {
                    MaskableGraphic g = s._softClipTargets[i].graphic;
                    if (g == null) continue;
                    g.maskable = (restore || s.HasStencilMaskBetween(g.transform))
                        && s._softClipTargets[i].originalMaskable;
                }
            #if UISHAPES_TMP
                for (int i = 0; i < s._softClipTMPTargets.Count; i++)
                {
                    TMPro.TextMeshProUGUI t = s._softClipTMPTargets[i].text;
                    if (t == null) continue;
                    t.maskable = (restore || s.HasStencilMaskBetween(t.transform))
                        && s._softClipTMPTargets[i].originalMaskable;
                }
            #endif
            }
        }
    #endif

        void UpdateSoftMask()
        {
            // one choke point for "started / stopped soft masking", whatever caused it (the inspector,
            // the script API, an animated style). Descendants cache which mask is above them, so a mask
            // switching on has to tell them to look again.
            bool masking = maskingMode == MaskingMode.Soft;
            if (masking != _wasSoftMasking)
            {
                _wasSoftMasking = masking;
                InvalidateDescendantClipCaches();
            }

            if (masking)
            {
                ScanSoftClip(s_imageScratch, ref _softClipChildCount);
                ScanSoftClip(s_rawImageScratch, ref _softClipRawCount);
    #if UISHAPES_TMP
                GetComponentsInChildren(true, s_tmpScratch);
                if (s_tmpScratch.Count != _softClipTMPCount)
                    RefreshSoftClipTMPTargets(s_tmpScratch);
                s_tmpScratch.Clear();
    #endif
    #if UISHAPES_TMP
                // Self-heal a lost modifier. It is a hidden DontSave component, so plenty of editor
                // operations (undo, a deferred stale-copy cleanup, a component reset) can take it off
                // a text this mask still tracks - and then the text renders unclipped forever, because
                // the count-gated rescan skips anything already in the list. Costs one null check per
                // tracked text per frame and allocates nothing.
                for (int i = 0; i < _softClipTMPTargets.Count; i++)
                {
                    SoftClipTMPTarget t = _softClipTMPTargets[i];
                    if (t.text == null || t.modifier != null) continue;
                    t.modifier = AttachTMPModifier(t.text, out bool _);
                    _softClipTMPTargets[i] = t;
                    t.text.SetMaterialDirty(); // re-resolve the render material through the modifier
                }
    #endif
                PublishSoftClip();
    #if UNITY_EDITOR
                // put the shape back on any material the editor reset behind us (a scene save, or any
                // asset reimport - renaming a sprite is enough); see RevalidateMaterials
                _clipOwned?.RevalidateMaterials();
    #endif

                // cull adopted children fully outside the mask (exactly how RectMask2D culls): a
                // scrolled-off Image / text stops rendering entirely instead of being shader-clipped
                // to nothing every frame. These have no effect padding, so the plain rect test is exact.
                //
                // Both guards are load-bearing, for two different reasons.
                //
                // isActiveAndEnabled: adoption scans with GetComponentsInChildren(true), so the lists
                // can hold graphics on inactive GameObjects, which never ran Awake. They aren't
                // rendering anyway, and OnEnable rebuilds them.
                //
                // Reading TMP's canvasRenderer PROPERTY: TextMeshProUGUI.Cull dereferences the
                // m_canvasRenderer field directly, and TMP's Awake returns early - before assigning
                // it - whenever TMP_Settings.instance is null, i.e. in any editor project where the
                // user has not imported TMP Essential Resources yet. So an ordinary active, enabled
                // text can reach us with that field null and throw. The public property lazily
                // resolves and caches the component (and is the only unguarded field Cull touches;
                // m_canvas / m_mesh / m_subTextObjects are all null-checked or pre-allocated), so
                // touching it here both heals the field and gives us something to test. Do NOT probe
                // TMP_Settings.instance instead: its getter runs Resources.Load on every miss and can
                // pop the importer window, and this is per-frame render-path code.
                if (_clipOwned != null && _clipOwned.cullRectValid)
                {
                    Rect maskRect = _clipOwned.cullRect;
                    for (int i = 0; i < _softClipTargets.Count; i++)
                    {
                        MaskableGraphic g = _softClipTargets[i].graphic;
                        if (g != null && g.isActiveAndEnabled) g.Cull(maskRect, true);
                    }
    #if UISHAPES_TMP
                    for (int i = 0; i < _softClipTMPTargets.Count; i++)
                    {
                        TMPro.TextMeshProUGUI t = _softClipTMPTargets[i].text;
                        if (t != null && t.isActiveAndEnabled && t.canvasRenderer != null)
                            t.Cull(maskRect, true);
                    }
    #endif
                }
            }
            else
            {
                // cleanup must not depend on adopted Images: with none (e.g. only TMP children)
                // this element may still own a clip context
                if (_softClipTargets.Count > 0) RestoreSoftClipTargets();
                _softClipChildCount = -1; // forget the last scan so re-enabling rescans
                _softClipRawCount = -1;
    #if UISHAPES_TMP
                if (_softClipTMPTargets.Count > 0) RestoreSoftClipTMPTargets();
                _softClipTMPCount = -1;
    #endif
                ReleaseOwnedClipContext(); // after the restores, so nothing still renders with our materials
            }
        }

        /// <summary>
        /// The clip context of the nearest enabled Soft mask above this shape, or null when it sits
        /// under none.
        /// </summary>
        /// <remarks>
        /// NEAREST, deliberately: nested masks are not intersected, the inner one wins. Supporting
        /// several at once would need a second clip uniform set in the fragment shader plus another
        /// variant axis, which the mode/skew/squircle matrix is already tight on.
        ///
        /// The mask GameObject is cached rather than the context, and re-walked only when the cache is
        /// invalidated (a reparent, or a mask enabling/disabling), so the common case is one reference
        /// compare per frame. The walk itself is alloc-free.
        /// </remarks>
        SoftClipContext ResolveClipAbove()
        {
            if (!_clipAboveResolved)
            {
                _clipAboveMask = null;
                for (Transform t = transform.parent; t != null; t = t.parent)
                {
                    if (!t.TryGetComponent(out UIShape shape)) continue;
                    if (shape.maskingMode != MaskingMode.Soft || !shape.isActiveAndEnabled) continue;
                    _clipAboveMask = shape;
                    break;
                }
                _clipAboveResolved = true;
            }
            // A mask that stopped masking (or was disabled) since the walk drops us back to unmasked
            // without a re-walk; the next invalidation picks up any outer mask.
            if (_clipAboveMask == null) return null;
            if (_clipAboveMask.maskingMode != MaskingMode.Soft || !_clipAboveMask.isActiveAndEnabled)
            {
                _clipAboveResolved = false;
                return null;
            }
            return _clipAboveMask.OwnedClipContext;
        }

        /// <summary>
        /// Force our descendants to re-walk for their nearest mask. Needed when THIS shape STARTS
        /// masking: a descendant that already resolved (to nothing, or to an outer mask) would
        /// otherwise never notice us. The reverse case needs no hook - ResolveClipAbove re-checks the
        /// mask it cached and invalidates itself when it stops masking.
        /// </summary>
        void InvalidateDescendantClipCaches()
        {
            GetComponentsInChildren(true, s_shapeScratch);
            for (int i = 0; i < s_shapeScratch.Count; i++) s_shapeScratch[i]._clipAboveResolved = false;
            s_shapeScratch.Clear(); // don't hold component references between frames
        }

        // Unity raises this on the object the CanvasGroup is on as well as on everything under it,
        // which is what keeps the cached reference current when one is added or removed at runtime.
        void OnCanvasGroupChanged()
        {
            TryGetComponent(out _ownGroup);
            _dirty = true;
        }

        // Unity raises this ONLY on the object whose parent changed, never on its descendants - so a
        // whole subtree being reparented must invalidate itself AND everything under it. Moving one
        // shape is the obvious case. TMP_Dropdown is the one that matters: it instantiates its list at
        // the scene root and reparents it afterwards, so the clone's root re-resolves while every shape
        // inside it keeps the "no mask above me" answer it got while briefly parentless, and the rows
        // render unclipped inside a scroll view.
        void OnTransformParentChanged()
        {
            _pixelCanvas = null; // a different canvas can mean a different pixel size
            _pixelRootCanvas = null;
            InvalidateDescendantClipCaches();
        }

        // clear a graphic's cull flag and force a mesh rebuild, so it draws again after leaving the mask
        static void Uncull(MaskableGraphic g)
        {
            CanvasRenderer cr = g.canvasRenderer;
            if (cr != null && cr.cull)
            {
                cr.cull = false;
                g.SetVerticesDirty();
            }
        }

        // Cull this element's effect quads when it sits fully outside the soft mask above it: a
        // scrolled-off card stops rendering entirely (its padded quads no longer rasterize their SDF /
        // shadow / blur every frame) instead of being shader-clipped to nothing. Reuses UGUI's own
        // MaskableGraphic.Cull (the RectMask2D mechanism), which overlaps each renderer's root-canvas AABB.
        void UpdateCull(bool softClipped)
        {
            if (softClipped && _clipAbove != null && _clipAbove.cullRectValid)
            {
                // over-keep: expand the mask rect by our largest effect padding (drop shadow / glow /
                // blur reach beyond the rect) plus the skew shear, so a padded or slanted card whose
                // body has left the mask but whose effect still pokes in is never culled early
                float pad = 0f;
                for (int i = 0; i < SlotCount; i++)
                {
                    if (_renderers[i] == null) continue;
                    EffectParams ep = GetParams((EffectSlot)i);
                    // a shifted quad (drop shadow) reaches padding + its offset past the rect
                    float p = ep.padding + Mathf.Max(Mathf.Abs(ep.quadOffset.x), Mathf.Abs(ep.quadOffset.y));
                    if (p > pad) pad = p;
                }
                // steepest edge = |shear| + |taper|, the same worst case the padding uses; with a
                // taper the two edges lean by different amounts, and culling must assume the worse
                SkewTangents(_output, out float shear, out float taper);
                taper = ClampTaper(taper, _output.skewAxis);
                Rect selfRect = ((RectTransform)transform).rect;
                float along = (_output.skewAxis == SkewAxis.Horizontal ? selfRect.height : selfRect.width) * 0.5f;
                float margin = pad + along * (Mathf.Abs(shear) + Mathf.Abs(taper));

                Rect clip = _clipAbove.cullRect;
                clip.xMin -= margin; clip.yMin -= margin; clip.xMax += margin; clip.yMax += margin;
                for (int i = 0; i < SlotCount; i++)
                    if (_renderers[i] != null) _renderers[i].Cull(clip, true);
            }
            else
            {
                for (int i = 0; i < SlotCount; i++)
                    if (_renderers[i] != null) Uncull(_renderers[i]);
            }
        }

        // ---------- effect renderers ----------

        void OnWillRenderCanvases()
        {
            // A canvas pass is a render the cache cannot see from a camera callback, and the cache
            // must not blit inside one. Telling it keeps the Pump in OnEnable out of this pass.
            UIShapeFieldCache.BeginRender();
            try { RunCanvasPass(); }
            finally { UIShapeFieldCache.EndRender(); }
        }

        void RunCanvasPass()
        {
            if (_targetGraphic == null) _targetGraphic = ResolveTargetGraphic();
            bool visible = _targetGraphic == null || _targetGraphic.isActiveAndEnabled;

#if UNITY_EDITOR
            // Scene Visibility (the hierarchy's eye button) is applied by the editor per GameObject, and
            // our effect quads live on hidden (HideInHierarchy, DontSave) children the user can never
            // toggle themselves, so hiding the shape would otherwise leave every effect drawn. Mirror
            // our own object's
            // state onto the renderers instead. SceneVisibilityManager cannot be used to mark the
            // children directly: it drops the state for a HideInHierarchy object whose parent is hidden,
            // in every ordering, so the editor's own Scene-view-only culling is not reachable from here.
            // Editor-only and edit-mode-only: IsHidden always reports false in a player, and the state is
            // never serialized, so builds and Play mode are untouched.
            if (visible && !Application.isPlaying
                && UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject))
                visible = false;
#endif

            // recompose before the renderers read GetParams/GetCornerRadii/IsSlotEnabled below
            if (_dirty) ComposeOutput();

            // A distance field is rendered over one or more frames, so a shape waiting on one has
            // to re-apply its quads the frame it arrives.
            if (UpdateShapeField()) _dirty = true;

            UpdateSoftMask();

#if UISHAPES_HDRP
            // HDRP blur needs the capture volume; register while the slot is live so the hidden
            // CustomPassVolume exists exactly as long as any blur panel does
            if (IsSlotEnabled(EffectSlot.BackgroundBlur) && GraphicsSettings.currentRenderPipeline
                is UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset)
                UIShapesBackgroundBlurCustomPass.Register(this);
            else
                UIShapesBackgroundBlurCustomPass.Unregister(this);
#endif
#if UISHAPES_URP
            // URP: register while the blur slot is live, so the renderer feature's full-screen
            // capture blit only runs when a panel actually samples it. willRenderCanvases fires
            // before the cameras render, so the first blurred frame already has a fresh capture.
            if (IsSlotEnabled(EffectSlot.BackgroundBlur) && GraphicsSettings.currentRenderPipeline
                is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)
                UIShapesBackgroundBlurFeature.Register(this);
            else
                UIShapesBackgroundBlurFeature.Unregister(this);
#endif

            // Resolve the soft mask above us. Its clip context supplies the MATERIALS our quads render
            // with (each mask's materials carry that mask's own shape), and the soft-clip bit of the
            // uv2.x code tells the shader to run the clip at all.
            SoftClipContext above = ResolveClipAbove();
            bool softClipped = above != null;
            if (above != _clipAbove || softClipped != _softClipped)
            {
                _clipAbove = above;
                _softClipped = softClipped;
                // Go through the dirty flag rather than calling Apply() here. The slots are created and
                // adopted BELOW, so on the frame a mask is first resolved _renderers is still empty and
                // a direct Apply would hit nothing - and an orphan adopted from a copy of the hidden
                // quads (which Instantiate and Duplicate both make) arrives with the PREVIOUS material
                // already bound, so it needs a re-Apply even though it was not just created. Marking
                // dirty runs Apply on every live slot after that has happened, which rebinds the
                // material to the new mask's and refreshes the soft-clip bit in the uv2.x code.
                _dirty = true;
            }

            bool createdSlot = false;
            for (int i = 0; i < SlotCount; i++)
            {
                var slot = (EffectSlot)i;
                if (!IsSlotEnabled(slot))
                {
                    DestroySlot(i);
                    continue;
                }

                var r = _renderers[i];
                // Simple masking toggled at runtime: the stencil quad appears on / leaves this object
                if (r != null && HostsOnSelf(slot) != (r.gameObject == gameObject))
                {
                    DestroySlot(i);
                    r = null;
                }
                if (r == null)
                {
                    r = CreateRenderer(slot);
                    if (r == null) return; // shader missing; component disabled itself
                    _renderers[i] = r;
                    createdSlot = true; // this pass owes the new quad a rebuild - see below
                }

                SyncPlacement(slot, r);
                if (r.enabled != visible) r.enabled = visible;
                if (HostsOnSelf(slot)) BindMaskGraphic(r);
                if (_dirty) r.Apply();
            }

            SyncOnTopOrder(); // after every slot is placed: draw order is a property of the whole set

            // cull our quads if we've scrolled fully outside the soft mask above us (or un-cull if not)
            UpdateCull(softClipped);
            _dirty = false;

            // A quad created above has already missed this frame's CanvasUpdateRegistry rebuild, so
            // it would draw nothing until the next one - one blank frame per shape, at scene start.
            // Edit mode flushes every pass instead, having no guaranteed next frame at all.
            // See FlushRendererRebuilds.
            if (createdSlot || !Application.isPlaying) FlushRendererRebuilds();
        }

        // the stencil quad is hosted on our own GameObject, where a sibling Mask can use it as its shape
        bool HostsOnSelf(EffectSlot slot) => maskingMode == MaskingMode.Simple && slot == EffectSlot.MaskShape;

        UIShapeRenderer CreateRenderer(EffectSlot slot)
        {
            if (effectShader == null) effectShader = Shader.Find(UIShapeRenderer.ShaderName);
            if (effectShader == null)
            {
                Debug.LogError($"UIShape: shader '{UIShapeRenderer.ShaderName}' not found.", this);
                enabled = false;
                return null;
            }

            UIShapeRenderer r = FindOrphanedRenderer(slot);
            if (r == null)
            {
                if (HostsOnSelf(slot))
                {
                    // add the stencil graphic to our own object so a Mask component here can use it
                    // as its shape; it shares our RectTransform and isn't saved into the prefab
                    // Unity allows only ONE Graphic per GameObject, and AddComponent both fails and
                    // LOGS AN ERROR when one is already here - which happens to any live session
                    // that was already running when the stencil quad was split out of Fill, and to
                    // any quad whose deferred destroy has not run yet (parking, see DestroySlot).
                    // Take that one over first: silent, and it keeps the Mask from ending up with no
                    // shape at all, which would stop it clipping for the rest of the session.
                    r = FindOnSelf(slot, true);
                    if (r == null) r = gameObject.AddComponent<UIShapeRenderer>();
                    if (r == null) return null;
                    r.hideFlags = HideFlags.DontSave | HideFlags.HideInInspector;
                }
                else
                {
                    var go = new GameObject($"[UIShape] {name} ({slot})");
                    go.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
                    go.layer = gameObject.layer;
                    go.AddComponent<RectTransform>();
                    go.AddComponent<LayoutElement>().ignoreLayout = true; // don't disturb layout groups
                    r = go.AddComponent<UIShapeRenderer>();
                }
            }
            // Init only a quad that has woken: UIShapeRenderer.Awake parks one that wakes already naming a shape.
            r.Init(this, slot, effectShader);
            if (HostsOnSelf(slot)) BindMaskGraphic(r);
            return r;
        }

        /// <summary>
        /// Hands a self-hosted Fill to a sibling Mask, doing the work Unity's Mask.OnEnable would have
        /// done had our graphic existed when the Mask enabled.
        /// </summary>
        /// <remarks>
        /// Mask wires up its shape only in OnEnable (and OnValidate), but our Fill graphic is created
        /// lazily at render time - long after every component in a loaded scene has enabled - so on its
        /// own the Mask never sets:
        /// <list type="bullet">
        /// <item>hasPopInstruction, without which the unmask pop never runs and stencil bit 1 is left
        /// set for the rest of the canvas, corrupting anything stencil-tested after this subtree;</item>
        /// <item>isMaskingGraphic, which is what makes MaskableGraphic notify the descendants when the
        /// mask's own graphic goes active or inactive, and what stops a NESTED Simple mask from
        /// stacking a stencil-READ clone on top of its own write material (which would leave the inner
        /// mask writing nothing and its children unclipped).</item>
        /// </list>
        ///
        /// Worse, Mask.graphic caches its lookup as <c>m_Graphic ?? (m_Graphic = GetComponent&lt;Graphic&gt;())</c>.
        /// <c>??</c> is the C# operator, so it does not see Unity's overloaded <c>==</c>: once that
        /// field holds a DESTROYED graphic the reference is non-null and the property never looks the
        /// replacement up again, while every caller's own <c>graphic != null</c> test goes through the
        /// Unity operator and reads null. MaskEnabled() is then false forever, MaskUtilities
        /// .GetStencilDepth resolves every descendant to 0, and the mask stops clipping permanently,
        /// because nothing in Mask ever clears that field. Only a domain reload or a scene reload
        /// rebuilds the managed object. Replacing the Fill component once is enough to latch it, and
        /// deactivating and reactivating the shape's GameObject does exactly that.
        ///
        /// So DestroySlot parks the mask fill instead of destroying it, and this clears any stale cache
        /// before reading the property - belt and braces, because the parking cannot repair a scene
        /// that is already latched.
        /// </remarks>
        void BindMaskGraphic(UIShapeRenderer r)
        {
            if (_maskBound == r) return; // already wired to this exact component
            _maskBound = r;

            var mask = GetComponent<Mask>();
            if (mask == null) return;
            ClearStaleMaskGraphic(mask);
            // the user's own Graphic (an Image on the shape) comes first in component order and is
            // then the mask's shape, not ours - leave that setup entirely alone
            if (mask.graphic != r) return;

            r.canvasRenderer.hasPopInstruction = true;
            r.isMaskingGraphic = true;
            r.SetMaterialDirty();
            // existing children resolved their stencil state before our fill existed; tell them
            MaskUtilities.NotifyStencilStateChanged(mask);
    #if UNITY_EDITOR
            // NotifyStencilStateChanged only marks each descendant's material dirty. That queue is
            // serviced by CanvasUpdateRegistry, which subscribes to Canvas.willRenderCanvases in its
            // static constructor - i.e. AHEAD of every UIShape - so the children are one canvas update
            // behind, and edit mode has no guaranteed next update. Ask for one rather than rebuilding
            // them by hand: it services Image, RawImage, TextMeshPro and our own quads through their
            // own code paths, which hand-rolling here could not do safely.
            if (!Application.isPlaying)
            {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
    #endif
        }

        static System.Reflection.FieldInfo s_maskGraphicField;
        static bool s_maskGraphicFieldResolved;

        /// <summary>
        /// Nulls a Mask's private graphic cache when it holds a destroyed object, so the property looks
        /// the live replacement up again. See BindMaskGraphic for why Mask cannot do this itself.
        /// </summary>
        static void ClearStaleMaskGraphic(Mask mask)
        {
            if (!s_maskGraphicFieldResolved)
            {
                s_maskGraphicFieldResolved = true;
                s_maskGraphicField = typeof(Mask).GetField("m_Graphic",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            }
            if (s_maskGraphicField == null) return; // uGUI renamed it: parking below still covers us

            var cached = s_maskGraphicField.GetValue(mask) as Graphic;
            // `cached == null` here is Unity's operator, so it is true for BOTH a plain null and a
            // destroyed object - and only the second case needs writing, which is harmless either way
            if (cached == null) s_maskGraphicField.SetValue(mask, null);
        }

        // a renderer can survive a domain reload if OnDisable didn't run; adopt it instead of leaking a duplicate
        UIShapeRenderer FindOrphanedRenderer(EffectSlot slot)
        {
            // Deliberately scoped to the mode that actually hosts on self. Returning a self-hosted
            // quad while the fill belongs on a CHILD re-adopts the very component the render loop's
            // host check just parked/destroyed, so the swap never completes and the fill stays stuck
            // on this object - Soft masking then renders its fill unclipped on the mask itself.
            // A self-hosted leftover that no mode wants is discarded by DiscardStrayMaskFill instead.
            if (HostsOnSelf(slot)) return FindOnSelf(slot, false);

            UIShapeRenderer found = SearchChildren(transform, slot);
            if (found == null && transform.parent != null) found = SearchChildren(transform.parent, slot);
            return found;
        }

        // Our quad on this GameObject. With anySlot set, any quad of ours (or an unowned one) whatever
        // slot it claims: the one thing that can block AddComponent, and the only sensible thing to
        // reuse when it does.
        UIShapeRenderer FindOnSelf(EffectSlot slot, bool anySlot)
        {
            GetComponents(s_selfRenderers);
            UIShapeRenderer found = null;
            for (int i = 0; i < s_selfRenderers.Count; i++)
            {
                UIShapeRenderer r = s_selfRenderers[i];
                if (anySlot ? r.Source == this || r.Source == null : r.Source == this && r.Slot == slot)
                {
                    found = r;
                    break;
                }
            }
            s_selfRenderers.Clear();
            return found;
        }

        /// <summary>
        /// Drops a parked mask fill (see DestroySlot) that no current mode wants on this object.
        /// </summary>
        /// <remarks>
        /// Parking keeps the component alive so a sibling Mask never ends up holding a destroyed
        /// graphic, and the render loop's host check disposes of it when masking is switched off while
        /// the shape is live. It cannot when the switch happens while the shape is DISABLED: the slot
        /// was already parked and cleared out of _renderers, so nothing is left to compare hosts
        /// against. Sweep at enable time instead, or a disabled quad lingers on the user's GameObject
        /// for the rest of the session.
        /// </remarks>
        void DiscardStrayMaskFill()
        {
            // Fill is swept unconditionally. The mask's graphic used to be the fill itself, hosted
            // on this object, so a session carried over from an older version can still hold one and
            // nothing adopts it any more.
            DiscardStrayOnSelf(EffectSlot.Fill);
            if (HostsOnSelf(EffectSlot.MaskShape)) return;
            DiscardStrayOnSelf(EffectSlot.MaskShape);
        }

        void DiscardStrayOnSelf(EffectSlot slot)
        {
            var stray = FindOnSelf(slot, false);
            if (stray == null || System.Array.IndexOf(_renderers, stray) >= 0) return;
            _maskBound = null;
            stray.enabled = false;
    #if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                // deferred for the same reason DestroySlot defers: an immediate destroy is illegal
                // while the parent is being (de)activated, e.g. during prefab stage teardown
                UnityEditor.EditorApplication.delayCall += () =>
                {
                    if (stray == null) return;
                    if (this != null && System.Array.IndexOf(_renderers, stray) >= 0) return; // re-adopted
                    DestroyImmediate(stray);
                };
                return;
            }
    #endif
            Destroy(stray);
        }

        UIShapeRenderer SearchChildren(Transform parent, EffectSlot slot)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                // Scanning our PARENT's children (which is how behind-slot orphans are found) reaches
                // our own GameObject too, and a self-hosted mask fill matches source and slot exactly.
                // Adopting that back is what kept the Fill stuck on this object after masking was
                // switched away from Simple: the host check destroyed it, this handed the very same
                // component straight back, and the deferred destroy then saw it re-adopted and bailed.
                if (child == transform) continue;
                var candidate = child.GetComponent<UIShapeRenderer>();
                if (candidate != null && candidate.Source == this && candidate.Slot == slot) return candidate;
            }
            return null;
        }

        void SyncPlacement(EffectSlot slot, UIShapeRenderer r)
        {
            // self-hosted fill (mask mode) shares our own RectTransform; nothing to place
            if (r.gameObject == gameObject) return;

            var rt = (RectTransform)r.transform;

            if (RendersBehind(slot))
            {
                Transform parent = transform.parent;
                if (parent == null) return;

                if (rt.parent != parent) rt.SetParent(parent, false);
                MirrorOwnGroupAlpha(r);

                // keep the renderer earlier in the hierarchy than the element so it draws behind it;
                // slots are synced in render order, so DropShadow ends up behind Glow
                int targetIndex = transform.GetSiblingIndex();
                if (rt.GetSiblingIndex() > targetIndex) rt.SetSiblingIndex(targetIndex);

                MirrorRectTransform(rt, (RectTransform)transform);
            }
            else if (rt.parent != transform)
            {
                // on-top effects live as leading children: above any Image, below labels and icons.
                // The sibling index is not set here - SyncOnTopOrder below owns it, for every slot
                // and on every sync, not just the ones that were just reparented.
                rt.SetParent(transform, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.localRotation = Quaternion.identity;
                rt.localScale = Vector3.one;
            }

            if (r.gameObject.layer != gameObject.layer) r.gameObject.layer = gameObject.layer;
        }

        /// <summary>
        /// Hands a quad hosted behind the element the alpha of a CanvasGroup on this object.
        /// </summary>
        /// <remarks>
        /// These quads are parented to our PARENT so they draw behind us, which puts them outside a
        /// group on this object: the canvas applies it to every other quad and skips theirs, leaving
        /// a drop shadow and a glow at full strength while the rest of the shape fades. The canvas
        /// multiplies the renderer's own alpha by the inherited one, so setting it here reproduces
        /// exactly what a child quad receives. Re-mesh on a change too, because the mesh carries the
        /// same factor in its packed colour (see UIShapeRenderer.OnPopulateMesh).
        /// </remarks>
        void MirrorOwnGroupAlpha(UIShapeRenderer r)
        {
            float want = 1f;
            if (_ownGroup != null && _ownGroup.enabled)
            {
                want = _ownGroup.alpha;
                // A group that ignores its parents hands our children its alpha alone, while this
                // quad's inherited alpha still carries the ancestors. Divide them back out. The
                // clamp only bites when the ancestors are darker than the group, where the quad
                // then reads too faint rather than wrong.
                if (_ownGroup.ignoreParentGroups)
                {
                    float inherited = r.canvasRenderer.GetInheritedAlpha();
                    want = Mathf.Clamp01(want / Mathf.Max(inherited, 0.0001f));
                }
            }
            if (r.canvasRenderer.GetAlpha() == want) return;
            r.canvasRenderer.SetAlpha(want);
            r.SetVerticesDirty();
        }

        // child index that keeps our on-top renderers in slot order (blur, fill, bevel, ...)
        /// <summary>
        /// Packs the on-top renderers into the leading sibling indices in slot order, so they draw
        /// Fill -> Texture -> Bevel -> InnerShadow -> Outline whatever else sits in the hierarchy.
        /// </summary>
        /// <remarks>
        /// A slot's index cannot be computed once, at reparent time, from the renderers we own: the
        /// children we DON'T own take up indices too - the user's own labels and icons, and (in the
        /// editor) the quads of a slot that was just switched off, which linger until their deferred
        /// destroy runs. Switching between two styles that enable different effects therefore
        /// inserted the new slots' quads at indices that pushed an already-placed one out of order -
        /// with Fill landing after the bevel, painting over it, which reads as the bevel going flat
        /// while every value in the inspector is correct. Re-asserting the whole order each sync is
        /// the only version that cannot drift: it is a handful of comparisons, allocation-free, and
        /// SetSiblingIndex only runs when a quad is actually in the wrong place.
        /// </remarks>
        void SyncOnTopOrder()
        {
            int index = 0;
            foreach (var slot in DrawOrder)
            {
                var r = _renderers[(int)slot];
                if (r == null || RendersBehind(slot)) continue;
                if (r.gameObject == gameObject) continue;          // self-hosted fill: no child to order
                Transform rt = r.transform;
                if (rt.parent != transform) continue;
                if (rt.GetSiblingIndex() != index) rt.SetSiblingIndex(index);
                index++;
            }
        }

        // only assign on change so we don't dirty layout every frame
        static void MirrorRectTransform(RectTransform dst, RectTransform src)
        {
            if (dst.anchorMin != src.anchorMin) dst.anchorMin = src.anchorMin;
            if (dst.anchorMax != src.anchorMax) dst.anchorMax = src.anchorMax;
            if (dst.pivot != src.pivot) dst.pivot = src.pivot;
            if (dst.anchoredPosition3D != src.anchoredPosition3D) dst.anchoredPosition3D = src.anchoredPosition3D;
            if (dst.sizeDelta != src.sizeDelta) dst.sizeDelta = src.sizeDelta;
            if (dst.localRotation != src.localRotation) dst.localRotation = src.localRotation;
            if (dst.localScale != src.localScale) dst.localScale = src.localScale;
        }

        // the fill graphic is destroyed deferred; recalc masking once it's actually gone. Only needed
        // when we stay alive (a runtime toggle-off) - during teardown the mask is going away too.
        void NotifyMaskAfterFillRemoved()
        {
            var mask = GetComponent<Mask>();
            if (mask == null) return;
            void Notify()
            {
                if (this != null && mask != null) MaskUtilities.NotifyStencilStateChanged(mask);
            }
            if (Application.isPlaying)
            {
                if (isActiveAndEnabled) StartCoroutine(NotifyNextFrame(Notify));
            }
    #if UNITY_EDITOR
            else UnityEditor.EditorApplication.delayCall += Notify;
    #endif
        }

        static System.Collections.IEnumerator NotifyNextFrame(System.Action notify)
        {
            yield return null;
            notify();
        }

        void DestroySlot(int index)
        {
            var r = _renderers[index];
            if (r == null) return;
            _renderers[index] = null;

            // a self-hosted quad lives on the user's GameObject: remove only our component, not the object
            bool onSelf = r.gameObject == gameObject;
            if (onSelf) _maskBound = null; // whatever replaces it has to be handed to the Mask again

            // PARK rather than destroy while a sibling Mask is using this fill as its shape. Mask
            // caches its graphic in a field that never recovers from holding a destroyed object (see
            // BindMaskGraphic), so replacing the component even once kills the mask for the rest of the
            // editor session - and this path runs on something as ordinary as toggling the shape's
            // GameObject off and on, where OnDisable tears every slot down and the deferred destroy
            // fires before the user switches it back. Disabling is enough to stop it drawing AND to
            // stop it masking, because MaskUtilities.GetStencilDepth requires graphic.IsActive(); the
            // descendants are notified for us by MaskableGraphic.OnDisable, which does that precisely
            // when isMaskingGraphic is set. The next CreateRenderer adopts this same component back
            // through FindOrphanedRenderer.
            if (onSelf && maskingMode == MaskingMode.Simple && GetComponent<Mask>() != null)
            {
                if (r.enabled) r.enabled = false;
                return;
            }

            // after the mask's fill graphic goes away, descendants must recalculate to stop clipping
            if (onSelf) NotifyMaskAfterFillRemoved();

            if (Application.isPlaying)
            {
                if (onSelf) Destroy(r);
                else Destroy(r.gameObject);
                return;
            }

    #if UNITY_EDITOR
            // The destroy below is deferred, but the quad must stop drawing NOW: delayCall is only
            // pumped on an editor tick, so an idle Scene View kept rendering the effect a style
            // switch had just turned off (the previous style's blur/inner shadow sitting on top of
            // the new one). Re-adoption re-enables it via Apply.
            r.enabled = false;

            // deferred: immediate destroy is illegal while the parent is being (de)activated,
            // e.g. when OnDisable runs during prefab stage teardown
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (r == null) return;                                              // already torn down
                if (this != null && System.Array.IndexOf(_renderers, r) >= 0) return; // re-adopted meanwhile
                if (onSelf) DestroyImmediate(r);
                else DestroyImmediate(r.gameObject);
            };
    #endif
        }
    }
}
