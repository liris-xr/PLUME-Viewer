using NUnit.Framework;
using PLUME.Viewer.Analysis.EyeGaze;
using UnityEngine;

namespace PLUME.Tests
{
    public class EyeGazePoseTests
    {
        private static readonly Pose Camera = new(new Vector3(1, 1.6f, -2), Quaternion.Euler(10, 40, 5));
        private static readonly Pose TrackingSpace = new(new Vector3(0.5f, 0.1f, 3), Quaternion.Euler(0, -70, 0));

        private static Pose ToWorld(Vector3 position, Quaternion rotation, EyeGazeCoordinateSystem coordinateSystem)
        {
            return EyeGazePose.ToWorld(position, rotation, coordinateSystem, Camera, TrackingSpace);
        }

        private static void AssertClose(Vector3 expected, Vector3 actual)
        {
            Assert.Less(Vector3.Distance(expected, actual), 1e-5f, $"expected {expected:F5}, got {actual:F5}");
        }

        [Test]
        public void Camera_IdentityGaze_LooksAlongCameraForwardFromTheEye()
        {
            var eye = new Vector3(0.03f, -0.01f, 0.02f);

            var gaze = ToWorld(eye, Quaternion.identity, EyeGazeCoordinateSystem.Camera);

            AssertClose(Camera.position + Camera.rotation * eye, gaze.position);
            AssertClose(Camera.forward, gaze.forward);
        }

        [Test]
        public void Camera_GazeToTheRight_StaysToTheRight()
        {
            var gaze = ToWorld(Vector3.zero, Quaternion.Euler(0, 30, 0), EyeGazeCoordinateSystem.Camera);

            Assert.AreEqual(30, Vector3.Angle(Camera.forward, gaze.forward), 1e-3f);
            Assert.Greater(Vector3.Dot(gaze.forward, Camera.right), 0.49f);
        }

        [Test]
        public void TrackingSpace_RelativeToTheCameraParent()
        {
            var position = new Vector3(0.2f, 1.5f, -0.3f);
            var rotation = Quaternion.Euler(-5, 20, 0);

            var gaze = ToWorld(position, rotation, EyeGazeCoordinateSystem.TrackingSpace);

            AssertClose(TrackingSpace.position + TrackingSpace.rotation * position, gaze.position);
            Assert.AreEqual(0, Quaternion.Angle(TrackingSpace.rotation * rotation, gaze.rotation), 1e-2f);
        }

        [Test]
        public void World_IsUsedAsIs()
        {
            var position = new Vector3(0.2f, 1.5f, -0.3f);
            var rotation = Quaternion.Euler(-5, 20, 0);

            var gaze = ToWorld(position, rotation, EyeGazeCoordinateSystem.World);

            AssertClose(position, gaze.position);
            Assert.AreEqual(0, Quaternion.Angle(rotation, gaze.rotation), 1e-2f);
        }

        [Test]
        public void RecordedTrackingSpace_FollowsTheMovingScaledAnchor()
        {
            var anchor = new GameObject("Anchor").transform;
            try
            {
                var position = new Vector3(0.1f, 1.6f, 0.2f);
                var rotation = Quaternion.Euler(0, 30, 0);

                foreach (var (anchorPosition, anchorYaw, scale) in new[]
                         { (new Vector3(1, 0, 2), 0f, 1f), (new Vector3(-3, 0.5f, 4), 90f, 2f) })
                {
                    anchor.SetPositionAndRotation(anchorPosition, Quaternion.Euler(0, anchorYaw, 0));
                    anchor.localScale = Vector3.one * scale;

                    var gaze = EyeGazePose.FromTrackingSpace(position, rotation, anchor.localToWorldMatrix);

                    AssertClose(anchor.TransformPoint(position), gaze.position);
                    AssertClose(anchor.rotation * rotation * Vector3.forward, gaze.forward);
                }
            }
            finally
            {
                Object.DestroyImmediate(anchor.gameObject);
            }
        }
    }
}
