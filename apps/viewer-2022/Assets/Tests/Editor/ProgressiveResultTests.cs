using System;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using UnityEngine;

namespace PLUME.Tests
{
    // A result shown in viewports while it is generated, and how it leaves them; without a GPU: the frames have no
    // camera, so nothing is drawn.
    public class ProgressiveResultTests
    {
        private FillingAnalysis _analysis;
        private FillingResult _result;
        private ViewportViews _views;
        private AnalysisResults<NoParameters, FillingResult> _results;
        private TestViewport[] _viewports;

        [SetUp]
        public void SetUp()
        {
            _analysis = new FillingAnalysis();
            _result = new FillingResult();
            _views = new ViewportViews(Array.Empty<IViewportView>());
            _viewports = new[]
            {
                new TestViewport(_views, ViewportViews.Analysis),
                new TestViewport(_views, ViewportViews.Analysis)
            };
            _results = new AnalysisResults<NoParameters, FillingResult>(_analysis, _views,
                (_, number) => new ResultDescription("Test", number, "", default));
            _result.IsShown = () =>
                Array.Exists(_viewports, viewport => (viewport.View as AnalysisResultView)?.Result == _result);
        }

        [TearDown]
        public void TearDown()
        {
            _analysis.CancelGeneration();
            _results.Dispose();
            foreach (var viewport in _viewports)
                viewport.Dispose();
        }

        private void UpdateViewports()
        {
            foreach (var viewport in _viewports)
                viewport.Host.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));
        }

        // Starts filling the result, shown in the first viewport as a new result, then in the second as chosen there.
        private void BeginFilling(int frames)
        {
            _analysis.Start(_result, frames);
            _viewports[1].Show(_results.ViewOf(_result));
        }

        [Test]
        public void AResultFillingInTwoViewports_ShowsItsProgressAndStaysOnceComplete()
        {
            BeginFilling(4);
            _analysis.Resume();
            UpdateViewports();

            var view = _results.ViewOf(_result);
            foreach (var viewport in _viewports)
            {
                Assert.That(viewport.View, Is.SameAs(view));
                Assert.That(viewport.Host.Slots.Progress?.Value, Is.EqualTo(0.25f));
            }

            // Its views are told it changed at every frame, its analysis telling nothing.
            Assert.That(_result.Version, Is.EqualTo(1));

            _analysis.ResumeUntilEnded();

            UpdateViewports();
            Assert.That(_analysis.GeneratingResult, Is.Null);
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

            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Cancelled));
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

            _analysis.Bug = new InvalidOperationException("Bug");
            _analysis.Start(_result, 100);
            _analysis.ResumeUntilEnded();

            Assert.That(_result.Disposals, Is.EqualTo(1));
            Assert.That(_viewports[0].Host.RemovalReason, Is.EqualTo("Test 1 failed: Generation failed because of an " +
                                                                     "internal error. Details are in the log."));
        }

        [Test]
        public void AResultDeletedWhileShownInTwoViewports_LeavesBoth_ThenIsReleased()
        {
            BeginFilling(1);
            _analysis.ResumeUntilEnded();

            _results.Delete(_result);

            foreach (var viewport in _viewports)
            {
                Assert.That(viewport.View, Is.Null);
                Assert.That(viewport.Host.WasRemoved, Is.True);
                Assert.That(viewport.Host.RemovalReason, Is.Null);
            }

            CollectionAssert.AreEqual(new[] { false }, _result.ShownWhenDisposed);
        }
    }
}
