using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // A heatmap filled over steps, drawing nothing without a GPU.
    internal sealed class FillingResult : AnalysisResult, IDisposable
    {
        public readonly SpatialValues Test = new(new ObjectSampler()) { Name = "Test", Unit = "s" };

        // Whether the viewports still showed it when it was released, once per release.
        public readonly List<bool> ShownWhenDisposed = new();
        public Func<bool> IsShown = () => false;
        public int Disposals;

        public void Dispose()
        {
            Disposals++;
            ShownWhenDisposed.Add(IsShown());
        }
    }

    // A view of a result stacked in layers, drawing nothing, named after its result as a visualizer's view is.
    internal sealed class FakeLayerView : IViewportView
    {
        public Func<string> NameOf;

        public FakeLayerView(string id, string name) => (Id, _name) = (id, name);

        private readonly string _name;
        public string Id { get; }
        public string Name => NameOf?.Invoke() ?? _name;
        public string Category => ViewportViews.Visualizers;
        public string Caption => Name;
        public IReadOnlyList<string> Warnings => Array.Empty<string>();

        // The slots it was last shown in, and how many times it was updated.
        public ViewportSlots Slots;
        public int Updates;
        public bool CoversRender;
        public string Message;

        public IViewportViewInstance Show(ViewportSlots slots, string savedState)
        {
            Slots = slots;
            return new Instance(this);
        }

        private sealed class Instance : IViewportViewInstance
        {
            private readonly FakeLayerView _view;

            public Instance(FakeLayerView view) => _view = view;

            public void Update(in ViewportFrame frame)
            {
                _view.Updates++;
                _view.Slots.CoversRender = _view.CoversRender;
                _view.Slots.Message = _view.Message != null ? (_view.Message, HelpBoxMessageType.Info) : null;
            }

            public string SaveState() => null;

            public void Dispose()
            {
            }
        }
    }

    // An analysis whose generation takes frames before returning its result, as the viewer runs it; the tests resume the
    // frames.
    internal sealed class FillingAnalysis : Analysis<NoParameters, FillingResult>
    {
        public FillingResult Result = new();
        public int Frames = 4;

        // What the generation awaits the viewer's frames through, as the replay of a record would: the viewer's when
        // generated from its panel.
        public RecordQueries Queries;

        // Why the generation fails once a frame is filled, for the user, or a bug then; null for neither.
        public string Failure;
        public Exception Bug;

        public override string Title => "Filling";

        public override async Task<FillingResult> Generate(NoParameters parameters)
        {
            for (var i = 0; i < Frames; i++)
            {
                // As the replay of the frames tells it.
                Progress = (float)i / Frames;
                await (Queries ?? Running).NextFrame();

                if (Failure != null)
                    throw new AddonException(Failure);
                if (Bug != null)
                    throw Bug;
            }

            return Result;
        }

        // Starts generating this result over that many frames, without a record.
        public Task Start(FillingResult result, int frames)
        {
            Result = result;
            Frames = frames;
            Queries = new RecordQueries(null, null, null, default);
            return Run(new NoParameters(), Queries);
        }

        // As the viewer does once per frame.
        public void ResumeUntilEnded()
        {
            for (var frame = 0; Status == AnalysisStatus.Generating; frame++)
            {
                Assert.Less(frame, 1000, "the generation goes on at each frame");
                Resume();
            }
        }
    }

    // Viewports without a player, showing their render: their layers' entries are shown, as a Viewport's are.
    internal static class TestViewport
    {
        public static ViewportViewModel Create(ViewportViews views, AnalysisLayers layers)
        {
            var overlay = new VisualElement();
            var annotations = new Annotations();
            return new ViewportViewModel(views, layers, new ViewportLayerStack(views, overlay, annotations, null),
                null);
        }

        // The views it shows, the bottom one first.
        public static List<IViewportView> ShownViews(this ViewportViewModel viewport) =>
            viewport.Shown.Select(shown => shown.View).ToList();

        // As before its camera renders, without a camera.
        public static void UpdateWithoutCamera(this ViewportViewModel viewport) =>
            viewport.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));
    }

    // The results of an analysis, as its panel sees them: numbered and named, listed for the layers, discarded and
    // exported. Without a GPU, the viewports draw nothing.
    public class AnalysisResultsTests
    {
        private FillingAnalysis _analysis;
        private ViewportViews _views;
        private AnalysisResults<NoParameters, FillingResult> _results;

        [SetUp]
        public void SetUp()
        {
            _analysis = new FillingAnalysis();
            _views = new ViewportViews(Array.Empty<IViewportView>());
            _results = new AnalysisResults<NoParameters, FillingResult>(_analysis, _views,
                (_, number) => new ResultDescription("Test", number, "", default));
        }

        [TearDown]
        public void TearDown()
        {
            _analysis.CancelGeneration();
            _results.Dispose();
        }

        private FillingResult Generate()
        {
            var result = new FillingResult();
            _analysis.Start(result, 2);
            _analysis.ResumeUntilEnded();
            return result;
        }

        [Test]
        public void ACompleteGeneration_AddsItsResult_ItsViewsListedFirst()
        {
            var added = new List<(FillingResult Result, bool Listed)>();
            _results.Added += result => added.Add((result, _views.All.Contains(_results.ViewOf(result))));

            var result = Generate();

            CollectionAssert.AreEqual(new[] { result }, _results.All);
            Assert.That(_results.ViewOf(result).Name, Is.EqualTo("Test 1"));
            CollectionAssert.AreEqual(new[] { _results.ViewOf(result) }, _views.All);
            CollectionAssert.AreEqual(new[] { _results.ViewOf(result) }, _results.LayerViewsOf(result));
            CollectionAssert.AreEqual(new[] { (result, true) }, added);
        }

        [Test]
        public void TheVisualizersDrawingAResult_AreViewsOfItToo_NamedAfterIt_AndLeaveWithIt()
        {
            var visualizer = new FakeLayerView("visualizer/scanpath", "Scanpath");
            var closed = new List<FillingResult>();
            using var results = new AnalysisResults<NoParameters, FillingResult>(_analysis, _views,
                (_, number) => new ResultDescription("Test", number, "", default),
                (_, name) =>
                {
                    visualizer.NameOf = name;
                    return new IViewportView[] { visualizer };
                }, closed.Add);
            var layers = new AnalysisLayers(_views);
            var result = Generate();
            var layer = layers.AddResult(visualizer, Array.Empty<AnalysisLayer>(), "Gaze").Single();

            Assert.That(results.LayerViewsOf(result), Is.EqualTo(new IViewportView[]
                { results.ViewOf(result), visualizer }));
            Assert.That(visualizer.NameOf(), Is.EqualTo("Test 1"));
            results.Rename(result, "Participant 3");
            Assert.That(visualizer.NameOf(), Is.EqualTo("Participant 3"));

            results.Delete(result);

            CollectionAssert.DoesNotContain(_views.All, visualizer);
            Assert.That(closed, Is.EqualTo(new[] { result }), "its visualizers closed");
            Assert.That(layer.Entries, Is.Empty, "left every layer");
        }

        [Test]
        public void ACancelledOrFailedGeneration_AddsNoResultNorView([Values] bool fails)
        {
            var result = new FillingResult();
            var added = 0;
            _results.Added += _ => added++;
            _analysis.Failure = fails ? "No usable gaze." : null;

            _analysis.Start(result, 4);
            if (!fails)
                _analysis.CancelGeneration();
            _analysis.ResumeUntilEnded();

            Assert.That(_results.All, Is.Empty);
            Assert.That(_views.All, Is.Empty);
            Assert.That(added, Is.Zero);
            Assert.That(result.Disposals, Is.Zero, "never returned");
        }

        [Test]
        public void DeletingAResult_NumbersTheNextOnesAgain_AndKeepsTheirNames()
        {
            var (first, second, third) = (Generate(), Generate(), Generate());
            _results.Rename(third, "Participant 3");
            var changes = 0;
            _results.Changed += () => changes++;

            _results.Delete(first);

            CollectionAssert.AreEqual(new[] { second, third }, _results.All);
            Assert.That(_results.ViewOf(second).Name, Is.EqualTo("Test 1"));
            Assert.That(_results.ViewOf(third).Name, Is.EqualTo("Participant 3"));
            Assert.That(_results.ViewOf(third).Description.DefaultName, Is.EqualTo("Test 2"));
            CollectionAssert.AreEqual(new[] { _results.ViewOf(second), _results.ViewOf(third) }, _views.All);
            Assert.That(first.Disposals, Is.EqualTo(1));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void RenamingAResult_RetitlesTheViewports_AndAnEmptyNameRestoresTheDefaultOne()
        {
            var result = Generate();
            var retitled = 0;
            _views.Changed += () => retitled++;

            _results.Rename(result, "Participant 3");

            Assert.That(_results.ViewOf(result).Name, Is.EqualTo("Participant 3"));
            Assert.That(retitled, Is.EqualTo(1));

            _results.Rename(result, " ");

            Assert.That(_results.ViewOf(result).Name, Is.EqualTo("Test 1"));
        }

        [Test]
        public void AnExport_TellsWhatItWroteWhere_OrWhyItFailed()
        {
            var result = Generate();
            Assert.That(_results.ExportOf(result), Is.Null);

            _results.Export(result, "C:/Exports", () => "Exported 2 files to");

            Assert.That(_results.ExportOf(result), Is.EqualTo(("Exported 2 files to", "C:/Exports", false)));

            LogAssert.Expect(LogType.Error, "Test 1 can't be exported to C:/Exports: Disk full");
            _results.Export(result, "C:/Exports", () => throw new IOException("Disk full"));

            Assert.That(_results.ExportOf(result), Is.EqualTo(("Export failed: Disk full", (string)null, true)));
        }
    }
}
