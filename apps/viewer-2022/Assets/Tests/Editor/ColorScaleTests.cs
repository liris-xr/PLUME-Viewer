using System;
using System.Collections.Generic;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis.Position;
using PLUME.Viewer.Analysis.Trajectory;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.TestTools.Utils;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // How the views color what they show in a viewport, through their color scale: a heatmap's values, a trajectory's
    // time, a buffer's depth; the settings each kind of views remembers; and how a heatmap's view lives in several
    // viewports.
    public class ColorScaleTests
    {
        // The settings remembered by the tests' kinds and the views': those there before are put back.
        private static readonly string[] RememberedKeys =
        {
            "PLUME.Viewer.Tests.A", "PLUME.Viewer.Tests.B", "PLUME.Viewer.HeatmapDisplay.PositionHeatmapAnalysisResult",
            "PLUME.Viewer.TrajectoryDisplay", "PLUME.Viewer.BufferView.Depth", "PLUME.Viewer.BufferView.Normals"
        };

        private readonly Dictionary<string, string> _remembered = new();

        [SetUp]
        public void SetUp()
        {
            foreach (var key in RememberedKeys)
            {
                if (PlayerPrefs.HasKey(key))
                    _remembered[key] = PlayerPrefs.GetString(key);
                PlayerPrefs.DeleteKey(key);
            }
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var key in RememberedKeys)
            {
                if (_remembered.TryGetValue(key, out var value))
                    PlayerPrefs.SetString(key, value);
                else
                    PlayerPrefs.DeleteKey(key);
            }

            _remembered.Clear();
        }

        private static ViewportSlots Slots(Action stateChanged = null) =>
            new(new VisualElement(), new Annotations(), stateChanged);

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

        // The mapping of the settings for values from 0 to their highest.
        private static HeatmapMapping Of(HeatmapDisplaySettings settings, float highest, Vector2? percentiles) =>
            HeatmapMapping.Of(settings, HeatmapMapping.AutoRange(settings, new Vector2(0, highest), percentiles),
                highest);

        [Test]
        public void TheAutoRangeOfSignedValues_IncludesZero_CentredOnZeroForADivergingColormap()
        {
            var settings = new HeatmapDisplaySettings();
            Assert.That(HeatmapMapping.AutoRange(settings, new Vector2(-2, 5), null), Is.EqualTo(new Vector2(-2, 5)));
            Assert.That(HeatmapMapping.AutoRange(settings, new Vector2(1, 5), null), Is.EqualTo(new Vector2(0, 5)));
            Assert.That(HeatmapMapping.AutoRange(settings, new Vector2(-4, -1), null), Is.EqualTo(new Vector2(-4, 0)));

            settings.colormap = Colormap.RdBu;
            Assert.That(HeatmapMapping.AutoRange(settings, new Vector2(-2, 5), null), Is.EqualTo(new Vector2(-5, 5)));
            Assert.That(ColormapField.Texture(Colormap.BrBG), Is.Not.Null);
        }

        [Test]
        public void TheAutoRangeGoesFromZeroToTheHighestValue()
        {
            var mapping = Of(new HeatmapDisplaySettings(), 19.2f, null);
            Assert.That((mapping.Min, mapping.Max), Is.EqualTo((0f, 19.2f)));
            Assert.That(mapping.ClipsAbove, Is.False);
            Assert.That(mapping.Transparent, Is.False);
        }

        [Test]
        public void AManualRangeBelowTheHighestValueClipsAbove()
        {
            var settings = new HeatmapDisplaySettings { manualRange = true, min = -1, max = 5 };
            var mapping = Of(settings, 19.2f, null);
            Assert.That((mapping.Min, mapping.Max), Is.EqualTo((-1f, 5f)), "a negative min kept");
            Assert.That(mapping.ClipsAbove, Is.True);
        }

        [Test]
        public void ThePercentileRangeIsAutoOnly_AndTheWholeRangeUntilTheValuesAreRead()
        {
            var settings = new HeatmapDisplaySettings { percentileRange = true };
            Assert.That(Of(settings, 10, null).Max, Is.EqualTo(10));

            var mapping = Of(settings, 10, new Vector2(1, 8));
            Assert.That((mapping.Min, mapping.Max, mapping.ClipsAbove), Is.EqualTo((1f, 8f, true)));

            settings.manualRange = true;
            settings.max = 4;
            Assert.That(Of(settings, 10, new Vector2(1, 8)).Max, Is.EqualTo(4));
        }

        [Test]
        public void BelowMinTransparentIsPassedToTheShader()
        {
            var settings = new HeatmapDisplaySettings { belowMin = HeatmapBelowMin.Transparent, scale = HeatmapScale.Log };
            Assert.That(Of(settings, 2, null).ShaderParameters, Is.EqualTo(new Vector4(0, 2, 1, 1)));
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
        public void EachViewsSettingsAreSavedWithTheirColorMapByName_AnUnknownOneReadAsItsDefault()
        {
            AssertSavedByName<HeatmapDisplaySettings>(Colormap.Turbo);
            AssertSavedByName<PathDisplaySettings>(Colormap.Turbo);
            AssertSavedByName<BufferViewSettings>(Colormap.Viridis);
        }

        private static void AssertSavedByName<T>(Colormap defaultColormap) where T : ColorScaleSettings, new()
        {
            Assert.That(new T().colormap, Is.EqualTo(defaultColormap));

            var json = JsonUtility.ToJson(new T { colormap = Colormap.Magma, opacity = 0.5f });
            StringAssert.Contains("\"Magma\"", json);
            Assert.That(JsonUtility.FromJson<T>(json).colormap, Is.EqualTo(Colormap.Magma));

            var unknown = JsonUtility.FromJson<T>(json.Replace("Magma", "Removed"));
            Assert.That(unknown.colormap, Is.EqualTo(defaultColormap));
            Assert.That(unknown.opacity, Is.EqualTo(0.5f));
        }

        [Test]
        public void ATrajectorySavedBeforeItHadColors_IsBlueToRedAndOpaque()
        {
            var settings = JsonUtility.FromJson<PathDisplaySettings>(
                "{\"lineWidth\":0.05,\"showMarkers\":false,\"showRotations\":true}");

            Assert.That((settings.colormap, settings.opacity, settings.lineWidth),
                Is.EqualTo((Colormap.Turbo, 1f, 0.05f)));
        }

        [Test]
        public void ATrajectory_IsColoredByTime_FromItsColorMapsFirstColorToItsLast_AtItsOpacity()
        {
            var result = Trajectory();
            var slots = Slots();
            var state = JsonUtility.ToJson(
                new PathDisplaySettings { colormap = Colormap.Viridis, opacity = 0.5f });
            using var view = new PathViewInstance(result, slots, state);
            view.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));

            var colors = ColormapField.Texture(Colormap.Viridis);
            var comparer = new ColorEqualityComparer(1e-3f);
            Assert.That(view.ColorAt(result.TimeRange.Start),
                Is.EqualTo(WithAlpha(colors.GetPixel(0, 0), 0.5f)).Using(comparer));
            Assert.That(view.ColorAt(result.TimeRange.End),
                Is.EqualTo(WithAlpha(colors.GetPixel(colors.width - 1, 0), 0.5f)).Using(comparer));
            var legend = slots.Legend.Value;
            Assert.That((legend.Title, legend.Gradient, legend.Min, legend.Max, legend.Unit),
                Is.EqualTo(("Time", colors, 2f, 12f, "s")));
        }

        private static PathOverTime Trajectory() => new() { TimeRange = new TimeRange(2, 12) };

        private static Color WithAlpha(Color color, float alpha) => new(color.r, color.g, color.b, alpha);

        [Test]
        public void TheSettingsChanged_AreTheNextViewsOfTheirKind_ALayoutKeepingItsOwn()
        {
            var saved = 0;
            var changed = 0;
            var first = new ColorScale<HeatmapDisplaySettings>(Slots(() => saved++), null, "Tests.A", () => changed++);
            first.Settings.colormap = Colormap.Magma;
            first.Settings.manualRange = true;
            first.SettingsChanged();

            Assert.That((changed, saved), Is.EqualTo((1, 1)));
            Assert.That(new ColorScale<HeatmapDisplaySettings>(Slots(), null, "Tests.A").SaveState(),
                Is.EqualTo(first.SaveState()));
            Assert.That(new ColorScale<HeatmapDisplaySettings>(Slots(), null, "Tests.B").SaveState(),
                Is.EqualTo(JsonUtility.ToJson(new HeatmapDisplaySettings())));
            var layout = JsonUtility.ToJson(new HeatmapDisplaySettings { colormap = Colormap.Greys });
            Assert.That(new ColorScale<HeatmapDisplaySettings>(Slots(), layout, "Tests.A").SaveState(),
                Is.EqualTo(layout));
        }

        [Test]
        public void EachKindOfViews_StartsFromTheLastSettingsOfItsKind()
        {
            Remember<HeatmapDisplaySettings>("HeatmapDisplay." + nameof(PositionHeatmapAnalysisResult));
            Remember<PathDisplaySettings>("TrajectoryDisplay");
            Remember<BufferViewSettings>("BufferView.Depth");
            var heatmap = new PositionHeatmapAnalysisResult(new SpatialValues(new TriangleGridSampler()));

            try
            {
                Assert.That(ColorsOf<HeatmapDisplaySettings>(new AnalysisResultView(heatmap,
                    new ResultDescription("Position Heatmap", 1, "", new TimeRange(0, 10)))), Is.EqualTo(Remembered));
                using (var trajectory = new PathViewInstance(Trajectory(), Slots(), null))
                    Assert.That(ColorsOf<PathDisplaySettings>(trajectory), Is.EqualTo(Remembered));
                Assert.That(ColorsOf<BufferViewSettings>(new BufferViewportView(BufferView.Depth)),
                    Is.EqualTo(Remembered));
                Assert.That(ColorsOf<BufferViewSettings>(new BufferViewportView(BufferView.Normals)),
                    Is.EqualTo((Colormap.Viridis, 1f)));
            }
            finally
            {
                heatmap.Release();
            }
        }

        [Test]
        public void ATrajectory_RemembersItsLineWidth_SetFromItsToolbar()
        {
            var slots = Slots();
            using (new PathViewInstance(Trajectory(), slots, null))
                slots.ToolbarControl.Value.Changed(0.3f);

            using var next = new PathViewInstance(Trajectory(), Slots(), null);
            Assert.That(JsonUtility.FromJson<PathDisplaySettings>(next.SaveState()).lineWidth, Is.EqualTo(0.3f));
        }

        private static readonly (Colormap, float) Remembered = (Colormap.Magma, 0.25f);

        // Changes the colors of a view of that kind, as its fields do.
        private static void Remember<T>(string kind) where T : ColorScaleSettings, new()
        {
            var scale = new ColorScale<T>(Slots(), null, kind);
            (scale.Settings.colormap, scale.Settings.opacity) = Remembered;
            scale.SettingsChanged();
        }

        private static (Colormap, float) ColorsOf<T>(IViewportView view) where T : ColorScaleSettings
        {
            using var shown = view.Show(Slots(), null);
            return ColorsOf<T>(shown);
        }

        private static (Colormap, float) ColorsOf<T>(IViewportViewInstance shown) where T : ColorScaleSettings
        {
            var settings = JsonUtility.FromJson<T>(shown.SaveState());
            return (settings.colormap, settings.opacity);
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
            var result = new PositionHeatmapAnalysisResult(new SpatialValues(new TriangleGridSampler()))
                { TimeRange = new TimeRange(0, 10) };
            result.PresenceDuration.TimeRange = result.TimeRange;
            var view = new AnalysisResultView(result,
                new ResultDescription("Position Heatmap", 1, "", new TimeRange(0, 10)));
            var views = new ViewportViews(new IViewportView[] { view });
            var overlays = new[] { new VisualElement(), new VisualElement() };
            var hosts = new[]
            {
                new ViewportViewHost(views, overlays[0], new Annotations(), null),
                new ViewportViewHost(views, overlays[1], new Annotations(), null)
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
                result.Release();
            }
        }
    }
}
