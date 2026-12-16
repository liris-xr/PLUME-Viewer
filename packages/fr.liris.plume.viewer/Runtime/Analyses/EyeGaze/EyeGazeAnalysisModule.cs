using System.Threading.Tasks;
using UnityEngine.UIElements;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the receivers seen in a square frustum around the gaze, twice the foveal angle wide,
    /// from the XR camera's near plane on, get the seconds the frame is held times φ(min(r, 1)·nSigmas): the standard
    /// normal density at r, their distance to the gaze on the frustum's image as a fraction of its half width. Per
    /// object, the object the centre of the gaze hits gets the seconds the frame is held (see
    /// <see cref="GazeSource.Pick"/>).
    /// </summary>
    public class EyeGazeAnalysisModule : Analysis<EyeGazeAnalysisModuleParameters, EyeGazeAnalysisResult>
    {
        public override string Title => "Eye Gaze Heatmap";

        protected override int Order => 1;

        public override async Task<EyeGazeAnalysisResult> Generate(EyeGazeAnalysisModuleParameters parameters)
        {
            var record = parameters.Record;
            var perObject = parameters.Granularity == EyeGazeGranularity.Object;
            var gazeDuration = perObject
                ? new SpatialValues(new ObjectSampler())
                : new SpatialValues(record.Resolve(parameters.Receivers),
                    parameters.Granularity == EyeGazeGranularity.Vertex
                        ? new VertexSampler()
                        : new TriangleGridSampler { Density = parameters.Density });
            var gaze = parameters.Gaze;
            var spread = parameters.Spread;

            // No gaze to project or to hit anything before the first sample, while tracking is lost, or when left out.
            await foreach (var frame in record.ReplayFramesAsync(parameters.Range))
            {
                frame.Hide(parameters.Ignored);
                if (gaze.At(frame)?.Pose is not { } eye)
                    continue;

                if (perObject)
                {
                    if (gaze.Pick(frame, eye) is { } hit && !hit.Object.IsEmpty)
                        gazeDuration.Add(hit.Object, frame.Duration);
                    continue;
                }

                var foveal = Projection.Perspective(eye.position, eye.forward, eye.up, parameters.FovealAngle * 2,
                    near: frame.Find(gaze.Camera).nearClipPlane, far: GazeSource.Far);
                gazeDuration.Add(frame, foveal, sample =>
                    frame.Duration * Falloff.Gaussian(Saturate(Length(sample.ProjectedPosition)), spread));
            }

            var report = gaze.Report(parameters.Range);
            if (report.Tally.WithGaze > 0 && report.Tally.Used == 0)
                throw new AddonException($"No usable gaze {RecordQueries.Between(parameters.Range)}. Most of " +
                                         $"it is excluded because {report.Tally.MainReason}.\n" +
                                         string.Join("\n", report.Tally.DescribeExclusionsByLine()));

            return new EyeGazeAnalysisResult(gazeDuration, report);
        }

        protected override string EmptyWarning(EyeGazeAnalysisModuleParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? "The gaze hits no object in this time range."
                : "No heat on any receiver. The gaze never hits these receivers.";

        protected override void Describe(EyeGazeAnalysisResult result, ResultCard card)
        {
            card.AddRow("Peak gaze duration", $"{result.GazeDuration.MaxValue:0.###} s",
                result.GazeDuration.SamplePoints == HeatmapSamplePoints.Objects
                    ? "Total gaze duration on the most-viewed object: the time the centre of the gaze hits it " +
                      "(computed from raw gaze rather than fixations)."
                    : "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an " +
                      "absolute-duration heatmap, computed from raw gaze rather than fixations).");
            card.AddRow("Gaze relative to", result.GazeFrame?.ToString() ?? "");
        }

        // The gaze used, part of the result's provenance.
        protected override void AddNotes(VisualElement notes, EyeGazeAnalysisResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            notes.Add(exclusions);
        }
    }
}
