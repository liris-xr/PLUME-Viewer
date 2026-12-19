using System;
using System.Collections.Generic;
using System.Linq;
using Google.Protobuf.WellKnownTypes;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    public class MainMenuTests
    {
        // Each row's label and value labels.
        private static List<(Label Label, Label Value)> Rows(VisualElement body) =>
            body.Query(className: "dialog__row").ToList()
                .Select(row => ((Label)row.ElementAt(0), (Label)row.ElementAt(1))).ToList();

        [Test]
        public void RecordInfo_ListsTheRecordAndItsSetup_AsWritten()
        {
            const string name = @"Session\r <b>1</b>";
            const string path = @"D:\rework\new\<b>session</b>.plm";
            var metadata = new RecordMetadata
            {
                Name = name,
                RecorderVersion = new RecorderVersion { Name = "PLUME", Major = "2", Minor = "1", Patch = "0" },
                StartTime = Timestamp.FromDateTime(new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc))
            };
            var samples = new[] { RawSampleUtils.Wrap(0, new ScreenUpdate { Width = 1920, Height = 1080 }) };

            var rows = Rows(MainMenu.RecordInfo(metadata, path, samples));

            Assert.AreEqual(new[] { "Name", "Recorder", "File", "Started", "Display" },
                rows.Select(row => row.Label.text));
            Assert.AreEqual(new[] { name, "PLUME 2.1.0", path },
                rows.Take(3).Select(row => row.Value.text));
            foreach (var (_, value) in rows)
            {
                Assert.IsFalse(value.parseEscapeSequences, value.text);
                Assert.IsFalse(value.enableRichText, value.text);
            }
        }

        [Test]
        public void About_ListsOnlyTheViewerAndUnity()
        {
            Assert.AreEqual(new[] { "Viewer", "Unity" }, Rows(MainMenu.About()).Select(row => row.Label.text));
        }
    }
}
