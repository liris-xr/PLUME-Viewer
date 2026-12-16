using System;
using System.Collections.Generic;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// How long the replay holds each recorded frame within a time range, as the analyses weigh frames: the state of a
    /// frame, and the gaze held at its timestamp, last from its timestamp to the next frame's.
    /// </summary>
    internal static class HeldFrames
    {
        /// <summary>
        /// The timestamps of the frames holding [<paramref name="start"/>, <paramref name="end"/>]: the last frame
        /// before <paramref name="start"/>, which holds the range's start, then the frames in the range.
        /// </summary>
        public static List<ulong> Timestamps(Record record, ulong start, ulong end)
        {
            var timestamps = new List<ulong>();

            if (start > 0 && record.Frames.GetInTimeRange(0, start - 1) is { Count: > 0 } before)
                timestamps.Add(before[before.Count - 1].Timestamp);

            var frames = record.Frames.GetInTimeRange(start, end);
            for (var i = 0; i < frames.Count; i++)
                timestamps.Add(frames[i].Timestamp);

            return timestamps;
        }

        /// <summary>
        /// The nanoseconds each frame of <paramref name="timestamps"/>, in ascending order, holds within
        /// [<paramref name="start"/>, <paramref name="end"/>]: the overlap of the range with [t_i, t_i+1), the last
        /// frame's interval ending at <paramref name="end"/>. From <see cref="Timestamps"/>, they sum to
        /// end - start unless the range starts before the record's first frame.
        /// </summary>
        public static ulong[] Weights(IReadOnlyList<ulong> timestamps, ulong start, ulong end)
        {
            var weights = new ulong[timestamps.Count];

            for (var i = 0; i < weights.Length; i++)
            {
                var from = Math.Max(timestamps[i], start);
                var to = Math.Min(i + 1 < weights.Length ? timestamps[i + 1] : end, end);
                weights[i] = to > from ? to - from : 0;
            }

            return weights;
        }
    }
}
