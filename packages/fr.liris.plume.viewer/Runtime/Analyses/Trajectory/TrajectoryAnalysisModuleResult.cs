using JetBrains.Annotations;
using PLUME.Sample.Common;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;

namespace PLUME.Viewer.Analysis.Trajectory
{
    // A point as the trajectory is generated, before it is simplified into its path.
    internal class TrajectorySegmentPoint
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

    /// <summary>Where an object went: its path, in segments between teleportations, its markers labelled.</summary>
    public class TrajectoryAnalysisModuleResult : AnalysisResult
    {
        public readonly PathOverTime Trajectory;

        public TrajectoryAnalysisModuleResult(PathOverTime trajectory) => Trajectory = trajectory;
    }
}
