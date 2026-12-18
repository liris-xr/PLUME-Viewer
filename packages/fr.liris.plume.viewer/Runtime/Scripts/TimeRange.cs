using System;

namespace PLUME.Viewer
{
    /// <summary>
    /// A range of time of a record, in seconds from its start, with the span it lives in, if any (see
    /// <see cref="Bounds"/>), e.g. the record's whole duration (see <see cref="Record.FullRange"/>). The record keeps
    /// its times in nanoseconds: they are converted here, and only here.
    /// </summary>
    public readonly struct TimeRange : IEquatable<TimeRange>
    {
        private readonly double _boundsStart;
        private readonly double _boundsEnd;
        private readonly bool _isBounded;

        /// <summary>A range without bounds.</summary>
        /// <exception cref="ArgumentException">When <paramref name="end"/> is before <paramref name="start"/>, or
        /// either is not a number.</exception>
        public TimeRange(double start, double end) : this(start, end, 0, 0, false)
        {
        }

        private TimeRange(double start, double end, double boundsStart, double boundsEnd, bool isBounded)
        {
            if (!(start <= end))
                throw new ArgumentException($"A time range can't end ({end} s) before it starts ({start} s).");

            Start = start;
            End = end;
            _boundsStart = boundsStart;
            _boundsEnd = boundsEnd;
            _isBounded = isBounded;
        }

        /// <summary>In seconds from the record's start.</summary>
        public double Start { get; }

        public double End { get; }

        /// <summary>Its length, in seconds.</summary>
        public double Duration => End - Start;

        /// <summary>The span it lives in, e.g. its record's full range, or null for none.</summary>
        public TimeRange? Bounds => _isBounded
            ? new TimeRange(_boundsStart, _boundsEnd, _boundsStart, _boundsEnd, true)
            : null;

        /// <summary>This range moved within <paramref name="bounds"/>, which become its bounds: its start then its end
        /// clamped to them, its end no earlier than its start.</summary>
        public TimeRange ClampedTo(TimeRange bounds)
        {
            var start = Math.Clamp(Start, bounds.Start, bounds.End);
            var end = Math.Clamp(End, start, bounds.End);
            return new TimeRange(start, end, bounds.Start, bounds.End, true);
        }

        /// <summary>A time of the record format, e.g. a sample's timestamp, in nanoseconds, as seconds.</summary>
        public static double ToSeconds(ulong nanoseconds) => nanoseconds / 1e9;

        /// <summary>A time in seconds as nanoseconds of the record format, rounded, 0 before the record's start.
        /// </summary>
        internal static ulong ToNanoseconds(double seconds) => (ulong)Math.Round(Math.Max(0, seconds) * 1e9);

        /// <summary>The range between two times of the record format, in nanoseconds.</summary>
        internal static TimeRange FromNanoseconds(ulong start, ulong end) => new(ToSeconds(start), ToSeconds(end));

        internal ulong StartNanoseconds => ToNanoseconds(Start);

        internal ulong EndNanoseconds => ToNanoseconds(End);

        // Typed, as the fields compare their range every frame: the struct's default equality boxes it.
        public bool Equals(TimeRange other) => Start == other.Start && End == other.End &&
                                               _isBounded == other._isBounded && _boundsStart == other._boundsStart &&
                                               _boundsEnd == other._boundsEnd;

        public override bool Equals(object obj) => obj is TimeRange other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Start, End, _isBounded, _boundsStart, _boundsEnd);
    }
}
