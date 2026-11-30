// One-click URP setup for Background Blur: adds UIShapesBackgroundBlurFeature to the default
// renderer of the active URP Asset, the step the inspector's setup warning describes.
//
// The renderer feature list is written through the same two serialized fields URP's own
// ScriptableRendererDataEditor.AddComponent uses (m_RendererFeatures plus the parallel
// m_RendererFeatureMap of local file ids); the public rendererFeatures list alone does not
// survive a reimport. Everything is guarded, so a URP that renames those fields degrades to a
// dialog telling the user to add the feature by hand.
#if UISHAPES_URP
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace PrizmGames.UIShapes
{
    static class UIShapesBackgroundBlurSetup
    {
        const string FeatureName = "UI Shapes Background Blur Feature";
        const string DialogTitle = "UI Shapes Background Blur";
        const string ManualStep = "Add the Renderer Feature \"" + FeatureName + "\" to your URP " +
                                  "Renderer asset by hand. See the manual for details.";

        public static void AddFeatureToDefaultRenderer()
        {
            ScriptableRendererData data = FindDefaultRendererData();
            if (data == null) return;

            // a feature that is present but switched off leaves CaptureActive false as well, so
            // treat the Fix as "make it run" rather than "add another one"
            foreach (ScriptableRendererFeature existing in data.rendererFeatures)
            {
                if (!(existing is UIShapesBackgroundBlurFeature)) continue;
                Undo.RecordObject(existing, "Enable " + FeatureName);
                existing.SetActive(true);
                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssets();
                return;
            }

            var serialized = new SerializedObject(data);
            SerializedProperty features = serialized.FindProperty("m_RendererFeatures");
            SerializedProperty map = serialized.FindProperty("m_RendererFeatureMap");
            if (features == null || map == null)
            {
                EditorUtility.DisplayDialog(DialogTitle,
                    "This URP version stores its renderer features differently. " + ManualStep, "OK");
                return;
            }

            var feature = ScriptableObject.CreateInstance<UIShapesBackgroundBlurFeature>();
            feature.name = FeatureName;
            Undo.RegisterCreatedObjectUndo(feature, "Add " + FeatureName);
            if (EditorUtility.IsPersistent(data)) AssetDatabase.AddObjectToAsset(feature, data);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out string _, out long localId);

            features.arraySize++;
            features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            serialized.ApplyModifiedProperties();

            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();
        }

        // the renderer the active URP Asset marks as Default; both indices live in serialized
        // fields because the matching C# properties are internal to URP
        static ScriptableRendererData FindDefaultRendererData()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline == null)
            {
                EditorUtility.DisplayDialog(DialogTitle,
                    "No URP Asset is active in Graphics or Quality settings.", "OK");
                return null;
            }

            var serialized = new SerializedObject(pipeline);
            SerializedProperty list = serialized.FindProperty("m_RendererDataList");
            SerializedProperty defaultIndex = serialized.FindProperty("m_DefaultRendererIndex");
            int index = defaultIndex != null ? defaultIndex.intValue : 0;
            if (list == null || index < 0 || index >= list.arraySize)
            {
                EditorUtility.DisplayDialog(DialogTitle,
                    "The active URP Asset has no default Renderer. " + ManualStep, "OK");
                return null;
            }

            var data = list.GetArrayElementAtIndex(index).objectReferenceValue as ScriptableRendererData;
            if (data == null)
                EditorUtility.DisplayDialog(DialogTitle,
                    "The active URP Asset's default Renderer is missing. " + ManualStep, "OK");
            return data;
        }
    }
}
#endif
