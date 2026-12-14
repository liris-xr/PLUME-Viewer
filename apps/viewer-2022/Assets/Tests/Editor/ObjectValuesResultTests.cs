using System;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // One value per object, as an analysis adds them by the record identifiers of the GameObjects: what viewports color
    // the objects by, and the table of its card.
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
            var materialsVersion = source.MaterialsVersion;
            result.Add(Building, 1);

            Assert.That(source.MaterialsVersion, Is.Not.EqualTo(materialsVersion), "the draws record the values");
            Assert.That(source.Range, Is.EqualTo(new Vector2(0, 4)));
            Assert.That(result.MaxValue, Is.EqualTo(4));
            Assert.That(source.Unit, Is.EqualTo("interactions"));
            Assert.That(source.Total, Is.EqualTo(("all interactions", 6f)));
            CollectionAssert.AreEqual(new[] { 2f, 4f }, source.SortedValues);
            Assert.That(HeatmapMapping.Percentiles(source.SortedValues, 0, 100), Is.EqualTo(new Vector2(2, 4)));
            Assert.That(source.MaterialOf(null, 0), Is.Null, "one value for the whole object");
        }

        [Test]
        public void AnObjectDrawn_ShowsTheValueOfTheNearestObjectUpFromIt()
        {
            var replay = PlayerContext.CreatePlayerContext(new Record(null), null, false);
            var building = new GameObject("Building").transform;
            var door = new GameObject("Door").transform;
            var handle = new GameObject("Handle").transform;
            var screw = new GameObject("Screw, made by the viewer").transform;
            var floor = new GameObject("Floor").transform;
            door.SetParent(building);
            handle.SetParent(door);
            screw.SetParent(handle);
            replay.TryAddIdentifierCorrespondence(Building, building.gameObject.GetInstanceID());
            replay.TryAddIdentifierCorrespondence(Door, door.gameObject.GetInstanceID());
            replay.TryAddIdentifierCorrespondence(Handle, handle.gameObject.GetInstanceID());
            replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), floor.gameObject.GetInstanceID());

            var result = new ObjectValuesResult("Dwell", "s", "all dwell");
            result.Add(Building, 5);
            result.Add(Handle, 2);
            // E.g. interactions with an object the record does not identify.
            result.Add(Guid.Empty, 7);

            try
            {
                Assert.That(result.ValueOf(replay, building), Is.EqualTo(5));
                Assert.That(result.ValueOf(replay, door), Is.EqualTo(5), "its parent's");
                Assert.That(result.ValueOf(replay, handle), Is.EqualTo(2), "its own, inside its parent");
                Assert.That(result.ValueOf(replay, screw), Is.EqualTo(2), "its parent's, not the unidentified one's");
                Assert.That(result.ValueOf(replay, floor), Is.Zero);
            }
            finally
            {
                PlayerContext.Destroy(replay);
                Object.DestroyImmediate(building.gameObject);
                Object.DestroyImmediate(floor.gameObject);
            }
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
