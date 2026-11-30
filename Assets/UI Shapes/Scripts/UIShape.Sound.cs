using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>What one state plays as the shape enters it.</summary>
    /// <remarks>
    /// Volume and pitch each hold a fixed value AND a range, rather than one pair doing both jobs,
    /// so ticking Randomize off and on again hands back the values the user set either way.
    /// </remarks>
    [System.Serializable]
    public class UIShapeStateSound
    {
        /// <summary>
        /// Does this state make a sound? It is the state tab's module header checkbox, so each state
        /// switches its own sound on, exactly as each state switches its own Fill or Outline on.
        /// Unlike a look module's enable it is never seeded or mirrored from Normal: a sound is a
        /// one-off, not a look that has to stay continuous across a transition.
        /// </summary>
        public bool enabled;

        /// <summary>The clip this state plays. With none, the state is silent.</summary>
        public AudioClip clip;

        /// <summary>
        /// Stay silent when the shape arrives from Pressed, so releasing a button does not replay
        /// the sound of the state it falls back into.
        /// </summary>
        /// <remarks>
        /// ComputeState ranks down &gt; selected &gt; inside, so a release always lands on a state
        /// entered FROM Pressed: Highlighted with navigation off, Selected with navigation on, and
        /// On/Highlighted on a Toggle. Those four slots therefore start with this ticked
        /// (see SeedStateSoundDefaults); the rest start clear, because a state reached by dragging
        /// off a button may well want its sound.
        /// </remarks>
        public bool skipAfterPress;

        /// <summary>Scales the Audio Source's own volume. Used while <see cref="volumeRandom"/> is off.</summary>
        public float volume = 1f;
        /// <summary>Picks a volume between <see cref="volumeMin"/> and <see cref="volumeMax"/> per play.</summary>
        public bool volumeRandom;
        public float volumeMin = 0.9f;
        public float volumeMax = 1f;

        /// <summary>Playback speed. Used while <see cref="pitchRandom"/> is off.</summary>
        public float pitch = 1f;
        /// <summary>Picks a pitch between <see cref="pitchMin"/> and <see cref="pitchMax"/> per play.</summary>
        public bool pitchRandom;
        public float pitchMin = 0.95f;
        public float pitchMax = 1.05f;

        internal bool HasClip() => clip != null;

        /// <summary>The volume this play uses, as a scale on the Audio Source's own volume.</summary>
        internal float PickVolume() =>
            volumeRandom ? Random.Range(volumeMin, volumeMax) : volume;

        /// <summary>The pitch this play uses.</summary>
        internal float PickPitch() =>
            pitchRandom ? Random.Range(pitchMin, pitchMax) : pitch;
    }

    /// <summary>
    /// Sound: the clip a shape plays when its Selectable enters a state, so a button can click
    /// without a second component.
    /// </summary>
    /// <remarks>
    /// The store is built only when a state switches the module on, for the reason the Events module
    /// gives: most shapes in a UI are decoration with no Selectable at all. There is no shape-wide
    /// enable - each state's header checkbox is that state's own, like every look module.
    ///
    /// A state plays as the change is committed, not when the cross-fade ends, so the sound lands
    /// with the press. Only the state being ENTERED plays; leaving one is silent, and a shape's
    /// first evaluation plays nothing, so showing a panel is silent too.
    ///
    /// Playing needs an AudioSource on this same GameObject. Nothing else is searched, and the
    /// inspector offers to add one.
    /// </remarks>
    public partial class UIShape
    {
        /// <summary>
        /// The sound this state plays as the shape enters it. Never null: asking for one builds the
        /// store and switches THAT state on, so a clip assigned from script always plays and no
        /// caller has to know about the inspector's checkbox.
        /// </summary>
        /// <param name="state">The state to give a sound.</param>
        /// <param name="isOn">For a Toggle, the checked version of that state.</param>
        public UIShapeStateSound GetStateSound(VisualState state, bool isOn = false) =>
            StateSound(SlotOf(state, isOn));

        /// <summary>The block for a slot, building the store if the module has never been used.</summary>
        UIShapeStateSound StateSound(int slot)
        {
            BuildStateSounds();
            stateSounds[slot].enabled = true;
            return stateSounds[slot];
        }

        /// <summary>Switches one slot on, for the inspector's module header checkbox.</summary>
        internal void EnableStateSound(int slot, bool on)
        {
            BuildStateSounds();
            stateSounds[slot].enabled = on;
        }

        /// <summary>Is there a block per slot to author into?</summary>
        internal bool StateSoundsBuilt => StoreBuilt(stateSounds);

        /// <summary>
        /// Fills the store with one block per slot, keeping anything already authored. Called when
        /// the module is switched on, and by the script API.
        /// </summary>
        internal void BuildStateSounds() =>
            stateSounds = GrowStore(stateSounds, slot => SeedStateSoundDefaults(slot));

        /// <summary>
        /// A fresh block for one slot. Only the four slots a release can land on start with
        /// skipAfterPress ticked - see the field's remarks for why those four.
        /// </summary>
        static UIShapeStateSound SeedStateSoundDefaults(int slot)
        {
            VisualState state = StateOf(slot);
            return new UIShapeStateSound
            {
                skipAfterPress = state == VisualState.Highlighted || state == VisualState.Selected
            };
        }

        /// <summary>Does this slot hold a clip? Drives the inspector's markers.</summary>
        internal bool HasStateSound(int slot) => StoreBlock(stateSounds, slot)?.HasClip() == true;

        /// <summary>
        /// Is anything worth keeping in the store? Both halves matter: a clip with its state
        /// switched off is still the user's, and a state switched on with no clip yet is still an
        /// edit the user made.
        /// </summary>
        internal bool AnyStateSounds() => AnyBlock(stateSounds, b => b.HasClip() || b.enabled);

        /// <summary>
        /// Drops the store, so a shape that switches the module off again costs what it did before.
        /// Only ever called with nothing authored: the clips a user has assigned are kept when the
        /// module is switched off, like the settings of every other module.
        /// </summary>
        internal void ClearStateSounds() => stateSounds = null;

        /// <summary>The block a slot holds, or null when the slot has no clip.</summary>
        internal UIShapeStateSound StateSoundOrNull(int slot) =>
            HasStateSound(slot) ? stateSounds[slot] : null;

        /// <summary>
        /// Plays the state being entered. Called from EvaluateState just BEFORE the events, because
        /// an event listener may destroy this shape and take the AudioSource with it.
        /// </summary>
        void PlayStateSound(int fromSlot, int toSlot)
        {
            if (fromSlot < 0) return; // the shape's first evaluation arms in silence

            UIShapeStateSound block = StateSoundOrNull(toSlot);
            if (block == null || !block.enabled) return;
            // A release lands on a state entered from Pressed, and on a Toggle it then moves to the
            // checked copy of that state. EvaluateState owns the test, because it has to survive both
            // hops; see where _afterPress is assigned.
            if (block.skipAfterPress && _afterPress) return;

            if (_audioSource == null) _audioSource = GetComponent<AudioSource>();
            if (_audioSource == null)
            {
                WarnMissingAudioSource();
                return;
            }

            // Pitch belongs to the AudioSource, not to the clip, so it has to be written before the
            // call. A PlayOneShot voice keeps following the source's pitch while it sounds, so a
            // second play retunes the tail of the first - inaudible on a short UI click, and the
            // price of one shared source.
            _audioSource.pitch = block.PickPitch();
            // PlayOneShot, never Play: Play would overwrite the user's own clip and volume, both of
            // which are serialized, and would cut the voice already sounding instead of layering.
            // The volume argument scales the source's own volume, which stays the master.
            _audioSource.PlayOneShot(block.clip, block.PickVolume());
        }

        /// <summary>
        /// Says once per shape that the module cannot play. A shipped player stays quiet:
        /// Debug.isDebugBuild covers the editor and a development build, and is the supported test
        /// now that the DEVELOPMENT_BUILD directive is deprecated.
        /// </summary>
        void WarnMissingAudioSource()
        {
            if (_audioSourceWarned || !Debug.isDebugBuild) return;
            _audioSourceWarned = true;
            Debug.LogWarning("UI Shapes: \"" + name + "\" has a state sound but no Audio Source on " +
                             "the same object, so it stays silent. Add one from the Sound module.", this);
        }
    }
}
