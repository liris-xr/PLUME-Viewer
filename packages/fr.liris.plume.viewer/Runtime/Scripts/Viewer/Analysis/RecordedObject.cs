using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A typed reference to an object of the recorded scene: a GameObject with a <typeparamref name="T"/>, by its record
    /// identifier, the same in every record of the same scene. As a parameter, its picker offers only the objects with a
    /// T; an empty one (the default) waits to be chosen. Found in a frame with <see cref="HeldFrame.ObjectOf{T}"/>.
    /// </summary>
    /// <typeparam name="T">A component type, e.g. <see cref="Transform"/> or <see cref="Camera"/>, or
    /// <see cref="GameObject"/> for any object.</typeparam>
    public readonly struct RecordedObject<T> : IRecordedObject where T : Object
    {
        public RecordedObject(Guid guid)
        {
            Guid = guid;
        }

        /// <summary>The record identifier of its GameObject, empty for none.</summary>
        public Guid Guid { get; }
    }

    /// <summary>A <see cref="RecordedObject{T}"/> whatever its T, as the parameters' fields and cards read it.</summary>
    internal interface IRecordedObject
    {
        Guid Guid { get; }
    }
}
