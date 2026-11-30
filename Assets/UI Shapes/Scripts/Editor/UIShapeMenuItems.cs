using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// UI Shapes entries in Unity's own UI hierarchy menu: a plain shape plus a UI-Shapes-native
    /// version of each standard control, all built by UIShapeControlFactory. Mirrors Unity's built-in
    /// UI items - parents under the clicked object, guarantees a Canvas (and EventSystem), registers
    /// undo. Unity 6 renamed the section from "UI" to "UI (Canvas)".
    ///
    /// Priorities put these ABOVE Unity's own entries (which start at 2001) and leave a gap of more
    /// than 10 to the first of them, which is how Unity is told to draw a separator line between the
    /// two groups.
    ///
    /// Dropdown and Input Field are TextMeshPro-only, so they compile away without TMP.
    /// </summary>
    static class UIShapeMenuItems
    {
#if UNITY_6000_0_OR_NEWER
        const string Root = "GameObject/UI (Canvas)/";
#else
        const string Root = "GameObject/UI/";
#endif
        const int BasePriority = 1980; // Unity's own UI items start at 2001; >10 below = separator

        [MenuItem(Root + "UI Shape", false, BasePriority)]
        static void CreateShape(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.Shape);

        [MenuItem(Root + "Button (UI Shape)", false, BasePriority + 1)]
        static void CreateButton(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.Button);

        [MenuItem(Root + "Toggle (UI Shape)", false, BasePriority + 2)]
        static void CreateToggle(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.Toggle);

        [MenuItem(Root + "Slider (UI Shape)", false, BasePriority + 3)]
        static void CreateSlider(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.Slider);

#if UISHAPES_TMP
        [MenuItem(Root + "Dropdown (UI Shape)", false, BasePriority + 4)]
        static void CreateDropdown(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.Dropdown);

        [MenuItem(Root + "Input Field (UI Shape)", false, BasePriority + 5)]
        static void CreateInputField(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.InputField);
#endif

        [MenuItem(Root + "Scroll View - Vertical (UI Shape)", false, BasePriority + 6)]
        static void CreateScrollViewVertical(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.ScrollViewVertical);

        [MenuItem(Root + "Scroll View - Horizontal (UI Shape)", false, BasePriority + 7)]
        static void CreateScrollViewHorizontal(MenuCommand command) =>
            Build(command, UIShapeControlFactory.ControlKind.ScrollViewHorizontal);

        static void Build(MenuCommand command, UIShapeControlFactory.ControlKind kind)
        {
            Transform parent = PrepareParent(command);
            GameObject go = UIShapeControlFactory.Create(kind, parent);
            if (go == null) return; // cancelled (TMP resources missing)
            GameObjectUtility.EnsureUniqueNameForSibling(go);
            EnsureEventSystem();
            Selection.activeGameObject = go;
        }

        // parent under the context if it lives beneath a canvas, otherwise under a canvas
        static Transform PrepareParent(MenuCommand command)
        {
            GameObject contextParent = command.context as GameObject;
            if (contextParent == null) contextParent = Selection.activeGameObject;

            Canvas canvas = contextParent != null ? contextParent.GetComponentInParent<Canvas>() : null;
            if (canvas == null)
            {
                contextParent = null; // context is not UI; don't parent a RectTransform there
                canvas = Object.FindAnyObjectByType<Canvas>();
            }
            if (canvas == null) canvas = CreateCanvas();
            return contextParent != null ? contextParent.transform : canvas.transform;
        }

        static Canvas CreateCanvas()
        {
            var canvasGo = new GameObject("Canvas",
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.layer = LayerMask.NameToLayer("UI");
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            Undo.RegisterCreatedObjectUndo(canvasGo, "Create UI Shape");
            return canvas;
        }

        // bare EventSystem, like Unity's UI items ensure; its inspector offers the button to add
        // the input module matching the project's active input handling
        static void EnsureEventSystem()
        {
            if (Object.FindAnyObjectByType<EventSystem>() != null) return;
            var esGo = new GameObject("EventSystem", typeof(EventSystem));
            Undo.RegisterCreatedObjectUndo(esGo, "Create UI Shape");
        }
    }
}
