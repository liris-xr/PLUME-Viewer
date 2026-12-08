using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // The lifecycle of the views in a viewport, without a GPU: views here draw nothing and the frames have no camera.
    public class ViewportViewHostTests
    {
        private sealed class Disposable : IDisposable
        {
            public int Disposals;
            public void Dispose() => Disposals++;
        }

        private sealed class FakeInstance : IViewportViewInstance, IRawExport
        {
            public Action OnUpdate;
            public bool ThrowOnDispose;
            public int Updates;
            public int Disposals;
            public Action<RawView> Read;
            public Action<string> Failed;

            public void Update(in ViewportFrame frame)
            {
                Updates++;
                OnUpdate?.Invoke();
            }

            public string SaveState() => "saved";

            public void Dispose()
            {
                Disposals++;
                if (ThrowOnDispose)
                    throw new InvalidOperationException("dispose failed");
            }

            public string RawUnavailability => null;

            public void ReadRaw(Action<RawView> read, Action<string> failed) => (Read, Failed) = (read, failed);
        }

        // Fills every slot, and owns a disposable, before it fails if told to.
        private sealed class FakeView : IViewportView
        {
            public bool ThrowOnShow;
            public bool ShowsNull;
            public readonly List<FakeInstance> Instances = new();
            public readonly List<Disposable> Owned = new();
            public string ShownState;

            public string Id => "test/fake";
            public string Name => "Fake";
            public string Category => ViewportViews.Analysis;

            public IViewportViewInstance Show(ViewportSlots slots, string savedState)
            {
                ShownState = savedState;
                Owned.Add(slots.Own(new Disposable()));
                slots.Overlay.Add(new VisualElement());
                slots.Labels.Add(new Label("Marker"));
                slots.Opacity = 0.5f;
                slots.AfterRender = (_, _) => { };
                slots.Settings = new VisualElement();
                slots.Legend = new LegendSpec("Value", null, 0, 1, "s");
                slots.Message = ("Hello", HelpBoxMessageType.Info);
                slots.CoversRender = true;
                slots.HidesOutline = true;

                if (ThrowOnShow)
                    throw new InvalidOperationException("show failed");
                if (ShowsNull)
                    return null;

                var instance = new FakeInstance();
                Instances.Add(instance);
                return instance;
            }
        }

        private ViewportViews _views;
        private FakeView _view;
        private (VisualElement Overlay, VisualElement Labels) _layers;
        private ViewportViewHost _host;
        private int _closings;

        [SetUp]
        public void SetUp()
        {
            _view = new FakeView();
            _views = new ViewportViews(new IViewportView[] { _view });
            (_host, _layers) = NewHost();
            _closings = 0;
            _host.Closed += () => _closings++;
        }

        [TearDown]
        public void TearDown() => _host.Dispose();

        private (ViewportViewHost Host, (VisualElement Overlay, VisualElement Labels) Layers) NewHost()
        {
            var layers = (new VisualElement(), new VisualElement());
            return (new ViewportViewHost(_views, layers.Item1, layers.Item2, null), layers);
        }

        private static ViewportFrame Frame => new(null, 0, Vector2Int.zero, 0, null);

        private static void AssertEmpty(ViewportSlots slots, (VisualElement Overlay, VisualElement Labels) layers)
        {
            Assert.That(layers.Overlay.childCount, Is.Zero);
            Assert.That(layers.Labels.childCount, Is.Zero);
            Assert.That(slots.Layer, Is.Null);
            Assert.That(slots.Opacity, Is.EqualTo(1));
            Assert.That(slots.AfterRender, Is.Null);
            Assert.That(slots.Settings, Is.Null);
            Assert.That(slots.Legend, Is.Null);
            Assert.That(slots.Message, Is.Null);
            Assert.That(slots.CoversRender, Is.False);
            Assert.That(slots.HidesOutline, Is.False);
        }

        [Test]
        public void HidingAView_DisposesItsInstanceAndWhatItOwned_AndClearsItsSlots()
        {
            _host.Show(_view, "state");
            Assert.That(_view.ShownState, Is.EqualTo("state"));
            Assert.That(_host.Slots.Legend, Is.Not.Null);

            _host.Show(null, null);

            Assert.That(_host.View, Is.Null);
            Assert.That(_view.Instances[0].Disposals, Is.EqualTo(1));
            Assert.That(_view.Owned[0].Disposals, Is.EqualTo(1));
            AssertEmpty(_host.Slots, _layers);
            Assert.That(_closings, Is.Zero);
        }

        [Test]
        public void AViewThrowingInShow_IsClosedWithAMessage_AndFreesWhatItOwned()
        {
            _view.ThrowOnShow = true;
            LogAssert.Expect(LogType.Exception, new Regex("show failed"));

            _host.Show(_view, null);

            Assert.That(_host.View, Is.Null);
            Assert.That(_host.Failure, Does.Contain("Fake"));
            Assert.That(_host.WasRemoved, Is.False);
            Assert.That(_view.Owned[0].Disposals, Is.EqualTo(1));
            AssertEmpty(_host.Slots, _layers);
            Assert.That(_closings, Is.EqualTo(1));
        }

        [Test]
        public void AViewShowingNothing_IsClosedWithAMessage()
        {
            _view.ShowsNull = true;

            _host.Show(_view, null);

            Assert.That(_host.View, Is.Null);
            Assert.That(_host.Failure, Does.Contain("Fake"));
            AssertEmpty(_host.Slots, _layers);
        }

        [Test]
        public void AViewThrowingInUpdate_IsClosedWithAMessage_AndDisposed()
        {
            _host.Show(_view, null);
            var instance = _view.Instances[0];
            instance.OnUpdate = () => throw new InvalidOperationException("update failed");
            LogAssert.Expect(LogType.Exception, new Regex("update failed"));

            _host.Update(Frame);

            Assert.That(_host.View, Is.Null);
            Assert.That(_host.Failure, Does.Contain("Fake"));
            Assert.That(instance.Disposals, Is.EqualTo(1));
            Assert.That(_view.Owned[0].Disposals, Is.EqualTo(1));
            AssertEmpty(_host.Slots, _layers);

            // Not updated any more.
            _host.Update(Frame);
            Assert.That(instance.Updates, Is.EqualTo(1));
        }

        [Test]
        public void AViewThrowingInDispose_StillHasItsSlotsCleared()
        {
            _host.Show(_view, null);
            _view.Instances[0].ThrowOnDispose = true;
            LogAssert.Expect(LogType.Exception, new Regex("dispose failed"));

            Assert.DoesNotThrow(() => _host.Show(null, null));

            Assert.That(_view.Owned[0].Disposals, Is.EqualTo(1));
            AssertEmpty(_host.Slots, _layers);
        }

        [Test]
        public void ShowingAnotherView_ClearsTheFailure()
        {
            _view.ThrowOnShow = true;
            LogAssert.Expect(LogType.Exception, new Regex("show failed"));
            _host.Show(_view, null);

            _view.ThrowOnShow = false;
            _host.Show(_view, null);

            Assert.That(_host.Failure, Is.Null);
            Assert.That(_host.View, Is.SameAs(_view));
        }

        [Test]
        public void AViewRemoved_IsClosedInEveryViewportShowingIt_WithoutAFailure()
        {
            var (other, otherLayers) = NewHost();
            try
            {
                _host.Show(_view, null);
                other.Show(_view, null);
                _view.Instances[1].ThrowOnDispose = true;
                LogAssert.Expect(LogType.Exception, new Regex("dispose failed"));

                _views.Remove(_view);

                foreach (var (host, layers) in new[] { (_host, _layers), (other, otherLayers) })
                {
                    Assert.That(host.View, Is.Null);
                    Assert.That(host.WasRemoved, Is.True);
                    Assert.That(host.Failure, Is.Null);
                    AssertEmpty(host.Slots, layers);
                }

                Assert.That(_view.Instances, Has.All.Matches<FakeInstance>(instance => instance.Disposals == 1));
                Assert.That(_view.Owned, Has.All.Matches<Disposable>(owned => owned.Disposals == 1));
                Assert.That(_closings, Is.EqualTo(1));
            }
            finally
            {
                other.Dispose();
            }
        }

        [Test]
        public void AViewRemovedDuringItsUpdate_IsClosedOnceTheUpdateReturned()
        {
            _host.Show(_view, null);
            var instance = _view.Instances[0];
            var disposalsDuringUpdate = -1;
            instance.OnUpdate = () =>
            {
                _views.Remove(_view);
                disposalsDuringUpdate = instance.Disposals;
            };

            _host.Update(Frame);

            Assert.That(disposalsDuringUpdate, Is.Zero);
            Assert.That(instance.Disposals, Is.EqualTo(1));
            Assert.That(_host.View, Is.Null);
            Assert.That(_host.WasRemoved, Is.True);
            AssertEmpty(_host.Slots, _layers);
        }

        [Test]
        public void DataReadAfterTheViewWasRemoved_IsDropped()
        {
            _host.Show(_view, null);
            RawView read = null;
            string failure = null;
            _host.ReadRaw(raw => read = raw, error => failure = error);
            var instance = _view.Instances[0];

            _views.Remove(_view);
            Assert.DoesNotThrow(() => instance.Read(new RawView()));

            Assert.That(read, Is.Null);
            Assert.That(failure, Does.Contain("closed"));
        }

        [Test]
        public void DataReadWhileTheViewIsShown_IsGiven()
        {
            _host.Show(_view, null);
            RawView read = null;
            _host.ReadRaw(raw => read = raw, _ => { });

            var raw = new RawView();
            _view.Instances[0].Read(raw);

            Assert.That(read, Is.SameAs(raw));
        }

        [Test]
        public void AViewSavedWithALayoutButRemovedSince_ShowsNothing_WithoutAFailure()
        {
            var (_, _, viewId, viewState) = Viewport.ParseState(
                "{\"aspect\":0,\"viewKind\":\"Analysis\",\"viewId\":\"analysis/gone\",\"viewState\":\"x\"}");

            Assert.That(_host.Restore(viewId, viewState), Is.False);

            Assert.That(_host.View, Is.Null);
            Assert.That(_host.Failure, Is.Null);
            Assert.That(_closings, Is.Zero);
        }

        [Test]
        public void ALayoutSavedOnceItsViewWasRemoved_ShowsTheKindsEmptyState()
        {
            var (_, kind, viewId, _) = Viewport.ParseState(
                "{\"aspect\":0,\"viewKind\":\"Analysis\",\"viewId\":\"\",\"viewState\":\"\"}");

            Assert.That(kind, Is.EqualTo("Analysis"));
            Assert.That(viewId, Is.Null);
        }

        [Test]
        public void TheHostDisposed_DisposesItsView_AndNoLongerFollowsRemovals()
        {
            _host.Show(_view, null);

            _host.Dispose();
            _views.Remove(_view);

            Assert.That(_view.Instances[0].Disposals, Is.EqualTo(1));
            Assert.That(_host.WasRemoved, Is.False);
        }

        [Test]
        public void ALayoutSavedBeforeTheViews_ShowsItsBufferWithItsSettings()
        {
            var (aspect, kind, viewId, viewState) = Viewport.ParseState(
                "{\"aspect\":2,\"view\":{\"viewName\":\"Depth\",\"colormapName\":\"Magma\",\"opacity\":0.5}," +
                "\"viewKind\":\"Buffers\"}");

            Assert.That(aspect, Is.EqualTo(2));
            Assert.That(kind, Is.EqualTo("Buffers"));
            Assert.That(viewId, Is.EqualTo(BufferViewportView.IdOf(BufferView.Depth)));
            var settings = JsonUtility.FromJson<BufferViewSettings>(viewState);
            Assert.That(settings.opacity, Is.EqualTo(0.5f));
            Assert.That(settings.colormap, Is.EqualTo(Colormap.Magma));
        }

        [Test]
        public void ALayoutSavingItsBufferAsANumber_ShowsThatBuffer()
        {
            var (_, kind, viewId, _) = Viewport.ParseState("{\"aspect\":0,\"view\":{\"view\":4}}");

            Assert.That(kind, Is.EqualTo("Buffers"));
            Assert.That(viewId, Is.EqualTo(BufferViewportView.IdOf((BufferView)4)));
        }

        [Test]
        public void ALayoutSavedBeforeTheView_ShowsTheRender([Values(null, "3", "Free;3")] string state)
        {
            var (aspect, kind, viewId, _) = Viewport.ParseState(state);

            Assert.That(aspect, Is.EqualTo(state == null ? 0 : 3));
            Assert.That(kind, Is.EqualTo("Rgb"));
            Assert.That(viewId, Is.Null);
        }
    }
}
