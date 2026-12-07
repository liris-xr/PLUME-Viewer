using System;
using System.Collections.Generic;
using System.IO;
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