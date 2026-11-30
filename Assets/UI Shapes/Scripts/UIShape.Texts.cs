using System.Collections.Generic;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// What one state does to one label. Each ROW carries its own override flag, like every other
    /// state override in the inspector: an un-overridden row says nothing and the label keeps its own
    /// setting, and unticking one puts its values back to the label's own.
    /// </summary>
    /// <remarks>
    /// Color, font style and spacing are ABSOLUTE - a state sets what the label is, and the Normal tab
    /// shows what the label itself holds. Offset, rotation and scale are the exception: like the
    /// shape's own Transform module they are changes ON TOP of the Rect Transform, so a label can
    /// still be laid out and every state keeps working.
    /// </remarks>
    [System.Serializable]
    internal class TextStateSettings
    {
        public bool tintOverride;
        public Color tint = Color.white;

        public bool fontStyleOverride;  // one flag for the whole button row
        public bool bold, italic, underline, strikethrough;
        // The three cases are exclusive bits of one FontStyles field, so at most one is ever set.
        public bool lowercase, uppercase, smallcaps;

        public bool spacingOverride;
        public Vector4 spacing;  // character, word, line, paragraph

        public bool offsetOverride;
        public Vector2 offset;
        public bool rotationOverride;
        public float rotation;
        public bool scaleOverride;
        public Vector2 scale = Vector2.one;

        /// <summary>Does this block say anything at all, i.e. does the state drive the label?</summary>
        internal bool IsDriving() => tintOverride || fontStyleOverride || spacingOverride
                                     || offsetOverride || rotationOverride || scaleOverride;
    }

    /// <summary>One label the shape drives, and what each of its states does to it.</summary>
    [System.Serializable]
    internal class TextLabelSettings
    {
        /// <summary>
        /// The TextMeshProUGUI. Typed as Component so the data still serializes in a project without
        /// the TextMeshPro package, where the whole feature compiles out but must not be lost.
        /// </summary>
        public Component label;

        /// <summary>
        /// Indexed by the inspector's slot map: 0 Normal, 1-4 the Off states, 5 On/Normal, 6-9 the On
        /// states. Slot 0 is never written - Normal is the label's own look - and exists only so the
        /// read-only Normal rows have something to draw.
        /// </summary>
        public TextStateSettings[] states;

        /// <summary>The block for a slot, creating the array if this entry has never been authored.</summary>
        internal TextStateSettings State(int slot)
        {
            states = UIShape.GrowStore(states, _ => new TextStateSettings());
            return states[slot];
        }

        /// <summary>True when any state actually drives this label, i.e. the shape has to claim it.</summary>
        internal bool AnyDriving()
        {
            if (states == null) return false;
            for (int i = 1; i < states.Length; i++)     // slot 0 is Normal: the label's own look
                if (states[i] != null && states[i].IsDriving()) return true;
            return false;
        }
    }

    /// <summary>
    /// Text Transitions: applies the shape's Selectable state to the TextMeshPro labels it drives, so
    /// a button whose fill inverts on hover can invert its label with it.
    /// </summary>
    /// <remarks>
    /// What fades and what snaps is decided by what the change costs:
    /// - The TINT and the TRANSFORM cross-fade with the shape. The tint is written straight into the
    ///   generated vertex colours and pushed with UpdateVertexData(Colors32), which skips the parse,
    ///   the layout and the mesh rebuild that TMP_Text.color would force; the transform is a plain
    ///   Rect Transform write and costs TMP nothing at all.
    /// - The FONT STYLE and the SPACING snap. Both go through TMP properties that regenerate the text
    ///   (a full re-parse, layout and mesh rebuild, plus any layout group above it), which is fine
    ///   once per state change and not fine every frame of a fade. The style bits could not be
    ///   interpolated anyway.
    ///
    /// Everything written here is a SERIALIZED field of the label or its Rect Transform, so an owned
    /// value would be written into the scene or prefab on the next save and become the label's new
    /// baseline for good - the same hazard adoption has with `maskable`. The authored values are
    /// captured on the first write, handed back on release, and handed back across every save (see
    /// SetTextsSuspended).
    /// </remarks>
    public partial class UIShape
    {
    #if UISHAPES_TMP
        // The font style bits a state can drive. Anything else the label uses (superscript, highlight)
        // is left exactly as authored, which is why the style is masked in rather than assigned.
        const TMPro.FontStyles ManagedFontStyles =
            TMPro.FontStyles.Bold | TMPro.FontStyles.Italic | TMPro.FontStyles.Underline
            | TMPro.FontStyles.Strikethrough | TMPro.FontStyles.LowerCase | TMPro.FontStyles.UpperCase
            | TMPro.FontStyles.SmallCaps;

        // One claimed label plus everything needed to give it back exactly as it was.
        class TextTarget
        {
            internal TextLabelSettings entry;
            internal TMPro.TextMeshProUGUI text;
            // true while the label holds OUR values and we owe it its own back
            internal bool owned;
            // the label's OWN values, captured on the first write and valid while owned. While owned
            // they are NOT re-read: reading back would fold our own change in and compound it.
            internal TMPro.FontStyles authoredStyle;
            internal Color authoredColor;
            internal Vector4 authoredSpacing;
            internal Vector2 authoredPosition;
            internal float authoredRotation;
            internal Vector3 authoredScale;
            internal Color32[][] baseColors;           // per material, captured after each regeneration
            internal bool hasBaseColors;
            // what is currently on the label, so a state that changes nothing writes nothing
            internal ResolvedText applied;
        }

        /// <summary>What a state asks of one label, after the chain has been walked.</summary>
        struct ResolvedText
        {
            internal bool tintSet;
            internal Color tint;
            internal bool styleSet;
            internal TMPro.FontStyles style;        // absolute, over the managed bits only
            internal bool spacingSet;
            internal Vector4 spacing;               // character, word, line, paragraph
            internal bool offsetSet, rotationSet, scaleSet;
            internal Vector2 offset;
            internal float rotation;
            internal Vector2 scale;

            internal static ResolvedText Neutral => new ResolvedText { scale = Vector2.one };

            internal bool IsNeutral => !tintSet && !styleSet && !spacingSet
                                       && !offsetSet && !rotationSet && !scaleSet;

            internal bool Equals(ResolvedText o) =>
                tintSet == o.tintSet && tint == o.tint
                && styleSet == o.styleSet && style == o.style
                && spacingSet == o.spacingSet && spacing == o.spacing
                && offsetSet == o.offsetSet && offset == o.offset
                && rotationSet == o.rotationSet && rotation == o.rotation
                && scaleSet == o.scaleSet && scale == o.scale;
        }

        [System.NonSerialized] readonly List<TextTarget> _textTargets = new List<TextTarget>();
        [System.NonSerialized] bool _textTargetsValid;
        // the slot the labels are cross-fading FROM, captured with _from when the state commits
        [System.NonSerialized] int _textFromSlot = -1;
        // set while a save is in progress: the labels are back on their own values and must stay there
        [System.NonSerialized] bool _textsSuspended;

        // claimed label -> the shape that owns it. Two shapes may legitimately hold settings for the
        // same label (there is no ownership rule in the authoring; the inspector warns instead), but
        // only ONE may ever write it: the second writer would capture the first one's applied values
        // as the label's authored baseline and corrupt it for good. First claim wins until released.
        static readonly Dictionary<TMPro.TextMeshProUGUI, UIShape> s_textOwners =
            new Dictionary<TMPro.TextMeshProUGUI, UIShape>();
        static bool s_textChangedHooked;

        /// <summary>
        /// Rebuilds the set of labels this shape drives from its authored entries. Called on enable and
        /// whenever the set can have changed; at runtime, call it after instantiating a label under the
        /// shape and authoring it.
        /// </summary>
        internal void RefreshTextTargets()
        {
            // hand the current set back before forgetting it, or a label that just left the set keeps
            // our values forever
            ReleaseTexts();
            _textTargets.Clear();
            _textTargetsValid = true;

            if (textLabels == null) return;
            for (int i = textLabels.Count - 1; i >= 0; i--)
            {
                TextLabelSettings entry = textLabels[i];
                if (entry == null || entry.label == null) { textLabels.RemoveAt(i); continue; }
                if (!entry.AnyDriving()) continue;
                var text = entry.label as TMPro.TextMeshProUGUI;
                if (text != null) _textTargets.Add(new TextTarget { entry = entry, text = text });
            }
        }

        /// <summary>Marks the claimed set stale so the next compose rebuilds it (an entry added or
        /// removed, a row ticked). Cheap: the work is deferred to the render sync point.</summary>
        internal void InvalidateTextTargets() => _textTargetsValid = false;

        /// <summary>Records which state the labels are fading away from (-1 when nothing fades).</summary>
        void SetTextFromSlot(int slot) => _textFromSlot = slot;

        /// <summary>
        /// Pushes the current state onto every claimed label, or hands one back when the state asks it
        /// for nothing. Called from ComposeOutput, beside ApplyStateTransform.
        /// </summary>
        void ApplyStateTexts()
        {
            if (_textsSuspended) return;
            if (!_textTargetsValid) RefreshTextTargets();
            if (_textTargets.Count == 0) return;

            int slot = CurrentTextSlot();
            bool fading = _animating && _textFromSlot >= 0 && _textFromSlot != slot;

            for (int i = _textTargets.Count - 1; i >= 0; i--)
            {
                TextTarget target = _textTargets[i];
                if (target.text == null) { _textTargets.RemoveAt(i); continue; }

                ResolvedText r = Resolve(target.entry, slot);

                // the state changes nothing about this label (which is what Normal looks like): hand it
                // back rather than writing its own values over the top of themselves
                if (r.IsNeutral && !fading) { ReleaseText(target); continue; }
                if (!target.owned && !TakeText(target)) continue;   // another shape got there first
                if (fading) r = Blend(Resolve(target.entry, _textFromSlot), r, _t, target);
                if (target.applied.Equals(r)) continue;             // unchanged: touch nothing

                ApplyMetrics(target, r);
                ApplyTransform(target, r);
                // after the metrics: they regenerate the text, which rewrites the colours
                if (r.tintSet) WriteTint(target, r.tint);
                else RestoreColors(target);

                target.applied = r;
            }
        }

        /// <summary>
        /// Which block of a label's authoring is in force. Mirrors the inspector's slot map, and the
        /// editor's previewed tab replaces it so a state tab shows on the real labels.
        /// </summary>
        int CurrentTextSlot()
        {
#if UNITY_EDITOR
            if (_editorPreviewActive && _editorPreviewSlot >= 0) return _editorPreviewSlot;
            if (!Application.isPlaying) return 0;
#endif
            if (selectableButton == null || !_hasState) return 0;
            return SlotOf(_state, _stateOn);
        }

        /// <summary>
        /// Walks a label's chain for the given slot and takes the first block that OVERRIDES each row.
        /// The chain mirrors the shape's own: an On state falls back to On/Normal and then to the same
        /// Off state, and the bottom of it overrides nothing, which leaves the label as it is authored.
        /// A row is claimed whole by the first block that ticks it, exactly like a state override
        /// anywhere else in the inspector.
        /// </summary>
        ResolvedText Resolve(TextLabelSettings entry, int slot)
        {
            ResolvedText r = ResolvedText.Neutral;
            if (slot <= 0 || entry == null || entry.states == null) return r;

            Take(entry, slot, ref r);
            if (slot > OnNormalSlot)
            {
                Take(entry, OnNormalSlot, ref r);              // On/Normal
                Take(entry, slot - OnNormalSlot, ref r);       // the same Off state
            }
            return r;
        }

        // Fills in the rows this block overrides and r does not carry yet, so the first block down the
        // chain wins each row outright.
        static void Take(TextLabelSettings entry, int slot, ref ResolvedText r)
        {
            if (slot < 0 || slot >= entry.states.Length) return;
            TextStateSettings s = entry.states[slot];
            if (s == null) return;

            if (!r.tintSet && s.tintOverride) { r.tintSet = true; r.tint = s.tint; }
            if (!r.styleSet && s.fontStyleOverride) { r.styleSet = true; r.style = StyleBits(s); }
            if (!r.spacingSet && s.spacingOverride) { r.spacingSet = true; r.spacing = s.spacing; }
            if (!r.offsetSet && s.offsetOverride) { r.offsetSet = true; r.offset = s.offset; }
            if (!r.rotationSet && s.rotationOverride) { r.rotationSet = true; r.rotation = s.rotation; }
            if (!r.scaleSet && s.scaleOverride) { r.scaleSet = true; r.scale = s.scale; }
        }

        static TMPro.FontStyles StyleBits(TextStateSettings s)
        {
            TMPro.FontStyles f = 0;
            if (s.bold) f |= TMPro.FontStyles.Bold;
            if (s.italic) f |= TMPro.FontStyles.Italic;
            if (s.underline) f |= TMPro.FontStyles.Underline;
            if (s.strikethrough) f |= TMPro.FontStyles.Strikethrough;
            if (s.lowercase) f |= TMPro.FontStyles.LowerCase;
            if (s.uppercase) f |= TMPro.FontStyles.UpperCase;
            if (s.smallcaps) f |= TMPro.FontStyles.SmallCaps;
            return f;
        }

        /// <summary>
        /// Mid-transition mix. Only the color and the transform interpolate; the font style and the
        /// spacing take the target's value outright, because fading them would re-lay out the label
        /// every frame. A side that overrides nothing contributes the label's own value, so a fade
        /// into or out of a state moves from (or back to) exactly what the label holds by itself.
        /// </summary>
        static ResolvedText Blend(ResolvedText from, ResolvedText to, float t, TextTarget target)
        {
            ResolvedText r = to;

            if (from.tintSet || to.tintSet)
            {
                r.tintSet = true;
                r.tint = Color.Lerp(from.tintSet ? from.tint : target.authoredColor,
                    to.tintSet ? to.tint : target.authoredColor, t);
            }
            if (from.offsetSet || to.offsetSet)
            {
                r.offsetSet = true;
                r.offset = Vector2.Lerp(from.offset, to.offset, t);   // neutral is (0,0)
            }
            if (from.rotationSet || to.rotationSet)
            {
                r.rotationSet = true;
                r.rotation = Mathf.Lerp(from.rotation, to.rotation, t);
            }
            if (from.scaleSet || to.scaleSet)
            {
                r.scaleSet = true;
                // an un-overridden side is scale 1, which ResolvedText.Neutral already carries
                r.scale = Vector2.Lerp(from.scale, to.scale, t);
            }
            return r;
        }

        /// <summary>
        /// First write on a label: claim it, remember what to hand back, and start listening for
        /// regenerations. Returns false when another shape already owns it.
        /// </summary>
        bool TakeText(TextTarget target)
        {
            TMPro.TextMeshProUGUI text = target.text;
            if (s_textOwners.TryGetValue(text, out UIShape owner) && owner != null && owner != this)
                return false;

            target.authoredStyle = text.fontStyle;
            target.authoredColor = text.color;
            target.authoredSpacing = new Vector4(text.characterSpacing, text.wordSpacing,
                text.lineSpacing, text.paragraphSpacing);

            RectTransform rt = text.rectTransform;
            target.authoredPosition = rt.anchoredPosition;
            target.authoredRotation = rt.localEulerAngles.z;
            target.authoredScale = rt.localScale;

            CaptureColors(target);

            s_textOwners[text] = this;
            target.owned = true;
            target.applied = ResolvedText.Neutral;
            HookTextChanged();
            return true;
        }

        /// <summary>
        /// Writes the state's font style and spacing onto one label. Both are absolute: the state says
        /// what the label IS, and a row it does not override writes the label's own value straight
        /// back. TMP's setters early-out on an equal value, which is what keeps a state that only
        /// changes the color from re-laying out the text.
        /// </summary>
        static void ApplyMetrics(TextTarget target, ResolvedText r)
        {
            TMPro.TextMeshProUGUI text = target.text;

            TMPro.FontStyles style = r.styleSet
                ? (target.authoredStyle & ~ManagedFontStyles) | (r.style & ManagedFontStyles)
                : target.authoredStyle;
            text.fontStyle = style;

            Vector4 spacing = r.spacingSet ? r.spacing : target.authoredSpacing;
            text.characterSpacing = spacing.x;
            text.wordSpacing = spacing.y;
            text.lineSpacing = spacing.z;
            text.paragraphSpacing = spacing.w;
        }

        /// <summary>
        /// Moves, turns and resizes the label. These three are CHANGES on top of the Rect Transform,
        /// like the shape's own Transform module, so a label can still be positioned or laid out and
        /// every state keeps working from wherever it ends up.
        /// </summary>
        static void ApplyTransform(TextTarget target, ResolvedText r)
        {
            RectTransform rt = target.text.rectTransform;

            Vector2 position = target.authoredPosition + (r.offsetSet ? r.offset : Vector2.zero);
            float angle = target.authoredRotation + (r.rotationSet ? r.rotation : 0f);
            Vector2 scale = r.scaleSet ? r.scale : Vector2.one;
            var localScale = new Vector3(target.authoredScale.x * scale.x,
                target.authoredScale.y * scale.y, target.authoredScale.z);

            // only write on a real change: an unchanged state must not dirty the transform (which
            // would re-run layout) every frame
            if (rt.anchoredPosition != position) rt.anchoredPosition = position;
            if (rt.localScale != localScale) rt.localScale = localScale;
            Vector3 euler = rt.localEulerAngles;
            if (!Mathf.Approximately(Mathf.DeltaAngle(euler.z, angle), 0f))
                rt.localEulerAngles = new Vector3(euler.x, euler.y, angle);
        }

        // ---------- vertex colours ----------

        /// <summary>
        /// Copies the label's freshly generated vertex colours, which is what a released or
        /// un-tinted label is put back to. Runs after every regeneration, never while our own colours
        /// are on the mesh.
        /// </summary>
        static void CaptureColors(TextTarget target)
        {
            TMPro.TMP_TextInfo info = target.text.textInfo;
            if (info == null) { target.hasBaseColors = false; return; }

            int count = info.meshInfo != null ? info.meshInfo.Length : 0;
            if (target.baseColors == null || target.baseColors.Length != count)
                target.baseColors = new Color32[count][];

            for (int i = 0; i < count; i++)
            {
                Color32[] src = info.meshInfo[i].colors32;
                if (src == null) { target.baseColors[i] = null; continue; }
                Color32[] dst = target.baseColors[i];
                if (dst == null || dst.Length != src.Length) dst = target.baseColors[i] = new Color32[src.Length];
                System.Array.Copy(src, dst, src.Length);
            }
            target.hasBaseColors = true;
        }

        // UpdateVertexData dereferences the label's mesh and canvasRenderer with no null check, so it
        // throws on a label whose GameObject is inactive (its OnEnable never built them) or whose TMP
        // Awake returned early before TMP Essentials were imported. Reading the canvasRenderer PROPERTY
        // (not the field) heals it and gives something to test; a re-enable regenerates and re-tints.
        static bool CanPushVertices(TMPro.TextMeshProUGUI text)
            => text.isActiveAndEnabled && text.canvasRenderer != null;

        static void WriteTint(TextTarget target, Color tint)
        {
            TMPro.TMP_TextInfo info = target.text.textInfo;
            if (info == null || info.meshInfo == null || !CanPushVertices(target.text)) return;

            Color32 c = tint;
            for (int i = 0; i < info.meshInfo.Length; i++)
            {
                Color32[] colors = info.meshInfo[i].colors32;
                if (colors == null) continue;
                for (int v = 0; v < colors.Length; v++) colors[v] = c;
            }
            target.text.UpdateVertexData(TMPro.TMP_VertexDataUpdateFlags.Colors32);
        }

        static void RestoreColors(TextTarget target)
        {
            if (!target.hasBaseColors || target.baseColors == null) return;
            TMPro.TMP_TextInfo info = target.text.textInfo;
            if (info == null || info.meshInfo == null || !CanPushVertices(target.text)) return;

            int count = Mathf.Min(info.meshInfo.Length, target.baseColors.Length);
            for (int i = 0; i < count; i++)
            {
                Color32[] src = target.baseColors[i];
                Color32[] dst = info.meshInfo[i].colors32;
                // a regeneration we missed can have resized the mesh; the baseline is then stale and
                // TMP's own colours are already on it, so there is nothing to put back
                if (src == null || dst == null || src.Length != dst.Length) continue;
                System.Array.Copy(src, dst, src.Length);
            }
            target.text.UpdateVertexData(TMPro.TMP_VertexDataUpdateFlags.Colors32);
        }

        // ---------- regeneration hook ----------

        static void HookTextChanged()
        {
            if (s_textChangedHooked) return;
            TMPro.TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnAnyTextChanged);
            s_textChangedHooked = true;
        }

        /// <summary>
        /// TMP rewrites the vertex colours on every regeneration (a text change, a layout, an enable),
        /// so an owned label loses our tint the moment anything touches it. Re-capture the label's own
        /// colours - this is the only point where they are on the mesh - and put ours back.
        /// </summary>
        static void OnAnyTextChanged(Object obj)
        {
            var text = obj as TMPro.TextMeshProUGUI;
            if (text == null || !s_textOwners.TryGetValue(text, out UIShape shape) || shape == null) return;
            if (shape._textsSuspended) return;

            for (int i = 0; i < shape._textTargets.Count; i++)
            {
                TextTarget target = shape._textTargets[i];
                if (target.text != text || !target.owned) continue;
                CaptureColors(target);
                if (target.applied.tintSet) WriteTint(target, target.applied.tint);
                return;
            }
        }

        // ---------- release ----------

        /// <summary>Hands every claimed label its own values back.</summary>
        void ReleaseTexts()
        {
            for (int i = 0; i < _textTargets.Count; i++) ReleaseText(_textTargets[i]);
        }

        /// <summary>Hands one label its own style, spacing, transform and vertex colours back.</summary>
        static void ReleaseText(TextTarget target)
        {
            if (!target.owned) return;
            target.owned = false;
            target.applied = ResolvedText.Neutral;
            if (target.text == null) return;

            s_textOwners.Remove(target.text);
            ApplyMetrics(target, ResolvedText.Neutral);   // nothing overridden: the label's own values
            ApplyTransform(target, ResolvedText.Neutral);
            RestoreColors(target);
        }

        /// <summary>
        /// Editor-only, called from the save hooks: put the labels back on their own values for the
        /// duration of the save so an owned style, spacing or transform - all SERIALIZED fields - can
        /// never reach disk, then re-apply. Same guard the soft-clip adoption needs for `maskable`.
        /// </summary>
        internal void SetTextsSuspended(bool suspended)
        {
            if (suspended)
            {
                if (_textsSuspended) return;
                ReleaseTexts();
                _textsSuspended = true;
                _dirty = true; // recompose (and re-apply) once the save is done
            }
            else if (_textsSuspended)
            {
                _textsSuspended = false;
                _dirty = true;
            }
        }
    #else
        // No TMP package: the whole module compiles out, but textLabels still serializes so a project
        // that adds TMP back finds the user's authoring intact.
        void ApplyStateTexts() { }
        void ReleaseTexts() { }
        int CurrentTextSlot() => 0;
        void SetTextFromSlot(int slot) { }
        internal void RefreshTextTargets() { }
        internal void InvalidateTextTargets() { }
        internal void SetTextsSuspended(bool suspended) { }
    #endif
    }
}
