using System;
using System.Collections.Generic;
using System.Linq;
using Google.Protobuf;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using PLUME.Viewer.Analysis.EyeGaze;
using InputDevice = PLUME.Sample.Unity.InputDevice;

namespace PLUME.Tests
{
    public class EyeGazeSourceResolverTests
    {
        private const string Action = "XRI Head/Eye Gaze Position";
        private const uint EyeTracker = 1;
        private const uint Hmd = 2;
        private const ulong Ms = 1_000_000;

        // GameObjects: the camera, the rig's camera offset (its parent), another parent.
        private static readonly Guid Camera = Guid.NewGuid();
        private static readonly Guid Offset = Guid.NewGuid();
        private static readonly Guid Other = Guid.NewGuid();

        // Components: the camera's transform, tracked pose driver, legacy driver and camera; the XR origin; the
        // transforms of the offset and of the other parent.
        private const uint CameraTransform = 1, PoseDriver = 2, LegacyDriver = 3, CameraComponent = 4, Origin = 5,
            OffsetTransform = 6, OtherTransform = 7;

        private static readonly Dictionary<uint, Guid> GameObjectOf = new()
        {
            { CameraTransform, Camera }, { PoseDriver, Camera }, { LegacyDriver, Camera },
            { CameraComponent, Camera }, { Origin, Guid.NewGuid() }, { OffsetTransform, Offset },
            { OtherTransform, Other }
        };

        // A frame every 10 ms for 10 s.
        private static readonly List<ulong> Frames = Enumerable.Range(1, 1000).Select(i => (ulong)i * 10 * Ms).ToList();

        private readonly List<RawSample> _samples = new();

        [SetUp]
        public void ClearSamples() => _samples.Clear();

        private void At(ulong time, IMessage sample) => _samples.Add(RawSampleUtils.Wrap(time, sample));

        private EyeGazeSourceVerdict Resolve(ulong time) => Resolver().Resolve(Action, time, Camera).Verdict;

        private EyeGazeSourceResolver Resolver() => new(_samples, Frames, c => GameObjectOf[c.Id],
            g => g.Id == 10 ? Offset : Guid.Empty);

        private static InputDevice EyeGazeDevice(string product, bool native = true) => new()
        {
            Id = EyeTracker, Connected = true, Layout = "XRInputV1::EyeTrackingOpenXR", Native = native,
            BaseLayouts = { "EyeGaze", "OpenXRDevice" }, InterfaceName = "XRInputV1", Product = product
        };

        private static InputActionControls Controls(bool eyeTracker) => new()
        {
            Action = Action,
            Controls =
            {
                eyeTracker
                    ? new[]
                    {
                        new InputActionControl
                        {
                            Path = "/EyeTrackingOpenXR/pose/position", BindingIndex = 1, Device = EyeTracker,
                            Part = "first", Space = ControlSpace.Tracking
                        }
                    }
                    : Array.Empty<InputActionControl>(),
                new InputActionControl
                {
                    Path = "/OculusHMD/centerEyePosition", BindingIndex = 2, Device = Hmd, Part = "second",
                    Space = ControlSpace.Tracking
                }
            }
        };

        // A standard rig: the camera posed by the HMD's center eye, under the XR origin's camera offset, with an eye
        // tracker of this product, tracked.
        private void StandardRig(string product = "Meta Quest Pro")
        {
            At(0, EyeGazeDevice(product));
            At(0, new InputDevice
            {
                Id = Hmd, Connected = true, Layout = "XRInputV1::OculusHMD", Native = true,
                BaseLayouts = { "XRHMD", "TrackedDevice" }
            });
            At(0, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = true });
            At(0, Controls(true));
            At(0, new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor });
            At(0, new TransformUpdate
            {
                Component = new ComponentIdentifier { Id = CameraTransform },
                ParentTransform = new ComponentIdentifier { Id = OffsetTransform }
            });
            At(0, new TrackedPoseDriverCreate { Component = new ComponentIdentifier { Id = PoseDriver } });
            At(0, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver }, Enabled = true,
                TrackingType = TrackingType.RotationAndPosition,
                PositionInput = new InputBindingPaths { Paths = { EyeGazeSourceResolver.HmdPositionPath } },
                RotationInput = new InputBindingPaths { Paths = { EyeGazeSourceResolver.HmdRotationPath } }
            });
            At(0, new XROriginCreate { Component = new ComponentIdentifier { Id = Origin } });
            At(0, new XROriginUpdate
            {
                Component = new ComponentIdentifier { Id = Origin }, Enabled = true,
                Camera = new ComponentIdentifier { Id = CameraComponent },
                CameraFloorOffsetObject = new GameObjectIdentifier { Id = 10 }
            });
        }

        [TestCase("Meta Quest Pro")]
        [TestCase("PICO 4 Enterprise")]
        [TestCase("Varjo XR-3")]
        [TestCase("VIVE Focus 3")]
        public void OpenXrEyeGaze_InStandardRig_IsGuaranteed(string product)
        {
            StandardRig(product);
            // Written again at a keyframe: not a change.
            At(5000 * Ms, Controls(true));

            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(2000 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(5000 * Ms));
        }

        [Test]
        public void WithoutEyeTracker_FallsBackToTheHeadPose()
        {
            StandardRig();
            At(0, Controls(false));

            Assert.AreEqual(EyeGazeSourceVerdict.HeadPose, Resolve(2000 * Ms));
        }

        [Test]
        public void UntrackedEyeTracker_IsNotGuaranteed()
        {
            StandardRig();
            At(3000 * Ms, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = false });

            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(2000 * Ms));
            var source = Resolver().Resolve(Action, 4000 * Ms, Camera);
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, source.Verdict);
            StringAssert.Contains("not tracked", source.Reason);
        }

        [Test]
        public void EyeTrackerAppearingMidRecord_GoesFromHeadToEye()
        {
            StandardRig();
            At(0, Controls(false));
            // Bound a few ms before the device is recorded.
            At(5003 * Ms, Controls(true));

            Assert.AreEqual(EyeGazeSourceVerdict.HeadPose, Resolve(4000 * Ms));
            // The frame of the change, and the next one.
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(5005 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(5015 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(5025 * Ms));
        }

        [Test]
        public void Recenter_ExcludesItsFrameAndTheNext()
        {
            StandardRig();
            At(3005 * Ms, new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor, TrackingOriginUpdates = 1 });

            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(2995 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(3008 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(3015 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(3025 * Ms));
        }

        [Test]
        public void RotationOnlyPoseDriver_IsNotGuaranteed()
        {
            StandardRig();
            At(1000 * Ms, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver }, TrackingType = TrackingType.RotationOnly
            });

            Assert.AreEqual(EyeGazeSourceVerdict.Guaranteed, Resolve(500 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(2000 * Ms));
        }

        [Test]
        public void LegacyDriverWithRelativeTransform_IsNotGuaranteed()
        {
            StandardRig();
            At(0, new LegacyTrackedPoseDriverCreate { Component = new ComponentIdentifier { Id = LegacyDriver } });
            At(0, new LegacyTrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = LegacyDriver }, Enabled = true, UseRelativeTransform = true
            });

            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(2000 * Ms));
        }

        [Test]
        public void CameraNotDirectlyUnderTheCameraOffset_IsNotGuaranteed()
        {
            StandardRig();
            At(1000 * Ms, new TransformUpdate
            {
                Component = new ComponentIdentifier { Id = CameraTransform },
                ParentTransform = new ComponentIdentifier { Id = OtherTransform }
            });

            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(2000 * Ms));
        }

        [Test]
        public void ScriptDevice_IsNotGuaranteed()
        {
            StandardRig();
            At(0, EyeGazeDevice("Simulator", native: false));

            var source = Resolver().Resolve(Action, 2000 * Ms, Camera);
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, source.Verdict);
            StringAssert.Contains("script", source.Reason);
        }

        [Test]
        public void OldRecord_HasNoMetadata()
        {
            Assert.AreEqual(EyeGazeSourceVerdict.NoMetadata, Resolve(2000 * Ms));
        }

        [Test]
        public void Tally_ReportsExcludedShareAndHeadPoseSpans()
        {
            var tally = new EyeGazeSourceTally();
            for (ulong t = 0; t < 100; t++)
                tally.Add(t * 100 * Ms, t < 50
                    ? new EyeGazeSource(EyeGazeSourceVerdict.HeadPose)
                    : new EyeGazeSource(EyeGazeSourceVerdict.Guaranteed), false);

            Assert.AreEqual(50, tally.Used);
            Assert.AreEqual("50% excluded: gaze is the head pose, no eye tracker; 0.0 s to 4.9 s: gaze is the " +
                            "head pose, no eye tracker", tally.DescribeExclusions());
            Assert.AreEqual("50% used · 50% head pose", tally.Summarize());
        }

        // Gaze samples of the action at these times, positions or rotations.
        private static IReadOnlySamplesSortedList<RawSample<InputAction>> Gaze(bool rotation, IEnumerable<ulong> times)
        {
            var list = new SamplesSortedList<RawSample<InputAction>>();
            foreach (var time in times)
                list.Add(new RawSample<InputAction>(time, rotation
                    ? new InputAction
                    {
                        Name = Action, Phase = InputActionPhase.Performed,
                        Quaternion = new PLUME.Sample.Common.Quaternion { W = 1 }
                    }
                    : new InputAction
                        { Name = Action, Phase = InputActionPhase.Performed, Vector3 = new PLUME.Sample.Common.Vector3() }));
            return list.AsReadOnly();
        }

        // The tally the gaze frame field and the analyses show, over these frames.
        private EyeGazeSourceTally Over(IEnumerable<ulong> frames, ulong[] sampleTimes) =>
            EyeGazeSourceTally.Over(new EyeGazePlacer(Resolver(), Frames[0], Camera, null, false), frames,
                Gaze(false, sampleTimes), Gaze(true, sampleTimes));

        private static IEnumerable<ulong> FramesUntil(ulong endMs) => Frames.Where(time => time <= endMs * Ms);

        [Test]
        public void GazeBeforeTheFirstFrame_IsNeitherPlacedNorCounted()
        {
            StandardRig();

            // Sampled at 4 ms, before the first frame (10 ms), then at 15 ms.
            var tally = Over(FramesUntil(100), new[] { 4 * Ms, 15 * Ms });

            // The frame at 10 ms holds the 4 ms sample: left out of the count, not reported as excluded.
            Assert.AreEqual(9, tally.Total);
            Assert.IsNull(tally.DescribeExclusions());
        }

        [Test]
        public void Tally_JudgesTheGazeHeldAtEachFrame_FromTheFirstSample()
        {
            StandardRig();

            // A single sample: held from the frame after it to the end.
            var tally = Over(FramesUntil(100), new[] { 15 * Ms });

            Assert.AreEqual(9, tally.Total);
            Assert.AreEqual(9, tally.Guaranteed);
        }

        [Test]
        public void Tally_WeighsAFrozenUntrackedGazeByTheFramesItHolds()
        {
            StandardRig();
            At(100 * Ms, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = false });
            // Tracked samples every 10 ms, then one untracked sample held from 105 ms to the end, as a value action
            // reports changes only.
            var samples = Enumerable.Range(0, 9).Select(i => (ulong)(15 + 10 * i) * Ms).Append(105 * Ms).ToArray();

            var tally = Over(FramesUntil(400), samples);

            // 30 of the 39 frames, not 1 of the 10 samples.
            Assert.AreEqual(39, tally.Total);
            StringAssert.StartsWith("77% excluded: eye tracker not tracked", tally.DescribeExclusions());
        }

        [Test]
        public void HeadPose_MeetsTheSameRigAndOriginConditions()
        {
            StandardRig();
            At(0, Controls(false));
            At(3005 * Ms, new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor, TrackingOriginUpdates = 1 });
            At(6000 * Ms, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver }, TrackingType = TrackingType.RotationOnly
            });

            Assert.AreEqual(EyeGazeSourceVerdict.HeadPose, Resolve(2000 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, Resolve(3008 * Ms));
            Assert.AreEqual(EyeGazeSourceVerdict.HeadPose, Resolve(4000 * Ms));
            var source = Resolver().Resolve(Action, 7000 * Ms, Camera);
            Assert.AreEqual(EyeGazeSourceVerdict.NotGuaranteed, source.Verdict);
            StringAssert.Contains("tracked pose driver", source.Reason);
        }

        [Test]
        public void Tally_ShowsATinyShareAsUnderOnePercent()
        {
            var tally = new EyeGazeSourceTally();
            for (ulong t = 0; t < 200; t++)
                tally.Add(t * Ms, t == 0
                    ? EyeGazeSource.NotGuaranteed("not tracked", "eye tracker not tracked")
                    : new EyeGazeSource(EyeGazeSourceVerdict.Guaranteed), false);

            Assert.AreEqual("<1% excluded: eye tracker not tracked", tally.DescribeExclusions());
        }
    }
}
