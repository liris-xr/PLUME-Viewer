using System;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Interaction;
using UnityEngine;

namespace PLUME.Tests
{
    // One value per object, as an analysis adds them by the record identifiers of the GameObjects: the range viewports
    // color the objects over, and the table of its card.
    public class ObjectValuesResultTests
    {
        private static readonly Guid Building = new("0000000000000000000000000000000b");
        private static readonly Guid Door = new("0000000000000000000000000000000d");
        private static readonly Guid Handle = new("00000000000000000000000000000001");

        [Test]
        public void TheInteractionHeatmap_RangesFromZeroToTheHighestValue_ItsPercentilesOfTheValuesAboveZero()
        {
            var result = new InteractionHeatmapAnalysisResult(new InteractionAnalysisModuleParameters());
            IHeatmapSource source = result;
            result.Add(Building, 1);
            result.Add(Door, 4);
            result.Add(Handle, 0);
            result.Add(Building, 1);

            Assert.That(source.Range, Is.EqualTo(new Vector2(0, 4)));
            Assert.That(result.MaxValue, Is.EqualTo(4));
            Assert.That(source.Unit, Is.EqualTo("interactions"));
            Assert.That(source.Total, Is.EqualTo(("all interactions", 6f)));
            CollectionAssert.AreEqual(new[] { 2f, 4f }, source.SortedValues);
            Assert.That(HeatmapMapping.Percentiles(source.SortedValues, 0, 100), Is.EqualTo(new Vector2(2, 4)));
        }

        [Test]
        public void TheTableListsTheValuesHighestFirst_ByObject()
        {
            var result = new ObjectValuesResult("Dwell", "s", "all dwell");
            result.Add(Door, 1.5f);
            result.Add(Building, 3);

            // Without a record, an object is named by its identifier.
            Assert.That(result.Table.ToCsv(), Is.EqualTo("Object,ID,Dwell (s)\r\n" +
                                                         $"{Building:N},{Building:N},3\r\n" +
                                                         $"{Door:N},{Door:N},1.5\r\n"));
        }
    }
}
