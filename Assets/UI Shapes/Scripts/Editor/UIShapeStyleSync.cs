using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Editor-side sync between UIShape components and saved UIShapeStyleAsset files. All copying is
    /// generic over SerializedProperty (UIShapeStyle field names match UIShape's by design), so new
    /// style properties are picked up automatically and every write is Undo-recorded. Loading copies
    /// the asset onto the component; while an asset is linked to a tab, edits overwrite it
    /// (OverwriteAndPropagate) and re-apply to every other open shape linking the same asset. A
    /// change to the asset itself (its own inspector, or an external edit picked up on import)
    /// propagates through UIShapeStyleAsset.EditorContentChanged. Copies skip identical values, so
    /// propagation never dirties a scene that is already in sync.
    /// </summary>
    static class UIShapeStyleSync
    {
        /// <summary>
        /// Asset-link field per slot: 0 = Normal, 1-4 = the Off states, 5 = On/Normal, 6-9 = the
        /// On states (Toggles only).
        /// </summary>
        public static readonly string[] AssetRefProps =
        {
            nameof(UIShape.normalStyleAsset),
            nameof(UIShape.highlightedStyleAsset),
            nameof(UIShape.pressedStyleAsset),
            nameof(UIShape.selectedStyleAsset),
            nameof(UIShape.disabledStyleAsset),
            nameof(UIShape.onStyleAsset),
            nameof(UIShape.onHighlightedStyleAsset),
            nameof(UIShape.onPressedStyleAsset),
            nameof(UIShape.onSelectedStyleAsset),
            nameof(UIShape.onDisabledStyleAsset)
        };

        // state style block per slot; slot 0 (Normal) has none - the base look lives directly on the
        // component's own fields
        static readonly string[] StateBlockProps =
        {
            null,
            nameof(UIShape.highlighted),
            nameof(UIShape.pressed),
            nameof(UIShape.selected),
            nameof(UIShape.disabled),
            nameof(UIShape.on),
            nameof(UIShape.onHighlighted),
            nameof(UIShape.onPressed),
            nameof(UIShape.onSelected),
            nameof(UIShape.onDisabled)
        };

        /// <summary>
        /// Fields a style asset deliberately does NOT carry: a style is a LOOK, not how fast a
        /// control reacts (Transition) or where a state nudges it (Transform). Both modules are also
        /// left out of the asset's own inspector, so what a style shows and what it moves agree.
        /// Keep this in step with UIShapeStyle.ApplyTo, which skips the same value fields so the
        /// public ApplyStyle(asset) call behaves the same way.
        /// </summary>
        /// <remarks>
        /// The *Override names have to be here too, not just the values: SetAllOverrides and the
        /// state-tab CopyBlock both walk the flags.
        /// Text Transitions stay out for free by living on UIShape rather than in UIShapeStyle,
        /// since they describe a particular hierarchy's labels rather than the shape.
        /// </remarks>
        static readonly HashSet<string> SkipFields =
            new HashSet<string>
            {
                nameof(UIShape.transitionDuration), nameof(UIShape.transitionDuration) + "Override",
                nameof(UIShape.easingMethod), nameof(UIShape.easingMethod) + "Override",
                nameof(UIShape.easingStrength), nameof(UIShape.easingStrength) + "Override",
                nameof(UIShape.transformOffset), nameof(UIShape.transformOffset) + "Override",
                nameof(UIShape.transformSize), nameof(UIShape.transformSize) + "Override",
                nameof(UIShape.transformRotation), nameof(UIShape.transformRotation) + "Override",
                nameof(UIShape.transformScale), nameof(UIShape.transformScale) + "Override"
            };

        // re-entrancy guard: our own writes raise OnValidate -> EditorContentChanged, which must not
        // schedule another propagation pass
        static bool s_syncing;

        [InitializeOnLoadMethod]
        static void Init() => UIShapeStyleAsset.EditorContentChanged += OnAssetChanged;

        // the asset changed outside a linked shape's inspector (its own inspector, or an import):
        // push it to linked shapes. Deferred - OnValidate runs at times where scene writes are unsafe.
        static void OnAssetChanged(UIShapeStyleAsset asset)
        {
            if (s_syncing || asset == null) return;
            EditorApplication.delayCall += () =>
            {
                if (asset == null || s_syncing) return;
                s_syncing = true;
                try { ReapplyToLinked(asset, null, -1); }
                finally { s_syncing = false; }
            };
        }

        /// <summary>The style asset linked to the given tab of a shape, or null.</summary>
        /// <remarks>
        /// Must cover every slot AssetRefProps names. A slot missing here links and shows as loaded
        /// but never syncs: the tab cannot write its asset, and the asset cannot reach the tab.
        /// </remarks>
        public static UIShapeStyleAsset GetLinkedAsset(UIShape shape, int slot)
        {
            switch (slot)
            {
                case 0: return shape.normalStyleAsset;
                case 1: return shape.highlightedStyleAsset;
                case 2: return shape.pressedStyleAsset;
                case 3: return shape.selectedStyleAsset;
                case 4: return shape.disabledStyleAsset;
                case 5: return shape.onStyleAsset;
                case 6: return shape.onHighlightedStyleAsset;
                case 7: return shape.onPressedStyleAsset;
                case 8: return shape.onSelectedStyleAsset;
                case 9: return shape.onDisabledStyleAsset;
                default: return null;
            }
        }

        /// <summary>
        /// Loads the asset's style onto one tab of a shape: Normal takes the values only (a full
        /// snapshot of the base look), a state takes values plus override flags (a delta - its
        /// un-overridden parameters keep tracking that shape's Normal).
        /// </summary>
        public static void ApplyAsset(UIShapeStyleAsset asset, UIShape shape, int slot)
        {
            var assetSO = new SerializedObject(asset);
            var shapeSO = new SerializedObject(shape);
            SerializedProperty style = assetSO.FindProperty(nameof(UIShapeStyleAsset.style));

            if (slot == 0) CopyBlockToObject(style, shapeSO);
            else CopyBlock(style, shapeSO.FindProperty(StateBlockProps[slot]), true);

            if (shapeSO.ApplyModifiedProperties()) shape.SetDirty();
            // Push it to the renderers now. OnValidate's deferred sync can land after an editor canvas
            // pass has already consumed the dirty flag, which leaves the Scene View showing the
            // previous style's quads while the inspector shows the new values.
            shape.EditorSyncNow();
        }

        /// <summary>
        /// Overwrites the linked asset with the current data of one tab, then re-applies it to every
        /// other open shape linking the same asset. Call after an inspector edit on a linked tab.
        /// The whole gesture collapses into the caller's current undo group.
        /// </summary>
        public static void OverwriteAndPropagate(UIShape shape, int slot, UIShapeStyleAsset asset)
        {
            if (s_syncing || asset == null) return;
            s_syncing = true;
            try
            {
                SaveToAsset(shape, slot, asset);
                ReapplyToLinked(asset, shape, slot);
            }
            finally { s_syncing = false; }
        }

        /// <summary>
        /// Writes one tab's current data into the asset. From Normal, all override flags are saved
        /// true (the style is a complete look); from a state, its actual flags are kept.
        /// </summary>
        public static void SaveToAsset(UIShape shape, int slot, UIShapeStyleAsset asset)
        {
            var assetSO = new SerializedObject(asset);
            var shapeSO = new SerializedObject(shape);
            SerializedProperty style = assetSO.FindProperty(nameof(UIShapeStyleAsset.style));

            if (slot == 0)
            {
                CopyObjectToBlock(shapeSO, style);
                SetAllOverrides(style, true);
            }
            else CopyBlock(shapeSO.FindProperty(StateBlockProps[slot]), style, true);

            assetSO.ApplyModifiedProperties();
        }

        static void ReapplyToLinked(UIShapeStyleAsset asset, UIShape exceptShape, int exceptSlot)
        {
#if UNITY_6000_4_OR_NEWER
            UIShape[] shapes = Object.FindObjectsByType<UIShape>(FindObjectsInactive.Include);
#else
            UIShape[] shapes =
                Object.FindObjectsByType<UIShape>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#endif
            foreach (UIShape s in shapes)
                for (int slot = 0; slot < AssetRefProps.Length; slot++)
                {
                    if (s == exceptShape && slot == exceptSlot) continue;
                    if (GetLinkedAsset(s, slot) == asset) ApplyAsset(asset, s, slot);
                }
        }

        // ---- generic SerializedProperty copying (UIShapeStyle blocks are flat value fields) ----

        // style block -> style block. includeOverrides: copy the *Override flags too (state use).
        static void CopyBlock(SerializedProperty src, SerializedProperty dst, bool includeOverrides)
        {
            foreach (SerializedProperty it in Children(src))
            {
                if (!includeOverrides && it.name.EndsWith("Override")) continue;
                if (SkipFields.Contains(it.name)) continue;
                SerializedProperty d = dst.FindPropertyRelative(it.name);
                CopyIfDifferent(it, d);
            }
        }

        // style block -> the component's own fields (same names, no *Override fields there)
        static void CopyBlockToObject(SerializedProperty src, SerializedObject dstObj)
        {
            foreach (SerializedProperty it in Children(src))
            {
                if (it.name.EndsWith("Override") || SkipFields.Contains(it.name)) continue;
                CopyIfDifferent(it, dstObj.FindProperty(it.name));
            }
        }

        // the component's own fields -> a style block (only fields the block has are read)
        static void CopyObjectToBlock(SerializedObject srcObj, SerializedProperty dst)
        {
            foreach (SerializedProperty it in Children(dst))
            {
                if (it.name.EndsWith("Override") || SkipFields.Contains(it.name)) continue;
                SerializedProperty s = srcObj.FindProperty(it.name);
                if (s != null) CopyIfDifferent(s, it);
            }
        }

        static void SetAllOverrides(SerializedProperty styleBlock, bool value)
        {
            foreach (SerializedProperty it in Children(styleBlock))
            {
                if (it.propertyType == SerializedPropertyType.Boolean && it.name.EndsWith("Override")
                    && !SkipFields.Contains(it.name))
                    it.boolValue = value;
            }
        }

        // The block's own properties, one level deep, in order. The iterator yields the same object on
        // each pass, so do not store it.
        internal static IEnumerable<SerializedProperty> Children(SerializedProperty block)
        {
            SerializedProperty it = block.Copy();
            SerializedProperty end = block.GetEndProperty();
            bool enter = true;
            while (it.NextVisible(enter) && !SerializedProperty.EqualContents(it, end))
            {
                enter = false;
                yield return it;
            }
        }

        internal static void CopyIfDifferent(SerializedProperty src, SerializedProperty dst)
        {
            if (dst != null && !SerializedProperty.DataEquals(src, dst)) dst.boxedValue = src.boxedValue;
        }
    }
}
