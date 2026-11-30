using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Inspector for saved style assets: the same module layout as the component, values only (the
    /// per-state override flags are edited through a UIShape that has the style loaded). Edits here
    /// fire the asset's OnValidate, so every linked shape in open scenes updates live.
    /// </summary>
    [CustomEditor(typeof(UIShapeStyleAsset))]
    public class UIShapeStyleAssetEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.HelpBox("Changes apply live to every UI Shape that has this style " +
                "loaded. To edit which properties a button state overrides, edit a UI Shape with " +
                "the style loaded on that state's tab.", MessageType.Info);
            EditorGUILayout.Space(6f);

            SerializedProperty style = serializedObject.FindProperty(nameof(UIShapeStyleAsset.style));
            UIShapeGUI.DrawSettings(style.FindPropertyRelative);

            serializedObject.ApplyModifiedProperties();
        }
    }
}
