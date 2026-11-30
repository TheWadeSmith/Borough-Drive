using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// The Axis row of the soft effects: a -1 to 1 slider between an X and a Y label, with a small
    /// arrow under its neutral middle and a value field. Values near the middle snap to it.
    /// </summary>
    [CustomPropertyDrawer(typeof(AxisSliderAttribute))]
    internal sealed class AxisSliderDrawer : PropertyDrawer
    {
        // Values this close to 0 snap to it, so the neutral setting is easy to hit with a drag.
        const float SnapRange = 0.05f;
        const float EndLabelWidth = 14f;
        const float Gap = 4f;

        static readonly GUIContent XLabel = new GUIContent("X", "Toward X: left and right only.");
        static readonly GUIContent YLabel = new GUIContent("Y", "Toward Y: above and below only.");
        static GUIStyle s_endLabel;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.Float)
            {
                EditorGUI.PropertyField(position, property, label);
                return;
            }
            if (s_endLabel == null)
                s_endLabel = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };

            label = EditorGUI.BeginProperty(position, label, property);
            Rect rect = EditorGUI.PrefixLabel(position, label);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            // X label | slider | Y label | value field
            float fieldWidth = Mathf.Min(EditorGUIUtility.fieldWidth, rect.width * 0.3f);
            var fieldRect = new Rect(rect.xMax - fieldWidth, rect.y, fieldWidth, EditorGUIUtility.singleLineHeight);
            var xRect = new Rect(rect.x, rect.y, EndLabelWidth, rect.height);
            var yRect = new Rect(fieldRect.x - Gap - EndLabelWidth, rect.y, EndLabelWidth, rect.height);
            var sliderRect = new Rect(xRect.xMax + 2f, rect.y, yRect.x - xRect.xMax - 4f, rect.height);

            GUI.Label(xRect, XLabel, s_endLabel);
            GUI.Label(yRect, YLabel, s_endLabel);
            DrawNeutralMark(sliderRect);

            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            float value = GUI.HorizontalSlider(sliderRect, property.floatValue, -1f, 1f);
            value = EditorGUI.FloatField(fieldRect, value);
            if (EditorGUI.EndChangeCheck())
            {
                value = Mathf.Clamp(value, -1f, 1f);
                property.floatValue = Mathf.Abs(value) < SnapRange ? 0f : value;
            }
            EditorGUI.showMixedValue = false;

            EditorGUI.indentLevel = indent;
            EditorGUI.EndProperty();
        }

        // A small upward arrow under the slider's middle, which is where 0 sits on the track.
        static void DrawNeutralMark(Rect sliderRect)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color color = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.5f) : new Color(0f, 0f, 0f, 0.5f);
            if (!GUI.enabled) color.a *= 0.5f;
            float cx = Mathf.Round(sliderRect.center.x);
            float bottom = Mathf.Round(sliderRect.center.y + EditorGUIUtility.singleLineHeight * 0.5f);
            EditorGUI.DrawRect(new Rect(cx, bottom - 3f, 1f, 1f), color);
            EditorGUI.DrawRect(new Rect(cx - 1f, bottom - 2f, 3f, 1f), color);
            EditorGUI.DrawRect(new Rect(cx - 2f, bottom - 1f, 5f, 1f), color);
        }
    }
}
