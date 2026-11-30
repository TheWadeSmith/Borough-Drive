using UnityEngine;
using UnityEngine.Events;

namespace PrizmGames.UIShapes
{
    /// <summary>What one state calls as the shape enters it and as the shape leaves it.</summary>
    [System.Serializable]
    internal class UIShapeStateEvent
    {
        /// <summary>
        /// Does this state call anything? It is the state tab's module header checkbox, so each
        /// state switches its own calls on, the same way each state switches its own Sound or Fill
        /// on. Never seeded or mirrored from Normal: a call list is not a look that has to stay
        /// continuous across a transition.
        /// </summary>
        public bool enabled;

        public UnityEvent enter = new UnityEvent();
        public UnityEvent exit = new UnityEvent();

        internal bool HasCalls() =>
            (enter != null && enter.GetPersistentEventCount() > 0)
            || (exit != null && exit.GetPersistentEventCount() > 0);
    }

    /// <summary>
    /// Events: the calls a shape makes when its Selectable changes state, so a control can play a
    /// sound, start an effect or tell a script without a second component.
    /// </summary>
    /// <remarks>
    /// The store is built only when the module is switched on, because an empty UnityEvent still
    /// costs memory and most shapes in a UI are decoration with no Selectable at all.
    ///
    /// A state change fires the state it LEAVES, then the state it ENTERS, at the moment the change
    /// is committed - not when the cross-fade ends, so a sound lands with the press rather than
    /// after it. The first evaluation fires nothing: a shape has to arm on the state it starts in,
    /// and _hasState resets whenever the object is switched on, so showing a panel is silent too.
    /// Leaving that armed state is a real change and does fire its Exit.
    /// </remarks>
    public partial class UIShape
    {
        /// <summary>
        /// The slot map every per-state block is indexed by: 0 Normal, 1 to 4 the Off states,
        /// 5 On/Normal, 6 to 9 the On states. The inspector tabs, the text labels and the events all
        /// share it.
        /// </summary>
        internal const int StateSlotCount = 10;
        internal const int OnNormalSlot = 5;

        /// <summary>Which slot a state uses, checked or not.</summary>
        internal static int SlotOf(VisualState state, bool isOn) =>
            isOn ? OnNormalSlot + (int)state : (int)state;

        /// <summary>
        /// Which state a slot is, dropping the checked column. The inverse of <see cref="SlotOf"/>,
        /// for the tests that care about the state and not about whether a Toggle is checked.
        /// </summary>
        internal static VisualState StateOf(int slot) =>
            (VisualState)(slot >= OnNormalSlot ? slot - OnNormalSlot : slot);

        // Per-slot stores (events, sounds, text label states): one block per slot, built on first use.
        internal static bool StoreBuilt<T>(T[] store) => store != null && store.Length == StateSlotCount;

        // One block per slot, keeping every block that is already authored.
        internal static T[] GrowStore<T>(T[] store, System.Func<int, T> make) where T : class
        {
            if (StoreBuilt(store)) return store;
            var grown = new T[StateSlotCount];
            for (int i = 0; i < grown.Length; i++)
                grown[i] = store != null && i < store.Length && store[i] != null ? store[i] : make(i);
            return grown;
        }

        internal static T StoreBlock<T>(T[] store, int slot) where T : class =>
            store != null && slot >= 0 && slot < store.Length ? store[slot] : null;

        internal static bool AnyBlock<T>(T[] store, System.Func<T, bool> test) where T : class
        {
            for (int i = 0; store != null && i < store.Length; i++)
                if (store[i] != null && test(store[i])) return true;
            return false;
        }

        /// <summary>
        /// The event called as this shape enters the state. Never null: asking for one builds the
        /// store and switches THAT state on, so a listener added from script always runs and no
        /// caller has to know about the inspector's checkbox.
        /// </summary>
        /// <param name="state">The state to react to.</param>
        /// <param name="isOn">For a Toggle, the checked version of that state.</param>
        public UnityEvent GetStateEnter(VisualState state, bool isOn = false) =>
            StateEvent(SlotOf(state, isOn)).enter;

        /// <summary>
        /// The event called as this shape leaves the state. Never null: asking for one builds the
        /// store and switches THAT state on, so a listener added from script always runs and no
        /// caller has to know about the inspector's checkbox.
        /// </summary>
        /// <param name="state">The state to react to.</param>
        /// <param name="isOn">For a Toggle, the checked version of that state.</param>
        public UnityEvent GetStateExit(VisualState state, bool isOn = false) =>
            StateEvent(SlotOf(state, isOn)).exit;

        /// <summary>The block for a slot, building the store if the module has never been used.</summary>
        UIShapeStateEvent StateEvent(int slot)
        {
            BuildStateEvents();
            stateEvents[slot].enabled = true;
            return stateEvents[slot];
        }

        /// <summary>Switches one slot on, for the inspector's module header checkbox.</summary>
        internal void EnableStateEvents(int slot, bool on)
        {
            BuildStateEvents();
            stateEvents[slot].enabled = on;
        }

        /// <summary>Is there a block per slot to author into?</summary>
        internal bool StateEventsBuilt => StoreBuilt(stateEvents);

        /// <summary>
        /// Fills the store with one block per slot, keeping anything already authored. Called when
        /// the module is switched on, and by the script API.
        /// </summary>
        internal void BuildStateEvents() => stateEvents = GrowStore(stateEvents, _ => new UIShapeStateEvent());

        /// <summary>Does this slot call anything? Drives the inspector's markers.</summary>
        internal bool HasStateCalls(int slot) => StoreBlock(stateEvents, slot)?.HasCalls() == true;

        /// <summary>
        /// Is anything worth keeping in the store? Both halves matter: a call list with its state
        /// switched off is still the user's, and a state switched on with no call yet is still an
        /// edit the user made.
        /// </summary>
        internal bool AnyStateCalls() => AnyBlock(stateEvents, b => b.HasCalls() || b.enabled);

        /// <summary>
        /// Drops the store, so a shape that switches the module off again costs what it did before.
        /// Only ever called with nothing authored: the calls a user has made are kept when the module
        /// is switched off, like the settings of every other module.
        /// </summary>
        internal void ClearStateEvents() => stateEvents = null;

        /// <summary>
        /// Calls the state being left, then the state being entered. Both slots come from SlotOf;
        /// fromSlot is -1 on the shape's first evaluation, which fires nothing.
        /// </summary>
        /// <remarks>
        /// Run this LAST in whatever calls it. A listener can disable or destroy the shape, so no
        /// code of ours may follow the call.
        /// </remarks>
        void FireStateEvents(int fromSlot, int toSlot)
        {
            if (stateEvents == null || fromSlot < 0) return;
            // Each side is gated by its OWN state's checkbox: the tick on the Highlighted tab owns
            // Highlighted's Enter and its Exit.
            UIShapeStateEvent from = EnabledStateEvent(fromSlot);
            if (from != null) from.exit?.Invoke();
            UIShapeStateEvent to = EnabledStateEvent(toSlot);
            if (to != null) to.enter?.Invoke();
        }

        UIShapeStateEvent EnabledStateEvent(int slot)
        {
            UIShapeStateEvent block = StoreBlock(stateEvents, slot);
            return block != null && block.enabled ? block : null;
        }
    }
}
