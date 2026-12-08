using System;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    public struct PositionHeatmapAnalysisModuleParameters
    {
        public Guid CasterIdentifier;

        /// <summary>Added to the caster's position, in world space.</summary>
        public Vector3 CasterOffset;
        public Guid[] ReceiversIdentifiers;
        public bool IncludeReceiversChildren;
        public ulong StartTime;
        public ulong EndTime;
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