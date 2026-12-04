using NUnit.Framework;
using PLUME.Viewer.Analysis.EyeGaze;
using UnityEngine;

namespace PLUME.Tests
{
    public class EyeGazePoseTests
    {
        private static readonly Pose Camera = new(new Vector3(1, 1.6f, -2), Quaternion.Euler(10, 40, 5));
        private static readonly Pose TrackingSpace = new(new Vector3(0.5f, 0.1f, 3), Quaternion.Euler(0, -70, 0));

        private static Pose ToWorld(Vector3 position, Quaternion rotation, EyeGazeCoordinateSystem coordinateSystem,
            EyeGazeDataConvention convention = EyeGazeDataConvention.Unity)
        {
            return EyeGazePose.ToWorld(position, rotation, coordinateSystem, convention, Camera, TrackingSpace);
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
        public void SRanipalRaw_MirrorsXAndConvertsMillimetres()
        {
            // The right eye looking 30° right, as SRanipal reports it: X mirrored, in millimetres.
            var rawOrigin = new Vector3(-32, 5, 10);
            var rawDirection = new Vector3(-Mathf.Sin(30 * Mathf.Deg2Rad), 0, Mathf.Cos(30 * Mathf.Deg2Rad));

            var gaze = ToWorld(rawOrigin, Quaternion.LookRotation(rawDirection), EyeGazeCoordinateSystem.Camera,
                EyeGazeDataConvention.SRanipalRaw);

            AssertClose(Camera.position + Camera.rotation * new Vector3(0.032f, 0.005f, 0.01f), gaze.position);
            AssertClose(Camera.rotation * Quaternion.Euler(0, 30, 0) * Vector3.forward, gaze.forward);
            Assert.Greater(Vector3.Dot(gaze.forward, Camera.right), 0.49f);
        }

        [TestCase(EyeGazeCoordinateSystem.TrackingSpace)]
        [TestCase(EyeGazeCoordinateSystem.World)]
        public void TrackingSpaceAndWorld_RelativeToTheCameraParent(EyeGazeCoordinateSystem coordinateSystem)
        {
            var position = new Vector3(0.2f, 1.5f, -0.3f);
            var rotation = Quaternion.Euler(-5, 20, 0);

            var gaze = ToWorld(position, rotation, coordinateSystem);

            AssertClose(TrackingSpace.position + TrackingSpace.rotation * position, gaze.position);
            Assert.AreEqual(0, Quaternion.Angle(TrackingSpace.rotation * rotation, gaze.rotation), 1e-2f);
        }
    }
}
