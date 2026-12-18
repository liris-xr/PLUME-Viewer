using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>
    /// How noisy a recording's gaze is, measured on all its samples before its fixations are told (see
    /// <see cref="GazeEventReplay.DetectAsync"/>): the saccade thresholds its noise allows, its precision, and how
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

        /// <summary>The noise of gaze samples, in time order, new measures only.</summary>
        /// <param name="samples">Each sample's time in seconds, the direction of its gaze in the head, and in the
        /// world.</param>
        /// <param name="parameters">The rules of the detection, the defaults when null.</param>
        internal static GazeNoise Measure(IReadOnlyList<(double Time, Vector3 EyeInHead, Vector3 Gaze)> samples,
            FixationParameters parameters = null)
        {
            parameters ??= new FixationParameters();
            var count = samples.Count;
            var halfWindow = parameters.VelocityWindow / 2 + 1e-6;
            var inHead = new TimedDirection[count];
            // The gaze in the world, in place of the eye in the head, for its velocity there.
            var inWorld = new TimedDirection[count];
            for (var i = 0; i < count; i++)
            {
                inHead[i] = new TimedDirection(samples[i].Time, samples[i].EyeInHead);
                inWorld[i] = new TimedDirection(samples[i].Time, samples[i].Gaze);
            }

            var sorted = Array.Empty<float>();
            var speeds = new float[count];
            for (var i = 0; i < count; i++)
                speeds[i] = EyeVelocity.Speed(inHead, 0, count, i, halfWindow, parameters.MaxGap, ref sorted);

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
                median = EyeVelocity.Median(ascending, 0, under);
                for (var i = 0; i < under; i++)
                    deviations[i] = Mathf.Abs(ascending[i] - (float)median);
                Array.Sort(deviations, 0, under);
                // The standard deviation of normal data.
                sigma = 1.4826 * EyeVelocity.Median(deviations, 0, under);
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
                var still = speeds[i] <= onset &&
                            EyeVelocity.Velocity(inWorld, 0, count, i, halfWindow, parameters.MaxGap).magnitude <= onset;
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
            var lags = Math.Max(1, (int)Math.Round(GazeFixationDetector.SteadyTime / lagStep));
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
                second.Add(EyeVelocity.Median(squares, 0, triples) / Math.Log(2) / 4);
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
    }

    /// <summary>A gaze direction at a time, in seconds, as the velocity filter reads it.</summary>
    internal interface ITimedDirection
    {
        double Time { get; }
        Vector3 Direction { get; }
    }

    internal readonly struct TimedDirection : ITimedDirection
    {
        public TimedDirection(double time, Vector3 direction)
        {
            Time = time;
            Direction = direction;
        }

        public double Time { get; }
        public Vector3 Direction { get; }
    }

    /// <summary>
    /// The velocity filter of the gaze: the eye's velocity at a sample, the slope of the least-squares line through
    /// its directions around it (a Savitzky-Golay differentiator, on uneven times), and its speed less the median
    /// velocity around, which cancels what is slower than a saccade; on samples in time order, from the first read.
    /// </summary>
    internal static class EyeVelocity
    {
        // The eye's velocity is less its median over this long on either side, in seconds: a saccade, 80 ms at most,
        // is less than half of it.
        public const double MedianTime = 0.1;

        // The eye's speed in the head at a sample less its median velocity within MedianTime on either side, not
        // across a gap, in degrees per second.
        public static float Speed<T>(T[] moments, int first, int count, int index, double halfWindow, double maxGap,
            ref float[] sorted) where T : struct, ITimedDirection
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
        public static Vector3 Velocity<T>(T[] moments, int first, int count, int index, double halfWindow,
            double maxGap) where T : struct, ITimedDirection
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
                slope += (float)dt * moments[i].Direction;
            }

            return spread > 0 ? slope * (float)(Mathf.Rad2Deg / spread) : Vector3.zero;
        }

        // The median of a sorted segment.
        public static double Median(float[] sorted, int start, int length) => length % 2 == 1
            ? sorted[start + length / 2]
            : (sorted[start + length / 2 - 1] + sorted[start + length / 2]) / 2.0;
    }
}
