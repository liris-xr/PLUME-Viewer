using JetBrains.Annotations;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;

namespace PLUME.Viewer.Analyses.Trajectory
{
    // A point as the trajectory is generated, before it is simplified into its path.
    internal class TrajectorySegmentPoint
    {
        /// <summary>In seconds from the record's start.</summary>
        public double Time;
        public Vector3 Position;
        [CanBeNull] public Quaternion? Rotation;
        // The label of the marker at it, or null.
        [CanBeNull] public string Marker;

        public TrajectorySegmentPoint(double time, Vector3 position, Quaternion? rotation, [CanBeNull] string marker)
        {
            Time = time;
            Position = position;
            Rotation = rotation;
            Marker = marker;
        }
    }

    /// <summary>Where an object went: its path, in segments between teleportations, its markers labelled.</summary>
    public class TrajectoryResult : AnalysisResult
    {
        public readonly PathOverTime Trajectory;

        public TrajectoryResult(PathOverTime trajectory) => Trajectory = trajectory;
    }
}
