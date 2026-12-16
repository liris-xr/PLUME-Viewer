using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Position;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // How a heatmap's values are colored in a viewport, and how its view lives in several viewports.
    public class HeatmapDisplayTests
    {
        private static HeatmapMapping Mapping(float min, float max, HeatmapScale scale) =>
            new(min, max, scale, false, false);

        [TestCase(HeatmapScale.Linear, 5f, 0.5f)]
        [TestCase(HeatmapScale.SquareRoot, 2.5f, 0.5f)]
        [TestCase(HeatmapScale.Log, 0f, 0f)]
        [TestCase(HeatmapScale.Log, 10f, 1f)]
        public void PositionPlacesValuesOnTheColorMap(HeatmapScale scale, float value, float position)
        {
            Assert.That(Mapping(0, 10, scale).Position(value), Is.EqualTo(position).Within(1e-5f));
        }

        [Test]
        public void PositionClampsOutsideTheRange()
        {
            var mapping = Mapping(2, 4, HeatmapScale.Linear);
            Assert.That(mapping.Position(1), Is.Zero);
            Assert.That(mapping.Position(9), Is.EqualTo(1));
        }

        [TestCase(HeatmapScale.Linear)]
        [TestCase(HeatmapScale.Log)]
        [TestCase(HeatmapScale.SquareRoot)]
        public void ValueAtIsTheInverseOfPosition(HeatmapScale scale)
        {
            var mapping = Mapping(1, 9, scale);
            foreach (var value in new[] { 1f, 1.01f, 2f, 5f, 9f })
                Assert.That(mapping.ValueAt(mapping.Position(value)), Is.EqualTo(value).Within(1e-3f));
        }

        [Test]
        public void TheLogScaleSpreadsTheLowValues()
        {
            Assert.That(Mapping(0, 10, HeatmapScale.Log).Position(0.1f), Is.GreaterThan(0.3f));
        }

        [Test]
        public void AnEmptyRangeDoesNotDivideByZero()
        {
            var mapping = Mapping(3, 3, HeatmapScale.Linear);
            Assert.That(mapping.Max, Is.GreaterThan(mapping.Min));
            Assert.That(mapping.Position(3), Is.Zero);
        }

        [Test]
        public void TheAutoRangeGoesFromZeroToTheHighestValue()
        {
            var mapping = HeatmapMapping.Of(new HeatmapDisplaySettings(), 19.2f, null);
            Assert.That((mapping.Min, mapping.Max), Is.EqualTo((0f, 19.2f)));
            Assert.That(mapping.ClipsAbove, Is.False);
            Assert.That(mapping.Transparent, Is.False);
        }

        [Test]
        public void AManualRangeBelowTheHighestValueClipsAbove()
        {
            var settings = new HeatmapDisplaySettings { manualRange = true, min = -1, max = 5 };
            var mapping = HeatmapMapping.Of(settings, 19.2f, null);
            Assert.That((mapping.Min, mapping.Max), Is.EqualTo((0f, 5f)));
            Assert.That(mapping.ClipsAbove, Is.True);
        }

        [Test]
        public void ThePercentileRangeIsAutoOnly_AndTheWholeRangeUntilTheValuesAreRead()
        {
            var settings = new HeatmapDisplaySettings { percentileRange = true };
            Assert.That(HeatmapMapping.Of(settings, 10, null).Max, Is.EqualTo(10));

            var mapping = HeatmapMapping.Of(settings, 10, new Vector2(1, 8));
            Assert.That((mapping.Min, mapping.Max, mapping.ClipsAbove), Is.EqualTo((1f, 8f, true)));

            settings.manualRange = true;
            settings.max = 4;
            Assert.That(HeatmapMapping.Of(settings, 10, new Vector2(1, 8)).Max, Is.EqualTo(4));
        }

        [Test]
        public void BelowMinTransparentIsPassedToTheShader()
        {
            var settings = new HeatmapDisplaySettings { belowMin = HeatmapBelowMin.Transparent, scale = HeatmapScale.Log };
            Assert.That(HeatmapMapping.Of(settings, 2, null).ShaderParameters, Is.EqualTo(new Vector4(0, 2, 1, 1)));
        }

        [Test]
        public void PercentilesAreTheNearestRanks()
        {
            var sorted = new[] { 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f };
            Assert.That(HeatmapMapping.Percentiles(sorted, 10, 90), Is.EqualTo(new Vector2(1, 9)));
            Assert.That(HeatmapMapping.Percentiles(sorted, 99, 1), Is.EqualTo(new Vector2(1, 10)));
            Assert.That(HeatmapMapping.Percentiles(new float[0], 1, 99), Is.Null);
        }

        [Test]
        public void OnlyScalesThatAreNotLinearHaveTicks()
        {
            Assert.That(Mapping(0, 10, HeatmapScale.Linear).Ticks(1), Is.Empty);

            var mapping = Mapping(0, 10, HeatmapScale.Log);
            var ticks = mapping.Ticks(1);
            Assert.That(ticks, Is.Not.Empty);
            foreach (var (position, value) in ticks)
                Assert.That(mapping.Position(value), Is.EqualTo(position).Within(1e-4f));
        }

        [Test]
        public void TicksAreInTheUnitShown()
        {
            var mapping = Mapping(0, 10, HeatmapScale.SquareRoot);
            var seconds = mapping.Ticks(1);
            var percents = mapping.Ticks(10);
            Assert.That(percents.Count, Is.EqualTo(seconds.Count));
            Assert.That(percents[0].Value, Is.EqualTo(seconds[0].Value * 10).Within(0.05f * percents[0].Value));
        }

        [Test]
        public void SettingsAreSavedWithTheirColorMapByName()
        {
            var settings = new HeatmapDisplaySettings { colormap = Colormap.Magma, opacity = 0.5f };
            var json = JsonUtility.ToJson(settings);
            StringAssert.Contains("\"Magma\"", json);
            Assert.That(JsonUtility.FromJson<HeatmapDisplaySettings>(json).colormap, Is.EqualTo(Colormap.Magma));

            var unknown = JsonUtility.FromJson<HeatmapDisplaySettings>(json.Replace("Magma", "Removed"));
            Assert.That(unknown.colormap, Is.EqualTo(Colormap.Turbo));
            Assert.That(unknown.opacity, Is.EqualTo(0.5f));
        }

        [TestCase("Position Heatmap #2", "Position_Heatmap_2")]
        [TestCase("a/b:c*d", "a_b_c_d")]
        [TestCase("Ground_12.5", "Ground_12.5")]
        [TestCase("Position · Main → PB Ground · 0:00–0:19.7", "Position_Main_PB_Ground_0_00_0_19.7")]
        [TestCase("###", "heatmap")]
        public void ExportedFilesHaveSafeNames(string name, string expected)
        {
            Assert.That(FileDialog.SafeName(name, "heatmap"), Is.EqualTo(expected));
        }

        [Test]
        public void AHeatmapInTwoViewports_KeepsSettingsPerViewport_AndClosesInBothWhenDeleted()
        {
            var result = new PositionHeatmapAnalysisResult(new PositionHeatmapAnalysisModuleParameters())
                { EndTime = 10_000_000_000 };
            var view = new AnalysisResultView(result,
                new ResultDescription("Position Heatmap", 1, "", 0, 10_000_000_000));
            var views = new ViewportViews(new IViewportView[] { view });
            var overlays = new[] { new VisualElement(), new VisualElement() };
            var hosts = new[]
            {
                new ViewportViewHost(views, overlays[0], new VisualElement(), null),
                new ViewportViewHost(views, overlays[1], new VisualElement(), null)
            };
            var turbo = JsonUtility.ToJson(new HeatmapDisplaySettings());
            var viridis = JsonUtility.ToJson(new HeatmapDisplaySettings
                { colormap = Colormap.Viridis, manualRange = true, max = 3 });

            try
            {
                hosts[0].Show(view, turbo);
                hosts[1].Show(view, viridis);
                foreach (var host in hosts)
                {
                    // No camera in tests: the heatmap is not drawn, and covers nothing.
                    host.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));
                    Assert.That(host.View, Is.SameAs(view));
                    Assert.That(host.Slots.Settings, Is.Not.Null);
                    Assert.That(host.Slots.CoversRender, Is.False);
                }

                Assert.That(hosts[0].SaveState(), Is.EqualTo(turbo));
                Assert.That(hosts[1].SaveState(), Is.EqualTo(viridis));

                views.Remove(view);

                for (var i = 0; i < hosts.Length; i++)
                {
                    Assert.That(hosts[i].View, Is.Null);
                    Assert.That(hosts[i].WasRemoved, Is.True);
                    Assert.That(hosts[i].Slots.Settings, Is.Null);
                    Assert.That(overlays[i].childCount, Is.Zero);
                }
            }
            finally
            {
                foreach (var host in hosts)
                    host.Dispose();
                result.Dispose();
            }
        }
    }
}
