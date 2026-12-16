using System;
using PLUME.Sample.Unity;

namespace PLUME.Viewer
{
    /// <summary>
    /// An input action of the record, by name, whose values are <typeparamref name="T"/>s. As a parameter, its picker
    /// offers the record's actions with values of that type; an empty one (the default) waits to be chosen. Read at a
    /// frame with <see cref="Frame.Read{T}"/>. The value read is the action's, whatever its bindings: a composite (a
    /// keyboard's 2D vector, a gamepad stick, the XR Interaction Toolkit's fallback to the headset) is recorded as the
    /// value it makes.
    /// </summary>
    /// <typeparam name="T">bool, int, float, double, Vector2, Vector3 or Quaternion.</typeparam>
    public readonly struct RecordedInputAction<T> : IRecordedInputAction, IEquatable<RecordedInputAction<T>>
        where T : struct
    {
        private readonly string _name;

        public RecordedInputAction(string name)
        {
            _name = name;
        }

        /// <summary>The action's name, e.g. "XRI Right/Activate Value", empty for none.</summary>
        public string Name => _name ?? "";

        /// <summary>Whether it names no action, e.g. a parameter not chosen yet.</summary>
        public bool IsEmpty => Name.Length == 0;

        InputAction.ValueOneofCase IRecordedInputAction.ValueType => Pickers.RecordInputActions.ValueTypeOf<T>();

        public bool Equals(RecordedInputAction<T> other) => Name == other.Name;

        public override bool Equals(object obj) => obj is RecordedInputAction<T> other && Equals(other);

        public override int GetHashCode() => Name.GetHashCode();

        public override string ToString() => Name;
    }

    /// <summary>A <see cref="RecordedInputAction{T}"/> whatever its T, as the parameters' fields and cards read it.
    /// </summary>
    internal interface IRecordedInputAction
    {
        string Name { get; }

        InputAction.ValueOneofCase ValueType { get; }
    }
}
