using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// The scripting API for <see cref="UIShape"/>. Every setting the inspector shows is here as a
    /// PascalCase property; assigning one queues the shape for a rebuild, so the change reaches the
    /// screen on its own with no extra call.
    ///
    /// Two things are deliberately NOT here. The serialized fields behind these properties are
    /// internal, because writing one would skip that rebuild. And the per-state looks a Selectable
    /// drives (Highlighted, Pressed and so on) are authoring data, edited on the component's state
    /// tabs or saved into a style asset - from code you set how the shape looks NOW, and the state
    /// system blends on top of it.
    ///
    /// Writing a value the shape already has does nothing at all, so it is safe to assign these
    /// every frame; and however many you set in one frame, the shape still rebuilds only once.
    /// </summary>
    public partial class UIShape
    {
        // Writes the value and queues one rebuild, only when the value changed. EqualityComparer
        // compares exactly and does not box, also for enums.
        void Set<T>(ref T field, T value) where T : struct
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            _dirty = true;
        }

        void SetRef<T>(ref T field, T value) where T : Object
        {
            if (field == value) return;
            field = value;
            _dirty = true;
        }

        // ---------- shape ----------
        /// <summary>
        /// Uniform: one radius for all corners. Round: always a circle or a pill. Free: a separate
        /// radius per corner.
        /// </summary>
        public BorderMode BorderMode { get => borderMode; set => Set(ref borderMode, value); }

        /// <summary>Radius of all four corners, in canvas units.</summary>
        public float CornerRadius { get => cornerRadius; set => Set(ref cornerRadius, value); }

        /// <summary>Radius of the top-left corner, in canvas units. Used in Free border mode.</summary>
        public float CornerRadiusTopLeft { get => cornerRadiusTopLeft; set => Set(ref cornerRadiusTopLeft, value); }

        /// <summary>Radius of the top-right corner, in canvas units. Used in Free border mode.</summary>
        public float CornerRadiusTopRight { get => cornerRadiusTopRight; set => Set(ref cornerRadiusTopRight, value); }

        /// <summary>Radius of the bottom-right corner, in canvas units. Used in Free border mode.</summary>
        public float CornerRadiusBottomRight
        {
            get => cornerRadiusBottomRight;
            set => Set(ref cornerRadiusBottomRight, value);
        }

        /// <summary>Radius of the bottom-left corner, in canvas units. Used in Free border mode.</summary>
        public float CornerRadiusBottomLeft
        {
            get => cornerRadiusBottomLeft;
            set => Set(ref cornerRadiusBottomLeft, value);
        }

        /// <summary>
        /// Sharp: a plain rectangle. Rounded: circular corners. Octagonal: a 45-degree cut.
        /// Squircle: the smoother iOS-style curve.
        /// </summary>
        public CornerStyle CornerStyle { get => cornerStyle; set => Set(ref cornerStyle, value); }

        /// <summary>
        /// Squircle only. How square the corners look. 0 matches Rounded, around 0.5 is the
        /// familiar iOS look.
        /// </summary>
        public float CornerSquareness
        {
            get => cornerSquareness;
            set => Set(ref cornerSquareness, Mathf.Clamp01(value));
        }

        // ---------- skew ----------
        /// <summary>Slant the whole shape along one axis, like italic text.</summary>
        public bool Skew { get => skew; set => Set(ref skew, value); }

        /// <summary>How far the shape slants, in degrees. 0 is upright.</summary>
        public float SkewAngle { get => skewAngle; set => Set(ref skewAngle, Mathf.Clamp(value, -80f, 80f)); }

        /// <summary>Horizontal slides the top edge sideways. Vertical slides the right edge up and down.</summary>
        public SkewAxis SkewAxis { get => skewAxis; set => Set(ref skewAxis, value); }

        /// <summary>
        /// Parallel: both edges slant the same way (a parallelogram). Mirrored: a symmetric
        /// trapezoid. Custom: each edge gets its own angle.
        /// </summary>
        public SkewMode SkewMode { get => skewMode; set => Set(ref skewMode, value); }

        /// <summary>Angle of the second slanted edge, in degrees. Used only in Custom mode.</summary>
        public float SkewAngle2 { get => skewAngle2; set => Set(ref skewAngle2, Mathf.Clamp(value, -80f, 80f)); }

        /// <summary>
        /// Keeps outlines, shadows and glows an even thickness all the way around a slanted shape.
        /// Costs noticeably more to draw. Off (the default), the effects slant with the shape, the
        /// way italic text slants its own strokes.
        /// </summary>
        public bool SkewCorrection { get => skewCorrection; set => Set(ref skewCorrection, value); }

        // ---------- fill ----------
        /// <summary>
        /// Draws the shape's solid color or gradient. Turn off to use this shape purely as a
        /// shadow, glow or outline around something else.
        /// </summary>
        public bool Fill { get => fill; set => Set(ref fill, value); }

        /// <summary>Single color, or a gradient across the shape.</summary>
        public GradientMode FillGradient { get => fillGradient; set => Set(ref fillGradient, value); }

        /// <summary>The shape's color. Used when Fill Gradient is Single Color.</summary>
        public Color FillColor { get => fillColor; set => Set(ref fillColor, value); }

        /// <summary>
        /// Colors across the shape. Add as many color and alpha stops as you need. Used when Fill
        /// Gradient is not Single Color.
        /// </summary>
        /// <remarks>
        /// Setting copies the value in, so the shape never shares a Gradient instance with the
        /// caller. The getter returns the live instance for reading; if you mutate it in place,
        /// call <see cref="SetDirty"/> so the change reaches the mesh.
        /// </remarks>
        public Gradient FillGradientColors
        {
            get => fillGradientColors;
            set
            {
                // Gradient's == is REFERENCE equality; Equals compares the stops and allocates nothing
                if (value != null && fillGradientColors != null && fillGradientColors.Equals(value)) return;
                if (fillGradientColors == null) fillGradientColors = UIShapeStyle.NewDefaultGradient();
                UIShapeStyle.CopyGradient(value, fillGradientColors);
                _dirty = true;
            }
        }

        /// <summary>Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.</summary>
        public float FillGradientAngle { get => fillGradientAngle; set => Set(ref fillGradientAngle, value); }

        /// <summary>Fades this effect out. 1 is fully visible.</summary>
        public float FillOpacity { get => fillOpacity; set => Set(ref fillOpacity, value); }

        /// <summary>
        /// Whether this shape catches pointer clicks. Hit-testing follows the visible outline, not
        /// the bounding box.
        /// </summary>
        /// <remarks>
        /// Reading this resolves the shape's context: a shape whose Selectable sits on another UI
        /// Shape reports its <see cref="RaycastMode"/>, anything else reports its own flag. Writing
        /// sets both, so the shape catches (true) or ignores (false) pointers either way; assign
        /// <see cref="RaycastMode"/> directly for Follow.
        /// </remarks>
        public bool RaycastTarget
        {
            get => ResolveRaycast();
            set
            {
                RaycastMode mode = value ? RaycastMode.On : RaycastMode.Off;
                if (raycastTarget == value && raycastMode == mode) return;
                raycastTarget = value;
                raycastMode = mode;
                _dirty = true;
            }
        }

        /// <summary>
        /// How a shape whose Selectable sits on another UI Shape reacts to pointers. Follow: no
        /// clicks of its own, but it matches that shape's highlighted, pressed and selected looks.
        /// On: catches clicks on its own area and has its own states. Off: catches nothing and
        /// follows nothing.
        /// </summary>
        /// <remarks>A standalone shape ignores this and uses <see cref="RaycastTarget"/>.</remarks>
        public RaycastMode RaycastMode { get => raycastMode; set => Set(ref raycastMode, value); }

        // ---------- texture ----------
        /// <summary>
        /// Draws a sprite on top of the fill, clipped to the shape's corners, with its own blend
        /// mode and opacity.
        /// </summary>
        public bool Texture { get => texture; set => Set(ref texture, value); }

        /// <summary>The sprite to draw. With none assigned the module draws a plain white shape.</summary>
        public Sprite TextureSprite { get => textureSprite; set => SetRef(ref textureSprite, value); }

        /// <summary>
        /// How the sprite fits when its aspect doesn't match the shape. The sprite never slants,
        /// even when the shape does.
        /// </summary>
        public TextureFit TextureFit { get => textureFit; set => Set(ref textureFit, value); }

        /// <summary>
        /// Constant Size and Sliced only. Higher values make the tile, or each sliced border,
        /// smaller.
        /// </summary>
        public float TexturePixelsPerUnitMultiplier
        {
            get => texturePixelsPerUnitMultiplier;
            set => Set(ref texturePixelsPerUnitMultiplier, value);
        }

        /// <summary>
        /// Sliced only. Draws the sprite's stretched middle. Turn it off for an empty frame.
        /// </summary>
        public bool TextureFillCenter { get => textureFillCenter; set => Set(ref textureFillCenter, value); }

        /// <summary>Single tint color, or a tint gradient across the shape.</summary>
        public GradientMode TextureGradient { get => textureGradient; set => Set(ref textureGradient, value); }

        /// <summary>Tints the sprite. White leaves it untouched.</summary>
        public Color TextureColor { get => textureColor; set => Set(ref textureColor, value); }

        /// <summary>Tint color the gradient ends on. White leaves the sprite untouched.</summary>
        public Color TextureColor2 { get => textureColor2; set => Set(ref textureColor2, value); }

        /// <summary>Direction the tint gradient runs, in degrees. 0 = end color on the right, 90 = on top.</summary>
        public float TextureGradientAngle { get => textureGradientAngle; set => Set(ref textureGradientAngle, value); }

        /// <summary>
        /// Drops the sprite's own colors before tinting. On its own it greys the image, with a tint
        /// it recolors it (brown gives sepia).
        /// </summary>
        public bool TextureGrayscale { get => textureGrayscale; set => Set(ref textureGrayscale, value); }

        /// <summary>How this effect combines with what is behind it.</summary>
        public EffectBlendMode TextureBlendMode { get => textureBlendMode; set => Set(ref textureBlendMode, value); }

        /// <summary>
        /// Outline, shadows, glow and bevel trace the sprite's own shape instead of the rectangle.
        /// Needs a sprite with a see-through background.
        /// </summary>
        public bool TextureFollow { get => textureFollow; set => Set(ref textureFollow, value); }

        /// <summary>Which effects follow the picture. Unticked effects keep the shape's outline.</summary>
        public TextureFollowTargets TextureFollowTargets
        {
            get => textureFollowTargets;
            set => Set(ref textureFollowTargets, value);
        }

        /// <summary>Fades this effect out. 1 is fully visible.</summary>
        public float TextureOpacity { get => textureOpacity; set => Set(ref textureOpacity, value); }

        // ---------- drop shadow ----------
        /// <summary>Draws a soft shadow behind the shape.</summary>
        public bool DropShadow { get => dropShadow; set => Set(ref dropShadow, value); }

        /// <summary>Single color, or a gradient across the shape.</summary>
        public GradientMode DropShadowGradient { get => dropShadowGradient; set => Set(ref dropShadowGradient, value); }

        /// <summary>Color of the drop shadow.</summary>
        public Color DropShadowColor { get => dropShadowColor; set => Set(ref dropShadowColor, value); }

        /// <summary>Color the drop shadow's gradient ends on.</summary>
        public Color DropShadowColor2 { get => dropShadowColor2; set => Set(ref dropShadowColor2, value); }

        /// <summary>Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.</summary>
        public float DropShadowGradientAngle
        {
            get => dropShadowGradientAngle;
            set => Set(ref dropShadowGradientAngle, value);
        }

        /// <summary>Fades this effect out. 1 is fully visible.</summary>
        public float DropShadowOpacity { get => dropShadowOpacity; set => Set(ref dropShadowOpacity, value); }

        /// <summary>How this effect combines with what is behind it.</summary>
        public EffectBlendMode DropShadowBlendMode
        {
            get => dropShadowBlendMode;
            set => Set(ref dropShadowBlendMode, value);
        }

        /// <summary>How far the shadow fades out, in canvas units.</summary>
        public float DropShadowRadius { get => dropShadowRadius; set => Set(ref dropShadowRadius, value); }

        /// <summary>How far the shadow is offset from the shape, in canvas units.</summary>
        public float DropShadowDistance { get => dropShadowDistance; set => Set(ref dropShadowDistance, value); }

        /// <summary>Direction the shadow is cast, in degrees. 0 = right, 90 = up, -90 = down.</summary>
        public float DropShadowAngle { get => dropShadowAngle; set => Set(ref dropShadowAngle, value); }

        /// <summary>Grows (+) or shrinks (-) the shadow before it is blurred.</summary>
        public float DropShadowSpread { get => dropShadowSpread; set => Set(ref dropShadowSpread, value); }

        /// <summary>Makes the shadow denser without spreading it further. 1 leaves it as is.</summary>
        public float DropShadowIntensity { get => dropShadowIntensity; set => Set(ref dropShadowIntensity, value); }

        /// <summary>
        /// Limits the shadow to one axis, from -1 to 1. -1 keeps it left and right only, 1 keeps it above
        /// and below only, and 0 leaves it the same on both axes.
        /// </summary>
        public float DropShadowAxis
        {
            get => dropShadowAxis;
            set => Set(ref dropShadowAxis, Mathf.Clamp(value, -1f, 1f));
        }

        // ---------- inner shadow ----------
        /// <summary>Draws a soft shadow inside the shape's edges, so it looks recessed.</summary>
        public bool InnerShadow { get => innerShadow; set => Set(ref innerShadow, value); }

        /// <summary>Single color, or a gradient across the shape.</summary>
        public GradientMode InnerShadowGradient
        {
            get => innerShadowGradient;
            set => Set(ref innerShadowGradient, value);
        }

        /// <summary>Color of the inner shadow.</summary>
        public Color InnerShadowColor { get => innerShadowColor; set => Set(ref innerShadowColor, value); }

        /// <summary>Color the inner shadow's gradient ends on.</summary>
        public Color InnerShadowColor2 { get => innerShadowColor2; set => Set(ref innerShadowColor2, value); }

        /// <summary>Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.</summary>
        public float InnerShadowGradientAngle
        {
            get => innerShadowGradientAngle;
            set => Set(ref innerShadowGradientAngle, value);
        }

        /// <summary>Fades this effect out. 1 is fully visible.</summary>
        public float InnerShadowOpacity { get => innerShadowOpacity; set => Set(ref innerShadowOpacity, value); }

        /// <summary>How this effect combines with what is behind it.</summary>
        public EffectBlendMode InnerShadowBlendMode
        {
            get => innerShadowBlendMode;
            set => Set(ref innerShadowBlendMode, value);
        }

        /// <summary>How far the shadow fades out, in canvas units.</summary>
        public float InnerShadowRadius { get => innerShadowRadius; set => Set(ref innerShadowRadius, value); }

        /// <summary>How far the shadow is offset inside the shape, in canvas units.</summary>
        public float InnerShadowDistance { get => innerShadowDistance; set => Set(ref innerShadowDistance, value); }

        /// <summary>Direction the shadow is cast, in degrees. 0 = right, 90 = up, -90 = down.</summary>
        public float InnerShadowAngle { get => innerShadowAngle; set => Set(ref innerShadowAngle, value); }

        /// <summary>Grows (+) or shrinks (-) the shadow before it is blurred.</summary>
        public float InnerShadowSpread { get => innerShadowSpread; set => Set(ref innerShadowSpread, value); }

        /// <summary>Makes the shadow denser without spreading it further. 1 leaves it as is.</summary>
        public float InnerShadowIntensity { get => innerShadowIntensity; set => Set(ref innerShadowIntensity, value); }

        /// <summary>
        /// Limits the shadow to one axis, from -1 to 1. -1 keeps it left and right only, 1 keeps it above
        /// and below only, and 0 leaves it the same on both axes.
        /// </summary>
        public float InnerShadowAxis
        {
            get => innerShadowAxis;
            set => Set(ref innerShadowAxis, Mathf.Clamp(value, -1f, 1f));
        }

        // ---------- glow ----------
        /// <summary>Draws a soft halo of color around the shape.</summary>
        public bool Glow { get => glow; set => Set(ref glow, value); }

        /// <summary>Single color, or a gradient across the shape.</summary>
        public GradientMode GlowGradient { get => glowGradient; set => Set(ref glowGradient, value); }

        /// <summary>Color of the glow.</summary>
        public Color GlowColor { get => glowColor; set => Set(ref glowColor, value); }

        /// <summary>Color the glow's gradient ends on.</summary>
        public Color GlowColor2 { get => glowColor2; set => Set(ref glowColor2, value); }

        /// <summary>Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.</summary>
        public float GlowGradientAngle { get => glowGradientAngle; set => Set(ref glowGradientAngle, value); }

        /// <summary>Fades this effect out. 1 is fully visible.</summary>
        public float GlowOpacity { get => glowOpacity; set => Set(ref glowOpacity, value); }

        /// <summary>How this effect combines with what is behind it.</summary>
        public EffectBlendMode GlowBlendMode { get => glowBlendMode; set => Set(ref glowBlendMode, value); }

        /// <summary>How far the glow reaches out, in canvas units.</summary>
        public float GlowRadius { get => glowRadius; set => Set(ref glowRadius, value); }

        /// <summary>Grows (+) or shrinks (-) the glow before it is blurred.</summary>
        public float GlowSpread { get => glowSpread; set => Set(ref glowSpread, value); }

        /// <summary>Makes the glow denser without spreading it further. 1 leaves it as is.</summary>
        public float GlowIntensity { get => glowIntensity; set => Set(ref glowIntensity, value); }

        /// <summary>
        /// Limits the glow to one axis, from -1 to 1. -1 keeps it left and right only, 1 keeps it above
        /// and below only, and 0 leaves it the same on both axes.
        /// </summary>
        public float GlowAxis { get => glowAxis; set => Set(ref glowAxis, Mathf.Clamp(value, -1f, 1f)); }

        // ---------- outline ----------
        /// <summary>Draws a stroke along the shape's edge.</summary>
        public bool Outline { get => outline; set => Set(ref outline, value); }

        /// <summary>Single color, or a gradient across the shape.</summary>
        public GradientMode OutlineGradient { get => outlineGradient; set => Set(ref outlineGradient, value); }

        /// <summary>Color of the outline stroke.</summary>
        public Color OutlineColor { get => outlineColor; set => Set(ref outlineColor, value); }

        /// <summary>Color the outline's gradient ends on.</summary>
        public Color OutlineColor2 { get => outlineColor2; set => Set(ref outlineColor2, value); }

        /// <summary>Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.</summary>
        public float OutlineGradientAngle { get => outlineGradientAngle; set => Set(ref outlineGradientAngle, value); }

        /// <summary>Fades this effect out. 1 is fully visible.</summary>
        public float OutlineOpacity { get => outlineOpacity; set => Set(ref outlineOpacity, value); }

        /// <summary>How this effect combines with what is behind it.</summary>
        public EffectBlendMode OutlineBlendMode { get => outlineBlendMode; set => Set(ref outlineBlendMode, value); }

        /// <summary>Where the stroke sits relative to the shape's edge.</summary>
        public OutlinePlacement OutlinePlacement { get => outlinePlacement; set => Set(ref outlinePlacement, value); }

        /// <summary>
        /// Moves the stroke off the edge, on top of Placement. Positive pushes it outward, negative
        /// inward.
        /// </summary>
        public float OutlineDistance { get => outlineDistance; set => Set(ref outlineDistance, value); }

        /// <summary>Stroke width, in canvas units.</summary>
        public float OutlineWidth { get => outlineWidth; set => Set(ref outlineWidth, value); }

        /// <summary>How soft the stroke's edges are, in canvas units. 0 is crisp.</summary>
        public float OutlineSoftness { get => outlineSoftness; set => Set(ref outlineSoftness, value); }

        // ---------- bevel ----------
        /// <summary>Shades the shape's edges so it looks raised or pressed in.</summary>
        public bool Bevel { get => bevel; set => Set(ref bevel, value); }

        /// <summary>Width of the shaded edge band, in canvas units.</summary>
        public float BevelWidth { get => bevelWidth; set => Set(ref bevelWidth, value); }

        /// <summary>How strong the shading is. 1 is the standard look.</summary>
        public float BevelDepth { get => bevelDepth; set => Set(ref bevelDepth, value); }

        /// <summary>
        /// Softens the shading and rounds the transitions between edges, in canvas units. 0 is a
        /// crisp chisel.
        /// </summary>
        public float BevelSoftness { get => bevelSoftness; set => Set(ref bevelSoftness, value); }

        /// <summary>Direction the light comes from, in degrees. 0 = right, 90 = up.</summary>
        public float BevelAngle { get => bevelAngle; set => Set(ref bevelAngle, value); }

        /// <summary>Flips the lighting so the shape looks pressed in instead of raised.</summary>
        public bool BevelInvert { get => bevelInvert; set => Set(ref bevelInvert, value); }

        /// <summary>Color of the lit edges.</summary>
        public Color BevelHighlightColor { get => bevelHighlightColor; set => Set(ref bevelHighlightColor, value); }

        /// <summary>Fades the lit edges out. 1 is fully visible.</summary>
        public float BevelHighlightOpacity
        {
            get => bevelHighlightOpacity;
            set => Set(ref bevelHighlightOpacity, value);
        }

        /// <summary>How the lit edges combine with what is behind them.</summary>
        public EffectBlendMode BevelHighlightBlendMode
        {
            get => bevelHighlightBlendMode;
            set => Set(ref bevelHighlightBlendMode, value);
        }

        /// <summary>Color of the shaded edges.</summary>
        public Color BevelShadowColor { get => bevelShadowColor; set => Set(ref bevelShadowColor, value); }

        /// <summary>Fades the shaded edges out. 1 is fully visible.</summary>
        public float BevelShadowOpacity { get => bevelShadowOpacity; set => Set(ref bevelShadowOpacity, value); }

        /// <summary>How the shaded edges combine with what is behind them.</summary>
        public EffectBlendMode BevelShadowBlendMode
        {
            get => bevelShadowBlendMode;
            set => Set(ref bevelShadowBlendMode, value);
        }

        // ---------- background blur ----------
        /// <summary>
        /// Frosted-glass blur of whatever renders behind this shape. Check the manual's performance
        /// notes before using it on mobile.
        /// </summary>
        public bool BackgroundBlur { get => backgroundBlur; set => Set(ref backgroundBlur, value); }

        /// <summary>How strong the blur is, in canvas units.</summary>
        public float BackgroundBlurRadius { get => backgroundBlurRadius; set => Set(ref backgroundBlurRadius, value); }

        /// <summary>Mix between the sharp and the blurred background. 1 is fully blurred.</summary>
        public float BackgroundBlurOpacity
        {
            get => backgroundBlurOpacity;
            set => Set(ref backgroundBlurOpacity, value);
        }

        /// <summary>
        /// How many samples the blur takes. Lower settings cost less on mobile; the difference
        /// shows most on busy, high-contrast backgrounds.
        /// </summary>
        public BlurQuality BackgroundBlurQuality
        {
            get => backgroundBlurQuality;
            set => Set(ref backgroundBlurQuality, value);
        }

        /// <summary>
        /// Smooth shows less grain but can ripple on a moving background. Stable, the default, stays
        /// steady. Both cost the same. URP and HDRP only: the Built-in pipeline ignores it.
        /// </summary>
        public BlurFilter BackgroundBlurFilter
        {
            get => backgroundBlurFilter;
            set => Set(ref backgroundBlurFilter, value);
        }

        // ---------- masking ----------
        /// <summary>
        /// None: no masking. Simple: clip children to this shape with a Unity Mask component (hard
        /// edges). Soft: smooth rounded clipping of child images, shapes and text, with off-screen
        /// children skipped. One soft mask can be active at a time.
        /// </summary>
        public MaskingMode MaskingMode { get => maskingMode; set => Set(ref maskingMode, value); }

        /// <summary>
        /// Let this shape's effects be clipped by a parent Mask or RectMask2D. Turn off so big
        /// shadows or glows can spill out.
        /// </summary>
        public bool Maskable { get => maskable; set => Set(ref maskable, value); }

        /// <summary>
        /// Soft mask only. Shrinks the clip area per side, in canvas units (X left, Y right, Z top,
        /// W bottom). Negative values let children spill out.
        /// </summary>
        public Vector4 MaskingPadding { get => maskingPadding; set => Set(ref maskingPadding, value); }

        /// <summary>
        /// Soft mask only. Fades the clip out over this distance per side, in canvas units (X left,
        /// Y right, Z top, W bottom). 0 leaves that side a hard edge.
        /// </summary>
        public Vector4 MaskingSoftness { get => maskingSoftness; set => Set(ref maskingSoftness, value); }

        // ---------- progress ----------
        /// <summary>
        /// Reveal only part of the shape, like an Image's Fill Amount. Drive Amount from script or
        /// the Animator.
        /// </summary>
        public bool Progress { get => progress; set => Set(ref progress, value); }

        /// <summary>How much of the shape is shown, from 0 to 1.</summary>
        public float ProgressAmount { get => progressAmount; set => Set(ref progressAmount, Mathf.Clamp01(value)); }

        /// <summary>Linear: a straight wipe along one edge. Radial: a sweep around the center, like a clock.</summary>
        public ProgressMethod ProgressMethod { get => progressMethod; set => Set(ref progressMethod, value); }

        /// <summary>Linear: the edge the shape fills from. Radial: the angle the sweep starts at.</summary>
        public ProgressOrigin ProgressOrigin { get => progressOrigin; set => Set(ref progressOrigin, value); }

        /// <summary>Radial only. Sweep clockwise instead of counter-clockwise.</summary>
        public bool ProgressClockwise { get => progressClockwise; set => Set(ref progressClockwise, value); }

        /// <summary>Which effects the wipe trims. Unticked effects always draw in full.</summary>
        public ProgressTargets ProgressTargets { get => progressTargets; set => Set(ref progressTargets, value); }

        // ---------- states ----------
        /// <summary>
        /// The Selectable whose interaction drives this shape's state looks. Assigning one in the
        /// inspector also sets its own Transition and Navigation to None.
        /// </summary>
        public Selectable SelectableButton { get => selectableButton; set => SetRef(ref selectableButton, value); }

        /// <summary>
        /// Cross-fade time into the Normal state, in seconds. 0 switches instantly. Every other state
        /// uses this too, unless it overrides it on its own tab.
        /// </summary>
        public float TransitionDuration { get => transitionDuration; set => Set(ref transitionDuration, value); }

        /// <summary>
        /// Shape of the cross-fade into the Normal state over time. Linear is a steady rate; the
        /// others start or end slower, and Back, Elastic and Bounce carry the shape past its target
        /// and back. Every other state uses this too, unless it overrides it on its own tab.
        /// </summary>
        public EasingMethod EasingMethod { get => easingMethod; set => Set(ref easingMethod, value); }

        /// <summary>
        /// How strong the Normal state's easing is, from 1 to 10. 3 is the classic curve for every
        /// method, lower is gentler and higher is more extreme. Linear ignores it. Every other state
        /// uses this too, unless it overrides it on its own tab.
        /// </summary>
        public int EasingStrength
        {
            get => easingStrength;
            set => Set(ref easingStrength, Mathf.Clamp(value, UIShapeEasing.MinStrength, UIShapeEasing.MaxStrength));
        }

        /// <summary>
        /// How far this state moves the shape, in canvas units. The Rect Transform holds the resting
        /// position and this is added to it, so the value is 0 unless a state overrides it.
        /// </summary>
        public Vector2 TransformOffset { get => transformOffset; set => Set(ref transformOffset, value); }

        /// <summary>
        /// How much wider and taller this state makes the shape, in canvas units. Added to the Rect
        /// Transform's own size, and measured away from the pivot, so a pivot on the left edge keeps
        /// that edge still. The value is 0 unless a state overrides it.
        /// </summary>
        public Vector2 TransformSize { get => transformSize; set => Set(ref transformSize, value); }

        /// <summary>
        /// How far this state turns the shape, in degrees. Added to the Rect Transform's own rotation.
        /// </summary>
        public float TransformRotation { get => transformRotation; set => Set(ref transformRotation, value); }

        /// <summary>
        /// How much this state resizes the shape. 1 is its resting size, 1.05 is five percent bigger.
        /// Multiplied onto the Rect Transform's own scale.
        /// </summary>
        public Vector2 TransformScale { get => transformScale; set => Set(ref transformScale, value); }

        /// <summary>
        /// Copies a saved style onto this shape, changing how it looks right now. The style asset
        /// itself is never modified.
        /// </summary>
        /// <remarks>
        /// This applies the style's values the same way loading it in the inspector does. A style
        /// saved from a state tab only carries that state's overrides, so applying one changes just
        /// those properties and leaves the rest of the shape alone.
        /// </remarks>
        public void ApplyStyle(UIShapeStyleAsset asset)
        {
            if (asset == null || asset.style == null) return;
            asset.style.ApplyTo(this);
            _dirty = true;
        }

        /// <summary>
        /// Rechecks which text labels this shape drives with its button states. Call it after adding
        /// or removing a label under the shape at runtime.
        /// </summary>
        public void RefreshTexts()
        {
            InvalidateTextTargets();
            _dirty = true;
        }
    }
}
