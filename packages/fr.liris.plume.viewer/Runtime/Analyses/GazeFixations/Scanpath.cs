using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    public class ScanpathParameters : AnalysisParameters
    {
        public GazeSource Gaze;

        [AllowEmpty]
        [Tooltip("Objects the gaze passes through, e.g. a glass pane. Those attached to the XR camera already are, " +
                 "unless \"Objects on the camera catch the gaze\" is on.")]
        public RecordedObject<GameObject>[] Ignored = { };

        public FixationParameters Fixations = new();

        public TimeRange Range;
    }

    /// <summary>The gaze fixations of a time range in the order they came, drawn by the <see cref="Scanpath"/>.
    /// </summary>
    public class ScanpathResult : AnalysisResult
    {
        /// <summary>One row per fixation, in time order: its time, object, spot on it, the saccade to it and its
        /// dispersion.</summary>
        public readonly ValueTable Fixations;

        /// <summary>The fixations found, in time order.</summary>
        public readonly IReadOnlyList<GazeFixation> Found;

        public ScanpathResult(ValueTable fixations, IReadOnlyList<GazeFixation> found)
        {
            Fixations = fixations;
            Found = found;
        }
    }

    /// <summary>
    /// The scanpath: the gaze fixations in the order they came, anchored to the objects looked at (see
    /// <see cref="GazeFixationDetector.DetectAsync"/>), as a table, drawn by the <see cref="Scanpath"/> visualizer.
    /// </summary>
    public class ScanpathAnalysis : Analysis<ScanpathParameters, ScanpathResult>
    {
        public override string Title => "Scanpath";

        protected override int Order => 4;

        public override async Task<ScanpathResult> Generate(ScanpathParameters parameters)
        {
            var fixations = await GazeFixationDetector.DetectAsync(Record, parameters.Range, parameters.Gaze,
                parameters.Ignored, parameters.Fixations);
            return new ScanpathResult(TableOf(fixations), fixations);
        }

        protected override string EmptyWarning(ScanpathParameters parameters) =>
            "No gaze fixation in this time range.";

        protected override void Describe(ScanpathResult result, ResultCard card)
        {
            card.AddRow("Fixations", $"{result.Found.Count}");
            card.AddRow("Mean duration",
                result.Found.Count > 0 ? $"{result.Found.Average(fixation => fixation.Duration):0.###} s" : "");
        }

        /// <summary>One row per fixation: its number, time, object, spot in the object's frame and in the world, and
        /// the saccade to it from the one before, its amplitude the angle between their gazes.</summary>
        internal static ValueTable TableOf(IReadOnlyList<GazeFixation> fixations) => new(new[]
        {
            "#", "Start (s)", "Duration (s)", "Object", "Object id", "Local X (m)", "Local Y (m)", "Local Z (m)",
            "World X (m)", "World Y (m)", "World Z (m)", "Saccade amplitude (°)", "Dispersion (°)"
        }, fixations.Select((fixation, index) =>
        {
            var world = fixation.WorldCentroid;
            var local = world.HasValue ? fixation.LocalCentroid : (Vector3?)null;
            float? amplitude = index == 0
                ? null
                : Vector3.Angle(GazeOf(fixations[index - 1]), GazeOf(fixation));
            return (IReadOnlyList<object>)new object[]
            {
                index + 1, fixation.Start, fixation.Duration, fixation.Name, ObjectFixations.IdOf(fixation),
                local?.x, local?.y, local?.z, world?.x, world?.y, world?.z, amplitude, fixation.Dispersion
            };
        }).ToList());

        // From its eye to its spot; for the sky, its direction.
        private static Vector3 GazeOf(GazeFixation fixation) =>
            fixation.WorldCentroid is { } spot ? spot - fixation.Eye : fixation.LocalCentroid;
    }

    public class ScanpathVisualizerParameters : AnalysisParameters
    {
        [Unit("s")]
        [Tooltip("How long a fixation stays drawn after it ends, fading out: the scanpath of the last seconds only.")]
        public float Fade = 5;

        [Tooltip("On each object fixated, its fixation count, total fixation time and time to first fixation.")]
        public bool ObjectSummaries;

        [Tooltip("A ray from the eye, where it was, to each fixation.")]
        public bool HeadRays;
    }

    /// <summary>
    /// The order of the gaze fixations, revealed with the replay, as 2D gaze plots draw them: each fixation started by
    /// the replayed time, and ended less than <see cref="ScanpathVisualizerParameters.Fade"/> before it, as a softly filled disc
    /// with a thin outline lying on its surface, its area as its duration within bounds, numbered while not faded, on
    /// its object's surface as it is now; the saccades between them as thin lines from spot to spot, under the discs,
    /// following the objects too, fading from the earlier to the later; the older fading out smoothly, in one hue, the
    /// last one in an accent. Fixations on the same spot overlap, each drawn. Over whatever the viewport shows, the
    /// render or a heatmap, dimmed behind the render's geometry. A fixation on the sky is a disc 1 m from the eye with
    /// a dash along its gaze, without saccades to it: its spot is at infinity.
    /// </summary>
    public class Scanpath : Visualizer<ScanpathVisualizerParameters, ScanpathResult>
    {
        // A disc's angular radius, from the eye that fixated it, for a fixation of the reference duration: its area
        // grows as the duration, between the smallest and largest angles, for short ones to stay visible and long ones
        // not to cover the others.
        private const float ReferenceAngle = 0.75f;
        private const double ReferenceDuration = 0.25;
        private const float MinAngle = 0.5f;
        private const float MaxAngle = 2f;

        // Where a fixation on the sky is placed from its eye (see GazeFixation.PlaceIn), in metres.
        private const float SkyMarkerDistance = 1;
        private const float SkyDash = 0.1f;
        private const float DiscOpacity = 0.3f;
        private const float LastDiscOpacity = 0.45f;
        // Fainter, a fixation is drawn without its number: labels cannot fade, and would clutter.
        private const float LabelledOpacity = 0.2f;
        private const float SaccadeWidth = 1.75f;
        private const float HeadRayWidth = 1;

        // Discs float this far over their surface, in metres, not to sink into it.
        private const float Lift = 0.002f;

        // Saturated enough to read on light and dark surfaces: a calm blue, an amber accent.
        private static readonly Color Past = new(0.33f, 0.62f, 1f);
        private static readonly Color Last = new(1f, 0.7f, 0.22f);
        // Around the saccades, for them to stand out on surfaces of their hue.
        private static readonly Color Outline = new(0, 0, 0, 0.3f);

        public override string Title => "Scanpath";

        protected override void OnReplayUpdate(Frame frame)
        {
            var revealed = Data.Found.Select((fixation, index) => (fixation, index))
                .TakeWhile(entry => entry.fixation.Start <= frame.Time)
                .Where(entry => frame.Time - entry.fixation.End <= Parameters.Fade).ToList();
            (Vector3 Spot, Color Color)? previous = null;
            for (var i = 0; i < revealed.Count; i++)
            {
                var (fixation, index) = revealed[i];
                var isLast = i == revealed.Count - 1;
                var color = isLast ? Last : Past;
                // Eased: the older fade out slowly at first, then quickly.
                var age = Mathf.Clamp01((float)(frame.Time - fixation.End) / Parameters.Fade);
                color.a = isLast ? 1 : 1 - Mathf.SmoothStep(0, 1, age);
                if (fixation.PlaceIn(frame) is not { } placed)
                {
                    previous = null;
                    continue;
                }

                var sky = fixation.Target == FixationTarget.Sky;
                var (spot, normal) = placed;
                if (sky)
                    Draw.ScreenLine(new[] { spot, spot - normal * SkyDash }, color, SaccadeWidth, Outline * color.a);

                var fill = new Color(color.r, color.g, color.b, color.a * (isLast ? LastDiscOpacity : DiscOpacity));
                Draw.Disc(spot + normal * Lift, normal, RadiusOf(fixation), fill, color);
                if (color.a >= LabelledOpacity)
                    Draw.Label(spot, $"{index + 1}");
                if (previous is { } from && !sky)
                    Draw.ScreenLine(new[] { from.Spot, spot }, new[] { from.Color, color }, SaccadeWidth,
                        Outline * Mathf.Max(from.Color.a, color.a));
                if (Parameters.HeadRays)
                    Draw.ScreenLine(new[] { fixation.Eye, spot }, new Color(color.r, color.g, color.b, color.a / 2),
                        HeadRayWidth);

                previous = sky ? null : (spot, color);
            }

            if (!Parameters.ObjectSummaries)
                return;
            foreach (var on in ObjectFixations.Of(Data.Found, Data.TimeRange.Start)
                         .Where(on => on.First.Target == FixationTarget.Object))
            {
                if (frame.PoseOf(on.First.Object) is { } pose)
                    Draw.Label(pose.position, $"{frame.Find(on.First.Object)?.name}: {on.Count} fixations, " +
                                              $"{on.Total:0.##} s, first at {on.TimeToFirst:0.##} s");
            }
        }

        /// <summary>The radius of a fixation's disc, in metres: an angle from the eye that fixated it, at its distance
        /// or 1 m for the sky, the disc's area as its duration, between 0.5° and 2°.</summary>
        internal static float RadiusOf(GazeFixation fixation)
        {
            var angle = Mathf.Clamp(ReferenceAngle * Mathf.Sqrt((float)(fixation.Duration / ReferenceDuration)),
                MinAngle, MaxAngle);
            var distance = fixation.Target == FixationTarget.Sky ? SkyMarkerDistance : fixation.Distance;
            return distance * Mathf.Tan(angle * Mathf.Deg2Rad);
        }
    }
}
