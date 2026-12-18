using System;
using System.Collections.Generic;
using System.Linq;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer;
using InputDevice = PLUME.Sample.Unity.InputDevice;

namespace PLUME.Tests
{
    public class SessionContextTests
    {
        private const ulong S = 1_000_000_000;

        private readonly List<RawSample> _samples = new();

        [SetUp]
        public void ClearSamples() => _samples.Clear();

        private void At(ulong time, IMessage sample) => _samples.Add(RawSampleUtils.Wrap(time, sample));

        private Dictionary<string, List<(ulong Start, ulong End)>> Events(ulong end = 10 * S) =>
            SessionContext.Of(_samples, end).ToDictionary(e => e.Label, e => e.Spans);

        private static SessionStateUpdate State(bool present, bool focused) =>
            new() { ApplicationFocused = true, XrFocused = focused, UserPresent = present };

        [Test]
        public void HeadsetOffAndUnfocused_AreSpans_UntilTheRecordEndsIfStillSo()
        {
            At(0, State(true, true));
            At(2 * S, State(false, true));
            // Written again at a keyframe: not a change.
            At(3 * S, State(false, true));
            At(4 * S, State(true, true));
            At(6 * S, State(true, false));

            var events = Events();

            Assert.AreEqual(new[] { (2 * S, 4 * S) }, events["Headset off"]);
            Assert.AreEqual(new[] { (6 * S, 10 * S) }, events["Unfocused in the headset"]);
        }

        [Test]
        public void TrackingLoss_IsASpanPerDevice_NamedByItsUsage()
        {
            At(0, new InputDevice { Id = 1, Layout = "XRController", Usages = { "LeftHand" } });
            At(0, new InputDeviceTrackingState { Device = 1, Position = true, Rotation = true });
            At(1 * S, new InputDeviceTrackingState { Device = 1, Position = false, Rotation = true });
            At(3 * S, new InputDeviceTrackingState { Device = 1, Position = true, Rotation = true });
            At(5 * S, new InputDeviceTrackingState { Device = 2, Position = false, Rotation = false });

            var events = Events();

            Assert.AreEqual(new[] { (1 * S, 3 * S) }, events["Tracking lost: LeftHand"]);
            Assert.AreEqual(new[] { (5 * S, 10 * S) }, events["Tracking lost: device 2"]);
        }

        [Test]
        public void Recenter_IsAMoment_KeyframesAndXRStartAreNot()
        {
            At(0, new XRSettingsUpdate { DisplayRefreshRate = 90 });
            At(1 * S, new XRSettingsUpdate { DisplayRefreshRate = 90 });
            At(2 * S, new XRSettingsUpdate { DisplayRefreshRate = 90, TrackingOriginUpdates = 1 });

            Assert.AreEqual(new[] { (2 * S, 2 * S) }, Events()["Recenter"]);
        }

        [Test]
        public void FrameHitches_AreTheSecondsWithAFrameMissingARefresh()
        {
            At(0, new XRSettingsUpdate { DisplayRefreshRate = 90 });
            At(1 * S, new FrameStats { FrameTimeMean = 11111, FrameTimeMax = 12000 });
            At(2 * S, new FrameStats { FrameTimeMean = 11500, FrameTimeMax = 33000 });
            At(3 * S, new FrameStats { FrameTimeMean = 11111, FrameTimeMax = 16000 });

            Assert.AreEqual(new[] { (1 * S, 2 * S) }, Events()["Frame hitches"]);
        }

        [Test]
        public void HapticImpulse_SpansItsDuration()
        {
            At(1 * S, new HapticImpulse { Device = 1, Amplitude = 0.5f, Duration = 0.25f });

            Assert.AreEqual(new[] { (1 * S, 1 * S + S / 4) }, Events()["Haptic impulses"]);
        }

        [Test]
        public void RecordWithoutContext_HasNoEvents()
        {
            At(0, new Marker { Label = "start" });

            Assert.IsEmpty(SessionContext.Of(_samples, 10 * S));
            Assert.IsEmpty(SessionContext.Setup(new RecordMetadata(), _samples));
        }

        [Test]
        public void Setup_TellsTheLocalStartTimeAndTheFirstSettings()
        {
            var metadata = new RecordMetadata
            {
                StartTime = Timestamp.FromDateTime(new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc)),
                UtcOffset = 60,
                System = new SystemInfo { OperatingSystem = "Windows 10", Locale = "fr-FR" }
            };
            At(0, new ScreenUpdate
                { Width = 1920, Height = 1080, RefreshRate = 60, WindowWidth = 1280, WindowHeight = 720 });
            At(0, new XRSettingsUpdate
            {
                OpenxrRuntimeName = "Oculus", OpenxrRuntimeVersion = "1.2.3", DisplayRefreshRate = 90,
                BoundaryPoints =
                {
                    new Vector3 { X = -1, Z = -1.5f }, new Vector3 { X = 1, Z = -1.5f },
                    new Vector3 { X = 1, Z = 1.5f }, new Vector3 { X = -1, Z = 1.5f }
                }
            });
            At(5 * S, new XRSettingsUpdate());

            var rows = SessionContext.Setup(metadata, _samples).ToDictionary(r => r.Label, r => r.Value);

            Assert.AreEqual("2026-12-18 14:00:00 (UTC+01:00)", rows["Started"]);
            Assert.AreEqual("Windows 10, fr-FR", rows["System"]);
            StringAssert.Contains("window 1280×720", rows["Display"]);
            StringAssert.StartsWith("Oculus 1.2.3, 90 Hz", rows["XR runtime"]);
            Assert.AreEqual("2.0 × 3.0 m", rows["Play area"]);
        }
    }
}
