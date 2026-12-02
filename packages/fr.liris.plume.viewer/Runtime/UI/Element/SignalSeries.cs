using System;
using System.Collections.Generic;
using UnityEngine;

namespace PLUME.UI.Element
{
    /// <summary>
    /// Samples of a signal, sorted by time, prepared for drawing a curve at any zoom: the samples of a time range are
    /// found by binary search, and the minimum and maximum of any range of samples in logarithmic time, so that a curve
    /// is drawn with a few points per pixel whatever the number of samples it shows.
    /// </summary>
    public sealed class SignalSeries
    {
        private readonly double[] _times;
        private readonly float[] _values;

        // Level k holds the minimum and maximum of each block of 2^(k + 1) samples.
        private readonly List<float[]> _blockMins = new();
        private readonly List<float[]> _blockMaxs = new();

        public int Count => _times.Length;

        public float Min { get; }
        public float Max { get; }

        /// <param name="times">Times of the samples, sorted, e.g. in nanoseconds.</param>
        public SignalSeries(double[] times, float[] values)
        {
            if (times.Length != values.Length)
                throw new ArgumentException("There must be as many times as values.");

            _times = times;
            _values = values;
            Min = values.Length > 0 ? Mathf.Min(values) : 0;
            Max = values.Length > 0 ? Mathf.Max(values) : 0;

            var mins = values;
            var maxs = values;

            while (mins.Length > 1)
            {
                var length = (mins.Length + 1) / 2;
                var levelMins = new float[length];
                var levelMaxs = new float[length];

                for (var i = 0; i < length; i++)
                {
                    var last = Math.Min(2 * i + 1, mins.Length - 1);
                    levelMins[i] = Math.Min(mins[2 * i], mins[last]);
                    levelMaxs[i] = Math.Max(maxs[2 * i], maxs[last]);
                }

                _blockMins.Add(levelMins);
                _blockMaxs.Add(levelMaxs);
                mins = levelMins;
                maxs = levelMaxs;
            }
        }

        public double TimeAt(int index)
        {
            return _times[index];
        }

        public float ValueAt(int index)
        {
            return _values[index];
        }

        /// <returns>Index of the first sample at or after <paramref name="time"/>, <see cref="Count"/> if none.
        /// </returns>
        public int LowerBound(double time)
        {
            int low = 0, high = _times.Length;

            while (low < high)
            {
                var middle = (low + high) >> 1;

                if (_times[middle] < time)
                    low = middle + 1;
                else
                    high = middle;
            }

            return low;
        }

        /// <returns>Index of the last sample at or before <paramref name="time"/>, -1 if none.</returns>
        public int IndexAtOrBefore(double time)
        {
            var index = LowerBound(time);
            return index < _times.Length && _times[index] == time ? index : index - 1;
        }

        /// <summary>Minimum and maximum of the samples [<paramref name="start"/>, <paramref name="end"/>[.</summary>
        public (float min, float max) Range(int start, int end)
        {
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;
            var index = start;

            // The largest aligned blocks fitting in what is left.
            while (index < end)
            {
                var level = -1;

                while (level + 1 < _blockMins.Count && (index & ((2 << (level + 1)) - 1)) == 0 &&
                       index + (2 << (level + 1)) <= end)
                    level++;

                if (level < 0)
                {
                    min = Math.Min(min, _values[index]);
                    max = Math.Max(max, _values[index]);
                    index++;
                }
                else
                {
                    var block = index >> (level + 1);
                    min = Math.Min(min, _blockMins[level][block]);
                    max = Math.Max(max, _blockMaxs[level][block]);
                    index += 2 << level;
                }
            }

            return (min, max);
        }

        /// <summary>
        /// Lowest and highest value drawn in each column of the time range [<paramref name="start"/>,
        /// <paramref name="end"/>[, for a dense curve drawn as bars, like an audio waveform. A column reaches the
        /// value before it too, for the bars to join; one without samples has the value interpolated at its middle.
        /// Columns before the first sample or after the last are NaN.
        /// </summary>
        /// <param name="mins">At least <paramref name="columns"/> long, like <paramref name="maxs"/>.</param>
        public void Envelope(double start, double end, int columns, float[] mins, float[] maxs)
        {
            var timePerColumn = (end - start) / columns;
            var index = LowerBound(start);

            for (var column = 0; column < columns; column++)
            {
                var next = LowerBound(start + (column + 1) * timePerColumn);

                if (index == 0 && next == 0 || index >= _times.Length)
                {
                    mins[column] = maxs[column] = float.NaN;
                }
                else if (next > index)
                {
                    var (min, max) = Range(index, next);

                    if (index > 0)
                    {
                        min = Math.Min(min, _values[index - 1]);
                        max = Math.Max(max, _values[index - 1]);
                    }

                    mins[column] = min;
                    maxs[column] = max;
                }
                else
                {
                    var middle = start + (column + 0.5) * timePerColumn;
                    var t = (float)((middle - _times[index - 1]) / (_times[index] - _times[index - 1]));
                    mins[column] = maxs[column] = Mathf.Lerp(_values[index - 1], _values[index], t);
                }

                index = next;
            }
        }

        /// <summary>
        /// Points of the curve between <paramref name="start"/> and <paramref name="end"/>, as (column, value), with
        /// the column of a time in [0, <paramref name="columns"/>]. Each column keeps the first, lowest, highest and last
        /// value of its samples, so that the curve looks the same as with all of them; few samples are kept as they
        /// are. The samples just outside the range are kept too, for the curve to reach the edges.
        /// </summary>
        public void Decimate(double start, double end, int columns, List<Vector2> output)
        {
            output.Clear();

            if (_times.Length == 0 || columns <= 0 || end <= start)
                return;

            var first = Math.Max(0, LowerBound(start) - 1);
            var last = Math.Min(_times.Length - 1, LowerBound(end));
            var timePerColumn = (end - start) / columns;

            float Column(double time)
            {
                return (float)((time - start) / timePerColumn);
            }

            if (last - first + 1 <= 2 * columns)
            {
                for (var i = first; i <= last; i++)
                    output.Add(new Vector2(Column(_times[i]), _values[i]));
                return;
            }

            var index = first;

            while (index <= last)
            {
                // The samples of the column of the sample at index.
                var column = Math.Floor((_times[index] - start) / timePerColumn);
                var next = Math.Min(last + 1, LowerBound(start + (column + 1) * timePerColumn));
                next = Math.Max(next, index + 1);

                var firstValue = _values[index];
                var lastValue = _values[next - 1];
                output.Add(new Vector2(Column(_times[index]), firstValue));

                if (next - index > 2)
                {
                    var (min, max) = Range(index, next);
                    var center = (float)column + 0.5f;

                    // In the order a rising or falling signal goes through them.
                    output.Add(new Vector2(center, firstValue <= lastValue ? min : max));
                    output.Add(new Vector2(center, firstValue <= lastValue ? max : min));
                }

                if (next - index > 1)
                    output.Add(new Vector2(Column(_times[next - 1]), lastValue));

                index = next;
            }
        }
    }
}
