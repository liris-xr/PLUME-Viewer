using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // A heatmap filled over steps, drawing nothing without a GPU.
    internal sealed class FillingResult : AnalysisModuleResult, IHeatmapSource, IDisposable
    {
        // Whether the viewports still showed it when it was released, once per release.
        public readonly List<bool> ShownWhenDisposed = new();
        public Func<bool> IsShown = () => false;
        public int Disposals;

        public string ValueName => "Test";
        public string Unit => "s";
        public (string Name, float Value) Total => ("the test", 1);
        public int MaterialsVersion => 0;
        public Vector2? Range => null;
        public IReadOnlyList<float> SortedValues => null;
        public float ValueOf(Component drawn) => 0;
        public Material MaterialOf(Component drawn, int subMesh) => null;

        public void Dispose()
        {
            Disposals++;
            ShownWhenDisposed.Add(IsShown());
        }

        public override void Save(Stream outputStream)
        {
        }

        public override void Load(Stream inputStream)
        {
        }
    }

    // An analysis whose generation fills a result over steps.
    internal sealed class FillingModule : AnalysisModuleWithResults<FillingResult>
    {
        public IEnumerator Filling(FillingResult result, int steps)
        {
            BeginResult(result);
            for (var i = 0; i < steps; i++)
            {
                GenerationProgress = (float)i / steps;
                result.NotifyValuesAdded();
                yield return null;
            }

            GenerationProgress = 1;
        }

        // Fails for a reason the user can act on, once the result started to fill.
        public IEnumerator FailingWhileFilling(FillingResult result, string message)
        {
            BeginResult(result);
            yield return null;
            FailGeneration(message);
        }
    }

    // A viewport without a player, set to a category of views: its host shows them, as a Viewport's does.
    internal sealed class TestViewport : IViewport, IDisposable
    {
        public readonly ViewportViewHost Host;

        public TestViewport(ViewportViews views, string category)
        {
            Host = new ViewportViewHost(views, new VisualElement(), new VisualElement(), null);
            ViewCategory = category;
            views.Add(this);
        }

        public string Name => "Test Viewport";
        public IViewportView View => Host.View;
        public string ViewCategory { get; private set; }

        public void Show(IViewportView view)
        {
            ViewCategory = view.Category;
            Host.Show(view, null);
        }

        public void Dispose() => Host.Dispose();
    }

    // The results of an analysis, as its panel sees them: numbered and named, placed in the viewports, discarded and
    // exported. Without a GPU, the viewports draw nothing.
    public class AnalysisResultsTests
    {
        private GameObject _gameObject;
        private FillingModule _module;
        private ViewportViews _views;
        private AnalysisResults<FillingResult> _results;
        private readonly List<TestViewport> _viewports = new();

        // The views new viewports were opened for.
        private readonly List<IViewportView> _opened = new();

        [SetUp]
        public void SetUp()
        {
            _gameObject = new GameObject("Module");
            _module = _gameObject.AddComponent<FillingModule>();
            _views = new ViewportViews(Array.Empty<IViewportView>()) { openNewViewport = _opened.Add };
            _results = new AnalysisResults<FillingResult>(_module, _views,
                (_, number) => new ResultDescription("Test", number, "", 0, 0));
        }

        [TearDown]
        public void TearDown()
        {
            _results.Dispose();
            foreach (var viewport in _viewports)
                viewport.Dispose();
            _viewports.Clear();
            _opened.Clear();
            Object.DestroyImmediate(_gameObject);
        }

        private TestViewport Viewport(string category)
        {
            var viewport = new TestViewport(_views, category);
            _viewports.Add(viewport);
            return viewport;
        }

        private static void RunToEnd(IEnumerator run)
        {
            while (run.MoveNext())
            {
            }
        }

        private FillingResult Generate()
        {
            var result = new FillingResult();
            RunToEnd(_module.RunGeneration(_module.Filling(result, 2)));
            return result;
        }

        // Left filling, at its first step.
        private FillingResult BeginGenerating()
        {
            var result = new FillingResult();
            _module.RunGeneration(_module.Filling(result, 4)).MoveNext();
            return result;
        }

        [Test]
        public void ACompleteGeneration_AddsItsResult()
        {
            var result = Generate();

            CollectionAssert.AreEqual(new[] { result }, _results.All);
            Assert.That(_results.ViewOf(result).Name, Is.EqualTo("Test 1"));
            CollectionAssert.AreEqual(new[] { _results.ViewOf(result) }, _views.All);
        }

        [Test]
        public void ANewResult_ShowsInTheViewportsShowingAResultOfTheSameAnalysis()
        {
            var earlier = Generate();
            var empty = Viewport(ViewportViews.Analysis);
            var first = Viewport(ViewportViews.Analysis);
            var render = Viewport(null);
            var second = Viewport(ViewportViews.Analysis);
            first.Show(_results.ViewOf(earlier));
            second.Show(_results.ViewOf(earlier));

            var view = _results.ViewOf(Generate());

            Assert.That(first.View, Is.SameAs(view));
            Assert.That(second.View, Is.SameAs(view));
            Assert.That(empty.View, Is.Null);
            Assert.That(render.View, Is.Null);
            CollectionAssert.DoesNotContain(_opened, view);
        }

        [Test]
        public void WithoutThem_ANewResultShowsInTheFirstAnalysisViewportShowingNoResult()
        {
            var render = Viewport(null);
            var buffers = Viewport(ViewportViews.Buffers);
            var first = Viewport(ViewportViews.Analysis);
            var second = Viewport(ViewportViews.Analysis);

            var result = Generate();

            Assert.That(first.View, Is.SameAs(_results.ViewOf(result)));
            Assert.That(second.View, Is.Null);
            Assert.That(render.View, Is.Null);
            Assert.That(buffers.View, Is.Null);
            Assert.That(_opened, Is.Empty);
        }

        [Test]
        public void WithNeither_ANewResultOpensANewViewport()
        {
            var render = Viewport(null);
            var buffers = Viewport(ViewportViews.Buffers);

            var result = Generate();

            CollectionAssert.AreEqual(new[] { _results.ViewOf(result) }, _opened);
            Assert.That(render.View, Is.Null);
            Assert.That(buffers.View, Is.Null);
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
        public void ACancelledResult_ShowsAgainTheResultItReplaced()
        {
            var viewport = Viewport(ViewportViews.Analysis);
            var earlier = Generate();
            var cancelled = BeginGenerating();
            Assert.That(viewport.View, Is.SameAs(_results.ViewOf(cancelled)));

            _module.CancelGeneration();

            Assert.That(viewport.View, Is.SameAs(_results.ViewOf(earlier)));
            CollectionAssert.AreEqual(new[] { earlier }, _results.All);
        }

        [Test]
        public void ACancelledResult_LeavesItsViewportsSayingSo()
        {
            // Not shown in the viewport, which the new result then shows in as it shows no result.
            Generate();
            var viewport = Viewport(ViewportViews.Analysis);
            BeginGenerating();

            _module.CancelGeneration();

            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.Host.RemovalReason, Is.EqualTo("Test 2 was cancelled."));
            Assert.That(_results.All, Has.Count.EqualTo(1));
        }

        [Test]
        public void AFailedResult_LeavesItsViewportsSayingWhy()
        {
            var viewport = Viewport(ViewportViews.Analysis);
            var result = new FillingResult();

            RunToEnd(_module.RunGeneration(_module.FailingWhileFilling(result, "No usable gaze.")));

            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.Host.RemovalReason, Is.EqualTo("Test 1 failed: No usable gaze."));
            Assert.That(_results.All, Is.Empty);
            Assert.That(result.Disposals, Is.EqualTo(1));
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
