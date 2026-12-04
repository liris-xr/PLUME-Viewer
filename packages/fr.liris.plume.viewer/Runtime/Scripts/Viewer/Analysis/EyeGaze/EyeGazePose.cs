using System;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>The axes and units in which an eye tracker reports the gaze pose.</summary>
    public enum EyeGazeDataConvention
    {
        /// <summary>Unity's axes, in metres, looking along the rotation's +Z.</summary>
        Unity,

        /// <summary>
        /// SRanipal's raw gaze_origin_mm and gaze_direction_normalized, the direction stored as
        /// Quaternion.LookRotation(direction): Unity's axes with X mirrored, in millimetres.
        /// </summary>
        [InspectorName("SRanipal (raw)")] SRanipalRaw
    }

    public static class EyeGazePose
    {
        /// <summary>
        /// The world pose of a gaze sample, at the eye and looking along its +Z.
        /// </summary>
        /// <param name="camera">World pose of the XR camera.</param>
        /// <param name="trackingSpace">World pose of the XR camera's parent, which tracking space samples are relative
        /// to.</param>
        public static Pose ToWorld(Vector3 position, Quaternion rotation, EyeGazeCoordinateSystem coordinateSystem,
            EyeGazeDataConvention convention, Pose camera, Pose trackingSpace)
        {
            var gaze = convention switch
            {
                EyeGazeDataConvention.Unity => new Pose(position, rotation),
                // Mirroring X maps the rotation (x, y, z, w) to (x, -y, -z, w).
                EyeGazeDataConvention.SRanipalRaw => new Pose(
                    new Vector3(-position.x, position.y, position.z) / 1000f,
                    new Quaternion(rotation.x, -rotation.y, -rotation.z, rotation.w)),
                _ => throw new ArgumentOutOfRangeException(nameof(convention), convention, null)
            };

            return coordinateSystem switch
            {
                // World samples have always been read as tracking space ones.
                EyeGazeCoordinateSystem.TrackingSpace or EyeGazeCoordinateSystem.World =>
                    gaze.GetTransformedBy(trackingSpace),
                EyeGazeCoordinateSystem.Camera => gaze.GetTransformedBy(camera),
                _ => throw new ArgumentOutOfRangeException(nameof(coordinateSystem), coordinateSystem, null)
            };
        }

        /// <summary>
        /// The world pose of a gaze sample of <paramref name="xrCamera"/>, whose tracking space is its parent's, or the
        /// world without parent.
        /// </summary>
        public static Pose ToWorld(Vector3 position, Quaternion rotation, EyeGazeCoordinateSystem coordinateSystem,
            EyeGazeDataConvention convention, Transform xrCamera)
        {
            var parent = xrCamera.parent;
            var trackingSpace = parent == null ? Pose.identity : new Pose(parent.position, parent.rotation);
            return ToWorld(position, rotation, coordinateSystem, convention,
                new Pose(xrCamera.position, xrCamera.rotation), trackingSpace);
        }
    }
}
