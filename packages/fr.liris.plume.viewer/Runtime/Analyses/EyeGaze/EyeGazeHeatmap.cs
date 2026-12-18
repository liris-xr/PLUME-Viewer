using System.Linq;
using System.Threading.Tasks;
using PLUME.Viewer.Analyses.GazeFixations;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analyses.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the receivers seen in a square frustum around the gaze, twice the foveal angle wide,
    /// from the XR camera's near plane on, get the seconds the frame is held times φ(min(r, 1)·nSigmas): the standard
    /// normal density at r, their distance to the gaze on the frustum's image as a fraction of its half width. Per
    /// object, the object the centre of the gaze hits gets the seconds the frame is held (see
    /// <see cref="GazeSource.Pick"/>). With fixations, only the gaze within them counts: each fixation's time goes to
    /// its object, or is spread over its object's surface around its spot, within its radius.
    /// </summary>
    public class EyeGazeHeatmap : Analysis<EyeGazeHeatmapParameters, EyeGazeHeatmapResult>
    {
        public override string Title => "Eye Gaze Heatmap";

        protected override int Order => 1;

        public override async Task<EyeGazeHeatmapResult> Generate(EyeGazeHeatmapParameters parameters)
        {
            var record = Record;
            var perObject = parameters.Granularity == EyeGazeGranularity.Object;
            var heat = perObject
                ? new SpatialValues(new ObjectSampler())
                : new SpatialValues(parameters.Granularity switch
                    {
                        EyeGazeGranularity.Vertex => new VertexSampler(),
                        EyeGazeGranularity.PoissonDisk => new PoissonDiskSampler { Spacing = parameters.Spacing },
                        _ => (SurfaceSampler)new TriangleGridSampler { Density = parameters.Density }
                    },
                    record.Resolve(parameters.Receivers));
            if (parameters.Fixations is { } fixationParameters)
                return await FixationTime(parameters, fixationParameters, heat);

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
                        heat.Add(hit.Object, frame.Duration);
                    continue;
                }

                var foveal = Projection.Perspective(eye.position, eye.forward, eye.up, parameters.FovealAngle * 2,
                    near: frame.Find(gaze.Camera).nearClipPlane, far: GazeSource.Far);
                heat.Add(frame, foveal, sample =>
                    frame.Duration * Falloff.Gaussian(Saturate(Length(sample.ProjectedPosition)), spread));
            }

            return new EyeGazeHeatmapResult(heat);
        }

        // The fixations' time in the heat, and per object fixated: the sky and unidentified geometry are in the table
        // only.
        private async Task<EyeGazeHeatmapResult> FixationTime(EyeGazeHeatmapParameters parameters,
            FixationParameters fixationParameters, SpatialValues heat)
        {
            var detected = await GazeFixationDetector.DetectAsync(Record, parameters.Range, parameters.Gaze,
                parameters.Ignored, fixationParameters);
            var fixations = detected.Fixations;
            var onObjects = fixations.Where(fixation => fixation.Target == FixationTarget.Object).ToList();
            if (heat.Sampler is ObjectSampler)
            {
                foreach (var fixation in onObjects)
                    heat.Add(fixation.Object, fixation.Duration);
            }
            else if (onObjects.Count > 0)
            {
                // Fixations are known once they end, frames later: a second replay, without picks, spreads each at
                // its start over its object, where its spot is then on the object's surface.
                var next = 0;
                await foreach (var frame in Record.ReplayFramesAsync(parameters.Range))
                {
                    for (; next < onObjects.Count && onObjects[next].Start < frame.Time + frame.Duration; next++)
                    {
                        var fixation = onObjects[next];
                        if (fixation.Spot.PlaceIn(frame) is not { } placed)
                            continue;
                        var center = placed.Position;
                        var radius = fixation.Radius;
                        var duration = fixation.Duration;
                        heat.Add(frame, Region.Object(fixation.Object), sample =>
                            duration * Falloff.Gaussian(Distance(sample.WorldPosition, center) / radius));
                    }
                }
            }

            var result = new EyeGazeHeatmapResult(heat, ObjectFixations.Table(fixations, parameters.Range.Start));
            if (detected.Warning is { } warning)
                result.Warn(warning);
            return result;
        }

        protected override string EmptyWarning(EyeGazeHeatmapParameters parameters) =>
            parameters.Fixations != null ? "No gaze fixation in this time range."
            : parameters.Granularity == EyeGazeGranularity.Object ? "The gaze hits no object in this time range."
            : "No heat on any receiver. The gaze never hits these receivers.";

        protected override void Describe(EyeGazeHeatmapResult result, ResultCard card)
        {
            var perObject = (result.FixationTime ?? result.GazeDuration).Sampler is ObjectSampler;
            if (result.FixationTime is { } fixationTime)
                card.AddRow("Peak fixation time", $"{fixationTime.Max():0.###} s", perObject
                    ? "Total fixation time on the most-fixated object: the time of the fixations on it."
                    : "Accumulated fixation time at the most-fixated point: each fixation's time spread around its " +
                      "spot, Gaussian-weighted.");
            else
                card.AddRow("Peak gaze duration", $"{result.GazeDuration.Max():0.###} s", perObject
                    ? "Total gaze duration on the most-viewed object: the time the centre of the gaze hits it " +
                      "(computed from raw gaze rather than fixations)."
                    : "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an " +
                      "absolute-duration heatmap, computed from raw gaze rather than fixations).");
        }
    }
}
