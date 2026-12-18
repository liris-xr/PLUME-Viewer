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

namespace PLUME.Tests
{
    public class SessionContextTests
    {
        private const ulong S = 1_000_000_000;

        private readonly List<RawSample> _samples = new();

        [SetUp]
        public void ClearSamples() => _samples.Clear();

        private void At(ulong time, IMessage sample) => _samples.Add(RawSampleUtils.Wrap(time, sample));

        [Test]
        public void RecordWithoutContext_HasNoSetup()
        {
            At(0, new Marker { Label = "start" });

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
