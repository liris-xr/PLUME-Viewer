using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// One recorded frame of a replay: the whole replayed scene as recorded at that moment, held for its
    /// <see cref="Duration"/>. Valid only during its iteration of <see cref="Record.ReplayFramesAsync"/> (or the call
    /// it is given to): later use throws. Keep values, not frames. The objects it finds are read-only.
    /// </summary>
    public sealed class Frame
    {
        private readonly Func<SceneHits> _rays;

        // The record identifiers found as objects so far, of which the viewer tells the missing ones; null for none.
        private readonly HashSet<Guid> _found;

        // The GameObjects hidden in this frame so far, by instance id; made at the first Hide.
        private HashSet<int> _hidden;

        private bool _passed;

        /// <param name="context">The replay it is a frame of.</param>
        /// <param name="timestamp">Its time in the record format, in nanoseconds.</param>
        /// <param name="held">The nanoseconds it is held.</param>
        /// <param name="isExact">False while its GPU-dependent queries return the latest result available.</param>
        /// <param name="rays">What casts its rays (see <see cref="Raycast"/>), made at the first one.</param>
        /// <param name="found">Told the record identifiers of the objects found; null not to tell.</param>
        internal Frame(PlayerContext context, ulong timestamp, ulong held, bool isExact, Func<SceneHits> rays,
            HashSet<Guid> found = null)
        {
            Context = context;
            Timestamp = timestamp;
            Time = TimeRange.ToSeconds(timestamp);
            Duration = TimeRange.ToSeconds(held);
            IsExact = isExact;
            _rays = rays;
            _found = found;
        }

        /// <summary>Its time, in seconds from the record's start; before the range's start for the frame holding it.
        /// </summary>
        public double Time { get; }

        /// <summary>The seconds it holds until the next frame, clipped to the range replayed.</summary>
        public double Duration { get; }

        /// <summary>The record it is a frame of.</summary>
        public Record Record => Context.Record;

        /// <summary>False only for visualizers during playback: the GPU-dependent queries (<see cref="Raycast"/>)
        /// return the latest result available, the exact one following.</summary>
        public bool IsExact { get; }

        // Its time in the record format, e.g. for the gaze sampled then.
        internal ulong Timestamp { get; }

        /// <summary>The objects replayed, with their record identifiers, e.g. for a plot brick (see
        /// <see cref="SpatialValues.ValuesOf"/>).</summary>
        public PlayerContext Context { get; }

        /// <summary>The replayed <typeparamref name="T"/> of a recorded object, or null while the frame has none: one
        /// the record has not created yet or destroyed.</summary>
        public T Find<T>(RecordedObject<T> recordedObject) where T : Object => Of<T>(ObjectOf(recordedObject.Guid));

        /// <summary>The replayed <typeparamref name="T"/>s of the objects of a set that the frame has.</summary>
        public IReadOnlyList<T> FindAll<T>(RecordedObjectSet<T> set) where T : Object
        {
            if (set.Scope == RecordedObjectScope.Only)
                return set.Objects.Select(recordedObject => Find(recordedObject)).Where(found => found != null).ToList();

            var excluded = set.Objects.Select(recordedObject => ObjectOf(recordedObject.Guid)).Where(go => go != null)
                .Select(go => go.GetInstanceID()).ToHashSet();
            return Objects.Where(entry => !excluded.Contains(entry.GameObject.GetInstanceID()))
                .Select(entry =>
                {
                    _found?.Add(entry.Id);
                    return Of<T>(entry.GameObject);
                })
                .Where(found => found != null).ToList();
        }

        /// <summary>The pose of a recorded object, or null while the frame has none.</summary>
        public ObjectPose? PoseOf<T>(RecordedObject<T> recordedObject) where T : Object
        {
            var go = ObjectOf(recordedObject.Guid);
            if (go == null)
                return null;
            return new ObjectPose(go.transform);
        }

        /// <summary>
        /// The first surface a ray hits in this frame, or null for none within <see cref="SceneHits.MaxRayDistance"/>
        /// of its origin: the scene as Unity draws it, without colliders (see <see cref="SceneHits"/>), the renderers
        /// and the UI graphics of the canvases in the scene, world space ones or those of a camera where they were
        /// recorded, never overlay ones, on the layers of <paramref name="layerMask"/>, as <c>Physics.Raycast</c>
        /// takes it, each LOD group at its finest level, faces seen from the front only, through the objects hidden so
        /// far (see <see cref="Hide{T}(RecordedObject{T})"/>); not terrains. Exact in an analysis: it draws the ray and
        /// waits for the GPU, one round trip per call: about 0.13 ms over a test scene of two renderers, plus about
        /// 0.4 µs per renderer of the replay, culled at each call.
        /// </summary>
        /// <param name="layerMask">The layers hit, e.g. a camera's culling mask; all by default.</param>
        public SceneHit? Raycast(Ray ray, int layerMask = ~0)
        {
            CheckValid();
            return _rays().Raycast(Context, ray, layerMask, IsHidden);
        }

        /// <summary>
        /// Leaves a recorded object and its children out of this frame's geometry: the projections after it neither
        /// draw it in front of their receivers nor give it values, and the rays cast after it see through it (see
        /// <see cref="Raycast"/>), e.g. for a position heatmap not to be shadowed by the body under its caster.
        /// <see cref="Find{T}"/> and <see cref="PoseOf{T}"/> still find it: no object is changed, and the next frame
        /// shows it again. Nothing while the frame has none. On a visualizer's frame, it hides the object in that
        /// viewport.
        /// </summary>
        public void Hide<T>(RecordedObject<T> recordedObject) where T : Object
        {
            var go = ObjectOf(recordedObject.Guid);
            if (go == null)
                return;

            _hidden ??= new HashSet<int>();
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                _hidden.Add(t.gameObject.GetInstanceID());
        }

        /// <summary>Leaves each of the recorded objects and their children out of this frame's geometry: see
        /// <see cref="Hide{T}(RecordedObject{T})"/>.</summary>
        public void Hide<T>(IEnumerable<RecordedObject<T>> recordedObjects) where T : Object
        {
            foreach (var recordedObject in recordedObjects)
                Hide(recordedObject);
        }

        /// <summary>Whether the GameObject of a component is hidden in this frame so far (see
        /// <see cref="Hide{T}(RecordedObject{T})"/>).</summary>
        internal bool IsHidden(Component component) =>
            _hidden != null && _hidden.Contains(component.gameObject.GetInstanceID());

        /// <summary>The GameObjects the frame has, active or not, with their record identifiers, e.g. to measure every
        /// object for a value per object (see <see cref="SpatialValues.Add"/>).</summary>
        public IEnumerable<(Guid Id, GameObject GameObject)> Objects
        {
            get
            {
                CheckValid();
                var context = Context;
                return context.GetAllGameObjects()
                    .Select(go => (Id: context.GetRecordIdentifier(go.GetInstanceID()), GameObject: go))
                    .Where(entry => entry.Id != Guid.Empty);
            }
        }

        /// <summary>The replayed GameObject of a recorded object, or null while the frame has none.</summary>
        internal GameObject ObjectOf<T>(RecordedObject<T> recordedObject) where T : Object =>
            ObjectOf(recordedObject.Guid);

        // The replayed GameObject of a record identifier, that of a GameObject or of its Transform, or null while the
        // frame has none, or for no object (e.g. another component or an asset).
        internal GameObject ObjectOf(Guid id)
        {
            CheckValid();
            var instanceId = Context.GetReplayInstanceId(id);
            // Identifiers of transforms, components and assets share the same map.
            var transform = instanceId.HasValue ? Context.FindTransformOf(instanceId.Value) : null;

            if (transform == null)
                return null;

            _found?.Add(id);
            return transform.gameObject;
        }

        /// <summary>Ends its validity: any later use throws.</summary>
        internal void Pass() => _passed = true;

        private void CheckValid()
        {
            if (_passed)
                throw new InvalidOperationException("This frame has passed: keep values, not frames.");
        }

        // The GameObject itself, or its T; TryGetComponent gives a real null where GetComponent gives Unity's fake one.
        private static T Of<T>(GameObject go) where T : Object =>
            go == null ? null
            : go is T self ? self
            : go.TryGetComponent<T>(out var component) ? component
            : null;
    }
}
