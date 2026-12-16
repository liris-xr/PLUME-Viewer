using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>Which of the recorded objects a <see cref="RecordedObjectSet{T}"/> holds.</summary>
    public enum RecordedObjectScope
    {
        All,
        Only,

        [InspectorName("All except")]
        AllExcept
    }

    /// <summary>
    /// A scope of the recorded objects with a <typeparamref name="T"/>: all of them, only some, or all except some. As a
    /// parameter, the panel shows the choice of scope, then a picker of the objects with a T unless all are chosen; only
    /// some, none chosen, waits for them. Made with <see cref="All"/>, <see cref="RecordedObjectSet.Only{T}"/> or
    /// <see cref="RecordedObjectSet.AllExcept{T}"/>.
    /// </summary>
    /// <typeparam name="T">As a <see cref="RecordedObject{T}"/>'s.</typeparam>
    public sealed class RecordedObjectSet<T> : IRecordedObjectSet where T : Object
    {
        internal RecordedObjectSet(RecordedObjectScope scope, IReadOnlyList<RecordedObject<T>> objects)
        {
            Scope = scope;
            Objects = objects;
        }

        /// <summary>Every recorded object with a T.</summary>
        public static RecordedObjectSet<T> All { get; } = new(RecordedObjectScope.All, Array.Empty<RecordedObject<T>>());

        public RecordedObjectScope Scope { get; }

        /// <summary>The objects only held, or all but; none for <see cref="RecordedObjectScope.All"/>.</summary>
        public IReadOnlyList<RecordedObject<T>> Objects { get; }

        /// <summary>Whether the set holds this object.</summary>
        public bool Contains(RecordedObject<T> recordedObject) => Scope switch
        {
            RecordedObjectScope.Only => Objects.Contains(recordedObject),
            RecordedObjectScope.AllExcept => !Objects.Contains(recordedObject),
            _ => true
        };

        IEnumerable<Guid> IRecordedObjectSet.Guids => Objects.Select(recordedObject => recordedObject.Guid);

        IRecordedObjectSet IRecordedObjectSet.With(RecordedObjectScope scope, IEnumerable<Guid> guids) =>
            new RecordedObjectSet<T>(scope, guids.Select(guid => new RecordedObject<T>(guid)).ToArray());

        // Equal sets, for the panel to tell an edit.
        public override bool Equals(object obj) =>
            obj is RecordedObjectSet<T> other && Scope == other.Scope && Objects.SequenceEqual(other.Objects);

        public override int GetHashCode() => HashCode.Combine(Scope, Objects.Count);
    }

    /// <summary>Makes a <see cref="RecordedObjectSet{T}"/> of the objects given, of their T.</summary>
    public static class RecordedObjectSet
    {
        public static RecordedObjectSet<T> Only<T>(params RecordedObject<T>[] objects) where T : Object =>
            new(RecordedObjectScope.Only, objects);

        public static RecordedObjectSet<T> AllExcept<T>(params RecordedObject<T>[] objects) where T : Object =>
            new(RecordedObjectScope.AllExcept, objects);
    }

    /// <summary>A <see cref="RecordedObjectSet{T}"/> whatever its T, as the parameters' fields and cards read it.
    /// </summary>
    internal interface IRecordedObjectSet
    {
        RecordedObjectScope Scope { get; }

        IEnumerable<Guid> Guids { get; }

        /// <summary>A set of the same T.</summary>
        IRecordedObjectSet With(RecordedObjectScope scope, IEnumerable<Guid> guids);
    }
}
