using System;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    public struct PositionHeatmapAnalysisModuleParameters : IAnalysisParameters
    {
        public Guid CasterIdentifier;

        /// <summary>Added to the caster's position, in world space.</summary>
        public Vector3 CasterOffset;
        public Guid[] ReceiversIdentifiers;
        public bool IncludeReceiversChildren;
        public ulong StartTime;
        public ulong EndTime;

        public string MissingInput(Record record) =>
            AnalysisParameters.MissingRecordOrTimeRange(record, StartTime, EndTime)
            ?? (CasterIdentifier == Guid.Empty ? "Choose a caster to generate." : null)
            ?? AnalysisParameters.MissingReceivers(ReceiversIdentifiers);

        /// <summary>The card of the result generated with these parameters.</summary>
        /// <param name="peak">Its peak presence time, in seconds.</param>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        public ResultCard Describe(float peak, Func<Guid, string> nameOf) => new(StartTime, EndTime,
            $"{ResultCard.Brief(new[] { CasterIdentifier }, "objects", nameOf)} → " +
            ResultCard.Brief(ReceiversIdentifiers, "receivers", nameOf),
            $"Peak presence time: {peak:0.###} s",
            "Accumulated presence time at the most-occupied point, Gaussian-weighted.",
            new[]
            {
                new ResultParameter("Caster", new[] { CasterIdentifier }),
                new ResultParameter("Caster offset", CasterOffset.ToString()),
                new ResultParameter("Receivers", ReceiversIdentifiers),
                new ResultParameter("Include children", IncludeReceiversChildren)
            });
    }

    public class PositionHeatmapAnalysisResult : MeshHeatmapResult
    {
        public PositionHeatmapAnalysisModuleParameters Parameters;

        public PositionHeatmapAnalysisResult(PositionHeatmapAnalysisModuleParameters parameters)
            : base(HeatmapSamplePoints.UniformOverSurfaces, parameters.StartTime, parameters.EndTime)
        {
            Parameters = parameters;
        }

        public override string ValueName => "Presence time";
    }
}