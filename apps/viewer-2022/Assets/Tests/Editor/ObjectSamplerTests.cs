using System;
using NUnit.Framework;
using PLUME.Viewer.Analysis;

namespace PLUME.Tests
{
    // One value per object, added to by the record identifiers of the GameObjects: each object's value, their highest,
    // their sum, and those above 0 in order.
    public class ObjectSamplerTests
    {
        private static readonly Guid Building = new("0000000000000000000000000000000b");
        private static readonly Guid Door = new("0000000000000000000000000000000d");
        private static readonly Guid Handle = new("00000000000000000000000000000001");

        [Test]
        public void AddsSumPerObject_TheirHighestAndTheirSumFollowing()
        {
            var objects = new ObjectSampler();
            Assert.That((objects.Max, objects.Sum), Is.EqualTo((0f, 0f)), "none yet");

            objects.Add(Building, 1);
            objects.Add(Door, 4);
            objects.Add(Building, 1.5);

            Assert.That(objects.ValueOf(Building), Is.EqualTo(2.5f));
            Assert.That(objects.ValueOf(Door), Is.EqualTo(4));
            Assert.That(objects.ValueOf(Handle), Is.Zero, "one never added to");
            Assert.That(objects.Max, Is.EqualTo(4));
            Assert.That(objects.Sum, Is.EqualTo(6.5f));
            Assert.That(objects.Values.Keys, Is.EquivalentTo(new[] { Building, Door }));
        }

        [Test]
        public void TheSortedValues_AreThoseAboveZero_InIncreasingOrder_AfterEachAdd()
        {
            var objects = new ObjectSampler();
            objects.Add(Door, 4);
            objects.Add(Handle, 0);
            objects.Add(Building, 2);

            CollectionAssert.AreEqual(new[] { 2f, 4f }, objects.SortedValues);

            objects.Add(Handle, 3);

            CollectionAssert.AreEqual(new[] { 2f, 3f, 4f }, objects.SortedValues);
        }
    }
}
