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

    /// <summary>
    /// How noisy a recording's gaze is, measured on all its samples before its fixations are told (see
    /// <see cref="GazeFixationDetector.DetectAsync"/>): the saccade thresholds its noise allows, its precision, and how
    /// its noise drifts over time.
    /// <para>
    /// The thresholds are Nyström and Holmqvist's (2010), data-driven: the peak threshold the median plus 6 standard
    /// deviations of the speeds under it, iterated from <see cref="FixationParameters.SaccadeVelocity"/> until it
    /// settles, between 30°/s and it, the onset threshold the median plus 3, at least half the peak's; robust
    /// estimators (the median absolute deviation), for VR's few samples per saccade not to inflate them. The speed is
    /// the eye's in the head less its median over 200 ms around (see <see cref="GazeFixationDetector"/>): the slow
    /// motion of the eye counter-rotating as the head turns cancelled, which would raise them.
    /// </para>
    /// <para>
    /// The noise is measured where the gaze is slow, below the onset threshold both in the head and in the world, by
    /// its variogram up to 200 ms, from the median of the squared second differences of samples a lag apart, which a
    /// steady motion, e.g. a smooth pursuit, leaves out: its precision is the RMS sample-to-sample angle and the
    /// standard deviation (Holmqvist et al. 2012), the latter from the variogram's sill, and its autocovariance
    /// follows. Eye trackers filter their gaze, so its noise is coloured, correlated over tens of milliseconds
    /// (Niehorster et al. 2021): a line fitted to noise alone slopes far more than for white noise, which a smooth
    /// pursuit's test must allow for.
    /// </para>
    /// </summary>
    public sealed class GazeNoise
    {
        /// <summary>A fixation's dispersion limit is at least this many times the precision: a sample of Gaussian noise
        /// strays past it about once in ten thousand.</summary>
        public const float DispersionPerPrecision = 3;

        /// <summary>The lowest saccade threshold, in degrees per second, that of Tobii's I-VT filter (Olsen 2012): the
        /// eye's velocity at 90–200 Hz, over a 30 ms window, is no finer.</summary>
        public const float MinSaccadeVelocity = 30;

        // The autocovariance of the noise along each axis across the gaze, in squared degrees, every lag step from 0,
        // 0 past its last: null when not measured.
        private readonly double[] _autocovariance;
        private readonly double _lagStep;

        internal GazeNoise(float saccadeVelocity, float saccadeOnsetVelocity, float precision, float sampleToSample,
            double lagStep = 0, double[] autocovariance = null)
        {
            SaccadeVelocity = saccadeVelocity;
            SaccadeOnsetVelocity = saccadeOnsetVelocity;
            Precision = precision;
            SampleToSample = sampleToSample;
            _lagStep = lagStep;
            _autocovariance = autocovariance;
        }

        /// <summary>The peak threshold, in degrees per second: a saccade's samples, faster than the onset threshold,
        /// reach it.</summary>
        public float SaccadeVelocity { get; }

        /// <summary>Where a saccade starts and ends, in degrees per second.</summary>
        public float SaccadeOnsetVelocity { get; }

        /// <summary>The standard deviation of the gaze around where it holds, in degrees: the RMS angle between a
        /// sample and the samples' mean.</summary>
        public float Precision { get; }

        /// <summary>The RMS angle between samples in a row, in degrees.</summary>
        public float SampleToSample { get; }

        /// <summary>The dispersion fixations are held within: at least that asked, and
        /// <see cref="DispersionPerPrecision"/> times the precision, for the noise not to split them.</summary>
        public float DispersionLimit(float dispersion) => Mathf.Max(dispersion, DispersionPerPrecision * Precision);

        /// <summary>Why the fixations were held within more than the dispersion asked, null when they were not.
        /// </summary>
        public string Warning(float dispersion) => DispersionLimit(dispersion) > dispersion
            ? $"The gaze is noisy, its precision {Precision:0.00}°: fixations are held within " +
              $"{DispersionLimit(dispersion):0.0#}°, not {dispersion:0.0#}°."
            : null;

        /// <summary>
        /// The variance of the slope of the least-squares line fitted to the noise alone, along each axis, for that
        /// many samples evenly over a duration in seconds: in squared degrees per second, 0 unless measured.
        /// </summary>
        internal double SlopeVariance(int count, double duration)
        {
            if (_autocovariance == null || count < 3 || duration <= 0)
                return 0;

            var step = duration / (count - 1);
            // Samples farther apart are uncorrelated.
            var reach = (int)(_lagStep * (_autocovariance.Length - 1) / step);
            double spread = 0, sum = 0;
            for (var i = 0; i < count; i++)
            {
                var ti = i * step - duration / 2;
                spread += ti * ti;
                for (var j = Math.Max(0, i - reach); j <= Math.Min(count - 1, i + reach); j++)
                    sum += ti * (j * step - duration / 2) * Autocovariance(Math.Abs(i - j) * step);
            }

            return Math.Max(sum, 0) / (spread * spread);
        }

        // Interpolated between the lags measured.
        private double Autocovariance(double lag)
        {
            var at = lag / _lagStep;
            var below = (int)at;
            if (below >= _autocovariance.Length - 1)
                return 0;
            return _autocovariance[below] + (_autocovariance[below + 1] - _autocovariance[below]) * (at - below);
        }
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

        /// <summary>What most of its samples hit, the parts of an object counted as one (see
        /// <see cref="GazeFixationDetector.Add"/>); a spot in the world when the gaze held still there, not on it.
        /// </summary>
        public FixationTarget Target { get; }

        /// <summary>The part of that object most of its samples hit; empty unless <see cref="Target"/> is an object.
        /// </summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>The spot looked at, in metres in the object's frame (in the world for unidentified geometry or a
        /// spot in the world); for the sky, the mean gaze direction.</summary>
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

        /// <summary>The largest angle, in degrees, between a sample's gaze and the fixation's mean gaze, each from its
        /// sample's eye relative to where the spot is then: the one its samples were held within.</summary>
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
                case FixationTarget.World:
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
    /// object most of its samples hit, the parts of an object counted as one (see <see cref="DetectAsync"/>), so
    /// samples flipping to the background at an edge stay in it. What a sample hits is the first surface drawn along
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
        private const double SteadyTime = 0.2;

        // The eye's velocity is less its median over this long on either side, in seconds: a saccade, 80 ms at most,
        // is less than half of it.
        private const double MedianTime = 0.1;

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
        // The last sample classified in a saccade's time.
        private double _saccadeEnd = double.NegativeInfinity;
        // Reused to sort velocities, for their median.
        private float[] _sorted = Array.Empty<float>();
        // The last sample on each of the things hit lately, the most recent at _latest.
        private readonly LastLanding[] _lastOn = new LastLanding[4];
        private int _latest = -1;
        // Where the last sample landed in the world, a direction for the sky, and the gaze's path in the world then.
        private (double Time, Vector3 Spot, bool Sky, Vector2 Path) _lastInWorld = (double.NegativeInfinity, default,
            true, default);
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
        /// <param name="noise">The noise of the gaze to be added (see <see cref="MeasureNoise"/>), which its saccade
        /// thresholds, dispersion limit and smooth pursuits' test adapt to; when null, the saccade threshold is
        /// <see cref="FixationParameters.SaccadeVelocity"/>, the dispersion limit
        /// <see cref="FixationParameters.Dispersion"/>, and a pursuit's test takes the noise as white.</param>
        public GazeFixationDetector(FixationParameters parameters = null, GazeNoise noise = null)
        {
            parameters ??= new FixationParameters();
            _noise = noise;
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

        /// <summary>The smooth pursuits found, in time order, once the last sample is added (see
        /// <see cref="Finish"/>).</summary>
        public IReadOnlyList<SmoothPursuit> Pursuits => _pursuits;

        /// <summary>
        /// The gaze fixations and smooth pursuits of a time range of a record, replaying it twice: each gaze sample, at
        /// the eye tracker's rate, picks what its centre hits (see <see cref="GazeSource.Pick"/>), the first surface
        /// drawn along it, through the objects ignored, or an object in front of it within
        /// <see cref="FixationParameters.ObjectTolerance"/> (see <see cref="Frame.PickAsync"/>). Each in time order,
        /// named after its object as the hierarchy named it when first hit; with the noise of the gaze, measured on all
        /// its samples first (see <see cref="MeasureNoise"/>), which the detection adapts to.
        /// <para>
        /// The parts of an object count as one for the object a fixation is on: the nearest of the object hit and its
        /// ancestors with a rigidbody, which moves as one body, e.g. an interactable and its visuals; else, in the XR
        /// rig, the tracked device it hangs from in the rig's tracking space, e.g. a controller with its thumbstick,
        /// buttons and base; else the object hit. A fixation on an object of several parts is then neither split
        /// between them nor lost to the background around them.
        /// </para>
        /// </summary>
        public static async Task<(IReadOnlyList<GazeFixation> Fixations, IReadOnlyList<SmoothPursuit> Pursuits,
                GazeNoise Noise)>
            DetectAsync(Record record, TimeRange range, GazeSource gaze, RecordedObject<GameObject>[] ignored,
                FixationParameters parameters)
        {
            parameters ??= new FixationParameters();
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
                    // A repeat's pick is not read.
                    for (var i = 0; i < hits.Length; i++)
                        hits[i] = samples[i].Repeats
                            ? Task.FromResult<PickHit?>(null)
                            : gaze.PickAsync(frame, samples[i].Pose, parameters.ObjectTolerance);
                    picked.Add((index, samples, frame.Find(gaze.Camera).transform.rotation, hits));
                }

                index++;
            }

            AsyncGPUReadback.WaitAllRequests();

            var noise = MeasureNoise(picked.SelectMany(entry => entry.Samples.Where(sample => !sample.Repeats)
                .Select(sample => (sample.Time, Quaternion.Inverse(entry.Head) * sample.Pose.forward,
                    sample.Pose.forward))).ToList(), parameters);
            var detector = new GazeFixationDetector(parameters, noise);
            var names = new Dictionary<RecordedObject<GameObject>, string>();
            // shortcut: an object's unit is taken where it first is, an object reparented later, e.g. by a grab that
            // parents, keeps it; look it up per frame if a record needs it.
            var units = new Dictionary<RecordedObject<GameObject>, RecordedObject<GameObject>>();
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
                    var unit = default(RecordedObject<GameObject>);
                    if (hit is { Object: { IsEmpty: false } obj })
                    {
                        if (!names.ContainsKey(obj))
                            names[obj] = frame.Find(obj)?.name;
                        if (!units.TryGetValue(obj, out unit))
                            units[obj] = unit = UnitOf(frame, obj, gaze.Camera);
                    }

                    detector.Add(samples[i], head, hit, poseOf, locate, unit);
                }
            }

            var fixations = detector.Finish();
            string NameOf(FixationTarget target, RecordedObject<GameObject> obj) => target switch
            {
                FixationTarget.Sky => "(sky)",
                FixationTarget.Unidentified => "(unidentified)",
                FixationTarget.World => "(world)",
                _ => names.TryGetValue(obj, out var name) && name != null ? name : obj.ToString()
            };
            foreach (var fixation in fixations)
                fixation.Name = NameOf(fixation.Target, fixation.Object);
            foreach (var pursuit in detector.Pursuits)
                pursuit.Name = NameOf(pursuit.Target, pursuit.Object);
            return (fixations, detector.Pursuits, noise);
        }

        /// <summary>The noise of gaze samples (see <see cref="GazeNoise"/>), in time order without repeats.</summary>
        /// <param name="samples">Each sample's time in seconds, the direction of its gaze in the head, and in the
        /// world.</param>
        /// <param name="parameters">The rules of the detection, the defaults when null.</param>
        internal static GazeNoise MeasureNoise(IReadOnlyList<(double Time, Vector3 EyeInHead, Vector3 Gaze)> samples,
            FixationParameters parameters = null)
        {
            parameters ??= new FixationParameters();
            var count = samples.Count;
            var halfWindow = parameters.VelocityWindow / 2 + 1e-6;
            var inHead = new Moment[count];
            // The gaze in the world, in place of the eye in the head, for its velocity there.
            var inWorld = new Moment[count];
            for (var i = 0; i < count; i++)
            {
                inHead[i] = new Moment { Time = samples[i].Time, EyeInHead = samples[i].EyeInHead };
                inWorld[i] = new Moment { Time = samples[i].Time, EyeInHead = samples[i].Gaze };
            }

            var sorted = Array.Empty<float>();
            var speeds = new float[count];
            for (var i = 0; i < count; i++)
                speeds[i] = Speed(inHead, 0, count, i, halfWindow, parameters.MaxGap, ref sorted);

            // Nyström and Holmqvist's iteration, by the median and the median absolute deviation.
            var ascending = (float[])speeds.Clone();
            Array.Sort(ascending);
            var deviations = new float[count];
            double peak = parameters.SaccadeVelocity, median = 0, sigma = 0;
            for (var iteration = 0; iteration < 100; iteration++)
            {
                var under = 0;
                while (under < count && ascending[under] < peak)
                    under++;
                if (under == 0)
                    break;
                median = Median(ascending, 0, under);
                for (var i = 0; i < under; i++)
                    deviations[i] = Mathf.Abs(ascending[i] - (float)median);
                Array.Sort(deviations, 0, under);
                // The standard deviation of normal data.
                sigma = 1.4826 * Median(deviations, 0, under);
                var next = median + 6 * sigma;
                var settled = Math.Abs(next - peak) < 1;
                peak = next;
                if (settled)
                    break;
            }

            var saccadeVelocity = Mathf.Min(parameters.SaccadeVelocity,
                Mathf.Max(GazeNoise.MinSaccadeVelocity, (float)peak));
            var onset = Mathf.Clamp((float)(median + 3 * sigma), saccadeVelocity / 2, saccadeVelocity);

            // The runs of still samples, -1 for none, each from its first.
            var runOf = new int[count];
            for (var i = 0; i < count; i++)
            {
                var still = speeds[i] <= onset && Velocity(inWorld, 0, count, i, halfWindow, parameters.MaxGap)
                    .magnitude <= onset;
                runOf[i] = !still ? -1
                    : i > 0 && runOf[i - 1] >= 0 && samples[i].Time - samples[i - 1].Time <= parameters.MaxGap
                        ? runOf[i - 1]
                        : i;
            }

            // The semivariogram along each axis, by lags of the median step between samples, up to a smooth pursuit's
            // span, from second differences, which steady motion under the onset threshold, e.g. a pursuit or the
            // parallax of a walking eye, does not change: their 2D squares, Rayleigh distributed if Gaussian, have a
            // mean of their median over ln 2, 4 (4 γ(k) - γ(2k)) for the semivariogram γ.
            var steps = new List<double>();
            for (var i = 1; i < count; i++)
                if (samples[i].Time - samples[i - 1].Time <= parameters.MaxGap)
                    steps.Add(samples[i].Time - samples[i - 1].Time);
            if (steps.Count == 0)
                return new GazeNoise(saccadeVelocity, onset, 0, 0);
            steps.Sort();
            var lagStep = steps[steps.Count / 2];
            var lags = Math.Max(1, (int)Math.Round(SteadyTime / lagStep));
            var second = new List<double> { 0 };
            var squares = new float[count];
            for (var lag = 1; lag <= lags; lag++)
            {
                var triples = 0;
                for (var i = 0; i + 2 * lag < count; i++)
                    if (runOf[i] >= 0 && runOf[i + 2 * lag] == runOf[i])
                        squares[triples++] = (samples[i].Gaze - 2 * samples[i + lag].Gaze + samples[i + 2 * lag].Gaze)
                            .sqrMagnitude * Mathf.Rad2Deg * Mathf.Rad2Deg;
                // Too few to tell.
                if (triples < 10)
                    break;
                Array.Sort(squares, 0, triples);
                second.Add(Median(squares, 0, triples) / Math.Log(2) / 4);
            }

            lags = second.Count - 1;
            if (lags == 0)
                return new GazeNoise(saccadeVelocity, onset, 0, 0);
            // shortcut: the noise is taken as uncorrelated past the longest lag measured, a pursuit's span, its sill
            // reached there; measure longer lags if a tracker's noise drifts much more slowly.
            var semivariogram = new double[lags + 1];
            var sill = Math.Max(second[lags] / 3, 0);
            for (var lag = lags; lag >= 1; lag--)
                semivariogram[lag] = Math.Max((second[lag] + (2 * lag >= lags ? sill : semivariogram[2 * lag])) / 4, 0);
            var autocovariance = semivariogram.Select(gamma => Math.Max(sill - gamma, 0)).ToArray();
            autocovariance[0] = sill;
            return new GazeNoise(saccadeVelocity, onset, (float)Math.Sqrt(2 * sill),
                (float)(2 * Math.Sqrt(semivariogram[1])), lagStep, autocovariance);
        }

        // In degrees, exact for small angles, which Vector3.Angle's arc cosine rounds to hundredths of a degree.
        private static float Angle(Vector3 from, Vector3 to) =>
            Mathf.Atan2(Vector3.Cross(from, to).magnitude, Vector3.Dot(from, to)) * Mathf.Rad2Deg;

        // The median of a sorted segment.
        private static double Median(float[] sorted, int start, int length) => length % 2 == 1
            ? sorted[start + length / 2]
            : (sorted[start + length / 2 - 1] + sorted[start + length / 2]) / 2.0;

        // The unit of an object hit (see DetectAsync); the object itself when that unit is not recorded.
        private static RecordedObject<GameObject> UnitOf(Frame frame, RecordedObject<GameObject> obj,
            RecordedObject<Camera> camera)
        {
            var hit = frame.Find(obj)?.transform;
            if (hit == null)
                return obj;
            var trackingSpace = frame.Find(camera)?.transform.parent;
            Transform unit = null;
#if PHYSICS_ENABLED
            for (var t = hit; unit == null && t != null; t = t.parent)
                if (t.TryGetComponent<Rigidbody>(out _))
                    unit = t;
#endif
            for (var t = hit; unit == null && trackingSpace != null && t.parent != null; t = t.parent)
                if (t.parent == trackingSpace)
                    unit = t;
            if (unit == null || unit == hit)
                return obj;
            foreach (var (recorded, go) in frame.Objects)
                if (go.transform == unit)
                    return recorded;
            return obj;
        }

        /// <summary>Adds the next gaze sample.</summary>
        /// <param name="head">The head's rotation in the world at the sample's time, e.g. its XR camera's: the gaze's
        /// velocity is that of the eye in it.</param>
        /// <param name="hit">What its gaze hits (see <see cref="GazeSource.Pick"/>), null for nothing.</param>
        /// <param name="poseOf">The world pose of a recorded object at the sample's time, null while it is gone, e.g.
        /// <c>frame.PoseOf</c>.</param>
        /// <param name="locate">Where a point of a surface is at the sample's time, null when it cannot be located, e.g.
        /// <c>frame.Locate</c>; none when null, the spots then placed where their objects are.</param>
        /// <param name="unit">What the object hit counts as for the object most samples hit, e.g. a controller for its
        /// thumbstick (see <see cref="DetectAsync"/>); the object hit when empty.</param>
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
            while (first > _first && time - _moments[first - 1].Time <= HalfWindow + MedianTime)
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
        private List<(double Start, double End, SmoothPursuit Pursuit)> Followed(Window window)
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
                points.Add(new PursuitPoint(time, FixationTarget.World, default, spot, null, eye.position,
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

        private float Speed(int index) => Speed(_moments, _first, _count, index, HalfWindow, MaxGap, ref _sorted);

        // The eye's speed in the head at a sample less its median velocity within MedianTime on either side, not
        // across a gap, in degrees per second.
        private static float Speed(Moment[] moments, int first, int count, int index, double halfWindow, double maxGap,
            ref float[] sorted)
        {
            var time = moments[index].Time;
            var from = index;
            while (from > first && moments[from].Time - moments[from - 1].Time <= maxGap &&
                   time - moments[from - 1].Time <= MedianTime)
                from--;
            var to = index;
            while (to < count - 1 && moments[to + 1].Time - moments[to].Time <= maxGap &&
                   moments[to + 1].Time - time <= MedianTime)
                to++;

            var length = to - from + 1;
            if (sorted.Length < 3 * length)
                sorted = new float[3 * length];
            var velocity = Vector3.zero;
            for (var i = from; i <= to; i++)
            {
                var v = Velocity(moments, first, count, i, halfWindow, maxGap);
                if (i == index)
                    velocity = v;
                sorted[i - from] = v.x;
                sorted[length + i - from] = v.y;
                sorted[2 * length + i - from] = v.z;
            }

            var median = Vector3.zero;
            for (var axis = 0; axis < 3; axis++)
            {
                Array.Sort(sorted, axis * length, length);
                median[axis] = (float)Median(sorted, axis * length, length);
            }

            return (velocity - median).magnitude;
        }

        // The velocity of the eye in the head at a sample, in degrees per second: the slope of the least-squares line
        // through the gaze's directions in the head within half the velocity window on either side, at least its
        // neighbours, not across a gap (a Savitzky-Golay differentiator, on uneven times).
        private static Vector3 Velocity(Moment[] moments, int first, int count, int index, double halfWindow,
            double maxGap)
        {
            var time = moments[index].Time;
            var from = index;
            while (from > first && moments[from].Time - moments[from - 1].Time <= maxGap &&
                   (from == index || time - moments[from - 1].Time <= halfWindow))
                from--;
            var to = index;
            while (to < count - 1 && moments[to + 1].Time - moments[to].Time <= maxGap &&
                   (to == index || moments[to + 1].Time - time <= halfWindow))
                to++;
            if (from == to)
                return Vector3.zero;

            double meanTime = 0;
            for (var i = from; i <= to; i++)
                meanTime += moments[i].Time - time;
            meanTime /= to - from + 1;
            double spread = 0;
            var slope = Vector3.zero;
            for (var i = from; i <= to; i++)
            {
                var dt = moments[i].Time - time - meanTime;
                spread += dt * dt;
                slope += (float)dt * moments[i].EyeInHead;
            }

            return spread > 0 ? slope * (float)(Mathf.Rad2Deg / spread) : Vector3.zero;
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
                Path = PathOf(landing, head, poseOf, locate), WorldPath = WorldPathOf(landing, head),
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
                path += Step(eye, head, _lastOn[reference].Anchor.Target == FixationTarget.Sky
                    ? spot
                    : (spot - eye.position).normalized);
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

        // Where the gaze is in the world, as PathOf over what it looks at: from where the sample before landed in the
        // world.
        private Vector2 WorldPathOf(in Landing landing, Quaternion head)
        {
            var eye = landing.Sample.Pose;
            var last = _lastInWorld;
            var path = last.Path;
            if (landing.Sample.Time - last.Time <= MaxGap)
                path += Step(eye, head, last.Sky ? last.Spot : (last.Spot - eye.position).normalized);
            var sky = landing.Own.Target == FixationTarget.Sky;
            _lastInWorld = (landing.Sample.Time, sky ? eye.forward : Place(landing.OwnPose, landing.Local), sky, path);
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

        // The direction of a gaze from a direction towards a spot, as angles across the latter, in degrees, along the
        // world's horizontal and up there: their length is the angle between them, exactly (an azimuthal equidistant
        // projection), and near the spot the distance between two is the angle between their gazes.
        private static Vector2 Across(Vector3 gaze, Vector3 toSpot)
        {
            var right = Vector3.Cross(Vector3.up, toSpot);
            // shortcut: a spot straight up or down has no horizontal, and within a degree or so of it the axes turn
            // with the spot; take the head's horizontal if gaze straight up or down matters.
            right = right.sqrMagnitude > 1e-8f ? right.normalized : Vector3.right;
            var up = Vector3.Cross(toSpot, right);
            var across = new Vector2(Vector3.Dot(gaze, right), Vector3.Dot(gaze, up));
            var sine = across.magnitude;
            return sine > 0 ? across * (Mathf.Atan2(sine, Vector3.Dot(gaze, toSpot)) * Mathf.Rad2Deg / sine) : default;
        }

        // From an eye towards a point of an anchor's frame posed so; for the sky, the point is a direction.
        private static Vector3 Towards(Anchor anchor, Vector3 point, Pose eye, Pose pose) =>
            anchor.Target == FixationTarget.Sky ? point : (Place(pose, point) - eye.position).normalized;

        private static Vector3 Place(Pose pose, Vector3 local) => pose.position + pose.rotation * local;

        // The frame of a window's spot on an object posed so: at its surface point where it is located now, or where
        // the object places it when it is not, along the object's axes.
        private static Pose SurfacePose((SurfacePoint Point, Vector3 Local) reference, Pose objectPose,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate) =>
            new(locate?.Invoke(reference.Point)?.Position ?? Place(objectPose, reference.Local), objectPose.rotation);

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
                _window = new Window(landing);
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
                _window = new Window(landing);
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
        // world (see Window.MergedOn).
        private bool CanMerge(Window earlier, Window later)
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
        private struct Moment
        {
            public double Time;
            public Vector3 EyeInHead;
            public Vector2 Path;
            public Vector2 WorldPath;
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
        // standard error from the scatter around them or the noise of the gaze, whichever is larger.
        private struct MotionFit
        {
            private readonly double _span;
            private readonly GazeNoise _noise;
            private double _originTime;
            private Vector2 _originPath;
            private Line _previous;
            private Line _current;
            private double _speeds;
            private double _errors;
            private int _samples;

            public MotionFit(double span, GazeNoise noise)
            {
                this = default;
                _span = span;
                _noise = noise;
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
                if (line.Fit(_noise) is not { } fitted)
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

            // Its velocity, in the points' units per second; none under 2 points.
            public Vector2 Slope()
            {
                var spread = _tt - _t * _t / Count;
                return spread > 0
                    ? new Vector2((float)((_tx - _t * _x / Count) / spread), (float)((_ty - _t * _y / Count) / spread))
                    : Vector2.zero;
            }

            // Its speed, less what the noise adds to it on average, and the standard error of each of its velocity's
            // components, from the scatter around it, or that of the noise's own slope over as many points as long, if
            // measured and larger: coloured noise scatters little around a line it tilts; null under 3 points.
            public (double Speed, double Error)? Fit(GazeNoise noise)
            {
                if (Count < 3)
                    return null;
                var spread = _tt - _t * _t / Count;
                if (spread <= 0)
                    return null;
                var vx = (_tx - _t * _x / Count) / spread;
                var vy = (_ty - _t * _y / Count) / spread;
                var scatter = _xx - _x * _x / Count + _yy - _y * _y / Count - (vx * vx + vy * vy) * spread;
                var variance = Math.Max(Math.Max(scatter, 0) / (2 * (Count - 2)) / spread,
                    noise?.SlopeVariance(Count, Last - First) ?? 0);
                // Each noisy component adds its variance to the squared speed's expectation.
                return (Math.Sqrt(Math.Max(vx * vx + vy * vy - 2 * variance, 0)), Math.Sqrt(variance));
            }
        }
        // What a sample's gaze lands on: an object, unidentified geometry or the sky; for an object, with the unit it
        // counts as for the majority, which does not tell anchors apart.
        private readonly struct Anchor : IEquatable<Anchor>
        {
            public Anchor(FixationTarget target, RecordedObject<GameObject> obj,
                RecordedObject<GameObject> unit = default)
            {
                Target = target;
                Object = obj;
                Unit = unit;
            }

            public FixationTarget Target { get; }
            public RecordedObject<GameObject> Object { get; }
            public RecordedObject<GameObject> Unit { get; }

            public bool IsOfUnit(Anchor other) => Target == other.Target && Unit == other.Unit;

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

        // Samples in a row, the sum of where they land on each anchor, in the order first hit, and where their gaze is
        // from the spot of each anchor they are posed on, and from a spot in the world. On an object, from the first
        // point of its surface hit, its reference, kept with where it was in the object then, or from the object's
        // origin when the first sample on it hits no surface; its spot is where the first sample on it landed.
        private sealed class Window
        {
            private readonly List<Entry> _landings = new();
            // Where the first sample landed in the world, a direction for the sky, and the gaze from there.
            private readonly Vector3 _worldSpot;
            private readonly bool _worldSky;
            private readonly Spread _world = new();
            // The last sample repeating the gaze of one before.
            private double _heldUntil = double.NegativeInfinity;

            public Window(Landing first)
            {
                _worldSky = first.Own.Target == FixationTarget.Sky;
                _worldSpot = _worldSky ? first.Local : Place(first.OwnPose, first.Local);
                Add(first);
                Landed.Add(first);
            }

            public List<Landing> Samples { get; } = new();

            // Its samples as they landed, before the window framed them.
            public List<Landing> Landed { get; } = new();

            public double Start => Samples[0].Sample.Time;
            public double End => Math.Max(Samples[^1].Sample.Time, _heldUntil);
            public double Duration => End - Start;

            public Anchor Majority => MajorityWith(null);

            public void HoldUntil(double time) => _heldUntil = time;

            // The anchor most samples hit of the unit most samples hit, one more sample on an anchor unless null; the
            // first hit on a tie.
            public Anchor MajorityWith(Anchor? extra)
            {
                Entry best = null;
                int bestOfUnit = 0, bestCount = 0;
                foreach (var entry in _landings)
                {
                    var ofUnit = extra is { } more && more.IsOfUnit(entry.Anchor) ? 1 : 0;
                    foreach (var other in _landings)
                        if (other.Anchor.IsOfUnit(entry.Anchor))
                            ofUnit += other.Count;
                    var count = entry.Count + (extra == entry.Anchor ? 1 : 0);
                    if (best == null || ofUnit > bestOfUnit ||
                        ofUnit == bestOfUnit && entry.Anchor.IsOfUnit(best.Anchor) && count > bestCount)
                        (best, bestOfUnit, bestCount) = (entry, ofUnit, count);
                }

                return best.Anchor;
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

            // Whether the window, given a sample posed on the anchor it is on, stays within a dispersion on that anchor
            // or, for an object, in the world.
            public bool Holds(Landing landing, Anchor anchor, float dispersion)
            {
                var entry = EntryOf(anchor);
                if (entry.Spread.With(GazeFrom(entry, landing)) <= dispersion)
                    return true;
                return anchor.Target == FixationTarget.Object &&
                       _world.With(Across(landing.Sample.Pose.forward, TowardsWorld(landing.Sample.Pose))) <=
                       dispersion;
            }

            public void Add(Landing landing)
            {
                if (EntryOf(landing.Own) is { } counted)
                {
                    counted.Count++;
                    counted.Sum += landing.Local;
                    counted.Normals += landing.Normal;
                }
                else
                {
                    // The first on an object's surface is its reference.
                    (SurfacePoint, Vector3)? reference = null;
                    if (landing.Surface is { } surface)
                    {
                        reference = (surface, landing.Local);
                        landing = landing.Reframed(new Pose(Place(landing.OwnPose, landing.Local),
                            landing.OwnPose.rotation));
                    }

                    var entry = new Entry
                    {
                        Anchor = landing.Own, Count = 1, Sum = landing.Local, Normals = landing.Normal,
                        Reference = reference, Spot = landing.Local
                    };
                    _landings.Add(entry);
                    // shortcut: the samples before, for it to be on all of them should most samples come to hit it,
                    // are taken from its spot where it is now, exact on static objects; poses are not kept per frame.
                    foreach (var before in Samples)
                        entry.Spread.Add(Across(before.Sample.Pose.forward,
                            Towards(entry.Anchor, entry.Spot, before.Sample.Pose, landing.OwnPose)));
                }

                Samples.Add(landing);
                EntryOf(landing.Own).Spread.Add(GazeFrom(EntryOf(landing.Own), landing));
                if (landing.MeasuredAgainst is { } against && against != landing.Own)
                    EntryOf(against).Spread.Add(GazeFrom(EntryOf(against), landing));
                _world.Add(Across(landing.Sample.Pose.forward, TowardsWorld(landing.Sample.Pose)));
            }

            // The distance between the mean gazes of it and a later window on an anchor, in degrees, and the
            // dispersion of both together: the later's gaze from its spot taken from the earlier's, as far from it as
            // its spot is seen from its first sample.
            public (float Distance, float Dispersion) MergedOn(Window later, Anchor anchor)
            {
                var theirs = later.EntryOf(anchor);
                return EntryOf(anchor).Spread.Merged(theirs.Spread, later.SpotShift(this, theirs));
            }

            public (float Distance, float Dispersion) MergedInWorld(Window later) =>
                _world.Merged(later._world, later.WorldShift(this));

            // shortcut: from one reference to the other by where they were in their object, exact on rigid objects;
            // the merge gap is too short for a surface to deform much.
            public void Merge(Window later)
            {
                var worldShift = later.WorldShift(this);
                foreach (var entry in later._landings)
                {
                    // As MergedOn has it, before the samples move to this window's frame.
                    var spotShift = later.SpotShift(this, entry);
                    var shift = later.Shift(this, entry.Anchor);
                    for (var i = 0; i < later.Samples.Count; i++)
                        later.Samples[i] = later.Samples[i].Shifted(entry.Anchor, shift);
                    entry.Sum += entry.Count * shift;
                    if (EntryOf(entry.Anchor) is not { } counted)
                    {
                        // An anchor keeps the reference of the first entry counted on it.
                        _landings.Add(entry);
                        continue;
                    }

                    counted.Count += entry.Count;
                    counted.Sum += entry.Sum;
                    counted.Normals += entry.Normals;
                    counted.Spread.Merge(entry.Spread, spotShift);
                }

                _world.Merge(later._world, worldShift);
                Samples.AddRange(later.Samples);
                _heldUntil = Math.Max(_heldUntil, later._heldUntil);
            }

            // On the spot of the majority anchor, re-placed at each sample its pose was read at, if its gaze held
            // within a dispersion there; else in the world.
            public GazeFixation ToFixation(float dispersion) => ToFixation(dispersion, Start, End);

            // Of its samples from one time to another, on the spot of the whole window, e.g. a still stretch between
            // smooth pursuits of the object (see Followed).
            public GazeFixation ToFixation(float dispersion, double from, double to)
            {
                var anchor = Majority;
                var entry = EntryOf(anchor);
                var whole = from <= Start && to >= End;
                var samples = whole
                    ? Samples
                    : Samples.Where(sample => sample.Sample.Time >= from && sample.Sample.Time <= to).ToList();
                var eye = samples.Aggregate(Vector3.zero, (sum, sample) => sum + sample.Sample.Pose.position) /
                          samples.Count;
                if (anchor.Target == FixationTarget.Object && entry.Spread.Dispersion > dispersion)
                    return InWorld(eye);

                var centroid = Centroid(anchor);
                var posed = samples.Where(sample => sample.PoseFor(anchor) != null)
                    .Select(sample => (Eye: sample.Sample.Pose, Pose: sample.PoseFor(anchor).Value)).ToList();
                var sky = anchor.Target == FixationTarget.Sky;
                Vector3? world = sky
                    ? null
                    : posed.Aggregate(Vector3.zero, (sum, sample) => sum + Place(sample.Pose, centroid)) / posed.Count;
                var distance = sky
                    ? float.PositiveInfinity
                    : posed.Average(sample => Vector3.Distance(sample.Eye.position, Place(sample.Pose, centroid)));
                var normal = entry.Normals.normalized;
                var reference = ReferenceOf(anchor);
                return new GazeFixation(Math.Max(from, Start), Math.Min(to, End), anchor.Target, anchor.Object,
                    sky ? centroid.normalized : centroid + ReferenceLocal(anchor), normal, world, eye, distance,
                    whole ? entry.Spread.Dispersion : DispersionOf(samples, entry), samples.Count, reference?.Point,
                    reference != null ? centroid : Vector3.zero);
            }

            // The largest angle between the gaze of samples posed on an entry's anchor and their mean, in degrees.
            private static float DispersionOf(List<Landing> samples, Entry entry)
            {
                var gazes = samples.Where(sample => sample.PoseFor(entry.Anchor) != null)
                    .Select(sample => GazeFrom(entry, sample)).ToList();
                var mean = gazes.Aggregate(Vector2.zero, (sum, gaze) => sum + gaze) / gazes.Count;
                return gazes.Max(gaze => (gaze - mean).magnitude);
            }

            // Where the spot of its majority anchor, an object's, was in the world at each sample posed on it: when,
            // from which eye.
            public List<(double Time, Pose Eye, Vector3 Spot)> SpotTrack()
            {
                var anchor = Majority;
                var centroid = Centroid(anchor);
                return Samples.Where(sample => sample.PoseFor(anchor) != null)
                    .Select(sample => (sample.Sample.Time, sample.Sample.Pose,
                        Place(sample.PoseFor(anchor).Value, centroid))).ToList();
            }

            // Static in the world, at the mean of the points hit.
            private GazeFixation InWorld(Vector3 eye)
            {
                var hits = Samples.Where(sample => sample.Own.Target != FixationTarget.Sky).ToList();
                var spot = hits.Aggregate(Vector3.zero, (sum, hit) => sum + Place(hit.OwnPose, hit.Local)) / hits.Count;
                var normal = hits.Aggregate(Vector3.zero, (sum, hit) => sum + hit.OwnPose.rotation * hit.Normal)
                    .normalized;
                var distance = Samples.Average(sample => Vector3.Distance(sample.Sample.Pose.position, spot));
                return new GazeFixation(Start, End, FixationTarget.World, default, spot, normal, spot, eye, distance,
                    _world.Dispersion, Samples.Count);
            }

            // Where a sample's gaze is from the spot of an entry's anchor, posed as the sample has it.
            private static Vector2 GazeFrom(Entry entry, Landing landing)
            {
                var eye = landing.Sample.Pose;
                return Across(eye.forward, Towards(entry.Anchor, entry.Spot, eye, landing.PoseFor(entry.Anchor).Value));
            }

            private Vector3 TowardsWorld(Pose eye) => _worldSky ? _worldSpot : (_worldSpot - eye.position).normalized;

            // How far the spot of one of its entries is from the earlier window's spot on the same anchor, across the
            // gaze, seen from its first sample posed on it: what a gaze is from its spot, plus that, is from the
            // earlier's. None when the earlier did not land on it.
            private Vector2 SpotShift(Window earlier, Entry entry)
            {
                if (earlier.EntryOf(entry.Anchor) is not { } theirs)
                    return Vector2.zero;
                var anchor = entry.Anchor;
                var first = Samples.First(sample => sample.PoseFor(anchor) != null);
                var (eye, pose) = (first.Sample.Pose, first.PoseFor(anchor).Value);
                return Across(Towards(anchor, entry.Spot, eye, pose),
                    Towards(anchor, theirs.Spot - Shift(earlier, anchor), eye, pose));
            }

            // As SpotShift, for the spots in the world.
            private Vector2 WorldShift(Window earlier)
            {
                var eye = Samples[0].Sample.Pose;
                return Across(TowardsWorld(eye), earlier.TowardsWorld(eye));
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

            private sealed class Entry
            {
                public Anchor Anchor;
                public int Count;
                public Vector3 Sum;
                public Vector3 Normals;
                public (SurfacePoint Point, Vector3 Local)? Reference;
                // Where the first sample on it landed, in the window's frame of it.
                public Vector3 Spot;
                public readonly Spread Spread = new();
            }
        }

        // Gazes, as angles from a spot across them (see Across): their mean, and the vertices of their convex hull, the
        // farthest of which from any point is as far as the farthest gaze. A gaze within the hull leaves it as is, so
        // the hull of the scatter around a fixation keeps a handful of vertices: a gaze is added and its dispersion
        // read in constant time, amortised.
        private sealed class Spread
        {
            private static readonly Comparison<Vector2> ByX = (a, b) =>
                a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y);

            private List<Vector2> _hull = new();
            private List<Vector2> _points = new();
            private Vector2 _sum;
            private int _count;

            // The largest angle between a gaze and their mean, in degrees.
            public float Dispersion => _count == 0 ? 0 : Mathf.Sqrt(Farthest(_sum / _count, Vector2.zero));

            // Its dispersion were a gaze added.
            public float With(Vector2 gaze)
            {
                var mean = (_sum + gaze) / (_count + 1);
                return Mathf.Sqrt(Mathf.Max(Farthest(mean, Vector2.zero), (gaze - mean).sqrMagnitude));
            }

            public void Add(Vector2 gaze)
            {
                _sum += gaze;
                _count++;
                if (Encloses(gaze))
                    return;
                _points.Clear();
                _points.AddRange(_hull);
                _points.Add(gaze);
                Rebuild();
            }

            // The distance between its mean and a later one's, those of the later moved by a shift, and the
            // dispersion of both.
            public (float Distance, float Dispersion) Merged(Spread later, Vector2 shift)
            {
                var mean = (_sum + later._sum + later._count * shift) / (_count + later._count);
                return ((_sum / _count - later._sum / later._count - shift).magnitude,
                    Mathf.Sqrt(Mathf.Max(Farthest(mean, Vector2.zero), later.Farthest(mean, shift))));
            }

            public void Merge(Spread later, Vector2 shift)
            {
                _sum += later._sum + later._count * shift;
                _count += later._count;
                _points.Clear();
                _points.AddRange(_hull);
                foreach (var vertex in later._hull)
                    _points.Add(vertex + shift);
                Rebuild();
            }

            // The squared distance from a point to the farthest vertex, moved by a shift.
            private float Farthest(Vector2 point, Vector2 shift)
            {
                var farthest = 0f;
                foreach (var vertex in _hull)
                    farthest = Mathf.Max(farthest, (vertex + shift - point).sqrMagnitude);
                return farthest;
            }

            // Whether a point is in the hull, its vertices counter-clockwise.
            private bool Encloses(Vector2 point)
            {
                if (_hull.Count < 3)
                    return false;
                for (var i = 0; i < _hull.Count; i++)
                    if (Turn(_hull[i], _hull[(i + 1) % _hull.Count], point) < 0)
                        return false;
                return true;
            }

            // The hull of the points, counter-clockwise (Andrew's monotone chain).
            private void Rebuild()
            {
                _points.Sort(ByX);
                _hull.Clear();
                if (_points.Count == 1)
                {
                    _hull.Add(_points[0]);
                    return;
                }

                for (var pass = 0; pass < 2; pass++)
                {
                    var start = _hull.Count;
                    for (var i = 0; i < _points.Count; i++)
                    {
                        var point = _points[pass == 0 ? i : _points.Count - 1 - i];
                        while (_hull.Count >= start + 2 && Turn(_hull[^2], _hull[^1], point) <= 0)
                            _hull.RemoveAt(_hull.Count - 1);
                        _hull.Add(point);
                    }

                    // Its last point starts the other chain.
                    _hull.RemoveAt(_hull.Count - 1);
                }
            }

            private static float Turn(Vector2 a, Vector2 b, Vector2 c) =>
                (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
        }
    }
}
