using System.Threading.Tasks;
using UnityEngine;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analyses.Position
{
    /// <summary>
    /// The heatmap of where an object stays: projected from above it, looking down over a square of twice its radius,
    /// each frame adding the seconds it is held times the Gaussian falloff from the centre of the square.
    /// </summary>
    public class PositionHeatmap : Analysis<PositionHeatmapParameters,
        PositionHeatmapResult>
    {
        public override string Title => "Position Heatmap";

        protected override int Order => 0;

        public override async Task<PositionHeatmapResult> Generate(
            PositionHeatmapParameters parameters)
        {
            var receivers = Record.Resolve(parameters.Receivers);
            var presenceDuration = new SpatialValues(parameters.Sampling == SurfaceSampling.PoissonDisk
                ? new PoissonDiskSampler { Spacing = parameters.Spacing }
                : new TriangleGridSampler { Density = parameters.Density }, receivers);
            var spread = parameters.Spread;

            await foreach (var frame in Record.ReplayFramesAsync(parameters.Range))
            {
                // Neither the caster and its children, e.g. the participant's body, which would shadow the receivers
                // under it, nor the objects ignored.
                frame.Hide(parameters.Caster);
                frame.Hide(parameters.Ignored);
                var caster = frame.Find(parameters.Caster);
                if (caster == null)
                    continue;

                var fromAbove = Projection.Orthographic(caster.position + parameters.CasterOffset, Vector3.down,
                    Vector3.forward, height: 2 * parameters.Radius, near: 0.3f);
                presenceDuration.Add(frame, fromAbove, sample =>
                    frame.Duration * Falloff.Gaussian(Saturate(Length(sample.ProjectedPosition)), spread));
            }

            return new PositionHeatmapResult(presenceDuration);
        }

        protected override string EmptyWarning(PositionHeatmapParameters parameters) =>
            "No heat on any receiver. The caster may never be above them: check the caster and its offset.";

        protected override void Describe(PositionHeatmapResult result, ResultCard card) =>
            card.AddRow("Peak presence duration", $"{result.PresenceDuration.Max():0.###} s",
                "Accumulated presence duration at the most-occupied point, Gaussian-weighted.");
    }
}
