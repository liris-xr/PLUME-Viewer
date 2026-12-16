using System.Threading.Tasks;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    /// <summary>
    /// The heatmap of where an object stays: projected from above it, looking down over a square of twice its radius
    /// (see <see cref="HeatmapProjection"/>), through the object and its children.
    /// </summary>
    public class PositionHeatmapAnalysisModule : Analysis<PositionHeatmapAnalysisModuleParameters,
        PositionHeatmapAnalysisResult>
    {
        public override string Title => "Position Heatmap";

        protected override int Order => 0;

        public override async Task<PositionHeatmapAnalysisResult> Generate(
            PositionHeatmapAnalysisModuleParameters parameters)
        {
            if (HeatmapProjection.CheckSupport(HeatmapSamplePoints.UniformOverSurfaces) is { } unsupported)
                throw new AddonException(unsupported);

            var result = new PositionHeatmapAnalysisResult(parameters);
            var queries = parameters.Queries;
            var radius = parameters.Radius;
            using var projection = new HeatmapProjection();
            projection.Begin(result, queries, parameters.Receivers, parameters.IncludeChildren,
                Matrix4x4.Ortho(-radius, radius, -radius, radius, 0.3f, 1000));
            // From above the caster, looking down, for the seconds each frame is held; without the objects ignored, nor
            // the caster and its children, e.g. the participant's body, which would shadow the receivers under it.
            await queries.HeldFrames(frame =>
            {
                frame.Hide(parameters.Caster);
                frame.Hide(parameters.Ignored);
                projection.Add(frame,
                    frame.PoseOf(parameters.Caster) is { } caster
                        ? new Pose(caster.Position + parameters.CasterOffset, Quaternion.Euler(90, 0, 0))
                        : null,
                    frame.Duration);
            });
            projection.End();
            return result;
        }

        protected override string EmptyWarning(PositionHeatmapAnalysisModuleParameters parameters) =>
            "No heat on any receiver. The caster may never be above them: check the caster and its offset.";

        protected override void Describe(PositionHeatmapAnalysisResult result, ResultCard card) =>
            card.AddRow("Peak presence time", $"{result.MaxValue:0.###} s",
                "Accumulated presence time at the most-occupied point, Gaussian-weighted.");
    }
}
