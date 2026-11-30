#if UISHAPES_TMP
using UnityEngine;
using UnityEngine.UI;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Hidden per-text component added by a UIShape soft mask (never meant to be added by hand):
    /// substitutes the rounded-clip material variant when UGUI resolves the render material - the
    /// same injection point Unity's Mask uses, so TMP preset switches and material management keep
    /// working untouched. Added with DontSave flags, so it is never serialized into scenes or
    /// builds. It must be a top-level class in its own file: editor duplication (Ctrl+D) copies
    /// even hidden DontSave components, and a nested class cannot survive that serialization
    /// round-trip - it turns into a "missing script" on the copy. As a resolvable class, a copied
    /// modifier instead either gets re-adopted by the mask or quietly removes itself below.
    /// </summary>
    [AddComponentMenu("")]
    internal class SoftClipTMPModifier : MonoBehaviour, IMaterialModifier
    {
        public UIShape owner;

        bool _destroyScheduled;

        public Material GetModifiedMaterial(Material baseMaterial)
        {
            if (baseMaterial == null) return baseMaterial;

            // stale copy (duplicated text, or the owning mask is gone / no longer tracks this
            // text): render unmodified and remove this component
            if (owner == null || !owner.TracksTMPModifier(this))
            {
                ScheduleSelfDestroy();
                return baseMaterial;
            }

            Material variant = owner.GetTMPClipVariant(baseMaterial);
            return variant != null ? variant : baseMaterial;
        }

        void ScheduleSelfDestroy()
        {
            if (_destroyScheduled) return;
            _destroyScheduled = true;
            if (Application.isPlaying)
            {
                Destroy(this);
                return;
            }
    #if UNITY_EDITOR
            // deferred: destroying during material resolution / hierarchy changes is illegal
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this == null) return;
                _destroyScheduled = false;
                // Re-check instead of acting on the decision made when this was scheduled. An undo
                // resolves materials while the mask's runtime bookkeeping is momentarily out of step,
                // which schedules a destroy; the mask then re-adopts this modifier, and destroying it
                // anyway would silently leave the text unmasked (with the count-gated rescan skipping
                // it, because it is still tracked). A genuinely stale copy is still untracked here and
                // is still removed.
                if (owner != null && owner.TracksTMPModifier(this))
                {
                    GetComponent<Graphic>()?.SetMaterialDirty(); // re-resolve through this modifier
                    return;
                }
                Graphic graphic = GetComponent<Graphic>();
                DestroyImmediate(this);
                if (graphic != null) graphic.SetMaterialDirty();
            };
    #endif
        }
    }
}
#endif
