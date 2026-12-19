using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Google.Protobuf;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.EyeGaze;
using UnityEngine;
using UnityEngine.TestTools;
using InputDevice = PLUME.Sample.Unity.InputDevice;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // The gaze of a record over time, asked as the eye gaze heatmap, the gaze visualizer and the source field ask it.
    public class GazeSourceTests
    {
        // One action for the gaze position and rotation, told apart by their value type.
        private const string Action = "XRI Head/Eye Gaze";
        private const uint EyeTracker = 1;
        private const uint Hmd = 2;
        private const ulong Ms = 1_000_000;
        private const ulong Second = 1000 * Ms;

        private static readonly Guid CameraId = Guid.NewGuid();
        private static readonly Vector3 Eye = new(0.03f, 1.6f, 0.02f);
        private static readonly Quaternion Look = Quaternion.Euler(-5, 30, 0);

        private Transform _anchor;
        private Transform _camera;

        // The camera under the rig's anchor, which is moved, turned and scaled.
        [SetUp]
        public void CreateRig()
        {
            _anchor = new GameObject("Anchor").transform;
            _anchor.SetPositionAndRotation(new Vector3(-3, 0.5f, 4), Quaternion.Euler(0, 90, 0));
            _anchor.localScale = Vector3.one * 2;
            _camera = new GameObject("Camera").transform;
            _camera.SetParent(_anchor, false);
            _camera.SetLocalPositionAndRotation(new Vector3(0.1f, 1.5f, 0.2f), Quaternion.Euler(10, 40, 5));
        }

        [TearDown]
        public void DestroyRig() => Object.DestroyImmediate(_anchor.gameObject);

        private static void AssertClose(Vector3 expected, Vector3 actual) =>
            Assert.Less(Vector3.Distance(expected, actual), 1e-4f, $"expected {expected:F5}, got {actual:F5}");

        // A frame every 10 ms for 10 s from 10 ms, the gaze looking along Look from Eye at these times, and these
        // samples telling where it comes from, at time 0 unless given.
        private static Record NewRecord(IEnumerable<IMessage> source, ulong[] gazeTimes,
            params (ulong Time, IMessage Sample)[] later)
        {
            var record = new Record(null);
            for (var i = 1; i <= 1000; i++)
                record.AddFrame(new FrameSample((ulong)i * 10 * Ms, i, false, false, null, i));

            foreach (var time in gazeTimes)
            {
                record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
                {
                    Name = Action, Phase = InputActionPhase.Performed,
                    Vector3 = new PLUME.Sample.Common.Vector3 { X = Eye.x, Y = Eye.y, Z = Eye.z }
                }));
                record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
                {
                    Name = Action, Phase = InputActionPhase.Performed,
                    Quaternion = new PLUME.Sample.Common.Quaternion { X = Look.x, Y = Look.y, Z = Look.z, W = Look.w }
                }));
            }

            foreach (var sample in source.Select(s => (0UL, s)).Concat(later))
                record.AddOtherSample(RawSampleUtils.Wrap(sample.Item1, sample.Item2));

            // GameObjects: the camera, the XR origin, its camera offset. Components: the camera's transform, tracked
            // pose driver and camera, the XR origin, the camera offset's transform.
            var gameObjects = new[] { CameraId, Guid.NewGuid(), Guid.NewGuid() };
            for (uint id = 1; id <= gameObjects.Length; id++)
                record.Ids.Declare(new GameObjectDeclaration
                    { Id = id, Guid = gameObjects[id - 1].ToString(), TransformGuid = Guid.NewGuid().ToString() });
            foreach (var (id, gameObject) in new[] { (1u, 1u), (2u, 1u), (3u, 1u), (4u, 2u), (5u, 3u) })
                record.Ids.Declare(new ComponentDeclaration
                {
                    Id = id, Guid = Guid.NewGuid().ToString(),
                    GameObject = new GameObjectIdentifier { Id = gameObject }
                });

            return record;
        }

        // A standard rig, the camera posed by the headset under the XR origin's camera offset, with the gaze action
        // bound to an OpenXR eye tracker, tracked, or only to the headset.
        private static IEnumerable<IMessage> StandardRig(bool eyeTracker)
        {
            yield return new InputDevice
            {
                Id = EyeTracker, Connected = true, Layout = "XRInputV1::EyeTrackingOpenXR", Native = true,
                BaseLayouts = { "EyeGaze", "OpenXRDevice" }
            };
            yield return new InputDevice
            {
                Id = Hmd, Connected = true, Layout = "XRInputV1::OculusHMD", Native = true,
                BaseLayouts = { "XRHMD", "TrackedDevice" }
            };
            yield return new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = true };
            var controls = new InputActionControls { Action = Action };
            if (eyeTracker)
                controls.Controls.Add(new InputActionControl
                {
                    Path = "/EyeTrackingOpenXR/pose/position", BindingIndex = 1, Device = EyeTracker, Part = "first",
                    Space = ControlSpace.Tracking
                });
            controls.Controls.Add(new InputActionControl
            {
                Path = "/OculusHMD/centerEyePosition", BindingIndex = 2, Device = Hmd, Part = "second",
                Space = ControlSpace.Tracking
            });
            yield return controls;
            yield return new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor };
            yield return new TransformUpdate
            {
                Component = new ComponentIdentifier { Id = 1 }, ParentTransform = new ComponentIdentifier { Id = 5 }
            };
            yield return new TrackedPoseDriverCreate { Component = new ComponentIdentifier { Id = 2 } };
            yield return new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = 2 }, Enabled = true,
                TrackingType = TrackingType.RotationAndPosition,
                PositionInput = new InputBindingPaths { Paths = { EyeGazeSourceResolver.HmdPositionPath } },
                RotationInput = new InputBindingPaths { Paths = { EyeGazeSourceResolver.HmdRotationPath } }
            };
            yield return new XROriginCreate { Component = new ComponentIdentifier { Id = 4 } };
            yield return new XROriginUpdate
            {
                Component = new ComponentIdentifier { Id = 4 }, Enabled = true,
                Camera = new ComponentIdentifier { Id = 3 },
                CameraFloorOffsetObject = new GameObjectIdentifier { Id = 3 }
            };
        }

        private static readonly ulong[] GazeFrom15Ms = { 15 * Ms };

        private static GazeSource Gaze(Record record, EyeGazeCoordinateSystem? frameChoice = null,
            bool headPoseAccepted = false) => new(record, CameraId, Action, Action, frameChoice, headPoseAccepted);

        [Test]
        public void XrRigAndHeadPose_PlaceTheGazeAlike_OnAScaledAnchor()
        {
            var recorded = Gaze(NewRecord(StandardRig(true), GazeFrom15Ms));
            // A record of an older recorder, which doesn't tell the frame.
            var chosen = Gaze(NewRecord(Array.Empty<IMessage>(), GazeFrom15Ms), EyeGazeCoordinateSystem.TrackingSpace);
            var headPose = Gaze(NewRecord(StandardRig(false), GazeFrom15Ms), headPoseAccepted: true);

            Assert.AreEqual(GazeReadingState.FrameRecorded, recorded.Reading.State);
            Assert.AreEqual(GazeReadingState.FrameChosen, chosen.Reading.State);
            Assert.AreEqual(GazeReadingState.HeadPoseAccepted, headPose.Reading.State);
            foreach (var gaze in new[] { recorded, chosen, headPose })
            {
                var pose = gaze.At(Second, _camera).Pose.Value;
                AssertClose(_anchor.TransformPoint(Eye), pose.position);
                AssertClose(_anchor.rotation * Look * Vector3.forward, pose.forward);
            }
        }

        [Test]
        public void ChosenHead_IsRelativeToTheCamera_ScaleIncluded_AndWorld_IsUsedAsIs()
        {
            var record = NewRecord(Array.Empty<IMessage>(), GazeFrom15Ms);
            var head = Gaze(record, EyeGazeCoordinateSystem.Camera);
            var world = Gaze(record, EyeGazeCoordinateSystem.World).At(Second, _camera).Pose.Value;

            // The eye's offset from the head scales with the rig, as a gaze in the tracking space does.
            var scaled = head.At(Second, _camera).Pose.Value;
            AssertClose(_camera.TransformPoint(Eye), scaled.position);
            AssertClose(_camera.rotation * Look * Vector3.forward, scaled.forward);
            AssertClose(Eye, world.position);
            AssertClose(Look * Vector3.forward, world.forward);

            _anchor.localScale = Vector3.one;
            AssertClose(_camera.position + _camera.rotation * Eye, head.At(Second, _camera).Pose.Value.position);
        }

        [Test]
        public void Recorded_ReadsTheFrameTheRecordTells_WhateverTheUserChose()
        {
            var gaze = Gaze(NewRecord(StandardRig(true), GazeFrom15Ms), EyeGazeCoordinateSystem.World, true);

            Assert.AreEqual(new GazeReading(GazeReadingState.FrameRecorded,
                "OpenXR eye gaze in the rig's tracking space"), gaze.Reading);
            Assert.IsNull(gaze.Missing);
            Assert.AreEqual("Tracking space (XR rig), recorded (OpenXR eye gaze in the rig's tracking space)",
                GazeSourceField.Describe(gaze.Reading));
        }

        [Test]
        public void FrameNeeded_WaitsForTheUsersFrame_AndReadsTheGazeInIt()
        {
            var record = NewRecord(Array.Empty<IMessage>(), GazeFrom15Ms);
            var gaze = Gaze(record);
            var chosen = Gaze(record, EyeGazeCoordinateSystem.World, true);

            Assert.AreEqual(GazeReadingState.FrameNeeded, gaze.Reading.State);
            Assert.AreEqual("Choose the gaze frame to generate.", gaze.Missing);
            Assert.AreEqual(new GazeReading(GazeReadingState.FrameChosen,
                "the record doesn't say where the gaze comes from", EyeGazeCoordinateSystem.World), chosen.Reading);
            Assert.IsNull(chosen.Missing);
            Assert.AreEqual("World, chosen by the user", GazeSourceField.Describe(chosen.Reading));
        }

        [Test]
        public void HeadPose_WaitsForTheUserToAcceptIt_NotForAFrame()
        {
            var record = NewRecord(StandardRig(false), GazeFrom15Ms);
            var gaze = Gaze(record, EyeGazeCoordinateSystem.World);
            var accepted = Gaze(record, EyeGazeCoordinateSystem.World, true);

            Assert.AreEqual(GazeReadingState.HeadPoseNeeded, gaze.Reading.State);
            Assert.AreEqual("Tick \"Use head pose as gaze\" to generate.", gaze.Missing);
            Assert.AreEqual(GazeReadingState.HeadPoseAccepted, accepted.Reading.State);
            Assert.AreEqual(EyeGazeCoordinateSystem.TrackingSpace, accepted.Reading.Frame);
            Assert.IsNull(accepted.Missing);
            Assert.AreEqual("Tracking space (XR rig), head pose used as gaze", GazeSourceField.Describe(accepted.Reading));
        }

        [Test]
        public void NoGaze_AsksForNoChoice()
        {
            var gaze = Gaze(NewRecord(StandardRig(true), Array.Empty<ulong>()));

            Assert.AreEqual(GazeReadingState.NoGaze, gaze.Reading.State);
            StringAssert.StartsWith("No gaze position samples", gaze.Missing);
        }

        [Test]
        public void At_TellsWhyThereIsNoGaze()
        {
            // Sampled at 15 ms and 5.5 s, the eye tracker losing tracking at 5 s; the action canceled at 8 s.
            var record = NewRecord(StandardRig(true), new[] { 15 * Ms, 5500 * Ms },
                (5 * Second, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = false }));
            record.AddInputActionSample(new RawSample<InputAction>(8 * Second,
                new InputAction { Name = Action, Phase = InputActionPhase.Canceled, Vector3 = new() }));
            var gaze = Gaze(record);

            Assert.AreEqual(GazeReadingState.FrameRecorded, gaze.Reading.State);
            Assert.AreEqual("The XR camera isn't in the scene at this time.", gaze.At(Second, null).Reason);
            Assert.AreEqual("No gaze sample at this time.", gaze.At(10 * Ms, _camera).Reason);
            Assert.IsNotNull(gaze.At(Second, _camera).Pose);
            Assert.IsNull(gaze.At(Second, _camera).Reason);
            // Left out a moment, the frame still recorded: no choice would show it.
            Assert.AreEqual("Gaze hidden at this time: the eye tracker lost tracking.",
                gaze.At(6 * Second, _camera).Reason);
            // A value action holds its value until canceled.
            Assert.AreEqual("No gaze sample at this time.", gaze.At(9 * Second, _camera).Reason);
        }

        [Test]
        public void At_HiddenGaze_TellsTheChoiceThatWouldShowIt()
        {
            var noMetadata = NewRecord(Array.Empty<IMessage>(), GazeFrom15Ms);
            var noEyeTracker = NewRecord(StandardRig(false), GazeFrom15Ms);
            var unchosen = Gaze(noMetadata);
            var headPose = Gaze(noEyeTracker);

            Assert.AreEqual("Gaze hidden at this time: the record doesn't say where the gaze comes from. Choose the " +
                            "gaze frame to show it.", unchosen.At(Second, _camera).Reason);
            Assert.IsNotNull(Gaze(noMetadata, EyeGazeCoordinateSystem.World).At(Second, _camera).Pose);
            Assert.AreEqual("Gaze hidden at this time: no eye tracker: the gaze is the head pose. Tick \"Use head " +
                            "pose as gaze\" to show it.", headPose.At(Second, _camera).Reason);
            Assert.IsNotNull(Gaze(noEyeTracker, headPoseAccepted: true).At(Second, _camera).Pose);
        }

        [Test]
        public void FrameDecidedOnce_ATrackingLossOrARecenter_LeavesOutAMoment()
        {
            // Sampled every 100 ms from 15 ms; tracking lost from 3 s to 4 s; a recenter at 6.005 s.
            var record = NewRecord(StandardRig(true), Enumerable.Range(0, 100).Select(i => (15 + 100 * (ulong)i) * Ms)
                    .ToArray(),
                (3 * Second, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = false }),
                (4 * Second, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = true }),
                (6005 * Ms,
                    new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor, TrackingOriginUpdates = 1 }));
            var gaze = Gaze(record, EyeGazeCoordinateSystem.World);

            Assert.AreEqual(GazeReadingState.FrameRecorded, gaze.Reading.State);
            Assert.IsNotNull(gaze.At(2 * Second, _camera).Pose);
            Assert.AreEqual("Gaze hidden at this time: the eye tracker lost tracking.",
                gaze.At(3500 * Ms, _camera).Reason);
            Assert.IsNotNull(gaze.At(5 * Second, _camera).Pose);
            Assert.AreEqual("Gaze hidden at this time: the tracking origin was reset (recenter).",
                gaze.At(6050 * Ms, _camera).Reason);
            Assert.IsNotNull(gaze.At(6200 * Ms, _camera).Pose);
        }

        [Test]
        public void Tally_LeavesOutGazeSampledBeforeTheFirstFrame()
        {
            // Sampled at 4 ms, before the first frame (10 ms), then at 15 ms.
            var tally = Gaze(NewRecord(StandardRig(true), new[] { 4 * Ms, 15 * Ms })).Tally(TimeRange.FromNanoseconds(10 * Ms, 100 * Ms));

            // The frame at 10 ms holds the 4 ms sample: its 10 ms are left out, of the 90 ms of the range.
            Assert.AreEqual(90 * Ms, tally.Total);
            Assert.AreEqual(80 * Ms, tally.Used);
            StringAssert.StartsWith("11% excluded: gaze sampled before the record's first frame",
                tally.DescribeExclusions());
        }

        [Test]
        public void Tally_JudgesTheGazeHeldAtEachFrame_FromTheFirstSample()
        {
            // A single sample: held from the frame after it to the end; none at the frame before it.
            var tally = Gaze(NewRecord(StandardRig(true), GazeFrom15Ms)).Tally(TimeRange.FromNanoseconds(10 * Ms, 100 * Ms));

            Assert.AreEqual(90 * Ms, tally.Total);
            Assert.AreEqual(80 * Ms, tally.Used);
            StringAssert.StartsWith("11% excluded: no gaze sampled yet", tally.DescribeExclusions());
        }

        [Test]
        public void Tally_WeighsAFrozenUntrackedGazeByTheFramesItHolds()
        {
            // Tracked samples every 10 ms, then one untracked sample held from 105 ms to the end, as a value action
            // reports changes only.
            var samples = Enumerable.Range(0, 9).Select(i => (ulong)(15 + 10 * i) * Ms).Append(105 * Ms).ToArray();
            var record = NewRecord(StandardRig(true), samples,
                (100 * Ms, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = false }));

            var tally = Gaze(record).Tally(TimeRange.FromNanoseconds(10 * Ms, 400 * Ms));

            // The 290 ms the frames from 110 ms hold it, of the 390 ms of the range, not 1 of the 10 samples.
            Assert.AreEqual(390 * Ms, tally.Total);
            StringAssert.StartsWith("74% excluded: the eye tracker lost tracking", tally.DescribeExclusions());
        }

        [Test]
        public void AChoice_FollowsItsSourceIntoEveryPanel_AnotherCameraKeepingItsOwn()
        {
            var record = NewRecord(Array.Empty<IMessage>(), GazeFrom15Ms);
            var otherCamera = Guid.NewGuid();
            GazeChoices.Set(record, (CameraId, Action, Action), (EyeGazeCoordinateSystem.World, false, false));
            GazeChoices.Set(record, (otherCamera, Action, Action), (EyeGazeCoordinateSystem.Camera, false, false));
            var heatmap = new GazeSourceField("Gaze");
            var visualizer = new GazeSourceField("Gaze");
            var otherPerson = new GazeSourceField("Gaze");

            heatmap.Refresh(record, CameraId, Action, Action);
            visualizer.Refresh(record, CameraId, Action, Action);
            otherPerson.Refresh(record, otherCamera, Action, Action);

            var chosen = new GazeReading(GazeReadingState.FrameChosen, "the record doesn't say where the gaze comes from",
                EyeGazeCoordinateSystem.World);
            Assert.AreEqual(chosen, heatmap.Gaze.Reading);
            Assert.AreEqual(chosen, visualizer.Gaze.Reading);
            Assert.AreEqual(EyeGazeCoordinateSystem.Camera, otherPerson.Gaze.Reading.Frame);

            // Chosen again in another panel: read at the next refresh.
            GazeChoices.Set(record, (CameraId, Action, Action), (EyeGazeCoordinateSystem.TrackingSpace, false, true));
            visualizer.Refresh(record, CameraId, Action, Action);
            Assert.AreEqual(EyeGazeCoordinateSystem.TrackingSpace, visualizer.Gaze.Reading.Frame);
            Assert.IsTrue(visualizer.Gaze.CameraObjectsSeen);
            Assert.AreEqual(EyeGazeCoordinateSystem.Camera, otherPerson.Gaze.Reading.Frame);
            Assert.IsFalse(otherPerson.Gaze.CameraObjectsSeen);
        }

        [Test]
        public void AChoice_IsBackOnceItsRecordIsOpenedAgain_ForItsSourceOnly()
        {
            var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(folder);
            var recordPath = Path.Combine(folder, "record.plm");
            var otherCamera = Guid.NewGuid();
            try
            {
                var opened = new Record(null);
                GazeChoices.Load(opened, recordPath);
                GazeChoices.Set(opened, (CameraId, Action, Action), (EyeGazeCoordinateSystem.World, false, true));

                var openedAgain = new Record(null);
                GazeChoices.Load(openedAgain, recordPath);
                var another = new Record(null);
                GazeChoices.Load(another, Path.Combine(folder, "another.plm"));

                Assert.IsTrue(File.Exists(recordPath + ".viewer.json"));
                Assert.AreEqual(((EyeGazeCoordinateSystem?)EyeGazeCoordinateSystem.World, false, true),
                    GazeChoices.Of(openedAgain, (CameraId, Action, Action)));
                Assert.AreEqual(default((EyeGazeCoordinateSystem?, bool, bool)),
                    GazeChoices.Of(openedAgain, (otherCamera, Action, Action)));
                Assert.AreEqual(default((EyeGazeCoordinateSystem?, bool, bool)),
                    GazeChoices.Of(another, (CameraId, Action, Action)));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void AChoiceFileUnreadable_IsNoChoice()
        {
            var recordPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".plm");
            File.WriteAllText(recordPath + ".viewer.json", "{ not json");
            try
            {
                var record = new Record(null);
                LogAssert.Expect(LogType.Warning, new Regex("could not be read"));
                GazeChoices.Load(record, recordPath);

                Assert.AreEqual(default((EyeGazeCoordinateSystem?, bool, bool)),
                    GazeChoices.Of(record, (CameraId, Action, Action)));
            }
            finally
            {
                File.Delete(recordPath + ".viewer.json");
            }
        }

        [Test]
        public void TheFrameAwaited_IsToldByTheGazeFieldOnly_NotAgainWithTheOtherInputs()
        {
            var record = NewRecord(Array.Empty<IMessage>(), GazeFrom15Ms);
            var parameters = new EyeGazeHeatmapParameters
            {
                Gaze = Gaze(record), Receivers = RecordedObjectSet.Only<Renderer>()
            };

            Assert.AreEqual("Choose the gaze frame to generate.", parameters.MissingInput());
            Assert.AreEqual("Choose the receivers to generate.", parameters.MissingInput(gazeChoice: false));
        }
    }
}
