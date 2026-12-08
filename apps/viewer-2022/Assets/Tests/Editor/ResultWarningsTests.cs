using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Position;

namespace PLUME.Tests
{
    // A result's warnings, told by its analysis, shown alike by its card and its viewports.
    public class ResultWarningsTests
    {
        private static PositionHeatmapAnalysisResult Result(params string[] warnings)
        {
            var result = new PositionHeatmapAnalysisResult(new PositionHeatmapAnalysisModuleParameters());
            foreach (var warning in warnings)
                result.AddWarning(warning);
            return result;
        }

        [Test]
        public void TheViewportTellsWhyThereIsNoHeat_AsTheCard()
        {
            var result = Result("'Floor' got no heat: no projection hit it.", "No heat on any receiver.");
            try
            {
                Assert.That(result.Warnings, Has.Count.EqualTo(2));
                Assert.That(HeatmapViewInstance.NoHeatMessage(result), Is.EqualTo(result.WarningsText));
                Assert.That(Viewport.Abridged(result.WarningsText),
                    Is.EqualTo((result.WarningsText, (string)null)));
            }
            finally
            {
                result.Dispose();
            }
        }

        [Test]
        public void WithoutWarnings_TheViewportSaysThereIsNoHeat()
        {
            var result = Result();
            try
            {
                Assert.That(HeatmapViewInstance.NoHeatMessage(result), Is.EqualTo("No receiver got any heat."));
            }
            finally
            {
                result.Dispose();
            }
        }

        [Test]
        public void ManyWarningsShowTheFirstAndHowManyMore_AllInTheTooltip()
        {
            const string warnings = "a\nb\nc\nd\ne";
            Assert.That(Viewport.Abridged(warnings), Is.EqualTo(("a\nb\nand 3 more", warnings)));
        }
    }
}
