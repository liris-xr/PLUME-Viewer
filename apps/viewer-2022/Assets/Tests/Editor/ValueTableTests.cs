using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using PLUME.Viewer.Analysis.Trajectory;
using PLUME.Viewer;
using UnityEngine;

namespace PLUME.Tests
{
    // How the values a result computed are shown, copied and exported.
    public class ValueTableTests
    {
        private CultureInfo _culture;

        [SetUp]
        public void SetUp()
        {
            // A decimal comma, which the numbers must not take.
            _culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        }

        [TearDown]
        public void TearDown() => Thread.CurrentThread.CurrentCulture = _culture;

        [Test]
        public void QuantitiesHaveTheirUnit_AndNumbersADot()
        {
            var table = ValueTable.Quantities(("Length", 12.3456789, "m"), ("Points", 5, ""));
            Assert.That(table.ToTsv(), Is.EqualTo("Quantity\tValue\tUnit\nLength\t12.345679\tm\nPoints\t5\t\n"));
            Assert.That(ValueTable.Display(12.3456789), Is.EqualTo("12.346"));
            Assert.That(ValueTable.Display(1234567.0), Is.EqualTo("1234567"));
        }

        [Test]
        public void TsvReplacesTabsAndLineBreaksInCells()
        {
            var table = new ValueTable(new[] { "Name" }, new List<IReadOnlyList<object>> { new object[] { "a\tb\nc" } });
            Assert.That(table.ToTsv(), Is.EqualTo("Name\na b c\n"));
        }

        [Test]
        public void CsvQuotesCellsWithSeparatorsQuotesOrLineBreaks()
        {
            var table = new ValueTable(new[] { "Name", "Value (m, rounded)" }, new List<IReadOnlyList<object>>
            {
                new object[] { "Cube \"A\"", 0.5f },
                new object[] { "two\nlines", -2 }
            });
            Assert.That(table.ToCsv(), Is.EqualTo(
                "Name,\"Value (m, rounded)\"\r\n\"Cube \"\"A\"\"\",0.5\r\n\"two\nlines\",-2\r\n"));
        }

        [Test]
        public void APathTellsItsDurationLengthAndSpeed_JumpsLeftOut_AndExportsItsPoints()
        {
            var path = new PathOverTime();
            path.Add(new PathPoint(1, Vector3.zero));
            path.Add(new PathPoint(2, new Vector3(3, 4, 0)));
            path.Break();
            path.Add(new PathPoint(3, new Vector3(100, 0, 0)));
            path.Add(new PathPoint(5, new Vector3(101, 0, 0), label: "End"));

            Assert.That(path.TableOf(_ => "").ToTsv(), Is.EqualTo(
                "Quantity\tValue\tUnit\nDuration\t4\ts\nLength\t6\tm\n" +
                "Mean speed\t1.5\tm/s\nPoints\t4\t\nSegments\t2\t\n"));
            Assert.That(path.Points().ToTsv(), Is.EqualTo(
                "Time (s)\tSegment\tX\tY\tZ\tLabel\n1\t0\t0\t0\t0\t\n2\t0\t3\t4\t0\t\n" +
                "3\t1\t100\t0\t0\t\n5\t1\t101\t0\t0\tEnd\n"));
        }

        [Test]
        public void AResultOfTablesOnly_IsOnItsCardOnly()
        {
            Assert.That(AnalysisResultView.CanShow(new Summary()), Is.False);
            Assert.That(AnalysisResultView.CanShow(new TrajectoryAnalysisModuleResult(new PathOverTime())), Is.True);
        }

        [Test]
        public void ValuesOf0_AreValues_NotNothing()
        {
            var counts = new SpatialValues(new ObjectSampler()) { Name = "Count", Unit = "" };
            Assert.That(counts.IsEmpty, Is.True);

            counts.Add(new RecordedObject<GameObject>(Guid.NewGuid()), 0);
            Assert.That(counts.IsEmpty, Is.False);
            Assert.That(ValueTable.Quantities(("Total", 0, "s")).IsEmpty, Is.False);
            Assert.That(new Summary().IsEmpty, Is.False);
        }

        private sealed class Summary : AnalysisResult
        {
            public readonly ValueTable Total = ValueTable.Quantities(("Total", 0, "s"));
        }
    }
}
