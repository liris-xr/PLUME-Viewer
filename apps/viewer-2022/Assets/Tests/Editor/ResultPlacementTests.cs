using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Trajectory;
using PLUME.Viewer.Visualizers;

namespace PLUME.Tests
{
    // Which viewports a new result of an analysis shows in.
    public class ResultPlacementTests
    {
        private static readonly ResultDescription Description = new("Trajectory", "Trajectory", "#1", "", 0, 0);
        private static readonly IViewportView Trajectory =
            new AnalysisResultView(new TrajectoryAnalysisModuleResult(), Description);
        private static readonly IViewportView Buffer = BufferViewportView.All().First();

        private static bool IsTrajectory(IViewportView view) =>
            view is AnalysisResultView { Result: TrajectoryAnalysisModuleResult };

        [Test]
        public void ViewportsShowingTheSameAnalysis_AreChosenFirst()
        {
            var places = ViewportViews.PlacesOfNewResult(new (IViewportView, string)[]
            {
                (null, ViewportViews.Analysis), (Trajectory, ViewportViews.Analysis), (null, null),
                (Trajectory, ViewportViews.Analysis)
            }, IsTrajectory);

            CollectionAssert.AreEqual(new[] { 1, 3 }, places);
        }

        [Test]
        public void WithoutThem_TheFirstAnalysisViewportShowingNoResultIsChosen()
        {
            var places = ViewportViews.PlacesOfNewResult(new (IViewportView, string)[]
            {
                (null, null), (Buffer, ViewportViews.Buffers), (null, ViewportViews.Analysis),
                (null, ViewportViews.Analysis)
            }, IsTrajectory);

            CollectionAssert.AreEqual(new[] { 2 }, places);
        }

        [Test]
        public void WithNeither_NoneIsChosen_ForANewViewport()
        {
            var places = ViewportViews.PlacesOfNewResult(new (IViewportView, string)[]
            {
                (null, null), (null, ViewportViews.Buffers), (Buffer, ViewportViews.Buffers)
            }, IsTrajectory);

            Assert.That(places, Is.Empty);
        }
    }
}
