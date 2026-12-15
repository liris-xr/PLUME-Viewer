using System;
using System.Collections;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // A result shown in viewports while it is generated, and how it leaves them; without a GPU: the frames have no
    // camera, so nothing is drawn.
    public class ProgressiveResultTests
    {
        private GameObject _gameObject;
        private FillingModule _module;
        private FillingResult _result;
        private ViewportViews _views;
        private AnalysisResults<FillingResult> _results;
        private TestViewport[] _viewports;

        [SetUp]
        public void SetUp()
        {
            _gameObject = new GameObject("Module");
            _module = _gameObject.AddComponent<FillingModule>();
            _result = new FillingResult();
            _views = new ViewportViews(Array.Empty<IViewportView>());
            _viewports = new[]
            {
                new TestViewport(_views, ViewportViews.Analysis),
                new TestViewport(_views, ViewportViews.Analysis)
            };
            _results = new AnalysisResults<FillingResult>(_module, _views,
                (_, number) => new ResultDescription("Test", number, "", 0, 0));
            _result.IsShown = () =>
                Array.Exists(_viewports, viewport => (viewport.View as AnalysisResultView)?.Result == _result);
        }

        [TearDown]
        public void TearDown()
        {
            _results.Dispose();
            foreach (var viewport in _viewports)
                viewport.Dispose();
            Object.DestroyImmediate(_gameObject);
        }

        private void UpdateViewports()
        {
            foreach (var viewport in _viewports)
                viewport.Host.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));
        }

        // Starts filling the result, shown in the first viewport as a new result, then in the second as chosen there.
        private IEnumerator BeginFilling(int steps)
        {
            var run = _module.RunGeneration(_module.Filling(_result, steps));
            run.MoveNext();
            _viewports[1].Show(_results.ViewOf(_result));
            return run;
        }

        [Test]
        public void AResultFillingInTwoViewports_ShowsItsProgressAndStaysOnceComplete()
        {
            var run = BeginFilling(4);
            run.MoveNext();
            UpdateViewports();

            var view = _results.ViewOf(_result);
            foreach (var viewport in _viewports)
            {
                Assert.That(viewport.View, Is.SameAs(view));
                Assert.That(viewport.Host.Slots.Progress?.Value, Is.EqualTo(0.25f));
            }

            Assert.That(_result.Version, Is.EqualTo(2));

            while (run.MoveNext())
            {
            }

            UpdateViewports();
            Assert.That(_module.GeneratingResult, Is.Null);
            Assert.That(_result.Progress, Is.Null);
            Assert.That(_result.Disposals, Is.Zero);
            CollectionAssert.AreEqual(new[] { _result }, _results.All);
            foreach (var viewport in _viewports)
            {
                Assert.That(viewport.View, Is.SameAs(view), "the same view, complete");
                Assert.That(viewport.Host.Slots.Progress, Is.Null);
            }
        }

        [Test]
        public void CancellingFromAViewport_HidesTheResultEverywhereBeforeReleasingItOnce()
        {
            BeginFilling(4);
            UpdateViewports();

            _viewports[1].Host.Slots.Progress?.Cancel();

            Assert.That(_module.IsGenerating, Is.False);
            Assert.That(_result.Disposals, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { false }, _result.ShownWhenDisposed);
            foreach (var viewport in _viewports)
            {
                Assert.That(viewport.View, Is.Null);
                Assert.That(viewport.Host.WasRemoved, Is.True);
                Assert.That(viewport.Host.RemovalReason, Is.EqualTo("Test 1 was cancelled."));
                Assert.That(viewport.Host.Slots.Progress, Is.Null);
            }
        }

        [Test]
        public void AFailedGeneration_DiscardsItsResultWithTheReason()
        {
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                new System.Text.RegularExpressions.Regex("internal error"));

            var run = _module.RunGeneration(FailingWhileFilling());
            while (run.MoveNext())
            {
            }

            Assert.That(_result.Disposals, Is.EqualTo(1));
            Assert.That(_viewports[0].Host.RemovalReason, Is.EqualTo("Test 1 failed: Generation failed because of an " +
                                                                     "internal error. Details are in the log."));
        }

        private IEnumerator FailingWhileFilling()
        {
            var filling = _module.Filling(_result, 100);
            filling.MoveNext();
            yield return null;
            throw new InvalidOperationException("Bug");
        }

        [Test]
        public void TheModuleDestroyedWhileGenerating_DiscardsTheResult()
        {
            BeginFilling(4);
            var view = _results.ViewOf(_result);

            // As when the record is unloaded or play mode exits: the module's OnDestroy cancels.
            typeof(AnalysisModuleWithResults<FillingResult>).GetMethod("OnDestroy",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(_module, null);

            Assert.That(_result.Disposals, Is.EqualTo(1));
            Assert.That(_viewports[0].View, Is.Null);
            CollectionAssert.DoesNotContain(_views.All, view);
        }

        [Test]
        public void AResultDeletedWhileShownInTwoViewports_LeavesBoth_ThenIsReleased()
        {
            var run = BeginFilling(1);
            while (run.MoveNext())
            {
            }

            _results.Delete(_result);

            foreach (var viewport in _viewports)
            {
                Assert.That(viewport.View, Is.Null);
                Assert.That(viewport.Host.WasRemoved, Is.True);
                Assert.That(viewport.Host.RemovalReason, Is.Null);
            }

            CollectionAssert.AreEqual(new[] { false }, _result.ShownWhenDisposed);
        }

        [Test]
        public void AnInteractionHeatmap_IsOneValuePerObject()
        {
            var result = new InteractionHeatmapAnalysisResult(new InteractionAnalysisModuleParameters());
            IHeatmapSource source = result;
            var (often, once) = (Guid.NewGuid(), Guid.NewGuid());
            result.Add(often);
            result.Add(once);
            Assert.That(source.Range, Is.EqualTo(new Vector2(0, 1)));
            CollectionAssert.AreEqual(new[] { 1f, 1f }, source.SortedValues);

            var materialsVersion = source.MaterialsVersion;
            result.Add(often);
            result.Add(often);
            Assert.That(source.MaterialsVersion, Is.Not.EqualTo(materialsVersion), "the draws record the values");

            Assert.That(source.Unit, Is.EqualTo("interactions"));
            Assert.That(source.Total, Is.EqualTo(("all interactions", 4f)));
            Assert.That(source.Range, Is.EqualTo(new Vector2(0, 3)));
            CollectionAssert.AreEqual(new[] { 1f, 3f }, source.SortedValues);
            Assert.That(source.MaterialOf(null, 0), Is.Null);
        }

        [Test]
        public void ARibbon_FacesTheEyeAndIsAsWideAsAsked()
        {
            var eye = new RibbonEye(new Vector3(0, 0, -10), Vector3.forward, Vector3.up, false);
            var ribbon = new RibbonMesh();

            ribbon.Add(new[] { Vector3.zero, Vector3.right }, new[] { Color.blue, Color.red }, 0.2f, eye);

            Assert.That(ribbon.Vertices.Count, Is.EqualTo(4));
            Assert.That(ribbon.Triangles.Count, Is.EqualTo(6));
            for (var i = 0; i < 4; i++)
            {
                Assert.That(Mathf.Abs(ribbon.Vertices[i].y), Is.EqualTo(0.1f).Within(1e-4f), "across the line");
                Assert.That(ribbon.Vertices[i].z, Is.EqualTo(0).Within(1e-4f), "not towards the eye");
            }

            // Along the line in widths, for the dotted texture to repeat.
            Assert.That(ribbon.Uvs[2].x, Is.EqualTo(5).Within(1e-4f));
        }

        [Test]
        public void ARibbonOfOnePoint_IsASquare()
        {
            var eye = new RibbonEye(new Vector3(0, 0, -10), Vector3.forward, Vector3.up, true);
            var ribbon = new RibbonMesh();

            ribbon.Add(new[] { Vector3.zero }, new[] { Color.blue }, 0.2f, eye);

            var bounds = new Bounds(ribbon.Vertices[0], Vector3.zero);
            foreach (var vertex in ribbon.Vertices)
                bounds.Encapsulate(vertex);
            Assert.That(bounds.size.x, Is.EqualTo(0.2f).Within(1e-4f));
            Assert.That(bounds.size.y, Is.EqualTo(0.2f).Within(1e-4f));
        }
    }
}
