using System;
using System.Collections;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    /// <summary>
    /// The heatmap of where an object stays: projected from above it, looking down over a square of twice its radius
    /// (see <see cref="HeatmapProjection"/>).
    /// </summary>
    public class PositionHeatmapAnalysisModule : AnalysisModule<PositionHeatmapAnalysisResult,
        PositionHeatmapAnalysisModuleParameters>
    {
        private HeatmapProjection _projection;

        public override string Title => "Position Heatmap";

        protected override int Order => 0;

        // Made on first use: edit mode, e.g. in tests, calls no Awake.
        private HeatmapProjection Projection => _projection ??= new HeatmapProjection(gameObject);

        protected override PositionHeatmapAnalysisResult NewResult(
            PositionHeatmapAnalysisModuleParameters parameters) => new(parameters);

        protected override IEnumerator Fill(PositionHeatmapAnalysisResult result,
            PositionHeatmapAnalysisModuleParameters parameters)
        {
            var radius = parameters.Radius;
            Projection.Begin(result, Queries, parameters.Receivers, parameters.IncludeChildren,
                Matrix4x4.Ortho(-radius, radius, -radius, radius, 0.3f, 1000));
            // From above the caster, looking down, for the seconds each frame is held.
            yield return Queries.HeldFrames(frame => Projection.Add(frame,
                frame.PoseOf(parameters.Caster) is { } caster
                    ? new Pose(caster.Position + parameters.CasterOffset, Quaternion.Euler(90, 0, 0))
                    : null,
                frame.Held / 1e9f));
            Projection.End();

            if (Queries.Missing("caster", parameters.Caster) is { } missing)
                FailGeneration(missing);
        }

        protected override string MissingInput(PositionHeatmapAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? Projection.CheckSupport(HeatmapSamplePoints.UniformOverSurfaces);

        protected override string EmptyWarning(PositionHeatmapAnalysisModuleParameters parameters) =>
            "No heat on any receiver. The caster may never be above them: check the caster and its offset.";

        protected override ResultCard CardOf(PositionHeatmapAnalysisResult result, Func<Guid, string> nameOf) => new(
            $"{ResultCard.Brief(new[] { result.Parameters.Caster }, "objects", nameOf)} → " +
            ResultCard.Brief(result.Parameters.Receivers, "receivers", nameOf),
            $"Peak presence time: {result.MaxValue:0.###} s",
            "Accumulated presence time at the most-occupied point, Gaussian-weighted.",
            result.Parameters);

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _projection?.Dispose();
        }
    }
}
