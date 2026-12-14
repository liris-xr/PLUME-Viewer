using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    internal sealed class WordResult : AnalysisModuleResult
    {
        public string Word;
    }

    internal struct WordParameters : IAnalysisParameters
    {
        public string Word;

        public string MissingInput(Record record) => string.IsNullOrEmpty(Word) ? "Type a word to generate." : null;
    }

    // An analysis as an addon writes one, in an assembly of its own, its options in its Resources folder. Internal
    // only to stay out of the viewer's Window menu in the editor, which lists the public ones.
    internal sealed class WordAnalysis : AnalysisModule<WordResult, WordParameters>
    {
        private TextField _word;

        public override string Title => "Word";

        protected internal override string OptionsPath => "word_options";

        protected internal override void SetUpOptions(VisualElement options) => _word = options.Q<TextField>("word");

        protected internal override WordParameters ReadParameters(ulong startTime, ulong endTime) =>
            new() { Word = _word.value };

        protected internal override IEnumerator GenerationOf(WordParameters parameters)
        {
            BeginResult(new WordResult { Word = parameters.Word });
            yield break;
        }

        protected internal override ResultCard CardOf(WordResult result, Func<Guid, string> nameOf) =>
            new(0, 0, result.Word, $"Letters: {result.Word.Length}", null, Array.Empty<ResultParameter>());
    }

    // The analyses as the main window lists and shows them, found wherever they are declared, e.g. by an addon.
    public class AnalysesTests
    {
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
        public void TheBuiltInAnalyses_AreFoundInTheirOrder()
        {
            using var found = new Analyses(_player, Analyses.Find());

            Assert.That(found.Titles,
                Is.EqualTo(new[] { "Position Heatmap", "Eye Gaze Heatmap", "Interaction Heatmap", "Trajectory" }));
        }

        [Test]
        public void Generate_WaitsForTheMissingInput_ThenAddsAResult()
        {
            _analyses.Open(10_000_000_000);
            var panel = _analyses.PanelOf("Word");
            var generate = panel.Root.Q<Button>("generate-btn");
            var message = panel.Root.Q<HelpBox>("generation-message");

            _analyses.Refresh();

            Assert.That(generate.enabledSelf, Is.False);
            Assert.That(message.text, Is.EqualTo("Type a word to generate."));

            panel.Root.Q<TextField>("word").value = "plume";
            _analyses.Refresh();

            Assert.That(generate.enabledSelf, Is.True);
            Assert.That(message.style.display.value, Is.EqualTo(DisplayStyle.None));

            panel.Generate();

            var cards = panel.Root.Query(className: "result-entry").ToList();
            Assert.That(cards, Has.Count.EqualTo(1));
            Assert.That(cards[0].Q<Label>("result-outcome").text, Is.EqualTo("Letters: 5"));
        }
    }
}
