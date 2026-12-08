using NUnit.Framework;
using PLUME.Viewer;
using UnityEngine;

namespace PLUME.Tests
{
    public class RedrawCacheTests
    {
        private static readonly Matrix4x4 View = Matrix4x4.Translate(new Vector3(1, 2, 3));
        private static readonly Matrix4x4 Projection = Matrix4x4.Perspective(60, 16 / 9f, 0.1f, 100);

        private static RedrawCache.Key Key(int target = 1, int width = 1920, int height = 1080, int replayVersion = 5,
            int viewVersion = 0, Matrix4x4? view = null) =>
            new(target, width, height, view ?? View, Projection, ~0, replayVersion, viewVersion);

        private static RedrawCache Drawn(RedrawCache.Key key, int imageVersion = 0)
        {
            var cache = new RedrawCache();
            Assert.That(cache.Next(key, imageVersion, true), Is.EqualTo(RedrawCache.Step.Record));
            return cache;
        }

        [Test]
        public void ANewInstanceRecords()
        {
            Assert.That(new RedrawCache().Next(Key(), 0, true), Is.EqualTo(RedrawCache.Step.Record));
        }

        [Test]
        public void TheSameFrameKeepsTheImage()
        {
            Assert.That(Drawn(Key()).Next(Key(), 0, true), Is.EqualTo(RedrawCache.Step.Keep));
        }

        [Test]
        public void AnotherImageVersionExecutesTheDrawsAgain()
        {
            var cache = Drawn(Key());
            Assert.That(cache.Next(Key(), 1, true), Is.EqualTo(RedrawCache.Step.Execute));
            Assert.That(cache.Next(Key(), 1, true), Is.EqualTo(RedrawCache.Step.Keep));
        }

        [Test]
        public void ASizeChangeRecords()
        {
            // The same texture resized, or another one of the new size.
            Assert.That(Drawn(Key()).Next(Key(width: 1080, height: 1080), 0, true),
                Is.EqualTo(RedrawCache.Step.Record));
            Assert.That(Drawn(Key()).Next(Key(target: 2), 0, true), Is.EqualTo(RedrawCache.Step.Record));
        }

        [Test]
        public void ATimeJumpRecords()
        {
            Assert.That(Drawn(Key()).Next(Key(replayVersion: 6), 0, true), Is.EqualTo(RedrawCache.Step.Record));
        }

        [Test]
        public void ACameraMoveRecords()
        {
            Assert.That(Drawn(Key()).Next(Key(view: Matrix4x4.identity), 0, true),
                Is.EqualTo(RedrawCache.Step.Record));
        }

        [Test]
        public void ANewInstanceResizedAndJumpingInItsFirstFramesRecordsEachTime()
        {
            var cache = new RedrawCache();
            Assert.That(cache.Next(Key(), 0, true), Is.EqualTo(RedrawCache.Step.Record));
            Assert.That(cache.Next(Key(target: 2, width: 1512, height: 1680), 0, true),
                Is.EqualTo(RedrawCache.Step.Record));
            Assert.That(cache.Next(Key(target: 2, width: 1512, height: 1680, replayVersion: 9), 0, true),
                Is.EqualTo(RedrawCache.Step.Record));
            Assert.That(cache.Next(Key(target: 2, width: 1512, height: 1680, replayVersion: 9), 0, true),
                Is.EqualTo(RedrawCache.Step.Keep));
        }

        [Test]
        public void ALostTargetRecords()
        {
            Assert.That(Drawn(Key()).Next(Key(), 0, false), Is.EqualTo(RedrawCache.Step.Record));
        }

        [Test]
        public void DrawsReplacedForAnotherTargetAreRecordedAgain()
        {
            var cache = Drawn(Key());
            cache.Invalidate();
            Assert.That(cache.Next(Key(), 1, true), Is.EqualTo(RedrawCache.Step.Record));
        }
    }
}
