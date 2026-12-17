using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>
    /// The rules a <see cref="GazeFixationDetector"/> finds gaze fixations by, a group of parameters of every analysis
    /// of fixations: within 1° for at least 100 ms, windows closed by a gap or stray samples, those on the same spot
    /// merged.
    /// </summary>
    public class FixationParameters : AnalysisParameters
    {
        [Unit("°")]
        [Tooltip("The largest angle between a gaze sample and the spot of its fixation, from the eye.")]
        public float Dispersion = 1;

        [Unit("s")]
        [Tooltip("Shorter fixations are dropped.")]
        public float MinDuration = 0.1f;

        [Unit("s")]
        [Tooltip("A longer time without gaze, e.g. a blink, ends a fixation.")]
        public float MaxGap = 0.075f;

        [Tooltip("How many gaze samples in a row may stray from a fixation without ending it.")]
        public int MaxOutliers = 1;

        [Unit("s")]
        [Tooltip("Two fixations on the same spot closer in time merge.")]
        public float MergeGap = 0.075f;

        /// <summary>By default the dispersion, the upper end of the 0.5–1° Hooge et al. (2022) report, for the noise of
        /// VR eye trackers not to split a fixation where two samples in a row stray past the dispersion.</summary>
        [Unit("°")]
        [Tooltip("Two fixations closer in time than the merge gap, on spots closer than this, merge: as wide as the " +
                 "dispersion, for the eye tracker's noise not to split a fixation.")]
        public float MergeAngle = 1;
    }

    /// <summary>What a gaze fixation is anchored to.</summary>
    public enum FixationTarget
    {
        /// <summary>A recorded object: the spot looked at follows it as it moves.</summary>
        Object,

        /// <summary>Geometry the record does not identify, taken as static.</summary>
        Unidentified,

        /// <summary>Nothing hit: a point at infinity along the gaze, static in the world.</summary>
        Sky
    }

    /// <summary>Gaze samples in a row that stay on one spot of what they look at (see
    /// <see cref="GazeFixationDetector"/>).</summary>
    public sealed class GazeFixation
    {
        internal GazeFixation(double start, double end, FixationTarget target, RecordedObject<GameObject> obj,
            Vector3 localCentroid, Vector3 localNormal, Vector3? worldCentroid, Vector3 eye, float distance,
            float dispersion, int sampleCount, SurfacePoint? surface = null, Vector3 surfaceOffset = default)
        {
            Surface = surface;
            SurfaceOffset = surfaceOffset;
            Start = start;
            End = end;
            Target = target;
            Object = obj;
            LocalCentroid = localCentroid;
            LocalNormal = localNormal;
            WorldCentroid = worldCentroid;
            Eye = eye;
            Distance = distance;
            Dispersion = dispersion;
            SampleCount = sampleCount;
        }

        /// <summary>Its first sample's time, in seconds from the record's start.</summary>
        public double Start { get; }

        /// <summary>Its last sample's time, in seconds from the record's start.</summary>
        public double End { get; }

        /// <summary>In seconds.</summary>
        public double Duration => End - Start;

        /// <summary>What most of its samples hit.</summary>
        public FixationTarget Target { get; }

        /// <summary>The object most of its samples hit; empty unless <see cref="Target"/> is an object.</summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>The spot looked at, in metres in the object's frame (in the world for unidentified geometry);
        /// for the sky, the mean gaze direction.</summary>
        public Vector3 LocalCentroid { get; }

        /// <summary>The mean normal of the surface at the spot, towards the eye, in the frame of
        /// <see cref="LocalCentroid"/>; for the sky, towards the eye.</summary>
        public Vector3 LocalNormal { get; }

        /// <summary>The spot looked at in the world, its mean over the fixation as the object moved; null for the
        /// sky.</summary>
        public Vector3? WorldCentroid { get; }

        /// <summary>The mean position of the eye, in the world.</summary>
        public Vector3 Eye { get; }

        /// <summary>The mean distance from the eye to the spot, in metres; infinity for the sky.</summary>
        public float Distance { get; }

        /// <summary>The largest angle, in degrees, between a sample's gaze and the spot, from that sample's eye.
        /// </summary>
        public float Dispersion { get; }

        /// <summary>The radius of the area looked at around the spot, in metres: its dispersion seen at its distance,
        /// at least 0.5°, about the accuracy of VR eye trackers; infinity for the sky.</summary>
        public float Radius => Distance * Mathf.Tan(Mathf.Max(Dispersion, 0.5f) * Mathf.Deg2Rad);

        public int SampleCount { get; }

        /// <summary>Its object's name, as the hierarchy named it when first hit, "(sky)" or "(unidentified)"; null
        /// unless found by <see cref="GazeFixationDetector.DetectAsync"/>.</summary>
        public string Name { get; internal set; }

        /// <summary>The point of its object's surface its spot follows as the surface deforms, e.g. on a skinned hand;
        /// null when its samples hit no mesh renderer of the object.</summary>
        public SurfacePoint? Surface { get; }

        /// <summary>From <see cref="Surface"/> to the spot, in metres along the object's axes.</summary>
        public Vector3 SurfaceOffset { get; }

        /// <summary>
        /// Where its spot is in a frame, and the normal of its surface there: on its object's surface as the frame has
        /// it, or where the object is when the surface cannot be located there (see <see cref="Frame.Locate"/>); null
        /// while its object is gone.
        /// </summary>
        public (Vector3 Spot, Vector3 Normal)? PlaceIn(Frame frame)
        {
            switch (Target)
            {
                case FixationTarget.Sky:
                    return (Eye + LocalCentroid, LocalNormal);
                case FixationTarget.Unidentified:
                    return (LocalCentroid, LocalNormal);
            }

            if (frame.PoseOf(Object) is not { } pose)
                return null;
            if (Surface is { } surface && frame.Locate(surface) is { } located)
                return (located.Position + pose.rotation * SurfaceOffset, located.Normal);
            return (pose.position + pose.rotation * LocalCentroid, pose.rotation * LocalNormal);
        }
    }

    /// <summary>The gaze fixations on one object, or on the sky or unidentified geometry.</summary>
    public sealed class ObjectFixations
    {
        /// <summary>The first of them.</summary>
        public GazeFixation First;

        public int Count;

        /// <summary>The sum of their durations, in seconds.</summary>
        public double Total;

        /// <summary>From the time range's start to the first, in seconds.</summary>
        public double TimeToFirst;

        /// <summary>The runs of fixations in a row on it, after the first.</summary>
        public int Revisits;

        /// <summary>Those of each target fixated, in the order first fixated.</summary>
        /// <param name="fixations">In time order.</param>
        /// <param name="start">The time range's start, in seconds.</param>
        public static List<ObjectFixations> Of(IReadOnlyList<GazeFixation> fixations, double start) =>
            fixations.Select((fixation, index) => (fixation, index))
                .GroupBy(entry => (entry.fixation.Target, entry.fixation.Object))
                .Select(group =>
                {
                    var on = group.ToList();
                    return new ObjectFixations
                    {
                        First = on[0].fixation, Count = on.Count, Total = on.Sum(entry => entry.fixation.Duration),
                        TimeToFirst = on[0].fixation.Start - start,
                        // A visit is a run of fixations in a row on the same target.
                        Revisits = on.Where((entry, i) => i > 0 && on[i - 1].index != entry.index - 1).Count()
                    };
                }).ToList();

        /// <summary>One row per target fixated, by its name (see <see cref="GazeFixation.Name"/>): how often, how
        /// long, how soon and how many times again.</summary>
        public static ValueTable Table(IReadOnlyList<GazeFixation> fixations, double start) => new(new[]
        {
            "Object", "Object id", "Fixations", "Fixation time (s)", "Mean duration (s)",
            "Time to first fixation (s)", "Revisits"
        }, Of(fixations, start).Select(on => (IReadOnlyList<object>)new object[]
        {
            on.First.Name, IdOf(on.First), on.Count, on.Total, on.Total / on.Count, on.TimeToFirst, on.Revisits
        }).ToList());

        /// <summary>Its object's record identifier, null for the sky or unidentified geometry.</summary>
        public static string IdOf(GazeFixation fixation) =>
            fixation.Target == FixationTarget.Object ? fixation.Object.ToString() : null;
    }

    /// <summary>
    /// Finds gaze fixations by object-anchored dispersion threshold (I-DT, Salvucci and Goldberg 2000), fed the gaze
    /// samples in time order with what each hits. Each hit is kept in the frame of the object hit, from the point of
    /// its surface the window first hit on it (see <see cref="PickHit.SurfacePoint"/>), along the object's axes; a
    /// window of samples grows while the angle between the gaze and the window's spot, re-placed from where that
    /// surface point is now, stays within <see cref="FixationParameters.Dispersion"/> from the current eye. Head motion, eye
    /// counter-rotation (VOR), the motion of the object looked at and the deformation of its surface, e.g. a skinned
    /// hand bending, cancel out: following a spot of a moving object is one fixation. Where the surface point cannot be
    /// located, e.g. once the record changed its mesh, the spot is placed where the object is. The window ends after more
    /// than <see cref="FixationParameters.MaxOutliers"/> samples in a row outside it, a gap over
    /// <see cref="FixationParameters.MaxGap"/>, or once its object is gone. Consecutive windows on the same spot are
    /// merged (Tobii's merge step), then those shorter than <see cref="FixationParameters.MinDuration"/> dropped; a fixation so merged is then merged with the one before when their spots,
    /// each of all its windows, are close enough: its first window alone, e.g. the end of a corrective saccade, may not
    /// be. A fixation goes to the object most of its samples hit, so samples flipping to the background at an edge
    /// stay in it. What a sample hits is the first surface drawn along its gaze: an object passing in front of the spot
    /// is hit instead, counted as an edge sample while the spot stays the same.
    /// </summary>
    public sealed class GazeFixationDetector
    {
        private readonly List<Landing> _held = new();
        private readonly List<GazeFixation> _fixations = new();
        private Window _window;
        // The last windows merged, kept until a window that cannot merge with them, at least as long as the shortest
        // fixation, replaces them.
        private Window _pending;
        // The fixation before the pending one, kept until the pending one is complete, which may merge with it.
        private Window _previous;
        private double _lastTime = double.NegativeInfinity;

        /// <param name="parameters">Its rules, the defaults when null.</param>
        public GazeFixationDetector(FixationParameters parameters = null)
        {
            parameters ??= new FixationParameters();
            Dispersion = parameters.Dispersion;
            MinDuration = parameters.MinDuration;
            MaxGap = parameters.MaxGap;
            MaxOutliers = parameters.MaxOutliers;
            MergeGap = parameters.MergeGap;
            MergeAngle = parameters.MergeAngle;
        }

        // Its rules (see FixationParameters), fixed once it is made.
        private float Dispersion { get; }
        private double MinDuration { get; }
        private double MaxGap { get; }
        private int MaxOutliers { get; }
        private double MergeGap { get; }
        private float MergeAngle { get; }

        /// <summary>
        /// The gaze fixations of a time range of a record, replaying it: each gaze sample, at the eye tracker's rate,
        /// picks what its centre hits (see <see cref="GazeSource.Pick"/>), the first surface drawn along it, through
        /// the objects ignored. In time order, each named after its object as the hierarchy named it when first hit.
        /// </summary>
        public static async Task<IReadOnlyList<GazeFixation>> DetectAsync(Record record, TimeRange range,
            GazeSource gaze, RecordedObject<GameObject>[] ignored, FixationParameters parameters)
        {
            var detector = new GazeFixationDetector(parameters);
            var names = new Dictionary<RecordedObject<GameObject>, string>();
            await foreach (var frame in record.ReplayFramesAsync(range))
            {
                frame.Hide(ignored);
                foreach (var sample in gaze.SamplesIn(frame))
                {
                    var hit = gaze.Pick(frame, sample.Pose);
                    if (hit is { Object: { IsEmpty: false } obj } && !names.ContainsKey(obj))
                        names[obj] = frame.Find(obj)?.name;
                    detector.Add(sample, hit, recorded => frame.PoseOf(recorded), frame.Locate);
                }
            }

            var fixations = detector.Finish();
            foreach (var fixation in fixations)
                fixation.Name = fixation.Target switch
                {
                    FixationTarget.Sky => "(sky)",
                    FixationTarget.Unidentified => "(unidentified)",
                    _ => names.TryGetValue(fixation.Object, out var name) && name != null
                        ? name
                        : fixation.Object.ToString()
                };
            return fixations;
        }

        /// <summary>Adds the next gaze sample.</summary>
        /// <param name="hit">What its gaze hits (see <see cref="GazeSource.Pick"/>), null for nothing.</param>
        /// <param name="poseOf">The world pose of a recorded object at the sample's time, null while it is gone, e.g.
        /// <c>frame.PoseOf</c>.</param>
        /// <param name="locate">Where a point of a surface is at the sample's time, null when it cannot be located, e.g.
        /// <c>frame.Locate</c>; none when null, the spots then placed where their objects are.</param>
        public void Add(GazeSample sample, PickHit? hit, Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = null)
        {
            if (_window != null && sample.Time - _lastTime > MaxGap)
                Close();
            _lastTime = sample.Time;
            Step(Land(sample, hit, poseOf), poseOf, locate);
        }

        /// <summary>The fixations found, in time order, once the last sample is added.</summary>
        public IReadOnlyList<GazeFixation> Finish()
        {
            Close();
            Flush();
            if (_previous != null)
                _fixations.Add(_previous.ToFixation());
            _previous = null;
            return _fixations;
        }

        // Keeps the pending fixation, complete, if it lasts long enough: merged with the one before when they look at
        // the same spot, else after it.
        private void Flush()
        {
            var complete = _pending;
            _pending = null;
            if (complete == null || complete.Duration < MinDuration)
                return;

            if (_previous != null && CanMerge(_previous, complete))
            {
                _previous.Merge(complete);
                return;
            }

            if (_previous != null)
                _fixations.Add(_previous.ToFixation());
            _previous = complete;
        }

        // The angle from the eye between its gaze and the centroid of an anchor posed there.
        private static float Offset(Pose eye, Anchor anchor, Vector3 centroid, Pose anchorPose) =>
            Vector3.Angle(eye.forward, anchor.Target == FixationTarget.Sky
                ? centroid
                : Place(anchorPose, centroid) - eye.position);

        private static Vector3 Place(Pose pose, Vector3 local) => pose.position + pose.rotation * local;

        // The frame of a window's spot on an object posed so: at its surface point where it is located now, or where
        // the object places it when it is not, along the object's axes.
        private static Pose SurfacePose((SurfacePoint Point, Vector3 Local) reference, Pose objectPose,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate) =>
            new(locate?.Invoke(reference.Point)?.Position ?? Place(objectPose, reference.Local), objectPose.rotation);

        private static Landing Land(GazeSample sample, PickHit? hit, Func<RecordedObject<GameObject>, Pose?> poseOf)
        {
            if (hit is not { } h)
                return new Landing(sample, new Anchor(FixationTarget.Sky, default), sample.Pose.forward,
                    -sample.Pose.forward, Pose.identity);
            if (!h.Object.IsEmpty && poseOf(h.Object) is { } pose)
            {
                var toLocal = Quaternion.Inverse(pose.rotation);
                return new Landing(sample, new Anchor(FixationTarget.Object, h.Object),
                    toLocal * (h.Point - pose.position), toLocal * h.Normal, pose, h.SurfacePoint);
            }

            return new Landing(sample, new Anchor(FixationTarget.Unidentified, default), h.Point, h.Normal,
                Pose.identity);
        }

        private void Step(Landing landing, Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
        {
            if (_window == null)
            {
                _window = new Window(landing);
                return;
            }

            var anchor = _window.Majority;
            var framed = _window.InFrame(landing, locate);
            var anchorPose = anchor == framed.Own ? framed.OwnPose : _window.PoseOf(anchor, poseOf, locate);
            if (anchorPose is not { } now)
            {
                // Its object is gone.
                Close();
                _window = new Window(landing);
                return;
            }

            framed = framed.Against(anchor, now);
            if (Offset(framed.Sample.Pose, anchor, _window.Centroid(anchor), now) <= Dispersion)
            {
                _window.Add(framed);
                _held.Clear();
                return;
            }

            // Held as landed: the next window may frame them otherwise.
            if (_held.Count < MaxOutliers)
            {
                _held.Add(landing);
                return;
            }

            // The gaze moved on: the outliers held start the next window.
            var next = _held.Append(landing).ToList();
            Close();
            foreach (var held in next)
                Step(held, poseOf, locate);
        }

        // Ends the window, outliers held at its tail dropped, merging it with the pending fixation or keeping it.
        private void Close()
        {
            _held.Clear();
            var window = _window;
            _window = null;
            if (window == null)
                return;

            if (_pending != null && CanMerge(_pending, window))
            {
                _pending.Merge(window);
                return;
            }

            // A short window between two on the same spot, e.g. a glitch, doesn't keep them apart.
            if (window.Duration < MinDuration && _pending != null)
                return;

            Flush();
            _pending = window;
        }

        // Whether two windows in a row look at the same spot, close enough in time: from the later's first eye.
        private bool CanMerge(Window earlier, Window later)
        {
            var anchor = later.Majority;
            if (earlier.Majority != anchor || later.Start - earlier.End > MergeGap)
                return false;

            var first = later.Samples.First(sample => sample.PoseFor(anchor) != null);
            var pose = first.PoseFor(anchor).Value;
            var eye = first.Sample.Pose;
            // The earlier's spot in the later's frame.
            var direction = anchor.Target == FixationTarget.Sky
                ? earlier.Centroid(anchor)
                : Place(pose, earlier.Centroid(anchor) - later.Shift(earlier, anchor)) - eye.position;
            var otherDirection = anchor.Target == FixationTarget.Sky
                ? later.Centroid(anchor)
                : Place(pose, later.Centroid(anchor)) - eye.position;
            return Vector3.Angle(direction, otherDirection) <= MergeAngle;
        }

        // What a sample's gaze lands on: an object, unidentified geometry or the sky.
        private readonly struct Anchor : IEquatable<Anchor>
        {
            public Anchor(FixationTarget target, RecordedObject<GameObject> obj)
            {
                Target = target;
                Object = obj;
            }

            public FixationTarget Target { get; }
            public RecordedObject<GameObject> Object { get; }

            public bool Equals(Anchor other) => Target == other.Target && Object == other.Object;
            public override bool Equals(object obj) => obj is Anchor other && Equals(other);
            public override int GetHashCode() => (int)Target * 397 ^ Object.GetHashCode();
            public static bool operator ==(Anchor left, Anchor right) => left.Equals(right);
            public static bool operator !=(Anchor left, Anchor right) => !left.Equals(right);
        }

        // A sample, where its gaze lands in the frame of what it hits, the point of the surface hit, and the window's
        // anchor it was measured against, posed then: frames pass, so poses are kept.
        private readonly struct Landing
        {
            public Landing(GazeSample sample, Anchor own, Vector3 local, Vector3 normal, Pose ownPose,
                SurfacePoint? surface = null, Anchor? measuredAgainst = null, Pose anchorPose = default)
            {
                Sample = sample;
                Own = own;
                Local = local;
                Normal = normal;
                OwnPose = ownPose;
                Surface = surface;
                MeasuredAgainst = measuredAgainst;
                AnchorPose = anchorPose;
            }

            public GazeSample Sample { get; }
            public Anchor Own { get; }
            public Vector3 Local { get; }
            public Vector3 Normal { get; }
            public Pose OwnPose { get; }
            public SurfacePoint? Surface { get; }
            public Anchor? MeasuredAgainst { get; }
            public Pose AnchorPose { get; }

            public Landing Against(Anchor anchor, Pose pose) =>
                new(Sample, Own, Local, Normal, OwnPose, Surface, anchor, pose);

            // Where it lands in another frame of what it hits.
            public Landing Reframed(Pose pose) => new(Sample, Own,
                Quaternion.Inverse(pose.rotation) * (Place(OwnPose, Local) - pose.position), Normal, pose, Surface,
                MeasuredAgainst, AnchorPose);

            // In the frame of an anchor moved by -delta along its axes, which adds delta to where it lands.
            public Landing Shifted(Anchor anchor, Vector3 delta)
            {
                Pose Shift(Pose pose) => new(pose.position - pose.rotation * delta, pose.rotation);
                var anchorPose = MeasuredAgainst == anchor ? Shift(AnchorPose) : AnchorPose;
                return Own == anchor
                    ? new Landing(Sample, Own, Local + delta, Normal, Shift(OwnPose), Surface, MeasuredAgainst,
                        anchorPose)
                    : new Landing(Sample, Own, Local, Normal, OwnPose, Surface, MeasuredAgainst, anchorPose);
            }

            // The pose of an anchor at its time, if it was read.
            public Pose? PoseFor(Anchor anchor) =>
                Own == anchor ? OwnPose : MeasuredAgainst == anchor ? AnchorPose : null;
        }

        // Samples in a row, and the sum of where they land on each anchor, in the order first hit: on an object, from
        // the first point of its surface hit, its reference, kept with where it was in the object then, or from the
        // object's origin when the first sample on it hits no surface.
        private sealed class Window
        {
            private readonly List<Entry> _landings = new();

            public Window(Landing first) => Add(first);

            public List<Landing> Samples { get; } = new();

            public double Start => Samples[0].Sample.Time;
            public double End => Samples[^1].Sample.Time;
            public double Duration => End - Start;

            // The anchor most samples hit, the first hit on a tie.
            public Anchor Majority => _landings.Aggregate((best, next) => next.Count > best.Count ? next : best).Anchor;

            public Vector3 Centroid(Anchor anchor)
            {
                var landing = EntryOf(anchor);
                return landing.Sum / landing.Count;
            }

            // How much farther from its reference than from the earlier window's a point of the anchor lands; none
            // when the earlier did not land on it.
            public Vector3 Shift(Window earlier, Anchor anchor) => earlier.EntryOf(anchor) != null
                ? ReferenceLocal(anchor) - earlier.ReferenceLocal(anchor)
                : Vector3.zero;

            // The pose of an anchor's frame in the window at the sample's time, null while its object is gone.
            public Pose? PoseOf(Anchor anchor, Func<RecordedObject<GameObject>, Pose?> poseOf,
                Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
            {
                if (anchor.Target != FixationTarget.Object)
                    return Pose.identity;
                if (poseOf(anchor.Object) is not { } pose)
                    return null;
                return ReferenceOf(anchor) is { } reference ? SurfacePose(reference, pose, locate) : pose;
            }

            // The landing in the window's frame of what it hits.
            public Landing InFrame(Landing landing, Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate) =>
                ReferenceOf(landing.Own) is { } reference
                    ? landing.Reframed(SurfacePose(reference, landing.OwnPose, locate))
                    : landing;

            public void Add(Landing landing)
            {
                // The first on an object's surface is its reference.
                (SurfacePoint, Vector3)? reference = null;
                if (EntryOf(landing.Own) == null && landing.Surface is { } surface)
                {
                    reference = (surface, landing.Local);
                    landing = landing.Reframed(new Pose(Place(landing.OwnPose, landing.Local),
                        landing.OwnPose.rotation));
                }

                Samples.Add(landing);
                Count(new Entry
                {
                    Anchor = landing.Own, Count = 1, Sum = landing.Local, Normals = landing.Normal,
                    Reference = reference
                });
            }

            // shortcut: from one reference to the other by where they were in their object, exact on rigid objects;
            // the merge gap is too short for a surface to deform much.
            public void Merge(Window later)
            {
                foreach (var entry in later._landings)
                {
                    var shift = later.Shift(this, entry.Anchor);
                    for (var i = 0; i < later.Samples.Count; i++)
                        later.Samples[i] = later.Samples[i].Shifted(entry.Anchor, shift);
                    entry.Sum += entry.Count * shift;
                    Count(entry);
                }

                Samples.AddRange(later.Samples);
            }

            // The spot of the majority anchor, re-placed at each sample its pose was read at.
            public GazeFixation ToFixation()
            {
                var anchor = Majority;
                var centroid = Centroid(anchor);
                var posed = Samples.Where(sample => sample.PoseFor(anchor) != null)
                    .Select(sample => (Eye: sample.Sample.Pose, Pose: sample.PoseFor(anchor).Value)).ToList();
                var sky = anchor.Target == FixationTarget.Sky;
                Vector3? world = sky
                    ? null
                    : posed.Aggregate(Vector3.zero, (sum, sample) => sum + Place(sample.Pose, centroid)) / posed.Count;
                var distance = sky
                    ? float.PositiveInfinity
                    : posed.Average(sample => Vector3.Distance(sample.Eye.position, Place(sample.Pose, centroid)));
                var dispersion = posed.Max(sample => Offset(sample.Eye, anchor, centroid, sample.Pose));
                var normal = EntryOf(anchor).Normals.normalized;
                var eye = Samples.Aggregate(Vector3.zero, (sum, sample) => sum + sample.Sample.Pose.position) /
                          Samples.Count;
                var reference = ReferenceOf(anchor);
                return new GazeFixation(Start, End, anchor.Target, anchor.Object,
                    sky ? centroid.normalized : centroid + ReferenceLocal(anchor), normal, world, eye, distance,
                    dispersion, Samples.Count, reference?.Point, reference != null ? centroid : Vector3.zero);
            }

            private Entry EntryOf(Anchor anchor) => _landings.Find(entry => entry.Anchor == anchor);

            private (SurfacePoint Point, Vector3 Local)? ReferenceOf(Anchor anchor) => EntryOf(anchor)?.Reference;

            // Where the reference of an anchor was in its object; its origin without one.
            private Vector3 ReferenceLocal(Anchor anchor) => ReferenceOf(anchor)?.Local ?? Vector3.zero;

            // An anchor keeps the reference of the first entry counted on it.
            private void Count(Entry entry)
            {
                if (EntryOf(entry.Anchor) is not { } counted)
                {
                    _landings.Add(entry);
                    return;
                }

                counted.Count += entry.Count;
                counted.Sum += entry.Sum;
                counted.Normals += entry.Normals;
            }

            private sealed class Entry
            {
                public Anchor Anchor;
                public int Count;
                public Vector3 Sum;
                public Vector3 Normals;
                public (SurfacePoint Point, Vector3 Local)? Reference;
            }
        }
    }
}
