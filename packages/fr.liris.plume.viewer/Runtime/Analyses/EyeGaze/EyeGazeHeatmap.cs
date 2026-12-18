using System.Threading.Tasks;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analyses.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the receivers seen in a square frustum around the gaze, twice the foveal angle wide,
    /// from the XR camera's near plane on, get the seconds the frame is held times φ(min(r, 1)·nSigmas): the standard
    /// normal density at r, their distance to the gaze on the frustum's image as a fraction of its half width. Per
    /// object, the object the centre of the gaze hits gets the seconds the frame is held (see
    /// <see cref="GazeSource.Pick"/>).
    /// </summary>
    public class EyeGazeHeatmap : Analysis<EyeGazeHeatmapParameters, EyeGazeHeatmapResult>
    {
        public override string Title => "Eye Gaze Heatmap";

        protected override int Order => 1;

        public override async Task<EyeGazeHeatmapResult> Generate(EyeGazeHeatmapParameters parameters)
        {
            var record = Record;
            var perObject = parameters.Granularity == EyeGazeGranularity.Object;
            var gazeDuration = perObject
                ? new SpatialValues(new ObjectSampler())
                : new SpatialValues(parameters.Granularity switch
                    {
                        EyeGazeGranularity.Vertex => new VertexSampler(),
                        EyeGazeGranularity.PoissonDisk => new PoissonDiskSampler { Spacing = parameters.Spacing },
                        _ => (SurfaceSampler)new TriangleGridSampler { Density = parameters.Density }
                    },
                    record.Resolve(parameters.Receivers));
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

            return new EyeGazeHeatmapResult(gazeDuration);
        }

        protected override string EmptyWarning(EyeGazeHeatmapParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? "The gaze hits no object in this time range."
                : "No heat on any receiver. The gaze never hits these receivers.";

        protected override void Describe(EyeGazeHeatmapResult result, ResultCard card)
        {
            card.AddRow("Peak gaze duration", $"{result.GazeDuration.Max():0.###} s",
                result.GazeDuration.Sampler is ObjectSampler
                    ? "Total gaze duration on the most-viewed object: the time the centre of the gaze hits it " +
                      "(computed from raw gaze rather than fixations)."
                    : "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an " +
                      "absolute-duration heatmap, computed from raw gaze rather than fixations).");
        }
    }
}
