namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Filter on a time span: rows are kept when what they stand for exists at some time of the span. An unset bound
    /// leaves the span open on that side.
    /// </summary>
    public sealed class TimeSpanFilter
    {
        /// <summary>Start of the span in nanoseconds, or null from the beginning.</summary>
        public ulong? Start { get; set; }

        /// <summary>End of the span in nanoseconds, or null until the end.</summary>
        public ulong? End { get; set; }

        public bool IsActive => Start.HasValue || End.HasValue;

        /// <param name="first">Time of the first appearance.</param>
        /// <param name="last">Time of the last appearance.</param>
        public bool Accepts(ulong first, ulong last)
        {
            return (!End.HasValue || first <= End.Value) && (!Start.HasValue || last >= Start.Value);
        }

        public void Clear()
        {
            Start = null;
            End = null;
        }
    }
}
