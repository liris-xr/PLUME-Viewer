using System;
using System.Collections.Generic;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The inputs of a generation of an analysis, read from its options. They tell what of them is missing to generate,
    /// one check for both the analysis' Generate button and its module.
    /// </summary>
    public interface IAnalysisParameters
    {
        /// <summary>
        /// The first input missing to generate from <paramref name="record"/>, as what to do, for the user, e.g.
        /// "Choose a caster to generate.", or null: the Generate button waits for it, telling why, and the module
        /// fails a generation with it.
        /// </summary>
        string MissingInput(Record record);
    }

    /// <summary>The checks the parameters of several analyses share.</summary>
    public static class AnalysisParameters
    {
        /// <summary>What every analysis needs, for the user, or null: a record, and a time range ending after it
        /// starts.</summary>
        public static string MissingRecordOrTimeRange(Record record, ulong startTime, ulong endTime) =>
            record == null ? "Open a record to generate."
            : endTime < startTime ? "The time range ends before it starts. Move the end after the start."
            : null;

        /// <summary>What a heatmap projected on receivers needs, for the user, or null: some receivers.</summary>
        public static string MissingReceivers(IReadOnlyCollection<Guid> receivers) =>
            receivers == null || receivers.Count == 0 ? "Add at least one receiver to generate." : null;
    }
}
