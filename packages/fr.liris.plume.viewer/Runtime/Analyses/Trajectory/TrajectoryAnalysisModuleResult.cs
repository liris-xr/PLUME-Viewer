using System;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using PLUME.Sample.Common;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class TrajectorySegmentPoint
    {
        /// <summary>In seconds from the record's start.</summary>
        public double Time;
        public Vector3 Position;
        [CanBeNull] public Quaternion? Rotation;
        [CanBeNull] public Marker Marker;

        public TrajectorySegmentPoint(double time, Vector3 position, Quaternion? rotation, [CanBeNull] Marker marker)
        {
            Time = time;
            Position = position;
            Rotation = rotation;
            Marker = marker;
        }
    }

    public class TrajectoryAnalysisModuleResult : AnalysisModuleResult, IShownInViewports
    {
        public TrajectoryAnalysisModuleParameters GenerationParameters { get; } = new();

        /// <summary>The points of each segment between teleportations, filled as the trajectory is generated, then
        /// simplified once it is.</summary>
        public List<List<TrajectorySegmentPoint>> Segments { get; } = new() { new List<TrajectorySegmentPoint>() };

        public override bool IsEmpty => Segments.All(segment => segment.Count == 0);

        public TrajectoryAnalysisModuleResult()
        {
        }

        public TrajectoryAnalysisModuleResult(TrajectoryAnalysisModuleParameters generationParameters)
        {
            GenerationParameters = generationParameters;
        }

        public IViewportViewInstance Show(ViewportSlots slots, string savedState) =>
            new TrajectoryViewInstance(this, slots, savedState);

        /// <summary>How long the object was tracked, the length of its path within segments (teleportations between
        /// segments left out), its mean speed, and how many points and segments.</summary>
        public override ValueTable TableOf(Func<Guid, string> nameOf)
        {
            var points = Segments.SelectMany(segment => segment).ToList();
            var duration = points.Count > 0
                ? points.Max(point => point.Time) - points.Min(point => point.Time)
                : 0;
            var length = Segments.Sum(segment => Enumerable.Range(1, Math.Max(0, segment.Count - 1))
                .Sum(i => (double)Vector3.Distance(segment[i - 1].Position, segment[i].Position)));
            return ValueTable.Quantities(
                ("Duration", duration, "s"),
                ("Length", length, "m"),
                ("Mean speed", duration > 0 ? length / duration : 0, "m/s"),
                ("Points", points.Count, ""),
                ("Segments", Segments.Count(segment => segment.Count > 0), ""));
        }
    }
}