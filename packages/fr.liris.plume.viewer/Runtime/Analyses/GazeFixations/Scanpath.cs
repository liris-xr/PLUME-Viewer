using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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

        /// <summary>The noise of the gaze, which the detection adapted to; null when not measured.</summary>
        public readonly GazeNoise Noise;

        /// <summary>The dispersion the fixations were held within, in degrees (see
        /// <see cref="GazeNoise.DispersionLimit"/>).</summary>
        public readonly float DispersionLimit;

        public ScanpathResult(ValueTable events, IReadOnlyList<GazeFixation> found,
            IReadOnlyList<SmoothPursuit> pursuits = null, GazeNoise noise = null, float dispersionLimit = 0)
        {
            Events = events;
            Found = found;
            Pursuits = pursuits ?? Array.Empty<SmoothPursuit>();
            Noise = noise;
            DispersionLimit = dispersionLimit;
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
            var (fixations, pursuits, noise) = await GazeFixationDetector.DetectAsync(Record, parameters.Range,
                parameters.Gaze, parameters.Ignored, parameters.Fixations);
            var dispersion = parameters.Fixations.Dispersion;
            var result = new ScanpathResult(TableOf(fixations, pursuits), fixations, pursuits, noise,
                noise.DispersionLimit(dispersion));
            if (noise.Warning(dispersion) is { } warning)
                result.Warn(warning);
            return result;
        }

        protected override string EmptyWarning(ScanpathParameters parameters) =>
            "No gaze fixation nor smooth pursuit in this time range.";

        protected override void Describe(ScanpathResult result, ResultCard card)
        {
            card.AddRow("Fixations", $"{result.Found.Count}");
            card.AddRow("Mean duration",
                result.Found.Count > 0 ? $"{result.Found.Average(fixation => fixation.Duration):0.###} s" : "");
            card.AddRow("Smooth pursuits", $"{result.Pursuits.Count}");
            if (result.Noise is not { } noise)
                return;
            card.AddRow("Gaze precision", $"{noise.Precision:0.00}°, dispersion limit {result.DispersionLimit:0.0#}°");
            card.AddRow("Saccade threshold", $"{noise.SaccadeVelocity:0}°/s");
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
                var local = world.HasValue ? fixation.Spot.Local : (Vector3?)null;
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
            : entry.Fixation.Spot.Local;
    }

    /// <summary>Which fixations and smooth pursuits a scanpath draws, as gaze replays offer.</summary>
    public enum ScanpathTrail
    {
        /// <summary>Those ended less than the trail's length before the replayed time.</summary>
        Recent,
        /// <summary>All those started by the replayed time.</summary>
        UpToNow,
        /// <summary>All of them, whatever the replayed time: a static gaze plot.</summary>
        Whole,
    }

    public class ScanpathVisualizerParameters : AnalysisParameters
    {
        [Tooltip("Which fixations and smooth pursuits are drawn. Recent: those of the last seconds. Up to now: all " +
                 "those so far. Whole: all of the record's, whatever the time, as a static gaze plot.")]
        public ScanpathTrail Trail = ScanpathTrail.Recent;

        [Unit("s")]
        [Tooltip("How long a fixation or smooth pursuit stays drawn after it ends.")]
        [RelevantIf(nameof(IsRecent))]
        public float TrailLength = 5;

        [Tooltip("The older fade out, the trail's oldest faintest: the order reads at a glance. Faded ones lose " +
                 "their number.")]
        [RelevantIf(nameof(FollowsTime))]
        public bool Fade = true;

        [Tooltip("Fixations around the same spot of one object drawn as one disc, its area their total duration, " +
                 "numbered with all of theirs: a spot looked at again and again reads as one. Hover its number to " +
                 "list them.")]
        public bool GroupFixations = true;

        [Unit("°")]
        [Tooltip("How close the spots of fixations grouped are: their distance on the object, seen from the eye " +
                 "that first fixated there.")]
        [RelevantIf(nameof(GroupFixations))]
        public float GroupRadius = 1;

        [Tooltip("On each object fixated, its fixation count, total fixation time and time to first fixation.")]
        public bool ObjectSummaries;

        [Tooltip("A ray from the eye, where it was, to each fixation.")]
        public bool HeadRays;

        private bool IsRecent => Trail == ScanpathTrail.Recent;

        private bool FollowsTime => Trail != ScanpathTrail.Whole;
    }

    /// <summary>
    /// The order of the gaze fixations and smooth pursuits, revealed with the replay, as 2D gaze plots draw them: each
    /// started by the replayed time, and ended less than the trail's length before it, or as the
    /// <see cref="ScanpathVisualizerParameters.Trail"/> says, numbered while not faded. A fixation as a softly filled disc with a thin outline lying on its surface, its area
    /// as its duration within bounds, on its object's surface as it is now; a smooth pursuit as a thick line along the
    /// path of the gaze over the surfaces it moved on, as they are now; the saccades between them as thin lines from
    /// spot to spot, under the discs, following the objects too, fading from the earlier to the later; the older fading
    /// out smoothly, in one hue, the last one in an accent. Fixations around the same spot of one object (see
    /// <see cref="GroupsOf"/>) shown together are one disc at their spots' mean by duration, its area their total
    /// duration, numbered with all of theirs (see <see cref="RangeList"/>), listed when its number is hovered; the
    /// saccades between them, of no length, are not drawn. Over whatever the viewport shows, the render or a heatmap,
    /// dimmed behind the render's geometry. A fixation on the sky is a disc 1 m from the eye with a dash along its
    /// gaze, a pursuit over the sky a line 1 m from the eye, without saccades to or from them: their spots are at
    /// infinity.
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

        // Where a spot on the sky, at infinity, is drawn from its eye (see Drawn), in metres.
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

        // The fixations of a group shown, summed up for its disc; reset by the first update that touches it.
        private struct Group
        {
            public int Update;
            // The first and last shown, by index, and how many of them were placed.
            public int First;
            public int Last;
            public int Placed;
            // Their total duration; their spots' mean, and their normals' and distances from the eye, by duration.
            public double Duration;
            public Vector3 Spot;
            public Vector3 Normal;
            public float Distance;
            // The label and details last made, of the first and last shown then.
            public int LabelFirst;
            public int LabelLast;
            public string Label;
            public string Details;
        }

        // Made for the grouping radius, negative for none, then reused by every update: an update allocates nothing
        // but a group's label once the fixations it shows change.
        private float _groupedBy = float.NaN;
        private int[] _groupOf;
        private int[] _nextInGroup;
        private Group[] _groups;
        private string[] _numbers;
        private int _update;
        private readonly List<int> _shown = new();
        private readonly List<Vector3> _line = new();
        private readonly List<Color> _lineColors = new();
        private readonly List<Vector3> _path = new();
        private readonly List<int> _labelNumbers = new();

        public override string Title => "Scanpath";

        protected override void OnReplayUpdate(Frame frame)
        {
            Regroup();
            _update++;
            _shown.Clear();
            var inOrder = Data.InOrder;
            var trail = Parameters.Trail;
            for (var i = 0; i < inOrder.Count; i++)
            {
                var (fixation, pursuit) = inOrder[i];
                if (trail != ScanpathTrail.Whole && (fixation?.Start ?? pursuit.Start) > frame.Time)
                    break;
                if (trail == ScanpathTrail.Recent &&
                    frame.Time - (fixation?.End ?? pursuit.End) > Parameters.TrailLength)
                    continue;

                _shown.Add(i);
                if (fixation != null)
                    AddTo(ref _groups[_groupOf[i]], i, fixation, frame);
            }

            // Over the trail's length, or since the record's start: the oldest shown faintest.
            var fadeOver = !Parameters.Fade || trail == ScanpathTrail.Whole ? 0
                : trail == ScanpathTrail.Recent ? Parameters.TrailLength : frame.Time;
            (Vector3 Spot, Color Color, int Group)? previous = null;
            for (var s = 0; s < _shown.Count; s++)
            {
                var index = _shown[s];
                var (fixation, pursuit) = inOrder[index];
                var isLast = s == _shown.Count - 1;
                var color = isLast ? Last : Past;
                // Eased: the older fade out slowly at first, then quickly.
                var age = fadeOver > 0
                    ? Mathf.Clamp01((float)((frame.Time - (fixation?.End ?? pursuit.End)) / fadeOver))
                    : 0;
                color.a = isLast ? 1 : 1 - Mathf.SmoothStep(0, 1, age);
                if (pursuit != null)
                {
                    previous = DrawPursuit(frame, pursuit, index, color, previous);
                    continue;
                }

                var groupIndex = _groupOf[index];
                ref var group = ref _groups[groupIndex];
                if (group.Placed == 0)
                {
                    previous = null;
                    continue;
                }

                var sky = fixation.Target == FixationTarget.Sky;
                var spot = group.Spot;
                var normal = group.Placed > 1 ? group.Normal.normalized : group.Normal;
                if (sky)
                    DrawLine(spot, spot - normal * SkyDash, color, color, SaccadeWidth, Outline * color.a);

                // Once, at its last shown, the most recent: the last label added is the last fixation's.
                if (index == group.Last)
                {
                    var fill = new Color(color.r, color.g, color.b,
                        color.a * (isLast ? LastDiscOpacity : DiscOpacity));
                    Draw.Disc(spot + normal * Lift, normal, RadiusOf(group.Duration, group.Distance), fill, color);
                    if (color.a >= LabelledOpacity && group.First == group.Last)
                    {
                        Draw.Label(spot, _numbers[index]);
                    }
                    else if (color.a >= LabelledOpacity)
                    {
                        Relabel(ref group);
                        Draw.Label(spot, group.Label, group.Details);
                    }
                }

                if (previous is { } from && !sky && from.Group != groupIndex)
                    DrawLine(from.Spot, spot, from.Color, color, SaccadeWidth,
                        Outline * Mathf.Max(from.Color.a, color.a));
                if (Parameters.HeadRays)
                {
                    var ray = new Color(color.r, color.g, color.b, color.a / 2);
                    DrawLine(fixation.Eye, spot, ray, ray, HeadRayWidth, default);
                }

                previous = sky ? null : (spot, color, groupIndex);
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

        // The groups of the radius asked, made again once it changed.
        private void Regroup()
        {
            var radius = Parameters.GroupFixations ? Parameters.GroupRadius : -1;
            if (_groupOf != null && radius.Equals(_groupedBy))
                return;

            var inOrder = Data.InOrder;
            _groupedBy = radius;
            _groupOf = radius > 0 ? GroupsOf(inOrder, radius) : Enumerable.Range(0, inOrder.Count).ToArray();
            // Each fixation's next of its group, -1 for the last.
            _nextInGroup = new int[inOrder.Count];
            Array.Fill(_nextInGroup, -1);
            var lastOf = new int[inOrder.Count];
            Array.Fill(lastOf, -1);
            for (var i = 0; i < inOrder.Count; i++)
            {
                if (lastOf[_groupOf[i]] >= 0)
                    _nextInGroup[lastOf[_groupOf[i]]] = i;
                lastOf[_groupOf[i]] = i;
            }

            _groups = new Group[inOrder.Count];
            _numbers ??= Enumerable.Range(1, inOrder.Count).Select(number => $"{number}").ToArray();
        }

        // Adds a fixation shown to its group, where its spot is in the frame unless its object is gone.
        private void AddTo(ref Group group, int index, GazeFixation fixation, Frame frame)
        {
            if (group.Update != _update)
                group = new Group
                {
                    Update = _update, First = index, LabelFirst = group.LabelFirst, LabelLast = group.LabelLast,
                    Label = group.Label, Details = group.Details
                };
            group.Last = index;
            if (Drawn(fixation.Spot, fixation.Eye, frame) is not { } placed)
                return;

            // Running means by duration: a fixation alone at its spot exactly.
            group.Placed++;
            var duration = Math.Max(fixation.Duration, 1e-6);
            group.Duration += duration;
            var share = (float)(duration / group.Duration);
            group.Spot += (placed.Position - group.Spot) * share;
            group.Normal += (placed.Normal - group.Normal) * share;
            var distance = fixation.Target == FixationTarget.Sky ? SkyMarkerDistance : fixation.Distance;
            group.Distance += (distance - group.Distance) * share;
        }

        // Its numbers shown as a list, and each with its start and duration, made again once they changed.
        private void Relabel(ref Group group)
        {
            if (group.Label != null && group.LabelFirst == group.First && group.LabelLast == group.Last)
                return;

            _labelNumbers.Clear();
            var details = new StringBuilder();
            var total = 0d;
            for (var i = group.First; i >= 0 && i <= group.Last; i = _nextInGroup[i])
            {
                var fixation = Data.InOrder[i].Fixation;
                _labelNumbers.Add(i + 1);
                total += fixation.Duration;
                details.Append($"\n#{i + 1} at {fixation.Start:0.00} s for {fixation.Duration:0.00} s");
            }

            group.Label = RangeList(_labelNumbers);
            group.Details = $"{_labelNumbers.Count} fixations, {total:0.00} s in all{details}";
            (group.LabelFirst, group.LabelLast) = (group.First, group.Last);
        }

        // Where a spot seen from an eye is drawn in a frame: on the sky, SkyMarkerDistance from the eye along its
        // direction; null while its object is gone.
        private static (Vector3 Position, Vector3 Normal)? Drawn(AnchoredSpot spot, Vector3 eye, Frame frame)
        {
            if (spot.PlaceIn(frame) is not { } placed)
                return null;
            return spot.Target == FixationTarget.Sky
                ? (eye + placed.Position * SkyMarkerDistance, placed.Normal)
                : placed;
        }

        // A screen line between two points, through lists reused: the drawing copies them.
        private void DrawLine(Vector3 from, Vector3 to, Color fromColor, Color toColor, float pixels, Color outline)
        {
            _line.Clear();
            _line.Add(from);
            _line.Add(to);
            _lineColors.Clear();
            _lineColors.Add(fromColor);
            _lineColors.Add(toColor);
            Draw.ScreenLine(_line, _lineColors, pixels, outline);
        }

        // A smooth pursuit's path where its surfaces are, numbered at its start, after the saccade to it from the one
        // before; the end of its path, where the next saccade starts, unless over the sky or its object is gone.
        private (Vector3 Spot, Color Color, int Group)? DrawPursuit(Frame frame, SmoothPursuit pursuit, int index,
            Color color, (Vector3 Spot, Color Color, int Group)? previous)
        {
            _path.Clear();
            for (var p = 0; p < pursuit.Path.Count; p++)
            {
                var point = pursuit.Path[p];
                if (Drawn(point.Spot, point.Eye, frame) is not { } placed)
                    return null;
                _path.Add(placed.Position);
            }

            var start = _path[0];
            var end = _path[_path.Count - 1];
            var sky = pursuit.Target == FixationTarget.Sky;
            if (previous is { } from && !sky)
                DrawLine(from.Spot, start, from.Color, color, SaccadeWidth, Outline * Mathf.Max(from.Color.a, color.a));
            Draw.ScreenLine(_path, color, PursuitWidth, Outline * color.a);
            if (color.a >= LabelledOpacity)
                Draw.Label(start, _numbers[index]);
            return sky ? null : (end, color, -1);
        }

        /// <summary>
        /// Of each fixation or smooth pursuit, in time order, the index of the first of its group: the fixations on one
        /// object, or on unidentified geometry, whose spots are within <paramref name="radius"/> degrees of the first's
        /// as its eye saw it, measured in the object's frame, where the same spot of a moving object stays. Each joins
        /// the group whose first is nearest, or starts its own: groups do not chain along a path. Each smooth pursuit
        /// and fixation on the sky is alone.
        /// </summary>
        internal static int[] GroupsOf(IReadOnlyList<(GazeFixation Fixation, SmoothPursuit Pursuit)> events,
            float radius)
        {
            var groupOf = new int[events.Count];
            var firsts = new List<int>();
            var tan = Mathf.Tan(radius * Mathf.Deg2Rad);
            for (var i = 0; i < events.Count; i++)
            {
                groupOf[i] = i;
                if (events[i].Fixation is not { } fixation || fixation.Target == FixationTarget.Sky)
                    continue;

                // In radii: within it at 1 or less.
                var nearest = 1f;
                foreach (var first in firsts)
                {
                    var seed = events[first].Fixation;
                    if (seed.Target != fixation.Target || seed.Object != fixation.Object)
                        continue;

                    var apart = Vector3.Distance(seed.Spot.Local, fixation.Spot.Local) / (seed.Distance * tan);
                    if (apart <= nearest)
                        (groupOf[i], nearest) = (first, apart);
                }

                if (groupOf[i] == i)
                    firsts.Add(i);
            }

            return groupOf;
        }

        /// <summary>Numbers in increasing order as a short list, the runs of consecutive ones as ranges, e.g.
        /// "12, 30–33".</summary>
        internal static string RangeList(IReadOnlyList<int> numbers)
        {
            var text = new StringBuilder();
            for (var i = 0; i < numbers.Count; i++)
            {
                var start = i;
                while (i + 1 < numbers.Count && numbers[i + 1] == numbers[i] + 1)
                    i++;
                if (text.Length > 0)
                    text.Append(", ");
                text.Append(numbers[start]);
                if (i > start)
                    text.Append('–').Append(numbers[i]);
            }

            return text.ToString();
        }

        /// <summary>The radius of a fixation's disc, in metres: an angle from the eye that fixated it, at its distance
        /// or 1 m for the sky, the disc's area as its duration, between 0.5° and 2°.</summary>
        internal static float RadiusOf(GazeFixation fixation) => RadiusOf(fixation.Duration,
            fixation.Target == FixationTarget.Sky ? SkyMarkerDistance : fixation.Distance);

        // Of a group's disc too: its area their total duration, at their mean distance.
        private static float RadiusOf(double duration, float distance)
        {
            var angle = Mathf.Clamp(ReferenceAngle * Mathf.Sqrt((float)(duration / ReferenceDuration)), MinAngle,
                MaxAngle);
            return distance * Mathf.Tan(angle * Mathf.Deg2Rad);
        }
    }
}
