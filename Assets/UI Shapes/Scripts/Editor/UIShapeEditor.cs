using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Inspector for UIShape. Interaction (Selectable Button, Raycast Target) sits on top, then the
    /// settings are shown per state through a tab bar: "Normal" is the base setup, the other tabs are
    /// the button-transition states with per-property override checkboxes. Selecting a state tab (or
    /// editing its values) previews that state live on the image. The preview never touches serialized
    /// data - it layers onto the composed render output via a [NonSerialized] channel
    /// (UIShape.SetEditorPreviewStyle), so no save, reload or play-mode entry can capture it. The tab
    /// bar and state settings are hidden entirely when no Selectable is assigned.
    /// </summary>
    [CustomEditor(typeof(UIShape))]
    [CanEditMultipleObjects]
    public class UIShapeEditor : Editor
    {
        // Style blocks by slot-1 (slot 0 = Normal = the component's own fields). Slots 1-4 are the
        // Off states, 5 = On/Normal, 6-9 the On states - the On column (5-9) only shows for Toggles
        // but stays in the array so seeding/mirroring/asset-link index math always covers it. The
        // order MUST match UIShapeStyleSync.AssetRefProps/StateBlockProps.
        internal static readonly string[] StateProps =
        {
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

        // bottom-bar labels; the top bar (Toggles only) picks the Off (slots 0-4) or On (5-9) column
        static readonly string[] StateTitles = { "Normal", "Highlighted", "Pressed", "Selected", "Disabled" };

        const int OnNormalSlot = UIShape.OnNormalSlot; // slot of the On/Normal block (the On column's base look)

        // module enable field names (e.g. "fill") mapped to their index in UIShapeGUI.EnableFields.
        // These have no override checkbox, so their markers are value comparisons rather than
        // checkbox reads, and the index is what reaches the per-shape comparison table.
        static readonly Dictionary<string, int> s_enableIndex = BuildEnableIndex();
        static Dictionary<string, int> BuildEnableIndex()
        {
            var map = new Dictionary<string, int>();
            for (int i = 0; i < UIShapeGUI.EnableFields.Length; i++) map[UIShapeGUI.EnableFields[i]] = i;
            return map;
        }

        static bool s_progressExpanded; // Progress module foldout (component-level, Normal tab)
        static bool s_maskingExpanded;  // Masking module foldout (component-level, Normal tab)

        int _tab;   // bottom bar: 0 = Normal, 1-4 = the states
        int _onBar; // top bar (Toggles only): 0 = Off column, 1 = On column
        // Whether the tab bar is on screen this pass. The tab itself is REMEMBERED while it is
        // not, so adding a shape without a Selectable to the selection and taking it away again
        // hands the user back the state they were on. Every slot read goes through CurrentSlot,
        // which reports Normal meanwhile, so nothing can edit or preview a hidden state.
        bool _tabsShown;
        // the active slot into AssetRefProps/StateBlockProps: Off column = _tab, On column = 5 + _tab
        int CurrentSlot => !_tabsShown ? 0 : _onBar == 0 ? _tab : OnNormalSlot + _tab;
        int _previewSlot = -1; // previewed slot (1-9), or -1 when nothing is previewed
        // a style asset assigned in the picker this pass; applied after ApplyModifiedProperties so
        // the reference write lands before the load copies values onto the component
        UIShapeStyleAsset _pendingLoadAsset;
        // Transition player. It drives the SAME [NonSerialized] preview channel the state tabs use, so
        // a half-finished blend can never be written to the object: every hook that clears the tab
        // preview (play mode, deselect, scene or prefab save, assembly reload) clears this too.
        const double PreviewHoldSeconds = 0.5; // how long the state being left is shown first
        int _fromSlot;          // which state the player transitions FROM
        double _playStart;      // timeSinceStartup when the button was pressed
        bool _playing;
        // Latched per shape when the button is pressed, like the runtime latches a fade's
        // settings, so an edit part way through cannot change a transition that is already
        // running. Per shape and not once, because each one resolves its own duration and easing
        // through the override chain.
        float[] _playDurations = System.Array.Empty<float>();
        EasingMethod[] _playMethods = System.Array.Empty<EasingMethod>();
        int[] _playStrengths = System.Array.Empty<int>();
        // How many shapes this run drives. The player recomposes and rebuilds the meshes of every
        // shape it drives on each editor tick, so past the cap it drives the inspected one only.
        const int PlayerTargetCap = 16;
        int _playCount;
        // the from-state dropdown's entries, rebuilt only when the tab or the control type changes
        string[] _fromNames;
        int[] _fromSlots;
        int _fromListTo = -1, _fromListCount = -1;

        // module-enable values captured just before a base tab draws (Normal, or On/Normal for the On
        // column), so a toggle made during that draw can be detected and mirrored into its states
        readonly bool[] _enableBefore = new bool[UIShapeGUI.EnableFields.Length];
        readonly bool[] _enableMixedBefore = new bool[UIShapeGUI.EnableFields.Length];

        UIShape Image => (UIShape)target;

        // Every edited shape. The state modules answer for the whole selection, so each question
        // about "the shape" has to be put to all of them: a value typed on a tab reaches every
        // shape, and a store dropped because one shape holds nothing would take the others' data
        // with it. Cached in OnEnable, because the callbacks that end a preview run at moments
        // where reading `targets` is no longer safe.
        UIShape[] _shapes = System.Array.Empty<UIShape>();

        bool AllTargets(System.Func<UIShape, bool> test)
        {
            if (_shapes.Length == 0) return false;
            foreach (UIShape shape in _shapes)
                if (shape == null || !test(shape)) return false;
            return true;
        }

        bool AnyTarget(System.Func<UIShape, bool> test)
        {
            foreach (UIShape shape in _shapes)
                if (shape != null && test(shape)) return true;
            return false;
        }

        void ForEachTarget(System.Action<UIShape> act)
        {
            foreach (UIShape shape in _shapes)
                if (shape != null) act(shape);
        }

        // A Toggle's checked column only exists where EVERY selected shape has one to show it.
        bool AllToggles => AllTargets(s => s.selectableButton is Toggle);

        // Adding a component rebuilds the inspector, which hands the shape to a NEW editor whose tab
        // is back on Normal - so a button that adds one appears to throw the user off their state.
        // The tab is remembered across that one rebuild, for that one shape.
        static UIShape s_restoreTabFor;
        static int s_restoreTab, s_restoreOnBar;

        void RememberTabAcrossRebuild()
        {
            s_restoreTabFor = Image;
            s_restoreTab = _tab;
            s_restoreOnBar = _onBar;
        }

        void RestoreTabAfterRebuild()
        {
            if (s_restoreTabFor != null && s_restoreTabFor == Image)
            {
                _tab = s_restoreTab;
                _onBar = s_restoreOnBar;
            }
            s_restoreTabFor = null; // one rebuild only, so a later selection is never moved
        }

        void OnEnable()
        {
            _shapes = new UIShape[targets.Length];
            for (int i = 0; i < targets.Length; i++) _shapes[i] = targets[i] as UIShape;

            RestoreTabAfterRebuild();

            // The preview never writes serialized data (see the class summary), so none of these
            // hooks is load-bearing for data safety anymore - they only clear the preview VISUAL at
            // moments the inspector stops driving it, so a saved scene thumbnail, a reloaded editor
            // or play mode starts from the base look instead of a stale previewed state.
            AssemblyReloadEvents.beforeAssemblyReload += EndPreview;
            EditorApplication.hierarchyChanged += InvalidatePreviewPeers;
            PrefabStage.prefabSaving += OnPrefabSaving;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        void OnDisable()
        {
            EndPreview();
            AssemblyReloadEvents.beforeAssemblyReload -= EndPreview;
            EditorApplication.hierarchyChanged -= InvalidatePreviewPeers;
            PrefabStage.prefabSaving -= OnPrefabSaving;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        }

        // a sub-part added to or removed from the control changes which shapes the preview covers
        void InvalidatePreviewPeers() => ForEachTarget(s => s.InvalidateEditorPreviewPeers());

        void OnPrefabSaving(GameObject root) => EndPreview();

        void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path) => EndPreview();

        void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode) EndPreview();
        }

        /// <summary>
        /// Turns "Use Texture Outline for Effects" on the first time a see-through sprite is assigned
        /// to a shape that paints no rectangle of its own.
        /// </summary>
        /// <remarks>
        /// A one-time default, not a live mode. After this the tick is an ordinary user-owned value,
        /// so nothing changes behind their back later. Fill and Background Blur both paint the
        /// rectangle, which means the shape IS the rectangle and its effects should follow that.
        /// </remarks>
        void SeedTextureFollow(SerializedProperty spriteProp, UnityEngine.Object before, bool edited)
        {
            // Only ever on a real edit in this pass. Merely SELECTING a shape must not change it:
            // an inspector that writes to what it is only displaying marks scenes dirty behind the
            // user's back, and the value it writes is one they never asked for.
            if (!edited) return;
            var sprite = spriteProp.objectReferenceValue as Sprite;
            if (sprite == null) return;

            SerializedProperty seeded = serializedObject.FindProperty(nameof(UIShape.textureFollowSeeded));
            if (seeded.hasMultipleDifferentValues) return;

            // A different sprite is a fresh decision. Compare by identity: the Unity equality
            // operators and ReferenceEquals disagree about destroyed and freshly wrapped objects.
            if (UIShapeObjectId.Of(sprite) != (before != null ? UIShapeObjectId.Of(before) : UIShapeObjectId.None))
                seeded.boolValue = false;

            // The decision is made ONCE per sprite, but not necessarily on the edit that assigns it.
            // Assigning a sprite while Fill is still on is the common order, and Fill blocks the
            // test, so the same test runs again on whichever later edit clears the way. Recording
            // that it has been made is what keeps the tick from coming back after the user has
            // cleared it.
            if (seeded.boolValue) return;
            SerializedProperty follow = serializedObject.FindProperty(nameof(UIShape.textureFollow));
            if (follow.boolValue || follow.hasMultipleDifferentValues) return;
            if (serializedObject.FindProperty(nameof(UIShape.fill)).boolValue) return;
            if (serializedObject.FindProperty(nameof(UIShape.backgroundBlur)).boolValue) return;
            if (!UIShapeSpriteAlpha.HasSeeThroughBackground(sprite)) return;
            follow.boolValue = true;
            seeded.boolValue = true;
        }

        public override void OnInspectorGUI()
        {
            if (Application.isPlaying) EndPreview(); // play mode drives the image

            serializedObject.Update();
            ResetMarkerCaches(); // block-property + per-slot diff caches, rebuilt fresh each pass

            bool single = !serializedObject.isEditingMultipleObjects;

            DrawInteractionBlock(single);

            // Every selected shape needs a Selectable. A state value typed on a tab reaches all of
            // them, and a shape without one has no state that could ever show it.
            bool hasSelectable = AllTargets(s => s.selectableButton != null);
            _tabsShown = hasSelectable;
            if (!AllToggles) _onBar = 0;

            if (hasSelectable) DrawTabBar();
            int slot = CurrentSlot;
            SyncPreviewSlot(hasSelectable);

            EditorGUILayout.Space(6f);

            bool styleChanged;
            if (slot == 0)
            {
                CaptureEnableSnapshot(serializedObject.FindProperty);

                EditorGUI.BeginChangeCheck();
                if (hasSelectable)
                    UIShapeGUI.DrawStateModules(serializedObject.FindProperty,
                        transitionExtra: DrawTransitionPlayer);
                styleChanged = EditorGUI.EndChangeCheck();

                DrawSelectableBlockTail(hasSelectable, single, slot);

                SerializedProperty spriteProp =
                    serializedObject.FindProperty(nameof(UIShape.textureSprite));
                UnityEngine.Object spriteBefore = spriteProp.objectReferenceValue;

                EditorGUI.BeginChangeCheck();
                UIShapeGUI.DrawSettings(serializedObject.FindProperty);
                styleChanged |= EditorGUI.EndChangeCheck();

                SeedTextureFollow(spriteProp, spriteBefore, styleChanged);
                // a base enable toggled here mirrors into every state block (Off and On columns)
                PropagateToggledEnables(serializedObject.FindProperty, 0, StateProps.Length);
            }
            else
            {
                SerializedProperty styleProp = serializedObject.FindProperty(StateProps[slot - 1]);
                bool isOnNormal = slot == OnNormalSlot;
                if (isOnNormal) CaptureEnableSnapshot(styleProp.FindPropertyRelative);
                System.Func<string, SerializedProperty> findBase = slot > OnNormalSlot
                    ? EffectiveOnStateFind(OffStateForOnSlot(slot)) : serializedObject.FindProperty;

                // a state tab only exists when a Selectable is assigned, so the state modules always show
                EditorGUI.BeginChangeCheck();
                UIShapeGUI.DrawStateModules(
                    styleProp.FindPropertyRelative,
                    name => styleProp.FindPropertyRelative(name + "Override"),
                    findBase,
                    name => MarkerFor(slot, name),
                    DrawTransitionPlayer);
                styleChanged = EditorGUI.EndChangeCheck();

                DrawSelectableBlockTail(true, single, slot);

                EditorGUI.BeginChangeCheck();
                UIShapeGUI.DrawSettings(
                    styleProp.FindPropertyRelative,
                    name => styleProp.FindPropertyRelative(name + "Override"),
                    findBase,
                    name => MarkerFor(slot, name));
                styleChanged |= EditorGUI.EndChangeCheck();
                // On/Normal is the On column's base: its enable toggles mirror into the On states,
                // for the same reason Normal's mirror into everything (straight-applied enables)
                if (isOnNormal)
                    PropagateToggledEnables(styleProp.FindPropertyRelative,
                        OnNormalSlot, StateProps.Length);
            }

            // Component-level, not style, so these sit outside both change checks. They are drawn on
            // every tab and go read-only away from Normal: dropping them would change the inspector's
            // height as the user steps through the states.
            using (new EditorGUI.DisabledScope(slot != 0))
                DrawProgressAndMasking();

            // Second part of the component, below everything the shape itself draws: what the states do
            // to the labels. Outside the change check on purpose - it is authored per label and is not
            // part of a saved style, so it must never feed the style picker.
            DrawTextTransitionsSection(hasSelectable, single);

            serializedObject.ApplyModifiedProperties();

            SyncLoadedStyleAsset(styleChanged, single);

            EndInspectorPass();
        }

        /// <summary>
        /// The rest of the Selectable block: the Events and Sound modules and the rule that closes
        /// them off, then the style picker that opens the look modules. Without a Selectable there is
        /// no block, so only the picker is drawn.
        /// </summary>
        /// <remarks>
        /// This sits BETWEEN the two change checks that drive the style picker, so neither module
        /// stays in them. Neither is style data, and a style asset must never be overwritten because
        /// someone added a listener or picked a clip.
        /// </remarks>
        void DrawSelectableBlockTail(bool hasSelectable, bool single, int slot)
        {
            if (hasSelectable)
            {
                DrawEventsModule(slot);
                DrawSoundModule(slot, single);
                UIShapeGUI.Separator();
            }
            DrawStylePickerRow(single);
        }

        /// <summary>
        /// The enable of one slot in a per-state store, or null while no store exists yet. Both
        /// Events and Sound keep their checkbox inside the block, so each state tab switches its own
        /// on, exactly as a look module does.
        /// </summary>
        SerializedProperty StoreEnableProp(string storeField, int slot, bool built)
        {
            if (!built) return null;
            return serializedObject.FindProperty(storeField).GetArrayElementAtIndex(slot)
                .FindPropertyRelative(EnabledField);
        }

        const string EnabledField = "enabled";

        // A store question is asked of the WHOLE selection, and which way round decides what is
        // safe. "Built" must hold for every shape, or StoreEnableProp binds an array element that
        // one of them does not have; a shape whose store is missing simply draws the module
        // unticked until the user builds it. "Has data" must hold for any shape, or a shape with
        // nothing authored would answer for the selection and drop the others' calls.
        void DrawEventsModule(int slot)
        {
            bool built = AllTargets(s => s.StateEventsBuilt);
            SerializedProperty enable = StoreEnableProp(nameof(UIShape.stateEvents), slot, built);

            // Normal is the baseline every marker is measured against, so it carries none
            UIShapeGUI.DrawEventsModule(enable, slot > 0 && AnyTarget(s => s.HasStateCalls(slot)),
                () => DrawEventsBody(slot, enable), out bool turnedOn);

            // Ticking a state is the gesture that builds the store, open or collapsed. A module left
            // off writes nothing, so merely drawing a shape never touches its data.
            if (turnedOn) { BuildStateEvents(slot); return; }

            // With no state ticked and nothing authored the store drops again, so a shape costs what
            // it did before. Calls a user has made are kept, like every other module's settings.
            // Edit mode only: a listener added from script leaves no trace to test for.
            if (built && !Application.isPlaying && !AnyTarget(s => s.AnyStateCalls()))
                ClearStateEvents();
        }

        void DrawEventsBody(int slot, SerializedProperty enable)
        {
            if (enable == null)
            {
                EditorGUILayout.LabelField(
                    "Switch this state on to call methods when the shape enters or exits it.",
                    EditorStyles.wordWrappedLabel);
                return;
            }

            SerializedProperty store = serializedObject.FindProperty(nameof(UIShape.stateEvents));
            SerializedProperty block = store.GetArrayElementAtIndex(slot);
            using (new EditorGUI.DisabledScope(!enable.boolValue))
            {
                EditorGUILayout.PropertyField(
                    block.FindPropertyRelative(nameof(UIShapeStateEvent.enter)),
                    new GUIContent("On Enter",
                        "Called as the shape enters " + SlotName(slot) + ". It is never called at start."));
                EditorGUILayout.PropertyField(
                    block.FindPropertyRelative(nameof(UIShapeStateEvent.exit)),
                    new GUIContent("On Exit",
                        "Called as the shape leaves " + SlotName(slot) + " for another state."));
            }
        }

        /// <summary>Builds the ten event blocks on the object and switches this state on.</summary>
        void BuildStateEvents(int slot) =>
            EditStateStore("UI Shape Events", shape => shape.EnableStateEvents(slot, true));

        /// <summary>Drops the ten blocks again. The caller has checked that nothing is authored.</summary>
        void ClearStateEvents() => EditStateStore("UI Shape Events", shape => shape.ClearStateEvents());

        /// <summary>
        /// Edits a per-state store on EVERY selected shape, not just the inspected one. The enables
        /// now live inside the array, so a multi-selection whose stores differed in length could not
        /// bind a SerializedProperty to them at all.
        /// </summary>
        void EditStateStore(string undoLabel, System.Action<UIShape> edit)
        {
            serializedObject.ApplyModifiedProperties(); // flush the tick, or Update() below drops it

            foreach (Object t in targets)
            {
                if (!(t is UIShape shape)) continue;
                Undo.RecordObject(shape, undoLabel);
                edit(shape);
                EditorUtility.SetDirty(shape);
            }

            serializedObject.Update();
        }

        // ---------------------------------------------------------------- Sound

        void DrawSoundModule(int slot, bool single)
        {
            bool built = AllTargets(s => s.StateSoundsBuilt);
            SerializedProperty enable = StoreEnableProp(nameof(UIShape.stateSounds), slot, built);

            // Normal is the baseline every marker is measured against, so it carries none
            UIShapeGUI.DrawSoundModule(enable, slot > 0 && AnyTarget(s => s.HasStateSound(slot)),
                () => DrawSoundBody(slot, enable, single), out bool turnedOn);

            // The store's lifecycle is the Events module's, for the same reasons: ticking a state is
            // what builds it, and it drops again only while nothing is authored, so a user's clips
            // are kept like every other module's settings.
            if (turnedOn) { BuildStateSounds(slot); return; }

            if (built && !Application.isPlaying && !AnyTarget(s => s.AnyStateSounds()))
                ClearStateSounds();
        }

        void DrawSoundBody(int slot, SerializedProperty enable, bool single)
        {
            if (enable == null)
            {
                EditorGUILayout.LabelField(
                    "Switch this state on to play a sound when the shape enters it.",
                    EditorStyles.wordWrappedLabel);
                return;
            }

            SerializedProperty store = serializedObject.FindProperty(nameof(UIShape.stateSounds));
            SerializedProperty block = store.GetArrayElementAtIndex(slot);

            using (new EditorGUI.DisabledScope(!enable.boolValue))
            {
                DrawAudioSourceNote(single);

                EditorGUILayout.PropertyField(
                    block.FindPropertyRelative(nameof(UIShapeStateSound.clip)),
                    new GUIContent("Clip",
                        "Played as the shape enters " + SlotName(slot) +
                        ". It is never played at start."));

                // Hidden where it could not mean anything: Pressed is never entered from itself, and
                // a shape that becomes unavailable should say so however it got there.
                VisualState state = UIShape.StateOf(slot);
                if (state != VisualState.Pressed && state != VisualState.Disabled)
                    EditorGUILayout.PropertyField(
                        block.FindPropertyRelative(nameof(UIShapeStateSound.skipAfterPress)),
                        new GUIContent("Skip After Press",
                            "Stay silent when the shape arrives from Pressed, so releasing a button " +
                            "does not replay this sound."));

                DrawSoundValue(block, "Volume", 0f, 1f,
                    nameof(UIShapeStateSound.volume), nameof(UIShapeStateSound.volumeRandom),
                    nameof(UIShapeStateSound.volumeMin), nameof(UIShapeStateSound.volumeMax),
                    "Scales the Audio Source's own volume, which stays the master.");
                DrawSoundValue(block, "Pitch", PitchSliderMin, PitchSliderMax,
                    nameof(UIShapeStateSound.pitch), nameof(UIShapeStateSound.pitchRandom),
                    nameof(UIShapeStateSound.pitchMin), nameof(UIShapeStateSound.pitchMax),
                    "Playback speed. Below 1 is deeper and slower, above 1 higher and faster.");
            }

            // OUTSIDE the disabled scope on purpose. Auditioning is a tool, not a setting: it must
            // work on a state that is not switched on yet, exactly as it works before the object has
            // an Audio Source, because that is when a user is choosing the clip.
            if (single) DrawSoundPlayer(slot, block);
        }

        // The pitch slider covers the range a UI sound is authored in. The Audio Source itself takes
        // -3 to 3, so a value set from script outside this range is pulled back on the next redraw.
        const float PitchSliderMin = 0.5f, PitchSliderMax = 2f;

        /// <summary>
        /// One value of the sound: a slider, a Randomize tick, and the Min/Max pair the tick swaps
        /// the slider for. Both forms keep their own field, so ticking off and on again hands the
        /// user back what they set.
        /// </summary>
        static void DrawSoundValue(SerializedProperty block, string label, float min, float max,
            string fixedName, string randomName, string minName, string maxName, string tip)
        {
            SerializedProperty random = block.FindPropertyRelative(randomName);
            bool spread = random.boolValue && !random.hasMultipleDifferentValues;

            if (!spread)
                EditorGUILayout.Slider(block.FindPropertyRelative(fixedName), min, max,
                    new GUIContent(label, tip));
            else
                EditorGUILayout.LabelField(new GUIContent(label, tip));

            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(random, new GUIContent("Randomize",
                "Pick a new value between Min and Max every time the sound plays."));

            if (spread)
            {
                SerializedProperty lo = block.FindPropertyRelative(minName);
                SerializedProperty hi = block.FindPropertyRelative(maxName);
                EditorGUILayout.Slider(lo, min, max, new GUIContent("Min", "The lowest value picked."));
                EditorGUILayout.Slider(hi, min, max, new GUIContent("Max", "The highest value picked."));
                // Crossed ends would make Random.Range read backwards, which is silently harmless but
                // shows the user a range they did not mean.
                if (hi.floatValue < lo.floatValue) hi.floatValue = lo.floatValue;
            }
            EditorGUI.indentLevel--;
        }

        /// <summary>
        /// Says what the module needs and offers to add it. Drawn only while the object has no
        /// Audio Source, so a set-up shape shows nothing.
        /// </summary>
        void DrawAudioSourceNote(bool single)
        {
            bool missing = false;
            foreach (Object t in targets)
                if (t is UIShape s && s.GetComponent<AudioSource>() == null) { missing = true; break; }
            if (!missing) return;

            EditorGUILayout.HelpBox(
                "Sound plays through an Audio Source on this same object, and there is none. " +
                "The clip and its settings can be authored now and will play once one is added.",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                // Adding a component rebuilds this inspector, which would end the pass with this
                // layout group unclosed. Capture the objects and run it once the pass is over.
                if (GUILayout.Button(single ? "Add Audio Source" : "Add Audio Source To All",
                        GUILayout.Width(single ? 130f : 170f)))
                {
                    var objects = new List<GameObject>();
                    foreach (Object t in targets)
                        if (t is UIShape s) objects.Add(s.gameObject);
                    RememberTabAcrossRebuild(); // the new component rebuilds this inspector
                    EditorApplication.delayCall += () => AddAudioSources(objects);
                }
            }
        }

        static void AddAudioSources(List<GameObject> objects)
        {
            int group = Undo.GetCurrentGroup();
            foreach (GameObject go in objects)
            {
                if (go == null || go.GetComponent<AudioSource>() != null) continue;
                AudioSource added = Undo.AddComponent<AudioSource>(go);
                added.playOnAwake = false;
                // 2D, or the source sits at canvas coordinates far from the listener and plays
                // nothing audible.
                added.spatialBlend = 0f;
            }
            Undo.CollapseUndoOperations(group);
        }

        /// <summary>Builds the ten sound blocks on the object and switches this state on.</summary>
        void BuildStateSounds(int slot) =>
            EditStateStore("UI Shape Sound", shape => shape.EnableStateSound(slot, true));

        /// <summary>Drops the ten blocks again. The caller has checked that nothing is authored.</summary>
        void ClearStateSounds() => EditStateStore("UI Shape Sound", shape => shape.ClearStateSounds());

        // Mirror source for an On-state tab (slots 6-9): the value an un-overridden param inherits,
        // matching the runtime chain - On/Normal's value where On/Normal overrides it, else the SAME
        // Off state's value where that overrides it, else the base field. (Enables have no override
        // flag: they are owned by On/Normal, seeded/mirrored from the column base.) offStateProp is
        // the Off block of the same state (e.g. `highlighted` for On/Highlighted).
        System.Func<string, SerializedProperty> EffectiveOnStateFind(string offStateProp)
        {
            SerializedProperty onBlock = serializedObject.FindProperty(nameof(UIShape.on));
            SerializedProperty offBlock = serializedObject.FindProperty(offStateProp);
            return name =>
            {
                SerializedProperty onOv = onBlock.FindPropertyRelative(name + "Override");
                if (onOv == null) // enable / non-override field: On/Normal owns it
                {
                    SerializedProperty p = onBlock.FindPropertyRelative(name);
                    return p != null ? p : serializedObject.FindProperty(name);
                }
                if (onOv.boolValue) return onBlock.FindPropertyRelative(name);      // On/Normal overrides
                SerializedProperty offOv = offBlock.FindPropertyRelative(name + "Override");
                if (offOv != null && offOv.boolValue)                               // else the same Off state
                    return offBlock.FindPropertyRelative(name);
                return serializedObject.FindProperty(name);                         // else base
            };
        }

        // the Off block name paired with an On-state slot (6-9): highlighted..disabled
        string OffStateForOnSlot(int slot) => StateProps[slot - OnNormalSlot - 1];

        // Each shape's own Selectable as it was before the field drew. The field writes ONE
        // reference to the whole selection, so this is what tells the shapes that are taking a
        // Selectable for the first time from the ones that already had one and need no set-up.
        Object[] _selectableBefore = System.Array.Empty<Object>();

        void DrawInteractionBlock(bool single)
        {
            SerializedProperty sel = serializedObject.FindProperty(nameof(UIShape.selectableButton));

            if (_selectableBefore.Length != _shapes.Length) _selectableBefore = new Object[_shapes.Length];
            for (int i = 0; i < _shapes.Length; i++)
                _selectableBefore[i] = _shapes[i] != null ? _shapes[i].selectableButton : null;

            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(sel, new GUIContent("Selectable",
                    "Drive the state looks below from this Selectable. Leave empty for a static " +
                    "shape. A Toggle also gets a separate look for its checked state."));
                if (single && sel.objectReferenceValue == null)
                {
                    if (GUILayout.Button(new GUIContent("Add...",
                            "Turn this shape into an interactive control: adds the component and any " +
                            "parts it needs, and assigns it here."),
                            EditorStyles.miniButton, GUILayout.Width(60f)))
                        ShowAddSelectableMenu(GUILayoutUtility.GetLastRect());
                }
            }
            // A change check, not a before/after compare: on a mixed selection the shared property
            // reads back the first shape's value, which would fire the set-up again every pass.
            if (EditorGUI.EndChangeCheck() && sel.objectReferenceValue is Selectable newSel)
                OnSelectableAssigned(newSel);

            // A "secondary" shape (its Selectable is on a different UI Shape) gets the Raycast Mode
            // dropdown - Follow/On/Off is meaningful for it. Every other shape just gets the plain
            // Raycast Target checkbox.
            bool secondary = AllTargets(s => UIShape.PrimaryOf(s) != null);
            if (secondary)
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(UIShape.raycastMode)),
                    new GUIContent("Raycast Mode",
                        "This shape's Selectable sits on another UI Shape. Follow matches that " +
                        "shape's states without catching clicks, On catches clicks on its own " +
                        "area, Off does neither."));
            else
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(UIShape.raycastTarget)),
                    new GUIContent("Raycast Target",
                        "Whether this shape catches pointer clicks. Hit-testing follows the " +
                        "visible outline, not the bounding box."));

            // spell out the Follow behavior: a checkmark's whole-parent hover surprises people
            if (secondary && AllTargets(s => s.raycastMode == RaycastMode.Follow))
                EditorGUILayout.HelpBox("Follow: this shape mirrors the Highlighted/Pressed/Selected " +
                    "state of the UI Shape on its Selectable, across that shape's whole area, and doesn't " +
                    "catch pointer events itself. Choose On to hit-test its own bounds, Off to make it " +
                    "purely decorative.", MessageType.Info);

            if (AnyTarget(s => s.selectableButton == null))
                EditorGUILayout.HelpBox(single
                    ? "Assign a Selectable to run per-state transitions, or use Add... to turn this " +
                      "shape into a control."
                    : "Every selected shape needs a Selectable before the state tabs appear.",
                    MessageType.Info);
            // Animation transitions drive an Animator, which writes this component's own fields -
            // that works alongside the state looks, so it isn't flagged. Color Tint and Sprite
            // Swap need a Graphic to write to and fight the state looks, so they still are.
            else if (AnyTarget(s => s.selectableButton.transition != Selectable.Transition.None
                                    && s.selectableButton.transition != Selectable.Transition.Animation))
                EditorGUILayout.HelpBox("The Selectable's own Transition is Color Tint or Sprite " +
                    "Swap; set it to None so this component fully controls the visuals.",
                    MessageType.Warning);
        }

        /// <summary>
        /// Sets up every shape that has just taken a Selectable for the first time, and leaves the
        /// ones that already had one alone.
        /// </summary>
        /// <remarks>
        /// Each shape is written through a SerializedObject of its own, because which states may be
        /// seeded depends on the style assets THAT shape links. A shared write answers for the
        /// first shape only, and a state it skips keeps the UIShapeStyle defaults, which switches
        /// that shape's effects off the moment the control is hovered.
        /// </remarks>
        void OnSelectableAssigned(Selectable s)
        {
            int group = Undo.GetCurrentGroup();
            UIShapeControlFactory.ConfigureSelectable(s);
            serializedObject.ApplyModifiedProperties(); // flush the picked reference first

            for (int i = 0; i < _shapes.Length; i++)
            {
                if (_shapes[i] == null || _selectableBefore[i] != null) continue;
                var so = new SerializedObject(_shapes[i]);
                // a shape driving its own Selectable is standalone, so it uses the raycastTarget
                // bool - turn it on so it catches the clicks it's now meant to handle
                so.FindProperty(nameof(UIShape.raycastTarget)).boolValue = true;
                SeedStateEnablesFromBase(so);
                so.ApplyModifiedProperties();
            }

            Undo.CollapseUndoOperations(group);
            serializedObject.Update();
        }

        // "Add...": one button offering every control UI Shapes can drive. Each entry builds the
        // component plus whatever parts it needs (a Toggle's checkmark, a Slider's fill and handle,
        // a Dropdown's template) around THIS shape, which becomes the control's background.
        // Scroll View is deliberately absent - a ScrollRect is not a Selectable, so it has no state
        // looks to drive and lives in the GameObject > UI Shape menu only.
        void ShowAddSelectableMenu(Rect rect)
        {
            UIShape shape = Image; // the callback runs deferred; don't capture the SerializedProperty
            var menu = new GenericMenu();
            AddControlEntry(menu, shape, UIShapeControlFactory.ControlKind.Button);
            AddControlEntry(menu, shape, UIShapeControlFactory.ControlKind.Toggle);
            AddControlEntry(menu, shape, UIShapeControlFactory.ControlKind.Slider);
            AddControlEntry(menu, shape, UIShapeControlFactory.ControlKind.Dropdown);
            AddControlEntry(menu, shape, UIShapeControlFactory.ControlKind.InputField);
            menu.DropDown(rect);
        }

        static void AddControlEntry(GenericMenu menu, UIShape shape,
            UIShapeControlFactory.ControlKind kind)
        {
            if (!UIShapeControlFactory.IsAvailable(kind)) return; // TMP-only entries without TMP
            menu.AddItem(new GUIContent(UIShapeControlFactory.DisplayName(kind)), false,
                () => AddSelectableControl(shape, kind));
        }

        // Builds the control around the shape, then assigns the resulting Selectable and turns on the
        // raycast target it now needs. Runs from a GenericMenu callback, so it works on a fresh
        // SerializedObject rather than the inspector pass's one, and collapses into a single undo step.
        static void AddSelectableControl(UIShape shape, UIShapeControlFactory.ControlKind kind)
        {
            if (shape == null) return;
            int group = Undo.GetCurrentGroup();
            if (UIShapeControlFactory.Create(kind, shape.transform.parent, shape) == null) return;

            var assigned = shape.GetComponent<Selectable>();
            if (assigned != null)
            {
                var so = new SerializedObject(shape);
                so.FindProperty(nameof(UIShape.selectableButton)).objectReferenceValue = assigned;
                // a shape driving its own Selectable is standalone, so it uses the raycastTarget bool -
                // turn it on so it catches the clicks it's now meant to handle
                so.FindProperty(nameof(UIShape.raycastTarget)).boolValue = true;
                so.ApplyModifiedProperties();
            }
            Undo.SetCurrentGroupName("Add " + UIShapeControlFactory.DisplayName(kind));
            Undo.CollapseUndoOperations(group);
        }

        // module enables are applied straight from each state (Merge no longer inherits them), so a
        // freshly assigned Selectable would otherwise flip every effect to the UIShapeStyle defaults.
        // Seed each state's enables from the base so all states start visually identical to Normal.
        internal static void SeedStateEnablesFromBase(SerializedObject so)
        {
            for (int i = 0; i < StateProps.Length; i++)
            {
                if (StateHasLinkedStyle(so, i)) continue; // its enables belong to the loaded style
                SerializedProperty styleProp = so.FindProperty(StateProps[i]);
                foreach (string n in UIShapeGUI.EnableFields)
                {
                    SerializedProperty s = styleProp.FindPropertyRelative(n);
                    SerializedProperty b = so.FindProperty(n);
                    if (s != null && b != null) s.boolValue = b.boolValue;
                }
            }
        }

        // sourceFind = the block whose enables are being watched this pass: the component's own
        // fields on the Normal tab, the `on` block's on the On/Normal tab
        void CaptureEnableSnapshot(System.Func<string, SerializedProperty> sourceFind)
        {
            for (int i = 0; i < UIShapeGUI.EnableFields.Length; i++)
            {
                SerializedProperty p = sourceFind(UIShapeGUI.EnableFields[i]);
                _enableBefore[i] = p != null && p.boolValue;
                _enableMixedBefore[i] = p != null && p.hasMultipleDifferentValues;
            }
        }

        // A module enable is a plain per-state value, not an override, so a state holding the opposite
        // value would read as an override (and actually switch the effect off) the moment its column
        // base is toggled. Toggling on the Normal tab therefore mirrors into every state block
        // (firstState 0, both columns); toggling on On/Normal mirrors into the On states only
        // (firstState = OnNormalSlot, so the source block itself is skipped by the index check).
        // the enables toggled this pass and the value they took, collected before the mirror runs
        readonly List<string> _toggledNames = new List<string>();
        readonly List<bool> _toggledValues = new List<bool>();

        void PropagateToggledEnables(System.Func<string, SerializedProperty> sourceFind,
            int firstState, int endState)
        {
            _toggledNames.Clear();
            _toggledValues.Clear();
            for (int i = 0; i < UIShapeGUI.EnableFields.Length; i++)
            {
                string name = UIShapeGUI.EnableFields[i];
                SerializedProperty p = sourceFind(name);
                if (p == null || p.hasMultipleDifferentValues) continue;
                if (!_enableMixedBefore[i] && p.boolValue == _enableBefore[i]) continue;
                _toggledNames.Add(name);
                _toggledValues.Add(p.boolValue);
            }
            if (_toggledNames.Count == 0) return; // nothing was toggled, so nothing is written

            // Per shape on its own SerializedObject, for the reason SeedStateEnablesFromBase gives:
            // the states a shape may mirror into depend on the style assets THAT shape links.
            int group = Undo.GetCurrentGroup();
            serializedObject.ApplyModifiedProperties(); // flush the toggle, or Update() below drops it

            foreach (UIShape shape in _shapes)
            {
                if (shape == null) continue;
                var so = new SerializedObject(shape);
                for (int st = firstState; st < endState; st++)
                {
                    if (StateHasLinkedStyle(so, st)) continue; // its enables belong to the loaded style
                    SerializedProperty block = so.FindProperty(StateProps[st]);
                    if (block == null) continue;
                    for (int n = 0; n < _toggledNames.Count; n++)
                    {
                        SerializedProperty e = block.FindPropertyRelative(_toggledNames[n]);
                        if (e != null) e.boolValue = _toggledValues[n];
                    }
                }
                so.ApplyModifiedProperties();
            }

            Undo.CollapseUndoOperations(group);
            serializedObject.Update();
        }

        // stateIndex indexes StateProps (0 = Highlighted). Conservative: a mixed ref counts as
        // linked, so enable mirroring never silently diverges a styled state from its asset.
        static bool StateHasLinkedStyle(SerializedObject so, int stateIndex)
        {
            SerializedProperty p = so.FindProperty(UIShapeStyleSync.AssetRefProps[stateIndex + 1]);
            return p != null && (p.objectReferenceValue != null || p.hasMultipleDifferentValues);
        }

        // Decides what the active tab pair previews, and restores the base look the moment it turns off.
        void SyncPreviewSlot(bool hasSelectable)
        {
            int desired = hasSelectable && !Application.isPlaying && CurrentSlot >= 1 ? CurrentSlot : -1;
            if (desired == _previewSlot) return;

            if (desired < 0)
                ForEachTarget(s =>
                {
                    s.ClearEditorPreview();
                    s.EditorSyncNow(); // snap the Scene View back to the base look right away
                });
            _previewSlot = desired;
        }

        /// <summary>
        /// Pushes the new tab's preview to the Scene View within the same pass. The preview is normally
        /// decided at the top of the inspector and pushed at the bottom, so a click on a tab bar - the
        /// lower one especially - would otherwise land after that decision and only show up on the next
        /// repaint, which in edit mode can mean "when the user next moves the mouse".
        /// </summary>
        void PreviewTabChange()
        {
            SyncPreviewSlot(true); // a tab bar only exists when a Selectable is assigned
            EndInspectorPass();    // merges the state and hands it to the component
            ForEachTarget(s => s.EditorSyncNow()); // compose, push, repaint the Scene View now
            Repaint();
        }

        /// <summary>
        /// The state tabs. Drawn twice per pass: once at the top for the shape's own look and once
        /// under the Text Transitions header, so the labels can be authored without scrolling back up.
        /// Both copies read and write the same two fields, so they can never disagree; a click on the
        /// lower one lands after the content above it has been drawn, hence the repaint.
        /// </summary>
        /// <param name="textMarkers">
        /// Which authoring the orange markers flag. Each bar answers for its own half of the
        /// inspector: the top one for the shape's look, the Text Transitions one for the labels. A
        /// shared marker would send the user to a tab where nothing under that bar had changed.
        /// </param>
        void DrawTabBar(bool textMarkers = false)
        {
            EditorGUILayout.Space(4f);
            int tabBefore = _tab, onBarBefore = _onBar;
            System.Func<int, bool> slotMarker = textMarkers ? (System.Func<int, bool>)TextSlotHasDiff
                : SlotHasDiff;

            // Toggles get a top Off | On bar picking the column; other Selectables only have Off.
            // Each side gets an aggregate override marker (orange underline) when any of its slots
            // differ from their baseline.
            if (AllToggles)
            {
                _onBar = GUILayout.Toolbar(_onBar,
                    new[] { new GUIContent("Off"), new GUIContent("On") });
                Rect barRect = GUILayoutUtility.GetLastRect();
                float half = barRect.width * 0.5f;
                UIShapeGUI.DrawTabMarker(new Rect(barRect.x, barRect.y, half, barRect.height),
                    ColumnHasDiff(0, slotMarker));
                UIShapeGUI.DrawTabMarker(new Rect(barRect.x + half, barRect.y, half, barRect.height),
                    ColumnHasDiff(1, slotMarker));
            }

            // bottom bar: Normal + the four states of the active column. Slot for tab i is
            // columnBase + i; tab 0 of the On column is On/Normal (a real override block).
            int columnBase = _onBar == 0 ? 0 : OnNormalSlot;
            var labels = new GUIContent[StateTitles.Length];
            for (int i = 0; i < StateTitles.Length; i++) labels[i] = new GUIContent(StateTitles[i]);
            _tab = GUILayout.Toolbar(Mathf.Clamp(_tab, 0, labels.Length - 1), labels);

            Rect tabsRect = GUILayoutUtility.GetLastRect();
            float tabW = tabsRect.width / StateTitles.Length;
            for (int i = 0; i < StateTitles.Length; i++)
                UIShapeGUI.DrawTabMarker(new Rect(tabsRect.x + i * tabW, tabsRect.y, tabW, tabsRect.height),
                    slotMarker(columnBase + i));

            if (_tab != tabBefore || _onBar != onBarBefore) PreviewTabChange();
        }

        // Does any label take part in this state? That is the whole test: a label's module checkbox is
        // what says the state drives it, and an unticked one leaves the label alone.
        bool TextSlotHasDiff(int slot)
        {
            if (slot <= 0) return false;
            UIShape shape = Image;
            if (shape == null || shape.textLabels == null) return false;
            for (int i = 0; i < shape.textLabels.Count; i++)
            {
                TextLabelSettings entry = shape.textLabels[i];
                if (entry?.label == null || entry.states == null || slot >= entry.states.Length) continue;
                if (entry.states[slot] != null && entry.states[slot].IsDriving()) return true;
            }
            return false;
        }

        // ---------- override markers (prefab-line style, replacing the * / • text) ----------
        //
        // A single orange bar flags anything that differs from its baseline: an Off state or On/Normal
        // vs Normal (the base), or an On state vs On/Normal. Variables are read straight from their
        // override checkbox (authoritative); enables (no checkbox) compare the enable value.
        //
        // Performance: block SerializedProperties are found ONCE per inspector pass (FindProperty from
        // root is slow and allocates), and each slot's aggregate is memoized, so navigating a Toggle
        // inspector does not re-run hundreds of root lookups every repaint.

        // slot -> block, per pass
        readonly SerializedProperty[] _blocks = new SerializedProperty[UIShape.StateSlotCount];
        readonly bool[] _slotDiff = new bool[UIShape.StateSlotCount];
        readonly bool[] _slotDiffValid = new bool[UIShape.StateSlotCount];

        const string OverrideSuffix = "Override";

        // Property resolvers per slot, for the visibility rule below. find and findOverride go
        // through Block(), whose cache is refreshed every pass, so they are built once per editor;
        // the base resolver holds properties of its own, so it is rebuilt with the other caches.
        readonly System.Func<string, SerializedProperty>[] _slotFind =
            new System.Func<string, SerializedProperty>[UIShape.StateSlotCount];
        readonly System.Func<string, SerializedProperty>[] _slotFindOverride =
            new System.Func<string, SerializedProperty>[UIShape.StateSlotCount];
        readonly System.Func<string, SerializedProperty>[] _slotFindBase =
            new System.Func<string, SerializedProperty>[UIShape.StateSlotCount];

        // call once at the top of OnInspectorGUI (after serializedObject.Update) to reset the caches
        void ResetMarkerCaches()
        {
            System.Array.Clear(_blocks, 0, _blocks.Length);
            System.Array.Clear(_slotDiffValid, 0, _slotDiffValid.Length);
            System.Array.Clear(_slotFindBase, 0, _slotFindBase.Length);
            _enableDiffBuilt = false;
        }

        /// <summary>
        /// Does this slot's tab draw that field? UIShapeGUI.FieldApplies owns the rule; this supplies
        /// the resolvers of the slot being SCANNED, which is not the slot on screen, because
        /// visibility follows each state's own values and differs from tab to tab.
        /// </summary>
        bool SlotShowsField(int slot, string name)
        {
            if (Block(slot) == null) return true;
            _slotFind[slot] ??= n => Block(slot).FindPropertyRelative(n);
            _slotFindOverride[slot] ??= n => Block(slot).FindPropertyRelative(n + OverrideSuffix);
            _slotFindBase[slot] ??= slot > OnNormalSlot
                ? EffectiveOnStateFind(OffStateForOnSlot(slot))
                : serializedObject.FindProperty;
            return UIShapeGUI.FieldApplies(name, _slotFind[slot], _slotFindOverride[slot],
                _slotFindBase[slot]);
        }

        SerializedProperty Block(int slot) => slot <= 0
            ? null
            : (_blocks[slot] ??= serializedObject.FindProperty(StateProps[slot - 1]));

        // per-field marker for the active tab: a variable shows the bar when its own override box is
        // ticked (an On state that overrides differs from On/Normal; one that doesn't inherits it and
        // matches); an enable compares against its baseline (base for Off/On-Normal, On/Normal for On).
        bool MarkerFor(int slot, string name)
        {
            if (slot == 0) return false;
            SerializedProperty block = Block(slot);
            if (block == null) return false;
            if (!s_enableIndex.TryGetValue(name, out int enableIndex)) return OverrideSet(block, name);
            return EnableDiffers(slot, enableIndex);
        }

        // does any field/enable in a slot differ from its baseline? (memoized). Scans the block's
        // overrides in a single NextVisible pass (no per-field root lookups), then the enables.
        bool SlotHasDiff(int slot)
        {
            if (slot <= 0) return false;
            if (_slotDiffValid[slot]) return _slotDiff[slot];
            _slotDiffValid[slot] = true;
            return _slotDiff[slot] = ComputeSlotHasDiff(slot);
        }

        bool ComputeSlotHasDiff(int slot)
        {
            SerializedProperty block = Block(slot);
            if (block == null) return false;

            // the state does something no style block records: a call, or a clip
            if (AnyTarget(s => s.HasStateCalls(slot) || s.HasStateSound(slot))) return true;

            // any real (non-enable) parameter override set?
            foreach (SerializedProperty it in UIShapeStyleSync.Children(block))
            {
                if (it.propertyType == SerializedPropertyType.Boolean && it.name.EndsWith(OverrideSuffix)
                    && (it.boolValue || it.hasMultipleDifferentValues)
                    && SlotShowsField(slot,
                        it.name.Substring(0, it.name.Length - OverrideSuffix.Length)))
                    return true;
            }

            // any module enable differs from its baseline (base, or On/Normal for On states)?
            for (int e = 0; e < UIShapeGUI.EnableFields.Length; e++)
                if (EnableDiffers(slot, e)) return true;
            return false;
        }

        // Off column = slots 1-4, On column = slots 5-9
        static bool ColumnHasDiff(int column, System.Func<int, bool> slotHasDiff)
        {
            int first = column == 0 ? 1 : OnNormalSlot;
            int end = column == 0 ? OnNormalSlot : StateProps.Length + 1;
            for (int slot = first; slot < end; slot++)
                if (slotHasDiff(slot)) return true;
            return false;
        }

        static bool OverrideSet(SerializedProperty block, string name)
        {
            SerializedProperty ov = block.FindPropertyRelative(name + "Override");
            return ov != null && (ov.boolValue || ov.hasMultipleDifferentValues);
        }

        /// <summary>
        /// Does this module enable differ from its baseline - the base fields, or On/Normal for an
        /// On state - for at least one selected shape?
        /// </summary>
        /// <remarks>
        /// A shared read answers only while neither side is mixed. A value that differs BETWEEN
        /// shapes says nothing about whether any ONE of them differs from its own base, so reading
        /// mixed as "differs" marks every tab the moment two shapes with different base enables are
        /// selected. The mixed case goes to the per-shape table instead.
        /// </remarks>
        bool EnableDiffers(int slot, int enableIndex)
        {
            SerializedProperty block = Block(slot);
            if (block == null) return false;
            string name = UIShapeGUI.EnableFields[enableIndex];

            SerializedProperty state = block.FindPropertyRelative(name);
            SerializedProperty baseEnable = slot > OnNormalSlot
                ? Block(OnNormalSlot)?.FindPropertyRelative(name)
                : serializedObject.FindProperty(name);
            if (state == null || baseEnable == null) return false;

            if (!state.hasMultipleDifferentValues && !baseEnable.hasMultipleDifferentValues)
                return state.boolValue != baseEnable.boolValue;

            if (!_enableDiffBuilt) BuildEnableDiff();
            return _enableDiff[slot, enableIndex];
        }

        // [slot, enable] -> at least one shape's state enable differs from that shape's own base.
        // Built at most once per pass, and only once a shared read comes back mixed.
        readonly bool[,] _enableDiff = new bool[UIShape.StateSlotCount, UIShapeGUI.EnableFields.Length];
        bool _enableDiffBuilt;

        // Perf: one SerializedObject and 19 root lookups per shape (ten blocks, nine base fields),
        // for the whole table. Root FindProperty is slow and allocates, so this must stay a single
        // sweep rather than a lookup per field.
        void BuildEnableDiff()
        {
            _enableDiffBuilt = true;
            System.Array.Clear(_enableDiff, 0, _enableDiff.Length);

            foreach (UIShape shape in _shapes)
            {
                if (shape == null) continue;
                var so = new SerializedObject(shape);
                SerializedProperty onNormal = so.FindProperty(StateProps[OnNormalSlot - 1]);

                for (int slot = 1; slot < _enableDiff.GetLength(0); slot++)
                {
                    SerializedProperty block = so.FindProperty(StateProps[slot - 1]);
                    if (block == null) continue;
                    SerializedProperty onBase = slot > OnNormalSlot ? onNormal : null;

                    for (int e = 0; e < UIShapeGUI.EnableFields.Length; e++)
                    {
                        string name = UIShapeGUI.EnableFields[e];
                        SerializedProperty state = block.FindPropertyRelative(name);
                        SerializedProperty baseEnable = onBase != null
                            ? onBase.FindPropertyRelative(name) : so.FindProperty(name);
                        if (state != null && baseEnable != null
                            && state.boolValue != baseEnable.boolValue)
                            _enableDiff[slot, e] = true;
                    }
                }
            }
        }

        // control ID of the object picker window opened by the Load button, matched against
        // ObjectSelectorUpdated events so a pick lands even after the row below switches from the
        // Load/Save bar to the loaded-style box (which happens the moment the first pick is applied)
        int _stylePickerControlID = -1;
        const float StyleButtonWidth = 60f;
        static readonly Color s_styleBarColor = new Color(0.55f, 0.75f, 1f);
        static readonly Color s_loadedStyleColor = new Color(0.45f, 0.85f, 0.5f);

        // Style picker at the top of every tab: a blue bar to load a saved UIShapeStyleAsset or save
        // the current tab as one, or - while one is loaded - a green info box naming it plus Unload.
        // Loading covers the whole selection. Saving takes one shape's values, so it needs one shape.
        void DrawStylePickerRow(bool single)
        {
            SerializedProperty refProp =
                serializedObject.FindProperty(UIShapeStyleSync.AssetRefProps[CurrentSlot]);
            // A selection that does not agree on one asset is offered the Load bar, not a name only
            // some of the shapes carry. Both reads use the same rule, or an unchanged mixed
            // selection would read as a fresh pick on every pass.
            Object before = refProp.hasMultipleDifferentValues ? null : refProp.objectReferenceValue;

            // process every pass, unconditionally: the object picker stays open across multiple
            // selections, so this must keep catching updates even once the box below has switched
            // to the loaded-style view and the Load button that opened the picker is gone
            Event e = Event.current;
            if (e.type == EventType.ExecuteCommand && e.commandName == "ObjectSelectorUpdated"
                && EditorGUIUtility.GetObjectPickerControlID() == _stylePickerControlID)
            {
                refProp.objectReferenceValue = EditorGUIUtility.GetObjectPickerObject() as UIShapeStyleAsset;
                Repaint();
            }

            // the row below is drawn from `before`, not the value possibly just written above -
            // switching which controls get drawn mid-pass (e.g. Load/Save bar -> Loaded box) would
            // not match the control structure the preceding Layout event computed and can corrupt
            // GUILayout state for this frame, losing the pick before ApplyModifiedProperties runs
            if (before == null)
            {
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = s_styleBarColor;
                EditorGUILayout.BeginHorizontal(GUI.skin.box);
                GUI.backgroundColor = prevBg;
                EditorGUILayout.LabelField("Style");
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Load", single
                        ? "Load a saved style onto this tab. While it is loaded, edits here overwrite " +
                          "the asset and update every other shape using it."
                        : "Load a saved style onto this tab of every selected shape."),
                        GUILayout.Width(StyleButtonWidth)))
                {
                    _stylePickerControlID = EditorGUIUtility.GetControlID(FocusType.Passive);
                    EditorGUIUtility.ShowObjectPicker<UIShapeStyleAsset>(null, false, "",
                        _stylePickerControlID);
                }
                if (single && GUILayout.Button(new GUIContent("Save",
                        "Save this tab's settings as a reusable style asset."),
                        GUILayout.Width(StyleButtonWidth)))
                    RequestSaveStyleAsset();
                EditorGUILayout.EndHorizontal();
            }
            else
            {
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = s_loadedStyleColor;
                EditorGUILayout.BeginVertical(GUI.skin.box);
                GUI.backgroundColor = prevBg;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Style Loaded: " + before.name, EditorStyles.boldLabel);
                    if (GUILayout.Button(new GUIContent("Unload",
                            "Keep the current values but stop syncing them to the style asset."),
                            GUILayout.Width(StyleButtonWidth)))
                        refProp.objectReferenceValue = null;
                }
                EditorGUILayout.LabelField(single
                    ? "Changes made here are saved to this style and automatically applied to " +
                      "every other UI Shape that uses it."
                    : "Changes made here are not saved to this style while more than one shape is " +
                      "selected. Select a single shape to edit the style itself.",
                    EditorStyles.wordWrappedLabel);
                EditorGUILayout.EndVertical();
            }

            // assigning an asset (null->A) loads it; deferred until after ApplyModifiedProperties.
            // Clearing (Unload) leaves values as-is, nothing else happens.
            Object after = refProp.hasMultipleDifferentValues ? null : refProp.objectReferenceValue;
            if (after != before && after is UIShapeStyleAsset asset) _pendingLoadAsset = asset;
        }

        // after ApplyModifiedProperties: apply a freshly assigned style, or - when a linked tab was
        // edited - overwrite its asset and propagate to other shapes linking it. Either gesture
        // collapses into the current undo group so one Ctrl+Z reverts everything.
        void SyncLoadedStyleAsset(bool styleChanged, bool single)
        {
            if (_pendingLoadAsset != null)
            {
                UIShapeStyleAsset asset = _pendingLoadAsset;
                _pendingLoadAsset = null;
                int slot = CurrentSlot;
                int group = Undo.GetCurrentGroup();
                ForEachTarget(s => UIShapeStyleSync.ApplyAsset(asset, s, slot));
                Undo.SetCurrentGroupName("Load UI Shape Style");
                Undo.CollapseUndoOperations(group);
                EditorApplication.QueuePlayerLoopUpdate();
            }
            // One shape only: two shapes linking one asset would each write it, and the last would
            // then propagate its own values back over the first. The loaded box says so.
            else if (styleChanged && single)
            {
                UIShapeStyleAsset asset = UIShapeStyleSync.GetLinkedAsset(Image, CurrentSlot);
                if (asset == null) return;
                int group = Undo.GetCurrentGroup();
                UIShapeStyleSync.OverwriteAndPropagate(Image, CurrentSlot, asset);
                Undo.CollapseUndoOperations(group);
                EditorApplication.QueuePlayerLoopUpdate();
            }
        }

        // Saving opens a modal panel and creates an asset. Either can end the current GUI pass and
        // rebuild the inspector, which leaves the layout group this button sits in unclosed and this
        // editor's fields gone. So capture what the save needs and run it once the pass is over.
        void RequestSaveStyleAsset()
        {
            UIShape shape = Image;
            int slot = CurrentSlot;
            EditorApplication.delayCall += () => SaveStyleAsset(shape, slot);
        }

        // Links the new asset on a SerializedObject of its own, which is also what makes the link
        // survive the inspector rebuild that creating an asset can trigger.
        static void SaveStyleAsset(UIShape shape, int slot)
        {
            if (shape == null || slot < 0 || slot >= UIShapeStyleSync.AssetRefProps.Length) return;

            string path = EditorUtility.SaveFilePanelInProject("Save UI Shape Style",
                shape.gameObject.name + " Style", "asset",
                "Save this tab's settings as a reusable style asset.");
            if (string.IsNullOrEmpty(path) || shape == null) return;

            var asset = ScriptableObject.CreateInstance<UIShapeStyleAsset>();
            UIShapeStyleSync.SaveToAsset(shape, slot, asset);
            AssetDatabase.CreateAsset(asset, path);

            var linkSO = new SerializedObject(shape);
            linkSO.FindProperty(UIShapeStyleSync.AssetRefProps[slot]).objectReferenceValue = asset;
            linkSO.ApplyModifiedProperties();
        }

        // L / R / T / B on one line, like the Sprite border fields - four separate float rows would
        // dominate the Masking module. Maps onto the Vector4's xyzw in that order.
        static readonly GUIContent[] s_sideLabels =
            { new GUIContent("L"), new GUIContent("R"), new GUIContent("T"), new GUIContent("B") };
        static readonly string[] s_sideComponents = { "x", "y", "z", "w" };
        // one-cell scratch for the per-side draw below
        static readonly GUIContent[] s_oneLabel = new GUIContent[1];
        static readonly float[] s_oneValue = new float[1];
        const float SideSpacing = 4f; // the gap Unity leaves between sub-labelled fields

        /// <summary>
        /// Each side is read and written through the Vector4's own x/y/z/w property.
        /// </summary>
        /// <remarks>
        /// Treating the vector as one field breaks a multi-selection twice over. It reports all
        /// four sides as differing when only one of them does, and writing the vector back pushes
        /// the first shape's other three sides onto every selected shape. Both follow from the
        /// mixed flag and the write being whole-vector, so both are fixed by going per side.
        /// </remarks>
        static void DrawSideVector(SerializedProperty prop, string label, string tooltip,
            bool nonNegative = false)
        {
            Rect r = EditorGUILayout.GetControlRect();
            var content = new GUIContent(label, tooltip);
            EditorGUI.BeginProperty(r, content, prop);
            bool mixedBefore = EditorGUI.showMixedValue;

            Rect fields = EditorGUI.PrefixLabel(r, content);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0; // the cells sit inside the row, so they are not stepped in again

            float width = (fields.width - SideSpacing * 3f) * 0.25f;
            for (int i = 0; i < 4; i++)
            {
                SerializedProperty side = prop.FindPropertyRelative(s_sideComponents[i]);
                if (side == null) continue;

                s_oneLabel[0] = s_sideLabels[i];
                s_oneValue[0] = side.floatValue;
                EditorGUI.showMixedValue = side.hasMultipleDifferentValues;

                var cell = new Rect(fields.x + i * (width + SideSpacing), fields.y, width, fields.height);
                EditorGUI.BeginChangeCheck();
                EditorGUI.MultiFloatField(cell, s_oneLabel, s_oneValue);
                if (EditorGUI.EndChangeCheck())
                    side.floatValue = nonNegative ? Mathf.Max(s_oneValue[0], 0f) : s_oneValue[0];
            }

            EditorGUI.showMixedValue = mixedBefore;
            EditorGUI.indentLevel = indent;
            EditorGUI.EndProperty();
        }

        // ---------- Text Transitions ----------

        /// <summary>
        /// The second part of the component: what the shape's button states do to the labels on and
        /// under it. It is Selectable-driven, so it only exists once one is assigned, and it is
        /// authored one shape at a time, since two shapes have two different sets of labels.
        /// </summary>
        void DrawTextTransitionsSection(bool hasSelectable, bool single)
        {
            if (!hasSelectable) return;

            UIShapeGUI.Separator();
            EditorGUILayout.LabelField(UIShapeGUI.TextTitle, EditorStyles.boldLabel);

            // A label belongs to one shape, so two selections have two different sets of them and
            // no row could write both. The header stays so the section does not look missing.
            if (!single)
            {
                EditorGUILayout.HelpBox("Text Transitions are set up on one shape at a time.",
                    MessageType.Info);
                return;
            }

            // Nothing to author without labels, so the tabs would only be a second way to switch the
            // state above - they appear with the first label.
            if (!CollectTextLabels())
            {
                EditorGUILayout.HelpBox(NoTextLabelsMessage, MessageType.Info);
                return;
            }

            // A copy of the state tabs, so the labels can be authored without scrolling back to the
            // top. It is the same two fields, so the two bars always show the same state; its markers
            // flag the labels' authoring, while the top bar's flag the shape's own.
            DrawTabBar(textMarkers: true);
            EditorGUILayout.Space(4f);

            DrawTextLabelModules();
        }

    #if UISHAPES_TMP
        // rebuilt every pass, which is what keeps the modules in step with labels being added and removed
        static readonly List<TMPro.TextMeshProUGUI> s_textList = new List<TMPro.TextMeshProUGUI>();
        // every shape under the same root, for the "more than one shape drives this label" warning
        static readonly List<UIShape> s_shapeScratch = new List<UIShape>();
        // expanded label modules, by label instance ID. A shape can have a long list, so they start
        // collapsed; a HashSet keeps the state across repaints and reselection like the effect modules.
        static readonly HashSet<UIShapeObjectId> s_textExpanded = new HashSet<UIShapeObjectId>();

        // Rows the shape holds no data for are drawn from this throwaway object: the Normal tab (which
        // is the label's own look) and any label nobody has authored yet. Refilled from the label
        // before each module, so a value typed into one module can never show up in the next.
        class TextScratch : ScriptableObject
        {
            public TextStateSettings state = new TextStateSettings();
        }

        [System.NonSerialized] SerializedObject _textScratch;

        SerializedProperty ScratchBlock(TextStateSettings defaults)
        {
            if (_textScratch == null || _textScratch.targetObject == null)
            {
                var so = ScriptableObject.CreateInstance<TextScratch>();
                so.hideFlags = HideFlags.HideAndDontSave;
                _textScratch = new SerializedObject(so);
            }
            ((TextScratch)_textScratch.targetObject).state = defaults;
            _textScratch.Update();
            return _textScratch.FindProperty(nameof(TextScratch.state));
        }

        /// <summary>
        /// What an un-overridden row on this tab actually resolves to, which is what the row has to
        /// show. On the Off tabs that is the label's own value, but an On state falls back the way the
        /// runtime does: On/Normal where it overrides the row, else the matching Off state, else the
        /// label. Without this an On-state row read back the label's own value while the running shape
        /// used the inherited one.
        /// </summary>
        TextStateSettings InheritedDefaults(SerializedProperty entry, int slot, TextStateSettings own)
        {
            if (entry == null || slot <= OnNormalSlot) return own;
            Overlay(own, StateBlock(entry, slot - OnNormalSlot)); // the matching Off state
            Overlay(own, StateBlock(entry, OnNormalSlot));        // On/Normal, which wins over it
            return own;
        }

        // Copies the rows a block overrides onto the running defaults, leaving the rest alone.
        static void Overlay(TextStateSettings d, SerializedProperty block)
        {
            if (block == null) return;
            if (Bool(block, nameof(TextStateSettings.tintOverride)))
                d.tint = block.FindPropertyRelative(nameof(TextStateSettings.tint)).colorValue;
            if (Bool(block, nameof(TextStateSettings.fontStyleOverride)))
            {
                d.bold = Bool(block, nameof(TextStateSettings.bold));
                d.italic = Bool(block, nameof(TextStateSettings.italic));
                d.underline = Bool(block, nameof(TextStateSettings.underline));
                d.strikethrough = Bool(block, nameof(TextStateSettings.strikethrough));
                d.lowercase = Bool(block, nameof(TextStateSettings.lowercase));
                d.uppercase = Bool(block, nameof(TextStateSettings.uppercase));
                d.smallcaps = Bool(block, nameof(TextStateSettings.smallcaps));
            }
            if (Bool(block, nameof(TextStateSettings.spacingOverride)))
                d.spacing = block.FindPropertyRelative(nameof(TextStateSettings.spacing)).vector4Value;
            if (Bool(block, nameof(TextStateSettings.offsetOverride)))
                d.offset = block.FindPropertyRelative(nameof(TextStateSettings.offset)).vector2Value;
            if (Bool(block, nameof(TextStateSettings.rotationOverride)))
                d.rotation = block.FindPropertyRelative(nameof(TextStateSettings.rotation)).floatValue;
            if (Bool(block, nameof(TextStateSettings.scaleOverride)))
                d.scale = block.FindPropertyRelative(nameof(TextStateSettings.scale)).vector2Value;
        }

        static bool Bool(SerializedProperty block, string name)
        {
            SerializedProperty p = block.FindPropertyRelative(name);
            return p != null && p.boolValue;
        }

        /// <summary>
        /// The label's OWN look, as a settings block. This is what the Normal tab shows and what an
        /// un-overridden row resets to, so the inspector always reads back what the label really is.
        /// The three transform rows are changes on top of the Rect Transform, so their default is
        /// "no change" rather than the label's current position.
        /// </summary>
        static TextStateSettings LabelDefaults(TMPro.TextMeshProUGUI text)
        {
            TMPro.FontStyles style = text.fontStyle;
            return new TextStateSettings
            {
                tint = text.color,
                bold = (style & TMPro.FontStyles.Bold) != 0,
                italic = (style & TMPro.FontStyles.Italic) != 0,
                underline = (style & TMPro.FontStyles.Underline) != 0,
                strikethrough = (style & TMPro.FontStyles.Strikethrough) != 0,
                lowercase = (style & TMPro.FontStyles.LowerCase) != 0,
                uppercase = (style & TMPro.FontStyles.UpperCase) != 0,
                smallcaps = (style & TMPro.FontStyles.SmallCaps) != 0,
                spacing = new Vector4(text.characterSpacing, text.wordSpacing,
                    text.lineSpacing, text.paragraphSpacing)
            };
        }

        const string NoTextLabelsMessage = "No text labels found on or under this shape.";

        /// <summary>
        /// Fills s_textList with every label under the shape, plus any it still drives that has since
        /// been moved out - otherwise that authoring would keep running with nothing in the inspector
        /// to switch off. Rebuilt every pass, which is what keeps the modules in step with the
        /// hierarchy. Returns false when there is nothing to author.
        /// </summary>
        bool CollectTextLabels()
        {
            UIShape shape = Image;
            if (shape == null) return false;

            shape.GetComponentsInChildren(true, s_textList);
            SerializedProperty labels = serializedObject.FindProperty(nameof(UIShape.textLabels));
            for (int i = 0; labels != null && i < labels.arraySize; i++)
            {
                var label = EntryLabel(labels.GetArrayElementAtIndex(i)) as TMPro.TextMeshProUGUI;
                if (label != null && !s_textList.Contains(label)) s_textList.Add(label);
            }
            return s_textList.Count > 0;
        }

        void DrawTextLabelModules()
        {
            int slot = CurrentSlot;
            SerializedProperty labels = serializedObject.FindProperty(nameof(UIShape.textLabels));

            if (slot == 0)
                EditorGUILayout.HelpBox(
                    "Normal is each label's own look. Pick another state tab to change what these " +
                    "labels do while the shape is highlighted, pressed, selected or disabled.",
                    MessageType.Info);

            for (int i = 0; i < s_textList.Count; i++)
            {
                TMPro.TextMeshProUGUI text = s_textList[i];
                if (text != null) DrawTextLabelModule(text, labels, slot);
            }
        }

        void DrawTextLabelModule(TMPro.TextMeshProUGUI text, SerializedProperty labels, int slot)
        {
            SerializedProperty entry = FindEntry(labels, text);
            SerializedProperty block = StateBlock(entry, slot);

            UIShapeObjectId id = UIShapeObjectId.Of(text);
            bool expanded = s_textExpanded.Contains(id);
            bool driving = slot > 0 && block != null && BlockIsDriving(text, slot);

            bool shown = UIShapeGUI.ModuleHeader(text.gameObject.name, ref expanded,
                TextLabelIcon(text), driving);
            if (expanded) s_textExpanded.Add(id); else s_textExpanded.Remove(id);
            if (!shown) return;

            if (driving && OtherShapeDrives(text, slot))
                EditorGUILayout.HelpBox(
                    "Another UI Shape drives this label in the same state. Only one of them will, so " +
                    "change it back on one of the two shapes.", MessageType.Warning);

            // Normal is the label's own look, so its rows show the label's real values read-only; a
            // label the user has not authored yet has no block, so it is drawn from the scratch object
            // (also the label's own values) until they change something, which creates the entry.
            bool normal = slot == 0;
            TextStateSettings defaults = InheritedDefaults(entry, slot, LabelDefaults(text));
            SerializedProperty draw = !normal && block != null ? block : ScratchBlock(defaults);
            if (UIShapeGUI.DrawTextLabelSettings(draw, defaults, !normal) && !normal && block == null)
                MaterializeEntry(text, slot, draw);
        }

        // The blue T, straight off the component, so the module reads as a text label at a glance.
        static Texture TextLabelIcon(TMPro.TextMeshProUGUI text) =>
            EditorGUIUtility.ObjectContent(text, typeof(TMPro.TextMeshProUGUI)).image;

        bool BlockIsDriving(TMPro.TextMeshProUGUI text, int slot)
        {
            UIShape shape = Image;
            if (shape == null || shape.textLabels == null) return false;
            for (int i = 0; i < shape.textLabels.Count; i++)
            {
                TextLabelSettings e = shape.textLabels[i];
                if (e == null || e.label != text || e.states == null || slot >= e.states.Length) continue;
                return e.states[slot] != null && e.states[slot].IsDriving();
            }
            return false;
        }

        /// <summary>
        /// The user just changed a setting on a label that had no entry yet: create one and move the
        /// value they typed into it. Editing the scratch object first is what keeps the shape's data
        /// (and the scene's dirty flag) untouched for labels nobody has authored.
        /// </summary>
        void MaterializeEntry(TMPro.TextMeshProUGUI text, int slot, SerializedProperty scratch)
        {
            scratch.serializedObject.ApplyModifiedProperties();

            SerializedProperty entry = CreateEntry(text);
            SerializedProperty block = StateBlock(entry, slot);
            if (block == null) return;

            foreach (SerializedProperty it in UIShapeStyleSync.Children(scratch))
            {
                SerializedProperty dst = block.FindPropertyRelative(it.name);
                if (dst != null) dst.boxedValue = it.boxedValue;
            }
        }

        static Object EntryLabel(SerializedProperty entry) =>
            entry?.FindPropertyRelative(nameof(TextLabelSettings.label))?.objectReferenceValue;

        static SerializedProperty FindEntry(SerializedProperty labels, Object text)
        {
            for (int i = 0; labels != null && i < labels.arraySize; i++)
            {
                SerializedProperty entry = labels.GetArrayElementAtIndex(i);
                if (EntryLabel(entry) == text) return entry;
            }
            return null;
        }

        static SerializedProperty StateBlock(SerializedProperty entry, int slot)
        {
            if (entry == null || slot < 0) return null;
            SerializedProperty states = entry.FindPropertyRelative(nameof(TextLabelSettings.states));
            return states != null && slot < states.arraySize ? states.GetArrayElementAtIndex(slot) : null;
        }

        /// <summary>
        /// Adds an entry for a label, on the object rather than through SerializedProperty: resizing a
        /// serialized array default-constructs its blocks, which would leave the size factor at 0 and
        /// the color black instead of the neutral values the whole model is built on.
        /// </summary>
        SerializedProperty CreateEntry(TMPro.TextMeshProUGUI text)
        {
            // flush what the pass has edited so far, or Update() below would throw it away
            serializedObject.ApplyModifiedProperties();

            UIShape shape = Image;
            Undo.RecordObject(shape, "Text Transitions");
            if (shape.textLabels == null) shape.textLabels = new List<TextLabelSettings>();

            TextLabelSettings entry = null;
            for (int i = 0; i < shape.textLabels.Count; i++)
                if (shape.textLabels[i] != null && shape.textLabels[i].label == text)
                    entry = shape.textLabels[i];
            if (entry == null) shape.textLabels.Add(entry = new TextLabelSettings { label = text });
            entry.State(0); // builds the ten blocks with their neutral defaults
            EditorUtility.SetDirty(shape);

            serializedObject.Update();
            return FindEntry(serializedObject.FindProperty(nameof(UIShape.textLabels)), text);
        }

        /// <summary>
        /// True when another UI Shape in the same hierarchy also drives this label in this state. Two
        /// shapes may list the same label - the user picks them explicitly - but only one can write it,
        /// so the overlap is worth flagging where they authored it.
        /// </summary>
        bool OtherShapeDrives(TMPro.TextMeshProUGUI text, int slot)
        {
            UIShape self = Image;
            if (self == null) return false;

            self.transform.root.GetComponentsInChildren(true, s_shapeScratch);
            for (int i = 0; i < s_shapeScratch.Count; i++)
            {
                UIShape other = s_shapeScratch[i];
                if (other == null || other == self || other.textLabels == null) continue;
                for (int e = 0; e < other.textLabels.Count; e++)
                {
                    TextLabelSettings entry = other.textLabels[e];
                    if (entry == null || entry.label != text || entry.states == null) continue;
                    if (slot < entry.states.Length && entry.states[slot] != null
                        && entry.states[slot].IsDriving()) return true;
                }
            }
            return false;
        }
    #else
        const string NoTextLabelsMessage = "Text Transitions need the TextMeshPro package.";

        bool CollectTextLabels() => false;
        void DrawTextLabelModules() { }
    #endif

        void DrawProgressAndMasking()
        {
            SerializedProperty progress = serializedObject.FindProperty(nameof(UIShape.progress));
            if (UIShapeGUI.DrawHeader("Progress", ref s_progressExpanded, progress))
            {
                bool on = progress.boolValue || progress.hasMultipleDifferentValues;
                EditorGUI.indentLevel++;
                using (new EditorGUI.DisabledScope(!on))
                {
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty(nameof(UIShape.progressAmount)), new GUIContent("Amount",
                            "How much of the shape is shown, from 0 to 1."));
                    SerializedProperty method = serializedObject.FindProperty(nameof(UIShape.progressMethod));
                    EditorGUILayout.PropertyField(method, new GUIContent("Method",
                        "Linear: a straight wipe along one edge. Radial: a sweep around the " +
                        "center, like a clock."));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty(nameof(UIShape.progressOrigin)), new GUIContent("Origin",
                            "Linear: the edge the shape fills from. Radial: the angle the sweep " +
                            "starts at."));
                    if (!method.hasMultipleDifferentValues
                        && (ProgressMethod)method.enumValueIndex == ProgressMethod.Radial)
                        EditorGUILayout.PropertyField(
                            serializedObject.FindProperty(nameof(UIShape.progressClockwise)),
                            new GUIContent("Clockwise",
                                "Sweep clockwise instead of counter-clockwise."));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty(nameof(UIShape.progressTargets)), new GUIContent("Targets",
                            "Which effects the wipe trims. Unticked effects always draw in full."));
                }
                EditorGUI.indentLevel--;
            }
            
            // Masking is a foldout with no enable checkbox (like the Shape module) - the mode dropdown is
            // the on/off, not a bool.
            SerializedProperty maskingMode = serializedObject.FindProperty(nameof(UIShape.maskingMode));
            // Two different questions. Which rows the mode owns needs only one AGREED mode, so a
            // whole selection on Soft still gets Padding and Softness. Only the component lookup
            // below needs one object.
            bool uniformMask = !maskingMode.hasMultipleDifferentValues;
            bool singleObject = !serializedObject.isEditingMultipleObjects;
            var maskMode = (MaskingMode)maskingMode.enumValueIndex;

            // A stencil / rect clip on the same object fights the soft clip rather than stacking with
            // it: adoption turns Maskable off on the children the soft mask clips, so those escape the
            // hard clip entirely, while everything it doesn't adopt (custom-material Images, other
            // Graphics) is still cut to the hard rectangle - two different mask shapes on one object.
            // Resolved before the header so the same text drives its warning icon and the box below.
            Mask hardMask = singleObject ? Image.GetComponent<Mask>() : null;
            RectMask2D rectMask = singleObject ? Image.GetComponent<RectMask2D>() : null;
            string maskClash = null;
            if (uniformMask && maskMode == MaskingMode.Soft && (hardMask != null || rectMask != null))
            {
                maskClash = (hardMask != null && rectMask != null ? "Mask and RectMask2D components are"
                    : hardMask != null ? "A Mask component is" : "A RectMask2D component is")
                    + " also on this GameObject. Remove it, or switch Masking to 'Simple'.";
            }

            if (UIShapeGUI.DrawHeader("Masking", ref s_maskingExpanded, null, warning: maskClash,
                    icon: UIShapeGUI.MaskingIcon))
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(UIShape.maskable)));
                // "Masking Mode" under the Masking header repeats itself; the row is just "Mode"
                EditorGUILayout.PropertyField(maskingMode, new GUIContent("Mode", maskingMode.tooltip));
                if (uniformMask)
                {
                    // The Mask lookup is single-object, so a selection cannot tell whether one is
                    // already there and says nothing rather than asking for a second.
                    if (maskMode == MaskingMode.Simple)
                    {
                        if (singleObject && hardMask == null && rectMask == null)
                            EditorGUILayout.HelpBox("Simple mode: add a Mask component to this GameObject and keep Fill " +
                                "enabled: the fill becomes the mask shape. Hard edges (stencil).", MessageType.Info);
                    }
                    else if (maskMode == MaskingMode.Soft)
                    {
                        if (maskClash != null)
                        {
                            EditorGUILayout.HelpBox(maskClash, MessageType.Warning);
                            EditorGUILayout.Space(2f);
                        }

                        // Padding / softness only mean anything for the analytic soft clip - Simple mode
                        // is a stencil cut of the fill, which has neither.
                        DrawSideVector(serializedObject.FindProperty(nameof(UIShape.maskingPadding)),
                            "Padding", "Inset of the clip area per side, in canvas units. Negative values " +
                            "expand it past the shape's rect so children can spill out.");
                        DrawSideVector(serializedObject.FindProperty(nameof(UIShape.maskingSoftness)),
                            "Softness", "Distance the clip fades out over, per side, in canvas units. " +
                            "0 leaves that side a hard (anti-aliased) edge.", true);
                        EditorGUILayout.Space(2f);
                        EditorGUILayout.HelpBox("Soft mode: anti-aliased rounded clip of child Images, RawImages, UI " +
                            "Shapes and TMP text, with no stencil or RenderTexture. Remove any Unity Mask on this object. " +
                            "Children scrolled fully out of view are culled. One soft mask at a time; use Simple for " +
                            "nested masks, rotated masks, or custom-material children.", MessageType.Info);
                    }
                }
                EditorGUI.indentLevel--;
            }
        }

        // Push the previewed state's look through the component's editor-preview channel. The serialized
        // fields keep their true base values throughout - the preview only layers onto the composed
        // output - so there is no window in which a save, a domain reload or entering play mode could
        // capture the previewed mix as the base.
        void EndInspectorPass()
        {
            // While the player runs it owns the channel, and its own tick pushes each frame's blend.
            if (_previewSlot < 0 || _playing || Application.isPlaying) return;

            // Each selected shape composes it, and every shape sharing its Selectable with it, so
            // whole controls preview at once. The slot goes with it because Text Transitions are
            // authored per label rather than in the style.
            ForEachTarget(s => s.SetEditorPreviewSlot(_previewSlot));
            EditorApplication.QueuePlayerLoopUpdate();
        }

        void EndPreview()
        {
            bool wasPlaying = _playing;
            StopTransitionPlayer();
            // A player started on the Normal tab holds the channel with no previewed slot, so the
            // slot alone cannot decide whether there is anything to clear.
            if (_previewSlot < 0 && !wasPlaying) return;
            _previewSlot = -1;

            ForEachTarget(s => s.ClearEditorPreview());
            // EndPreview also runs from lifecycle hooks (scene save, assembly reload, play-mode
            // enter, deselect) where touching the hierarchy is unsafe, so only request a repaint
            // here.
            SceneView.RepaintAll();
            EditorApplication.QueuePlayerLoopUpdate();
        }

        // ---------- transition player ----------

        static string SlotName(int slot) => slot < OnNormalSlot
            ? StateTitles[slot] : "On/" + StateTitles[slot - OnNormalSlot];

        // Green so the player reads as a control rather than as more settings. GUI.backgroundColor
        // multiplies, so one pair of values suits both skins' help-box grey.
        static Color PreviewBoxTint => EditorGUIUtility.isProSkin
            ? new Color(0.60f, 1.00f, 0.66f) : new Color(0.74f, 1.00f, 0.76f);

        static GUIContent s_playIcon;
        static GUIContent PlayIcon => PlayButton(ref s_playIcon,
            "Show the state on the left for half a second, then play the transition into this state.");

        // a play button with its own tooltip, made once into its cache field
        static GUIContent PlayButton(ref GUIContent cache, string tip)
        {
            if (cache != null) return cache;
            // IconContent hands back a shared object, so copy the image rather than retagging it
            Texture image = EditorGUIUtility.IconContent("PlayButton")?.image;
            return cache = image != null ? new GUIContent(image, tip) : new GUIContent("\u25B6", tip);
        }

        /// <summary>The same choice PickVolume and PickPitch make, read off the serialized block.</summary>
        static float PickSoundValue(SerializedProperty block, string fixedName, string randomName,
            string minName, string maxName)
        {
            SerializedProperty random = block.FindPropertyRelative(randomName);
            if (!random.boolValue || random.hasMultipleDifferentValues)
                return block.FindPropertyRelative(fixedName).floatValue;
            return Random.Range(block.FindPropertyRelative(minName).floatValue,
                block.FindPropertyRelative(maxName).floatValue);
        }

        static GUIContent s_soundPlayIcon;
        static GUIContent SoundPlayIcon => PlayButton(ref s_soundPlayIcon,
            "Hear this state's clip with its volume and pitch. Press it again to hear the " +
            "randomization. The Game view's Mute Audio button silences it.");

        /// <summary>
        /// "Preview: [this state] [play]", drawn at the foot of the Sound module. Auditions the clip
        /// with the settings above it, so the user can set volume and pitch by ear.
        /// </summary>
        void DrawSoundPlayer(int slot, SerializedProperty block)
        {
            EditorGUILayout.Space(5f);
            Color background = GUI.backgroundColor;
            using (new EditorGUILayout.HorizontalScope())
            {
                // A layout group ignores indentLevel, so the box is stepped in by hand, exactly as
                // the transition player's is.
                GUILayout.Space(EditorGUI.indentLevel * 15f);
                GUI.backgroundColor = PreviewBoxTint;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUI.backgroundColor = background; // tint the box, not the controls inside it
                    GUILayout.Label("Preview");
                    GUILayout.FlexibleSpace();
                    GUILayout.Label(SlotName(slot), EditorStyles.boldLabel);
                    GUILayout.Space(8f);

                    var clip = block.FindPropertyRelative(nameof(UIShapeStateSound.clip))
                        .objectReferenceValue as AudioClip;
                    using (new EditorGUI.DisabledScope(clip == null))
                        if (GUILayout.Button(SoundPlayIcon, EditorStyles.miniButton, GUILayout.Width(28f)))
                            // Read back through the properties, not off the component: an edit made
                            // in this pass is not applied to the object until the pass ends, so the
                            // preview would play the values from before the drag.
                            UIShapeSoundPreview.Play(clip,
                                PickSoundValue(block, nameof(UIShapeStateSound.volume),
                                    nameof(UIShapeStateSound.volumeRandom),
                                    nameof(UIShapeStateSound.volumeMin),
                                    nameof(UIShapeStateSound.volumeMax)),
                                PickSoundValue(block, nameof(UIShapeStateSound.pitch),
                                    nameof(UIShapeStateSound.pitchRandom),
                                    nameof(UIShapeStateSound.pitchMin),
                                    nameof(UIShapeStateSound.pitchMax)));
                }
            }
        }

        /// <summary>
        /// "Preview: [from state] to [this state] [play]", drawn at the foot of the Transition module.
        /// Plays the transition in the Scene and Game views without writing anything to the object.
        /// </summary>
        void DrawTransitionPlayer()
        {
            int toSlot = CurrentSlot;
            RebuildFromList(toSlot, AllToggles ? UIShape.StateSlotCount : UIShape.OnNormalSlot);
            if (_fromSlots.Length == 0) return;

            Color background = GUI.backgroundColor;
            using (new EditorGUILayout.HorizontalScope())
            {
                // A layout group ignores indentLevel, so the box is stepped in by hand to sit inside
                // the module rather than starting level with its header.
                GUILayout.Space(EditorGUI.indentLevel * 15f);
                GUI.backgroundColor = PreviewBoxTint;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUI.backgroundColor = background; // tint the box, not the controls inside it
                    // GUILayout.Label ignores indentLevel, so the text can never be clipped by it
                    GUILayout.Label(_shapes.Length > PlayerTargetCap
                        ? new GUIContent("Preview", "Too many shapes are selected to animate " +
                            "together, so this plays on the first one only.")
                        : new GUIContent("Preview"));
                    GUILayout.FlexibleSpace(); // the two states sit together, next to the button

                    int index = System.Array.IndexOf(_fromSlots, _fromSlot);
                    if (index < 0) index = 0;
                    index = EditorGUILayout.Popup(index, _fromNames, GUILayout.Width(128f));
                    _fromSlot = _fromSlots[index];

                    GUILayout.Label("\u2192", GUILayout.Width(16f));
                    GUILayout.Label(SlotName(toSlot), EditorStyles.boldLabel);
                    // The fields above stop where the curve box starts, so giving the button the same
                    // width to sit in lines the two states up with them.
                    const float playWidth = 28f;
                    GUILayout.Space(UIShapeEasingPreview.Size - playWidth);
                    // pressing again simply restarts, which is what makes the button safe to spam
                    if (GUILayout.Button(PlayIcon, EditorStyles.miniButton, GUILayout.Width(playWidth)))
                        StartTransitionPlayer();
                }
            }
        }

        /// <summary>
        /// The state a tab's preview starts from until the user picks another: the one a control
        /// really arrives from in play. Normal is the exception, because what it returns from depends
        /// on whether the control can hold focus at all.
        /// </summary>
        int DefaultFromSlot(int toSlot)
        {
            bool onColumn = toSlot >= OnNormalSlot;
            int state = onColumn ? toSlot - OnNormalSlot : toSlot;
            // A checked Toggle's resting look is most useful arriving from the unchecked one.
            if (onColumn && state == 0) return 0;

            // A control with navigation off never rests in Selected, so the state a click really
            // starts from, and the one the shape really returns to, is Highlighted.
            bool canSelect = AnyTarget(s => s.selectableButton != null
                                            && s.selectableButton.navigation.mode != Navigation.Mode.None);

            int from;
            switch (state)
            {
                case 1: from = 0; break;                 // Highlighted <- Normal
                case 2: from = canSelect ? 3 : 1; break; // Pressed <- Selected, else Highlighted
                case 3: from = 0; break;                 // Selected <- Normal
                case 4: from = 0; break;                 // Disabled <- Normal
                default: from = canSelect ? 3 : 1; break; // Normal <- Selected, else Highlighted
            }
            return onColumn ? OnNormalSlot + from : from;
        }

        // every state except the one being transitioned INTO, which would show nothing happening
        void RebuildFromList(int toSlot, int count)
        {
            if (_fromNames != null && _fromListTo == toSlot && _fromListCount == count) return;
            bool tabChanged = _fromListTo != toSlot;
            _fromListTo = toSlot;
            _fromListCount = count;

            _fromNames = new string[count - 1];
            _fromSlots = new int[count - 1];
            int n = 0;
            for (int slot = 0; slot < count; slot++)
            {
                if (slot == toSlot) continue;
                _fromSlots[n] = slot;
                _fromNames[n] = SlotName(slot);
                n++;
            }
            // A pick sticks while the user stays on the tab; moving to another tab takes its default.
            if (tabChanged) _fromSlot = DefaultFromSlot(toSlot);
            if (System.Array.IndexOf(_fromSlots, _fromSlot) < 0) _fromSlot = _fromSlots[0];
        }

        void StartTransitionPlayer()
        {
            if (_shapes.Length == 0) return;
            if (_playDurations.Length != _shapes.Length)
            {
                _playDurations = new float[_shapes.Length];
                _playMethods = new EasingMethod[_shapes.Length];
                _playStrengths = new int[_shapes.Length];
            }

            _playCount = _shapes.Length > PlayerTargetCap ? 1 : _shapes.Length;
            int slot = CurrentSlot;
            for (int i = 0; i < _playCount; i++)
            {
                if (_shapes[i] == null) continue;
                _shapes[i].EditorSlotTiming(slot, out _playDurations[i], out _playMethods[i],
                    out _playStrengths[i]);
            }

            _playStart = EditorApplication.timeSinceStartup;
            _playing = true;
            EditorApplication.update -= TransitionPlayerTick; // never stack a second subscription
            EditorApplication.update += TransitionPlayerTick;
        }

        void StopTransitionPlayer()
        {
            if (!_playing) return;
            _playing = false;
            EditorApplication.update -= TransitionPlayerTick;
        }

        void TransitionPlayerTick()
        {
            if (!_playing || Application.isPlaying) { EndPreview(); return; }

            int toSlot = CurrentSlot;
            double elapsed = EditorApplication.timeSinceStartup - _playStart;
            bool anyShape = false, allDone = true;

            for (int i = 0; i < _playCount; i++)
            {
                UIShape shape = _shapes[i];
                if (shape == null) continue;
                anyShape = true;

                if (elapsed < PreviewHoldSeconds)
                {
                    shape.SetEditorPreviewSlot(_fromSlot);
                    allDone = false;
                    continue;
                }

                // The state being entered owns the fade, exactly as it does at runtime.
                float raw = _playDurations[i] <= 0f
                    ? 1f
                    : Mathf.Clamp01((float)(elapsed - PreviewHoldSeconds) / _playDurations[i]);
                float over = _playMethods[i] == EasingMethod.Linear
                    ? raw
                    : UIShapeEasing.Evaluate(_playMethods[i], _playStrengths[i], raw);
                shape.SetEditorPreviewBlend(_fromSlot, toSlot, Mathf.Clamp01(over), over);
                if (raw < 1f) allDone = false;
            }

            if (!anyShape) { EndPreview(); return; }

            // Shapes can fade at different speeds, so the run ends with the slowest of them.
            if (allDone)
            {
                StopTransitionPlayer();
                // On a state tab the tab's own preview takes over and matches what was just
                // reached. On the Normal tab nothing else drives the channel, so release it.
                if (_previewSlot < 0)
                    for (int i = 0; i < _playCount; i++)
                        if (_shapes[i] != null) _shapes[i].ClearEditorPreview();
            }

            SceneView.RepaintAll();
            EditorApplication.QueuePlayerLoopUpdate();
            Repaint();
        }

    }
}
