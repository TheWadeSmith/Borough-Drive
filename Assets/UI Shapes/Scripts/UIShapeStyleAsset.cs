using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// A reusable, saved UIShape style. Any inspector tab (Normal or a button state) can save its
    /// settings into one of these and load it back on other shapes. The link is authoring-only:
    /// loading copies the values onto the component (the serialized fields stay the render/Animator
    /// source of truth), and while an asset is loaded the editor keeps it overwritten with further
    /// edits and re-applies it to every other shape linking it. Nothing reads this at runtime.
    /// Saved from Normal, every *Override flag is written true (a full style); saved from a state,
    /// the state's actual flags are kept (a delta on top of whatever the base look is).
    ///
    /// To use one from code, pass it to <see cref="UIShape.ApplyStyle"/>, which copies its values
    /// onto a shape. The values themselves are internal on purpose: a style asset is a project
    /// file, so a script that reached in and wrote to one would be editing the saved asset on disk
    /// for every shape using it, not just the shape in hand.
    /// </summary>
    [CreateAssetMenu(fileName = "New UI Shape Style", menuName = "UI Shapes/Style")]
    public class UIShapeStyleAsset : ScriptableObject, ISerializationCallbackReceiver
    {
        // [SerializeField] is what keeps this on disk now that it is internal - Unity serializes
        // public fields automatically, non-public ones only when they are marked.
        [SerializeField] internal UIShapeStyle style = new UIShapeStyle();

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        // a style saved before the transform fields existed reads a zero scale; neutralize it so
        // loading an older asset can't collapse a shape (same repair UIShape runs on its own blocks)
        void ISerializationCallbackReceiver.OnAfterDeserialize() => style?.RepairTransformFields();

#if UNITY_EDITOR
        /// <summary>
        /// Raised when this asset's data changes (its own inspector or an auto-overwrite from a
        /// linked shape); the editor listens and re-applies the style to linked shapes. Editor-only.
        /// </summary>
        internal static event System.Action<UIShapeStyleAsset> EditorContentChanged;

        void OnValidate() => EditorContentChanged?.Invoke(this);
#endif
    }
}
