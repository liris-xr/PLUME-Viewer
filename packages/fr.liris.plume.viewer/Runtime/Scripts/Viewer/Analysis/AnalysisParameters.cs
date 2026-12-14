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
        /// The first input missing to generate from <paramref name="record"/>, the record loaded, as what to do, for
        /// the user, e.g. "Choose a caster to generate.", or null: the Generate button waits for it, telling why, and
        /// the module fails a generation with it.
        /// </summary>
        string MissingInput(Record record);
    }

    /// <summary>The checks the parameters of several analyses share.</summary>
    public static class AnalysisParameters
    {
        /// <summary>What a heatmap projected on receivers needs, for the user, or null: some receivers.</summary>
        public static string MissingReceivers(IReadOnlyCollection<Guid> receivers) =>
            receivers == null || receivers.Count == 0 ? "Add at least one receiver to generate." : null;
    }
}
