using System;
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

    /// <summary>The gaze fixations and smooth pursuits of a time range in the order they came, drawn by the
    /// <see cref="Scanpath"/>.</summary>
    public class ScanpathResult : AnalysisResult
    {
        /// <summary>One row per fixation or smooth pursuit, in time order: its kind, time, object and the saccade to
        /// it; a fixation's spot on it and dispersion, a pursuit's angular length and mean velocity.</summary>
        public readonly ValueTable Events;

        /// <summary>The fixations found, in time order.</summary>
        public readonly IReadOnlyList<GazeFixation> Found;

        /// <summary>The smooth pursuits found, in time order.</summary>
        public readonly IReadOnlyList<SmoothPursuit> Pursuits;

        public ScanpathResult(ValueTable events, IReadOnlyList<GazeFixation> found,
            IReadOnlyList<SmoothPursuit> pursuits = null)
        {
            Events = events;
            Found = found;
            Pursuits = pursuits ?? Array.Empty<SmoothPursuit>();
            InOrder = ScanpathAnalysis.InOrder(Found, Pursuits);
        }

        /// <summary>The fixations and smooth pursuits, one of each pair null, in time order.</summary>
        internal IReadOnlyList<(GazeFixation Fixation, SmoothPursuit Pursuit)> InOrder { get; }
    }

    /// <summary>
    /// The scanpath: the gaze fixations and smooth pursuits in the order they came, anchored to the objects looked at
    /// (see <see cref="GazeFixationDetector.DetectAsync"/>), as a table, drawn by the <see cref="Scanpath"/>
    /// visualizer.
    /// </summary>
    public class ScanpathAnalysis : Analysis<ScanpathParameters, ScanpathResult>
    {
        public override string Title => "Scanpath";

        protected override int Order => 4;

        public override async Task<ScanpathResult> Generate(ScanpathParameters parameters)
        {
            var (fixations, pursuits) = await GazeFixationDetector.DetectAsync(Record, parameters.Range,
                parameters.Gaze, parameters.Ignored, parameters.Fixations);
            return new ScanpathResult(TableOf(fixations, pursuits), fixations, pursuits);
        }

        protected override string EmptyWarning(ScanpathParameters parameters) =>
            "No gaze fixation nor smooth pursuit in this time range.";

        protected override void Describe(ScanpathResult result, ResultCard card)
        {
            card.AddRow("Fixations", $"{result.Found.Count}");
            card.AddRow("Mean duration",
                result.Found.Count > 0 ? $"{result.Found.Average(fixation => fixation.Duration):0.###} s" : "");
            card.AddRow("Smooth pursuits", $"{result.Pursuits.Count}");
        }

        /// <summary>The fixations and smooth pursuits, one of each pair null, by their start.</summary>
        internal static List<(GazeFixation Fixation, SmoothPursuit Pursuit)> InOrder(
            IReadOnlyList<GazeFixation> fixations, IReadOnlyList<SmoothPursuit> pursuits) =>
            fixations.Select(fixation => (Fixation: fixation, Pursuit: (SmoothPursuit)null))
                .Concat(pursuits.Select(pursuit => (Fixation: (GazeFixation)null, Pursuit: pursuit)))
                .OrderBy(entry => entry.Fixation?.Start ?? entry.Pursuit.Start).ToList();

        /// <summary>One row per fixation or smooth pursuit, numbered in time order: its kind, time, object, and the
        /// saccade to it from the one before, its amplitude the angle between their gazes; a fixation's spot in the
        /// object's frame and in the world, and its dispersion; a pursuit's angular length and mean velocity.</summary>
        internal static ValueTable TableOf(IReadOnlyList<GazeFixation> fixations,
            IReadOnlyList<SmoothPursuit> pursuits = null)
        {
            var events = InOrder(fixations, pursuits ?? Array.Empty<SmoothPursuit>());
            return new ValueTable(new[]
            {
                "#", "Kind", "Start (s)", "Duration (s)", "Object", "Object id", "Local X (m)", "Local Y (m)",
                "Local Z (m)", "World X (m)", "World Y (m)", "World Z (m)", "Saccade amplitude (°)", "Dispersion (°)",
                "Angular length (°)", "Mean velocity (°/s)"
            }, events.Select((entry, index) =>
            {
                float? amplitude = index == 0
                    ? null
                    : Vector3.Angle(GazeOf(events[index - 1], false), GazeOf(entry, true));
                if (entry.Pursuit is { } pursuit)
                    return (IReadOnlyList<object>)new object[]
                    {
                        index + 1, "Smooth pursuit", pursuit.Start, pursuit.Duration, pursuit.Name,
                        pursuit.Target == FixationTarget.Object ? pursuit.Object.ToString() : null, null, null, null,
                        null, null, null, amplitude, null, pursuit.AngularLength, pursuit.MeanVelocity
                    };

                var fixation = entry.Fixation;
                var world = fixation.WorldCentroid;
                var local = world.HasValue ? fixation.LocalCentroid : (Vector3?)null;
                return new object[]
                {
                    index + 1, "Fixation", fixation.Start, fixation.Duration, fixation.Name,
                    ObjectFixations.IdOf(fixation), local?.x, local?.y, local?.z, world?.x, world?.y, world?.z,
                    amplitude, fixation.Dispersion, null, null
                };
            }).ToList());
        }

        // A fixation's gaze, from its eye to its spot, for the sky its direction; a pursuit's at its start or its end.
        private static Vector3 GazeOf((GazeFixation Fixation, SmoothPursuit Pursuit) entry, bool start) =>
            entry.Pursuit is { } pursuit ? pursuit.Path[start ? 0 : pursuit.Path.Count - 1].Gaze
            : entry.Fixation.WorldCentroid is { } spot ? spot - entry.Fixation.Eye
            : entry.Fixation.LocalCentroid;
    }

    public class ScanpathVisualizerParameters : AnalysisParameters
    {
        [Unit("s")]
        [Tooltip("How long a fixation or smooth pursuit stays drawn after it ends, fading out: the scanpath of the " +
                 "last seconds only.")]
        public float Fade = 5;

        [Tooltip("On each object fixated, its fixation count, total fixation time and time to first fixation.")]
        public bool ObjectSummaries;

        [Tooltip("A ray from the eye, where it was, to each fixation.")]
        public bool HeadRays;
    }

    /// <summary>
    /// The order of the gaze fixations and smooth pursuits, revealed with the replay, as 2D gaze plots draw them: each
    /// started by the replayed time, and ended less than <see cref="ScanpathVisualizerParameters.Fade"/> before it,
    /// numbered while not faded. A fixation as a softly filled disc with a thin outline lying on its surface, its area
    /// as its duration within bounds, on its object's surface as it is now; a smooth pursuit as a thick line along the
    /// path of the gaze over the surfaces it moved on, as they are now; the saccades between them as thin lines from
    /// spot to spot, under the discs, following the objects too, fading from the earlier to the later; the older fading
    /// out smoothly, in one hue, the last one in an accent. Fixations on the same spot overlap, each drawn. Over
    /// whatever the viewport shows, the render or a heatmap, dimmed behind the render's geometry. A fixation on the sky
    /// is a disc 1 m from the eye with a dash along its gaze, a pursuit over the sky a line 1 m from the eye, without
    /// saccades to or from them: their spots are at infinity.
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
        // Twice a saccade's: the gaze dwelt along it.
        private const float PursuitWidth = 3.5f;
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
            var revealed = Data.InOrder.Select((entry, index) => (entry, index))
                .TakeWhile(entry => (entry.entry.Fixation?.Start ?? entry.entry.Pursuit.Start) <= frame.Time)
                .Where(entry => frame.Time - (entry.entry.Fixation?.End ?? entry.entry.Pursuit.End) <= Parameters.Fade)
                .ToList();
            (Vector3 Spot, Color Color)? previous = null;
            for (var i = 0; i < revealed.Count; i++)
            {
                var ((fixation, pursuit), index) = revealed[i];
                var isLast = i == revealed.Count - 1;
                var color = isLast ? Last : Past;
                // Eased: the older fade out slowly at first, then quickly.
                var age = Mathf.Clamp01((float)(frame.Time - (fixation?.End ?? pursuit.End)) / Parameters.Fade);
                color.a = isLast ? 1 : 1 - Mathf.SmoothStep(0, 1, age);
                if (pursuit != null)
                {
                    previous = DrawPursuit(frame, pursuit, index, color, previous);
                    continue;
                }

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

        // A smooth pursuit's path where its surfaces are, numbered at its start, after the saccade to it from the one
        // before; the end of its path, where the next saccade starts, unless over the sky or its object is gone.
        private (Vector3 Spot, Color Color)? DrawPursuit(Frame frame, SmoothPursuit pursuit, int index, Color color,
            (Vector3 Spot, Color Color)? previous)
        {
            var points = new Vector3[pursuit.Path.Count];
            for (var p = 0; p < points.Length; p++)
            {
                if (pursuit.Path[p].PlaceIn(frame) is not { } point)
                    return null;
                points[p] = point;
            }

            var sky = pursuit.Target == FixationTarget.Sky;
            if (previous is { } from && !sky)
                Draw.ScreenLine(new[] { from.Spot, points[0] }, new[] { from.Color, color }, SaccadeWidth,
                    Outline * Mathf.Max(from.Color.a, color.a));
            Draw.ScreenLine(points, color, PursuitWidth, Outline * color.a);
            if (color.a >= LabelledOpacity)
                Draw.Label(points[0], $"{index + 1}");
            return sky ? null : (points[^1], color);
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
