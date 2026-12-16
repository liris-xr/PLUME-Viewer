using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer
{
    /// <summary>
    /// A typed reference to an object of the recorded scene: a GameObject with a <typeparamref name="T"/>, by its record
    /// identifier, the same in every record of the same scene. As a parameter, its picker offers only the objects with a
    /// T; an empty one (the default) waits to be chosen. Found in a frame with <see cref="Frame.Find{T}"/>.
    /// </summary>
    /// <typeparam name="T">A component type, e.g. <see cref="Transform"/> or <see cref="Camera"/>, or
    /// <see cref="GameObject"/> for any object.</typeparam>
    public readonly struct RecordedObject<T> : IRecordedObject, IEquatable<RecordedObject<T>> where T : Object
    {
        public RecordedObject(Guid guid)
        {
            Guid = guid;
        }

        /// <summary>The record identifier of its GameObject, empty for none.</summary>
        internal Guid Guid { get; }

        Guid IRecordedObject.Guid => Guid;

        /// <summary>Whether it names no object, e.g. a parameter not chosen yet, or a hit on an unrecorded object.
        /// </summary>
        public bool IsEmpty => Guid == Guid.Empty;

        public bool Equals(RecordedObject<T> other) => Guid == other.Guid;

        public override bool Equals(object obj) => obj is RecordedObject<T> other && Equals(other);

        public override int GetHashCode() => Guid.GetHashCode();

        public static bool operator ==(RecordedObject<T> left, RecordedObject<T> right) => left.Equals(right);

        public static bool operator !=(RecordedObject<T> left, RecordedObject<T> right) => !left.Equals(right);

        public override string ToString() => Guid.ToString("N");
    }

    /// <summary>A <see cref="RecordedObject{T}"/> whatever its T, as the parameters' fields and cards read it.</summary>
    internal interface IRecordedObject
    {
        Guid Guid { get; }
    }
}
