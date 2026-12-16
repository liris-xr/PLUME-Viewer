using System;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Position;
using UnityEngine;

namespace PLUME.Tests
{
    // A result's warnings, told by its analysis, shown alike by its card and its viewports.
    public class ResultWarningsTests
    {
        private static PositionHeatmapAnalysisResult Result(params string[] warnings)
        {
            var result = new PositionHeatmapAnalysisResult(
                new SpatialValues(Array.Empty<RecordedObject<Renderer>>(), new TriangleGridSampler()));
            foreach (var warning in warnings)
                result.Warn(warning);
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
            }
            finally
            {
                result.Release();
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
                result.Release();
            }
        }
    }
}
