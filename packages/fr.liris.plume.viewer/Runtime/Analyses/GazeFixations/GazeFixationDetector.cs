using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using static PLUME.Viewer.Analyses.GazeFixations.GazeGeometry;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>
    /// The rules a <see cref="GazeFixationDetector"/> tells saccades, fixations and smooth pursuits apart by, a group
    /// of parameters of every analysis of fixations: a saccade above 30 to 70°/s as the recording's noise allows, a
    /// fixation within 1° for at least 100 ms, more for a noisy recording, a smooth pursuit moving steadily over what
    /// it looks at at 2 to 30°/s for at least 100 ms, beyond the noise.
    /// </summary>
    public class FixationParameters : AnalysisParameters
    {
        /// <summary>At least: a noisy recording's is wider (see <see cref="GazeNoise.DispersionLimit"/>).</summary>
        [Unit("°")]
        [Tooltip("The largest angle between a gaze sample and the mean gaze of its fixation, from the eye, relative " +
                 "to what it looks at; wider for a noisy recording, 3 times its precision, for its noise not to " +
                 "split fixations.")]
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

        /// <summary>The I-VDT's saccade threshold (Komogortsev and Karpov 2013), the highest the recording's own goes
        /// (see <see cref="GazeNoise.SaccadeVelocity"/>).</summary>
        [Unit("°/s")]
        [Tooltip("An eye turning faster in the head is in a saccade: neither a fixation nor a smooth pursuit. The " +
                 "threshold adapts to the recording's noise, from 30°/s up to this.")]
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

        /// <summary>The t-test of a line's slope against the noise: 3, for the noise around a spot to pass for motion
        /// about once in a hundred tries.</summary>
        [Unit("σ")]
        [Tooltip("A smooth pursuit's speed is at least this many times its uncertainty, from the scatter of the gaze " +
                 "around its steady motion and the eye tracker's noise drifting over its duration: the noise around " +
                 "a spot is no motion.")]
        public float PursuitNoiseGuard = 3;

        /// <summary>About the accuracy of VR eye trackers, the margin around areas of interest that Orquin et al.
        /// (2016) recommend.</summary>
        [Unit("°")]
        [Tooltip("A gaze this close to the edge of an object in front of what it hits looks at that object: a small " +
                 "or thin one is not lost to what is behind it for the eye tracker's inaccuracy.")]
        public float ObjectTolerance = 1;
    }

    /// <summary>What a gaze fixation is anchored to.</summary>
    public enum FixationTarget
    {
        /// <summary>A recorded object: the spot looked at follows it as it moves, as long as it moves no farther than a
        /// fixation spreads (see <see cref="GazeFixationDetector"/>).</summary>
        Object,

        /// <summary>Geometry the record does not identify, taken as static.</summary>
        Unidentified,

        /// <summary>Nothing hit: a point at infinity along the gaze, static in the world.</summary>
        Sky,

        /// <summary>A spot static in the world, the gaze holding on it while the object it hits moves under it, e.g.
        /// one carried along the line of sight towards where the eye looks.</summary>
        World
    }

    /// <summary>Gaze samples in a row that stay on one spot of what they look at (see
    /// <see cref="GazeFixationDetector"/>).</summary>
    public sealed class GazeFixation : GazeEvent
    {
        internal GazeFixation(double start, double end, AnchoredSpot spot, Vector3? worldCentroid, Vector3 eye,
            float distance, float dispersion, int sampleCount) : base(start, end)
        {
            Spot = spot;
            WorldCentroid = worldCentroid;
            Eye = eye;
            Distance = distance;
            Dispersion = dispersion;
            SampleCount = sampleCount;
        }

        /// <summary>What most of its samples hit, the parts of an object counted as one (see
        /// <see cref="GazeFixationDetector.Add"/>); a spot in the world when the gaze held still there, not on it.
        /// </summary>
        public override FixationTarget Target => Spot.Target;

        /// <summary>The part of that object most of its samples hit; empty unless <see cref="Target"/> is an object.
        /// </summary>
        public override RecordedObject<GameObject> Object => Spot.Object;

        /// <summary>The spot looked at, the mean of where its samples landed, kept on the point of its object's surface
        /// its first sample on it hit: its <see cref="AnchoredSpot.Local"/> in metres in the object's frame (in the
        /// world for unidentified geometry or a spot in the world), for the sky the mean gaze direction; its
        /// <see cref="AnchoredSpot.Normal"/> the mean normal there.</summary>
        public AnchoredSpot Spot { get; }

        /// <summary>The spot looked at in the world, its mean over the fixation as the object moved; null for the
        /// sky.</summary>
        public Vector3? WorldCentroid { get; }

        /// <summary>The mean position of the eye, in the world.</summary>
        public Vector3 Eye { get; }

        /// <summary>The mean distance from the eye to the spot, in metres; infinity for the sky.</summary>
        public float Distance { get; }

        /// <summary>The largest angle, in degrees, between a sample's gaze and the fixation's mean gaze, each from its
        /// sample's eye relative to where the spot is then: the one its samples were held within.</summary>
        public float Dispersion { get; }

        /// <summary>The radius of the area looked at around the spot, in metres: its dispersion seen at its distance,
        /// at least 0.5°, about the accuracy of VR eye trackers; infinity for the sky.</summary>
        public float Radius => Distance * Mathf.Tan(Mathf.Max(Dispersion, 0.5f) * Mathf.Deg2Rad);

        public int SampleCount { get; }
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
    /// its neighbours, not across a gap (a Savitzky-Golay differentiator, on uneven sample times), less its median over
    /// 200 ms around, which a saccade, 80 ms at most, leaves out: what is slower than a saccade, the eye
    /// counter-rotating as the head turns (VOR) or following a target, is cancelled. A saccade is a run of samples in a row faster than
    /// the recording's onset threshold, at least two, for a lone noisy sample not to read as one, one of them faster
    /// than its peak threshold (Nyström and Holmqvist 2010, see <see cref="GazeNoise"/>); without the noise measured,
    /// both are <see cref="FixationParameters.SaccadeVelocity"/>. The samples of the 40 ms after a saccade, its
    /// glissade as the eye settles, outside a fixation, are the saccade's, not a smooth pursuit's: a fixation is held
    /// within its dispersion from its first sample, so it cannot take them in.
    /// </para>
    /// <para>
    /// Fixations, by an object-anchored dispersion threshold (I-DT, Salvucci and Goldberg 2000), its dispersion the
    /// largest angle between a sample's gaze and the window's mean gaze (Blignaut 2009), as the I-DT of VR measures it
    /// on gaze directions (Llanes-Jurado et al. 2020). Each hit is kept in the frame of the object hit, from the point
    /// of its surface the window first hit on it (see <see cref="PickHit.SurfacePoint"/>), along the object's axes;
    /// each sample's gaze is taken as angles across it from where the window's first spot on that object is then, seen
    /// from its eye, and a window of samples grows while all of them, the new one with them, stay within the
    /// dispersion limit of their mean, <see cref="FixationParameters.Dispersion"/> or wider for a noisy recording (see
    /// <see cref="GazeNoise.DispersionLimit"/>): the dispersion tested is the one reported, exactly,
    /// kept in constant time by the convex hull of those angles, whose vertex farthest from the mean is the farthest
    /// sample. Head motion, eye counter-rotation (VOR), the motion of the object looked at and the deformation of its
    /// surface, e.g. a skinned hand bending, cancel out: the gaze held on a spot of an object is one window however
    /// the object moves, a smooth pursuit of it where the spot moves in the world (see below). Where the surface point
    /// cannot be located, e.g. once the record changed its mesh, the spot is placed where the object is. A window
    /// whose gaze holds still in the world but not on the object it hits, e.g. one carried along the line of sight
    /// towards where the eye looks, is a fixation in the world's frame (gaze-in-world, Kothari et al. 2020), on a spot
    /// static in the world: an object moving under a still gaze does not move it. The window ends after more than
    /// <see cref="FixationParameters.MaxOutliers"/> samples in a row outside it, a gap over
    /// <see cref="FixationParameters.MaxGap"/>, or once its object is gone: a saccade leaves it, so the dispersion,
    /// exact to the sample, bounds fixations, where the centred velocity also flags the samples on either side of a
    /// saccade. Consecutive windows on the same spot are merged (Tobii's merge step), as the noise of the eye tracker
    /// splits them, when their mean gazes are within <see cref="FixationParameters.MergeAngle"/> and all their samples
    /// within the dispersion of the mean of both, then those shorter than <see cref="FixationParameters.MinDuration"/>
    /// dropped; a fixation so merged is then merged with the one before when their spots, each of all its windows, are
    /// close enough: its first window alone, e.g. the end of a corrective saccade, may not be. A fixation goes to the
    /// object most of its samples hit, the parts of an object counted as one (see
    /// <see cref="GazeEventReplay.DetectAsync"/>), so samples flipping to the background at an edge stay in it. What a sample hits is the first surface drawn along
    /// its gaze: an object passing in front of the spot is hit instead, counted as an edge sample while the spot stays
    /// the same.
    /// </para>
    /// <para>
    /// Smooth pursuits, from the rest: the samples in a row neither in a fixation nor in a saccade, without a gap, for
    /// at least <see cref="FixationParameters.PursuitMinDuration"/> and farther than the eye tracker's accuracy, 1°,
    /// whose gaze moves over what it looks at at
    /// <see cref="FixationParameters.PursuitMinVelocity"/> to <see cref="FixationParameters.PursuitMaxVelocity"/>, and in
    /// the world too: a gaze still in the world, what it hits moving under it, is a fixation in the world.
    /// That motion is the angle, from the eye, between each sample's gaze and where the last sample on the same thing
    /// landed, re-placed as that thing is now, across the gaze: following a spot of a moving object is no motion.
    /// Its speed is that of the least-squares lines through it, every 200 ms (about straight on a curved path), which
    /// must be <see cref="FixationParameters.PursuitNoiseGuard"/> times their standard error at least: from the scatter
    /// around them, or from the recording's noise as it drifts over their duration, whichever is larger (see
    /// <see cref="GazeNoise"/>), the effective number of samples of coloured noise being far fewer than its samples:
    /// the noise around a spot is no pursuit. A window within the dispersion for long enough whose gaze moves so by a
    /// single line, as far as a pursuit, in the world for a fixation in the world, is a slow pursuit, not
    /// a fixation, unless its samples and those around make none; the glissade of the saccade before left out.
    /// </para>
    /// <para>
    /// Smooth pursuits of an object, from the fixations on one (Lappi 2016; Dar et al. 2021 in VR): a fixation is the
    /// gaze still in the world, so a gaze held on a spot of an object that moves in the world as seen from the eye,
    /// e.g. one carried by the hand, follows it, a smooth pursuit (gaze-in-world, Kothari et al. 2020), not a fixation
    /// in the object's frame. The spot's path, from the object's poses, is free of the gaze's noise: where it moves at
    /// <see cref="FixationParameters.PursuitMinVelocity"/> or more, before and after, for at least
    /// <see cref="FixationParameters.PursuitMinDuration"/> and farther than the dispersion limit, the window is a
    /// smooth pursuit of the object, drawn where the spot went in the world, and fixations on that spot where it
    /// holds still, as long as a fixation. The gaze, within the dispersion limit of the spot, moved in the world
    /// with it, beyond its noise, so the noise needs no test there; a hand's tremor, fast but within a fraction of a
    /// degree, is no pursuit, nor is the eye's own motion before a still spot. No upper speed: the gaze did stay on
    /// it.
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
        internal const double SteadyTime = 0.2;

        // A glissade, the eye settling after a saccade, lasts this long at most, in seconds (Nyström and Holmqvist
        // 2010).
        private const double GlissadeTime = 0.04;

        private readonly List<Landing> _held = new();
        private readonly List<GazeFixation> _fixations = new();
        private readonly List<SmoothPursuit> _pursuits = new();
        // Fixations whose gaze moves as in a smooth pursuit, kept if the samples around them make none; their samples
        // are those before _deferredEnd, and no saccade splits them.
        private readonly List<GazeFixation> _deferred = new();
        private int _deferredEnd;
        private readonly Pursuit _pursuit;
        private readonly GazeNoise _noise;
        private readonly float _dispersionAsked;
        // The last sample classified in a saccade's time.
        private double _saccadeEnd = double.NegativeInfinity;
        // Reused to sort velocities, for their median.
        private float[] _sorted = Array.Empty<float>();
        // The last sample on each of the things hit lately, the most recent at _latest.
        private readonly LastLanding[] _lastOn = new LastLanding[4];
        private int _latest = -1;
        // Where the last sample landed in the world, and the gaze's path in the world then.
        private (double Time, AnchoredSpot Spot, Vector2 Path) _lastInWorld = (double.NegativeInfinity, default,
            default);
        // The samples from _first to _count, those from _next on not classified yet.
        private Moment[] _moments = new Moment[256];
        private int _first;
        private int _next;
        private int _count;
        private FixationWindow _window;
        // The last windows merged, kept until a window that cannot merge with them, at least as long as the shortest
        // fixation, replaces them.
        private FixationWindow _pending;
        // The fixation before the pending one, kept until the pending one is complete, which may merge with it.
        private FixationWindow _previous;
        private double _lastTime = double.NegativeInfinity;

        /// <param name="parameters">Its rules, the defaults when null.</param>
        /// <param name="noise">The noise of the gaze to be added (see <see cref="GazeNoise.Measure"/>), which its
        /// saccade thresholds, dispersion limit and smooth pursuits' test adapt to; when null, the saccade threshold is
        /// <see cref="FixationParameters.SaccadeVelocity"/>, the dispersion limit
        /// <see cref="FixationParameters.Dispersion"/>, and a pursuit's test takes the noise as white.</param>
        public GazeFixationDetector(FixationParameters parameters = null, GazeNoise noise = null)
        {
            parameters ??= new FixationParameters();
            _noise = noise;
            _dispersionAsked = parameters.Dispersion;
            _pursuit = new Pursuit(noise);
            Dispersion = noise?.DispersionLimit(parameters.Dispersion) ?? parameters.Dispersion;
            MinDuration = parameters.MinDuration;
            MaxGap = parameters.MaxGap;
            MaxOutliers = parameters.MaxOutliers;
            MergeGap = parameters.MergeGap;
            MergeAngle = parameters.MergeAngle;
            SaccadeVelocity = noise?.SaccadeVelocity ?? parameters.SaccadeVelocity;
            SaccadeOnsetVelocity = noise?.SaccadeOnsetVelocity ?? parameters.SaccadeVelocity;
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
        private float SaccadeOnsetVelocity { get; }
        private double HalfWindow { get; }
        private double PursuitMinDuration { get; }
        private double PursuitMinVelocity { get; }
        private double PursuitMaxVelocity { get; }
        private double PursuitNoiseGuard { get; }

        /// <summary>Adds the next gaze sample.</summary>
        /// <param name="head">The head's rotation in the world at the sample's time, e.g. its XR camera's: the gaze's
        /// velocity is that of the eye in it.</param>
        /// <param name="hit">What its gaze hits (see <see cref="GazeSource.Pick"/>), null for nothing.</param>
        /// <param name="poseOf">The world pose of a recorded object at the sample's time, null while it is gone, e.g.
        /// <c>frame.PoseOf</c>.</param>
        /// <param name="locate">Where a point of a surface is at the sample's time, null when it cannot be located, e.g.
        /// <c>frame.Locate</c>; none when null, the spots then placed where their objects are.</param>
        /// <param name="unit">What the object hit counts as for the object most samples hit, e.g. a controller for its
        /// thumbstick (see <see cref="GazeEventReplay.DetectAsync"/>); the object hit when empty.</param>
        public void Add(GazeSample sample, Quaternion head, PickHit? hit,
            Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = null,
            RecordedObject<GameObject> unit = default)
        {
            if (_window != null && sample.Time - _lastTime > MaxGap)
                Close();
            _lastTime = sample.Time;
            // The gaze held on, no new measure: no gap, the window lasting until it unless it repeats an outlier,
            // nothing else.
            if (sample.Repeats)
            {
                if (_held.Count == 0)
                    _window?.HoldUntil(sample.Time);
                return;
            }

            var landing = Land(sample, hit, poseOf, unit);
            // Kept first: a window it closes classifies the samples before, which it is a neighbour of.
            Keep(landing, head, poseOf, locate);
            Step(landing, poseOf, locate);
        }

        /// <summary>The fixations and smooth pursuits found, once the last sample is added, with the noise it adapted
        /// to.</summary>
        public GazeEvents Finish()
        {
            Close();
            Flush();
            if (_previous != null)
                Emit(_previous);
            _previous = null;
            ClassifyBefore(double.PositiveInfinity);
            EndPursuit();
            return new GazeEvents(_fixations, _pursuits, _noise, _dispersionAsked);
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
        private void Emit(FixationWindow window)
        {
            var fixation = window.ToFixation(Dispersion);
            ClassifyBefore(fixation.Start);
            var end = _next;
            while (end < _count && _moments[end].Time <= fixation.End)
                end++;
            // The glissade of the saccade before, which its window may start in, is no motion of the gaze.
            var settled = _next;
            while (settled < end && _moments[settled].Time - _saccadeEnd <= GlissadeTime)
                settled++;
            var followed = fixation.Target == FixationTarget.Object ? Followed(window) : null;
            if (followed == null && IsMoving(settled, end, fixation.Target == FixationTarget.World))
            {
                _deferred.Add(fixation);
                _deferredEnd = end;
                return;
            }

            EndPursuit();
            if (followed == null)
                _fixations.Add(fixation);
            else
                foreach (var (from, to, pursuit) in followed)
                    if (pursuit != null)
                        _pursuits.Add(pursuit);
                    else
                        _fixations.Add(window.ToFixation(Dispersion, from, to));
            _next = end;
            // The velocity filter reaches back half its window, then its median as long again, from the next sample, at
            // least to the one before.
            var time = _next < _count ? _moments[_next].Time : _lastTime;
            var first = Math.Max(_first, _next - 1);
            while (first > _first && time - _moments[first - 1].Time <= HalfWindow + EyeVelocity.MedianTime)
                first--;
            _first = first;
        }

        // The samples before a time, outside any fixation: in a smooth pursuit unless in a saccade or its glissade.
        private void ClassifyBefore(double time)
        {
            for (; _next < _count && _moments[_next].Time < time; _next++)
            {
                ref var moment = ref _moments[_next];
                var saccade = _next >= _deferredEnd && IsSaccade(_next);
                if (saccade)
                    _saccadeEnd = moment.Time;
                if (saccade || _pursuit.IsOpen && moment.Time - _pursuit.End > MaxGap)
                    EndPursuit();
                if (!saccade && (_next < _deferredEnd || moment.Time - _saccadeEnd > GlissadeTime))
                    _pursuit.Add(moment.Time, moment.Path, moment.WorldPath, moment.Point);
            }
        }

        private void EndPursuit()
        {
            if (!_pursuit.IsOpen)
                return;
            // A gaze still in the world, what it hits moving under it, is a fixation in the world, as its window's.
            if (IsPursuit(_pursuit.Fit, true) && IsPursuit(_pursuit.WorldFit, false))
                _pursuits.Add(_pursuit.ToPursuit());
            else
                _fixations.AddRange(_deferred);
            _deferred.Clear();
            _pursuit.Clear();
        }

        // Whether the gaze of the samples from one index to another, within the dispersion, moves over what it looks
        // at, or in the world, as in a slow smooth pursuit: by a single line, which a small step within, e.g. a
        // microsaccade, barely tilts over a long fixation.
        private bool IsMoving(int from, int to, bool inWorld)
        {
            var fit = new MotionFit(double.PositiveInfinity, _noise);
            for (var i = from; i < to; i++)
                fit.Add(_moments[i].Time, inWorld ? _moments[i].WorldPath : _moments[i].Path);
            return IsPursuit(fit, false);
        }

        // A fixation on an object cut where its spot moves in the world as seen from the eye, the gaze following it,
        // into smooth pursuits on the object and fixations, in time order: null when its spot moves so nowhere. The
        // spot moves at a sample when the slopes of its path up to it and from it, from the objects' poses, without
        // the gaze's noise, are at least PursuitMinVelocity: a pursuit is such samples in a row, for PursuitMinDuration
        // or more, going farther than the dispersion limit, which a hand's tremor or slow drift does not: the gaze, held
        // within that limit of the spot, moved in the world too. Still stretches too short for a fixation are neither,
        // as short fixations are dropped elsewhere. A pursuit's path, in the world, is where the spot was.
        private List<(double Start, double End, SmoothPursuit Pursuit)> Followed(FixationWindow window)
        {
            var track = window.SpotTrack();
            var count = track.Count;
            if (count < 3 || track[^1].Time - track[0].Time < PursuitMinDuration)
                return null;

            // The spot's path across the gaze, in degrees, each step seen from the eye of its sample: the eye's own
            // motion does not move a still spot.
            var path = new Vector2[count];
            for (var i = 1; i < count; i++)
            {
                var eye = track[i].Eye.position;
                path[i] = path[i - 1] + Across((track[i].Spot - eye).normalized, (track[i - 1].Spot - eye).normalized);
            }

            float SpeedOver(int first, int last)
            {
                var line = new Line();
                for (var j = first; j <= last; j++)
                    line.Add(track[j].Time, path[j]);
                return line.Slope().magnitude;
            }

            // Over half the shortest pursuit on either side, at least a neighbour, the slower: long enough for the
            // steps of frames' poses sampled at the gaze's times to average out, and the motion's onset and end sharp.
            var halfSpan = PursuitMinDuration / 2 + 1e-6;
            var moving = new bool[count];
            for (var i = 0; i < count; i++)
            {
                var (from, to) = (i, i);
                while (from > 0 && (from == i || track[i].Time - track[from - 1].Time <= halfSpan))
                    from--;
                while (to < count - 1 && (to == i || track[to + 1].Time - track[i].Time <= halfSpan))
                    to++;
                var before = SpeedOver(from < i ? from : i, from < i ? i : to);
                var after = to > i ? SpeedOver(i, to) : before;
                moving[i] = Mathf.Min(before, after) >= PursuitMinVelocity;
            }

            var runs = new List<(int First, int Last)>();
            for (var i = 0; i < count; i++)
            {
                if (!moving[i])
                    continue;
                var last = i;
                while (last + 1 < count && moving[last + 1])
                    last++;
                if (track[last].Time - track[i].Time >= PursuitMinDuration &&
                    (path[last] - path[i]).magnitude >= Dispersion)
                    runs.Add((i, last));

                i = last;
            }

            if (runs.Count == 0)
                return null;

            var parts = new List<(double Start, double End, SmoothPursuit Pursuit)>();
            void AddStill(double start, double end)
            {
                if (end - start >= MinDuration)
                    parts.Add((start, end, null));
            }

            var still = 0;
            foreach (var (first, last) in runs)
            {
                if (first > still)
                    AddStill(still == 0 ? window.Start : track[still].Time, track[first - 1].Time);
                parts.Add((track[first].Time, track[last].Time,
                    PursuitAlong(track, path, first, last, window.Majority.Object)));
                still = last + 1;
            }

            if (still < count)
                AddStill(track[still].Time, window.End);
            return parts;
        }

        // The smooth pursuit of the samples of a spot's track from one index to another, on its object.
        private static SmoothPursuit PursuitAlong(List<(double Time, Pose Eye, Vector3 Spot)> track, Vector2[] path,
            int first, int last, RecordedObject<GameObject> obj)
        {
            var points = new List<PursuitPoint>();
            var fit = new MotionFit(SteadyTime, null);
            var kept = path[first];
            for (var i = first; i <= last; i++)
            {
                fit.Add(track[i].Time, path[i]);
                if (i != first && i != last && (path[i] - kept).magnitude < PathSpacing)
                    continue;
                kept = path[i];
                var (time, eye, spot) = track[i];
                points.Add(new PursuitPoint(time, new AnchoredSpot(FixationTarget.World, default, spot), eye.position,
                    eye.forward));
            }

            return new SmoothPursuit(track[first].Time, track[last].Time, FixationTarget.Object, obj, points,
                (float)fit.Result().Speed);
        }

        // Whether a motion is as fast as a smooth pursuit's, beyond the noise, and longer than the eye tracker's
        // accuracy, under which it is no more than a fixation's drift; if whole, not too fast, and long enough: a
        // window of a fast pursuit may last no longer than the dispersion lets it.
        private bool IsPursuit(MotionFit fit, bool whole)
        {
            var (speed, error) = fit.Result();
            return speed >= PursuitMinVelocity && speed >= PursuitNoiseGuard * error &&
                   speed * fit.Duration >= PathSpacing &&
                   (!whole || speed <= PursuitMaxVelocity && fit.Duration >= PursuitMinDuration);
        }

        // Whether a sample is in a saccade: in a run of samples in a row, without a gap, faster than the onset
        // threshold, at least two, for the noise of a lone sample not to read as one, one of them faster than the
        // peak threshold; a saccade of 20 ms or more spans two samples.
        private bool IsSaccade(int index)
        {
            var speed = Speed(index);
            if (speed <= SaccadeOnsetVelocity)
                return false;
            var peak = speed > SaccadeVelocity;
            var run = 1;
            for (var i = index - 1;
                 i >= _first && _moments[i + 1].Time - _moments[i].Time <= MaxGap &&
                 (speed = Speed(i)) > SaccadeOnsetVelocity;
                 i--, run++)
                peak |= speed > SaccadeVelocity;
            for (var i = index + 1;
                 i < _count && _moments[i].Time - _moments[i - 1].Time <= MaxGap &&
                 (speed = Speed(i)) > SaccadeOnsetVelocity;
                 i++, run++)
                peak |= speed > SaccadeVelocity;
            return run >= 2 && peak;
        }

        private float Speed(int index) =>
            EyeVelocity.Speed(_moments, _first, _count, index, HalfWindow, MaxGap, ref _sorted);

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
                Path = PathOf(landing, head, poseOf, locate), WorldPath = WorldPathOf(landing, head),
                Point = new PursuitPoint(sample.Time, landing.Spot, sample.Pose.position, sample.Pose.forward)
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
            var eye = landing.Sample.Pose;
            if (reference >= 0 && _lastOn[reference].Spot.From(eye.position, poseOf, locate) is { } toSpot)
                path += Step(eye, head, toSpot);

            var slot = own >= 0 ? own : oldest;
            _lastOn[slot] = new LastLanding
            {
                Used = true, Anchor = landing.Own, Spot = landing.Spot, Time = time, Path = path
            };
            _latest = slot;
            return path;
        }

        // Where the gaze is in the world, as PathOf over what it looks at: from where the sample before landed in the
        // world.
        private Vector2 WorldPathOf(in Landing landing, Quaternion head)
        {
            var eye = landing.Sample.Pose;
            var last = _lastInWorld;
            var path = last.Path;
            if (landing.Sample.Time - last.Time <= MaxGap)
                path += Step(eye, head, last.Spot.From(eye.position));
            _lastInWorld = (landing.Sample.Time, landing.InWorld, path);
            return path;
        }

        // How far the gaze is from a direction, across it, along the head's horizontal and its up: in degrees for
        // small angles.
        private static Vector2 Step(Pose eye, Quaternion head, Vector3 toSpot)
        {
            var right = Vector3.Cross(head * Vector3.up, eye.forward).normalized;
            var up = Vector3.Cross(eye.forward, right);
            var offset = (eye.forward - toSpot) * Mathf.Rad2Deg;
            return new Vector2(Vector3.Dot(offset, right), Vector3.Dot(offset, up));
        }

        private static Landing Land(GazeSample sample, PickHit? hit, Func<RecordedObject<GameObject>, Pose?> poseOf,
            RecordedObject<GameObject> unit)
        {
            if (hit is not { } h)
                return new Landing(sample, new Anchor(FixationTarget.Sky, default), sample.Pose.forward,
                    -sample.Pose.forward, Pose.identity);
            if (!h.Object.IsEmpty && poseOf(h.Object) is { } pose)
            {
                var toLocal = Quaternion.Inverse(pose.rotation);
                return new Landing(sample, new Anchor(FixationTarget.Object, h.Object, unit.IsEmpty ? h.Object : unit),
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
                _window = new FixationWindow(landing);
                return;
            }

            // What the window is on once it takes the sample.
            var anchor = _window.MajorityWith(landing.Own);
            var framed = _window.InFrame(landing, locate);
            var anchorPose = anchor == framed.Own ? framed.OwnPose : _window.PoseOf(anchor, poseOf, locate);
            if (anchorPose is not { } now)
            {
                // Its object is gone.
                Close();
                _window = new FixationWindow(landing);
                return;
            }

            framed = framed.Against(anchor, now);
            if (_window.Holds(framed, anchor, Dispersion))
            {
                _window.Add(framed);
                _window.Landed.Add(landing);
                _held.Clear();
                return;
            }

            // Too short for a fixation, the window slides past its first sample, e.g. the last of a saccade, as I-DT's
            // does, while the gaze stays where the sample before was: its first samples stray, not the new one. The
            // others are taken again, at most as many as a fixation's shortest has, each time.
            if (_window.Duration < MinDuration && _window.Landed.Count > 1 && _held.Count == 0 &&
                Vector3.Angle(landing.Sample.Pose.forward, _window.Landed[^1].Sample.Pose.forward) <= Dispersion)
            {
                var slid = _window.Landed.Skip(1).Append(landing).ToList();
                _window = null;
                foreach (var kept in slid)
                    Step(kept, poseOf, locate);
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

        // Whether two windows in a row look at the same spot, close enough in time: their mean gazes close enough and
        // all their samples within the dispersion of the mean of both, on what they look at or, for an object, in the
        // world (see FixationWindow.MergedOn).
        private bool CanMerge(FixationWindow earlier, FixationWindow later)
        {
            var anchor = later.Majority;
            if (earlier.Majority != anchor || later.Start - earlier.End > MergeGap)
                return false;

            bool Holds((float Distance, float Dispersion) merged) =>
                merged.Distance <= MergeAngle && merged.Dispersion <= Dispersion;
            return Holds(earlier.MergedOn(later, anchor)) ||
                   anchor.Target == FixationTarget.Object && Holds(earlier.MergedInWorld(later));
        }

        // A sample kept: its time, its gaze's direction in the head, its motion over what it looks at, where it lands.
        private struct Moment : ITimedDirection
        {
            public double Time;
            public Vector3 EyeInHead;
            public Vector2 Path;
            public Vector2 WorldPath;
            public PursuitPoint Point;

            double ITimedDirection.Time => Time;
            Vector3 ITimedDirection.Direction => EyeInHead;
        }

        // The last sample on a thing hit, to measure the gaze's motion over it from.
        private struct LastLanding
        {
            public bool Used;
            public Anchor Anchor;
            public AnchoredSpot Spot;
            public double Time;
            public Vector2 Path;
        }

        // The samples in a row of a smooth pursuit to be: their motion, the things they hit, their path.
        private sealed class Pursuit
        {
            private readonly Dictionary<(FixationTarget, RecordedObject<GameObject>), int> _hits = new();
            private readonly GazeNoise _noise;
            private readonly List<PursuitPoint> _path = new();
            private Vector2 _lastKept;
            private PursuitPoint _last;
            private bool _lastIsKept;
            private double _start;

            public MotionFit Fit;
            // Of the gaze in the world.
            public MotionFit WorldFit;

            public Pursuit(GazeNoise noise) => _noise = noise;

            public bool IsOpen => _path.Count > 0;
            public double End { get; private set; }

            public void Add(double time, Vector2 path, Vector2 worldPath, PursuitPoint point)
            {
                if (!IsOpen)
                {
                    _start = time;
                    Fit = new MotionFit(SteadyTime, _noise);
                    WorldFit = new MotionFit(SteadyTime, _noise);
                }

                End = time;
                Fit.Add(time, path);
                WorldFit.Add(time, worldPath);
                var key = (point.Spot.Target, point.Spot.Object);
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

    }
}
