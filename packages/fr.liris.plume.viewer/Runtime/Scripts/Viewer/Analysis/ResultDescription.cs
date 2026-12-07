using System;
using System.Linq;

namespace PLUME.Viewer.Analysis
{
    /// <summary>What an analysis' result is, for the user: its default name, and what pickers list and search it by.
    /// </summary>
    public readonly struct ResultDescription
    {
        /// <summary>The analysis' panel title, e.g. "Position Heatmap", grouping results in pickers.</summary>
        public string Analysis { get; }

        /// <summary>What the result is, in a word or two, first in its default name, e.g. "Position".</summary>
        public string Kind { get; }

        /// <summary>A short id among the analysis' results, e.g. "#2", numbered again as results are deleted.</summary>
        public string ShortId { get; }

        /// <summary>What it is generated from, e.g. "Main → PB Ground"; empty for none.</summary>
        public string Source { get; }

        /// <summary>The time range analysed, in nanoseconds.</summary>
        public ulong StartTime { get; }

        public ulong EndTime { get; }

        public ResultDescription(string analysis, string kind, string shortId, string source, ulong startTime,
            ulong endTime)
        {
            Analysis = analysis;
            Kind = kind;
            ShortId = shortId;
            Source = source;
            StartTime = startTime;
            EndTime = endTime;
        }

        /// <summary>E.g. "0:00–0:19.7".</summary>
        public string TimeRange => $"{CompactTime(StartTime)}–{CompactTime(EndTime)}";

        /// <summary>E.g. "Position · Main → PB Ground · 0:00–0:19.7".</summary>
        public string DefaultName =>
            string.Join(" · ", new[] { Kind, Source, TimeRange }.Where(part => !string.IsNullOrEmpty(part)));

        /// <summary>A time to the tenth of a second, without the zeros a name needs not: "0:00", "0:19.7", "1:02:03.4".
        /// </summary>
        public static string CompactTime(ulong nanoseconds)
        {
            var tenths = (ulong)Math.Round(nanoseconds / 1e8, MidpointRounding.AwayFromZero);
            var seconds = tenths / 10 % 60;
            var minutes = tenths / 600 % 60;
            var hours = tenths / 36000;
            var fraction = tenths % 10 == 0 ? "" : $".{tenths % 10}";
            return hours > 0
                ? $"{hours}:{minutes:00}:{seconds:00}{fraction}"
                : $"{minutes}:{seconds:00}{fraction}";
        }
    }
}
