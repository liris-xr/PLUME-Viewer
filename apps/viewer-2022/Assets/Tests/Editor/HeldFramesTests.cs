using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Analysis;

namespace PLUME.Tests
{
    public class HeldFramesTests
    {
        private static ulong Sum(ulong[] weights) => weights.Aggregate(0UL, (sum, weight) => sum + weight);

        [Test]
        public void WeightsSumToTheRangeFromTheFrameBeforeIt()
        {
            // Variable frame durations; start and end mid-frame; 100, before start, holds [130, 150).
            var weights = HeldFrames.Weights(new ulong[] { 100, 150, 157, 300, 333 }, 130, 320);

            Assert.That(weights, Is.EqualTo(new ulong[] { 20, 7, 143, 20, 0 }));
            Assert.That(Sum(weights), Is.EqualTo(320UL - 130UL));
        }

        [Test]
        public void TheLastFrameIsHeldUntilTheRangeEnd()
        {
            Assert.That(HeldFrames.Weights(new ulong[] { 100, 200 }, 100, 1000), Is.EqualTo(new ulong[] { 100, 800 }));
        }

        [Test]
        public void ASingleFrameHoldsTheWholeRange()
        {
            Assert.That(HeldFrames.Weights(new ulong[] { 90 }, 100, 140), Is.EqualTo(new ulong[] { 40 }));
            Assert.That(HeldFrames.Weights(new ulong[] { 100 }, 100, 140), Is.EqualTo(new ulong[] { 40 }));
        }

        [Test]
        public void AnEmptyRangeHoldsNothing()
        {
            Assert.That(HeldFrames.Weights(new ulong[] { 90, 100, 110 }, 100, 100), Is.EqualTo(new ulong[] { 0, 0, 0 }));
            Assert.That(HeldFrames.Weights(new ulong[0], 100, 200), Is.Empty);
        }

        [Test]
        public void NothingHoldsTheRangeBeforeTheFirstFrame()
        {
            Assert.That(Sum(HeldFrames.Weights(new ulong[] { 150, 170 }, 100, 200)), Is.EqualTo(50UL));
        }
    }
}
