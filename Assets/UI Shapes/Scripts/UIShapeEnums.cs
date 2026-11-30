using UnityEngine;

namespace PrizmGames.UIShapes
{
    // These live at namespace level rather than nested in UIShape so the script API can expose an
    // ordinary property per setting: C# forbids a member and a NESTED type sharing a name, so a
    // nested enum would force a Set... method per setting. Against a namespace-level type
    // there is no clash, so `shape.CornerStyle = CornerStyle.Squircle` just works.
    //
    // Enum VALUES are serialized as plain ints on components and on customers' saved style assets,
    // so no member may ever be renumbered or reordered - append only.

    public enum BorderMode
    {
        Uniform, // one radius for all corners
        Round,   // radius auto-sized to half the short side: squares become circles, rects become pills
        Free     // separate radius per corner
    }

    public enum EffectBlendMode
    {
        Normal,
        Additive,
        Multiply
    }

    public enum OutlinePlacement
    {
        Inside,  // stroke grows inward from the shape edge
        Outside, // stroke grows outward
        Center   // stroke straddles the edge
    }

    // per-effect color mode: a solid color or a linear gradient across the rect.
    // Drop Shadow, Inner Shadow, Glow and Outline are two-color: the shader lerps between two
    // colors and single color just sends the same color twice, so there is no extra variant or
    // branch. FILL takes a full multi-stop Gradient instead (see fillGradientColors) - the ramp
    // is delivered by tessellating the quad into bands rather than by the shader, so it costs
    // nothing on the GPU and needs no shader variant either.
    public enum GradientMode
    {
        [InspectorName("Single Color")] None,
        [InspectorName("Vertical Gradient")] Vertical,
        [InspectorName("Horizontal Gradient")] Horizontal,
        [InspectorName("Custom Angle Gradient")] Angle
    }

    // How the optional Texture module's sprite fits the shape's rect when its aspect doesn't match.
    public enum TextureFit
    {
        Stretch,      // scale to fill, ignoring texture aspect (default)
        AspectFit,    // keep aspect, entirely inside; letterbox is transparent
        AspectFill,   // keep aspect, scaled up to cover (crops)
        ConstantSize, // fixed texel size derived from the sprite's Pixels Per Unit; tiles
        // 9-slice: the four corners keep their authored size while the edges and the middle
        // stretch. The slice widths come from the sprite's own Border (set in the Sprite Editor),
        // scaled like ConstantSize's tile by Pixels Per Unit and the multiplier. A sprite with no
        // border has nothing to slice, so it falls back to Stretch. Appended last.
        Sliced
    }

    public enum VisualState
    {
        Normal,
        Highlighted,
        Pressed,
        Selected,
        Disabled
    }

    // For a "secondary" shape - one whose Selectable lives on a DIFFERENT UI Shape (e.g. a child
    // checkmark) - how it reacts to pointers. Follow: not a raycast target; mirror that shape's
    // interaction state across its whole area. On: a raycast target on its own bounds, computes
    // its own state. Off: not a raycast target and does not follow - purely decorative. (A
    // standalone shape ignores this and uses the raycastTarget bool instead.) Ordinals are kept
    // stable: Follow == the former Inherit value.
    public enum RaycastMode
    {
        Follow,
        On,
        Off
    }

    // Shape of a state cross-fade over time. Linear is a straight ramp; every other method remaps
    // the fade's progress. Back, Elastic and Bounce leave the 0 to 1 range, which only the per-state
    // transform follows - colors, radii, widths and opacities stay inside their own range.
    public enum EasingMethod
    {
        Linear,
        [InspectorName("Ease Out")] EaseOut,
        [InspectorName("Ease In")] EaseIn,
        [InspectorName("Ease In Out")] EaseInOut,
        [InspectorName("Ease Out Back")] EaseOutBack,
        [InspectorName("Ease In Back")] EaseInBack,
        [InspectorName("Ease In Out Back")] EaseInOutBack,
        [InspectorName("Ease Out Elastic")] EaseOutElastic,
        [InspectorName("Ease In Elastic")] EaseInElastic,
        [InspectorName("Ease In Out Elastic")] EaseInOutElastic,
        [InspectorName("Ease Out Bounce")] EaseOutBounce,
        [InspectorName("Ease In Bounce")] EaseInBounce,
        [InspectorName("Ease In Out Bounce")] EaseInOutBounce
    }

    public enum MaskingMode
    {
        None,   // no masking
        Simple, // host the Fill as a stencil Mask shape (needs a Unity Mask; hard edges)
        Soft    // analytic rounded soft clip of child Images, RawImages, UI Shapes and TMP text (no stencil / RenderTexture; anti-aliased; culls off-screen children)
    }

    // Background Blur kernel quality: tap count of the Vogel-disk gaussian (per shape).
    // High is the default; Medium and Low cost proportionally less GPU time.
    public enum BlurQuality
    {
        Low,    // 8 taps
        Medium, // 16 taps
        High    // 32 taps
    }

    // Background Blur prefilter (per shape, URP and HDRP only: the Built-in GrabPass has no mips).
    // Serialized by index, so append new values only.
    public enum BlurFilter
    {
        Stable, // the taps read the mip that matches their spacing
        Smooth  // one mip level coarser, kernel shrunk to keep the same blur strength
    }

    // Resolution the URP/HDRP background capture is taken at (Built-in's GrabPass is always
    // full resolution). Values are the divisor. The blur reads low frequencies, so Half is
    // usually indistinguishable from Full at a fraction of the bandwidth.
    public enum BlurCaptureResolution
    {
        Full = 1,
        Half = 2,
        Quarter = 4
    }

    // corner geometry: a rounded arc, a 45-degree chamfer (octagon), a plain rectangle, or a
    // squircle (superellipse) arc. For every style except Sharp the radius VALUES still come
    // from borderMode (Uniform/Round/Free); this only picks how the corner is cut.
    public enum CornerStyle
    {
        Rounded,
        Octagonal,
        // A plain rectangle: renders as Rounded with every radius forced to 0 (exactly what
        // radius 0 already means to every SDF, effect, mask and raycast path - sharp corners
        // are a first-class case, see the outline's miter rules), so it needs no shader
        // support of its own; GetCornerRadii zeroes the radii and GetParams packs it as
        // Rounded. Appended AFTER the older values - serialized indices must not shift -
        // but it is the DEFAULT for newly added shapes.
        Sharp,
        // A squircle: the corner follows a superellipse arc instead of a circular one, with
        // `squareness` picking the exponent. Squareness 0 IS the circular arc (so Rounded is
        // this family's zero case, which is what lets a Rounded <-> Squircle state transition
        // morph instead of pop), and 1 is a nearly square corner. Unlike the other styles this
        // one is NOT a per-quad flag: it selects its own shader variant (UISHAPES_SQUIRCLE),
        // so a project that never uses it runs byte-identical shader code - see
        // UIShapeRenderer.NeedsSquircleVariant. Appended last.
        Squircle
    }

    // skew slants the whole shape along one axis (like italic / CSS skew). One axis at a time.
    public enum SkewAxis
    {
        Horizontal, // top edge slides sideways relative to the bottom
        Vertical    // right edge slides up/down relative to the left
    }

    // How the two slanted edges relate. Parallel keeps the shape a parallelogram (a pure shear);
    // the other two give each edge its own angle, which turns it into a trapezoid.
    public enum SkewMode
    {
        Parallel, // both edges share Skew Angle
        Mirrored, // the second edge takes the negative of Skew Angle (a symmetric keystone)
        Custom    // each edge takes its own angle (Skew Angle and Skew Angle 2)
    }

    // Progress (Image.fillAmount analog): analytically wipes the selected effects to a fraction.
    public enum ProgressMethod
    {
        Linear, // a straight wipe along an axis (a bar filling up)
        Radial  // a 360-degree angular sweep around the center (a pie / clock wipe)
    }

    // Where the fill starts. Linear: the edge it grows from. Radial: the angle the sweep begins at.
    public enum ProgressOrigin
    {
        Top,
        Right,
        Bottom,
        Left
    }

    // which effects the progress wipe trims; bevel's two slots share one flag
    [System.Flags]
    public enum ProgressTargets
    {
        None = 0,
        Fill = 1 << 0,
        // declared here so it lists next to Fill; the VALUE is appended (serialized bits never shift)
        Texture = 1 << 6,
        Outline = 1 << 1,
        Glow = 1 << 2,
        DropShadow = 1 << 3,
        InnerShadow = 1 << 4,
        Bevel = 1 << 5,
        // Trimming the blur HIDES it; it does not make it cheaper. The taps that cost the money run
        // on every fragment of the panel either way - neither the fragment nor the tap loop may
        // early-out, because both the shape's edge and the kernel's own quad-share step read screen
        // derivatives that a dead lane would poison (see BackgroundBlurShared.cginc).
        BackgroundBlur = 1 << 7,
        // MUST be ~0 (every bit), not the union of the named flags, and MUST be declared last.
        // Unity only recognizes an "everything" member by that exact value: the union (127) is just
        // another compound entry to it, so the popup listed OUR Everything a second time after its
        // own auto-generated one, and pushed it into a separate section fenced by two blank,
        // unclickable rows. The inspector already wrote ~0 when you picked its own Everything entry,
        // so this only makes the constant agree with what the field has always stored.
        Everything = ~0
    }

    // which effects trace the texture's own outline instead of the shape's; bevel's two slots
    // share one flag. Fill, Texture and Background Blur are absent on purpose: all three paint
    // the shape's interior, so they define the rectangle rather than follow anything.
    [System.Flags]
    public enum TextureFollowTargets
    {
        None = 0,
        DropShadow = 1 << 0,
        Glow = 1 << 1,
        InnerShadow = 1 << 2,
        Outline = 1 << 3,
        Bevel = 1 << 4,
        // MUST be ~0 (every bit) and MUST be declared last, like ProgressTargets.Everything.
        Everything = ~0
    }

    // slot order is render order: drop shadow furthest back, outline on top.
    // Bevel is two slots (highlight and shadow side) so each gets its own color and blend
    // mode, like Photoshop's screen/multiply split. Texture is a separate slot drawn directly
    // above Fill (its own enable/blend/opacity), sharing Fill's shader mode (3) and geometry
    // helpers but never its color/gradient.
    //
    // RENDER ORDER IS UIShape.DrawOrder, NOT THE VALUES - the two agreed until FillCore was
    // appended. Do NOT renumber to restore that: the slot index is serialized on the hidden
    // renderers, and DontSave keeps them out of the scene file without destroying them on a domain
    // reload, so shifted values orphan the quads of every already-open scene (a stray one keeps
    // drawing, since no live slot claims its index any more). Append, and place it in DrawOrder.
    internal enum EffectSlot
    {
        DropShadow = 0,
        Glow = 1,
        BackgroundBlur = 2, // bottom-most of the element's own visuals, under the fill
        Fill = 3,
        Texture = 4,
        BevelShadow = 5,
        BevelHighlight = 6,
        InnerShadow = 7,
        Outline = 8,
        // Simple masking only, and the one slot that draws NOTHING (blend Zero One): it lives on the
        // shape's own GameObject purely to be the Unity Mask's graphic, alpha-clipped on the shape's
        // true edge so the stencil takes the corner style. Keeping it apart from Fill is what lets
        // the visible fill stay an ordinary anti-aliased quad - a mask graphic's colour is cut by
        // the same hard clip() that shapes the stencil, which left a rim of half-covered pixels
        // wherever an outline no longer overlapped it.
        MaskShape = 9,
        // The pointer target for a shape whose Fill slot is not there to be one - a Texture-only
        // shape, an outline or inner shadow on its own, a shape whose effects only appear on hover,
        // or a Simple mask told not to show its graphic. It carries raycastTarget and nothing else:
        // its quad is a tiny fully transparent one at the shape's center, because a graphic that
        // draws NO geometry is skipped by Unity's raycaster (Graphic.depth stays -1 until the canvas
        // has actually drawn it), while the hit test itself only ever uses the Rect Transform and
        // UIShape's own shape test. Spawned only when the Fill slot is absent, so an ordinary filled
        // shape is bit-for-bit unchanged and costs no extra object.
        HitTest = 10,
        // The plain interior of a shape whose Fill has SWALLOWED its inner shadow (shader mode 7 -
        // see UIShape.IsInnerShadowMerged). The merged quad is the inner shadow's existing 8-vertex
        // ring, so the interior never starts paying for a gaussian quadrature it did not pay for
        // before; this slot draws the hole that ring leaves, as an ordinary mode-3 fill. The two
        // share their boundary vertices exactly and meet deep inside opaque interior, where the
        // shadow is provably zero, so there is nothing to see at the seam. Absent for every shape
        // that is not merged, and never a raycast host (Fill is always drawn when this is).
        //
        // APPENDED, and drawn where UIShape.DrawOrder puts it rather than where its VALUE would.
        // Renumbering the values above would have been the natural thing to do and is a trap: the
        // hidden renderers are DontSave, which keeps them out of the scene file but does NOT
        // destroy them on a domain reload, so every one of them survives a package upgrade holding
        // its old slot index. Shifting the values leaves an unadoptable stray quad drawing on top
        // of any open scene until it is reloaded.
        FillCore = 11
    }
}
