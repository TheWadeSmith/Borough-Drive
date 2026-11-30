using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
#if UISHAPES_TMP
using TMPro;
#endif

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Builds UI-Shapes-native versions of Unity's standard uGUI controls: every visual part is a
    /// UIShape, so nothing in the result carries an Image or depends on a sprite. Shared by the
    /// hierarchy menu (UIShapeMenuItems) and the inspector's Add... button (UIShapeEditor), which is
    /// why the builders take an optional shape to ADOPT as the control's root - the menu creates one,
    /// the inspector hands over the shape the user is already editing (and its authored look is then
    /// left untouched).
    ///
    /// Sub-parts (slider handle, dropdown arrow, toggle checkmark) are plain UIShapes whose
    /// selectableButton points at the control's Selectable while raycastMode stays Follow, so they
    /// mirror the parent's Highlighted/Pressed state without hit-testing their own smaller bounds.
    /// That is the same mechanism the Toggle checkmark has always used - no runtime support needed.
    /// </summary>
    static class UIShapeControlFactory
    {
        public enum ControlKind
        {
            Shape,
            Button,
            Toggle,
            Slider,
            Dropdown,
            InputField,
            ScrollViewVertical,
            ScrollViewHorizontal
        }

        // shared palette - a neutral dark surface with a blue accent, so a freshly created control
        // reads as finished rather than as a white placeholder
        static readonly Color Surface = new Color(0.24f, 0.26f, 0.31f, 1f);
        static readonly Color SurfaceDeep = new Color(0.16f, 0.17f, 0.21f, 1f);
        static readonly Color Accent = new Color(0.29f, 0.56f, 0.93f, 1f);
        static readonly Color HandleColor = new Color(0.88f, 0.90f, 0.93f, 1f);
        static readonly Color LabelColor = new Color(0.94f, 0.95f, 0.97f, 1f);
        static readonly Color PlaceholderColor = new Color(0.60f, 0.62f, 0.68f, 1f);

        // Scrollbar geometry. The Sliding Area is inset by exactly the bar's thickness on both axes and
        // the Handle adds the same back (Unity's own scrollbar does this), which is what makes the
        // handle come out exactly bar-thick while still being free to travel. Insetting by anything
        // WIDER than the bar gives the Sliding Area a negative width and the handle overhangs the track.
        const float ScrollbarThickness = 12f;

        // ---------- availability ----------

        /// <summary>Dropdown and Input Field are TextMeshPro-only, so they are hidden without TMP.</summary>
        public static bool IsAvailable(ControlKind kind)
        {
#if UISHAPES_TMP
            return true;
#else
            return kind != ControlKind.Dropdown && kind != ControlKind.InputField;
#endif
        }

        public static string DisplayName(ControlKind kind)
        {
            switch (kind)
            {
                case ControlKind.Button: return "Button";
                case ControlKind.Toggle: return "Toggle";
                case ControlKind.Slider: return "Slider";
                case ControlKind.Dropdown: return "Dropdown";
                case ControlKind.InputField: return "Input Field";
                case ControlKind.ScrollViewVertical: return "Scroll View - Vertical";
                case ControlKind.ScrollViewHorizontal: return "Scroll View - Horizontal";
                default: return "UI Shape";
            }
        }

        // ---------- entry point ----------

        /// <summary>
        /// Creates <paramref name="kind"/> under <paramref name="parent"/>, or builds it around
        /// <paramref name="adopt"/> when that shape should become the control's root. Returns the root
        /// GameObject, or null when the build was cancelled (TMP resources missing). The whole
        /// hierarchy collapses into a single undo step.
        /// </summary>
        public static GameObject Create(ControlKind kind, Transform parent, UIShape adopt = null)
        {
            if (!IsAvailable(kind)) return null;
#if UISHAPES_TMP
            // TMP resolves its default font asset through TMP_Settings; without the Essential
            // Resources every label would come out fontless and invisible. One-off check in a menu
            // handler only - never per frame (the getter runs Resources.Load on every miss).
            bool needsText = kind != ControlKind.Shape;
            if (needsText && TMP_Settings.instance == null)
            {
                EditorUtility.DisplayDialog("TextMeshPro resources missing",
                    "This control uses TextMeshPro for its text, but TMP Essential Resources have not " +
                    "been imported yet.\n\nImport them from Window > TextMeshPro > Import TMP Essential " +
                    "Resources, then try again.", "OK");
                return null;
            }
#endif
            int group = Undo.GetCurrentGroup();
            GameObject root;
            switch (kind)
            {
                case ControlKind.Button: root = BuildButton(parent, adopt); break;
                case ControlKind.Toggle: root = BuildToggle(parent, adopt); break;
                case ControlKind.Slider: root = BuildSlider(parent, adopt); break;
                case ControlKind.ScrollViewVertical: root = BuildScrollView(parent, adopt, true); break;
                case ControlKind.ScrollViewHorizontal: root = BuildScrollView(parent, adopt, false); break;
#if UISHAPES_TMP
                case ControlKind.Dropdown: root = BuildDropdown(parent, adopt); break;
                case ControlKind.InputField: root = BuildInputField(parent, adopt); break;
#endif
                default:
                    root = adopt != null ? adopt.gameObject
                        : CreateShape("UI Shape", parent, new Vector2(160f, 160f)).gameObject;
                    break;
            }
            Undo.SetCurrentGroupName("Create " + DisplayName(kind));
            Undo.CollapseUndoOperations(group);
            return root;
        }

        // ---------- shape / transform helpers ----------

        /// <summary>
        /// A new UIShape GameObject, centre-anchored at <paramref name="size"/>. Only the settings that
        /// differ from the component defaults are written, so a plain "UI Shape" comes out exactly as
        /// the standalone menu item has always produced it.
        /// </summary>
        public static UIShape CreateShape(string name, Transform parent, Vector2 size,
            Color? fill = null, float radius = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(UIShape));
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = size;
            if (parent != null) go.layer = parent.gameObject.layer;

            var shape = go.GetComponent<UIShape>();
            if (fill.HasValue) shape.fillColor = fill.Value;
            if (radius > 0f)
            {
                shape.cornerStyle = CornerStyle.Rounded;
                shape.cornerRadius = radius;
            }
            return shape;
        }

        /// <summary>
        /// Switches a shape to the Round border mode, where the radius is auto-sized to half the short
        /// side: a square comes out as a circle (Rounded) or a diamond (Octagonal), and a rectangle as
        /// a pill. Used for the toggle checkmark and the dropdown arrow, which should stay that shape
        /// whatever size the user gives them.
        /// </summary>
        static UIShape RoundBorder(UIShape shape, CornerStyle style)
        {
            shape.cornerStyle = style;
            shape.borderMode = BorderMode.Round;
            return shape;
        }

        /// <summary>A sub-part shape that mirrors the control's interaction state without raycasting.</summary>
        static UIShape CreateFollowShape(string name, Transform parent, Vector2 size, Color fill,
            float radius, Selectable follows)
        {
            UIShape shape = CreateShape(name, parent, size, fill, radius);
            shape.selectableButton = follows; // raycastMode stays Follow (its default)
            AuthorStates(shape, true);
            return shape;
        }

        static RectTransform CreateRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            if (parent != null) go.layer = parent.gameObject.layer;
            return rt;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        static void Stretch(RectTransform rt, Vector2 offsetMin, Vector2 offsetMax)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
        }

        // Setting a pivot MOVES the rect (Unity keeps anchoredPosition and sizeDelta), so it has to be
        // set before the offsets, never after - doing it the other way round shifts the whole rect.
        static void Stretch(RectTransform rt, Vector2 offsetMin, Vector2 offsetMax, Vector2 pivot)
        {
            rt.pivot = pivot;
            Stretch(rt, offsetMin, offsetMax);
        }

        // ---------- state authoring ----------

        /// <summary>
        /// Seeds every state block's module enables from the shape's base (module enables are applied
        /// straight from the state, so an unseeded block would flip every effect to the UIShapeStyle
        /// defaults) and, when <paramref name="stateColors"/> is set, authors a light/dark/faded fill
        /// for Highlighted/Pressed/Disabled so the control has visible feedback out of the box.
        /// </summary>
        public static void AuthorStates(UIShape shape, bool stateColors)
        {
            var so = new SerializedObject(shape);
            UIShapeEditor.SeedStateEnablesFromBase(so);
            if (stateColors)
            {
                Color baseColor = shape.fillColor;
                SetBlockFill(so, nameof(UIShape.highlighted), Shade(baseColor, 0.07f));
                SetBlockFill(so, nameof(UIShape.pressed), Shade(baseColor, -0.07f));
                SetBlockFill(so, nameof(UIShape.disabled), Disabled(baseColor));
            }
            so.ApplyModifiedProperties();
        }

        static void SetBlockFill(SerializedObject so, string block, Color color)
        {
            SerializedProperty b = so.FindProperty(block);
            if (b == null) return;
            SerializedProperty c = b.FindPropertyRelative(nameof(UIShape.fillColor));
            SerializedProperty o = b.FindPropertyRelative(nameof(UIShape.fillColor) + "Override");
            if (c == null || o == null) return;
            c.colorValue = color;
            o.boolValue = true;
        }

        static Color Shade(Color c, float amount) => new Color(
            Mathf.Clamp01(c.r + amount), Mathf.Clamp01(c.g + amount), Mathf.Clamp01(c.b + amount), c.a);

        static Color Fade(Color c, float alpha) => new Color(c.r, c.g, c.b, c.a * alpha);

        // Text Transitions slots for the two states a control is switched off in (see the slot map on
        // TextLabelSettings.states): the Off column's Disabled, and a Toggle's checked Disabled.
        const int DisabledSlot = (int)VisualState.Disabled,
            OnDisabledSlot = UIShape.OnNormalSlot + (int)VisualState.Disabled;

        /// <summary>
        /// The colour a control takes while it is switched off: the same brightness relationship it
        /// had, with the hue removed and a small step down, at full opacity.
        /// </summary>
        /// <remarks>
        /// Fading a control out, which is what Unity's own controls do, makes it read as missing
        /// rather than unavailable. The step down is what keeps an already-grey control changing at
        /// all; without it a neutral Surface control would look identical switched off.
        /// </remarks>
        static Color Disabled(Color c)
        {
            float grey = c.grayscale * 0.75f; // perceived brightness, so a vivid hue greys honestly
            return new Color(grey, grey, grey, 1f);
        }

        /// <summary>Dims a colour to 70 percent of its brightness, keeping its hue and alpha.</summary>
        static Color Grayed(Color c)
        {
            Color.RGBToHSV(c, out float h, out float sat, out float v);
            Color result = Color.HSVToRGB(h, sat, v * 0.7f);
            result.a = c.a;
            return result;
        }

        /// <summary>
        /// Greys a label while its control is switched off, so a disabled control reads as disabled
        /// all the way through instead of only behind its text.
        /// </summary>
        static void DimLabelWhenDisabled(UIShape shape, Component label, Color color,
            bool checkedToo = false)
        {
            if (shape == null || label == null) return;
            Undo.RecordObject(shape, "Create Control");

            var entry = new TextLabelSettings { label = label };
            Color dim = Grayed(color);
            TextStateSettings disabled = entry.State(DisabledSlot);
            disabled.tintOverride = true;
            disabled.tint = dim;
            if (checkedToo)
            {
                TextStateSettings onDisabled = entry.State(OnDisabledSlot);
                onDisabled.tintOverride = true;
                onDisabled.tint = dim;
            }
            shape.textLabels.Add(entry);
            // The shape resolved its label set when it was enabled, before this entry existed, and
            // only an inspector edit would invalidate it. Without this the state preview shows
            // nothing until something else happens to refresh it.
            shape.InvalidateTextTargets();
            EditorUtility.SetDirty(shape);
        }

        /// <summary>The TextMeshPro component of a label the factory built, or null without TMP.</summary>
        static Component LabelComponent(RectTransform label)
        {
#if UISHAPES_TMP
            return label != null ? label.GetComponent<TextMeshProUGUI>() : null;
#else
            return null;
#endif
        }

        /// <summary>
        /// Hands a Selectable's visuals to UIShape: its own Transition would fight ours, so we turn it
        /// off. When <paramref name="disableNavigation"/> is set (controls we build ourselves - the
        /// Add GameObject menu items and the inspector's Add... button) its Navigation is turned off
        /// too, since a freshly created control has no keyboard/controller wiring yet and its
        /// mouse-only Highlighted state is meaningless with Navigation on. Assigning a Selectable
        /// with the picker or by drag &amp; drop leaves Navigation as the user has it.
        /// </summary>
        public static void ConfigureSelectable(Selectable sel, bool disableNavigation = false)
        {
            Undo.RecordObject(sel, "Configure Selectable for UI Shapes");
            sel.transition = Selectable.Transition.None;
            if (disableNavigation)
            {
                Navigation nav = sel.navigation;
                nav.mode = Navigation.Mode.None;
                sel.navigation = nav;
            }
            // Toggle Transition fades Toggle.graphic, which a shape checkmark can never occupy (a
            // UIShape is not a Graphic) - the On/Off looks are cross-faded by UIShape itself, so the
            // built-in fade has nothing to drive and only confuses. Off by default.
            if (sel is Toggle toggle) toggle.toggleTransition = Toggle.ToggleTransition.None;
            EditorUtility.SetDirty(sel);
        }

        /// <summary>
        /// Adds T unless the GameObject already has a Selectable, configures it, and points the root
        /// shape at it. The root MUST drive itself: its sub-parts follow it through _primary, and a
        /// primary without a Selectable has no state to mirror.
        /// </summary>
        static T AddSelectable<T>(UIShape root) where T : Selectable
        {
            GameObject go = root.gameObject;
            Selectable existing = go.GetComponent<Selectable>();
            var sel = existing as T ?? (existing != null ? null : Undo.AddComponent<T>(go));
            if (sel == null) return null;
            ConfigureSelectable(sel, disableNavigation: true);
            Undo.RecordObject(root, "Add " + typeof(T).Name);
            root.raycastTarget = true; // it catches the clicks it is now meant to handle
            root.selectableButton = sel;
            EditorUtility.SetDirty(root);
            return sel;
        }

        // ---------- text ----------

        /// <summary>
        /// A TextMeshPro label, or nothing at all in a project without TMP - the controls themselves
        /// are always available, they just come out unlabelled there.
        /// </summary>
        static RectTransform CreateLabel(string name, Transform parent, string text, float size,
            TextAnchor anchor, Color color)
        {
#if UISHAPES_TMP
            return CreateTMPText(name, parent, text, size, anchor, color).rectTransform;
#else
            return null;
#endif
        }

#if UISHAPES_TMP
        static TextMeshProUGUI CreateTMPText(string name, Transform parent, string text, float size,
            TextAnchor anchor, Color color)
        {
            RectTransform rt = CreateRect(name, parent);
            Stretch(rt);
            var label = Undo.AddComponent<TextMeshProUGUI>(rt.gameObject);
            label.text = text;
            label.fontSize = size;
            label.color = color;
            label.alignment = anchor == TextAnchor.MiddleCenter
                ? TextAlignmentOptions.Center : TextAlignmentOptions.Left;
            label.raycastTarget = false; // the control's own shape is the hit target
            return label;
        }
#endif

        // ---------- controls ----------

        static GameObject BuildButton(Transform parent, UIShape adopt)
        {
            // Accent, not the neutral Surface the panels use: a button should read as something you
            // can press without having to hover it first
            UIShape root = adopt ?? CreateShape("Button", parent, new Vector2(240f, 80f), Accent, 8f);
            var button = AddSelectable<Button>(root);
            AuthorStates(root, true);
            if (button != null)
            {
                RectTransform label = CreateLabel("Label", root.transform, "Button", 28f,
                    TextAnchor.MiddleCenter, LabelColor);
                DimLabelWhenDisabled(root, LabelComponent(label), LabelColor);
            }
            return root.gameObject;
        }

        static GameObject BuildToggle(Transform parent, UIShape adopt)
        {
            bool fresh = adopt == null;
            UIShape root = adopt ?? CreateShape("Toggle", parent, new Vector2(240f, 50f), Surface, 6f);
            var toggle = AddSelectable<Toggle>(root);
            if (toggle == null) return root.gameObject;
            toggle.SetIsOnWithoutNotify(false); // a fresh toggle starts unchecked
            AuthorStates(root, true);

            if (!fresh)
            {
                // Add... on a shape the user already authored: keep the long-standing centred
                // checkmark, which is the documented pattern for turning a shape into a toggle.
                CreateCheckmark(root, toggle, new Vector2(50f, 50f), new Vector2(0.5f, 0.5f), Vector2.zero,
                    new Color(0.78f, 0.78f, 0.78f, 1f), new Color(0.30f, 0.78f, 0.38f, 1f));
                return root.gameObject;
            }

            // a menu-created Toggle is a full row: a checkbox on the left, then a label
            UIShape box = CreateFollowShape("Box", root.transform, new Vector2(20f, 20f), SurfaceDeep, 4f, toggle);
            var boxRt = (RectTransform)box.transform;
            boxRt.anchorMin = boxRt.anchorMax = boxRt.pivot = new Vector2(0f, 0.5f);
            boxRt.anchoredPosition = new Vector2(10f, 0f);

            CreateCheckmark(box, toggle, new Vector2(12f, 12f), new Vector2(0.5f, 0.5f), Vector2.zero,
                Fade(Accent, 0f), Accent);

            RectTransform label = CreateLabel("Label", root.transform, "Toggle", 28f,
                TextAnchor.MiddleLeft, LabelColor);
            if (label != null) Stretch(label, new Vector2(45f, 0f), new Vector2(-15f, 0f));
            DimLabelWhenDisabled(root, LabelComponent(label), LabelColor, checkedToo: true);
            return root.gameObject;
        }

        /// <summary>
        /// A UIShape cannot go in Toggle.graphic (it is not a Graphic) - a shape checkmark instead
        /// assigns the SAME Toggle as its own Selectable and authors its On/Off looks, so the checked
        /// column drives it. Skipped when the host already has a child shape.
        /// </summary>
        static void CreateCheckmark(UIShape host, Toggle toggle, Vector2 size, Vector2 anchor,
            Vector2 position, Color off, Color on)
        {
            if (host.GetComponentsInChildren<UIShape>(true).Length > 1) return; // (1 = the host itself)

            // Rounded on Round border: a circle at any size the user resizes it to
            UIShape mark = RoundBorder(CreateShape("Checkmark", host.transform, size, off),
                CornerStyle.Rounded);
            var rt = (RectTransform)mark.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = anchor;
            rt.anchoredPosition = position;
            mark.dropShadow = false;        // "no effects": fill only
            mark.selectableButton = toggle; // same Toggle drives the child's On/Off looks

            var so = new SerializedObject(mark);
            UIShapeEditor.SeedStateEnablesFromBase(so);
            SetBlockFill(so, nameof(UIShape.on), on);
            so.ApplyModifiedProperties();
        }

        static GameObject BuildSlider(Transform parent, UIShape adopt)
        {
            UIShape root = adopt ?? CreateShape("Slider", parent, new Vector2(400f, 30f), SurfaceDeep, 8f);
            var slider = AddSelectable<Slider>(root);
            if (slider == null) return root.gameObject;
            AuthorStates(root, true);

            // the same nesting Unity's own slider uses: an area rect inset by half a handle on each
            // side, so the fill and the handle travel over exactly the track's usable span
            RectTransform fillArea = CreateRect("Fill Area", root.transform);
            fillArea.anchorMin = new Vector2(0f, 0.25f);
            fillArea.anchorMax = new Vector2(1f, 0.75f);
            fillArea.sizeDelta = new Vector2(-20f, 0f);
            fillArea.anchoredPosition = new Vector2(-5f, 0f);

            UIShape fill = CreateFollowShape("Fill", fillArea, Vector2.zero, Accent, 8f, slider);
            var fillRt = (RectTransform)fill.transform;
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0f, 1f);
            fillRt.pivot = new Vector2(0.5f, 0.5f);
            fillRt.sizeDelta = new Vector2(0f, 0f);

            RectTransform handleArea = CreateRect("Handle Slide Area", root.transform);
            Stretch(handleArea);
            handleArea.sizeDelta = new Vector2(-20f, 0f);

            UIShape handle = CreateFollowShape("Handle", handleArea, Vector2.zero, HandleColor, 10f, slider);
            var handleRt = (RectTransform)handle.transform;
            handleRt.anchorMin = Vector2.zero;
            handleRt.anchorMax = new Vector2(0f, 1f);
            handleRt.pivot = new Vector2(0.5f, 0.5f);
            handleRt.sizeDelta = new Vector2(30f, 0f);

            Undo.RecordObject(slider, "Create Slider");
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = null; // Transition is None; the shape's own renderer is the hit target
            slider.direction = Slider.Direction.LeftToRight;
            slider.value = 0.5f;
            EditorUtility.SetDirty(slider);
            return root.gameObject;
        }

        /// <summary>A scrollbar for a Scroll View. Not offered on its own - Scroll View builds both.</summary>
        static Scrollbar BuildScrollbar(Transform parent, bool vertical)
        {
            float half = ScrollbarThickness * 0.5f; // fully rounded ends
            UIShape root = CreateShape(vertical ? "Scrollbar Vertical" : "Scrollbar Horizontal",
                parent, new Vector2(ScrollbarThickness, ScrollbarThickness), SurfaceDeep, half);
            var scrollbar = AddSelectable<Scrollbar>(root);
            if (scrollbar == null) return null;
            AuthorStates(root, true);

            RectTransform slidingArea = CreateRect("Sliding Area", root.transform);
            Stretch(slidingArea);
            slidingArea.sizeDelta = new Vector2(-ScrollbarThickness, -ScrollbarThickness);

            UIShape handle = CreateFollowShape("Handle", slidingArea, Vector2.zero, HandleColor, half, scrollbar);
            var handleRt = (RectTransform)handle.transform;
            Stretch(handleRt);
            handleRt.sizeDelta = new Vector2(ScrollbarThickness, ScrollbarThickness);

            Undo.RecordObject(scrollbar, "Create Scrollbar");
            scrollbar.handleRect = handleRt;
            scrollbar.targetGraphic = null;
            scrollbar.direction = vertical ? Scrollbar.Direction.BottomToTop : Scrollbar.Direction.LeftToRight;
            EditorUtility.SetDirty(scrollbar);
            return scrollbar;
        }

        static GameObject BuildScrollView(Transform parent, UIShape adopt, bool vertical)
        {
            UIShape root = adopt ?? CreateShape(vertical ? "Scroll View - Vertical" : "Scroll View - Horizontal",
                parent, new Vector2(500f, 500f), Surface, 10f);
            root.raycastTarget = true; // drags on the body reach the ScrollRect through this
            var scrollRect = Undo.AddComponent<ScrollRect>(root.gameObject);

            // The viewport soft-clips: it follows the rounded outline with anti-aliased edges and
            // culls off-screen rows for free. Any number of soft masks can be active at once, so
            // several scroll views (and an open dropdown over them) all clip correctly.
            UIShape viewport = CreateShape("Viewport", root.transform, Vector2.zero,
                new Color(1f, 1f, 1f, 0f), 10f);
            viewport.maskingMode = MaskingMode.Soft;
            viewport.raycastTarget = false;
            // inset on the scrolling axis' far side leaves room for the scrollbar
            var viewportRt = (RectTransform)viewport.transform;
            Stretch(viewportRt,
                new Vector2(0f, vertical ? 0f : ScrollbarThickness),
                new Vector2(vertical ? -ScrollbarThickness : 0f, 0f),
                new Vector2(0f, 1f));

            RectTransform content = CreateRect("Content", viewportRt);
            if (vertical)
            {
                content.anchorMin = new Vector2(0f, 1f);
                content.anchorMax = Vector2.one;
                content.pivot = new Vector2(0.5f, 1f);
                content.sizeDelta = new Vector2(0f, 0f);
                content.anchoredPosition = Vector2.zero;
                var layout = Undo.AddComponent<VerticalLayoutGroup>(content.gameObject);
                layout.padding = new RectOffset(8, 8, 8, 8);
                layout.spacing = 8f;
                layout.childControlWidth = true;
                layout.childForceExpandWidth = true;
                layout.childControlHeight = false;
                layout.childForceExpandHeight = false;
                var fitter = Undo.AddComponent<ContentSizeFitter>(content.gameObject);
                fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            }
            else
            {
                content.anchorMin = Vector2.zero;
                content.anchorMax = new Vector2(0f, 1f);
                content.pivot = new Vector2(0f, 0.5f);
                content.sizeDelta = new Vector2(0f, 0f);
                content.anchoredPosition = Vector2.zero;
                var layout = Undo.AddComponent<HorizontalLayoutGroup>(content.gameObject);
                layout.padding = new RectOffset(8, 8, 8, 8);
                layout.spacing = 8f;
                layout.childControlHeight = true;
                layout.childForceExpandHeight = true;
                layout.childControlWidth = false;
                layout.childForceExpandWidth = false;
                var fitter = Undo.AddComponent<ContentSizeFitter>(content.gameObject);
                fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            }

            // one ready-made row/column, so the control scrolls as soon as it is duplicated
            CreateShape("Item", content, vertical ? new Vector2(0f, 60f) : new Vector2(120f, 0f),
                PlaceholderColor, 6f);

            Scrollbar scrollbar = BuildScrollbar(root.transform, vertical);
            if (scrollbar != null)
            {
                // pinned to the far side of the scrolling axis. Offsets are set directly (rather than
                // sizeDelta + anchoredPosition) so the pivot cannot shift it.
                var barRt = (RectTransform)scrollbar.transform;
                if (vertical)
                {
                    barRt.pivot = Vector2.one;
                    barRt.anchorMin = new Vector2(1f, 0f);
                    barRt.anchorMax = Vector2.one;
                    barRt.offsetMin = new Vector2(-ScrollbarThickness, 0f);
                    barRt.offsetMax = Vector2.zero;
                }
                else
                {
                    barRt.pivot = Vector2.zero;
                    barRt.anchorMin = Vector2.zero;
                    barRt.anchorMax = new Vector2(1f, 0f);
                    barRt.offsetMin = Vector2.zero;
                    barRt.offsetMax = new Vector2(0f, ScrollbarThickness);
                }
            }

            scrollRect.viewport = viewportRt;
            scrollRect.content = content;
            scrollRect.horizontal = !vertical;
            scrollRect.vertical = vertical;
            scrollRect.movementType = ScrollRect.MovementType.Elastic;
            scrollRect.scrollSensitivity = 1f;
            if (vertical)
            {
                scrollRect.verticalScrollbar = scrollbar;
                scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            }
            else
            {
                scrollRect.horizontalScrollbar = scrollbar;
                scrollRect.horizontalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            }
            EditorUtility.SetDirty(scrollRect);
            return root.gameObject;
        }

#if UISHAPES_TMP
        static GameObject BuildDropdown(Transform parent, UIShape adopt)
        {
            UIShape root = adopt ?? CreateShape("Dropdown", parent, new Vector2(240f, 50f), Surface, 8f);
            var dropdown = AddSelectable<TMP_Dropdown>(root);
            if (dropdown == null) return root.gameObject;
            AuthorStates(root, true);

            TextMeshProUGUI caption = CreateTMPText("Label", root.transform, "Option A", 28f,
                TextAnchor.MiddleLeft, LabelColor);
            Stretch(caption.rectTransform, new Vector2(12f, 2f), new Vector2(-28f, -2f));
            DimLabelWhenDisabled(root, caption, LabelColor);

            // a small diamond marker, drawn by UI Shapes like everything else here: an Octagonal corner
            // style on Round border turns a square into a diamond, so it needs no rotation and keeps
            // its shape at any size. Users are free to replace it with their own icon shape.
            UIShape arrow = RoundBorder(CreateFollowShape("Arrow", root.transform, new Vector2(15f, 15f),
                HandleColor, 0f, dropdown), CornerStyle.Octagonal);
            var arrowRt = (RectTransform)arrow.transform;
            arrowRt.anchorMin = arrowRt.anchorMax = arrowRt.pivot = new Vector2(1f, 0.5f);
            arrowRt.anchoredPosition = new Vector2(-14f, 0f);

            // Template: TMP requires a child with a Toggle (the item) whose parent is a RectTransform,
            // and adds the Canvas/raycaster/CanvasGroup itself on first open.
            UIShape template = CreateShape("Template", root.transform, Vector2.zero, SurfaceDeep, 8f);
            template.raycastTarget = true;
            var templateRt = (RectTransform)template.transform;
            templateRt.anchorMin = Vector2.zero;
            templateRt.anchorMax = new Vector2(1f, 0f);
            templateRt.pivot = new Vector2(0.5f, 1f);
            templateRt.anchoredPosition = new Vector2(0f, -2f);
            templateRt.sizeDelta = new Vector2(0f, 150f);
            var templateScroll = Undo.AddComponent<ScrollRect>(template.gameObject);

            // Simple (stencil) masking, NOT Soft, and this is load-bearing: a shape clips against the
            // NEAREST soft mask above it, so a Soft template inside a Soft scroll view would make the
            // open list clip to itself and escape the scroll view entirely. A stencil mask is not a
            // soft mask, so the rows still resolve the scroll view above and get clipped by both.
            // Simple hosts the Fill on this GameObject as the stencil shape, which needs a Unity Mask
            // component and an OPAQUE fill - a fully transparent quad is culled and writes no stencil.
            UIShape templateViewport = CreateShape("Viewport", templateRt, Vector2.zero, SurfaceDeep, 8f);
            templateViewport.maskingMode = MaskingMode.Simple;
            templateViewport.raycastTarget = false;
            // showMaskGraphic off: the Template's own shape already draws the list background, and the
            // mask graphic goes through the Mask component's own material modifier rather than ours, so
            // drawing it would put one unclipped rectangle on screen inside an outer soft mask.
            Undo.AddComponent<Mask>(templateViewport.gameObject).showMaskGraphic = false;
            var templateViewportRt = (RectTransform)templateViewport.transform;
            Stretch(templateViewportRt, Vector2.zero, new Vector2(-ScrollbarThickness, 0f), new Vector2(0f, 1f));

            RectTransform templateContent = CreateRect("Content", templateViewportRt);
            templateContent.anchorMin = new Vector2(0f, 1f);
            templateContent.anchorMax = Vector2.one;
            templateContent.pivot = new Vector2(0.5f, 1f);
            templateContent.sizeDelta = new Vector2(0f, 50f);
            templateContent.anchoredPosition = Vector2.zero;

            UIShape item = CreateShape("Item", templateContent, Vector2.zero, Fade(Accent, 0f), 8f);
            var itemRt = (RectTransform)item.transform;
            itemRt.anchorMin = new Vector2(0f, 0.5f);
            itemRt.anchorMax = new Vector2(1f, 0.5f);
            itemRt.pivot = new Vector2(0.5f, 0.5f);
            itemRt.sizeDelta = new Vector2(-2f, 50f);
            // the item shape drives itself off its own Toggle, so hover and the checked row both
            // come from the ordinary state machine - no extra runtime support
            AddSelectable<Toggle>(item);
            var itemSo = new SerializedObject(item);
            UIShapeEditor.SeedStateEnablesFromBase(itemSo);
            // TMP_Dropdown.DropdownItem.OnPointerEnter calls SetSelectedGameObject, so hovering a row
            // SELECTS it - and Selected outranks Highlighted in the state machine. The hover look
            // therefore has to live on Selected; Highlighted gets the same colour so the row still
            // reacts if a project drives it by hover instead.
            SetBlockFill(itemSo, nameof(UIShape.selected), Fade(Accent, 0.35f));
            SetBlockFill(itemSo, nameof(UIShape.highlighted), Fade(Accent, 0.35f));
            SetBlockFill(itemSo, nameof(UIShape.pressed), Fade(Accent, 0.55f));
            SetBlockFill(itemSo, nameof(UIShape.on), Accent);
            itemSo.ApplyModifiedProperties();

            TextMeshProUGUI itemLabel = CreateTMPText("Item Label", itemRt, "Option A", 24f,
                TextAnchor.MiddleLeft, LabelColor);
            Stretch(itemLabel.rectTransform, new Vector2(12f, 1f), new Vector2(-12f, -1f));

            Scrollbar templateBar = BuildScrollbar(templateRt, true);
            if (templateBar != null)
            {
                var barRt = (RectTransform)templateBar.transform;
                barRt.pivot = Vector2.one;
                barRt.anchorMin = new Vector2(1f, 0f);
                barRt.anchorMax = Vector2.one;
                barRt.offsetMin = new Vector2(-ScrollbarThickness, 0f);
                barRt.offsetMax = Vector2.zero;
                templateScroll.verticalScrollbar = templateBar;
            }
            templateScroll.viewport = templateViewportRt;
            templateScroll.content = templateContent;
            templateScroll.horizontal = false;
            templateScroll.vertical = true;
            templateScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            templateScroll.movementType = ScrollRect.MovementType.Clamped;

            Undo.RecordObject(dropdown, "Create Dropdown");
            dropdown.template = templateRt;
            dropdown.captionText = caption;
            dropdown.itemText = itemLabel;
            dropdown.targetGraphic = null;
            dropdown.alphaFadeSpeed = 0f;
            dropdown.options.Clear();
            dropdown.options.Add(new TMP_Dropdown.OptionData("Option A"));
            dropdown.options.Add(new TMP_Dropdown.OptionData("Option B"));
            dropdown.options.Add(new TMP_Dropdown.OptionData("Option C"));
            EditorUtility.SetDirty(dropdown);
            template.gameObject.SetActive(false);
            return root.gameObject;
        }

        static GameObject BuildInputField(Transform parent, UIShape adopt)
        {
            UIShape root = adopt ?? CreateShape("Input Field", parent, new Vector2(240f, 50f), SurfaceDeep, 8f);
            var field = AddSelectable<TMP_InputField>(root);
            if (field == null) return root.gameObject;
            AuthorStates(root, true);

            // RectMask2D, matching Unity's own input field: a text viewport wants cheap rectangular
            // clipping and must not become a soft-mask publisher
            RectTransform textArea = CreateRect("Text Area", root.transform);
            Stretch(textArea, new Vector2(12f, 6f), new Vector2(-12f, -6f));
            Undo.AddComponent<RectMask2D>(textArea.gameObject);

            TextMeshProUGUI placeholder = CreateTMPText("Placeholder", textArea, "Enter text...", 28f,
                TextAnchor.MiddleLeft, PlaceholderColor);
            placeholder.fontStyle = FontStyles.Italic;
            TextMeshProUGUI text = CreateTMPText("Text", textArea, string.Empty, 28f,
                TextAnchor.MiddleLeft, LabelColor);
            DimLabelWhenDisabled(root, text, LabelColor);
            DimLabelWhenDisabled(root, placeholder, PlaceholderColor);

            Undo.RecordObject(field, "Create Input Field");
            field.textViewport = textArea;
            field.textComponent = text;
            field.placeholder = placeholder;
            field.targetGraphic = null;
            field.fontAsset = text.font;
            EditorUtility.SetDirty(field);
            return root.gameObject;
        }
#endif
    }
}
