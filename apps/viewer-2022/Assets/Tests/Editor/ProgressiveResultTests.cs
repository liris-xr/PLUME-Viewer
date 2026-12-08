using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // A result shown in viewports while it is generated, and how it leaves them; without a GPU: the frames have no
    // camera, so nothing is drawn.
    public class ProgressiveResultTests
    {
        private sealed class FillingResult : AnalysisModuleResult, IHeatmapSource, IDisposable
        {
            // Whether the viewports still showed it when it was released, by host.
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

        private sealed class FillingModule : AnalysisModuleWithResults<FillingResult>
        {
            // Begins the result, fills it over steps, then hands it over.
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
                AddResult(result);
            }
        }

        private GameObject _gameObject;
        private FillingModule _module;
        private FillingResult _result;
        private AnalysisResultView _view;
        private ViewportViews _views;
        private ViewportViewHost[] _hosts;

        [SetUp]
        public void SetUp()
        {
            _gameObject = new GameObject("Module");
            _module = _gameObject.AddComponent<FillingModule>();
            _result = new FillingResult();
            _view = new AnalysisResultView(_result, new ResultDescription("Test", "Test", "#1", "", 0, 0),
                _module.CancelGeneration);
            _views = new ViewportViews(Array.Empty<IViewportView>());
            _hosts = new[]
            {
                new ViewportViewHost(_views, new VisualElement(), null),
                new ViewportViewHost(_views, new VisualElement(), null)
            };
            _result.IsShown = () => Array.Exists(_hosts, host => host.View == _view);

            // As the analysis' panel does: lists the result as it starts, removes it once discarded.
            _module.GeneratingResultChanged += () =>
            {
                if (_module.GeneratingResult == _result)
                {
                    _views.Add(_view);
                    foreach (var host in _hosts)
                        host.Show(_view, null);
                }
                else if (_module.GetResultIndex(_result) < 0)
                {
                    _views.Remove(_view, _module.GenerationMessage?.Text);
                }
            };
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var host in _hosts)
                host.Dispose();
            Object.DestroyImmediate(_gameObject);
        }

        private void UpdateHosts()
        {
            foreach (var host in _hosts)
                host.Update(new ViewportFrame(null, 0, Vector2Int.zero, 0, null));
        }

        [Test]
        public void AResultFillingInTwoViewports_ShowsItsProgressAndStaysOnceComplete()
        {
            var run = _module.RunGeneration(_module.Filling(_result, 4));
            run.MoveNext();
            run.MoveNext();
            UpdateHosts();

            foreach (var host in _hosts)
            {
                Assert.That(host.View, Is.SameAs(_view));
                Assert.That(host.Slots.Progress?.Value, Is.EqualTo(0.25f));
            }

            Assert.That(_result.Version, Is.EqualTo(2));

            while (run.MoveNext())
            {
            }

            UpdateHosts();
            Assert.That(_module.GeneratingResult, Is.Null);
            Assert.That(_result.Progress, Is.Null);
            Assert.That(_result.Disposals, Is.Zero);
            foreach (var host in _hosts)
            {
                Assert.That(host.View, Is.SameAs(_view), "the same view, complete");
                Assert.That(host.Slots.Progress, Is.Null);
            }
        }

        [Test]
        public void CancellingFromAViewport_HidesTheResultEverywhereBeforeReleasingItOnce()
        {
            var run = _module.RunGeneration(_module.Filling(_result, 4));
            run.MoveNext();
            UpdateHosts();

            _hosts[1].Slots.Progress?.Cancel();

            Assert.That(_module.IsGenerating, Is.False);
            Assert.That(_result.Disposals, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { false }, _result.ShownWhenDisposed);
            foreach (var host in _hosts)
            {
                Assert.That(host.View, Is.Null);
                Assert.That(host.WasRemoved, Is.True);
                Assert.That(host.RemovalReason, Does.StartWith("Generation cancelled."));
                Assert.That(host.Slots.Progress, Is.Null);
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
            Assert.That(_hosts[0].RemovalReason, Is.EqualTo("Generation failed because of an internal error. " +
                                                             "Details are in the log."));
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
            var run = _module.RunGeneration(_module.Filling(_result, 4));
            run.MoveNext();

            // As when the record is unloaded or play mode exits: the module's OnDestroy cancels.
            typeof(AnalysisModuleWithResults<FillingResult>).GetMethod("OnDestroy",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(_module, null);

            Assert.That(_result.Disposals, Is.EqualTo(1));
            Assert.That(_hosts[0].View, Is.Null);
            CollectionAssert.DoesNotContain(_views.All, _view);
        }

        [Test]
        public void AResultDeletedWhileShownInTwoViewports_LeavesBoth()
        {
            var run = _module.RunGeneration(_module.Filling(_result, 1));
            while (run.MoveNext())
            {
            }

            _views.Remove(_view);

            foreach (var host in _hosts)
            {
                Assert.That(host.View, Is.Null);
                Assert.That(host.WasRemoved, Is.True);
                Assert.That(host.RemovalReason, Is.Null);
            }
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
