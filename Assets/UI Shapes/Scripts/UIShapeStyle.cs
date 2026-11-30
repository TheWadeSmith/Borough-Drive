using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Per-state style block for UIShape button transitions. Every property has a matching
    /// *Override flag: only checked properties are applied in that state, everything else keeps the
    /// image's base (Normal) look. (raycastTarget is interaction, not style, and is never touched.)
    /// The value fields are also used as plain snapshots (ApplyTo/ApplyBlend), where the
    /// override flags are ignored. ApplyTo is the exception to "every property": it writes the LOOK
    /// only, leaving the transition settings and the transform deltas on the shape, because a saved
    /// style must not carry how fast a control reacts or where a state nudges it.
    /// </summary>
    [Serializable]
    internal class UIShapeStyle
    {
        [SerializeField] internal bool borderModeOverride;
        [SerializeField] internal BorderMode borderMode = BorderMode.Uniform;
        [SerializeField] internal bool cornerRadiusOverride;
        [Min(0f)] [SerializeField] internal float cornerRadius = 12f;
        [FormerlySerializedAs("topLeftRadiusOverride")] [SerializeField] internal bool cornerRadiusTopLeftOverride;
        [Min(0f)] [FormerlySerializedAs("topLeftRadius")] [SerializeField] internal float cornerRadiusTopLeft = 12f;
        [FormerlySerializedAs("topRightRadiusOverride")] [SerializeField] internal bool cornerRadiusTopRightOverride;
        [Min(0f)] [FormerlySerializedAs("topRightRadius")] [SerializeField] internal float cornerRadiusTopRight = 12f;
        [FormerlySerializedAs("bottomRightRadiusOverride")] [SerializeField] internal bool cornerRadiusBottomRightOverride;
        [Min(0f)] [FormerlySerializedAs("bottomRightRadius")] [SerializeField] internal float cornerRadiusBottomRight = 12f;
        [FormerlySerializedAs("bottomLeftRadiusOverride")] [SerializeField] internal bool cornerRadiusBottomLeftOverride;
        [Min(0f)] [FormerlySerializedAs("bottomLeftRadius")] [SerializeField] internal float cornerRadiusBottomLeft = 12f;
        [SerializeField] internal bool cornerStyleOverride;
        [SerializeField] internal CornerStyle cornerStyle = CornerStyle.Sharp;
        [FormerlySerializedAs("squarenessOverride")] [SerializeField] internal bool cornerSquarenessOverride;
        [Range(0f, 1f)] [FormerlySerializedAs("squareness")] [SerializeField] internal float cornerSquareness = 0.5f;
        [SerializeField] internal bool skew;
        [SerializeField] internal bool skewAngleOverride;
        [Range(-80f, 80f)] [SerializeField] internal float skewAngle;
        [SerializeField] internal bool skewAxisOverride;
        [SerializeField] internal SkewAxis skewAxis = SkewAxis.Horizontal;
        [SerializeField] internal bool skewModeOverride;
        [SerializeField] internal SkewMode skewMode = SkewMode.Parallel;
        [SerializeField] internal bool skewAngle2Override;
        [Range(-80f, 80f)] [SerializeField] internal float skewAngle2;
        [SerializeField] internal bool skewCorrectionOverride;
        [SerializeField] internal bool skewCorrection;

        [SerializeField] internal bool fill = true;
        [SerializeField] internal bool fillGradientOverride;
        [SerializeField] internal GradientMode fillGradient = GradientMode.None;
        [SerializeField] internal bool fillColorOverride;
        [SerializeField] internal Color fillColor = Color.white;
        [SerializeField] internal bool fillGradientColorsOverride;
        [SerializeField] internal Gradient fillGradientColors = NewDefaultGradient();
        [SerializeField] internal bool fillGradientAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float fillGradientAngle = -90f;
        [SerializeField] internal bool fillOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float fillOpacity = 1f;
        [SerializeField] internal bool texture;
        [SerializeField] internal bool textureSpriteOverride;
        [SerializeField] internal Sprite textureSprite;
        [SerializeField] internal bool textureFitOverride;
        [SerializeField] internal TextureFit textureFit = TextureFit.Stretch;
        [SerializeField] internal bool texturePixelsPerUnitMultiplierOverride;
        [Min(0.01f)] [SerializeField] internal float texturePixelsPerUnitMultiplier = 1f;
        [SerializeField] internal bool textureFillCenterOverride;
        [SerializeField] internal bool textureFillCenter = true;
        [SerializeField] internal bool textureGradientOverride;
        [SerializeField] internal GradientMode textureGradient = GradientMode.None;
        [SerializeField] internal bool textureColorOverride;
        [SerializeField] internal Color textureColor = Color.white;
        [SerializeField] internal bool textureColor2Override;
        [SerializeField] internal Color textureColor2 = Color.white;
        [SerializeField] internal bool textureGradientAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float textureGradientAngle = -90f;
        [SerializeField] internal bool textureGrayscaleOverride;
        [SerializeField] internal bool textureGrayscale;
        [SerializeField] internal bool textureBlendModeOverride;
        [SerializeField] internal EffectBlendMode textureBlendMode = EffectBlendMode.Normal;
        [SerializeField] internal bool textureOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float textureOpacity = 1f;

        [SerializeField] internal bool dropShadow;
        [FormerlySerializedAs("shadowGradientOverride")] [SerializeField] internal bool dropShadowGradientOverride;
        [FormerlySerializedAs("shadowGradient")] [SerializeField] internal GradientMode dropShadowGradient = GradientMode.None;
        [FormerlySerializedAs("shadowColorOverride")] [SerializeField] internal bool dropShadowColorOverride;
        [FormerlySerializedAs("shadowColor")] [SerializeField] internal Color dropShadowColor = Color.black;
        [FormerlySerializedAs("shadowColor2Override")] [SerializeField] internal bool dropShadowColor2Override;
        [FormerlySerializedAs("shadowColor2")] [SerializeField] internal Color dropShadowColor2 = Color.black;
        [FormerlySerializedAs("shadowGradientAngleOverride")] [SerializeField] internal bool dropShadowGradientAngleOverride;
        [Range(-180f, 180f)] [FormerlySerializedAs("shadowGradientAngle")] [SerializeField] internal float dropShadowGradientAngle = -90f;
        [FormerlySerializedAs("shadowOpacityOverride")] [SerializeField] internal bool dropShadowOpacityOverride;
        [Range(0f, 1f)] [FormerlySerializedAs("shadowOpacity")] [SerializeField] internal float dropShadowOpacity = 0.4f;
        [FormerlySerializedAs("shadowBlendModeOverride")] [SerializeField] internal bool dropShadowBlendModeOverride;
        [FormerlySerializedAs("shadowBlendMode")] [SerializeField] internal EffectBlendMode dropShadowBlendMode = EffectBlendMode.Normal;
        [FormerlySerializedAs("shadowRadiusOverride")] [SerializeField] internal bool dropShadowRadiusOverride;
        [Min(0f)] [FormerlySerializedAs("shadowRadius")] [SerializeField] internal float dropShadowRadius = 40f;
        [FormerlySerializedAs("shadowDistanceOverride")] [SerializeField] internal bool dropShadowDistanceOverride;
        [FormerlySerializedAs("shadowDistance")] [SerializeField] internal float dropShadowDistance = 10f;
        [FormerlySerializedAs("shadowAngleOverride")] [SerializeField] internal bool dropShadowAngleOverride;
        [Range(-180f, 180f)] [FormerlySerializedAs("shadowAngle")] [SerializeField] internal float dropShadowAngle = -60f;
        [FormerlySerializedAs("shadowSpreadOverride")] [SerializeField] internal bool dropShadowSpreadOverride;
        [FormerlySerializedAs("shadowSpread")] [SerializeField] internal float dropShadowSpread;
        [FormerlySerializedAs("shadowIntensityOverride")] [SerializeField] internal bool dropShadowIntensityOverride;
        [Range(0.1f, 10f)] [FormerlySerializedAs("shadowIntensity")] [SerializeField] internal float dropShadowIntensity = 1f;
        [SerializeField] internal bool dropShadowAxisOverride;
        [AxisSlider] [SerializeField] internal float dropShadowAxis;

        [SerializeField] internal bool innerShadow;
        [SerializeField] internal bool innerShadowGradientOverride;
        [SerializeField] internal GradientMode innerShadowGradient = GradientMode.None;
        [SerializeField] internal bool innerShadowColorOverride;
        [SerializeField] internal Color innerShadowColor = Color.black;
        [SerializeField] internal bool innerShadowColor2Override;
        [SerializeField] internal Color innerShadowColor2 = Color.black;
        [SerializeField] internal bool innerShadowGradientAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float innerShadowGradientAngle = -90f;
        [SerializeField] internal bool innerShadowOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float innerShadowOpacity = 0.5f;
        [SerializeField] internal bool innerShadowBlendModeOverride;
        [SerializeField] internal EffectBlendMode innerShadowBlendMode = EffectBlendMode.Normal;
        [SerializeField] internal bool innerShadowRadiusOverride;
        [Min(0f)] [SerializeField] internal float innerShadowRadius = 12f;
        [SerializeField] internal bool innerShadowDistanceOverride;
        [SerializeField] internal float innerShadowDistance = 4f;
        [SerializeField] internal bool innerShadowAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float innerShadowAngle = -60f;
        [SerializeField] internal bool innerShadowSpreadOverride;
        [SerializeField] internal float innerShadowSpread;
        [SerializeField] internal bool innerShadowIntensityOverride;
        [Range(0.1f, 10f)] [SerializeField] internal float innerShadowIntensity = 1f;
        [SerializeField] internal bool innerShadowAxisOverride;
        [AxisSlider] [SerializeField] internal float innerShadowAxis;

        [SerializeField] internal bool glow;
        [SerializeField] internal bool glowGradientOverride;
        [SerializeField] internal GradientMode glowGradient = GradientMode.None;
        [SerializeField] internal bool glowColorOverride;
        [SerializeField] internal Color glowColor = Color.white;
        [SerializeField] internal bool glowColor2Override;
        [SerializeField] internal Color glowColor2 = Color.white;
        [SerializeField] internal bool glowGradientAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float glowGradientAngle = -90f;
        [SerializeField] internal bool glowOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float glowOpacity = 0.5f;
        [SerializeField] internal bool glowBlendModeOverride;
        [SerializeField] internal EffectBlendMode glowBlendMode = EffectBlendMode.Additive;
        [SerializeField] internal bool glowRadiusOverride;
        [Min(0f)] [SerializeField] internal float glowRadius = 24f;
        [SerializeField] internal bool glowSpreadOverride;
        [SerializeField] internal float glowSpread;
        [SerializeField] internal bool glowIntensityOverride;
        [Range(0.1f, 10f)] [SerializeField] internal float glowIntensity = 1f;
        [SerializeField] internal bool glowAxisOverride;
        [AxisSlider] [SerializeField] internal float glowAxis;

        [SerializeField] internal bool outline;
        [SerializeField] internal bool outlineGradientOverride;
        [SerializeField] internal GradientMode outlineGradient = GradientMode.None;
        [SerializeField] internal bool outlineColorOverride;
        [SerializeField] internal Color outlineColor = Color.black;
        [SerializeField] internal bool outlineColor2Override;
        [SerializeField] internal Color outlineColor2 = Color.black;
        [SerializeField] internal bool outlineGradientAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float outlineGradientAngle = -90f;
        [SerializeField] internal bool outlineOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float outlineOpacity = 1f;
        [SerializeField] internal bool outlineBlendModeOverride;
        [SerializeField] internal EffectBlendMode outlineBlendMode = EffectBlendMode.Normal;
        [SerializeField] internal bool outlinePlacementOverride;
        [SerializeField] internal OutlinePlacement outlinePlacement = OutlinePlacement.Inside;
        [SerializeField] internal bool outlineDistanceOverride;
        [SerializeField] internal float outlineDistance;
        [SerializeField] internal bool outlineWidthOverride;
        [Min(0f)] [SerializeField] internal float outlineWidth = 3f;
        [SerializeField] internal bool outlineSoftnessOverride;
        [Min(0f)] [SerializeField] internal float outlineSoftness;

        [SerializeField] internal bool bevel;
        [SerializeField] internal bool bevelWidthOverride;
        [Min(0f)] [SerializeField] internal float bevelWidth = 6f;
        [SerializeField] internal bool bevelDepthOverride;
        [Range(0f, 3f)] [SerializeField] internal float bevelDepth = 1f;
        [SerializeField] internal bool bevelSoftnessOverride;
        [Min(0f)] [SerializeField] internal float bevelSoftness = 2f;
        [SerializeField] internal bool bevelAngleOverride;
        [Range(-180f, 180f)] [SerializeField] internal float bevelAngle = 120f;
        [SerializeField] internal bool bevelInvertOverride;
        [SerializeField] internal bool bevelInvert;
        [SerializeField] internal bool bevelHighlightColorOverride;
        [SerializeField] internal Color bevelHighlightColor = Color.white;
        [SerializeField] internal bool bevelHighlightOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float bevelHighlightOpacity = 0.75f;
        [SerializeField] internal bool bevelHighlightBlendModeOverride;
        [SerializeField] internal EffectBlendMode bevelHighlightBlendMode = EffectBlendMode.Additive;
        [SerializeField] internal bool bevelShadowColorOverride;
        [SerializeField] internal Color bevelShadowColor = Color.black;
        [SerializeField] internal bool bevelShadowOpacityOverride;
        [Range(0f, 1f)] [SerializeField] internal float bevelShadowOpacity = 0.75f;
        [SerializeField] internal bool bevelShadowBlendModeOverride;
        [SerializeField] internal EffectBlendMode bevelShadowBlendMode = EffectBlendMode.Normal;

        [SerializeField] internal bool backgroundBlur;
        [FormerlySerializedAs("blurRadiusOverride")] [SerializeField] internal bool backgroundBlurRadiusOverride;
        [Range(0f, 200f)] [FormerlySerializedAs("blurRadius")] [SerializeField] internal float backgroundBlurRadius = 24f;
        [FormerlySerializedAs("blurOpacityOverride")] [SerializeField] internal bool backgroundBlurOpacityOverride;
        [Range(0f, 1f)] [FormerlySerializedAs("blurOpacity")] [SerializeField] internal float backgroundBlurOpacity = 1f;
        [FormerlySerializedAs("blurQualityOverride")] [SerializeField] internal bool backgroundBlurQualityOverride;
        [FormerlySerializedAs("blurQuality")] [SerializeField] internal BlurQuality backgroundBlurQuality = BlurQuality.High;
        [SerializeField] internal bool backgroundBlurFilterOverride;
        [SerializeField] internal BlurFilter backgroundBlurFilter = BlurFilter.Stable;

        // How this state is faded INTO, from whichever state the shape was in. Resolved before the
        // cross-fade starts and held for its whole run, so these never take part in the blend itself.
        [SerializeField] internal bool transitionDurationOverride;
        [Range(0f, 3f)] [SerializeField] internal float transitionDuration = 0.1f;
        [SerializeField] internal bool easingMethodOverride;
        [SerializeField] internal EasingMethod easingMethod = EasingMethod.Linear;
        [SerializeField] internal bool easingStrengthOverride;
        [Range(UIShapeEasing.MinStrength, UIShapeEasing.MaxStrength)]
        [SerializeField] internal int easingStrength = UIShapeEasing.DefaultStrength;

        // Transform deltas on top of the Rect Transform's own values (offset and size in canvas units,
        // rotation in degrees around Z, scale as a multiplier). Neutral is (0,0) / (0,0) / 0 / (1,1).
        [SerializeField] internal bool transformOffsetOverride;
        [SerializeField] internal Vector2 transformOffset;
        [SerializeField] internal bool transformSizeOverride;
        [SerializeField] internal Vector2 transformSize;
        [SerializeField] internal bool transformRotationOverride;
        [SerializeField] internal float transformRotation;
        [SerializeField] internal bool transformScaleOverride;
        [SerializeField] internal Vector2 transformScale = Vector2.one;
        // Version bit for the fields above: data serialized before they existed reads false (and reads
        // transformScale as (0,0), which would collapse the shape). UIShape.OnAfterDeserialize repairs
        // those blocks. Never renamed, never removed - customers' saved style assets outlive versions.
        [SerializeField] internal bool transformFieldsInit = true;

        // Text Transitions are NOT here: they are authored per label, so their values live on UIShape
        // in `textLabels` (one block per label per state) rather than in this shared per-state style.

        /// <summary>
        /// Neutralizes the transform fields of a block deserialized from data written before they
        /// existed (its transformScale reads (0,0), which would collapse the shape). Called from the
        /// owning object's OnAfterDeserialize; a no-op once the version bit is set.
        /// </summary>
        internal void RepairTransformFields()
        {
            if (transformFieldsInit) return;
            // transformSize is deliberately absent: it is an ADDED delta, so its neutral value is the
            // (0,0) that data written before it already reads. Only the multiplier needs repairing.
            transformOffset = Vector2.zero;
            transformRotation = 0f;
            transformScale = Vector2.one;
            transformOffsetOverride = false;
            transformRotationOverride = false;
            transformScaleOverride = false;
            transformFieldsInit = true;
        }

        /// <summary>Copies the image's current values into this style's value fields (overrides untouched).</summary>
        internal void CopyFrom(UIShape img)
        {
            borderMode = img.borderMode;
            cornerRadius = img.cornerRadius;
            cornerRadiusTopLeft = img.cornerRadiusTopLeft;
            cornerRadiusTopRight = img.cornerRadiusTopRight;
            cornerRadiusBottomRight = img.cornerRadiusBottomRight;
            cornerRadiusBottomLeft = img.cornerRadiusBottomLeft;
            cornerStyle = img.cornerStyle;
            cornerSquareness = img.cornerSquareness;
            skew = img.skew;
            skewAngle = img.skewAngle;
            skewAxis = img.skewAxis;
            skewMode = img.skewMode;
            skewAngle2 = img.skewAngle2;
            skewCorrection = img.skewCorrection;

            fill = img.fill;
            fillGradient = img.fillGradient;
            fillColor = img.fillColor;
            CopyGradient(img.fillGradientColors, fillGradientColors);
            fillGradientAngle = img.fillGradientAngle;
            fillOpacity = img.fillOpacity;
            texture = img.texture;
            textureSprite = img.textureSprite;
            textureFit = img.textureFit;
            texturePixelsPerUnitMultiplier = img.texturePixelsPerUnitMultiplier;
            textureFillCenter = img.textureFillCenter;
            textureGradient = img.textureGradient;
            textureColor = img.textureColor;
            textureColor2 = img.textureColor2;
            textureGradientAngle = img.textureGradientAngle;
            textureGrayscale = img.textureGrayscale;
            textureBlendMode = img.textureBlendMode;
            textureOpacity = img.textureOpacity;

            dropShadow = img.dropShadow;
            dropShadowGradient = img.dropShadowGradient;
            dropShadowColor = img.dropShadowColor;
            dropShadowColor2 = img.dropShadowColor2;
            dropShadowGradientAngle = img.dropShadowGradientAngle;
            dropShadowOpacity = img.dropShadowOpacity;
            dropShadowBlendMode = img.dropShadowBlendMode;
            dropShadowRadius = img.dropShadowRadius;
            dropShadowAxis = img.dropShadowAxis;
            dropShadowDistance = img.dropShadowDistance;
            dropShadowAngle = img.dropShadowAngle;
            dropShadowSpread = img.dropShadowSpread;
            dropShadowIntensity = img.dropShadowIntensity;

            innerShadow = img.innerShadow;
            innerShadowGradient = img.innerShadowGradient;
            innerShadowColor = img.innerShadowColor;
            innerShadowColor2 = img.innerShadowColor2;
            innerShadowGradientAngle = img.innerShadowGradientAngle;
            innerShadowOpacity = img.innerShadowOpacity;
            innerShadowBlendMode = img.innerShadowBlendMode;
            innerShadowRadius = img.innerShadowRadius;
            innerShadowAxis = img.innerShadowAxis;
            innerShadowDistance = img.innerShadowDistance;
            innerShadowAngle = img.innerShadowAngle;
            innerShadowSpread = img.innerShadowSpread;
            innerShadowIntensity = img.innerShadowIntensity;

            glow = img.glow;
            glowGradient = img.glowGradient;
            glowColor = img.glowColor;
            glowColor2 = img.glowColor2;
            glowGradientAngle = img.glowGradientAngle;
            glowOpacity = img.glowOpacity;
            glowBlendMode = img.glowBlendMode;
            glowRadius = img.glowRadius;
            glowAxis = img.glowAxis;
            glowSpread = img.glowSpread;
            glowIntensity = img.glowIntensity;

            outline = img.outline;
            outlineGradient = img.outlineGradient;
            outlineColor = img.outlineColor;
            outlineColor2 = img.outlineColor2;
            outlineGradientAngle = img.outlineGradientAngle;
            outlineOpacity = img.outlineOpacity;
            outlineBlendMode = img.outlineBlendMode;
            outlinePlacement = img.outlinePlacement;
            outlineDistance = img.outlineDistance;
            outlineWidth = img.outlineWidth;
            outlineSoftness = img.outlineSoftness;

            bevel = img.bevel;
            bevelWidth = img.bevelWidth;
            bevelDepth = img.bevelDepth;
            bevelSoftness = img.bevelSoftness;
            bevelAngle = img.bevelAngle;
            bevelInvert = img.bevelInvert;
            bevelHighlightColor = img.bevelHighlightColor;
            bevelHighlightOpacity = img.bevelHighlightOpacity;
            bevelHighlightBlendMode = img.bevelHighlightBlendMode;
            bevelShadowColor = img.bevelShadowColor;
            bevelShadowOpacity = img.bevelShadowOpacity;
            bevelShadowBlendMode = img.bevelShadowBlendMode;

            backgroundBlur = img.backgroundBlur;
            backgroundBlurRadius = img.backgroundBlurRadius;
            backgroundBlurOpacity = img.backgroundBlurOpacity;
            backgroundBlurQuality = img.backgroundBlurQuality;
            backgroundBlurFilter = img.backgroundBlurFilter;

            transitionDuration = img.transitionDuration;
            easingMethod = img.easingMethod;
            easingStrength = img.easingStrength;
            transformOffset = img.transformOffset;
            transformSize = img.transformSize;
            transformRotation = img.transformRotation;
            transformScale = img.transformScale;

        }

        /// <summary>Writes the value fields to the image (overrides ignored - use Merge first for states).
        /// Only for deliberate, persistent writes: the editor state-preview does NOT go through here,
        /// it layers onto the composed output via UIShape.SetEditorPreviewStyle.</summary>
        internal void ApplyTo(UIShape img)
        {
            img.borderMode = borderMode;
            img.cornerRadius = cornerRadius;
            img.cornerRadiusTopLeft = cornerRadiusTopLeft;
            img.cornerRadiusTopRight = cornerRadiusTopRight;
            img.cornerRadiusBottomRight = cornerRadiusBottomRight;
            img.cornerRadiusBottomLeft = cornerRadiusBottomLeft;
            img.cornerStyle = cornerStyle;
            img.cornerSquareness = cornerSquareness;
            img.skew = skew;
            img.skewAngle = skewAngle;
            img.skewAxis = skewAxis;
            img.skewMode = skewMode;
            img.skewAngle2 = skewAngle2;
            img.skewCorrection = skewCorrection;

            img.fill = fill;
            img.fillGradient = fillGradient;
            img.fillColor = fillColor;
            CopyGradient(fillGradientColors, img.fillGradientColors);
            img.fillGradientAngle = fillGradientAngle;
            img.fillOpacity = fillOpacity;
            img.texture = texture;
            img.textureSprite = textureSprite;
            img.textureFit = textureFit;
            img.texturePixelsPerUnitMultiplier = texturePixelsPerUnitMultiplier;
            img.textureFillCenter = textureFillCenter;
            img.textureGradient = textureGradient;
            img.textureColor = textureColor;
            img.textureColor2 = textureColor2;
            img.textureGradientAngle = textureGradientAngle;
            img.textureGrayscale = textureGrayscale;
            img.textureBlendMode = textureBlendMode;
            img.textureOpacity = textureOpacity;

            img.dropShadow = dropShadow;
            img.dropShadowGradient = dropShadowGradient;
            img.dropShadowColor = dropShadowColor;
            img.dropShadowColor2 = dropShadowColor2;
            img.dropShadowGradientAngle = dropShadowGradientAngle;
            img.dropShadowOpacity = dropShadowOpacity;
            img.dropShadowBlendMode = dropShadowBlendMode;
            img.dropShadowRadius = dropShadowRadius;
            img.dropShadowAxis = dropShadowAxis;
            img.dropShadowDistance = dropShadowDistance;
            img.dropShadowAngle = dropShadowAngle;
            img.dropShadowSpread = dropShadowSpread;
            img.dropShadowIntensity = dropShadowIntensity;

            img.innerShadow = innerShadow;
            img.innerShadowGradient = innerShadowGradient;
            img.innerShadowColor = innerShadowColor;
            img.innerShadowColor2 = innerShadowColor2;
            img.innerShadowGradientAngle = innerShadowGradientAngle;
            img.innerShadowOpacity = innerShadowOpacity;
            img.innerShadowBlendMode = innerShadowBlendMode;
            img.innerShadowRadius = innerShadowRadius;
            img.innerShadowAxis = innerShadowAxis;
            img.innerShadowDistance = innerShadowDistance;
            img.innerShadowAngle = innerShadowAngle;
            img.innerShadowSpread = innerShadowSpread;
            img.innerShadowIntensity = innerShadowIntensity;

            img.glow = glow;
            img.glowGradient = glowGradient;
            img.glowColor = glowColor;
            img.glowColor2 = glowColor2;
            img.glowGradientAngle = glowGradientAngle;
            img.glowOpacity = glowOpacity;
            img.glowBlendMode = glowBlendMode;
            img.glowRadius = glowRadius;
            img.glowAxis = glowAxis;
            img.glowSpread = glowSpread;
            img.glowIntensity = glowIntensity;

            img.outline = outline;
            img.outlineGradient = outlineGradient;
            img.outlineColor = outlineColor;
            img.outlineColor2 = outlineColor2;
            img.outlineGradientAngle = outlineGradientAngle;
            img.outlineOpacity = outlineOpacity;
            img.outlineBlendMode = outlineBlendMode;
            img.outlinePlacement = outlinePlacement;
            img.outlineDistance = outlineDistance;
            img.outlineWidth = outlineWidth;
            img.outlineSoftness = outlineSoftness;

            img.bevel = bevel;
            img.bevelWidth = bevelWidth;
            img.bevelDepth = bevelDepth;
            img.bevelSoftness = bevelSoftness;
            img.bevelAngle = bevelAngle;
            img.bevelInvert = bevelInvert;
            img.bevelHighlightColor = bevelHighlightColor;
            img.bevelHighlightOpacity = bevelHighlightOpacity;
            img.bevelHighlightBlendMode = bevelHighlightBlendMode;
            img.bevelShadowColor = bevelShadowColor;
            img.bevelShadowOpacity = bevelShadowOpacity;
            img.bevelShadowBlendMode = bevelShadowBlendMode;

            img.backgroundBlur = backgroundBlur;
            img.backgroundBlurRadius = backgroundBlurRadius;
            img.backgroundBlurOpacity = backgroundBlurOpacity;
            img.backgroundBlurQuality = backgroundBlurQuality;
            img.backgroundBlurFilter = backgroundBlurFilter;

            // The transition settings and the transform deltas are deliberately NOT written here.
            // ApplyTo is the style-load direction, including the public ApplyStyle(asset) call, and a
            // saved style carries the look only. Keep this in step with UIShapeStyleSync.SkipFields:
            // the inspector and the script API must agree on what a style moves.

            img.SetDirty();
        }

        /// <summary>
        /// result = baseStyle with the checked properties of overrides applied on top.
        /// Only value fields of result are written.
        /// </summary>
        internal static void Merge(UIShapeStyle baseStyle, UIShapeStyle overrides,
            UIShapeStyle result)
        {
            UIShapeStyle o = overrides, b = baseStyle;

            result.borderMode = o.borderModeOverride ? o.borderMode : b.borderMode;
            result.cornerRadius = o.cornerRadiusOverride ? o.cornerRadius : b.cornerRadius;
            result.cornerRadiusTopLeft = o.cornerRadiusTopLeftOverride ? o.cornerRadiusTopLeft : b.cornerRadiusTopLeft;
            result.cornerRadiusTopRight = o.cornerRadiusTopRightOverride ? o.cornerRadiusTopRight : b.cornerRadiusTopRight;
            result.cornerRadiusBottomRight = o.cornerRadiusBottomRightOverride ? o.cornerRadiusBottomRight : b.cornerRadiusBottomRight;
            result.cornerRadiusBottomLeft = o.cornerRadiusBottomLeftOverride ? o.cornerRadiusBottomLeft : b.cornerRadiusBottomLeft;
            result.cornerStyle = o.cornerStyleOverride ? o.cornerStyle : b.cornerStyle;
            result.cornerSquareness = o.cornerSquarenessOverride ? o.cornerSquareness : b.cornerSquareness;
            result.skewAngle = o.skewAngleOverride ? o.skewAngle : b.skewAngle;
            result.skewAxis = o.skewAxisOverride ? o.skewAxis : b.skewAxis;
            result.skewMode = o.skewModeOverride ? o.skewMode : b.skewMode;
            result.skewAngle2 = o.skewAngle2Override ? o.skewAngle2 : b.skewAngle2;
            result.skewCorrection = o.skewCorrectionOverride ? o.skewCorrection : b.skewCorrection;
            // Effect enables are applied straight from the state (no override flag): the module
            // header checkbox in a state IS that state's enable.
            result.skew = o.skew;

            result.fill = o.fill;
            result.fillGradient = o.fillGradientOverride ? o.fillGradient : b.fillGradient;
            result.fillColor = o.fillColorOverride ? o.fillColor : b.fillColor;
            CopyGradient(o.fillGradientColorsOverride ? o.fillGradientColors : b.fillGradientColors,
                result.fillGradientColors);
            result.fillGradientAngle = o.fillGradientAngleOverride ? o.fillGradientAngle : b.fillGradientAngle;
            result.fillOpacity = o.fillOpacityOverride ? o.fillOpacity : b.fillOpacity;
            // texture is a module ENABLE (like fill/dropShadow/...): applied straight from the state,
            // no override flag - the module header checkbox in a state IS that state's enable.
            result.texture = o.texture;
            result.textureSprite = o.textureSpriteOverride ? o.textureSprite : b.textureSprite;
            result.textureFit = o.textureFitOverride ? o.textureFit : b.textureFit;
            result.texturePixelsPerUnitMultiplier = o.texturePixelsPerUnitMultiplierOverride
                ? o.texturePixelsPerUnitMultiplier : b.texturePixelsPerUnitMultiplier;
            result.textureFillCenter = o.textureFillCenterOverride ? o.textureFillCenter : b.textureFillCenter;
            result.textureGradient = o.textureGradientOverride ? o.textureGradient : b.textureGradient;
            result.textureColor = o.textureColorOverride ? o.textureColor : b.textureColor;
            result.textureColor2 = o.textureColor2Override ? o.textureColor2 : b.textureColor2;
            result.textureGradientAngle = o.textureGradientAngleOverride
                ? o.textureGradientAngle : b.textureGradientAngle;
            result.textureGrayscale = o.textureGrayscaleOverride ? o.textureGrayscale : b.textureGrayscale;
            result.textureBlendMode = o.textureBlendModeOverride ? o.textureBlendMode : b.textureBlendMode;
            result.textureOpacity = o.textureOpacityOverride ? o.textureOpacity : b.textureOpacity;

            result.dropShadow = o.dropShadow;
            result.dropShadowGradient = o.dropShadowGradientOverride ? o.dropShadowGradient : b.dropShadowGradient;
            result.dropShadowColor = o.dropShadowColorOverride ? o.dropShadowColor : b.dropShadowColor;
            result.dropShadowColor2 = o.dropShadowColor2Override ? o.dropShadowColor2 : b.dropShadowColor2;
            result.dropShadowGradientAngle =
                o.dropShadowGradientAngleOverride ? o.dropShadowGradientAngle : b.dropShadowGradientAngle;
            result.dropShadowOpacity = o.dropShadowOpacityOverride ? o.dropShadowOpacity : b.dropShadowOpacity;
            result.dropShadowBlendMode = o.dropShadowBlendModeOverride ? o.dropShadowBlendMode : b.dropShadowBlendMode;
            result.dropShadowRadius = o.dropShadowRadiusOverride ? o.dropShadowRadius : b.dropShadowRadius;
            result.dropShadowAxis = o.dropShadowAxisOverride ? o.dropShadowAxis : b.dropShadowAxis;
            result.dropShadowDistance = o.dropShadowDistanceOverride ? o.dropShadowDistance : b.dropShadowDistance;
            result.dropShadowAngle = o.dropShadowAngleOverride ? o.dropShadowAngle : b.dropShadowAngle;
            result.dropShadowSpread = o.dropShadowSpreadOverride ? o.dropShadowSpread : b.dropShadowSpread;
            result.dropShadowIntensity = o.dropShadowIntensityOverride ? o.dropShadowIntensity : b.dropShadowIntensity;

            result.innerShadow = o.innerShadow;
            result.innerShadowGradient =
                o.innerShadowGradientOverride ? o.innerShadowGradient : b.innerShadowGradient;
            result.innerShadowColor = o.innerShadowColorOverride ? o.innerShadowColor : b.innerShadowColor;
            result.innerShadowColor2 =
                o.innerShadowColor2Override ? o.innerShadowColor2 : b.innerShadowColor2;
            result.innerShadowGradientAngle =
                o.innerShadowGradientAngleOverride ? o.innerShadowGradientAngle : b.innerShadowGradientAngle;
            result.innerShadowOpacity = o.innerShadowOpacityOverride ? o.innerShadowOpacity : b.innerShadowOpacity;
            result.innerShadowBlendMode =
                o.innerShadowBlendModeOverride ? o.innerShadowBlendMode : b.innerShadowBlendMode;
            result.innerShadowRadius = o.innerShadowRadiusOverride ? o.innerShadowRadius : b.innerShadowRadius;
            result.innerShadowAxis = o.innerShadowAxisOverride ? o.innerShadowAxis : b.innerShadowAxis;
            result.innerShadowDistance =
                o.innerShadowDistanceOverride ? o.innerShadowDistance : b.innerShadowDistance;
            result.innerShadowAngle = o.innerShadowAngleOverride ? o.innerShadowAngle : b.innerShadowAngle;
            result.innerShadowSpread = o.innerShadowSpreadOverride ? o.innerShadowSpread : b.innerShadowSpread;
            result.innerShadowIntensity =
                o.innerShadowIntensityOverride ? o.innerShadowIntensity : b.innerShadowIntensity;

            result.glow = o.glow;
            result.glowGradient = o.glowGradientOverride ? o.glowGradient : b.glowGradient;
            result.glowColor = o.glowColorOverride ? o.glowColor : b.glowColor;
            result.glowColor2 = o.glowColor2Override ? o.glowColor2 : b.glowColor2;
            result.glowGradientAngle = o.glowGradientAngleOverride ? o.glowGradientAngle : b.glowGradientAngle;
            result.glowOpacity = o.glowOpacityOverride ? o.glowOpacity : b.glowOpacity;
            result.glowBlendMode = o.glowBlendModeOverride ? o.glowBlendMode : b.glowBlendMode;
            result.glowRadius = o.glowRadiusOverride ? o.glowRadius : b.glowRadius;
            result.glowAxis = o.glowAxisOverride ? o.glowAxis : b.glowAxis;
            result.glowSpread = o.glowSpreadOverride ? o.glowSpread : b.glowSpread;
            result.glowIntensity = o.glowIntensityOverride ? o.glowIntensity : b.glowIntensity;

            result.outline = o.outline;
            result.outlineGradient = o.outlineGradientOverride ? o.outlineGradient : b.outlineGradient;
            result.outlineColor = o.outlineColorOverride ? o.outlineColor : b.outlineColor;
            result.outlineColor2 = o.outlineColor2Override ? o.outlineColor2 : b.outlineColor2;
            result.outlineGradientAngle =
                o.outlineGradientAngleOverride ? o.outlineGradientAngle : b.outlineGradientAngle;
            result.outlineOpacity = o.outlineOpacityOverride ? o.outlineOpacity : b.outlineOpacity;
            result.outlineBlendMode = o.outlineBlendModeOverride ? o.outlineBlendMode : b.outlineBlendMode;
            result.outlinePlacement = o.outlinePlacementOverride ? o.outlinePlacement : b.outlinePlacement;
            result.outlineDistance = o.outlineDistanceOverride ? o.outlineDistance : b.outlineDistance;
            result.outlineWidth = o.outlineWidthOverride ? o.outlineWidth : b.outlineWidth;
            result.outlineSoftness = o.outlineSoftnessOverride ? o.outlineSoftness : b.outlineSoftness;

            result.bevel = o.bevel;
            result.bevelWidth = o.bevelWidthOverride ? o.bevelWidth : b.bevelWidth;
            result.bevelDepth = o.bevelDepthOverride ? o.bevelDepth : b.bevelDepth;
            result.bevelSoftness = o.bevelSoftnessOverride ? o.bevelSoftness : b.bevelSoftness;
            result.bevelAngle = o.bevelAngleOverride ? o.bevelAngle : b.bevelAngle;
            result.bevelInvert = o.bevelInvertOverride ? o.bevelInvert : b.bevelInvert;
            result.bevelHighlightColor =
                o.bevelHighlightColorOverride ? o.bevelHighlightColor : b.bevelHighlightColor;
            result.bevelHighlightOpacity =
                o.bevelHighlightOpacityOverride ? o.bevelHighlightOpacity : b.bevelHighlightOpacity;
            result.bevelHighlightBlendMode =
                o.bevelHighlightBlendModeOverride ? o.bevelHighlightBlendMode : b.bevelHighlightBlendMode;
            result.bevelShadowColor =
                o.bevelShadowColorOverride ? o.bevelShadowColor : b.bevelShadowColor;
            result.bevelShadowOpacity =
                o.bevelShadowOpacityOverride ? o.bevelShadowOpacity : b.bevelShadowOpacity;
            result.bevelShadowBlendMode =
                o.bevelShadowBlendModeOverride ? o.bevelShadowBlendMode : b.bevelShadowBlendMode;

            result.backgroundBlur = o.backgroundBlur;
            result.backgroundBlurRadius = o.backgroundBlurRadiusOverride ? o.backgroundBlurRadius : b.backgroundBlurRadius;
            result.backgroundBlurOpacity = o.backgroundBlurOpacityOverride ? o.backgroundBlurOpacity : b.backgroundBlurOpacity;
            result.backgroundBlurQuality = o.backgroundBlurQualityOverride ? o.backgroundBlurQuality : b.backgroundBlurQuality;
            result.backgroundBlurFilter = o.backgroundBlurFilterOverride ? o.backgroundBlurFilter : b.backgroundBlurFilter;

            result.transitionDuration = o.transitionDurationOverride ? o.transitionDuration : b.transitionDuration;
            result.easingMethod = o.easingMethodOverride ? o.easingMethod : b.easingMethod;
            result.easingStrength = o.easingStrengthOverride ? o.easingStrength : b.easingStrength;
            result.transformOffset = o.transformOffsetOverride ? o.transformOffset : b.transformOffset;
            result.transformSize = o.transformSizeOverride ? o.transformSize : b.transformSize;
            result.transformRotation = o.transformRotationOverride ? o.transformRotation : b.transformRotation;
            result.transformScale = o.transformScaleOverride ? o.transformScale : b.transformScale;

        }

        /// <summary>Copies all value fields (not the *Override flags) from another style into this one.</summary>
        internal void SetValues(UIShapeStyle s)
        {
            borderMode = s.borderMode;
            cornerRadius = s.cornerRadius;
            cornerRadiusTopLeft = s.cornerRadiusTopLeft;
            cornerRadiusTopRight = s.cornerRadiusTopRight;
            cornerRadiusBottomRight = s.cornerRadiusBottomRight;
            cornerRadiusBottomLeft = s.cornerRadiusBottomLeft;
            cornerStyle = s.cornerStyle;
            cornerSquareness = s.cornerSquareness;
            skew = s.skew;
            skewAngle = s.skewAngle;
            skewAxis = s.skewAxis;
            skewMode = s.skewMode;
            skewAngle2 = s.skewAngle2;
            skewCorrection = s.skewCorrection;

            fill = s.fill;
            fillGradient = s.fillGradient;
            fillColor = s.fillColor;
            CopyGradient(s.fillGradientColors, fillGradientColors);
            fillGradientAngle = s.fillGradientAngle;
            fillOpacity = s.fillOpacity;
            texture = s.texture;
            textureSprite = s.textureSprite;
            textureFit = s.textureFit;
            texturePixelsPerUnitMultiplier = s.texturePixelsPerUnitMultiplier;
            textureFillCenter = s.textureFillCenter;
            textureGradient = s.textureGradient;
            textureColor = s.textureColor;
            textureColor2 = s.textureColor2;
            textureGradientAngle = s.textureGradientAngle;
            textureGrayscale = s.textureGrayscale;
            textureBlendMode = s.textureBlendMode;
            textureOpacity = s.textureOpacity;

            dropShadow = s.dropShadow;
            dropShadowGradient = s.dropShadowGradient;
            dropShadowColor = s.dropShadowColor;
            dropShadowColor2 = s.dropShadowColor2;
            dropShadowGradientAngle = s.dropShadowGradientAngle;
            dropShadowOpacity = s.dropShadowOpacity;
            dropShadowBlendMode = s.dropShadowBlendMode;
            dropShadowRadius = s.dropShadowRadius;
            dropShadowAxis = s.dropShadowAxis;
            dropShadowDistance = s.dropShadowDistance;
            dropShadowAngle = s.dropShadowAngle;
            dropShadowSpread = s.dropShadowSpread;
            dropShadowIntensity = s.dropShadowIntensity;

            innerShadow = s.innerShadow;
            innerShadowGradient = s.innerShadowGradient;
            innerShadowColor = s.innerShadowColor;
            innerShadowColor2 = s.innerShadowColor2;
            innerShadowGradientAngle = s.innerShadowGradientAngle;
            innerShadowOpacity = s.innerShadowOpacity;
            innerShadowBlendMode = s.innerShadowBlendMode;
            innerShadowRadius = s.innerShadowRadius;
            innerShadowAxis = s.innerShadowAxis;
            innerShadowDistance = s.innerShadowDistance;
            innerShadowAngle = s.innerShadowAngle;
            innerShadowSpread = s.innerShadowSpread;
            innerShadowIntensity = s.innerShadowIntensity;

            glow = s.glow;
            glowGradient = s.glowGradient;
            glowColor = s.glowColor;
            glowColor2 = s.glowColor2;
            glowGradientAngle = s.glowGradientAngle;
            glowOpacity = s.glowOpacity;
            glowBlendMode = s.glowBlendMode;
            glowRadius = s.glowRadius;
            glowAxis = s.glowAxis;
            glowSpread = s.glowSpread;
            glowIntensity = s.glowIntensity;

            outline = s.outline;
            outlineGradient = s.outlineGradient;
            outlineColor = s.outlineColor;
            outlineColor2 = s.outlineColor2;
            outlineGradientAngle = s.outlineGradientAngle;
            outlineOpacity = s.outlineOpacity;
            outlineBlendMode = s.outlineBlendMode;
            outlinePlacement = s.outlinePlacement;
            outlineDistance = s.outlineDistance;
            outlineWidth = s.outlineWidth;
            outlineSoftness = s.outlineSoftness;

            bevel = s.bevel;
            bevelWidth = s.bevelWidth;
            bevelDepth = s.bevelDepth;
            bevelSoftness = s.bevelSoftness;
            bevelAngle = s.bevelAngle;
            bevelInvert = s.bevelInvert;
            bevelHighlightColor = s.bevelHighlightColor;
            bevelHighlightOpacity = s.bevelHighlightOpacity;
            bevelHighlightBlendMode = s.bevelHighlightBlendMode;
            bevelShadowColor = s.bevelShadowColor;
            bevelShadowOpacity = s.bevelShadowOpacity;
            bevelShadowBlendMode = s.bevelShadowBlendMode;

            backgroundBlur = s.backgroundBlur;
            backgroundBlurRadius = s.backgroundBlurRadius;
            backgroundBlurOpacity = s.backgroundBlurOpacity;
            backgroundBlurQuality = s.backgroundBlurQuality;
            backgroundBlurFilter = s.backgroundBlurFilter;

            transitionDuration = s.transitionDuration;
            easingMethod = s.easingMethod;
            easingStrength = s.easingStrength;
            transformOffset = s.transformOffset;
            transformSize = s.transformSize;
            transformRotation = s.transformRotation;
            transformScale = s.transformScale;

        }

        /// <summary>
        /// The angle of the second slanted edge, spelled out: Parallel shares the first edge's angle,
        /// Mirrored takes its negative, Custom has its own. A style with skew off has no slant at all.
        /// Lets <see cref="ApplyBlend"/> interpolate edges rather than modes.
        /// </summary>
        static float SecondEdgeAngle(UIShapeStyle s)
        {
            if (!s.skew) return 0f;
            switch (s.skewMode)
            {
                case SkewMode.Mirrored: return -s.skewAngle;
                case SkewMode.Custom: return s.skewAngle2;
                default: return s.skewAngle;
            }
        }

        /// <summary>
        /// Writes an interpolated mix of two full styles into <paramref name="result"/>. Discrete values
        /// (border mode, blend modes, outline placement, texture sprite) snap to the target; effects that
        /// toggle keep rendering while their opacity fades to or from zero so nothing pops.
        /// </summary>
        /// <param name="t">Fade position, held inside 0 to 1.</param>
        /// <param name="tOver">
        /// The same position with an easing overshoot left in, so it can sit outside 0 to 1. Only the
        /// transform deltas take it: a color, radius, width or opacity pushed past its target
        /// describes a look neither state holds.
        /// </param>
        internal static void ApplyBlend(UIShapeStyle from, UIShapeStyle to, float t, float tOver,
            UIShapeStyle result)
        {
            result.borderMode = to.borderMode;
            // Sharp is exactly "radius 0" in either other style's geometry, so a fade to or from
            // it renders the NON-Sharp side's style while the radius fields shrink to (or grow
            // from) 0 - a smooth corner collapse instead of a pop (see the radius lerps below).
            // Sharp-to-Sharp stays Sharp; all other pairings snap as before. A Round border mode
            // (auto pill radius) doesn't ride the radius fields, so that combination still snaps.
            bool fromSharp = from.cornerStyle == CornerStyle.Sharp;
            bool toSharp = to.cornerStyle == CornerStyle.Sharp;
            // A Squircle absorbs the other two smooth styles exactly: squareness 0 IS the circular
            // arc (Rounded), and squareness 0 with radius 0 IS Sharp. So any pairing of Squircle with
            // Rounded or Sharp renders as a Squircle and morphs - the squareness lerps to/from 0 while
            // the radii lerp as usual - instead of popping. Octagonal has no squircle form (a straight
            // chamfer is not a superellipse arc), so those pairings snap, as every non-Sharp pairing
            // already did.
            bool squircle = (from.cornerStyle == CornerStyle.Squircle
                          || to.cornerStyle == CornerStyle.Squircle)
                         && from.cornerStyle != CornerStyle.Octagonal
                         && to.cornerStyle != CornerStyle.Octagonal;
            result.cornerStyle = squircle ? CornerStyle.Squircle
                : toSharp ? from.cornerStyle : to.cornerStyle;
            result.cornerSquareness = Mathf.Lerp(
                from.cornerStyle == CornerStyle.Squircle ? from.cornerSquareness : 0f,
                to.cornerStyle == CornerStyle.Squircle ? to.cornerSquareness : 0f, t);
            result.skew = from.skew || to.skew;     // keep shearing while the angle fades between states
            result.skewAxis = to.skewAxis;          // discrete, snaps
            // OR-merged, like the skew enable itself, rather than snapped to the target: it selects a
            // shader VARIANT, so snapping it would swap the material part-way through the cross-fade
            // and pop. Holding the corrected variant for the whole transition settles on the target's
            // choice at the end and only ever errs toward the more accurate of the two.
            result.skewCorrection = from.skewCorrection || to.skewCorrection;
            // Skew Mode is NOT snapped: it only decides how the second edge's angle is derived, so
            // snapping it would jump that edge (Parallel -> Custom would swap in the target's Skew
            // Angle 2 on frame one). Resolve both sides to explicit per-edge angles and blend those,
            // which makes every mode pairing a smooth transition. Parallel -> Parallel still lerps two
            // identical endpoints, so the taper stays exactly 0 and the shape stays a parallelogram.
            result.skewMode = SkewMode.Custom;
            // A discrete field cannot cross-fade, so it takes the target's value. But a one-sided
            // effect stays visible for the whole fade (the enable OR-merges below), and the side that
            // has it off describes nothing, so hold the ENABLED side's value while it fades.
            result.dropShadowBlendMode = to.dropShadow ? to.dropShadowBlendMode : from.dropShadowBlendMode;
            result.innerShadowBlendMode = to.innerShadow ? to.innerShadowBlendMode : from.innerShadowBlendMode;
            result.glowBlendMode = to.glow ? to.glowBlendMode : from.glowBlendMode;
            result.outlineBlendMode = to.outline ? to.outlineBlendMode : from.outlineBlendMode;
            result.outlinePlacement = to.outline ? to.outlinePlacement : from.outlinePlacement;
            result.bevelHighlightBlendMode = to.bevel ? to.bevelHighlightBlendMode : from.bevelHighlightBlendMode;
            result.bevelShadowBlendMode = to.bevel ? to.bevelShadowBlendMode : from.bevelShadowBlendMode;
            result.bevelInvert = to.bevel ? to.bevelInvert : from.bevelInvert;

            // a Sharp side's radii are effectively 0 (see the cornerStyle resolution above)
            result.cornerRadius = Mathf.Lerp(fromSharp ? 0f : from.cornerRadius,
                toSharp ? 0f : to.cornerRadius, t);
            // an off side has no slant: fade its angles to/from 0 so a skew toggle animates smoothly
            result.skewAngle = Mathf.Lerp(from.skew ? from.skewAngle : 0f, to.skew ? to.skewAngle : 0f, t);
            result.skewAngle2 = Mathf.Lerp(SecondEdgeAngle(from), SecondEdgeAngle(to), t);
            result.cornerRadiusTopLeft = Mathf.Lerp(fromSharp ? 0f : from.cornerRadiusTopLeft,
                toSharp ? 0f : to.cornerRadiusTopLeft, t);
            result.cornerRadiusTopRight = Mathf.Lerp(fromSharp ? 0f : from.cornerRadiusTopRight,
                toSharp ? 0f : to.cornerRadiusTopRight, t);
            result.cornerRadiusBottomRight = Mathf.Lerp(fromSharp ? 0f : from.cornerRadiusBottomRight,
                toSharp ? 0f : to.cornerRadiusBottomRight, t);
            result.cornerRadiusBottomLeft = Mathf.Lerp(fromSharp ? 0f : from.cornerRadiusBottomLeft,
                toSharp ? 0f : to.cornerRadiusBottomLeft, t);

            result.fill = from.fill || to.fill;
            result.fillColor = BlendColor(from.fill, from.fillColor, to.fill, to.fillColor, t);
            // Only the DIRECTION blends here. The ramps themselves cannot be merged into one
            // Gradient (8 color + 8 alpha keys is a hard cap, and the union of two ramps routinely
            // exceeds it), so both sides travel to the mesh build and are lerped per vertex - see
            // UIShape.ApplyFillRamp, which reads the un-blended `from`/`target` styles for exactly
            // that reason. result carries the target's ramp so a finished transition is correct.
            BlendGradientDirection(from.fillGradient, from.fillGradientAngle,
                to.fillGradient, to.fillGradientAngle, t,
                out result.fillGradient, out result.fillGradientAngle);
            CopyGradient(to.fillGradientColors, result.fillGradientColors);
            result.fillOpacity = FadeOpacity(from.fill, from.fillOpacity, to.fill, to.fillOpacity, t);
            result.texture = from.texture || to.texture;
            result.textureSprite = to.textureSprite; // discrete: swaps to the target state's sprite (like Image's SpriteSwap)
            result.textureFit = to.textureFit; // discrete, snaps
            result.texturePixelsPerUnitMultiplier = FadeParam(from.texture,
                from.texturePixelsPerUnitMultiplier, to.texture, to.texturePixelsPerUnitMultiplier, t);
            result.textureFillCenter = to.textureFillCenter; // discrete: on or off, so it snaps to the target
            result.textureColor = BlendColor(from.texture, from.textureColor, to.texture, to.textureColor, t);
            BlendGradient(from.texture, from.textureGradient, from.textureColor, from.textureColor2,
                from.textureGradientAngle, to.texture, to.textureGradient, to.textureColor,
                to.textureColor2, to.textureGradientAngle, t,
                out result.textureGradient, out result.textureColor2, out result.textureGradientAngle);
            // hold the enabled side's mode while a one-sided texture fades
            result.textureBlendMode = to.texture ? to.textureBlendMode : from.textureBlendMode;
            result.textureGrayscale = to.textureGrayscale; // discrete: on or off, so it snaps to the target
            result.textureOpacity = FadeOpacity(from.texture, from.textureOpacity, to.texture, to.textureOpacity, t);

            result.dropShadow = from.dropShadow || to.dropShadow;
            result.dropShadowColor = BlendColor(from.dropShadow, from.dropShadowColor, to.dropShadow, to.dropShadowColor, t);
            BlendGradient(from.dropShadow, from.dropShadowGradient, from.dropShadowColor, from.dropShadowColor2,
                from.dropShadowGradientAngle, to.dropShadow, to.dropShadowGradient, to.dropShadowColor, to.dropShadowColor2,
                to.dropShadowGradientAngle, t,
                out result.dropShadowGradient, out result.dropShadowColor2, out result.dropShadowGradientAngle);
            result.dropShadowOpacity = FadeOpacity(from.dropShadow, from.dropShadowOpacity, to.dropShadow, to.dropShadowOpacity, t);
            result.dropShadowRadius = FadeParam(from.dropShadow, from.dropShadowRadius,
                to.dropShadow, to.dropShadowRadius, t);
            result.dropShadowAxis = FadeParam(from.dropShadow, from.dropShadowAxis,
                to.dropShadow, to.dropShadowAxis, t);
            result.dropShadowDistance = FadeParam(from.dropShadow, from.dropShadowDistance,
                to.dropShadow, to.dropShadowDistance, t);
            result.dropShadowAngle = FadeAngle(from.dropShadow, from.dropShadowAngle,
                to.dropShadow, to.dropShadowAngle, t);
            result.dropShadowSpread = FadeParam(from.dropShadow, from.dropShadowSpread,
                to.dropShadow, to.dropShadowSpread, t);
            result.dropShadowIntensity = FadeParam(from.dropShadow, from.dropShadowIntensity,
                to.dropShadow, to.dropShadowIntensity, t);

            result.innerShadow = from.innerShadow || to.innerShadow;
            result.innerShadowColor = BlendColor(from.innerShadow, from.innerShadowColor,
                to.innerShadow, to.innerShadowColor, t);
            BlendGradient(from.innerShadow, from.innerShadowGradient, from.innerShadowColor,
                from.innerShadowColor2, from.innerShadowGradientAngle,
                to.innerShadow, to.innerShadowGradient, to.innerShadowColor,
                to.innerShadowColor2, to.innerShadowGradientAngle, t,
                out result.innerShadowGradient, out result.innerShadowColor2,
                out result.innerShadowGradientAngle);
            result.innerShadowOpacity = FadeOpacity(from.innerShadow, from.innerShadowOpacity,
                to.innerShadow, to.innerShadowOpacity, t);
            result.innerShadowRadius = FadeParam(from.innerShadow, from.innerShadowRadius,
                to.innerShadow, to.innerShadowRadius, t);
            result.innerShadowAxis = FadeParam(from.innerShadow, from.innerShadowAxis,
                to.innerShadow, to.innerShadowAxis, t);
            result.innerShadowDistance = FadeParam(from.innerShadow, from.innerShadowDistance,
                to.innerShadow, to.innerShadowDistance, t);
            result.innerShadowAngle = FadeAngle(from.innerShadow, from.innerShadowAngle,
                to.innerShadow, to.innerShadowAngle, t);
            result.innerShadowSpread = FadeParam(from.innerShadow, from.innerShadowSpread,
                to.innerShadow, to.innerShadowSpread, t);
            result.innerShadowIntensity = FadeParam(from.innerShadow, from.innerShadowIntensity,
                to.innerShadow, to.innerShadowIntensity, t);

            result.glow = from.glow || to.glow;
            result.glowColor = BlendColor(from.glow, from.glowColor, to.glow, to.glowColor, t);
            BlendGradient(from.glow, from.glowGradient, from.glowColor, from.glowColor2, from.glowGradientAngle,
                to.glow, to.glowGradient, to.glowColor, to.glowColor2, to.glowGradientAngle, t,
                out result.glowGradient, out result.glowColor2, out result.glowGradientAngle);
            result.glowOpacity = FadeOpacity(from.glow, from.glowOpacity, to.glow, to.glowOpacity, t);
            result.glowRadius = FadeParam(from.glow, from.glowRadius, to.glow, to.glowRadius, t);
            result.glowAxis = FadeParam(from.glow, from.glowAxis, to.glow, to.glowAxis, t);
            result.glowSpread = FadeParam(from.glow, from.glowSpread, to.glow, to.glowSpread, t);
            result.glowIntensity = FadeParam(from.glow, from.glowIntensity, to.glow, to.glowIntensity, t);

            result.outline = from.outline || to.outline;
            result.outlineColor = BlendColor(from.outline, from.outlineColor, to.outline, to.outlineColor, t);
            BlendGradient(from.outline, from.outlineGradient, from.outlineColor, from.outlineColor2,
                from.outlineGradientAngle, to.outline, to.outlineGradient, to.outlineColor, to.outlineColor2,
                to.outlineGradientAngle, t,
                out result.outlineGradient, out result.outlineColor2, out result.outlineGradientAngle);
            result.outlineOpacity = FadeOpacity(from.outline, from.outlineOpacity, to.outline, to.outlineOpacity, t);
            result.outlineDistance = FadeParam(from.outline, from.outlineDistance, to.outline, to.outlineDistance, t);
            result.outlineWidth = FadeParam(from.outline, from.outlineWidth, to.outline, to.outlineWidth, t);
            result.outlineSoftness = FadeParam(from.outline, from.outlineSoftness, to.outline, to.outlineSoftness, t);

            result.bevel = from.bevel || to.bevel;
            result.bevelHighlightColor = BlendColor(from.bevel, from.bevelHighlightColor,
                to.bevel, to.bevelHighlightColor, t);
            result.bevelHighlightOpacity = FadeOpacity(from.bevel, from.bevelHighlightOpacity,
                to.bevel, to.bevelHighlightOpacity, t);
            result.bevelShadowColor = BlendColor(from.bevel, from.bevelShadowColor,
                to.bevel, to.bevelShadowColor, t);
            result.bevelShadowOpacity = FadeOpacity(from.bevel, from.bevelShadowOpacity,
                to.bevel, to.bevelShadowOpacity, t);
            result.bevelWidth = FadeParam(from.bevel, from.bevelWidth, to.bevel, to.bevelWidth, t);
            result.bevelDepth = FadeParam(from.bevel, from.bevelDepth, to.bevel, to.bevelDepth, t);
            result.bevelSoftness = FadeParam(from.bevel, from.bevelSoftness, to.bevel, to.bevelSoftness, t);
            result.bevelAngle = FadeAngle(from.bevel, from.bevelAngle, to.bevel, to.bevelAngle, t);

            result.backgroundBlur = from.backgroundBlur || to.backgroundBlur;
            result.backgroundBlurRadius = FadeParam(from.backgroundBlur, from.backgroundBlurRadius,
                to.backgroundBlur, to.backgroundBlurRadius, t);
            result.backgroundBlurOpacity = FadeOpacity(from.backgroundBlur, from.backgroundBlurOpacity,
                to.backgroundBlur, to.backgroundBlurOpacity, t);
            // discrete, snap like the corner style; a blur only one side has keeps that side's values
            result.backgroundBlurQuality = to.backgroundBlur ? to.backgroundBlurQuality : from.backgroundBlurQuality;
            result.backgroundBlurFilter = to.backgroundBlur ? to.backgroundBlurFilter : from.backgroundBlurFilter;

            // The destination state owns the fade, so its settings are taken whole. They describe the
            // blend rather than belonging to it, and the running fade holds its own latched copy.
            result.transitionDuration = to.transitionDuration;
            result.easingMethod = to.easingMethod;
            result.easingStrength = to.easingStrength;

            // Transform deltas ride the same cross-fade as the look, which is what makes a press
            // nudge or a hover pop ease instead of jumping. They take the OVERSHOOT position, so an
            // easing method that goes past its target carries the shape with it. Lerp and LerpAngle
            // both hold t inside 0 to 1, hence the unclamped forms.
            result.transformOffset = Vector2.LerpUnclamped(from.transformOffset, to.transformOffset, tOver);
            // Not clamped here: a shrink is only too far once it passes the RESTING size, which only
            // ApplyStateTransform can measure.
            result.transformSize = Vector2.LerpUnclamped(from.transformSize, to.transformSize, tOver);
            result.transformRotation = from.transformRotation
                + Mathf.DeltaAngle(from.transformRotation, to.transformRotation) * tOver;
            Vector2 scale = Vector2.LerpUnclamped(from.transformScale, to.transformScale, tOver);
            // an undershoot below 0 would mirror the shape rather than shrink it
            result.transformScale = new Vector2(Mathf.Max(0f, scale.x), Mathf.Max(0f, scale.y));
            // Text Transitions are not blended here (or anywhere): they are authored per label on
            // UIShape and SNAP to the target state's look while the shape behind them cross-fades.
        }

        /// <summary>A fresh white-to-black gradient</summary>
        internal static Gradient NewDefaultGradient()
        {
            Gradient g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.black, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

        /// <summary>
        /// Deep-copies a gradient's content into an EXISTING instance.
        /// </summary>
        /// <remarks>
        /// Gradient is a reference type, so assigning it would make a state block share one object
        /// with the base - editing either would silently change both. Every copy path must come
        /// through here.
        ///
        /// The Equals guard is what keeps this off the allocator: Gradient.Equals compares CONTENT
        /// and allocates nothing, while colorKeys/alphaKeys allocate a fresh array per read. Copy
        /// methods run every dirty frame, so without the guard an animating shape would allocate
        /// every frame. (Gradient's == operator is REFERENCE equality - it is not usable here.)
        /// </remarks>
        internal static void CopyGradient(Gradient src, Gradient dst)
        {
            if (src == null || dst == null || dst.Equals(src)) return;
            dst.SetKeys(src.colorKeys, src.alphaKeys);
            dst.mode = src.mode;
        }

        static float FadeOpacity(bool fromOn, float fromOpacity, bool toOn, float toOpacity, float t)
        {
            return Mathf.Lerp(fromOn ? fromOpacity : 0f, toOn ? toOpacity : 0f, t);
        }

        // Size and strength of a one-sided effect. A side with the effect OFF stores values that
        // describe nothing on screen, so hold the enabled side's value rather than sliding toward
        // them, which would resize the effect as it fades. Both sides on: an ordinary lerp.
        static float FadeParam(bool fromOn, float fromValue, bool toOn, float toValue, float t)
        {
            return Mathf.Lerp(fromOn ? fromValue : toValue, toOn ? toValue : fromValue, t);
        }

        // Angle counterpart of FadeParam, taking the shorter way round.
        static float FadeAngle(bool fromOn, float fromValue, bool toOn, float toValue, float t)
        {
            return Mathf.LerpAngle(fromOn ? fromValue : toValue, toOn ? toValue : fromValue, t);
        }

        // when one side has the effect off, hold the other side's color so hues don't swing mid-fade
        static Color BlendColor(bool fromOn, Color fromColor, bool toOn, Color toColor, float t)
        {
            return Color.Lerp(fromOn ? fromColor : toColor, toOn ? toColor : fromColor, t);
        }

        // Fill's direction-only blend: the ramp is cross-faded per vertex at mesh-build time, so the
        // only thing to resolve here is the angle. A single-color side has no direction of its own
        // and holds the gradient side's, so the ramp does not swing round mid-fade.
        static void BlendGradientDirection(
            GradientMode fromMode, float fromAngle,
            GradientMode toMode, float toAngle, float t,
            out GradientMode mode, out float angle)
        {
            if (fromMode == GradientMode.None && toMode == GradientMode.None)
            {
                mode = GradientMode.None;
                angle = toAngle;
                return;
            }

            float toEff = EffectiveAngle(toMode, toAngle, EffectiveAngle(fromMode, fromAngle, toAngle));
            float fromEff = EffectiveAngle(fromMode, fromAngle, toEff);
            mode = GradientMode.Angle;
            angle = Mathf.LerpAngle(fromEff, toEff, t);
        }

        // gradient cross-fade: a single-color side acts as a gradient between two identical colors,
        // so fading to or from a gradient is seamless. While both sides are single color the mode
        // stays None; otherwise the blend renders as a custom-angle gradient with lerped params.
        static void BlendGradient(
            bool fromOn, GradientMode fromMode, Color fromColor, Color fromColor2, float fromAngle,
            bool toOn, GradientMode toMode, Color toColor, Color toColor2, float toAngle, float t,
            out GradientMode mode, out Color color2, out float angle)
        {
            BlendGradientDirection(fromMode, fromAngle, toMode, toAngle, t, out mode, out angle);
            // a single-color side acts as a gradient between two identical colors
            color2 = BlendColor(fromOn, fromMode == GradientMode.None ? fromColor : fromColor2,
                toOn, toMode == GradientMode.None ? toColor : toColor2, t);
        }

        internal static float EffectiveAngle(GradientMode mode, float angle, float fallback)
        {
            switch (mode)
            {
                case GradientMode.Vertical: return -90f;
                case GradientMode.Horizontal: return 0f;
                case GradientMode.Angle: return angle;
                default: return fallback; // None: no direction of its own
            }
        }
    }
}
