namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Filter on a time span: rows are kept when what they stand for exists at some time of the span. An unset bound
    /// leaves the span open on that side.
    /// </summary>
    public sealed class TimeSpanFilter
    {
        /// <summary>Start of the span in seconds, or null from the beginning.</summary>
        public double? Start { get; set; }

        /// <summary>End of the span in seconds, or null until the end.</summary>
        public double? End { get; set; }

        public bool IsActive => Start.HasValue || End.HasValue;

        /// <param name="lifespan">From the first appearance to the last.</param>
        public bool Accepts(TimeRange lifespan)
        {
            return (!End.HasValue || lifespan.Start <= End.Value) && (!Start.HasValue || lifespan.End >= Start.Value);
        }

        public void Clear()
        {
            Start = null;
            End = null;
        }
    }
}
