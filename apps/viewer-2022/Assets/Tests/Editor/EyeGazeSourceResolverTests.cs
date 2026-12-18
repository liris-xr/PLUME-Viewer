using System;
using System.Collections.Generic;
using System.Linq;
using Google.Protobuf;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using PLUME.Viewer;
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

        // How the gaze of the action, as position and rotation, is read over the whole record.
        private GazeReading Read() => Resolver().Read(Action, Action, Camera);

        // Why the eye tracker's sample at this time is left out, null when it is usable.
        private string LeftOut(ulong time, bool headPose = false) => Resolver().LeftOut(Action, time, headPose)?.Reason;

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
        public void OpenXrEyeGaze_InStandardRig_IsRecorded(string product)
        {
            StandardRig(product);
            // Written again at a keyframe: not a change.
            At(5000 * Ms, Controls(true));

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
            Assert.AreEqual("OpenXR eye gaze in the rig's tracking space", Read().Reason);
            Assert.IsNull(LeftOut(2000 * Ms));
            Assert.IsNull(LeftOut(5000 * Ms));
        }

        [Test]
        public void WithoutEyeTracker_FallsBackToTheHeadPose()
        {
            StandardRig();
            At(0, Controls(false));

            Assert.AreEqual(GazeReadingState.HeadPoseNeeded, Read().State);
        }

        [Test]
        public void UntrackedEyeTracker_IsLeftOut_TheFrameStillRecorded()
        {
            StandardRig();
            At(3000 * Ms, new InputDeviceTrackingState { Device = EyeTracker, Position = true, Rotation = false });

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
            Assert.IsNull(LeftOut(2000 * Ms));
            StringAssert.Contains("lost tracking", LeftOut(4000 * Ms));
        }

        [Test]
        public void HeadsetOffOrUnfocused_IsLeftOut_HeadPoseToo()
        {
            StandardRig();
            At(0, new SessionStateUpdate { ApplicationFocused = true, XrFocused = true, UserPresent = true });
            At(3000 * Ms, new SessionStateUpdate { ApplicationFocused = true, XrFocused = true, UserPresent = false });
            At(5000 * Ms, new SessionStateUpdate { ApplicationFocused = false, XrFocused = false, UserPresent = true });
            At(7000 * Ms, new SessionStateUpdate { ApplicationFocused = false, XrFocused = true, UserPresent = true });

            Assert.IsNull(LeftOut(2000 * Ms));
            Assert.AreEqual("the headset was not worn", LeftOut(4000 * Ms, true));
            StringAssert.Contains("not focused", LeftOut(6000 * Ms));
            // The window's focus doesn't matter to the headset.
            Assert.IsNull(LeftOut(8000 * Ms));
        }

        [Test]
        public void EyeTrackerUnboundMidRecord_IsLeftOut_NotReadAsTheHeadPose()
        {
            StandardRig();
            At(4000 * Ms, Controls(false));

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
            Assert.AreEqual("eye tracker not bound (head fallback)", LeftOut(6000 * Ms));
        }

        [Test]
        public void EyeTrackerBoundAfterTheHeadFallback_IsRecorded_LeavingOutTheFallback()
        {
            // As XRI's composite binds the headset until the XR runtime's eye tracker appears, past the start.
            StandardRig();
            At(0, Controls(false));
            // Bound a few ms before the device is recorded.
            At(5003 * Ms, Controls(true));

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
            Assert.AreEqual("eye tracker not bound (head fallback)", LeftOut(4000 * Ms));
            // The frame of the change, and the next one.
            Assert.AreEqual("its bound controls changed", LeftOut(5005 * Ms));
            Assert.AreEqual("its bound controls changed", LeftOut(5015 * Ms));
            Assert.IsNull(LeftOut(5025 * Ms));
        }

        [Test]
        public void Recenter_LeavesOutItsFrameAndTheNext()
        {
            StandardRig();
            At(3005 * Ms, new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor, TrackingOriginUpdates = 1 });

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
            Assert.IsNull(LeftOut(2995 * Ms));
            Assert.AreEqual("the tracking origin was reset (recenter)", LeftOut(3008 * Ms));
            Assert.AreEqual("the tracking origin was reset (recenter)", LeftOut(3015 * Ms));
            Assert.IsNull(LeftOut(3025 * Ms));
        }

        // XRI 3's starter rig: its camera reads "XRI Head/Position" and "XRI Head/Rotation", bound to the headset and,
        // as alternatives, to the phone of handheld AR.
        private static readonly string[] XriHeadPosition =
            { "<XRHMD>/centerEyePosition", "<HandheldARInputDevice>/devicePosition" };

        private static readonly string[] XriHeadRotation =
            { "<XRHMD>/centerEyeRotation", "<HandheldARInputDevice>/deviceRotation" };

        private void XriStarterRig()
        {
            StandardRig();
            At(0, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver },
                PositionInput = new InputBindingPaths { Paths = { XriHeadPosition } },
                RotationInput = new InputBindingPaths { Paths = { XriHeadRotation } }
            });
        }

        [Test]
        public void XriStarterRig_WithAHandheldArAlternative_IsRecorded()
        {
            XriStarterRig();

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
        }

        [Test]
        public void PoseDriverActionBoundToAnotherDevice_NeedsAFrame_ThoughABindingNamesTheHeadset()
        {
            const uint phone = 3;
            XriStarterRig();
            At(0, new InputDevice { Id = phone, Layout = "HandheldARInputDevice", BaseLayouts = { "TrackedDevice" } });
            At(0, new InputAction { Name = "XRI Head/Position", BindingPaths = { XriHeadPosition } });
            At(0, new InputActionControls
            {
                Action = "XRI Head/Position",
                Controls = { new InputActionControl { Path = "/HandheldARInputDevice/devicePosition", Device = phone } }
            });

            var reading = Read();
            Assert.AreEqual(GazeReadingState.FrameNeeded, reading.State);
            StringAssert.Contains("tracked pose driver", reading.Reason);
        }

        [Test]
        public void RotationOnlyPoseDriver_NeedsAFrame()
        {
            StandardRig();
            At(0, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver }, TrackingType = TrackingType.RotationOnly
            });

            Assert.AreEqual(GazeReadingState.FrameNeeded, Read().State);
        }

        [Test]
        public void RigChangedMidRecord_KeepsTheFrameDecidedAtTheStart()
        {
            StandardRig();
            At(1000 * Ms, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver }, TrackingType = TrackingType.RotationOnly
            });

            Assert.AreEqual(GazeReadingState.FrameRecorded, Read().State);
            Assert.IsNull(LeftOut(2000 * Ms));
        }

        [Test]
        public void LegacyDriverWithRelativeTransform_NeedsAFrame()
        {
            StandardRig();
            At(0, new LegacyTrackedPoseDriverCreate { Component = new ComponentIdentifier { Id = LegacyDriver } });
            At(0, new LegacyTrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = LegacyDriver }, Enabled = true, UseRelativeTransform = true
            });

            Assert.AreEqual(GazeReadingState.FrameNeeded, Read().State);
        }

        [Test]
        public void CameraNotDirectlyUnderTheCameraOffset_NeedsAFrame()
        {
            StandardRig();
            At(0, new TransformUpdate
            {
                Component = new ComponentIdentifier { Id = CameraTransform },
                ParentTransform = new ComponentIdentifier { Id = OtherTransform }
            });

            Assert.AreEqual(GazeReadingState.FrameNeeded, Read().State);
        }

        [Test]
        public void ScriptDevice_NeedsAFrame()
        {
            StandardRig();
            At(0, EyeGazeDevice("Simulator", native: false));

            var reading = Read();
            Assert.AreEqual(GazeReadingState.FrameNeeded, reading.State);
            StringAssert.Contains("script", reading.Reason);
        }

        [Test]
        public void OldRecord_NeedsAFrame_ForWantOfMetadata()
        {
            Assert.AreEqual(new GazeReading(GazeReadingState.FrameNeeded,
                "the record doesn't say where the gaze comes from"), Read());
        }

        [Test]
        public void Tally_ReportsExcludedShareAndHeadPoseSpans()
        {
            var tally = new EyeGazeSourceTally();
            for (ulong t = 0; t < 100; t++)
                if (t < 50)
                    tally.LeaveOut(t * 100 * Ms, 100 * Ms, "head pose", "no eye tracker: the gaze is the head pose");
                else
                    tally.Use(100 * Ms);

            Assert.AreEqual(50 * 100 * Ms, tally.Used);
            Assert.AreEqual("50% excluded: no eye tracker: the gaze is the head pose; 0:00:00.000 – 0:00:05.000: no " +
                            "eye tracker: the gaze is the head pose", tally.DescribeExclusions());
            Assert.AreEqual("Gaze usable 50% of the time range: 50% head pose.", tally.Summarize());
        }

        [Test]
        public void HeadPose_IsLeftOutAtARecenter_ItsFrameKeptThroughARigChange()
        {
            StandardRig();
            At(0, Controls(false));
            At(3005 * Ms, new XRSettingsUpdate { TrackingOriginMode = TrackingOriginMode.Floor, TrackingOriginUpdates = 1 });
            At(6000 * Ms, new TrackedPoseDriverUpdate
            {
                Component = new ComponentIdentifier { Id = PoseDriver }, TrackingType = TrackingType.RotationOnly
            });

            Assert.AreEqual(GazeReadingState.HeadPoseNeeded, Read().State);
            Assert.IsNull(LeftOut(2000 * Ms, true));
            Assert.AreEqual("the tracking origin was reset (recenter)", LeftOut(3008 * Ms, true));
            Assert.IsNull(LeftOut(4000 * Ms, true));
            Assert.IsNull(LeftOut(7000 * Ms, true));
        }

        [Test]
        public void Tally_ShowsATinyShareAsUnderOnePercent()
        {
            var tally = new EyeGazeSourceTally();
            tally.LeaveOut(0, Ms, "not tracked", "eye tracker not tracked");
            tally.Use(199 * Ms);

            Assert.AreEqual("<1% excluded: eye tracker not tracked", tally.DescribeExclusions());
        }
    }
}
