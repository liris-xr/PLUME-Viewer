using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine;

namespace PLUME.Tests
{
    public class TrajectoryLabelsTests
    {
        [Test]
        public void TheFirstAndLastMarkersComeFirst_ThenTheOthersByTime()
        {
            Assert.That(TrajectoryViewInstance.ByLabelPriority(new[] { 1, 2, 3, 4, 5 }),
                Is.EqualTo(new[] { 1, 5, 2, 3, 4 }));
            Assert.That(TrajectoryViewInstance.ByLabelPriority(new[] { 1, 2 }), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(TrajectoryViewInstance.ByLabelPriority(new[] { 1 }), Is.EqualTo(new[] { 1 }));
            Assert.That(TrajectoryViewInstance.ByLabelPriority(new int[0]), Is.Empty);
        }

        [Test]
        public void ALabelOverlappingOneKeptBeforeIsHidden()
        {
            var shown = TrajectoryViewInstance.Declutter(new Rect?[]
            {
                new Rect(0, 0, 50, 10),
                new Rect(40, 5, 50, 10),
                new Rect(100, 0, 50, 10),
                new Rect(85, 0, 10, 10)
            });

            // The second overlaps the first; the fourth the second, hidden, but not the first or third.
            Assert.That(shown, Is.EqualTo(new[] { true, false, true, true }));
        }

        [Test]
        public void ALabelOutOfViewIsHiddenAndHidesNothing()
        {
            var shown = TrajectoryViewInstance.Declutter(new Rect?[] { null, new Rect(0, 0, 50, 10) });

            Assert.That(shown, Is.EqualTo(new[] { false, true }));
        }

        [Test]
        public void DeclutteringIsDeterministic()
        {
            var rects = Enumerable.Range(0, 20).Select(i => (Rect?)new Rect(i * 7, i % 3 * 4, 20, 10)).ToArray();

            Assert.That(TrajectoryViewInstance.Declutter(rects), Is.EqualTo(TrajectoryViewInstance.Declutter(rects)));
        }
    }
}
