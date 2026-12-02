using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.UI.Element;
using UnityEngine;

namespace PLUME.Tests
{
    public class SignalSeriesTests
    {
        private static SignalSeries RandomSeries(int count, int seed)
        {
            var random = new System.Random(seed);
            var times = Enumerable.Range(0, count).Select(i => i * 10.0).ToArray();
            var values = Enumerable.Range(0, count).Select(_ => (float)random.NextDouble() * 100 - 50).ToArray();
            return new SignalSeries(times, values);
        }

        [Test]
        public void SearchesFindTheSamplesAroundATime()
        {
            var series = new SignalSeries(new[] { 10.0, 20, 30 }, new[] { 1f, 2, 3 });

            Assert.AreEqual(0, series.LowerBound(0));
            Assert.AreEqual(1, series.LowerBound(20));
            Assert.AreEqual(3, series.LowerBound(31));
            Assert.AreEqual(-1, series.IndexAtOrBefore(9), "Nothing before the first sample.");
            Assert.AreEqual(1, series.IndexAtOrBefore(20));
            Assert.AreEqual(1, series.IndexAtOrBefore(29));
            Assert.AreEqual(2, series.IndexAtOrBefore(1000));
        }

        [Test]
        public void RangeIsTheMinimumAndMaximumOfTheSamples()
        {
            var series = RandomSeries(1000, 1);
            var values = Enumerable.Range(0, series.Count).Select(series.ValueAt).ToArray();
            var random = new System.Random(2);

            for (var test = 0; test < 200; test++)
            {
                var start = random.Next(series.Count);
                var end = random.Next(start + 1, series.Count + 1);
                var (min, max) = series.Range(start, end);

                Assert.AreEqual(values.Skip(start).Take(end - start).Min(), min, $"[{start}, {end}[");
                Assert.AreEqual(values.Skip(start).Take(end - start).Max(), max, $"[{start}, {end}[");
            }
        }

        [Test]
        public void DecimationKeepsTheExtremesOfEveryColumnWithFewPoints()
        {
            var series = RandomSeries(100_000, 3);
            const int columns = 500;
            var points = new List<Vector2>();
            series.Decimate(0, series.TimeAt(series.Count - 1), columns, points);

            Assert.LessOrEqual(points.Count, 4 * (columns + 2), "At most 4 points per column.");
            Assert.AreEqual(series.Min, points.Min(p => p.y), "The lowest value is drawn.");
            Assert.AreEqual(series.Max, points.Max(p => p.y), "The highest value is drawn.");

            // Each column reaches the extremes of its samples.
            var timePerColumn = series.TimeAt(series.Count - 1) / columns;

            for (var column = 0; column < columns; column += 37)
            {
                var start = series.LowerBound(column * timePerColumn);
                var end = series.LowerBound((column + 1) * timePerColumn);
                var (min, max) = series.Range(start, end);
                var drawn = points.Where(p => p.x >= column && p.x <= column + 1).Select(p => p.y).ToList();

                Assert.Contains(min, drawn, $"Column {column}");
                Assert.Contains(max, drawn, $"Column {column}");
            }
        }

        [Test]
        public void EnvelopeCoversEverySampleAndJoinsTheColumns()
        {
            var series = RandomSeries(10_000, 4);
            const int columns = 100;
            var end = series.TimeAt(series.Count - 1) + 1;
            float[] mins = new float[columns], maxs = new float[columns];
            series.Envelope(0, end, columns, mins, maxs);

            Assert.AreEqual(series.Min, mins.Min());
            Assert.AreEqual(series.Max, maxs.Max());

            for (var column = 1; column < columns; column++)
            {
                var last = series.ValueAt(series.LowerBound(column * end / columns) - 1);
                Assert.That(mins[column] <= last && last <= maxs[column], $"Column {column} reaches the value before it.");
            }
        }

        [Test]
        public void FewSamplesAreDrawnAsTheyAre()
        {
            var series = new SignalSeries(new[] { 0.0, 50, 100 }, new[] { 1f, 5, 2 });
            var points = new List<Vector2>();
            series.Decimate(0, 100, 100, points);

            CollectionAssert.AreEqual(new[] { new Vector2(0, 1), new Vector2(50, 5), new Vector2(100, 2) }, points);
        }
    }
}
