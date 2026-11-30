using System;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// The identity of one Unity object: what tells it apart from every other object in memory.
    /// </summary>
    /// <remarks>
    /// Use this wherever an object has to name itself in a lookup table, or be told apart from
    /// another object. Keep it in this form. Never cast it to an int and never reduce it to a
    /// hash: the identity can be wider than an int, and a narrowed copy collides.
    ///
    /// The value describes an object in memory. Never serialize it and never save it.
    ///
    /// Of is a plain passthrough, so it repeats the engine's own answer for a destroyed object.
    /// A caller that must reject one keeps its own guard.
    /// </remarks>
    internal readonly struct UIShapeObjectId : IEquatable<UIShapeObjectId>
    {
#if UNITY_6000_4_OR_NEWER
        readonly EntityId _value;

        UIShapeObjectId(EntityId value) => _value = value;

        internal static UIShapeObjectId Of(UnityEngine.Object o) => new UIShapeObjectId(o.GetEntityId());
#else
        readonly int _value;

        UIShapeObjectId(int value) => _value = value;

        internal static UIShapeObjectId Of(UnityEngine.Object o) => new UIShapeObjectId(o.GetInstanceID());
#endif

        /// <summary>The identity no object has.</summary>
        internal static UIShapeObjectId None => default;

        internal bool IsValid => !Equals(None);

        public bool Equals(UIShapeObjectId other) => _value.Equals(other._value);

        public override bool Equals(object obj) => obj is UIShapeObjectId other && Equals(other);

        public override int GetHashCode() => _value.GetHashCode();

        public override string ToString() => _value.ToString();

        public static bool operator ==(UIShapeObjectId a, UIShapeObjectId b) => a.Equals(b);

        public static bool operator !=(UIShapeObjectId a, UIShapeObjectId b) => !a.Equals(b);
    }
}
