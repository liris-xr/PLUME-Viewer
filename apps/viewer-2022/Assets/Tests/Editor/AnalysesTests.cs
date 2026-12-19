using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PLUME.UI.Element;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.EyeGaze;
using PLUME.Viewer.Analyses.Interaction;
using PLUME.Viewer.Analyses.Trajectory;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    internal sealed class WordResult : AnalysisResult
    {
        public string Word;
    }

    internal sealed class WordParameters : AnalysisParameters
    {
        // What only the analysis tells is missing, as the eye gaze heatmap tells its gaze frame; null for nothing.
        public static string MissingSetting;

        public string Word;
        public TimeRange Range;

        protected override void OnValidate()
        {
            if (MissingSetting != null)
                throw new ParameterException(nameof(Word), MissingSetting);
        }
    }

    // Parameters of nothing, which never wait for an input.
    internal sealed class NoParameters : AnalysisParameters
    {
    }

    // An analysis as an addon writes one, in an assembly of its own. Internal only to stay out of the viewer's Window
    // menu in the editor, which lists the public ones.
    internal sealed class WordAnalysis : Analysis<WordParameters, WordResult>
    {
        public override string Title => "Word";

        public override Task<WordResult> Generate(WordParameters parameters) =>
            Task.FromResult(new WordResult { Word = parameters.Word });

        protected internal override void Describe(WordResult result, ResultCard card) =>
            card.AddRow("Letters", $"{result.Word.Length}");
    }

    // Results an addon builds on the viewer's spatial values: one value per object, and values per vertex.
    internal sealed class DwellResult : AnalysisResult
    {
        public readonly SpatialValues Dwell = new(new ObjectSampler()) { Name = "Dwell", Unit = "s" };
    }

    internal sealed class WearResult : AnalysisResult
    {
        public readonly SpatialValues Wear = new(new VertexSampler()) { Name = "Wear", Unit = "mm" };
    }

    // An addon's analysis of a result on a brick, generated empty.
    internal abstract class BrickAnalysis<TResult> : Analysis<NoParameters, TResult>
        where TResult : AnalysisResult, new()
    {
        public override Task<TResult> Generate(NoParameters parameters) => Task.FromResult(new TResult());
    }

    internal sealed class DwellAnalysis : BrickAnalysis<DwellResult>
    {
        public override string Title => "Dwell";
    }

    internal sealed class WearAnalysis : BrickAnalysis<WearResult>
    {
        public override string Title => "Wear";
    }

    // A path over time, generated empty.
    internal sealed class PathResult : AnalysisResult
    {
        public readonly PathOverTime Path = new();
    }

    internal sealed class PathAnalysis : BrickAnalysis<PathResult>
    {
        public override string Title => "Path";
    }

    // A result of a data set of each kind.
    internal sealed class MarksResult : AnalysisResult
    {
        public readonly PathOverTime Path = new();
        public readonly SpatialValues Dwell = new(new ObjectSampler()) { Name = "Dwell", Unit = "s" };
        public readonly ValueTable Counts = ValueTable.Quantities(("Marks", 0, ""));
    }

    internal sealed class MarksAnalysis : BrickAnalysis<MarksResult>
    {
        public override string Title => "Marks";
    }

    // The analyses as the main window lists and shows them, found wherever they are declared, e.g. by an addon.
    public class AnalysesTests
    {
        // The full range of a record of 10 s.
        private static readonly TimeRange TenSeconds = new TimeRange(0, 10).ClampedTo(new TimeRange(0, 10));

        private GameObject _host;
        private Viewer.Player.Player _player;
        private AnalysisPanels _analyses;
        private ViewerDockPanels _panels;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Player");
            _player = _host.AddComponent<Viewer.Player.Player>();
            _analyses = new AnalysisPanels(_player, new[] { typeof(WordAnalysis) });
            _panels = new ViewerDockPanels(null, _player, _analyses);
        }

        [TearDown]
        public void TearDown()
        {
            WordParameters.MissingSetting = null;
            _panels.Dispose();
            _analyses.Dispose();
            Object.DestroyImmediate(_host);
        }

        [Test]
        public void AnAnalysisOfAnotherAssembly_IsAPanelKindOfTheWindowMenu()
        {
            Assert.That(_panels.Kinds.Select(kind => kind.Name), Is.EqualTo(new[]
            {
                "Hierarchy", "Layers", "Inspector", "Preview", "Word", "Visualizers", "Markers", "Timeline"
            }));
            // The Window menu lists the kinds, those of the Analysis family in its Analysis submenu.
            Assert.That(_panels.Kinds.Single(kind => kind.Name == "Word").Family, Is.EqualTo("Analysis"));
            Assert.That(_panels.Create("Word", null).Content, Is.SameAs(_analyses.PanelOf("Word").Root));
        }

        [Test]
        public void TheBuiltInAnalyses_AreFoundInTheirOrder_ThenTheAddons()
        {
            using var found = new AnalysisPanels(_player, AnalysisPanels.Find());
            found.Open(TenSeconds);

            // The package's sample addons are imported in this project (see ProximitySampleTests).
            Assert.That(found.Titles, Is.EqualTo(new[]
            {
                "Position Heatmap", "Eye Gaze Heatmap", "Interaction Heatmap", "Trajectory", "Scanpath",
                "Controller Pointing", "Gaze Path", "Proximity per Object"
            }));
            // Each in an assembly of its own, its parameters' enum fields typed from it.
            Assert.That(found.PanelOf("Eye Gaze Heatmap").Root.Q<EnumField>("Granularity").value,
                Is.EqualTo(EyeGazeGranularity.Surface));
            Assert.That(found.PanelOf("Interaction Heatmap").Root.Q<EnumField>("Interaction").value,
                Is.EqualTo(InteractionType.Select));
        }

        [Test]
        public void TheViewersOwnVisualizers_AreFound_WithTheAddons()
        {
            // The viewer's assembly doesn't reference itself: it is searched as the addons' are.
            Assert.That(VisualizerHost.Find(), Does.Contain(typeof(EyeGazeVisualizer)));
        }

        [Test]
        public void Generate_WaitsForTheMissingInput_ThenAddsAResult()
        {
            _analyses.Open(TenSeconds);
            var panel = _analyses.PanelOf("Word");
            var generate = panel.Root.Q<Button>("generate-btn");
            var message = panel.Root.Q<HelpBox>("generation-message");

            _analyses.Refresh();

            Assert.That(generate.enabledSelf, Is.False);
            Assert.That(message.text, Is.EqualTo("Choose the word to generate."));

            panel.Root.Q<TextField>("Word").value = "plume";
            _analyses.Refresh();

            Assert.That(generate.enabledSelf, Is.True);
            Assert.That(message.style.display.value, Is.EqualTo(DisplayStyle.None));

            panel.Generate();

            var cards = panel.Root.Query(className: "result-entry").ToList();
            Assert.That(cards, Has.Count.EqualTo(1));
            Assert.That(cards[0].Q<Label>("result-outcome").text, Is.EqualTo("Letters: 5"));
        }

        [Test]
        public void InputsGoneMissingOnceGenerateWasOffered_FailTheGenerationWithTheAnalysisOwnMessage()
        {
            _analyses.Open(TenSeconds);
            var panel = _analyses.PanelOf("Word");
            panel.Root.Q<TextField>("Word").value = "plume";
            _analyses.Refresh();
            Assert.That(panel.Root.Q<Button>("generate-btn").enabledSelf, Is.True);

            WordParameters.MissingSetting = "Choose the gaze frame to generate.";
            panel.Generate();
            // Back, so that the panel tells why the generation failed rather than what is missing.
            WordParameters.MissingSetting = null;
            _analyses.Refresh();

            var message = panel.Root.Q<HelpBox>("generation-message");
            Assert.That((message.text, message.messageType),
                Is.EqualTo(("Choose the gaze frame to generate.", HelpBoxMessageType.Error)));
            Assert.That(panel.Root.Query(className: "result-entry").ToList(), Is.Empty);
        }

        [Test]
        public void TheViewerClosingWhileAnAnalysisGenerates_CancelsIt()
        {
            var analyses = new AnalysisPanels(_player, new[] { typeof(FillingAnalysis) });
            analyses.Open(TenSeconds);
            var generate = analyses.PanelOf("Filling").Root.Q<Button>("generate-btn");

            analyses.PanelOf("Filling").Generate();
            analyses.Refresh();
            Assert.That(generate.style.display.value, Is.EqualTo(DisplayStyle.None), "generating");

            analyses.Dispose();

            Assert.That(_player.IsAnalysisGenerating, Is.False);
            Assert.That(_player.Views.InCategory(ViewportViews.Analysis), Is.Empty, "the result discarded");
            Assert.That(_player.Layers.All, Is.Empty);
        }

        [Test]
        public void AResultsCard_TellsTheTimeRangeOfThePanel()
        {
            _analyses.Open(TenSeconds);
            var panel = _analyses.PanelOf("Word");
            panel.Root.Q<ParameterField>("Range").Q<TimeRangeField>().value = new TimeRange(2, 7.5).ClampedTo(TenSeconds);
            panel.Root.Q<TextField>("Word").value = "plume";

            panel.Generate();

            var row = panel.Root.Q(className: "result-entry").Q(className: "result-field");
            Assert.That(row.Q<Label>(className: "result-field__label").text, Is.EqualTo("Time range"));
            Assert.That(row.Q<Label>(className: "result-field__value").text, Is.EqualTo("0:02–0:07.5"));
        }

        [Test]
        public void AnEmptyResult_IsKeptWithAWarning_OnItsCardAndInItsViewport()
        {
            var titles = new[] { "Dwell", "Wear", "Path" };
            using var analyses = new AnalysisPanels(_player,
                new[] { typeof(DwellAnalysis), typeof(WearAnalysis), typeof(PathAnalysis) });
            // Each result in a layer of its own, as without a window to ask in, shown in a viewport of its own.
            var viewports = titles.Select(_ => TestViewport.Create(_player.Views, _player.Layers)).ToList();

            try
            {
                analyses.Open(TenSeconds);
                foreach (var title in titles)
                {
                    var panel = analyses.PanelOf(title);
                    panel.Generate();

                    var card = panel.Root.Q(className: "result-entry");
                    Assert.That(card, Is.Not.Null, title);
                    Assert.That(card.Q("result-notes").Q<HelpBox>().text,
                        Is.EqualTo("Nothing found in this time range."), title);
                }

                Assert.That(viewports.Select(viewport => viewport.ShownViews().Single().Warnings.Single()),
                    Is.All.EqualTo("Nothing found in this time range."));
            }
            finally
            {
                foreach (var viewport in viewports)
                    viewport.Dispose();
            }
        }

        [Test]
        public void EveryDataSetOfAResult_IsOnItsCard_AndTheViewportsShowTheirKinds()
        {
            using var analyses = new AnalysisPanels(_player, new[] { typeof(MarksAnalysis) });
            using var viewport = TestViewport.Create(_player.Views, _player.Layers);

            analyses.Open(TenSeconds);
            analyses.PanelOf("Marks").Generate();
            viewport.UpdateWithoutCamera();

            Assert.That(viewport.Layer.Name, Is.EqualTo("Marks 1"), "a new layer named after it");
            Assert.That(viewport.ShownViews().Single().Name, Is.EqualTo("Marks 1"), "its first data set in it");
            Assert.That(viewport.Shown.Single().Slots.Settings, Is.Not.Null, "the path's settings");
            Assert.That(_player.Views.InCategory(ViewportViews.Analysis).Select(view => view.Name),
                Is.EqualTo(new[] { "Marks 1", "Marks 1 · Dwell" }), "the heatmap listed, the table not");
            var card = analyses.PanelOf("Marks").Root.Q(className: "result-entry");
            Assert.That(card.Query<ValueTableElement>().ToList(), Has.Count.EqualTo(3), "a table each");
            Assert.That(card.Query(className: "result-controls__show-in").ToList(), Has.Count.EqualTo(2));
            Assert.That(card.Q<Button>("export-btn").style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void AnAddonsResultOnAPlotBrick_IsShownInViewports_AndExported()
        {
            using var analyses = new AnalysisPanels(_player, new[] { typeof(DwellAnalysis), typeof(WearAnalysis) });
            // Viewports showing no layer, where the layer of a new result shows.
            var viewports = new[]
            {
                TestViewport.Create(_player.Views, _player.Layers),
                TestViewport.Create(_player.Views, _player.Layers)
            };

            try
            {
                analyses.Open(TenSeconds);
                analyses.PanelOf("Dwell").Generate();
                analyses.PanelOf("Wear").Generate();

                var dwell = analyses.PanelOf("Dwell").Root.Q(className: "result-entry");
                var wear = analyses.PanelOf("Wear").Root.Q(className: "result-entry");
                Assert.That(dwell.Q<ValueTableElement>(), Is.Not.Null, "its values, exported as CSV");
                Assert.That(wear.Q<Button>("export-btn").style.display.value, Is.EqualTo(DisplayStyle.Flex),
                    "exported as point clouds");
                foreach (var card in new[] { dwell, wear })
                    Assert.That(card.Q(className: "result-controls__show-in"), Is.Not.Null, "offered to the layers");

                Assert.That(viewports.Select(viewport =>
                        (viewport.ShownViews().Single() as AnalysisResultView)?.Result.GetType()),
                    Is.EqualTo(new[] { typeof(DwellResult), typeof(WearResult) }));
                foreach (var viewport in viewports)
                {
                    // No camera in tests: the heatmap is not drawn, but its display settings are offered.
                    viewport.UpdateWithoutCamera();
                    Assert.That(viewport.Shown.Single().Slots.Settings, Is.Not.Null, viewport.Layer.Name);
                }
            }
            finally
            {
                foreach (var viewport in viewports)
                    viewport.Dispose();
            }
        }
    }
}
