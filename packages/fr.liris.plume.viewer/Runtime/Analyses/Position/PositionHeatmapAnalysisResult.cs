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
        public float NSigmas;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        public float SamplesPerSquareMeter;

        public string MissingInput(Record record) =>
            (CasterIdentifier == Guid.Empty ? "Choose a caster to generate." : null)
            ?? AnalysisParameters.MissingReceivers(ReceiversIdentifiers);

        /// <summary>The card of the result generated with these parameters.</summary>
        /// <param name="peak">Its peak presence time, in seconds.</param>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        public ResultCard Describe(float peak, Func<Guid, string> nameOf) => new(
            $"{ResultCard.Brief(new[] { CasterIdentifier }, "objects", nameOf)} → " +
            ResultCard.Brief(ReceiversIdentifiers, "receivers", nameOf),
            $"Peak presence time: {peak:0.###} s",
            "Accumulated presence time at the most-occupied point, Gaussian-weighted.",
            new[]
            {
                new ResultParameter("Caster", new[] { CasterIdentifier }),
                new ResultParameter("Caster offset", CasterOffset.ToString()),
                new ResultParameter("Receivers", ReceiversIdentifiers),
                new ResultParameter("Include children", IncludeReceiversChildren),
                new ResultParameter("Spread (σ)", $"{NSigmas:0.##}"),
                new ResultParameter("Sample points", $"Uniform over surfaces ({SamplesPerSquareMeter:0.##}/m²)")
            });
    }

    public class PositionHeatmapAnalysisResult : MeshHeatmapResult
    {
        public PositionHeatmapAnalysisModuleParameters Parameters;

        public PositionHeatmapAnalysisResult(PositionHeatmapAnalysisModuleParameters parameters)
            : base("Presence time", HeatmapSamplePoints.UniformOverSurfaces, parameters.NSigmas,
                parameters.SamplesPerSquareMeter)
        {
            Parameters = parameters;
        }
    }
}