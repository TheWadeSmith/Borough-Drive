using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Shared inspector layout for UIShape settings. Works on the component's own properties
    /// (plain mode) or on a UIShapeStyle nested in it (state mode) via the find callback. Each effect
    /// is a ParticleSystem-style collapsible module: the enable lives in the header checkbox (no
    /// separate Enable row, no override checkbox on it). In state mode every parameter row gets a
    /// leading override checkbox; an un-overridden parameter shows the base (Normal) value read-only
    /// and does not write it. Differences are flagged with a prefab-style orange gutter bar, supplied
    /// per field by the editor's marker provider and aggregated onto module headers and tabs.
    /// </summary>
    static class UIShapeGUI
    {
        // color-mode group: dropdown plus the pickers/slider that match the chosen mode
        static readonly GUIContent ColorModeLabel = new GUIContent("Color Mode",
            "Single color, or a gradient across the shape.");
        static readonly GUIContent ColorLabel = new GUIContent("Color");
        static readonly GUIContent TopColorLabel = new GUIContent("Top Color", "Gradient start (top).");
        static readonly GUIContent BottomColorLabel = new GUIContent("Bottom Color", "Gradient end (bottom).");
        static readonly GUIContent LeftColorLabel = new GUIContent("Left Color", "Gradient start (left).");
        static readonly GUIContent RightColorLabel = new GUIContent("Right Color", "Gradient end (right).");
        static readonly GUIContent StartColorLabel = new GUIContent("Start Color", "Gradient start color.");
        static readonly GUIContent EndColorLabel = new GUIContent("End Color", "Gradient end color.");
        static readonly GUIContent GradientLabel = new GUIContent("Gradient",
            "Colors across the shape. Add as many color and alpha stops as you need; set the " +
            "gradient's own mode to Fixed for hard-edged bands.");
        // Normal-tab labels for the Transform module. The fields are read-only there (Normal is what
        // the Rect Transform already holds), so the tooltips point at where they can be changed.
        static readonly GUIContent NormalOffsetLabel = new GUIContent("Offset",
            "The Rect Transform holds the resting position. Pick another state above to move the " +
            "shape in that state.");
        static readonly GUIContent NormalRotationLabel = new GUIContent("Rotation",
            "The Rect Transform holds the resting rotation. Pick another state above to turn the " +
            "shape in that state.");
        static readonly GUIContent NormalSizeLabel = new GUIContent("Size",
            "The Rect Transform holds the resting size. Pick another state above to resize the " +
            "shape in that state.");
        static readonly GUIContent NormalScaleLabel = new GUIContent("Scale",
            "The Rect Transform holds the resting scale. Pick another state above to scale the " +
            "shape in that state.");

        // Size is a width and a height, not an X and a Y
        static readonly GUIContent[] SizeSubLabels = { new GUIContent("W"), new GUIContent("H") };

        static readonly GUIContent AngleLabel = new GUIContent("Gradient Angle",
            "Direction the gradient runs, in degrees. 0 = end color on the right, 90 = on top.");

        // module identity (indexes s_moduleExpanded). Shape and Fill start open; the rest collapsed.
        const int MShape = 0, MSkew = 1, MFill = 2, MTexture = 3, MDropShadow = 4, MInnerShadow = 5,
                  MGlow = 6, MOutline = 7, MBevel = 8, MBlur = 9, MTransform = 10, MTransition = 11,
                  MEvents = 12, MSound = 13;
        static readonly bool[] s_moduleExpanded =
        {
            true, false, true, false, false, false, false,
            false, false, false, false, false, false, false
        };

        // the enable field of every module (Shape has none). Used to mark tabs and to skip the dead
        // enable-override bits when scanning
        public static readonly string[] EnableFields =
        {
            nameof(UIShape.skew), nameof(UIShape.fill), nameof(UIShape.texture), nameof(UIShape.dropShadow),
            nameof(UIShape.innerShadow), nameof(UIShape.glow), nameof(UIShape.outline),
            nameof(UIShape.bevel), nameof(UIShape.backgroundBlur)
        };

        // Override marker (prefab-line style): a single orange bar flags a value/enable that differs
        // from its baseline (see the editor's MarkerFor for what each slot compares against).
        // the marker provider for the current DrawSettings pass; null in plain/Normal mode (no markers)
        static Func<string, bool> s_markers;
        // the same pass's visibility filter: an aggregate counts only the rows the pass draws, so a
        // setting hidden by a mode cannot leave a header or a state tab marked with nothing to show
        static Func<string, bool> s_applies;

        static Color MarkerColor => EditorGUIUtility.isProSkin
            ? new Color(0.90f, 0.55f, 0.16f) : new Color(0.79f, 0.41f, 0.02f);   // orange

        static bool Marker(string name) => s_markers != null && s_markers(name);

        static bool Aggregate(params string[] names)
        {
            if (s_markers == null) return false;
            foreach (string n in names)
                if (n != null && s_markers(n) && (s_applies == null || s_applies(n))) return true;
            return false;
        }

        // a thin vertical bar in the far-left gutter of a row/header
        static void DrawMarkerBars(Rect fullRect, bool on)
        {
            if (!on || Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(fullRect.xMin, fullRect.yMin + 1f, 2.5f, fullRect.height - 4f),
                MarkerColor);
        }

        // aggregate indicator for a tab: a thin underline strip that sits inside the button's bottom
        internal static void DrawTabMarker(Rect tabRect, bool on)
        {
            if (!on || Event.current.type != EventType.Repaint) return;
            const float h = 1.5f, inset = 2f, bottom = 2f;
            EditorGUI.DrawRect(new Rect(tabRect.xMin + inset, tabRect.yMax - h - bottom,
                tabRect.width - inset * 2f, h), MarkerColor);
        }

        static GUIStyle s_headerStyle;
        static GUIStyle HeaderStyle => s_headerStyle ??= new GUIStyle("ShurikenModuleTitle")
        {
            font = new GUIStyle(EditorStyles.boldLabel).font,
            fontStyle = FontStyle.Bold,
            border = new RectOffset(15, 7, 4, 4),
            fixedHeight = 24f,
            contentOffset = new Vector2(24f, -2f)
        };

        // Icons for the module headers that have no enable checkbox. The art is white and is
        // tinted to the skin as it is drawn, so one file serves both skins.
        internal static Texture ShapeIcon => ModuleIcon("UIShapeModuleShape");
        internal static Texture TransformIcon => ModuleIcon("UIShapeModuleTransform");
        internal static Texture TransitionIcon => ModuleIcon("UIShapeModuleTransition");
        internal static Texture MaskingIcon => ModuleIcon("UIShapeModuleMasking");

        // header icon grey, matched to the title text of each skin
        static Color ModuleIconColor => EditorGUIUtility.isProSkin
            ? new Color(0.78f, 0.78f, 0.78f) : new Color(0.25f, 0.25f, 0.25f);

        // Resolved by file name, not by a fixed path, so moving the package folder keeps the icons.
        // The search runs once per name; the load after it is a cache lookup in the asset database.
        static readonly Dictionary<string, string> s_moduleIconPaths = new Dictionary<string, string>();

        static Texture ModuleIcon(string name)
        {
            if (!s_moduleIconPaths.TryGetValue(name, out string path))
            {
                foreach (string guid in AssetDatabase.FindAssets(name + " t:Texture2D"))
                {
                    string candidate = AssetDatabase.GUIDToAssetPath(guid);
                    // FindAssets matches on part of a name, so take the exact file only
                    if (System.IO.Path.GetFileNameWithoutExtension(candidate) != name) continue;
                    path = candidate;
                    break;
                }
                s_moduleIconPaths[name] = path;
            }
            return path == null ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // the four field names a color-mode group draws (mode dropdown, both colors, angle)
        class ColorGroup
        {
            public readonly string mode, color, color2, angle;
            // Fill only: a full multi-stop Gradient replaces the two color pickers whenever the mode
            // is not Single Color. The other effects stay two-color - see GradientMode.
            public readonly string gradient;

            public ColorGroup(string mode, string color, string color2, string angle,
                string gradient = null)
            {
                this.mode = mode;
                this.color = color;
                this.color2 = color2;
                this.angle = angle;
                this.gradient = gradient;
            }

            // the rows whose visibility the mode decides; the dropdown itself is always drawn
            public bool Owns(string name)
                => name == color || name == color2 || name == angle || name == gradient;

            // Which of those rows the chosen mode draws. DrawColorGroup and FieldApplies both read
            // this, so the rows on screen and the override markers can never disagree.
            public bool Shows(string name, GradientMode value)
            {
                if (name == angle) return value == GradientMode.Angle;
                // Fill swaps its single picker for the ramp; the others swap it for a second picker
                if (name == color) return gradient == null || value == GradientMode.None;
                return value != GradientMode.None;
            }
        }

        // Every colored module's group, in one table so FieldApplies can find the group a row
        // belongs to. Static because they are pure name lists: building them per pass allocated.
        static readonly ColorGroup FillGroup = new ColorGroup(
            nameof(UIShape.fillGradient), nameof(UIShape.fillColor),
            null, nameof(UIShape.fillGradientAngle), nameof(UIShape.fillGradientColors));
        static readonly ColorGroup TextureTintGroup = new ColorGroup(
            nameof(UIShape.textureGradient), nameof(UIShape.textureColor),
            nameof(UIShape.textureColor2), nameof(UIShape.textureGradientAngle));
        static readonly ColorGroup DropShadowGroup = new ColorGroup(
            nameof(UIShape.dropShadowGradient), nameof(UIShape.dropShadowColor),
            nameof(UIShape.dropShadowColor2), nameof(UIShape.dropShadowGradientAngle));
        static readonly ColorGroup InnerShadowGroup = new ColorGroup(
            nameof(UIShape.innerShadowGradient), nameof(UIShape.innerShadowColor),
            nameof(UIShape.innerShadowColor2), nameof(UIShape.innerShadowGradientAngle));
        static readonly ColorGroup GlowGroup = new ColorGroup(
            nameof(UIShape.glowGradient), nameof(UIShape.glowColor),
            nameof(UIShape.glowColor2), nameof(UIShape.glowGradientAngle));
        static readonly ColorGroup OutlineGroup = new ColorGroup(
            nameof(UIShape.outlineGradient), nameof(UIShape.outlineColor),
            nameof(UIShape.outlineColor2), nameof(UIShape.outlineGradientAngle));
        static readonly ColorGroup[] ColorGroups =
        {
            FillGroup, TextureTintGroup, DropShadowGroup, InnerShadowGroup, GlowGroup, OutlineGroup
        };

        // the four per-corner radii, in the order Free draws them (clockwise from the top left)
        static readonly string[] FreeCornerRadii =
        {
            nameof(UIShape.cornerRadiusTopLeft), nameof(UIShape.cornerRadiusTopRight),
            nameof(UIShape.cornerRadiusBottomRight), nameof(UIShape.cornerRadiusBottomLeft)
        };

        /// <summary>
        /// The modules the assigned Selectable drives, drawn directly under the state tabs and above
        /// the separator. Events is not a style, so the editor draws its body itself.
        /// </summary>
        public static void DrawStateModules(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride = null,
            Func<string, SerializedProperty> findBase = null,
            Func<string, bool> markers = null,
            Action transitionExtra = null)
        {
            s_markers = markers;
            s_applies = name => FieldApplies(name, find, findOverride, findBase);
            try
            {
                DrawTransitionModule(find, findOverride, findBase, transitionExtra);
                DrawTransformModule(find, findOverride, findBase);
            }
            finally { s_markers = null; s_applies = null; }
        }

        /// <summary>
        /// The Events module header. The body is a callback because the calls live on the component
        /// itself, not in the state block the other modules are drawn from.
        /// </summary>
        public static void DrawEventsModule(SerializedProperty enableProp, bool marker, Action body,
            out bool turnedOn)
            => DrawStoreModule("Events", MEvents, enableProp, marker, body, out turnedOn);

        /// <summary>
        /// The Sound module header. Like Events, the body is a callback: the clips live on the
        /// component itself, not in the state block the other modules are drawn from.
        /// </summary>
        public static void DrawSoundModule(SerializedProperty enableProp, bool marker, Action body,
            out bool turnedOn)
            => DrawStoreModule("Sound", MSound, enableProp, marker, body, out turnedOn);

        /// <summary>
        /// A module whose enable lives inside a store that may not exist yet. The checkbox is this
        /// state's own, exactly like a look module's, so a null property means "no store, draw it
        /// unticked" and <paramref name="turnedOn"/> asks the caller to build one.
        /// </summary>
        static void DrawStoreModule(string title, int moduleIndex, SerializedProperty enableProp,
            bool marker, Action body, out bool turnedOn)
        {
            bool value = enableProp != null && enableProp.boolValue;
            bool expanded = DrawHeaderCore(title, ref s_moduleExpanded[moduleIndex], true, ref value,
                enableProp != null && enableProp.hasMultipleDifferentValues, marker, null,
                out bool changed);

            turnedOn = changed && enableProp == null && value;
            if (changed && enableProp != null) enableProp.boolValue = value;

            if (!expanded) return;
            EditorGUI.indentLevel++;
            body();
            EditorGUI.indentLevel--;
        }

        /// <summary>A full-width rule between two parts of the inspector.</summary>
        public static void Separator()
        {
            EditorGUILayout.Space(10f);
            Rect line = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(line, EditorGUIUtility.isProSkin
                ? new Color(0f, 0f, 0f, 0.45f) : new Color(0f, 0f, 0f, 0.22f));
            EditorGUILayout.Space(6f);
        }

        public static void DrawSettings(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride = null,
            Func<string, SerializedProperty> findBase = null,
            Func<string, bool> markers = null)
        {
            s_markers = markers;
            s_applies = name => FieldApplies(name, find, findOverride, findBase);
            try { DrawSettingsBody(find, findOverride, findBase); }
            finally { s_markers = null; s_applies = null; }
        }

        static void DrawSettingsBody(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase)
        {
            DrawShapeModule(find, findOverride, findBase);

            DrawSkewModule(find, findOverride, findBase);

            DrawSection("Fill", MFill, find, findOverride, findBase, nameof(UIShape.fill),
                FillGroup,
                nameof(UIShape.fillOpacity));
            DrawTextureModule(find, findOverride, findBase);
            DrawSection("Drop Shadow", MDropShadow, find, findOverride, findBase, nameof(UIShape.dropShadow),
                DropShadowGroup,
                nameof(UIShape.dropShadowOpacity),
                nameof(UIShape.dropShadowBlendMode),
                nameof(UIShape.dropShadowRadius),
                nameof(UIShape.dropShadowDistance),
                nameof(UIShape.dropShadowAngle),
                nameof(UIShape.dropShadowSpread),
                nameof(UIShape.dropShadowIntensity),
                nameof(UIShape.dropShadowAxis));
            DrawSection("Inner Shadow", MInnerShadow, find, findOverride, findBase, nameof(UIShape.innerShadow),
                InnerShadowGroup,
                nameof(UIShape.innerShadowOpacity),
                nameof(UIShape.innerShadowBlendMode),
                nameof(UIShape.innerShadowRadius),
                nameof(UIShape.innerShadowDistance),
                nameof(UIShape.innerShadowAngle),
                nameof(UIShape.innerShadowSpread),
                nameof(UIShape.innerShadowIntensity),
                nameof(UIShape.innerShadowAxis));
            DrawSection("Glow", MGlow, find, findOverride, findBase, nameof(UIShape.glow),
                GlowGroup,
                nameof(UIShape.glowOpacity),
                nameof(UIShape.glowBlendMode),
                nameof(UIShape.glowRadius),
                nameof(UIShape.glowSpread),
                nameof(UIShape.glowIntensity),
                nameof(UIShape.glowAxis));
            DrawSection("Outline", MOutline, find, findOverride, findBase, nameof(UIShape.outline),
                OutlineGroup,
                nameof(UIShape.outlineOpacity),
                nameof(UIShape.outlineBlendMode),
                nameof(UIShape.outlinePlacement),
                nameof(UIShape.outlineDistance),
                nameof(UIShape.outlineWidth),
                nameof(UIShape.outlineSoftness));
            DrawSection("Bevel", MBevel, find, findOverride, findBase, nameof(UIShape.bevel), null,
                nameof(UIShape.bevelWidth),
                nameof(UIShape.bevelDepth),
                nameof(UIShape.bevelSoftness),
                nameof(UIShape.bevelAngle),
                nameof(UIShape.bevelInvert),
                nameof(UIShape.bevelHighlightColor),
                nameof(UIShape.bevelHighlightOpacity),
                nameof(UIShape.bevelHighlightBlendMode),
                nameof(UIShape.bevelShadowColor),
                nameof(UIShape.bevelShadowOpacity),
                nameof(UIShape.bevelShadowBlendMode));
            DrawSection("Background Blur", MBlur, find, findOverride, findBase, nameof(UIShape.backgroundBlur),
                null,
                nameof(UIShape.backgroundBlurRadius),
                nameof(UIShape.backgroundBlurOpacity),
                nameof(UIShape.backgroundBlurQuality),
                nameof(UIShape.backgroundBlurFilter));
            // pipeline / performance guidance only on the component itself (Normal), not per state
            if (findOverride == null && s_moduleExpanded[MBlur] && find(nameof(UIShape.backgroundBlur)).boolValue)
                DrawBackgroundBlurHints(find);

        }

        // ---------- Text Transitions ----------

        internal static readonly GUIContent TextTitle = new GUIContent("Text Transitions",
            "Apply the shape's button states to the TextMeshPro labels on and under it.");
        static readonly GUIContent TextColorLabel = new GUIContent("Text Color",
            "The color this label takes in this state.");
        static readonly GUIContent TextStyleLabel = new GUIContent("Font Style",
            "The font style this label takes in this state, the same buttons TextMeshPro uses.");
        static readonly GUIContent TextSpacingLabel = new GUIContent("Spacing",
            "The spacing this label uses in this state.");
        static readonly GUIContent TextOffsetLabel = new GUIContent("Offset",
            "Moves the label in this state, in canvas units. Added to its Rect Transform.");
        static readonly GUIContent TextRotationLabel = new GUIContent("Rotation",
            "Turns the label in this state, in degrees. Added to its Rect Transform.");
        static readonly GUIContent TextScaleLabel = new GUIContent("Scale",
            "Resizes the label in this state. 1 is its resting size, 1.05 is five percent bigger.");
        static readonly GUIContent[] SpacingSubLabels =
        {
            new GUIContent("Char", "Character spacing."), new GUIContent("Word", "Word spacing."),
            new GUIContent("Line", "Line spacing."), new GUIContent("Para", "Paragraph spacing.")
        };
        static readonly GUIContent[] TextStyleButtons =
        {
            new GUIContent("B", "Bold"), new GUIContent("I", "Italic"),
            new GUIContent("U", "Underline"), new GUIContent("S", "Strikethrough")
        };
        static readonly GUIContent[] TextCaseButtons =
        {
            new GUIContent("ab", "Lowercase"), new GUIContent("AB", "Uppercase"),
            new GUIContent("SC", "Small Caps")
        };
        static readonly string[] TextStyleFields =
        {
            nameof(TextStateSettings.bold), nameof(TextStateSettings.italic),
            nameof(TextStateSettings.underline), nameof(TextStateSettings.strikethrough)
        };
        static readonly string[] TextCaseFields =
        {
            nameof(TextStateSettings.lowercase), nameof(TextStateSettings.uppercase),
            nameof(TextStateSettings.smallcaps)
        };

        /// <summary>
        /// The settings one label takes in one state, drawn inside that label's module. `block` is a
        /// TextStateSettings, and `defaults` carries the label's OWN values, which un-overridden rows
        /// are reset to. On the Normal tab the whole set is drawn disabled: Normal is the label's own
        /// look, so the rows show exactly what the label itself holds.
        /// </summary>
        internal static bool DrawTextLabelSettings(SerializedProperty block, TextStateSettings defaults,
            bool interactive)
        {
            if (block == null) return false;
            s_markers = name => TextSettingChanged(block, name);
            try { return DrawTextLabelSettingsBody(block, defaults, interactive); }
            finally { s_markers = null; }
        }

        // The row's own checkbox is the override test, as everywhere else in the inspector. Any of the
        // seven font style values maps to the one flag its row shares.
        static bool TextSettingChanged(SerializedProperty block, string name)
        {
            SerializedProperty ov = block.FindPropertyRelative(TextOverrideName(name));
            return ov != null && (ov.boolValue || ov.hasMultipleDifferentValues);
        }

        // row value -> the flag that says the state overrides it. The font style row is seven values
        // behind one flag: they are one setting as far as authoring goes.
        static readonly (string value, string flag)[] TextRowOverrides =
        {
            (nameof(TextStateSettings.tint), nameof(TextStateSettings.tintOverride)),
            (null, nameof(TextStateSettings.fontStyleOverride)),
            (nameof(TextStateSettings.spacing), nameof(TextStateSettings.spacingOverride)),
            (nameof(TextStateSettings.offset), nameof(TextStateSettings.offsetOverride)),
            (nameof(TextStateSettings.rotation), nameof(TextStateSettings.rotationOverride)),
            (nameof(TextStateSettings.scale), nameof(TextStateSettings.scaleOverride))
        };

        static bool DrawTextLabelSettingsBody(SerializedProperty block, TextStateSettings defaults,
            bool interactive)
        {
            Func<string, SerializedProperty> find = block.FindPropertyRelative;
            // Normal has no checkboxes: it is the label's own look and there is nothing to override.
            Func<string, SerializedProperty> findOverride = interactive
                ? name => find(TextOverrideName(name))
                : (Func<string, SerializedProperty>)null;

            // Unticking a row puts it straight back to the label's own value, so the row always shows
            // what the label will actually look like and nothing stale hides behind a cleared checkbox.
            if (interactive) ResetUnoverriddenTextRows(block, defaults);

            EditorGUI.indentLevel++;
            EditorGUI.BeginChangeCheck();
            using (new EditorGUI.DisabledScope(!interactive))
            {
                DrawField(find, findOverride, null, nameof(TextStateSettings.tint), TextColorLabel);
                DrawFontStyleRow(find, findOverride?.Invoke(nameof(TextStateSettings.bold)));
                DrawDeltaRow(find, nameof(TextStateSettings.spacing), TextSpacingLabel, SpacingSubLabels,
                    findOverride);
                // moved, turned and resized on top of the Rect Transform, like the shape's own
                // Transform module - so these three stay relative while everything above is absolute
                DrawField(find, findOverride, null, nameof(TextStateSettings.offset), TextOffsetLabel);
                DrawField(find, findOverride, null, nameof(TextStateSettings.rotation), TextRotationLabel);
                DrawField(find, findOverride, null, nameof(TextStateSettings.scale), TextScaleLabel);
            }
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.indentLevel--;
            return changed;
        }

        // Any of the font style values maps to the one flag the whole row shares.
        static string TextOverrideName(string value)
        {
            foreach ((string v, string flag) in TextRowOverrides)
                if (v == value) return flag;
            return nameof(TextStateSettings.fontStyleOverride);
        }

        static void ResetUnoverriddenTextRows(SerializedProperty block, TextStateSettings d)
        {
            if (d == null) return;
            foreach ((string value, string flag) in TextRowOverrides)
            {
                SerializedProperty ov = block.FindPropertyRelative(flag);
                if (ov == null || ov.boolValue || ov.hasMultipleDifferentValues) continue;

                switch (flag)
                {
                    case nameof(TextStateSettings.tintOverride):
                        block.FindPropertyRelative(value).colorValue = d.tint;
                        break;
                    case nameof(TextStateSettings.fontStyleOverride):
                        SetBool(block, nameof(TextStateSettings.bold), d.bold);
                        SetBool(block, nameof(TextStateSettings.italic), d.italic);
                        SetBool(block, nameof(TextStateSettings.underline), d.underline);
                        SetBool(block, nameof(TextStateSettings.strikethrough), d.strikethrough);
                        SetBool(block, nameof(TextStateSettings.lowercase), d.lowercase);
                        SetBool(block, nameof(TextStateSettings.uppercase), d.uppercase);
                        SetBool(block, nameof(TextStateSettings.smallcaps), d.smallcaps);
                        break;
                    case nameof(TextStateSettings.spacingOverride):
                        block.FindPropertyRelative(value).vector4Value = d.spacing;
                        break;
                    // These three are changes on top of the Rect Transform, so at the bottom of the
                    // chain their default is "no change" - but the caller may have layered an
                    // inherited value onto it (an On state following On/Normal), and THAT is what an
                    // un-overridden row has to show. Reading the neutral value straight off the
                    // Rect Transform instead is what made these three lie on the On-state tabs.
                    case nameof(TextStateSettings.offsetOverride):
                        block.FindPropertyRelative(value).vector2Value = d.offset;
                        break;
                    case nameof(TextStateSettings.rotationOverride):
                        block.FindPropertyRelative(value).floatValue = d.rotation;
                        break;
                    case nameof(TextStateSettings.scaleOverride):
                        block.FindPropertyRelative(value).vector2Value = d.scale;
                        break;
                }
            }
        }

        static void SetBool(SerializedProperty block, string name, bool value)
        {
            SerializedProperty p = block.FindPropertyRelative(name);
            if (p != null) p.boolValue = value;
        }

        /// <summary>
        /// The font style row: the four style buttons and the three case buttons as two connected
        /// strips on one line, exactly the row TextMeshPro's own inspector draws. Ticking the row's
        /// checkbox hands the whole style to the state; the buttons then say what it is.
        /// </summary>
        static void DrawFontStyleRow(Func<string, SerializedProperty> find, SerializedProperty ov)
        {
            Rect full = EditorGUILayout.GetControlRect();
            int prevIndent = EditorGUI.indentLevel;
            Rect row = TextRowRect(full, ov, out float labelWidth);

            bool marker;
            // the label greys out with the buttons, like the label of any un-overridden field
            using (new EditorGUI.DisabledScope(ov != null && !ov.boolValue))
            {
                EditorGUI.LabelField(new Rect(row.x, row.y, labelWidth, row.height), TextStyleLabel);
                float x = row.x + labelWidth;
                marker = DrawStyleButtons(find, ref x, row, TextStyleFields, TextStyleButtons, false);
                x += 10f; // the cases are their own setting, so they read as their own group
                marker |= DrawStyleButtons(find, ref x, row, TextCaseFields, TextCaseButtons, true);
            }

            EditorGUI.indentLevel = prevIndent;
            DrawMarkerBars(full, marker);
        }

        /// <summary>
        /// Sets a hand-drawn row up the way DrawField lays one out: indent applied, the override
        /// checkbox in its slot (null = no checkbox, the Normal tab), indent level cleared, and the
        /// label width the caller must use for its own prefix label.
        /// </summary>
        /// <remarks>
        /// The label width has to match whichever of DrawField's two paths this row sits next to, and
        /// they differ. With a checkbox DrawField hands PropertyField an already-indented rect and
        /// clears the indent level, so the full label width applies and the value column lands at
        /// `full.x + indent + 18 + labelWidth`. Without one it hands over the raw rect and lets Unity
        /// apply the indent, which cancels out of the label width, so the column lands at
        /// `full.x + labelWidth` and this row must take the indent off itself.
        /// Do NOT subtract the checkbox as well: that pulls the buttons and the spacing fields left
        /// of every field DrawField drew right above them.
        /// </remarks>
        static Rect TextRowRect(Rect full, SerializedProperty ov, out float labelWidth)
        {
            Rect row = EditorGUI.IndentedRect(full);
            float indent = row.x - full.x;
            EditorGUI.indentLevel = 0;

            if (ov == null)
            {
                labelWidth = Mathf.Max(0f, EditorGUIUtility.labelWidth - indent);
                return row;
            }

            labelWidth = EditorGUIUtility.labelWidth;
            DrawOverrideToggle(new Rect(row.x, row.y, 16f, row.height), ov);
            return new Rect(row.x + 18f, row.y, row.width - 18f, row.height);
        }

        /// <param name="exclusive">
        /// The three cases are exclusive bits of one TMP field, so switching one on clears the others
        /// - the same as TextMeshPro's own inspector.
        /// </param>
        static bool DrawStyleButtons(Func<string, SerializedProperty> find, ref float x, Rect row,
            string[] names, GUIContent[] buttons, bool exclusive)
        {
            const float buttonWidth = 26f;
            bool marker = false;

            for (int i = 0; i < names.Length; i++)
            {
                SerializedProperty prop = find(names[i]);
                if (prop == null) continue;

                var buttonRect = new Rect(x, row.y, buttonWidth, row.height);

                EditorGUI.BeginChangeCheck();
                EditorGUI.showMixedValue = prop.hasMultipleDifferentValues;
                // grouped like TextMeshPro's own row: one connected strip of buttons per group
                GUIStyle style = names.Length == 1 ? EditorStyles.miniButton
                    : i == 0 ? EditorStyles.miniButtonLeft
                    : i == names.Length - 1 ? EditorStyles.miniButtonRight
                    : EditorStyles.miniButtonMid;
                bool on = GUI.Toggle(buttonRect, prop.boolValue, buttons[i], style);
                EditorGUI.showMixedValue = false;
                if (EditorGUI.EndChangeCheck())
                {
                    prop.boolValue = on;
                    if (exclusive && on)
                        for (int j = 0; j < names.Length; j++)
                            if (j != i) find(names[j]).boolValue = false;
                }

                x += buttonWidth;
                marker |= Marker(names[i]);
            }
            return marker;
        }

        /// <summary>
        /// One Vector4 drawn as four small fields with their own sub-labels, the way TextMeshPro draws
        /// its own spacing row.
        /// </summary>
        static void DrawDeltaRow(Func<string, SerializedProperty> find, string name,
            GUIContent label, GUIContent[] subLabels, Func<string, SerializedProperty> findOverride = null)
        {
            SerializedProperty prop = find(name);
            if (prop == null) return;

            Rect full = EditorGUILayout.GetControlRect();
            SerializedProperty ov = findOverride?.Invoke(name);
            int prevIndent = EditorGUI.indentLevel;
            Rect row = TextRowRect(full, ov, out float labelWidth);
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            // MultiFloatField draws its own prefix label, so it has to measure against the same width
            // the hand-drawn rows use
            EditorGUIUtility.labelWidth = labelWidth;

            Vector4 v = prop.vector4Value;
            s_deltaScratch[0] = v.x; s_deltaScratch[1] = v.y;
            s_deltaScratch[2] = v.z; s_deltaScratch[3] = v.w;

            try
            {
                EditorGUI.BeginChangeCheck();
                EditorGUI.showMixedValue = prop.hasMultipleDifferentValues;
                using (new EditorGUI.DisabledScope(ov != null && !ov.boolValue))
                    EditorGUI.MultiFloatField(row, label, subLabels, s_deltaScratch);
                EditorGUI.showMixedValue = false;
                if (EditorGUI.EndChangeCheck())
                    prop.vector4Value = new Vector4(s_deltaScratch[0], s_deltaScratch[1],
                        s_deltaScratch[2], s_deltaScratch[3]);
            }
            finally
            {
                // both are global: leaving either changed would move every field drawn after this one
                EditorGUIUtility.labelWidth = prevLabelWidth;
                EditorGUI.indentLevel = prevIndent;
            }
            DrawMarkerBars(full, Marker(name));
        }

        static readonly float[] s_deltaScratch = new float[4];

        /// <summary>
        /// Skew module. Like the Shape module it varies with a mode enum, so it gets its own drawer
        /// rather than a flat DrawSection field list: the second angle only exists in Custom, and the
        /// angle labels name the actual edges, which depend on the axis.
        /// </summary>
        static void DrawSkewModule(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase)
        {
            bool headerMarker = Aggregate(nameof(UIShape.skew), nameof(UIShape.skewAngle),
                nameof(UIShape.skewAxis), nameof(UIShape.skewMode), nameof(UIShape.skewAngle2),
                nameof(UIShape.skewCorrection));

            if (!DrawHeader("Skew", ref s_moduleExpanded[MSkew], find(nameof(UIShape.skew)), headerMarker)) return;

            bool knownMode = TryResolveEnum(find, findOverride, findBase,
                nameof(UIShape.skewMode), out int modeValue);
            bool custom = knownMode && (SkewMode)modeValue == SkewMode.Custom;
            bool horizontal = !TryResolveEnum(find, findOverride, findBase,
                                  nameof(UIShape.skewAxis), out int axisValue)
                              || (SkewAxis)axisValue == SkewAxis.Horizontal;

            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(!SectionContentVisible(find, nameof(UIShape.skew))))
            {
                DrawField(find, findOverride, findBase, nameof(UIShape.skewAxis), null, "Skew");
                DrawField(find, findOverride, findBase, nameof(UIShape.skewMode), null, "Skew");

                // In Custom the two sliders drive specific edges, so name them; otherwise the one
                // angle drives the whole shape and a plain "Angle" reads better.
                DrawField(find, findOverride, findBase, nameof(UIShape.skewAngle),
                    custom ? new GUIContent(horizontal ? "Left Angle" : "Bottom Angle",
                        "Angle of the " + (horizontal ? "left" : "bottom") + " edge, in degrees.") : null,
                    "Skew");
                if (FieldApplies(nameof(UIShape.skewAngle2), find, findOverride, findBase))
                    DrawField(find, findOverride, findBase, nameof(UIShape.skewAngle2),
                        new GUIContent(horizontal ? "Right Angle" : "Top Angle",
                            "Angle of the " + (horizontal ? "right" : "top") + " edge, in degrees."));

                if (!custom && knownMode && (SkewMode)modeValue == SkewMode.Mirrored)
                    EditorGUILayout.LabelField(
                        "The opposite edge takes the negative angle (a trapezoid).", EditorStyles.miniLabel);

                // Selects a shader variant rather than a value, so it sits below the geometry fields.
                DrawField(find, findOverride, findBase, nameof(UIShape.skewCorrection),
                    new GUIContent("Even Effect Width",
                        "Keep outlines, shadows and glows an even thickness all the way around the " +
                        "slanted shape. Costs noticeably more to draw. Off, the effects slant with " +
                        "the shape, the way italic text slants its own strokes."), "Skew");
            }
            EditorGUI.indentLevel--;
        }

        /// <summary>
        /// Texture module: an optional sprite drawn on top of the shape, blended independently of Fill
        /// (its own enable, blend mode, opacity and tint color/gradient). Like Skew it needs a
        /// conditional field (the PPU multiplier only makes sense for Constant Size), so it gets its own
        /// drawer instead of the flat DrawSection field list.
        /// </summary>
        static void DrawTextureModule(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase)
        {
            string[] fieldNames =
            {
                nameof(UIShape.textureSprite), nameof(UIShape.textureFit),
                nameof(UIShape.texturePixelsPerUnitMultiplier), nameof(UIShape.textureFillCenter),
                nameof(UIShape.textureGradient),
                nameof(UIShape.textureColor), nameof(UIShape.textureColor2),
                nameof(UIShape.textureGradientAngle), nameof(UIShape.textureGrayscale),
                nameof(UIShape.textureBlendMode), nameof(UIShape.textureOpacity)
            };

            bool headerMarker = Marker(nameof(UIShape.texture)) || Aggregate(fieldNames);

            if (!DrawHeader("Texture", ref s_moduleExpanded[MTexture], find(nameof(UIShape.texture)),
                    headerMarker))
                return;

            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(!SectionContentVisible(find, nameof(UIShape.texture))))
            {
                DrawField(find, findOverride, findBase, nameof(UIShape.textureSprite),
                    new GUIContent("Sprite",
                        "The sprite to draw. With none assigned the module draws a plain white shape."));
                DrawField(find, findOverride, findBase, nameof(UIShape.textureFit),
                    new GUIContent("Fit",
                        "How the sprite fits when its aspect doesn't match the shape. The sprite " +
                        "never slants, even when the shape does."));

                TextureFit fit = TryResolveEnum(find, findOverride, findBase, nameof(UIShape.textureFit),
                    out int fitValue) ? (TextureFit)fitValue : TextureFit.Stretch;
                // The multiplier sizes Constant Size's tile and Sliced's borders, and means nothing
                // to the three fits that scale the whole sprite to the rect. FieldApplies holds that
                // rule for both rows; the resolved fit only picks the wording and the hints.
                if (FieldApplies(nameof(UIShape.texturePixelsPerUnitMultiplier), find, findOverride, findBase))
                    DrawField(find, findOverride, findBase, nameof(UIShape.texturePixelsPerUnitMultiplier),
                        new GUIContent("Pixels Per Unit Multiplier",
                            fit == TextureFit.Sliced
                                ? "Higher values make each border thinner."
                                : "Higher values make each tile smaller."));

                if (fit == TextureFit.ConstantSize) DrawConstantSizeHint(find);
                if (FieldApplies(nameof(UIShape.textureFillCenter), find, findOverride, findBase))
                    DrawField(find, findOverride, findBase, nameof(UIShape.textureFillCenter),
                        new GUIContent("Fill Center",
                            "Draws the sprite's stretched middle. Turn it off for an empty frame."));
                if (fit == TextureFit.Sliced) DrawSlicedHint(find);

                // drawn above the tint because that's the order the shader applies them: strip the
                // color first, then multiply the tint over what's left
                DrawField(find, findOverride, findBase, nameof(UIShape.textureGrayscale),
                    new GUIContent("Grayscale",
                        "Drops the sprite's own colors before tinting. On its own it greys the " +
                        "image, with a tint it recolors it (brown gives sepia)."));

                // tint: multiplies the sampled texture (white = untouched), same two-color gradient
                // controls every other colored module gets
                DrawColorGroup(find, findOverride, findBase, TextureTintGroup);

                DrawField(find, findOverride, findBase, nameof(UIShape.textureBlendMode),
                    new GUIContent("Blend Mode", "How this effect combines with what is behind it."));
                DrawField(find, findOverride, findBase, nameof(UIShape.textureOpacity),
                    new GUIContent("Opacity", "Fades this effect out. 1 is fully visible."));

                DrawTextureFollow(find, findOverride, fit);
            }
            EditorGUI.indentLevel--;
        }

        // Following is shape-global, like Progress, so it is drawn on the component only and never
        // on a state tab (findOverride == null is the component pass). Hidden wherever the runtime
        // refuses it, so the two never disagree: Constant Size tiles the sprite, so there is no one
        // outline to follow, and a slanted shape clips the picture in a way a traced quad cannot be
        // told about (see UIShape.FollowsTexture).
        static void DrawTextureFollow(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, TextureFit fit)
        {
            if (findOverride != null || fit == TextureFit.ConstantSize) return;
            SerializedProperty sprite = find(nameof(UIShape.textureSprite));
            if (sprite == null || sprite.objectReferenceValue == null) return;
            SerializedProperty skew = find(nameof(UIShape.skew));
            if (skew != null && skew.boolValue && !skew.hasMultipleDifferentValues) return;

            SerializedProperty follow = find(nameof(UIShape.textureFollow));
            EditorGUILayout.Space(2f);
            EditorGUILayout.PropertyField(follow, new GUIContent("Use Texture Outline for Effects",
                "Outline, shadows, glow and bevel trace the sprite's own shape instead of the " +
                "rectangle. Needs a sprite with a see-through background."));
            if (!follow.boolValue && !follow.hasMultipleDifferentValues) return;

            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(find(nameof(UIShape.textureFollowTargets)),
                new GUIContent("Targets",
                    "Which effects follow the picture. Unticked effects keep the shape's outline."));

            // The tick is turned on for you the first time you assign a see-through sprite to a
            // shape with no Fill. Switching Fill back on afterwards is a real choice, so say what
            // it looks like rather than undoing a value the user can see.
            SerializedProperty fill = find(nameof(UIShape.fill));
            if (fill != null && fill.boolValue && !fill.hasMultipleDifferentValues)
            {
                EditorGUILayout.HelpBox(
                    "Fill is on, so the effects follow the picture on top of a filled rectangle.",
                    MessageType.Info);
                if (GUILayout.Button("Follow the shape instead")) follow.boolValue = false;
            }
            EditorGUI.indentLevel--;
        }

        /// <summary>
        /// Does the inspector draw this field on this state's tab, with its module expanded? The one
        /// place that says when a mode hides a row: the drawers ask before they draw a conditional
        /// row, and the markers ask before they count an override, so a hidden setting can never
        /// leave a module header or a state tab marked. A field with no rule always applies, and so
        /// does one whose mode is mixed across the selection, which draws every row.
        /// </summary>
        internal static bool FieldApplies(string name, Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase)
        {
            if (find == null) return true;

            bool Mode(string modeName, out int value)
                => TryResolveEnum(find, findOverride, findBase, modeName, out value);

            bool NotSharp() => !Mode(nameof(UIShape.cornerStyle), out int style)
                               || (CornerStyle)style != CornerStyle.Sharp;

            switch (name)
            {
                // Shape: Sharp is a plain rectangle and drops the whole border group, squareness
                // belongs to the squircle alone, and the border mode picks which radii rows follow.
                case nameof(UIShape.cornerSquareness):
                    return !Mode(nameof(UIShape.cornerStyle), out int squircle)
                           || (CornerStyle)squircle == CornerStyle.Squircle;
                case nameof(UIShape.borderMode):
                    return NotSharp();
                case nameof(UIShape.cornerRadius):
                    return NotSharp() && (!Mode(nameof(UIShape.borderMode), out int uniform)
                                          || (BorderMode)uniform == BorderMode.Uniform);
                case nameof(UIShape.cornerRadiusTopLeft):
                case nameof(UIShape.cornerRadiusTopRight):
                case nameof(UIShape.cornerRadiusBottomRight):
                case nameof(UIShape.cornerRadiusBottomLeft):
                    return NotSharp() && (!Mode(nameof(UIShape.borderMode), out int free)
                                          || (BorderMode)free == BorderMode.Free);

                // Skew: only Custom gives the two edges angles of their own.
                case nameof(UIShape.skewAngle2):
                    return !Mode(nameof(UIShape.skewMode), out int skew)
                           || (SkewMode)skew == SkewMode.Custom;

                // Texture: the multiplier sizes Constant Size's tile and Sliced's borders, and the
                // center switch belongs to Sliced.
                case nameof(UIShape.texturePixelsPerUnitMultiplier):
                    if (!Mode(nameof(UIShape.textureFit), out int ppu)) return true;
                    return (TextureFit)ppu == TextureFit.ConstantSize
                           || (TextureFit)ppu == TextureFit.Sliced;
                case nameof(UIShape.textureFillCenter):
                    return !Mode(nameof(UIShape.textureFit), out int sliced)
                           || (TextureFit)sliced == TextureFit.Sliced;

                // Background Blur: the filter picks a mip level, and the Built-in GrabPass has none.
                case nameof(UIShape.backgroundBlurFilter):
                    return UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;
            }

            // colored modules: the group's own mode decides which of its rows are drawn
            foreach (ColorGroup group in ColorGroups)
            {
                if (!group.Owns(name)) continue;
                if (!Mode(group.mode, out int value)) return true;
                return group.Shows(name, (GradientMode)value);
            }
            return true;
        }

        // The enum a conditional row's visibility depends on: the state's own value where it
        // overrides the field, and the base (Normal) value where it does not, which is the value
        // DrawField shows there. Returns false when no single value can drive the layout.
        static bool TryResolveEnum(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase,
            string name, out int value)
        {
            value = 0;
            SerializedProperty prop = find(name);
            if (prop == null) return false; // source doesn't have this field

            SerializedProperty ov = findOverride?.Invoke(name);
            if (ov != null)
            {
                if (ov.hasMultipleDifferentValues) return false;
                if (!ov.boolValue)
                {
                    SerializedProperty baseProp = findBase?.Invoke(name);
                    if (baseProp != null) prop = baseProp;
                }
            }

            if (prop.hasMultipleDifferentValues) return false;
            value = prop.enumValueIndex;
            return true;
        }

        // Constant Size tiles the raw texture via Repeat wrap - an atlas-packed sprite or a non-Repeat
        // texture would tile the wrong region / clamp at the seam, so warn rather than fail silently.
        static void DrawConstantSizeHint(Func<string, SerializedProperty> find)
        {
            SerializedProperty spriteProp = find(nameof(UIShape.textureSprite));
            if (spriteProp == null || spriteProp.hasMultipleDifferentValues) return;
            var sprite = spriteProp.objectReferenceValue as Sprite;
            if (sprite == null) return;

            bool packed = sprite.packed;
            bool nonRepeat = sprite.texture != null && sprite.texture.wrapMode != TextureWrapMode.Repeat;
            if (!packed && !nonRepeat) return;

            string reason = packed && nonRepeat
                ? "it is atlas-packed and its texture's Wrap Mode isn't Repeat"
                : packed ? "it is atlas-packed" : "its texture's Wrap Mode isn't Repeat";
            EditorGUILayout.HelpBox(
                $"Constant Size tiles the sprite's raw texture, but {reason}. Use a non-atlas sprite " +
                "with Wrap Mode set to Repeat for seamless tiling.", MessageType.Warning);
        }

        // Sliced reads the sprite's own Border, which the importer leaves at zero, so say where to
        // set it rather than let the fit look broken.
        static void DrawSlicedHint(Func<string, SerializedProperty> find)
        {
            SerializedProperty spriteProp = find(nameof(UIShape.textureSprite));
            if (spriteProp == null || spriteProp.hasMultipleDifferentValues) return;
            var sprite = spriteProp.objectReferenceValue as Sprite;
            if (sprite == null) return;

            Vector4 b = sprite.border;
            if (b.x > 0f || b.y > 0f || b.z > 0f || b.w > 0f) return;
            EditorGUILayout.HelpBox(
                "This sprite has no Border, so Sliced draws it the same as Stretch. Select the " +
                "sprite, open the Sprite Editor and drag the green border handles in.",
                MessageType.Info);
        }

        // the Shape module: border mode + the radii the mode uses + corner style. No enable checkbox.
        /// <summary>
        /// How this state is faded into, from whichever state the shape was in. Drawn only for a
        /// shape with a Selectable, and it has no enable checkbox: every state change runs a
        /// transition, even an instant one.
        /// </summary>
        /// <param name="extra">
        /// Drawn under the three fields. The editor puts the transition player there, which needs to
        /// know about state slots and the preview channel.
        /// </param>
        static void DrawTransitionModule(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase,
            Action extra)
        {
            bool headerMarker = Aggregate(nameof(UIShape.transitionDuration),
                nameof(UIShape.easingMethod), nameof(UIShape.easingStrength));

            if (!DrawHeader("Transition", ref s_moduleExpanded[MTransition], null, headerMarker,
                    icon: TransitionIcon)) return;

            // The curve is drawn from what this state actually uses, which is its own value only where
            // it overrides one - the same choice DrawField makes about which property to show.
            SerializedProperty Effective(string name)
            {
                SerializedProperty ov = findOverride?.Invoke(name);
                if (ov != null && !ov.boolValue) return findBase?.Invoke(name) ?? find(name);
                return find(name);
            }

            EditorGUI.indentLevel++;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope())
                {
                    // "Transition Duration" reads as just "Duration" under this module's own header
                    DrawField(find, findOverride, findBase, nameof(UIShape.transitionDuration),
                        null, "Transition");
                    DrawField(find, findOverride, findBase, nameof(UIShape.easingMethod));
                    DrawField(find, findOverride, findBase, nameof(UIShape.easingStrength));
                }

                SerializedProperty duration = Effective(nameof(UIShape.transitionDuration));
                SerializedProperty method = Effective(nameof(UIShape.easingMethod));
                SerializedProperty strength = Effective(nameof(UIShape.easingStrength));
                Rect box = GUILayoutUtility.GetRect(UIShapeEasingPreview.Size, UIShapeEasingPreview.Size,
                    GUILayout.Width(UIShapeEasingPreview.Size), GUILayout.Height(UIShapeEasingPreview.Size));
                bool mixed = duration.hasMultipleDifferentValues || method.hasMultipleDifferentValues
                             || strength.hasMultipleDifferentValues;
                UIShapeEasingPreview.Draw(box, (EasingMethod)method.intValue, strength.intValue,
                    duration.floatValue, mixed);
            }

            if (extra != null)
            {
                // the player is a boxed row, so it needs a gap of its own to clear the fields above
                EditorGUILayout.Space(5f);
                extra();
            }

            EditorGUI.indentLevel--;
            // A layout group carries no bottom margin, unlike the control rows every other module
            // ends with, so without this the last row sits against the next module's header.
            EditorGUILayout.Space(EditorGUIUtility.standardVerticalSpacing);
        }

        /// <summary>
        /// Where the shape sits in this state, as a change from what the Rect Transform holds. Drawn
        /// only for a shape with a Selectable, and read-only on the Normal tab: Normal IS the Rect
        /// Transform, so there is nothing to change there - the tooltips say so.
        /// </summary>
        static void DrawTransformModule(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase)
        {
            bool headerMarker = Aggregate(nameof(UIShape.transformOffset),
                nameof(UIShape.transformSize), nameof(UIShape.transformRotation),
                nameof(UIShape.transformScale));

            if (!DrawHeader("Transform", ref s_moduleExpanded[MTransform], null, headerMarker,
                    icon: TransformIcon)) return;

            bool normalTab = findOverride == null;
            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(normalTab))
            {
                DrawField(find, findOverride, findBase, nameof(UIShape.transformOffset),
                    normalTab ? NormalOffsetLabel : null, "Transform");
                DrawField(find, findOverride, findBase, nameof(UIShape.transformSize),
                    normalTab ? NormalSizeLabel : null, "Transform", SizeSubLabels);
                DrawField(find, findOverride, findBase, nameof(UIShape.transformScale),
                    normalTab ? NormalScaleLabel : null, "Transform");
                DrawField(find, findOverride, findBase, nameof(UIShape.transformRotation),
                    normalTab ? NormalRotationLabel : null, "Transform");
            }
            EditorGUI.indentLevel--;
        }

        static void DrawShapeModule(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase)
        {
            bool headerMarker = Aggregate(nameof(UIShape.borderMode), nameof(UIShape.cornerRadius),
                nameof(UIShape.cornerRadiusTopLeft), nameof(UIShape.cornerRadiusTopRight),
                nameof(UIShape.cornerRadiusBottomRight), nameof(UIShape.cornerRadiusBottomLeft),
                nameof(UIShape.cornerStyle), nameof(UIShape.cornerSquareness));

            if (!DrawHeader("Shape", ref s_moduleExpanded[MShape], null, headerMarker,
                    icon: ShapeIcon)) return;

            EditorGUI.indentLevel++;
            // corner style first: Sharp (a plain rectangle) ignores the radii, and each border mode
            // uses its own set of them. FieldApplies holds both rules, so the markers agree.
            DrawField(find, findOverride, findBase, nameof(UIShape.cornerStyle));

            bool Shows(string n) => FieldApplies(n, find, findOverride, findBase);

            if (Shows(nameof(UIShape.cornerSquareness)))
                DrawField(find, findOverride, findBase, nameof(UIShape.cornerSquareness), null, "Corner");
            if (Shows(nameof(UIShape.borderMode)))
            {
                DrawField(find, findOverride, findBase, nameof(UIShape.borderMode));
                // Round draws no radius row at all, so say what it does with the radius instead
                if (TryResolveEnum(find, findOverride, findBase, nameof(UIShape.borderMode),
                        out int borderValue) && (BorderMode)borderValue == BorderMode.Round)
                    EditorGUILayout.LabelField(
                        "Radius auto-sizes to half the short side (circle / pill).", EditorStyles.miniLabel);
            }
            if (Shows(nameof(UIShape.cornerRadius)))
                DrawField(find, findOverride, findBase, nameof(UIShape.cornerRadius));
            // "Corner Radius" is already the group's subject here, so each row just names its corner
            foreach (string corner in FreeCornerRadii)
                if (Shows(corner))
                    DrawField(find, findOverride, findBase, corner, null, "Corner Radius");
            EditorGUI.indentLevel--;
        }

        // the pipeline-specific hint plus, only where the blur actually renders, the performance note
        static void DrawBackgroundBlurHints(Func<string, SerializedProperty> find)
        {
            EditorGUI.indentLevel++;
            // the cost note is meaningless where the effect stays hidden (URP without the renderer
            // feature, or an unsupported pipeline) and would compete with the setup warning there
            if (DrawBackgroundBlurPipelineHint(find))
                EditorGUILayout.HelpBox(
                    "Background Blur is BY FAR the heaviest effect - it can cost more GPU time than " +
                    "every other effect combined, especially on mobile. Use it on a few panels (menus, " +
                    "dialogs), never on long lists or permanent HUD elements. Quality (above) trades " +
                    "smoothness for speed; on URP, also set Capture Resolution to Half or Quarter on " +
                    "the UI Shapes renderer feature.", MessageType.Info);
            EditorGUI.indentLevel--;
        }

        // Built-in and HDRP need no setup; URP needs the renderer feature; other SRPs are unsupported.
        // Returns true when the blur renders on this setup.
        static bool DrawBackgroundBlurPipelineHint(Func<string, SerializedProperty> find)
        {
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null)
            {
                EditorGUILayout.HelpBox(
                    "Built-in pipeline: blurs the 3D world AND the UI behind the panel (same-canvas " +
                    "elements included).", MessageType.None);
                return true;
            }
#if UISHAPES_URP
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline
                is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)
            {
                if (!UIShapesBackgroundBlurFeature.CaptureActive)
                {
                    // the trailing newline reserves the line the Fix button is drawn on, so the
                    // button sits inside the help box instead of below it
                    EditorGUILayout.HelpBox(
                        "Background Blur needs a one-time URP setup:\n" +
                        "Select your URP Renderer asset (listed under your active URP Asset's " +
                        "Renderer List) and add the Renderer Feature " +
                        "\"UI Shapes Background Blur Feature\". See the manual for details.\n" +
                        "Or press Fix and UI Shapes does it for you.\n",
                        MessageType.Warning);
                    Rect box = GUILayoutUtility.GetLastRect();
                    var fix = new Rect(box.xMax - 64f, box.yMax - 21f, 60f, 18f);
                    if (GUI.Button(fix, "Fix"))
                    {
                        UIShapesBackgroundBlurSetup.AddFeatureToDefaultRenderer();
                        // CaptureActive only turns on once a camera has rendered with the feature
                        SceneView.RepaintAll();
                    }
                    return false;
                }
                EditorGUILayout.HelpBox(
                    "URP blurs the camera background only, not UI on the same canvas (that is a " +
                    "Built-in-only capability).", MessageType.None);
                return true;
            }
#endif
#if UISHAPES_HDRP
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline
                is UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset)
            {
                EditorGUILayout.HelpBox(
                    "HDRP blurs the camera background only, not UI on the same canvas (that is a " +
                    "Built-in-only capability). Setup is automatic.", MessageType.None);
                return true;
            }
#endif
            EditorGUILayout.HelpBox(
                "Background Blur renders on the Built-in pipeline, URP (with the UI Shapes " +
                "renderer feature) and HDRP. It stays hidden on this render pipeline.",
                MessageType.Info);
            return false;
        }

        static void DrawSection(string title, int moduleIndex, Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase,
            string toggleName, ColorGroup colorGroup, params string[] fieldNames)
        {
            bool headerMarker = Marker(toggleName)
                || (colorGroup != null && Aggregate(colorGroup.mode, colorGroup.color,
                    colorGroup.color2, colorGroup.angle, colorGroup.gradient))
                || Aggregate(fieldNames);

            if (!DrawHeader(title, ref s_moduleExpanded[moduleIndex], find(toggleName), headerMarker)) return;

            // when the effect is disabled the parameters stay visible but read-only
            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(!SectionContentVisible(find, toggleName)))
            {
                if (colorGroup != null) DrawColorGroup(find, findOverride, findBase, colorGroup);
                // the module's own name is dropped from each label - the header above already says it
                foreach (string fieldName in fieldNames)
                    if (FieldApplies(fieldName, find, findOverride, findBase))
                        DrawField(find, findOverride, findBase, fieldName, null, title);
            }
            EditorGUI.indentLevel--;
        }

        /// <summary>
        /// Module header with an icon in place of the enable checkbox, for the Text Transitions
        /// labels: they have no enable (a state drives a label as soon as one of its settings is
        /// changed), and the icon says at a glance that the module is a text label. The icon is
        /// drawn in its own colours, unlike the white module icons this class supplies.
        /// </summary>
        internal static bool ModuleHeader(string title, ref bool expanded, Texture icon, bool marker = false)
        {
            bool unused = false;
            return DrawHeaderCore(title, ref expanded, false, ref unused, false, marker, null,
                out bool _, icon, tintIcon: false);
        }

        // ParticleSystem-style module header: a title bar with an optional leading enable checkbox
        // (enableProp == null draws no checkbox, e.g. Shape). Clicking the bar toggles the foldout.
        // A non-null `warning` adds the console warning icon, carrying the text as its tooltip.
        // Returns the (possibly toggled) expanded state. Also the entry point for component-level
        // modules the editor draws itself (e.g. Progress), which keep their own expanded flag.
        internal static bool DrawHeader(string title, ref bool expanded, SerializedProperty enableProp,
            bool marker = false, string warning = null, Texture icon = null)
        {
            bool has = enableProp != null;
            bool value = has && enableProp.boolValue;
            bool result = DrawHeaderCore(title, ref expanded, has, ref value,
                has && enableProp.hasMultipleDifferentValues, marker, warning, out bool changed, icon);
            if (changed) enableProp.boolValue = value;
            return result;
        }

        static bool DrawHeaderCore(string title, ref bool expanded, bool hasToggle, ref bool enableValue,
            bool enableMixed, bool marker, string warning, out bool enabledChanged, Texture icon = null,
            bool tintIcon = true)
        {
            enabledChanged = false;
            Rect rect = GUILayoutUtility.GetRect(16f, HeaderStyle.fixedHeight, HeaderStyle);

            GUI.Box(rect, title, HeaderStyle);

            // takes the checkbox's slot on a module that has no enable of its own
            if (icon != null)
            {
                Color before = GUI.color;
                Color tint = tintIcon ? before * ModuleIconColor : before;
                if (!GUI.enabled) tint.a *= 0.5f;   // fade with the greyed title of a read-only module
                GUI.color = tint;
                GUI.DrawTexture(new Rect(rect.x + 4f, rect.y + 3f, 16f, 16f), icon,
                    ScaleMode.ScaleToFit);
                GUI.color = before;
            }
            DrawMarkerBars(rect, marker); // aggregate override bar at the header's left edge

            // The warning takes the left slot only while nothing else holds it, so it reads at a
            // glance and stays visible while the module is collapsed. With a checkbox or a module
            // icon there it moves to the right edge, rather than drawing on top of either.
            if (!string.IsNullOrEmpty(warning))
            {
                Rect iconRect = !hasToggle && icon == null
                    ? new Rect(rect.x + 5f, rect.y + 4f, 16f, 16f)
                    : new Rect(rect.xMax - 38f, rect.y + 4f, 16f, 16f);
                GUI.Label(iconRect,
                    new GUIContent(EditorGUIUtility.IconContent("console.warnicon.sml").image, warning),
                    GUIStyle.none);
            }

            if (hasToggle)
            {
                var toggleRect = new Rect(rect.x + 6f, rect.y + 4f, 14f, 14f);
                EditorGUI.BeginChangeCheck();
                EditorGUI.showMixedValue = enableMixed;
                bool on = EditorGUI.Toggle(toggleRect, enableValue);
                EditorGUI.showMixedValue = false;
                if (EditorGUI.EndChangeCheck()) { enableValue = on; enabledChanged = true; }
            }

            // non-interactive collapse triangle at the right edge (the whole bar toggles, PS-style)
            if (Event.current.type == EventType.Repaint)
            {
                var arrowRect = new Rect(rect.xMax - 20f, rect.y + 4f, 13f, 13f);
                EditorStyles.foldout.Draw(arrowRect, false, false, expanded, false);
            }

            Event e = Event.current;
            if (e.type == EventType.MouseDown && rect.Contains(e.mousePosition))
            {
                bool onToggle = hasToggle &&
                    new Rect(rect.x + 6f, rect.y + 4f, 14f, 14f).Contains(e.mousePosition);
                if (!onToggle)
                {
                    expanded = !expanded;
                    e.Use();
                }
            }
            return expanded;
        }

        // mode dropdown, then only the fields the mode uses: one picker for a single color, two
        // pickers (labeled by direction) for gradients, plus the angle slider for custom angle.
        // A group with a `gradient` field (Fill) shows one Gradient control in place of the two
        // pickers instead - any number of color and alpha stops.
        static void DrawColorGroup(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase,
            ColorGroup group)
        {
            SerializedProperty modeProp = find(group.mode);
            GradientMode before = modeProp != null && !modeProp.hasMultipleDifferentValues
                ? (GradientMode)modeProp.enumValueIndex
                : GradientMode.None;

            DrawField(find, findOverride, findBase, group.mode, ColorModeLabel);

            if (group.gradient != null)
                SeedGradientFromColor(find, group, before);

            bool known = TryResolveEnum(find, findOverride, findBase, group.mode, out int modeValue);
            GradientMode mode = known ? (GradientMode)modeValue : GradientMode.None;
            // WHICH rows the mode draws is FieldApplies' answer, so a row it hides can never leave a
            // marker behind on the header or the tab; the mode itself only picks the labels here.
            bool Shows(string n) => n != null && FieldApplies(n, find, findOverride, findBase);

            if (Shows(group.color))
                DrawField(find, findOverride, findBase, group.color,
                    ColorPickerLabel(group, mode, known, false));
            if (Shows(group.gradient))
                DrawField(find, findOverride, findBase, group.gradient, GradientLabel);
            if (Shows(group.color2))
                DrawField(find, findOverride, findBase, group.color2,
                    ColorPickerLabel(group, mode, known, true));
            if (Shows(group.angle))
                DrawField(find, findOverride, findBase, group.angle, AngleLabel);
        }

        /// <summary>
        /// A picker's label. The two pickers name the edges the gradient runs between, so the mode
        /// names them; a mixed selection draws every row, so it falls back to the neutral pair.
        /// </summary>
        static GUIContent ColorPickerLabel(ColorGroup group, GradientMode mode, bool known, bool second)
        {
            if (group.gradient != null) return ColorLabel;   // Fill's one picker, in Single Color only
            if (!known) return second ? EndColorLabel : StartColorLabel;
            switch (mode)
            {
                case GradientMode.None: return ColorLabel;
                case GradientMode.Vertical: return second ? BottomColorLabel : TopColorLabel;
                case GradientMode.Horizontal: return second ? RightColorLabel : LeftColorLabel;
                default: return second ? EndColorLabel : StartColorLabel;
            }
        }

        /// <summary>
        /// When the user switches a shape from a single color to a gradient, starts the ramp from
        /// the color they already had, so the shape does not jump to white the moment the mode
        /// changes. Only fires while the ramp still carries no gradient of its own (every stop the
        /// same color), so a real gradient is never overwritten by toggling the mode back and forth.
        /// </summary>
        static void SeedGradientFromColor(Func<string, SerializedProperty> find, ColorGroup group,
            GradientMode before)
        {
            if (before != GradientMode.None) return;

            SerializedProperty modeProp = find(group.mode);
            if (modeProp == null || modeProp.hasMultipleDifferentValues) return;
            if ((GradientMode)modeProp.enumValueIndex == GradientMode.None) return;

            SerializedProperty gradProp = find(group.gradient);
            SerializedProperty colorProp = find(group.color);
            if (gradProp == null || colorProp == null || colorProp.hasMultipleDifferentValues) return;

            Gradient g = gradProp.gradientValue;
            if (g == null || !IsFlat(g)) return;

            Color c = colorProp.colorValue;
            Gradient seeded = new Gradient();
            seeded.mode = g.mode;
            seeded.SetKeys(
                new[] { new GradientColorKey(c, 0f), new GradientColorKey(c, 1f) },
                new[] { new GradientAlphaKey(c.a, 0f), new GradientAlphaKey(c.a, 1f) });
            gradProp.gradientValue = seeded;
        }

        // a ramp that carries no gradient information yet: every color key the same color and every
        // alpha key the same alpha, so replacing it loses nothing the user authored
        static bool IsFlat(Gradient g)
        {
            GradientColorKey[] colorKeys = g.colorKeys;
            GradientAlphaKey[] alphaKeys = g.alphaKeys;
            for (int i = 1; i < colorKeys.Length; i++)
                if (colorKeys[i].color != colorKeys[0].color) return false;
            for (int i = 1; i < alphaKeys.Length; i++)
                if (alphaKeys[i].alpha != alphaKeys[0].alpha) return false;
            return true;
        }

        static bool SectionContentVisible(Func<string, SerializedProperty> find, string toggleName)
        {
            SerializedProperty toggle = find(toggleName);
            // the enable is stored per state and applied straight (no inherit), so read it directly
            return toggle.hasMultipleDifferentValues || toggle.boolValue;
        }

        /// <summary>
        /// Draws one settings field, with its override checkbox when a state tab is active.
        /// </summary>
        /// <param name="stripPrefix">
        /// The owning module's title. Field names carry the module name so the SCRIPT API reads
        /// unambiguously (DropShadowOpacity), but inside the module's own foldout that prefix is
        /// just noise, so it is stripped off the inspector label: "Opacity", not "Drop Shadow
        /// Opacity". Pass null to keep Unity's full generated name, or an explicit `label` to
        /// override both.
        /// </param>
        static void DrawField(Func<string, SerializedProperty> find,
            Func<string, SerializedProperty> findOverride, Func<string, SerializedProperty> findBase,
            string name, GUIContent label = null, string stripPrefix = null,
            GUIContent[] subLabels = null)
        {
            SerializedProperty prop = find(name);
            if (prop == null) return; // source doesn't have this field

            if (label == null && stripPrefix != null) label = ShortLabel(prop, stripPrefix);

            SerializedProperty ov = findOverride?.Invoke(name);
            if (ov == null)
            {
                // no override checkbox: still gets a marker bar, for the fields whose own value says
                // whether a state speaks about them (the Text Transitions settings)
                // A sub-labelled row is always one line: it draws its own two fields, so it must not
                // ask for the two-line height Unity reports for a Vector2 in a narrow inspector.
                Rect plainRect = EditorGUILayout.GetControlRect(true,
                    subLabels != null ? EditorGUIUtility.singleLineHeight
                                      : EditorGUI.GetPropertyHeight(prop, label, true));
                if (subLabels != null) DrawSubLabelled(plainRect, prop, label, subLabels);
                else if (label != null) EditorGUI.PropertyField(plainRect, prop, label, true);
                else EditorGUI.PropertyField(plainRect, prop, true);
                DrawMarkerBars(plainRect, Marker(name));
                return;
            }

            // An un-overridden parameter inherits Normal's value: Merge reads the base while the
            // override is off, so the stored state value is never read. Show the base property
            // read-only instead of writing it into the block, and seed the state value from base only
            // when the override turns on, so editing starts from the value that was shown. A field with
            // no known base (Text Transitions) keeps showing its own property, unchecking and all.
            SerializedProperty baseProp = findBase?.Invoke(name);

            Rect fullRect = EditorGUILayout.GetControlRect();
            Rect rect = EditorGUI.IndentedRect(fullRect);
            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            bool wasOn = ov.boolValue;
            DrawOverrideToggle(new Rect(rect.x, rect.y, 16f, rect.height), ov);
            if (ov.boolValue && !wasOn && baseProp != null) UIShapeStyleSync.CopyIfDifferent(baseProp, prop);

            SerializedProperty shown = !ov.boolValue && baseProp != null ? baseProp : prop;
            var fieldRect = new Rect(rect.x + 18f, rect.y, rect.width - 18f, rect.height);
            using (new EditorGUI.DisabledScope(!ov.boolValue))
            {
                if (subLabels != null) DrawSubLabelled(fieldRect, shown, label, subLabels);
                else if (label != null) EditorGUI.PropertyField(fieldRect, shown, label);
                else EditorGUI.PropertyField(fieldRect, shown);
            }

            EditorGUI.indentLevel = prevIndent;
            DrawMarkerBars(fullRect, Marker(name)); // prefab-style override bar in the left gutter
        }

        /// <summary>
        /// The field's display name with the owning module's name taken off the front, keeping its
        /// tooltip. Returns null when nothing would be left (a field named after its own module) or
        /// when the name doesn't start with the prefix, so the caller falls back to Unity's default.
        /// </summary>
        static GUIContent ShortLabel(SerializedProperty prop, string modulePrefix)
        {
            string display = prop.displayName;
            if (!display.StartsWith(modulePrefix + " ", StringComparison.Ordinal)) return null;

            string shortened = display.Substring(modulePrefix.Length + 1).TrimStart();
            return shortened.Length == 0 ? null : new GUIContent(shortened, prop.tooltip);
        }

        /// <summary>
        /// A Vector2 row whose two numbers are not an X and a Y - the Transform module's Size, which is
        /// a width and a height.
        /// </summary>
        /// <remarks>
        /// MultiPropertyField is the path Unity's own Vector2 drawer takes, which is the point: laying
        /// the two boxes out by hand made them wider than the X and Y boxes on the rows above and
        /// below. It walks the sub-properties from the first one, so it keeps mixed values across a
        /// multi-object selection as well.
        /// </remarks>
        static void DrawSubLabelled(Rect rect, SerializedProperty prop, GUIContent label,
            GUIContent[] subLabels)
        {
            rect.height = EditorGUIUtility.singleLineHeight;
            EditorGUI.MultiPropertyField(rect, subLabels, prop.FindPropertyRelative("x"), label);
        }

        static void DrawOverrideToggle(Rect rect, SerializedProperty ov)
        {
            EditorGUI.BeginChangeCheck();
            EditorGUI.showMixedValue = ov.hasMultipleDifferentValues;
            bool value = EditorGUI.Toggle(rect,
                new GUIContent("", "Override this property in this state"), ov.boolValue);
            EditorGUI.showMixedValue = false;
            if (EditorGUI.EndChangeCheck()) ov.boolValue = value;
        }
    }
}
