using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Draws the little square that shows the Easing Method's curve: time runs left to right, the
    /// shape's progress from its old look to its new one runs bottom to top.
    /// </summary>
    static class UIShapeEasingPreview
    {
        /// <summary>Side of the square, in pixels. Three inspector rows are about this tall.</summary>
        internal const float Size = 56f;

        const int Samples = 64;
        const float Inset = 5f;   // keeps a curve that runs along 0 or 1 clear of the border
        const float Padding = 0.08f; // share of the value range left free above and below the curve

        static readonly Vector3[] s_curve = new Vector3[Samples];
        static readonly Vector3[] s_step = new Vector3[3];
        static readonly Vector3[] s_line = new Vector3[2];

        /// <summary>
        /// Draws the curve for one method and strength. A duration of 0 draws a hard step instead,
        /// because the states snap and nothing is eased. <paramref name="mixed"/> draws an empty
        /// square, for a selection whose shapes disagree.
        /// </summary>
        internal static void Draw(Rect box, EasingMethod method, int strength, float duration, bool mixed)
        {
            if (Event.current.type != EventType.Repaint) return;

            bool pro = EditorGUIUtility.isProSkin;
            EditorGUI.DrawRect(box, pro ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.73f, 0.73f, 0.73f));
            Color border = pro ? new Color(0.10f, 0.10f, 0.10f) : new Color(0.58f, 0.58f, 0.58f);
            EditorGUI.DrawRect(new Rect(box.x, box.y, box.width, 1f), border);
            EditorGUI.DrawRect(new Rect(box.x, box.yMax - 1f, box.width, 1f), border);
            EditorGUI.DrawRect(new Rect(box.x, box.y, 1f, box.height), border);
            EditorGUI.DrawRect(new Rect(box.xMax - 1f, box.y, 1f, box.height), border);

            Rect plot = new Rect(box.x + Inset, box.y + Inset,
                box.width - 2f * Inset, box.height - 2f * Inset);
            if (mixed) return;

            bool instant = duration <= 0f;
            float min = 0f, max = 1f;
            if (!instant)
            {
                for (int i = 0; i < Samples; i++)
                {
                    float v = UIShapeEasing.Evaluate(method, strength, i / (Samples - 1f));
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }
            float pad = (max - min) * Padding;
            min -= pad;
            max += pad;

            // guide lines at the two resting values: where the shape starts and where it ends up
            Color guide = pro ? new Color(1f, 1f, 1f, 0.13f) : new Color(0f, 0f, 0f, 0.13f);
            DrawGuide(plot, ValueToY(plot, 0f, min, max), guide);
            DrawGuide(plot, ValueToY(plot, 1f, min, max), guide);

            Handles.color = pro ? new Color(0.45f, 0.78f, 1f) : new Color(0.12f, 0.42f, 0.72f);
            if (instant)
            {
                // no fade at all: the shape is already in its new look on the frame the state changes
                float y0 = ValueToY(plot, 0f, min, max);
                float y1 = ValueToY(plot, 1f, min, max);
                s_step[0] = new Vector3(plot.x, y0);
                s_step[1] = new Vector3(plot.x, y1);
                s_step[2] = new Vector3(plot.xMax, y1);
                Handles.DrawAAPolyLine(2f, s_step);
                return;
            }

            for (int i = 0; i < Samples; i++)
            {
                float t = i / (Samples - 1f);
                s_curve[i] = new Vector3(plot.x + t * plot.width,
                    ValueToY(plot, UIShapeEasing.Evaluate(method, strength, t), min, max));
            }
            Handles.DrawAAPolyLine(2f, s_curve);
        }

        static float ValueToY(Rect plot, float value, float min, float max) =>
            plot.yMax - (value - min) / (max - min) * plot.height;

        static void DrawGuide(Rect plot, float y, Color color)
        {
            Handles.color = color;
            s_line[0] = new Vector3(plot.x, y);
            s_line[1] = new Vector3(plot.xMax, y);
            Handles.DrawAAPolyLine(1f, s_line);
        }
    }
}
