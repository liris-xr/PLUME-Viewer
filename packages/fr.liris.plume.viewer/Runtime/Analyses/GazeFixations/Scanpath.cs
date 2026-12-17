using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    public class ScanpathParameters : AnalysisParameters
    {
        [Unit("s")]
        [Tooltip("How long after it ends a fixation fades to its faintest.")]
        public float Fade = 10;

        [Tooltip("On each object fixated, its fixation count, total fixation time and time to first fixation.")]
        public bool ObjectSummaries;

        [Tooltip("A ray from the eye, where it was, to each fixation.")]
        public bool HeadRays;
    }

    /// <summary>
    /// The order of the gaze fixations, revealed with the replay: each fixation started by the replayed time as a ring
    /// lying on its surface, as wide as its area, numbered, on its object's surface as it is now; the saccades between
    /// them as lines; older fixations fading, the last one highlighted. Drawn over whatever the viewport shows, the
    /// render or a heatmap, not hidden by geometry. A fixation on the sky is a small ring 1 m from the eye with a dash
    /// along its gaze, without saccades to it: its spot is at infinity.
    /// </summary>
    public class Scanpath : Visualizer<ScanpathParameters, GazeFixationsResult>
    {
        private const int DiscSegments = 32;
        private const float SkyMarkerRadius = 0.025f;
        private const float SkyDash = 0.1f;
        private const float FaintestAlpha = 0.4f;

        // Rings float this far over their surface, in metres, not to sink into it.
        private const float Lift = 0.002f;

        private static readonly Color Past = Color.white;
        private static readonly Color Last = Color.yellow;

        private Mesh _lines;
        private Material _lineMaterial;

        public override string Title => "Scanpath";

        protected override void OnStart()
        {
            _lines = new Mesh { name = "PLUME scanpath", hideFlags = HideFlags.HideAndDontSave };
            _lineMaterial = Resources.Load<Material>("Materials/TrajectoryLine");
        }

        protected override void OnStop()
        {
            Object.DestroyImmediate(_lines);
            _lines = null;
        }

        protected override void OnReplayUpdate(Frame frame)
        {
            var started = Data.Found.TakeWhile(fixation => fixation.Start <= frame.Time).ToList();
            var marks = new List<Mark>();
            for (var i = 0; i < started.Count; i++)
            {
                var fixation = started[i];
                var isLast = i == started.Count - 1;
                var color = isLast ? Last : Past;
                color.a = isLast
                    ? 1
                    : Mathf.Lerp(1, FaintestAlpha, (float)(frame.Time - fixation.End) / Parameters.Fade);
                if (fixation.PlaceIn(frame) is not { } placed)
                    continue;

                var sky = fixation.Target == FixationTarget.Sky;
                marks.Add(new Mark(placed.Spot, placed.Normal, sky ? SkyMarkerRadius : fixation.Radius, sky,
                    fixation.Eye, color));
                Draw.Label(placed.Spot, $"{i + 1}");
            }

            var (points, colors) = Segments(marks, Parameters.HeadRays);
            if (points.Count > 0 && _lineMaterial != null)
            {
                _lines.Clear();
                _lines.SetVertices(points);
                _lines.SetColors(colors);
                _lines.SetIndices(Enumerable.Range(0, points.Count).ToArray(), MeshTopology.Lines, 0);
                Draw.Mesh(_lines, Matrix4x4.identity, _lineMaterial);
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

        /// <summary>A fixation placed in the replayed frame, as the scanpath draws it.</summary>
        internal readonly struct Mark
        {
            public readonly Vector3 Spot;
            public readonly Vector3 Normal;
            public readonly float Radius;
            public readonly bool Sky;
            public readonly Vector3 Eye;
            public readonly Color Color;

            public Mark(Vector3 spot, Vector3 normal, float radius, bool sky, Vector3 eye, Color color)
            {
                Spot = spot;
                Normal = normal;
                Radius = radius;
                Sky = sky;
                Eye = eye;
                Color = color;
            }
        }

        /// <summary>
        /// The segments of the scanpath, as pairs of points with their colors: a ring around each spot, facing its
        /// normal; a saccade from each spot to the next, none to or from the sky, whose spot stands for one at
        /// infinity; a dash along the gaze from a spot on the sky; and with <paramref name="headRays"/>, a ray from the
        /// eye to each spot, at half its opacity.
        /// </summary>
        internal static (List<Vector3> Points, List<Color> Colors) Segments(IReadOnlyList<Mark> marks, bool headRays)
        {
            var points = new List<Vector3>();
            var colors = new List<Color>();
            void Add(Vector3 from, Color fromColor, Vector3 to, Color toColor)
            {
                points.Add(from);
                points.Add(to);
                colors.Add(fromColor);
                colors.Add(toColor);
            }

            for (var i = 0; i < marks.Count; i++)
            {
                var mark = marks[i];
                var ring = Disc(mark.Spot + mark.Normal * Lift, mark.Normal, mark.Radius);
                for (var j = 1; j < ring.Length; j++)
                    Add(ring[j - 1], mark.Color, ring[j], mark.Color);
                if (mark.Sky)
                    Add(mark.Spot, mark.Color, mark.Spot - mark.Normal * SkyDash, mark.Color);
                if (i > 0 && !mark.Sky && !marks[i - 1].Sky)
                    Add(marks[i - 1].Spot, marks[i - 1].Color, mark.Spot, mark.Color);
                if (headRays)
                {
                    var ray = new Color(mark.Color.r, mark.Color.g, mark.Color.b, mark.Color.a / 2);
                    Add(mark.Eye, ray, mark.Spot, ray);
                }
            }

            return (points, colors);
        }

        // A closed circle in the plane facing the normal.
        private static Vector3[] Disc(Vector3 center, Vector3 normal, float radius)
        {
            var rotation = Quaternion.LookRotation(normal);
            return Enumerable.Range(0, DiscSegments + 1).Select(i =>
            {
                var angle = 2 * Mathf.PI * i / DiscSegments;
                return center + rotation * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0) * radius;
            }).ToArray();
        }
    }
}
