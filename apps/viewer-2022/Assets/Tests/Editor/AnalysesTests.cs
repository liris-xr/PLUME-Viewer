using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PLUME.UI.Element;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.EyeGaze;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    internal sealed class WordResult : AnalysisModuleResult
    {
        public string Word;
    }

    internal sealed class WordParameters : AnalysisParameters
    {
        public string Word;
    }

    // Parameters of nothing, which never wait for an input.
    internal sealed class NoParameters : AnalysisParameters
    {
    }

    // An analysis as an addon writes one, in an assembly of its own. Internal only to stay out of the viewer's Window
    // menu in the editor, which lists the public ones.
    internal sealed class WordAnalysis : Analysis<WordParameters, WordResult>
    {
        // What only the analysis tells is missing, as the eye gaze heatmap tells its gaze frame; null for nothing.
        public static string MissingSetting;

        public override string Title => "Word";

        protected internal override string MissingInput(WordParameters parameters) =>
            base.MissingInput(parameters) ?? MissingSetting;

        protected override WordResult NewResult(WordParameters parameters) => new() { Word = parameters.Word };

        protected override Task Fill(WordResult result, WordParameters parameters) => Task.CompletedTask;

        protected internal override ResultCard CardOf(WordResult result, Func<Guid, string> nameOf) =>
            new(result.Word, $"Letters: {result.Word.Length}", null, Array.Empty<ResultParameter>());
    }

    // Results an addon builds on the viewer's spatial values: one value per object, and values per vertex.
    internal sealed class DwellResult : SpatialValues
    {
        public DwellResult() : base("Dwell", "s", "all dwell")
        {
        }
    }

    internal sealed class WearResult : SpatialValues
    {
        public WearResult() : base("Wear", "mm", "all wear", HeatmapSamplePoints.MeshVertices)
        {
        }
    }

    // An addon's analysis of a result on a brick, generated empty.
    internal abstract class BrickAnalysis<TResult> : Analysis<NoParameters, TResult>
        where TResult : AnalysisModuleResult, new()
    {
        protected override TResult NewResult(NoParameters parameters) => new();

        protected override Task Fill(TResult result, NoParameters parameters) => Task.CompletedTask;

        protected internal override ResultCard CardOf(TResult result, Func<Guid, string> nameOf) =>
            new("", "", null, Array.Empty<ResultParameter>());
    }

    internal sealed class DwellAnalysis : BrickAnalysis<DwellResult>
    {
        public override string Title => "Dwell";
    }

    internal sealed class WearAnalysis : BrickAnalysis<WearResult>
    {
        public override string Title => "Wear";
    }

    // The viewer's trajectory result, generated empty.
    internal sealed class PathAnalysis : BrickAnalysis<TrajectoryAnalysisModuleResult>
    {
        public override string Title => "Path";
    }

    // A result an addon shows with a view of its own, which offers its settings once updated.
    internal sealed class MarksResult : AnalysisModuleResult, IShownInViewports
    {
        public IViewportViewInstance Show(ViewportSlots slots, string savedState) => new View(slots);

        private sealed class View : IViewportViewInstance
        {
            private readonly ViewportSlots _slots;

            public View(ViewportSlots slots) => _slots = slots;

            public void Update(in ViewportFrame frame) => _slots.Settings ??= new Label("Marks");

            public string SaveState() => null;

            public void Dispose()
            {
            }
        }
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
        private Analyses _analyses;
        private ViewerDockPanels _panels;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Player");
            _player = _host.AddComponent<Viewer.Player.Player>();
            _analyses = new Analyses(_player, new[] { typeof(WordAnalysis) });
            _panels = new ViewerDockPanels(null, _player, _analyses);
        }

        [TearDown]
        public void TearDown()
        {
            WordAnalysis.MissingSetting = null;
            _panels.Dispose();
            _analyses.Dispose();
            Object.DestroyImmediate(_host);
        }

        [Test]
        public void AnAnalysisOfAnotherAssembly_IsAPanelKindOfTheWindowMenu()
        {
            Assert.That(_panels.Kinds.Select(kind => kind.Name), Is.EqualTo(new[]
            {
                "Hierarchy", "Inspector", "Preview", "Word", "Visualizers", "Markers", "Timeline"
            }));
            // The Window menu lists the kinds, those of the Analysis family in its Analysis submenu.
            Assert.That(_panels.Kinds.Single(kind => kind.Name == "Word").Family, Is.EqualTo("Analysis"));
            Assert.That(_panels.Create("Word", null).Content, Is.SameAs(_analyses.PanelOf("Word").Root));
        }

        [Test]
        public void TheBuiltInAnalyses_AreFoundInTheirOrder_ThenTheAddons()
        {
            using var found = new Analyses(_player, Analyses.Find());

            // The package's sample addons are imported in this project (see ProximitySampleTests).
            Assert.That(found.Titles, Is.EqualTo(new[]
            {
                "Position Heatmap", "Eye Gaze Heatmap", "Interaction Heatmap", "Trajectory", "Controller Pointing",
                "Proximity per Object"
            }));
            // Each in an assembly of its own, its parameters' enum fields typed from it.
            Assert.That(found.PanelOf("Eye Gaze Heatmap").Root.Q<EnumField>("Granularity").value,
                Is.EqualTo(EyeGazeGranularity.Surface));
            Assert.That(found.PanelOf("Interaction Heatmap").Root.Q<EnumField>("Interaction").value,
                Is.EqualTo(InteractionType.Select));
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

            WordAnalysis.MissingSetting = "Choose the gaze frame to generate.";
            panel.Generate();
            // Back, so that the panel tells why the generation failed rather than what is missing.
            WordAnalysis.MissingSetting = null;
            _analyses.Refresh();

            var message = panel.Root.Q<HelpBox>("generation-message");
            Assert.That((message.text, message.messageType),
                Is.EqualTo(("Choose the gaze frame to generate.", HelpBoxMessageType.Error)));
            Assert.That(panel.Root.Query(className: "result-entry").ToList(), Is.Empty);
        }

        [Test]
        public void TheViewerClosingWhileAnAnalysisGenerates_CancelsIt()
        {
            var analyses = new Analyses(_player, new[] { typeof(FillingAnalysis) });
            using var viewport = new TestViewport(_player.Views, ViewportViews.Analysis);
            analyses.Open(TenSeconds);
            var generate = analyses.PanelOf("Filling").Root.Q<Button>("generate-btn");

            analyses.PanelOf("Filling").Generate();
            analyses.Refresh();
            Assert.That(generate.style.display.value, Is.EqualTo(DisplayStyle.None), "generating");

            analyses.Dispose();

            Assert.That(_player.IsAnalysisGenerating, Is.False);
            Assert.That(viewport.View, Is.Null, "the result discarded");
        }

        [Test]
        public void AResultsCard_TellsTheTimeRangeOfThePanel()
        {
            _analyses.Open(TenSeconds);
            var panel = _analyses.PanelOf("Word");
            panel.Root.Q<TimeRangeField>("time-range").value = new TimeRange(2, 7.5).ClampedTo(TenSeconds);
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
            using var analyses = new Analyses(_player,
                new[] { typeof(DwellAnalysis), typeof(WearAnalysis), typeof(PathAnalysis) });
            var viewports = titles.Select(_ => new TestViewport(_player.Views, ViewportViews.Analysis)).ToList();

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

                Assert.That(viewports.Select(viewport => viewport.View.Warnings.Single()),
                    Is.All.EqualTo("Nothing found in this time range."));
            }
            finally
            {
                foreach (var viewport in viewports)
                    viewport.Dispose();
            }
        }

        [Test]
        public void AnAddonsResultWithAViewOfItsOwn_IsShownInViewports()
        {
            using var analyses = new Analyses(_player, new[] { typeof(MarksAnalysis) });
            using var viewport = new TestViewport(_player.Views, ViewportViews.Analysis);

            analyses.Open(TenSeconds);
            analyses.PanelOf("Marks").Generate();
            viewport.Host.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));

            Assert.That(((AnalysisResultView)viewport.View).Result, Is.InstanceOf<MarksResult>());
            Assert.That(((Label)viewport.Host.Slots.Settings).text, Is.EqualTo("Marks"));
        }

        [Test]
        public void AnAddonsResultOnAPlotBrick_IsShownInViewports_AndExported()
        {
            using var analyses = new Analyses(_player, new[] { typeof(DwellAnalysis), typeof(WearAnalysis) });
            // Empty Analysis viewports, where new results show.
            var viewports = new[]
            {
                new TestViewport(_player.Views, ViewportViews.Analysis),
                new TestViewport(_player.Views, ViewportViews.Analysis)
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
                    Assert.That(card.Q(className: "result-controls__show-in"), Is.Not.Null, "offered in viewports");

                Assert.That(viewports.Select(viewport => (viewport.View as AnalysisResultView)?.Result.GetType()),
                    Is.EqualTo(new[] { typeof(DwellResult), typeof(WearResult) }));
                foreach (var viewport in viewports)
                {
                    // No camera in tests: the heatmap is not drawn, but its display settings are offered.
                    viewport.Host.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));
                    Assert.That(viewport.Host.Slots.Settings, Is.Not.Null, viewport.View.Name);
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
