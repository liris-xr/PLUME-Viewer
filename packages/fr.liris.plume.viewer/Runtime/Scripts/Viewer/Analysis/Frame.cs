using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PLUME.Viewer.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer
{
    /// <summary>
    /// One recorded frame of a replay: the whole replayed scene as recorded at that moment, held for its
    /// <see cref="Duration"/>. Valid only during its iteration of <see cref="Record.ReplayFramesAsync"/> (or the call
    /// it is given to): later use throws. Keep values, not frames. The objects it finds are read-only.
    /// </summary>
    public sealed class Frame
    {
        // The record identifiers found as objects so far, of which the viewer tells the missing ones; null for none.
        private readonly HashSet<Guid> _found;

        // The GameObjects hidden in this frame so far, by instance id: the generation's, cleared for each frame, else
        // made at the first Hide.
        private HashSet<int> _hidden;

        // A visualizer's frame: the GameObjects it hides from the viewports, by instance id; null for an analysis'.
        private readonly HashSet<int> _hiddenInViewports;

        // The children of an object hidden, listed into the same list each time.
        private static readonly List<Transform> Children = new();

        private bool _passed;

        /// <param name="context">The replay it is a frame of.</param>
        /// <param name="timestamp">Its time in the record format, in nanoseconds.</param>
        /// <param name="held">The nanoseconds it is held.</param>
        /// <param name="isExact">False while its GPU-dependent queries return the latest result available.</param>
        /// <param name="found">Told the record identifiers of the objects found; null not to tell.</param>
        /// <param name="generation">The generation replaying it, null for a visualizer's frame.</param>
        /// <param name="hidden">Where to list the objects hidden, cleared, reused from frame to frame; null to make
        /// one at the first <see cref="Hide{T}(RecordedObject{T})"/>.</param>
        /// <param name="hiddenInViewports">A visualizer's frame: where to list the objects it hides from the viewports
        /// (see <see cref="HideInViewports{T}"/>), cleared, reused from frame to frame; null for an analysis' frame.
        /// </param>
        internal Frame(PlayerContext context, ulong timestamp, ulong held, bool isExact, HashSet<Guid> found = null,
            RecordQueries generation = null, HashSet<int> hidden = null, HashSet<int> hiddenInViewports = null)
        {
            hidden?.Clear();
            _hidden = hidden;
            hiddenInViewports?.Clear();
            _hiddenInViewports = hiddenInViewports;
            Context = context;
            Generation = generation;
            Timestamp = timestamp;
            Time = TimeRange.ToSeconds(timestamp);
            Duration = TimeRange.ToSeconds(held);
            IsExact = isExact;
            _found = found;
        }

        /// <summary>Its time, in seconds from the record's start; before the range's start for the frame holding it.
        /// </summary>
        public double Time { get; }

        /// <summary>The seconds it holds until the next frame, clipped to the range replayed.</summary>
        public double Duration { get; }

        /// <summary>The record it is a frame of.</summary>
        public Record Record => Context.Record;

        /// <summary>False only for visualizers during playback: the GPU-dependent queries (<see cref="Pick"/>)
        /// return the latest result available, the exact one following.</summary>
        public bool IsExact { get; }

        // Its time in the record format, e.g. for the gaze sampled then.
        internal ulong Timestamp { get; }

        // The replay it is a frame of.
        internal PlayerContext Context { get; }

        // The generation replaying it, which adds values through projections and regions in it; null for a
        // visualizer's frame.
        internal RecordQueries Generation { get; }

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
                    _found?.Add(entry.Object.Guid);
                    return Of<T>(entry.GameObject);
                })
                .Where(found => found != null).ToList();
        }

        /// <summary>The world position and rotation of a recorded object, or null while the frame has none.</summary>
        public Pose? PoseOf<T>(RecordedObject<T> recordedObject) where T : Object
        {
            var go = ObjectOf(recordedObject.Guid);
            if (go == null)
                return null;
            var transform = go.transform;
            return new Pose(transform.position, transform.rotation);
        }

        /// <summary>The value of an input action at this frame: its last sample before it, held until the next one;
        /// null before its first, or once canceled, e.g. a button released or tracking lost.</summary>
        public T? Read<T>(RecordedInputAction<T> action) where T : struct
        {
            CheckValid();
            return Pickers.RecordInputActions.ValueAt<T>(Record, action.Name, Timestamp);
        }

        /// <summary>
        /// The first surface a ray hits in this frame, against the scene as drawn, not colliders, or null for none
        /// within <see cref="VisibilityBuffer.MaxPickDistance"/> of its origin: what <see cref="VisibilityBuffer"/>
        /// draws on the layers of <paramref name="layerMask"/>, as <c>Physics.Raycast</c> takes it, each LOD group at
        /// its finest level, faces seen from the front only, through the objects hidden so far (see
        /// <see cref="Hide{T}(RecordedObject{T})"/>). It draws the ray and waits for the GPU, one round trip per call.
        /// The hit's <see cref="PickHit.SurfacePoint"/> is drawn in the same pass.
        /// </summary>
        /// <param name="layerMask">The layers hit, e.g. a camera's culling mask; all by default.</param>
        public PickHit? Pick(Ray ray, int layerMask = ~0)
        {
            CheckValid();
            var hit = VisibilityBuffer.Pick(Context, ray, layerMask, IsHidden);
            if (hit?.SurfacePoint is { } surfacePoint)
                SurfaceLocator.Seed(this, surfacePoint, hit.Value.Point, hit.Value.Normal);
            return hit;
        }

        /// <summary>
        /// What <see cref="Pick"/> finds, drawn in this frame but without waiting for the GPU: the hit completes a few
        /// frames later, or at once by <c>AsyncGPUReadback.WaitAllRequests</c>, once the replay moved on, so that many
        /// picks wait for the GPU once in all, e.g. all those of a generation. Its renderer may be destroyed by then.
        /// </summary>
        /// <param name="layerMask">The layers hit, e.g. a camera's culling mask; all by default.</param>
        /// <param name="tolerance">In degrees: the surface of an object in front of what the ray hits, within that
        /// angle of it, is hit instead, its point nearest the ray, e.g. for a gaze, as the eye tracker's accuracy
        /// allows; none by default.</param>
        public Task<PickHit?> PickAsync(Ray ray, int layerMask = ~0, float tolerance = 0)
        {
            CheckValid();
            return VisibilityBuffer.PickAsync(Context, ray, layerMask, IsHidden, tolerance);
        }

        /// <summary>
        /// Where a point of a renderer's surface is in this frame, and the normal of its face, towards its front, both
        /// in the world: on the surface as it moves and deforms, a mesh renderer's by its matrix, a skinned one's in
        /// the pose of this frame. Null while the frame has no such renderer, or its mesh no such triangle, e.g. once
        /// the record changed it. Without the GPU: a point picked in this frame (see <see cref="Pick"/>) is where it
        /// was hit; one a pick hit on a mesh renderer's mesh, in any frame (see <see cref="PickAsync"/> too), is placed
        /// by the renderer's matrix; a skinned renderer is skinned by Unity on the CPU, once per frame. Any other point
        /// of a mesh renderer waits for the GPU, once per triangle, with the others of the frame: the first such call
        /// of a frame reads them in one round trip, one dispatch per renderer and one readback, with every point the
        /// frame before located too.
        /// </summary>
        public (Vector3 Position, Vector3 Normal)? Locate(SurfacePoint point)
        {
            CheckValid();
            return SurfaceLocator.Locate(this, point);
        }

        /// <summary>
        /// Leaves a recorded object and its children out of this frame's geometry: the projections after it neither
        /// draw it in front of their receivers nor give it values, and the picks after it see through it (see
        /// <see cref="Pick"/>), e.g. for a position heatmap not to be shadowed by the body under its caster.
        /// <see cref="Find{T}"/> and <see cref="PoseOf{T}"/> still find it: no object is changed, and the next frame
        /// shows it again. Nothing while the frame has none. The viewports still show it, see
        /// <see cref="HideInViewports{T}"/>.
        /// </summary>
        public void Hide<T>(RecordedObject<T> recordedObject) where T : Object => AddTo(_hidden ??= new HashSet<int>(),
            recordedObject);

        /// <summary>Leaves each of the recorded objects and their children out of this frame's geometry: see
        /// <see cref="Hide{T}(RecordedObject{T})"/>.</summary>
        public void Hide<T>(IEnumerable<RecordedObject<T>> recordedObjects) where T : Object
        {
            foreach (var recordedObject in recordedObjects)
                Hide(recordedObject);
        }

        /// <summary>
        /// Hides a recorded object and its children from the viewports, as long as the visualizer whose frame this is
        /// hides it in each of its frames, and is on: their renders and picks leave it out, as of those the user hid
        /// (see <see cref="HiddenObjects"/>). This frame's own picks still see it, see <see cref="Hide{T}"/>. Nothing
        /// while the frame has none.
        /// </summary>
        /// <exception cref="InvalidOperationException">An analysis' frame, which never changes the viewports.
        /// </exception>
        public void HideInViewports<T>(RecordedObject<T> recordedObject) where T : Object => AddTo(
            _hiddenInViewports ?? throw new InvalidOperationException(
                "Only a visualizer's frame hides objects from the viewports."), recordedObject);

        // The GameObject of a recorded object and its children, by instance id.
        private void AddTo<T>(HashSet<int> ids, RecordedObject<T> recordedObject) where T : Object
        {
            var go = ObjectOf(recordedObject.Guid);
            if (go == null)
                return;

            go.GetComponentsInChildren(true, Children);
            foreach (var t in Children)
                ids.Add(t.gameObject.GetInstanceID());
        }

        /// <summary>Whether the GameObject of a component is hidden in this frame so far (see
        /// <see cref="Hide{T}(RecordedObject{T})"/>).</summary>
        internal bool IsHidden(Component component) =>
            _hidden != null && _hidden.Contains(component.gameObject.GetInstanceID());

        /// <summary>The GameObjects the frame has, active or not, with their recorded objects, e.g. to measure every
        /// object for a value per object (see <see cref="SpatialValues.Add{T}(RecordedObject{T}, double)"/>).</summary>
        public IEnumerable<(RecordedObject<GameObject> Object, GameObject GameObject)> Objects
        {
            get
            {
                CheckValid();
                var context = Context;
                return context.GetAllGameObjects()
                    .Select(go => (
                        Object: new RecordedObject<GameObject>(context.GetRecordIdentifier(go.GetInstanceID())),
                        GameObject: go))
                    .Where(entry => !entry.Object.IsEmpty);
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

        /// <exception cref="InvalidOperationException">The frame has passed.</exception>
        internal void CheckValid()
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
