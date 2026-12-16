using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>A point of a <see cref="PathOverTime"/>.</summary>
    public readonly struct PathPoint
    {
        /// <summary>In seconds from the record's start.</summary>
        public double Time { get; }

        public Vector3 Position { get; }

        /// <summary>Its rotation, drawn as axes, or null for none.</summary>
        public Quaternion? Rotation { get; }

        /// <summary>Drawn at the point, e.g. a marker's, or null for none.</summary>
        public string Label { get; }

        public PathPoint(double time, Vector3 position, Quaternion? rotation = null, string label = null)
        {
            Time = time;
            Position = position;
            Rotation = rotation;
            Label = label;
        }
    }

    /// <summary>
    /// Positions over time, e.g. where an object went: points in time order, in segments broken at its jumps, e.g.
    /// teleportations. The viewports draw it as lines colored by time (see <see cref="PathViewInstance"/>), its card
    /// tells its duration, length and mean speed, and it is exported as CSV, one row per point.
    /// </summary>
    public sealed class PathOverTime : DataSet
    {
        private readonly List<List<PathPoint>> _segments = new() { new List<PathPoint>() };

        /// <param name="drawJumps">Whether the jumps between its segments are drawn, dotted.</param>
        public PathOverTime(bool drawJumps = true) => DrawJumps = drawJumps;

        /// <summary>Whether the jumps between its segments are drawn, dotted.</summary>
        public bool DrawJumps { get; }

        /// <summary>Its points, in segments between its jumps; the last one empty after a <see cref="Break"/>.
        /// </summary>
        public IReadOnlyList<IReadOnlyList<PathPoint>> Segments => _segments;

        public override bool IsEmpty => _segments.All(segment => segment.Count == 0);

        /// <summary>Adds a point at the end of its last segment.</summary>
        public void Add(PathPoint point)
        {
            _segments[^1].Add(point);
            NotifyValuesAdded();
        }

        /// <summary>Starts a new segment, e.g. at a teleportation: the next point is a jump from the last.</summary>
        public void Break()
        {
            if (_segments[^1].Count > 0)
                _segments.Add(new List<PathPoint>());
        }

        /// <summary>How long it was tracked, its length within segments (its jumps left out), its mean speed, and
        /// how many points and segments.</summary>
        internal override ValueTable TableOf(Func<Guid, string> nameOf)
        {
            var points = _segments.SelectMany(segment => segment).ToList();
            var duration = points.Count > 0
                ? points.Max(point => point.Time) - points.Min(point => point.Time)
                : 0;
            var length = _segments.Sum(segment => Enumerable.Range(1, Math.Max(0, segment.Count - 1))
                .Sum(i => (double)Vector3.Distance(segment[i - 1].Position, segment[i].Position)));
            return ValueTable.Quantities(
                ("Duration", duration, "s"),
                ("Length", length, "m"),
                ("Mean speed", duration > 0 ? length / duration : 0, "m/s"),
                ("Points", points.Count, ""),
                ("Segments", _segments.Count(segment => segment.Count > 0), ""));
        }

        /// <summary>Its points, one row each: time, segment, position, then rotation if any point has one, and label.
        /// </summary>
        internal ValueTable Points()
        {
            var rotations = _segments.Any(segment => segment.Any(point => point.Rotation.HasValue));
            var columns = new List<string> { "Time (s)", "Segment", "X", "Y", "Z" };
            if (rotations)
                columns.AddRange(new[] { "Rotation X", "Rotation Y", "Rotation Z", "Rotation W" });
            columns.Add("Label");

            var rows = new List<IReadOnlyList<object>>();
            for (var i = 0; i < _segments.Count; i++)
            {
                foreach (var point in _segments[i])
                {
                    var row = new List<object>
                        { point.Time, i, point.Position.x, point.Position.y, point.Position.z };
                    if (rotations)
                    {
                        var rotation = point.Rotation;
                        row.AddRange(new object[]
                            { rotation?.x, rotation?.y, rotation?.z, rotation?.w });
                    }

                    row.Add(point.Label);
                    rows.Add(row);
                }
            }

            return new ValueTable(columns, rows);
        }

        internal override IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<Guid, string> nameOf)
        {
            yield return (".csv", path => File.WriteAllText(path, Points().ToCsv()));
        }

        internal override IViewportViewInstance Show(AnalysisResult result, ViewportSlots slots, string savedState,
            string kind) => new PathViewInstance(this, slots, savedState);
    }
}
