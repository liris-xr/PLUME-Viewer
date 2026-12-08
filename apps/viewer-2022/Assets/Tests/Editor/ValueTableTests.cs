using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Trajectory;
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
        public void ATrajectoryTellsItsDurationLengthAndSpeed_TeleportationsLeftOut()
        {
            var result = new TrajectoryAnalysisModuleResult();
            result.Segments[0].Add(new TrajectorySegmentPoint(1_000_000_000, Vector3.zero, null, null));
            result.Segments[0].Add(new TrajectorySegmentPoint(2_000_000_000, new Vector3(3, 4, 0), null, null));
            result.Segments.Add(new List<TrajectorySegmentPoint>
            {
                new(3_000_000_000, new Vector3(100, 0, 0), null, null),
                new(5_000_000_000, new Vector3(101, 0, 0), null, null)
            });

            Assert.That(result.Table.ToTsv(), Is.EqualTo("Quantity\tValue\tUnit\nDuration\t4\ts\nLength\t6\tm\n" +
                                                          "Mean speed\t1.5\tm/s\nPoints\t4\t\nSegments\t2\t\n"));
        }

        [Test]
        public void AResultNoViewportCanShowIsItsValuesOnly()
        {
            Assert.That(AnalysisResultView.CanShow(new Summary()), Is.False);
            Assert.That(AnalysisResultView.CanShow(new TrajectoryAnalysisModuleResult()), Is.True);
        }

        private sealed class Summary : AnalysisModuleResult
        {
            public override ValueTable Table => ValueTable.Quantities(("Total", 1, "s"));

            public override void Save(System.IO.Stream outputStream)
            {
            }

            public override void Load(System.IO.Stream inputStream)
            {
            }
        }
    }
}
