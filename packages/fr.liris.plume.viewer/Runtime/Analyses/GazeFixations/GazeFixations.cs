using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    public class GazeFixationsParameters : AnalysisParameters
    {
        public GazeSource Gaze;

        [AllowEmpty]
        [Tooltip("Objects the gaze sees through, e.g. a glass pane.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [Tooltip("The surfaces the fixation time heatmap is kept on.")]
        public RecordedObjectSet<Renderer> Receivers = RecordedObjectSet<Renderer>.All;

        [Unit("samples/m²")]
        [Tooltip("The density of the heatmap's points over the receivers' surfaces.")]
        public float Density = 1000;

        public FixationParameters Fixations = new();

        // Last, as the Eye Gaze Heatmap lays them out: the gaze first.
        public TimeRange Range;
    }

    /// <summary>The gaze fixations of a time range, on the objects' surfaces, per fixation and per object.</summary>
    public class GazeFixationsResult : AnalysisResult
    {
        /// <summary>The duration of each fixation spread over the surface of its object, within its radius around its
        /// spot, as a Gaussian: where the gaze rested, on the objects, as they move.</summary>
        [Unit("s")]
        public readonly SpatialValues FixationTime;

        /// <summary>The total fixation time of each object, as a whole.</summary>
        [Unit("s")]
        public readonly SpatialValues FixationTimePerObject;

        /// <summary>One row per fixation: its time, object, spot, radius and dispersion.</summary>
        public readonly ValueTable Fixations;

        /// <summary>One row per object fixated: how often, how long, how soon and how many times again.</summary>
        public readonly ValueTable PerObject;

        /// <summary>The fixations found, in time order, drawn by the <see cref="Scanpath"/>.</summary>
        public readonly IReadOnlyList<GazeFixation> Found;

        public GazeFixationsResult(SpatialValues fixationTime, SpatialValues fixationTimePerObject,
            ValueTable fixations, ValueTable perObject, IReadOnlyList<GazeFixation> found)
        {
            FixationTime = fixationTime;
            FixationTimePerObject = fixationTimePerObject;
            Fixations = fixations;
            PerObject = perObject;
            Found = found;
        }
    }

    /// <summary>
    /// The gaze fixations, anchored to the objects looked at (see <see cref="GazeFixationDetector.DetectAsync"/>).
    /// Following a spot of a moving object, or holding a spot while the head turns, is one fixation.
    /// </summary>
    public class GazeFixations : Analysis<GazeFixationsParameters, GazeFixationsResult>
    {
        public override string Title => "Gaze Fixations";

        protected override int Order => 4;

        public override async Task<GazeFixationsResult> Generate(GazeFixationsParameters parameters)
        {
            var record = Record;
            var fixations = await GazeFixationDetector.DetectAsync(record, parameters.Range, parameters.Gaze,
                parameters.Ignored, parameters.Fixations);

            var rows = fixations.Select((fixation, index) =>
            {
                var world = fixation.WorldCentroid;
                var local = world.HasValue ? fixation.LocalCentroid : (Vector3?)null;
                return (IReadOnlyList<object>)new object[]
                {
                    index + 1, fixation.Start, fixation.Duration, fixation.Name, ObjectFixations.IdOf(fixation),
                    local?.x, local?.y, local?.z, world?.x, world?.y, world?.z,
                    world.HasValue ? fixation.Radius : (float?)null, fixation.Dispersion
                };
            }).ToList();
            var table = new ValueTable(new[]
            {
                "Index", "Start (s)", "Duration (s)", "Object", "Object id", "Local X (m)", "Local Y (m)",
                "Local Z (m)", "World X (m)", "World Y (m)", "World Z (m)", "Radius (m)",
                "Dispersion (°)"
            }, rows);

            var objects = ObjectFixations.Of(fixations, parameters.Range.Start);
            var perObjectTime = new SpatialValues(new ObjectSampler());
            foreach (var on in objects.Where(on => on.First.Target == FixationTarget.Object))
                perObjectTime.Add(on.First.Object, on.Total);

            // Fixations are known once they end, frames later: a second replay, without picks, spreads each at its
            // start over its object, where its spot is then on the object's surface.
            var fixationTime = new SpatialValues(new TriangleGridSampler { Density = parameters.Density },
                record.Resolve(parameters.Receivers));
            var onObjects = fixations.Where(fixation => fixation.Target == FixationTarget.Object).ToList();
            if (onObjects.Count > 0)
            {
                var next = 0;
                await foreach (var frame in record.ReplayFramesAsync(parameters.Range))
                {
                    for (; next < onObjects.Count && onObjects[next].Start < frame.Time + frame.Duration; next++)
                    {
                        var fixation = onObjects[next];
                        if (fixation.PlaceIn(frame) is not { } placed)
                            continue;
                        var center = placed.Spot;
                        var radius = fixation.Radius;
                        var duration = fixation.Duration;
                        fixationTime.Add(frame, Region.Object(fixation.Object), sample =>
                            duration * Falloff.Gaussian(Distance(sample.WorldPosition, center) / radius));
                    }
                }
            }

            return new GazeFixationsResult(fixationTime, perObjectTime, table,
                ObjectFixations.Table(fixations, parameters.Range.Start), fixations);
        }

        protected override string EmptyWarning(GazeFixationsParameters parameters) =>
            "No gaze fixation in this time range.";

        protected override void Describe(GazeFixationsResult result, ResultCard card)
        {
            card.AddRow("Fixations", $"{result.Found.Count}");
            card.AddRow("Mean duration",
                result.Found.Count > 0 ? $"{result.Found.Average(fixation => fixation.Duration):0.###} s" : "");
        }
    }
}
