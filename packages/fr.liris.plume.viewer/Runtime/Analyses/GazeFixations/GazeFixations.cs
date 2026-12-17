using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    public class GazeFixationsParameters : AnalysisParameters
    {
        public Record Record;
        public TimeRange Range;

        public GazeSource Gaze;

        [AllowEmpty]
        [Tooltip("Objects the gaze sees through, e.g. a HUD or a vignette in front of the camera.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [Tooltip("The surfaces the fixation time heatmap is kept on.")]
        public RecordedObjectSet<Renderer> Receivers = RecordedObjectSet<Renderer>.All;

        [Unit("samples/m²")]
        [Tooltip("The density of the heatmap's points over the receivers' surfaces.")]
        public float Density = 1000;

        [Header("Settings")]
        [Unit("°")]
        [Tooltip("The largest angle between a gaze sample and the spot of its fixation, from the eye.")]
        public float Dispersion = 1;

        [Unit("s")]
        [Tooltip("Shorter fixations are dropped.")]
        public float MinDuration = 0.1f;

        [Unit("s")]
        [Tooltip("A longer time without gaze, e.g. a blink, ends a fixation.")]
        public float MaxGap = 0.075f;

        [Tooltip("How many gaze samples in a row may stray from a fixation without ending it.")]
        public int MaxOutliers = 1;

        [Unit("s")]
        [Tooltip("Two fixations on the same spot closer in time merge.")]
        public float MergeGap = 0.075f;

        [Unit("°")]
        [Tooltip("Two fixations closer in time than the merge gap, on spots closer than this, merge: as wide as the " +
                 "dispersion, for the eye tracker's noise not to split a fixation.")]
        public float MergeAngle = 1;
    }

    /// <summary>The fixations on one object, or on the sky or unidentified geometry.</summary>
    internal sealed class ObjectFixations
    {
        /// <summary>The first of them.</summary>
        public GazeFixation First;

        public int Count;

        /// <summary>The sum of their durations, in seconds.</summary>
        public double Total;

        /// <summary>From the time range's start to the first, in seconds.</summary>
        public double TimeToFirst;

        /// <summary>The runs of fixations in a row on it, after the first.</summary>
        public int Revisits;

        /// <summary>Those of each target fixated, in the order first fixated.</summary>
        /// <param name="fixations">In time order.</param>
        /// <param name="start">The time range's start, in seconds.</param>
        public static List<ObjectFixations> Of(IReadOnlyList<GazeFixation> fixations, double start) =>
            fixations.Select((fixation, index) => (fixation, index))
                .GroupBy(entry => (entry.fixation.Target, entry.fixation.Object))
                .Select(group =>
                {
                    var on = group.ToList();
                    return new ObjectFixations
                    {
                        First = on[0].fixation, Count = on.Count, Total = on.Sum(entry => entry.fixation.Duration),
                        TimeToFirst = on[0].fixation.Start - start,
                        // A visit is a run of fixations in a row on the same target.
                        Revisits = on.Where((entry, i) => i > 0 && on[i - 1].index != entry.index - 1).Count()
                    };
                }).ToList();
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

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public readonly EyeGazeFrameReport GazeFrame;

        /// <summary>The fixations found, in time order, drawn by the <see cref="Scanpath"/>.</summary>
        public readonly IReadOnlyList<GazeFixation> Found;

        public GazeFixationsResult(SpatialValues fixationTime, SpatialValues fixationTimePerObject,
            ValueTable fixations, ValueTable perObject, EyeGazeFrameReport gazeFrame, IReadOnlyList<GazeFixation> found)
        {
            FixationTime = fixationTime;
            FixationTimePerObject = fixationTimePerObject;
            Fixations = fixations;
            PerObject = perObject;
            GazeFrame = gazeFrame;
            Found = found;
        }
    }

    /// <summary>
    /// The gaze fixations, anchored to the objects looked at (see <see cref="GazeFixationDetector"/>): each gaze sample,
    /// at the eye tracker's rate, picks what its centre hits (see <see cref="GazeSource.Pick"/>), the first surface
    /// drawn along it, through the ignored objects. Following a spot of a moving object, or holding a spot while the
    /// head turns, is one fixation.
    /// </summary>
    public class GazeFixations : Analysis<GazeFixationsParameters, GazeFixationsResult>
    {
        private const string Sky = "(sky)";
        private const string Unidentified = "(unidentified)";

        public override string Title => "Gaze Fixations";

        protected override int Order => 4;

        public override async Task<GazeFixationsResult> Generate(GazeFixationsParameters parameters)
        {
            var record = parameters.Record;
            var gaze = parameters.Gaze;
            var detector = new GazeFixationDetector(parameters.Dispersion, parameters.MinDuration,
                parameters.MaxGap, parameters.MaxOutliers, parameters.MergeGap, parameters.MergeAngle);
            // As the hierarchy named each object hit when first hit.
            var names = new Dictionary<RecordedObject<GameObject>, string>();
            await foreach (var frame in record.ReplayFramesAsync(parameters.Range))
            {
                frame.Hide(parameters.Ignored);
                foreach (var sample in gaze.SamplesIn(frame))
                {
                    var hit = gaze.Pick(frame, sample.Pose);
                    if (hit is { Object: { IsEmpty: false } obj } && !names.ContainsKey(obj))
                        names[obj] = frame.Find(obj)?.name;
                    detector.Add(sample, hit, recorded => frame.PoseOf(recorded), frame.Locate);
                }
            }

            var report = gaze.Report(parameters.Range);
            if (report.Tally.WithGaze > 0 && report.Tally.Used == 0)
                throw new AddonException($"No usable gaze {RecordQueries.Between(parameters.Range)}. Most of " +
                                         $"it is excluded because {report.Tally.MainReason}.\n" +
                                         string.Join("\n", report.Tally.DescribeExclusionsByLine()));

            var fixations = detector.Finish();
            string NameOf(GazeFixation fixation) => fixation.Target switch
            {
                FixationTarget.Sky => Sky,
                FixationTarget.Unidentified => Unidentified,
                _ => names.TryGetValue(fixation.Object, out var name) && name != null ? name : fixation.Object.ToString()
            };
            string IdOf(GazeFixation fixation) =>
                fixation.Target == FixationTarget.Object ? fixation.Object.ToString() : null;

            var rows = fixations.Select((fixation, index) =>
            {
                var world = fixation.WorldCentroid;
                var local = world.HasValue ? fixation.LocalCentroid : (Vector3?)null;
                return (IReadOnlyList<object>)new object[]
                {
                    index + 1, fixation.Start, fixation.Duration, NameOf(fixation), IdOf(fixation),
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
            var perObjectTable = new ValueTable(new[]
            {
                "Object", "Object id", "Fixations", "Total fixation time (s)", "Mean duration (s)",
                "Time to first fixation (s)", "Revisits"
            }, objects.Select(on => (IReadOnlyList<object>)new object[]
            {
                NameOf(on.First), IdOf(on.First), on.Count, on.Total, on.Total / on.Count, on.TimeToFirst,
                on.Revisits
            }).ToList());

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

            return new GazeFixationsResult(fixationTime, perObjectTime, table, perObjectTable, report, fixations);
        }

        protected override string EmptyWarning(GazeFixationsParameters parameters) =>
            "No gaze fixation in this time range.";

        protected override void Describe(GazeFixationsResult result, ResultCard card)
        {
            card.AddRow("Fixations", $"{result.Found.Count}");
            card.AddRow("Mean duration",
                result.Found.Count > 0 ? $"{result.Found.Average(fixation => fixation.Duration):0.###} s" : "");
            card.AddRow("Gaze relative to", result.GazeFrame?.ToString() ?? "");
        }

        // The gaze used, part of the result's provenance.
        protected override void AddNotes(VisualElement notes, GazeFixationsResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            notes.Add(exclusions);
        }
    }
}
