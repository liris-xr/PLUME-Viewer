using System.Linq;
using NUnit.Framework;

namespace PLUME.Tests
{
    public class SamplesSortedListTests
    {
        private class Sample : ISample
        {
            public ulong Timestamp { get; }
            public bool HasTimestamp => true;

            public Sample(ulong timestamp)
            {
                Timestamp = timestamp;
            }
        }

        private static SamplesSortedList<Sample> CreateList(params ulong[] timestamps)
        {
            var list = new SamplesSortedList<Sample>();
            foreach (var timestamp in timestamps)
                list.Add(new Sample(timestamp));
            return list;
        }

        private static ulong[] Timestamps(IReadOnlySamplesSortedList<Sample> samples)
        {
            return samples.Select(sample => sample.Timestamp).ToArray();
        }

        [Test]
        public void SliceGetInTimeRangeStaysWithinTheSlice()
        {
            var slice = CreateList(0, 10, 20, 30, 40).GetInTimeRange(10, 30);

            Assert.AreEqual(new ulong[] { 10, 20, 30 }, Timestamps(slice));
            Assert.AreEqual(new ulong[] { 10, 20 }, Timestamps(slice.GetInTimeRange(0, 25)));
            Assert.AreEqual(new ulong[] { 30 }, Timestamps(slice.GetInTimeRange(25, 100)));
            Assert.IsEmpty(Timestamps(slice.GetInTimeRange(35, 100)));
        }

        [Test]
        public void SliceFirstIndexBeforeTimestampIsRelativeToTheSlice()
        {
            var slice = CreateList(0, 10, 20, 30, 40).GetInTimeRange(10, 30);

            Assert.AreEqual(-1, slice.FirstIndexBeforeTimestamp(10));
            Assert.AreEqual(0, slice.FirstIndexBeforeTimestamp(11));
            Assert.AreEqual(1, slice.FirstIndexBeforeTimestamp(25));
            Assert.AreEqual(2, slice.FirstIndexBeforeTimestamp(100));
        }

        [Test]
        public void SliceFirstIndexAfterTimestampIsRelativeToTheSlice()
        {
            var slice = CreateList(0, 10, 20, 30, 40).GetInTimeRange(10, 30);

            Assert.AreEqual(0, slice.FirstIndexAfterTimestamp(0));
            Assert.AreEqual(1, slice.FirstIndexAfterTimestamp(15));
            Assert.AreEqual(-1, slice.FirstIndexAfterTimestamp(35));
            Assert.AreEqual(-1, slice.FirstIndexAfterTimestamp(100));
        }

        [Test]
        public void TimeBeforeAndAfterSkipTheGivenTime()
        {
            var list = CreateList(0, 10, 10, 20);

            Assert.IsNull(list.TimeBefore(0));
            Assert.AreEqual(0UL, list.TimeBefore(10));
            Assert.AreEqual(10UL, list.TimeBefore(15));
            Assert.AreEqual(20UL, list.TimeBefore(100));
            Assert.AreEqual(10UL, list.TimeAfter(0));
            Assert.AreEqual(20UL, list.TimeAfter(10));
            Assert.IsNull(list.TimeAfter(20));
            Assert.IsNull(list.TimeAfter(ulong.MaxValue));
            Assert.IsNull(CreateList().TimeBefore(10));
        }
    }
}
