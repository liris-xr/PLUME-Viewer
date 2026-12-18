using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>
    /// The rules a <see cref="GazeFixationDetector"/> tells saccades, fixations and smooth pursuits apart by, a group
    /// of parameters of every analysis of fixations: a saccade above 70°/s, a fixation within 1° for at least 100 ms,
    /// a smooth pursuit moving steadily over what it looks at at 2 to 30°/s for at least 100 ms.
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

        /// <summary>The I-VDT's saccade threshold (Komogortsev and Karpov 2013).</summary>
        [Unit("°/s")]
        [Tooltip("An eye turning faster in the head is in a saccade: neither a fixation nor a smooth pursuit.")]
        public float SaccadeVelocity = 70;

        /// <summary>Wide enough for the samples on either side at the 90–120 Hz of VR eye trackers, short enough not to
        /// blur a saccade of 20 ms or more into its neighbours.</summary>
        [Unit("s")]
        [Tooltip("The eye's velocity at a sample is the slope of the line fitted to its gaze over this time around " +
                 "it (a Savitzky-Golay filter), at least its neighbours: longer is smoother, shorter blurs saccades " +
                 "less.")]
        public float VelocityWindow = 0.03f;

        [Unit("s")]
        [Tooltip("Shorter smooth pursuits are dropped.")]
        public float PursuitMinDuration = 0.1f;

        /// <summary>Above the drift of a fixation, well under 1°/s.</summary>
        [Unit("°/s")]
        [Tooltip("A slower gaze over what it looks at is no smooth pursuit, e.g. a fixation drifting.")]
        public float PursuitMinVelocity = 2;

        /// <summary>About the fastest the eye follows a target accurately; faster, it catches up by saccades.</summary>
        [Unit("°/s")]
        [Tooltip("A faster gaze over what it looks at is no smooth pursuit.")]
        public float PursuitMaxVelocity = 30;

        /// <summary>The t-test of a line's slope against the scatter around it: 3, for the noise around a spot to pass
        /// for motion about once in a hundred tries.</summary>
        [Unit("σ")]
        [Tooltip("A smooth pursuit's speed is at least this many times its uncertainty, from the scatter of the gaze " +
                 "around its steady motion: the eye tracker's noise around a spot is no motion.")]
        public float PursuitNoiseGuard = 3;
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
    /// Tells the gaze's saccades, fixations and smooth pursuits apart by velocity and dispersion (I-VDT, Komogortsev
    /// and Karpov 2013), fed the gaze samples in time order with what each hits, in one pass.
    /// <para>
    /// Saccades, by the velocity of the eye in the head, whatever the world does: the slope of the line fitted to the
    /// gaze's direction in the head over <see cref="FixationParameters.VelocityWindow"/> around each sample, at least
    /// its neighbours, not across a gap (a Savitzky-Golay differentiator, on uneven sample times), above
    /// <see cref="FixationParameters.SaccadeVelocity"/>.
    /// </para>
    /// <para>
    /// Fixations, by an object-anchored dispersion threshold (I-DT, Salvucci and Goldberg 2000). Each hit is kept in
    /// the frame of the object hit, from the point of its surface the window first hit on it (see
    /// <see cref="PickHit.SurfacePoint"/>), along the object's axes; a window of samples grows while the angle between
    /// the gaze and the window's spot, re-placed from where that surface point is now, stays within
    /// <see cref="FixationParameters.Dispersion"/> from the current eye. Head motion, eye counter-rotation (VOR), the
    /// motion of the object looked at and the deformation of its surface, e.g. a skinned hand bending, cancel out:
    /// following a spot of a moving object is one fixation. Where the surface point cannot be located, e.g. once the
    /// record changed its mesh, the spot is placed where the object is. The window ends after more than
    /// <see cref="FixationParameters.MaxOutliers"/> samples in a row outside it, a gap over
    /// <see cref="FixationParameters.MaxGap"/>, or once its object is gone: a saccade leaves it, so the dispersion,
    /// exact to the sample, bounds fixations, where the centred velocity also flags the samples on either side of a
    /// saccade. Consecutive windows on the same spot are merged (Tobii's merge step), as the noise of the eye tracker
    /// splits them, then those shorter than <see cref="FixationParameters.MinDuration"/> dropped; a fixation so merged
    /// is then merged with the one before when their spots, each of all its windows, are close enough: its first window
    /// alone, e.g. the end of a corrective saccade, may not be. A fixation goes to the object most of its samples hit,
    /// so samples flipping to the background at an edge stay in it. What a sample hits is the first surface drawn along
    /// its gaze: an object passing in front of the spot is hit instead, counted as an edge sample while the spot stays
    /// the same.
    /// </para>
    /// <para>
    /// Smooth pursuits, from the rest: the samples in a row neither in a fixation nor in a saccade, without a gap, for
    /// at least <see cref="FixationParameters.PursuitMinDuration"/>, whose gaze moves over what it looks at at
    /// <see cref="FixationParameters.PursuitMinVelocity"/> to <see cref="FixationParameters.PursuitMaxVelocity"/>.
    /// That motion is the angle, from the eye, between each sample's gaze and where the last sample on the same thing
    /// landed, re-placed as that thing is now, across the gaze: following a spot of a moving object is no motion.
    /// Its speed is that of the least-squares lines through it, every 200 ms (about straight on a curved path), which
    /// must be <see cref="FixationParameters.PursuitNoiseGuard"/> times their standard error at least, from the scatter
    /// around them: the noise around a spot is no pursuit. A window within the dispersion for long enough whose gaze
    /// moves so by a single line is a slow pursuit, not a fixation, unless its samples and those around make none.
    /// </para>
    /// Each sample is read once, in constant time: the samples are kept from the first not classified yet, a
    /// fixation's length behind at most, and the head's rotation, as the frame has it, places the gaze in the head.
    /// </summary>
    public sealed class GazeFixationDetector
    {
        // A smooth pursuit's path keeps a sample this far, in degrees, from the one kept before: about the eye
        // tracker's accuracy, for its noise not to zigzag the path.
        private const float PathSpacing = 1;

        // A smooth pursuit's motion is fitted by lines over this time, in seconds: long enough for the noise to average
        // out, short enough for a curved path to be about straight.
        private const double SteadyTime = 0.2;

        private readonly List<Landing> _held = new();
        private readonly List<GazeFixation> _fixations = new();
        private readonly List<SmoothPursuit> _pursuits = new();
        // Fixations whose gaze moves as in a smooth pursuit, kept if the samples around them make none; their samples
        // are those before _deferredEnd, and no saccade splits them.
        private readonly List<GazeFixation> _deferred = new();
        private int _deferredEnd;
        private readonly Pursuit _pursuit = new();
        // The last sample on each of the things hit lately, the most recent at _latest.
        private readonly LastLanding[] _lastOn = new LastLanding[4];
        private int _latest = -1;
        // The samples from _first to _count, those from _next on not classified yet.
        private Moment[] _moments = new Moment[256];
        private int _first;
        private int _next;
        private int _count;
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
            SaccadeVelocity = parameters.SaccadeVelocity;
            // A hair wider, for samples at exactly half the window on a rounded clock.
            HalfWindow = parameters.VelocityWindow / 2 + 1e-6;
            PursuitMinDuration = parameters.PursuitMinDuration;
            PursuitMinVelocity = parameters.PursuitMinVelocity;
            PursuitMaxVelocity = parameters.PursuitMaxVelocity;
            PursuitNoiseGuard = parameters.PursuitNoiseGuard;
        }

        // Its rules (see FixationParameters), fixed once it is made.
        private float Dispersion { get; }
        private double MinDuration { get; }
        private double MaxGap { get; }
        private int MaxOutliers { get; }
        private double MergeGap { get; }
        private float MergeAngle { get; }
        private float SaccadeVelocity { get; }
        private double HalfWindow { get; }
        private double PursuitMinDuration { get; }
        private double PursuitMinVelocity { get; }
        private double PursuitMaxVelocity { get; }
        private double PursuitNoiseGuard { get; }

        /// <summary>The smooth pursuits found, in time order, once the last sample is added (see
        /// <see cref="Finish"/>).</summary>
        public IReadOnlyList<SmoothPursuit> Pursuits => _pursuits;

        /// <summary>
        /// The gaze fixations and smooth pursuits of a time range of a record, replaying it twice: each gaze sample, at
        /// the eye tracker's rate, picks what its centre hits (see <see cref="GazeSource.Pick"/>), the first surface
        /// drawn along it, through the objects ignored. Each in time order, named after its object as the hierarchy
        /// named it when first hit.
        /// </summary>
        public static async Task<(IReadOnlyList<GazeFixation> Fixations, IReadOnlyList<SmoothPursuit> Pursuits)>
            DetectAsync(Record record, TimeRange range, GazeSource gaze, RecordedObject<GameObject>[] ignored,
                FixationParameters parameters)
        {
            // The first replay draws what each sample hits, read back once at its end: a GPU round trip per sample
            // would cost more than all the rest. The second feeds them to the detector, with the frames' poses.
            var picked = new List<(int Frame, IReadOnlyList<GazeSample> Samples, Quaternion Head,
                Task<PickHit?>[] Hits)>();
            var index = 0;
            await foreach (var frame in record.ReplayFramesAsync(range))
            {
                frame.Hide(ignored);
                var samples = gaze.SamplesIn(frame);
                if (samples.Count > 0)
                {
                    var hits = new Task<PickHit?>[samples.Count];
                    for (var i = 0; i < hits.Length; i++)
                        hits[i] = gaze.PickAsync(frame, samples[i].Pose);
                    picked.Add((index, samples, frame.Find(gaze.Camera).transform.rotation, hits));
                }

                index++;
            }

            AsyncGPUReadback.WaitAllRequests();

            var detector = new GazeFixationDetector(parameters);
            var names = new Dictionary<RecordedObject<GameObject>, string>();
            var next = 0;
            index = 0;
            await foreach (var frame in record.ReplayFramesAsync(range))
            {
                if (next == picked.Count || picked[next].Frame != index++)
                    continue;

                var (_, samples, head, hits) = picked[next++];
                // Made once a frame, not per sample.
                Func<RecordedObject<GameObject>, Pose?> poseOf = frame.PoseOf;
                Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = frame.Locate;
                for (var i = 0; i < hits.Length; i++)
                {
                    var hit = await hits[i];
                    if (hit is { Object: { IsEmpty: false } obj } && !names.ContainsKey(obj))
                        names[obj] = frame.Find(obj)?.name;
                    detector.Add(samples[i], head, hit, poseOf, locate);
                }
            }

            var fixations = detector.Finish();
            string NameOf(FixationTarget target, RecordedObject<GameObject> obj) => target switch
            {
                FixationTarget.Sky => "(sky)",
                FixationTarget.Unidentified => "(unidentified)",
                _ => names.TryGetValue(obj, out var name) && name != null ? name : obj.ToString()
            };
            foreach (var fixation in fixations)
                fixation.Name = NameOf(fixation.Target, fixation.Object);
            foreach (var pursuit in detector.Pursuits)
                pursuit.Name = NameOf(pursuit.Target, pursuit.Object);
            return (fixations, detector.Pursuits);
        }

        /// <summary>Adds the next gaze sample.</summary>
        /// <param name="head">The head's rotation in the world at the sample's time, e.g. its XR camera's: the gaze's
        /// velocity is that of the eye in it.</param>
        /// <param name="hit">What its gaze hits (see <see cref="GazeSource.Pick"/>), null for nothing.</param>
        /// <param name="poseOf">The world pose of a recorded object at the sample's time, null while it is gone, e.g.
        /// <c>frame.PoseOf</c>.</param>
        /// <param name="locate">Where a point of a surface is at the sample's time, null when it cannot be located, e.g.
        /// <c>frame.Locate</c>; none when null, the spots then placed where their objects are.</param>
        public void Add(GazeSample sample, Quaternion head, PickHit? hit,
            Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = null)
        {
            if (_window != null && sample.Time - _lastTime > MaxGap)
                Close();
            _lastTime = sample.Time;
            var landing = Land(sample, hit, poseOf);
            // Kept first: a window it closes classifies the samples before, which it is a neighbour of.
            Keep(landing, head, poseOf, locate);
            Step(landing, poseOf, locate);
        }

        /// <summary>The fixations found, in time order, once the last sample is added; the smooth pursuits found then
        /// in <see cref="Pursuits"/>.</summary>
        public IReadOnlyList<GazeFixation> Finish()
        {
            Close();
            Flush();
            if (_previous != null)
                Emit(_previous);
            _previous = null;
            ClassifyBefore(double.PositiveInfinity);
            EndPursuit();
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
                Emit(_previous);
            _previous = complete;
        }

        // A fixation, complete: the samples before it classified, then it kept unless its gaze moves over what it looks
        // at as in a smooth pursuit, its samples then classified as the others.
        private void Emit(Window window)
        {
            var fixation = window.ToFixation();
            ClassifyBefore(fixation.Start);
            var end = _next;
            while (end < _count && _moments[end].Time <= fixation.End)
                end++;
            if (IsMoving(_next, end))
            {
                _deferred.Add(fixation);
                _deferredEnd = end;
                return;
            }

            EndPursuit();
            _fixations.Add(fixation);
            _next = end;
            // The velocity filter reaches back half its window from the next sample, at least to the one before.
            var time = _next < _count ? _moments[_next].Time : _lastTime;
            var first = Math.Max(_first, _next - 1);
            while (first > _first && time - _moments[first - 1].Time <= HalfWindow)
                first--;
            _first = first;
        }

        // The samples before a time, outside any fixation: in a smooth pursuit unless in a saccade.
        private void ClassifyBefore(double time)
        {
            for (; _next < _count && _moments[_next].Time < time; _next++)
            {
                ref var moment = ref _moments[_next];
                var saccade = _next >= _deferredEnd && IsSaccade(_next);
                if (saccade || _pursuit.IsOpen && moment.Time - _pursuit.End > MaxGap)
                    EndPursuit();
                if (!saccade)
                    _pursuit.Add(moment.Time, moment.Path, moment.Point);
            }
        }

        private void EndPursuit()
        {
            if (!_pursuit.IsOpen)
                return;
            if (IsPursuit(_pursuit.Fit, true))
                _pursuits.Add(_pursuit.ToPursuit());
            else
                _fixations.AddRange(_deferred);
            _deferred.Clear();
            _pursuit.Clear();
        }

        // Whether the gaze of the samples from one index to another, within the dispersion, moves over what it looks
        // at as in a slow smooth pursuit: by a single line, which a small step within, e.g. a microsaccade, barely
        // tilts over a long fixation.
        private bool IsMoving(int from, int to)
        {
            var fit = new MotionFit(double.PositiveInfinity);
            for (var i = from; i < to; i++)
                fit.Add(_moments[i].Time, _moments[i].Path);
            return IsPursuit(fit, false);
        }

        // Whether a motion is as fast as a smooth pursuit's, beyond the noise; if whole, not too fast, long enough.
        private bool IsPursuit(MotionFit fit, bool whole)
        {
            var (speed, error) = fit.Result();
            return speed >= PursuitMinVelocity && speed >= PursuitNoiseGuard * error &&
                   (!whole || speed <= PursuitMaxVelocity && fit.Duration >= PursuitMinDuration);
        }

        // Whether a sample is in a saccade: it and a neighbour, without a gap, faster than the threshold, for the
        // noise of a lone sample not to read as one; a saccade of 20 ms or more spans two samples.
        private bool IsSaccade(int index)
        {
            if (EyeSpeed(index) <= SaccadeVelocity)
                return false;
            bool Fast(int neighbour) => Math.Abs(_moments[neighbour].Time - _moments[index].Time) <= MaxGap &&
                                        EyeSpeed(neighbour) > SaccadeVelocity;
            return index > _first && Fast(index - 1) || index < _count - 1 && Fast(index + 1);
        }

        // The eye's angular speed in the head at a sample, in degrees per second: the slope of the least-squares line
        // through the gaze's directions in the head within half the velocity window on either side, at least its
        // neighbours, not across a gap (a Savitzky-Golay differentiator, on uneven times).
        private float EyeSpeed(int index)
        {
            var time = _moments[index].Time;
            var from = index;
            while (from > _first && _moments[from].Time - _moments[from - 1].Time <= MaxGap &&
                   (from == index || time - _moments[from - 1].Time <= HalfWindow))
                from--;
            var to = index;
            while (to < _count - 1 && _moments[to + 1].Time - _moments[to].Time <= MaxGap &&
                   (to == index || _moments[to + 1].Time - time <= HalfWindow))
                to++;
            if (from == to)
                return 0;

            double meanTime = 0;
            for (var i = from; i <= to; i++)
                meanTime += _moments[i].Time - time;
            meanTime /= to - from + 1;
            double spread = 0;
            var slope = Vector3.zero;
            for (var i = from; i <= to; i++)
            {
                var dt = _moments[i].Time - time - meanTime;
                spread += dt * dt;
                slope += (float)dt * _moments[i].EyeInHead;
            }

            return spread > 0 ? (float)(slope.magnitude / spread) * Mathf.Rad2Deg : 0;
        }

        // Keeps a sample, for its velocity, its motion over what it looks at, and where it lands.
        private void Keep(in Landing landing, Quaternion head, Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
        {
            if (_count == _moments.Length)
            {
                // Those before the first kept are no longer read.
                Array.Copy(_moments, _first, _moments, 0, _count - _first);
                (_count, _next, _first) = (_count - _first, _next - _first, 0);
                if (_count > _moments.Length / 2)
                    Array.Resize(ref _moments, _moments.Length * 2);
            }

            var sample = landing.Sample;
            _moments[_count++] = new Moment
            {
                Time = sample.Time, EyeInHead = Quaternion.Inverse(head) * sample.Pose.forward,
                Path = PathOf(landing, head, poseOf, locate),
                Point = new PursuitPoint(sample.Time, landing.Own.Target, landing.Own.Object, landing.Local,
                    landing.Surface, sample.Pose.position, sample.Pose.forward)
            };
        }

        // Where the gaze is over what it looks at, in degrees across the gaze, upright in the head: from the last
        // sample on the same thing, else the one before, by the angle between its gaze and where that sample landed,
        // re-placed now.
        private Vector2 PathOf(in Landing landing, Quaternion head, Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
        {
            var time = landing.Sample.Time;
            var own = -1;
            var oldest = 0;
            for (var i = 0; i < _lastOn.Length; i++)
            {
                if (_lastOn[i].Used && _lastOn[i].Anchor == landing.Own)
                    own = i;
                if (!_lastOn[i].Used || _lastOn[oldest].Used && _lastOn[i].Time < _lastOn[oldest].Time)
                    oldest = i;
            }

            var reference = own >= 0 && time - _lastOn[own].Time <= MaxGap ? own
                : _latest >= 0 && time - _lastOn[_latest].Time <= MaxGap ? _latest : -1;
            var path = reference >= 0 ? _lastOn[reference].Path : Vector2.zero;
            if (reference >= 0 && _lastOn[reference].PlaceNow(poseOf, locate) is { } spot)
            {
                var eye = landing.Sample.Pose;
                var toSpot = _lastOn[reference].Anchor.Target == FixationTarget.Sky
                    ? spot
                    : (spot - eye.position).normalized;
                // Across the gaze, along the head's horizontal and its up: in degrees for small angles.
                var right = Vector3.Cross(head * Vector3.up, eye.forward).normalized;
                var up = Vector3.Cross(eye.forward, right);
                var offset = (eye.forward - toSpot) * Mathf.Rad2Deg;
                path += new Vector2(Vector3.Dot(offset, right), Vector3.Dot(offset, up));
            }

            var slot = own >= 0 ? own : oldest;
            _lastOn[slot] = new LastLanding
            {
                Used = true, Anchor = landing.Own, Local = landing.Local, Surface = landing.Surface, Time = time,
                Path = path
            };
            _latest = slot;
            return path;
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

        // A sample kept: its time, its gaze's direction in the head, its motion over what it looks at, where it lands.
        private struct Moment
        {
            public double Time;
            public Vector3 EyeInHead;
            public Vector2 Path;
            public PursuitPoint Point;
        }

        // The last sample on a thing hit, to measure the gaze's motion over it from.
        private struct LastLanding
        {
            public bool Used;
            public Anchor Anchor;
            public Vector3 Local;
            public SurfacePoint? Surface;
            public double Time;
            public Vector2 Path;

            // Where it landed, as its thing is now: for the sky, the direction it looked along; null while its object
            // is gone.
            public Vector3? PlaceNow(Func<RecordedObject<GameObject>, Pose?> poseOf,
                Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
            {
                if (Anchor.Target != FixationTarget.Object)
                    return Local;
                if (Surface is { } surface && locate?.Invoke(surface) is { } located)
                    return located.Position;
                return poseOf(Anchor.Object) is { } pose ? Place(pose, Local) : null;
            }
        }

        // The samples in a row of a smooth pursuit to be: their motion, the things they hit, their path.
        private sealed class Pursuit
        {
            private readonly Dictionary<(FixationTarget, RecordedObject<GameObject>), int> _hits = new();
            private readonly List<PursuitPoint> _path = new();
            private Vector2 _lastKept;
            private PursuitPoint _last;
            private bool _lastIsKept;
            private double _start;

            public MotionFit Fit;
            public bool IsOpen => _path.Count > 0;
            public double End { get; private set; }

            public void Add(double time, Vector2 path, PursuitPoint point)
            {
                if (!IsOpen)
                {
                    _start = time;
                    Fit = new MotionFit(SteadyTime);
                }

                End = time;
                Fit.Add(time, path);
                var key = (point.Target, point.Object);
                _hits[key] = _hits.TryGetValue(key, out var count) ? count + 1 : 1;
                _last = point;
                _lastIsKept = !IsOpen || (path - _lastKept).magnitude >= PathSpacing;
                if (!_lastIsKept)
                    return;
                _path.Add(point);
                _lastKept = path;
            }

            // Its path ends at its last sample.
            public SmoothPursuit ToPursuit()
            {
                if (!_lastIsKept)
                    _path.Add(_last);
                var most = 0;
                (FixationTarget Target, RecordedObject<GameObject> Object) majority = default;
                foreach (var (key, count) in _hits)
                    if (count > most)
                        (most, majority) = (count, key);
                return new SmoothPursuit(_start, End, majority.Target, majority.Object, _path.ToArray(),
                    (float)Fit.Result().Speed);
            }

            public void Clear()
            {
                _hits.Clear();
                _path.Clear();
            }
        }

        // Steady motion fitted to a path over time, span by span: the mean speed of their least-squares lines, and its
        // standard error from the scatter around them.
        private struct MotionFit
        {
            private readonly double _span;
            private double _originTime;
            private Vector2 _originPath;
            private Line _previous;
            private Line _current;
            private double _speeds;
            private double _errors;
            private int _samples;

            public MotionFit(double span)
            {
                this = default;
                _span = span;
            }

            public double Duration { get; private set; }

            public void Add(double time, Vector2 path)
            {
                if (_previous.Count + _current.Count == 0)
                    (_originTime, _originPath) = (time, path);
                var t = time - _originTime;
                Duration = t;
                // The one before is kept open, for a short last one to join it.
                if (_current.Count > 0 && t - _current.First >= _span)
                {
                    Commit(_previous);
                    (_previous, _current) = (_current, default);
                }

                _current.Add(t, path - _originPath);
            }

            // In the path's units per second, weighed by their samples.
            public (double Speed, double Error) Result()
            {
                var fit = this;
                var current = _current;
                if (current.Count < 3 || current.Last - current.First < _span / 2)
                {
                    fit._previous.Add(current);
                    current = default;
                }

                fit.Commit(fit._previous);
                fit.Commit(current);
                return fit._samples == 0
                    ? (0, double.PositiveInfinity)
                    : (fit._speeds / fit._samples, Math.Sqrt(fit._errors / fit._samples));
            }

            private void Commit(Line line)
            {
                if (line.Fit() is not { } fitted)
                    return;
                _speeds += fitted.Speed * line.Count;
                _errors += fitted.Error * fitted.Error * line.Count;
                _samples += line.Count;
            }
        }

        // Sums for the least-squares line through points over time.
        private struct Line
        {
            public int Count;
            public double First;
            public double Last;
            private double _t, _tt, _x, _y, _tx, _ty, _xx, _yy;

            public void Add(double t, Vector2 p)
            {
                if (Count == 0)
                    First = t;
                Last = t;
                Count++;
                _t += t;
                _tt += t * t;
                _x += p.x;
                _y += p.y;
                _tx += t * p.x;
                _ty += t * p.y;
                _xx += p.x * p.x;
                _yy += p.y * p.y;
            }

            public void Add(Line other)
            {
                if (other.Count == 0)
                    return;
                if (Count == 0)
                {
                    this = other;
                    return;
                }

                Last = other.Last;
                Count += other.Count;
                _t += other._t;
                _tt += other._tt;
                _x += other._x;
                _y += other._y;
                _tx += other._tx;
                _ty += other._ty;
                _xx += other._xx;
                _yy += other._yy;
            }

            // Its speed, less what the noise adds to it on average, and the standard error of each of its velocity's
            // components from the scatter around it; null under 3 points.
            public (double Speed, double Error)? Fit()
            {
                if (Count < 3)
                    return null;
                var spread = _tt - _t * _t / Count;
                if (spread <= 0)
                    return null;
                var vx = (_tx - _t * _x / Count) / spread;
                var vy = (_ty - _t * _y / Count) / spread;
                var scatter = _xx - _x * _x / Count + _yy - _y * _y / Count - (vx * vx + vy * vy) * spread;
                var variance = Math.Max(scatter, 0) / (2 * (Count - 2)) / spread;
                // Each noisy component adds its variance to the squared speed's expectation.
                return (Math.Sqrt(Math.Max(vx * vx + vy * vy - 2 * variance, 0)), Math.Sqrt(variance));
            }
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
            public Anchor Majority
            {
                get
                {
                    var best = _landings[0];
                    for (var i = 1; i < _landings.Count; i++)
                        if (_landings[i].Count > best.Count)
                            best = _landings[i];
                    return best.Anchor;
                }
            }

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
                if (EntryOf(landing.Own) is { } counted)
                {
                    Samples.Add(landing);
                    counted.Count++;
                    counted.Sum += landing.Local;
                    counted.Normals += landing.Normal;
                    return;
                }

                // The first on an object's surface is its reference.
                (SurfacePoint, Vector3)? reference = null;
                if (landing.Surface is { } surface)
                {
                    reference = (surface, landing.Local);
                    landing = landing.Reframed(new Pose(Place(landing.OwnPose, landing.Local),
                        landing.OwnPose.rotation));
                }

                Samples.Add(landing);
                _landings.Add(new Entry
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

            private Entry EntryOf(Anchor anchor)
            {
                foreach (var entry in _landings)
                    if (entry.Anchor == anchor)
                        return entry;
                return null;
            }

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
