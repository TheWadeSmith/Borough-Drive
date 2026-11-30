using System.Collections.Generic;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// One soft mask's clip state and the materials that carry it.
    /// </summary>
    /// <remarks>
    /// The clip shape is set on materials OWNED BY THE MASK, not on global shader uniforms. Globals
    /// allow exactly one soft mask per scene: every mask writes the same six values in its own
    /// willRenderCanvases, so the last one to publish defines the clip for everything on screen, and
    /// the second of two scroll views renders completely unclipped.
    ///
    /// The cost is draw calls: quads under different masks can no longer batch together, which comes
    /// to one extra draw call per additional mask per material combination in use. Fragment cost,
    /// vertex packing and the shader math are all untouched, because a shader cannot tell a global
    /// from a material property of the same name.
    ///
    /// Content OUTSIDE any soft mask uses UIShapeRenderer's process-wide static tables, so it
    /// batches as if none of this existed.
    ///
    /// A shape resolves the NEAREST soft mask above it. Nested masks therefore clip against the inner
    /// one only, and content can overflow an outer mask; intersecting several masks would need a
    /// second clip uniform set and another shader variant axis.
    /// </remarks>
    internal class SoftClipContext
    {
        // every live context, so editor tooling (such as the TMP material-edit write-back) can reach
        // across all masks
        static readonly List<SoftClipContext> s_all = new List<SoftClipContext>();

        static readonly int RoundedClipRectId = Shader.PropertyToID("_RoundedClipRect");
        static readonly int RoundedClipRadiiId = Shader.PropertyToID("_RoundedClipRadii");
        // 0 rounded / 1 octagon / 2 squircle, and the mask's skew: xy = canvas-space shear tangents
        // (x for horizontal, y for vertical), z = taper ratio (0 = plain shear), w = the axis the
        // taper slants - so the clip consumers can match a chamfered / squircled / slanted / tapered
        // mask shape. A squircle mask also carries its exponent (the clip consumers read uniforms, so
        // unlike the shape's own quads it needs no packing and no shader variant).
        static readonly int RoundedClipStyleId = Shader.PropertyToID("_RoundedClipStyle");
        static readonly int RoundedClipExponentId = Shader.PropertyToID("_RoundedClipExponent");
        static readonly int RoundedClipSkewId = Shader.PropertyToID("_RoundedClipSkew");
        // per-side clip falloff in root-canvas units (x left, y right, z top, w bottom); 0 = a hard
        // (anti-aliased) edge
        static readonly int RoundedClipSoftnessId = Shader.PropertyToID("_RoundedClipSoftness");

        // the mask's shape in root-canvas local space, for culling children fully outside it
        internal Rect cullRect;
        internal bool cullRectValid;

        // Material tables for child UIShapes, sized and indexed by UIShapeRenderer (the mode/blend/
        // skew/squircle combinatorics live there). Lazily filled, so a mask only ever creates the
        // combinations its own children actually use.
        internal Material[] shapeMaterials;
        internal Material[] maskFillMaterials;

        Vector4 _rect, _radii, _skew, _softness;
        float _style, _exponent;
        bool _hasPayload;

        Material _imageMaterial; // SoftClipImage clone for adopted Image / RawImage
        readonly Dictionary<Material, Material> _tmpVariants = new Dictionary<Material, Material>();
        readonly List<Material> _owned = new List<Material>();    // ours: re-push values to, and destroy
        readonly List<Material> _borrowed = new List<Material>(); // not ours: re-push values only

        internal SoftClipContext() => s_all.Add(this);

        /// <summary>
        /// The source material one of our TMP clip variants was made from, across every live mask.
        /// Used by the editor's TMP material-edit write-back, which only sees the runtime variant.
        /// </summary>
        internal static Material FindTMPSource(Material variant)
        {
            for (int i = 0; i < s_all.Count; i++)
            {
                foreach (KeyValuePair<Material, Material> pair in s_all[i]._tmpVariants)
                    if (pair.Value == variant) return pair.Key;
            }
            return null;
        }

        /// <summary>
        /// Re-pushes every live mask's clip shape onto its materials, ignoring the change gate.
        /// </summary>
        internal static void RepublishAll()
        {
            for (int i = 0; i < s_all.Count; i++)
            {
                SoftClipContext c = s_all[i];
                for (int j = 0; j < c._owned.Count; j++) c.ApplyTo(c._owned[j]);
                for (int j = 0; j < c._borrowed.Count; j++) c.ApplyTo(c._borrowed[j]);
            }
        }

    #if UNITY_EDITOR
        /// <summary>
        /// Editor only: puts the clip shape back on any material the editor has reset behind our back.
        /// Called once per frame by the mask that owns this context.
        /// </summary>
        /// <remarks>
        /// The editor RESETS a material's declared properties to their shader defaults whenever it
        /// re-serializes one that is not NotEditable - which is exactly the TMP clip variant (it stays
        /// editable so the inline material editor of a selected text keeps working). Saving a scene
        /// does it, and so does any asset reimport, including something as unrelated as renaming a
        /// sprite. Our values are otherwise only re-applied when UGUI next resolves the render
        /// material, and none of those events dirties the text, so the label silently rendered
        /// unclipped until something else happened to touch it.
        ///
        /// Hooking the individual triggers does not work - there are too many of them, and the list is
        /// Unity's to change. Comparing what the material actually holds does, and it self-heals for
        /// any cause. Do NOT try to make it cheaper by only checking after a save.
        ///
        /// _rect is the sentinel: a reset zeroes every value, and _RoundedClipRect.z is already the
        /// "clip active" gate every consumer reads, so a wiped material fails this compare. The cost
        /// is one GetVector per material per mask per frame (typically four), and only in the editor -
        /// a player has nothing that resets a runtime material, and the change gate keeps a static
        /// mask free there exactly as before.
        /// </remarks>
        internal void RevalidateMaterials()
        {
            if (!_hasPayload) return;
            for (int i = 0; i < _owned.Count; i++) Revalidate(_owned[i]);
            for (int i = 0; i < _borrowed.Count; i++) Revalidate(_borrowed[i]);
        }

        void Revalidate(Material m)
        {
            if (m == null || !m.HasProperty(RoundedClipRectId)) return;
            if (m.GetVector(RoundedClipRectId) != _rect) ApplyTo(m);
        }
    #endif

        /// <summary>
        /// Stores the clip shape and pushes it onto every material this mask owns. Change-gated, so a
        /// mask that isn't moving or resizing costs nothing per frame.
        /// </summary>
        internal void SetPayload(Vector4 rect, Vector4 radii, float style, float exponent,
            Vector4 skew, Vector4 softness)
        {
            if (_hasPayload && rect == _rect && radii == _radii && skew == _skew
                && softness == _softness && style == _style && exponent == _exponent) return;

            _rect = rect;
            _radii = radii;
            _style = style;
            _exponent = exponent;
            _skew = skew;
            _softness = softness;
            _hasPayload = true;

            for (int i = 0; i < _owned.Count; i++)
                if (_owned[i] != null) ApplyTo(_owned[i]);
            for (int i = 0; i < _borrowed.Count; i++)
                if (_borrowed[i] != null) ApplyTo(_borrowed[i]);
        }

        /// <summary>
        /// Keep a material we do NOT own in sync with the clip shape. The Background Blur panel needs
        /// this: its material is a private per-panel instance that belongs to the panel and outlives
        /// the mask, but it still has to follow a mask that moves or resizes. Released materials stop
        /// receiving updates; Dispose never destroys them.
        /// </summary>
        internal void Borrow(Material m)
        {
            if (m == null || _borrowed.Contains(m)) return;
            _borrowed.Add(m);
            ApplyTo(m);
        }

        internal void Release(Material m)
        {
            if (m != null) _borrowed.Remove(m);
        }

        /// <summary>Writes the current clip shape onto one material.</summary>
        internal void ApplyTo(Material m)
        {
            if (m == null || !_hasPayload) return;
            m.SetVector(RoundedClipRectId, _rect);
            m.SetVector(RoundedClipRadiiId, _radii);
            m.SetFloat(RoundedClipStyleId, _style);
            m.SetFloat(RoundedClipExponentId, _exponent);
            m.SetVector(RoundedClipSkewId, _skew);
            m.SetVector(RoundedClipSoftnessId, _softness);
        }

        /// <summary>
        /// Registers a material as clipped by this mask: it receives the shape now and on every later
        /// change. Every material a mask hands out must go through here, or it renders unclipped.
        /// </summary>
        internal Material Track(Material m)
        {
            if (m == null) return null;
            _owned.Add(m);
            ApplyTo(m);
            return m;
        }

        /// <summary>The clip material adopted Images and RawImages are swapped onto.</summary>
        internal Material ImageMaterial(Shader shader)
        {
            if (_imageMaterial == null && shader != null)
            {
                _imageMaterial = Track(new Material(shader)
                {
                    name = "UIShape (SoftClip)",
                    hideFlags = HideFlags.HideAndDontSave
                });
            }
            return _imageMaterial;
        }

        /// <summary>
        /// The clip variant of one TMP source material, cached per source. Properties and keywords are
        /// re-synced on every resolve so preset switches and inline material edits keep working.
        /// </summary>
        internal Material TMPVariant(Material original, Shader clipShader)
        {
            if (original == null) return null;
            if (_tmpVariants.TryGetValue(original, out Material variant) && variant != null)
            {
                variant.CopyPropertiesFromMaterial(original);
                variant.shaderKeywords = original.shaderKeywords;
                ApplyTo(variant); // CopyPropertiesFromMaterial just overwrote the clip values
                return variant;
            }
            if (clipShader == null) return null;

            variant = new Material(original)
            {
                shader = clipShader,
                name = original.name + " (UIShapes SoftClip)",
                // HideAndDontSave minus NotEditable: the inline material editor of a selected text
                // binds to this variant, and its fields must stay interactive (edits are written
                // through to the source material via TMP's material-edit event)
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInEditor
                    | HideFlags.DontSaveInBuild | HideFlags.DontUnloadUnusedAsset
            };
            _tmpVariants[original] = variant;
            return Track(variant);
        }

        /// <summary>
        /// Destroys every material this mask created. Unlike the process-wide static tables these are
        /// unbounded over a session, so a mask that is disabled, destroyed or switched away from Soft
        /// masking MUST release them - otherwise every closed dropdown and every domain reload leaks.
        /// Call only after the adopted graphics have been restored to their own materials.
        /// </summary>
        internal void Dispose()
        {
            for (int i = 0; i < _owned.Count; i++) UIShapeFieldCache.DestroyObject(_owned[i]);
            _owned.Clear();
            _borrowed.Clear(); // never destroyed - they belong to whoever lent them
            _tmpVariants.Clear();
            _imageMaterial = null;
            shapeMaterials = null;
            maskFillMaterials = null;
            cullRectValid = false;
            _hasPayload = false;
            s_all.Remove(this);
        }
    }
}
