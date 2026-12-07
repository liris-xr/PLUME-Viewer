using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JetBrains.Annotations;
using PLUME.Sample.Common;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class TrajectorySegmentPoint
    {
        public ulong Time;
        public Vector3 Position;
        [CanBeNull] public Quaternion? Rotation;
        [CanBeNull] public Marker Marker;

        public TrajectorySegmentPoint(ulong time, Vector3 position, Quaternion? rotation, [CanBeNull] Marker marker)
        {
            Time = time;
            Position = position;
            Rotation = rotation;
            Marker = marker;
        }
    }

    public class TrajectoryAnalysisModuleResult : AnalysisModuleResult
    {
        public TrajectoryAnalysisModuleParameters GenerationParameters { get; }

        /// <summary>The points of each segment between teleportations, filled as the trajectory is generated, then
        /// simplified once it is.</summary>
        public List<List<TrajectorySegmentPoint>> Segments { get; } = new() { new List<TrajectorySegmentPoint>() };

        public TrajectoryAnalysisModuleResult()
        {
        }

        public TrajectoryAnalysisModuleResult(TrajectoryAnalysisModuleParameters generationParameters)
        {
            GenerationParameters = generationParameters;
        }

        /// <summary>How long the object was tracked, the length of its path within segments (teleportations between
        /// segments left out), its mean speed, and how many points and segments.</summary>
        public override ValueTable Table
        {
            get
            {
                var points = Segments.SelectMany(segment => segment).ToList();
                var duration = points.Count > 0
                    ? (points.Max(point => point.Time) - points.Min(point => point.Time)) / 1e9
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

        public override void Save(Stream outputStream)
        {
            throw new NotImplementedException();
        }

        public override void Load(Stream inputStream)
        {
            throw new NotImplementedException();
        }
    }
}