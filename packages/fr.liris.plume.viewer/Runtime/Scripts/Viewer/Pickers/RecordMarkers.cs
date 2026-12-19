using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>A marker label of a record, with when and how often it was recorded.</summary>
    public sealed class RecordMarker
    {
        public string Label { get; }
        public int Count { get; }

        /// <summary>Times of its first and last occurrences, in nanoseconds.</summary>
        public ulong FirstTime { get; }

        public ulong LastTime { get; }

        internal RecordMarker(string label, int count, ulong firstTime, ulong lastTime)
        {
            Label = label;
            Count = count;
            FirstTime = firstTime;
            LastTime = lastTime;
        }
    }

    /// <summary>The marker labels of a record, listed once per record.</summary>
    public static class RecordMarkers
    {
        private static Record _record;
        private static IReadOnlyList<RecordMarker> _markers;

        public static IReadOnlyList<RecordMarker> For(Record record)
        {
            if (_record == record)
                return _markers;

            _record = record;
            _markers = record.MarkerSamples
                .GroupBy(sample => sample.Payload.Label)
                .Select(group => new RecordMarker(group.Key, group.Count(), group.Min(sample => sample.Timestamp),
                    group.Max(sample => sample.Timestamp)))
                .OrderBy(marker => marker.Label)
                .ToList();
            return _markers;
        }
    }
}
