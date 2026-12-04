using System;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public static class EyeGazePose
    {
        /// <summary>
        /// The world pose of a gaze sample, at the eye and looking along its +Z. Samples are in Unity's convention, in
        /// metres, as OpenXR eye gaze reports them: a bridge feeding another tracker must provide the same.
        /// </summary>
        /// <param name="camera">World pose of the XR camera.</param>
        /// <param name="trackingSpace">World pose of the XR camera's parent, which tracking space samples are relative
        /// to.</param>
        public static Pose ToWorld(Vector3 position, Quaternion rotation, EyeGazeCoordinateSystem coordinateSystem,
            Pose camera, Pose trackingSpace)
        {
            var gaze = new Pose(position, rotation);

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
            Transform xrCamera)
        {
            var parent = xrCamera.parent;
            var trackingSpace = parent == null ? Pose.identity : new Pose(parent.position, parent.rotation);
            return ToWorld(position, rotation, coordinateSystem, new Pose(xrCamera.position, xrCamera.rotation),
                trackingSpace);
        }
    }
}
