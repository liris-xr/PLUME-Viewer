using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UIElements;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace PLUME.Tests
{
    // What a viewport shows and says of it, without its UI: the views here draw nothing and the frames have no camera.
    // Its analysis layer is drawn over its render only.
    public class ViewportViewModelTests
    {
        // A view whose instance saves its settings, says its message and fails if told to.
        private sealed class FakeView : IViewportView
        {
            public string Settings;
            public (string Text, HelpBoxMessageType Type)? Message;
            public bool ThrowOnUpdate;

            // The settings it was last shown with.
            public string ShownSettings;

            public FakeView(string id, string name, string category) => (Id, Name, Category) = (id, name, category);

            public string Id { get; }
            public string Name { get; }
            public string Category { get; }
            public string Caption => Name;
            public IReadOnlyList<string> Warnings => Array.Empty<string>();

            public IViewportViewInstance Show(ViewportSlots slots, string savedState)
            {
                ShownSettings = Settings = savedState;
                slots.Message = Message;
                return new Instance(this);
            }

            private sealed class Instance : IViewportViewInstance
            {
                private readonly FakeView _view;

                public Instance(FakeView view) => _view = view;

                public void Update(in ViewportFrame frame)
                {
                    if (_view.ThrowOnUpdate)
                        throw new InvalidOperationException("update failed");
                }

                public string SaveState() => _view.Settings;

                public void Dispose()
                {
                }
            }
        }

        private ViewportViews _views;
        private AnalysisLayers _layers;
        private FakeView _depth;
        private FakeView _normals;
        private readonly List<ViewportViewModel> _viewports = new();

        [SetUp]
        public void SetUp()
        {
            _depth = new FakeView(BufferViewportView.IdOf(BufferView.Depth), "Depth", ViewportViews.Buffers);
            _normals = new FakeView(BufferViewportView.IdOf(BufferView.Normals), "Normals", ViewportViews.Buffers);
            _views = new ViewportViews(new IViewportView[] { _depth, _normals });
            _layers = new AnalysisLayers(_views, AnalysisLayersTests.PrefsKey);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var viewport in _viewports)
                viewport.Dispose();
            _viewports.Clear();
            PlayerPrefs.DeleteKey(AnalysisLayersTests.PrefsKey);
        }

        private ViewportViewModel Viewport(string state = null)
        {
            var overlay = new VisualElement();
            var annotations = new Annotations();
            var viewport = new ViewportViewModel(_views, _layers,
                new ViewportViewHost(_views, overlay, annotations, null),
                new ViewportLayerStack(_views, overlay, annotations, null), state);
            _viewports.Add(viewport);
            return viewport;
        }

        private FakeView Buffer(string name)
        {
            var buffer = new FakeView($"buffer/{name}", name, ViewportViews.Buffers);
            _views.Add(buffer);
            return buffer;
        }

        // A layer of results stacked from the bottom one, each listed.
        private AnalysisLayer Layer(string name, params FakeLayerView[] entries)
        {
            var layer = _layers.Add(name);
            foreach (var entry in entries)
            {
                _views.Add(entry);
                _layers.AddEntry(layer, entry);
            }

            return layer;
        }

        private static ViewportFrame Frame => new(null, 0, Vector2Int.zero, 0, null);

        [Test]
        public void GoingBackToBuffers_RestoresTheLastBufferWithItsSettings()
        {
            var viewport = Viewport();
            viewport.ChooseKind(ViewKind.Buffers);
            Assert.That(viewport.View, Is.SameAs(_depth), "first the kind's first view");

            viewport.Show(_normals);
            _normals.Settings = "half opacity";
            viewport.ChooseKind(ViewKind.Rgb);
            Assert.That(viewport.View, Is.Null);

            viewport.ChooseKind(ViewKind.Buffers);

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(viewport.View, Is.SameAs(_normals));
            Assert.That(_normals.ShownSettings, Is.EqualTo("half opacity"));
        }

        [Test]
        public void AViewThatThrows_FallsBackToTheRenderWithTheError()
        {
            var broken = Buffer("Broken");
            broken.ThrowOnUpdate = true;
            var viewport = Viewport();
            var saves = 0;
            viewport.StateChanged += () => saves++;
            viewport.Show(broken);
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            LogAssert.Expect(LogType.Exception, new Regex("update failed"));

            viewport.Update(Frame);

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Rgb));
            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.ShowsNoView, Is.False, "the camera renders again");
            Assert.That(viewport.Title, Is.EqualTo("Viewport"));
            Assert.That(viewport.Message, Is.EqualTo((
                "Broken failed while updating and was closed. Details in the Console.", (string)null,
                HelpBoxMessageType.Error)));
            Assert.That(saves, Is.EqualTo(2), "the layout saved with the view, then with the render");
        }

        [Test]
        public void ABufferTitlesItsTabAfterItsViewport_NumberedWhileSeveralAreOpen()
        {
            var first = Viewport();
            var second = Viewport();
            second.ChooseKind(ViewKind.Buffers);

            Assert.That(first.Title, Is.EqualTo("Viewport 1"));
            Assert.That(second.Title, Is.EqualTo("Viewport 2 · Depth"));
            Assert.That(second.TitleTooltip, Is.EqualTo("Viewport 2 · Depth"));

            var titleChanges = 0;
            second.TitleChanged += () => titleChanges++;
            _viewports.Remove(first);
            first.Dispose();

            Assert.That(second.Title, Is.EqualTo("Viewport · Depth"));
            Assert.That(titleChanges, Is.EqualTo(1));
        }

        [Test]
        public void TheMessage_IsWhyTheViewFailed_ElseWhyNoneIsShown_ElseTheViewsOwn()
        {
            var warned = Buffer("Warned");
            warned.Message = ("Hello", HelpBoxMessageType.Warning);
            var viewport = Viewport();

            viewport.Show(warned);
            Assert.That(viewport.Message, Is.EqualTo(("Hello", (string)null, HelpBoxMessageType.Warning)));

            warned.ThrowOnUpdate = true;
            LogAssert.Expect(LogType.Exception, new Regex("update failed"));
            viewport.Update(Frame);
            Assert.That(viewport.Message?.Type, Is.EqualTo(HelpBoxMessageType.Error));

            viewport.Show(_depth);
            _views.Remove(_depth);
            Assert.That(viewport.Message, Is.EqualTo((
                "Buffer deleted. Choose another in Buffer.", (string)null, HelpBoxMessageType.Info)));
        }

        [TestCase("a\nb\nc", "a\nb\nc", null)]
        [TestCase("a\nb\nc\nd\ne", "a\nb\nand 3 more", "a\nb\nc\nd\ne")]
        public void AMessageOfManyLines_ShowsTheFirstAndHowManyMore_AllInItsTooltip(string message, string text,
            string tooltip)
        {
            var warned = Buffer("Warned");
            warned.Message = (message, HelpBoxMessageType.Warning);
            var viewport = Viewport();

            viewport.Show(warned);

            Assert.That(viewport.Message, Is.EqualTo((text, tooltip, HelpBoxMessageType.Warning)));
        }

        [Test]
        public void ALayer_IsDrawnOverTheRenderOnly_NeverOverABuffer_AndComesBackWithTheRender()
        {
            var heatmap = new FakeLayerView("analysis/heatmap", "Eye Gaze 1");
            var viewport = Viewport();
            viewport.ShowLayer(Layer("Gaze", heatmap));
            viewport.Update(Frame);
            Assert.That(viewport.ShowsLayer, Is.True, "the Analysis Layer field shown");
            Assert.That(viewport.ShownViews(), Is.EqualTo(new[] { heatmap }));
            Assert.That(viewport.Title, Is.EqualTo("Viewport · Gaze"));

            viewport.ChooseKind(ViewKind.Buffers);
            var updates = heatmap.Updates;
            viewport.Update(Frame);

            Assert.That(viewport.ShowsLayer, Is.False, "the Analysis Layer field hidden");
            Assert.That(viewport.Layer, Is.Not.Null, "kept for the render");
            Assert.That(viewport.ShownViews(), Is.EqualTo(new[] { _depth }));
            Assert.That(viewport.Drawn.Select(drawn => drawn.Name), Is.EqualTo(new[] { "Depth" }));
            Assert.That(heatmap.Updates, Is.EqualTo(updates), "not updated under a buffer");

            viewport.ChooseKind(ViewKind.Rgb);
            viewport.Update(Frame);

            Assert.That(viewport.ShownViews(), Is.EqualTo(new[] { heatmap }));
            Assert.That(heatmap.Updates, Is.EqualTo(updates + 1));
        }

        [Test]
        public void ALayer_DrawsItsVisibleEntriesFromTheBottom_NothingUnderOneCoveringTheRender()
        {
            var position = new FakeLayerView("analysis/position", "Position Heatmap 1") { CoversRender = true };
            var gaze = new FakeLayerView("analysis/gaze", "Eye Gaze 1") { CoversRender = true };
            var scanpath = new FakeLayerView("visualizer/scanpath", "Scanpath 1");
            var hidden = new FakeLayerView("analysis/trajectory", "Trajectory 1");
            var layer = Layer("Gaze", position, gaze, scanpath, hidden);
            _layers.SetVisible(layer, hidden, false);
            var viewport = Viewport();
            viewport.ShowLayer(layer);

            // Covering it, with an image: the slots of a heatmap at full opacity.
            foreach (var covering in new[] { position, gaze })
                covering.Slots.Layer = new RenderTexture(4, 4, 0);
            try
            {
                viewport.Update(Frame);
                Assert.That(viewport.Drawn.Select(drawn => drawn.Name), Is.EqualTo(new[] { "Eye Gaze 1", "Scanpath 1" }));
                Assert.That((position.Updates, gaze.Updates, scanpath.Updates, hidden.Updates), Is.EqualTo((0, 1, 1, 0)));

                _layers.MoveEntry(layer, scanpath, 0);
                viewport.Update(Frame);

                Assert.That(viewport.ShownViews(), Is.EqualTo(new[] { scanpath, position, gaze }));
                Assert.That(viewport.Drawn.Select(drawn => drawn.Name), Is.EqualTo(new[] { "Eye Gaze 1" }),
                    "the scanpath now under the gaze heatmap");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(position.Slots.Layer);
                UnityEngine.Object.DestroyImmediate(gaze.Slots.Layer);
            }
        }

        [Test]
        public void ALayerShowingNothing_SaysHowToFillIt_ThenTheMessageOfItsTopEntrySayingOne()
        {
            var empty = Layer("Empty");
            var viewport = Viewport();
            viewport.ShowLayer(empty);
            viewport.Update(Frame);

            Assert.That(viewport.Message?.Text, Is.EqualTo(
                "Empty shows nothing. Add results to it, or show its entries, in the Layers panel."));

            var bottom = new FakeLayerView("analysis/bottom", "Bottom") { Message = "Bottom's" };
            var top = new FakeLayerView("analysis/top", "Top") { Message = "Top's" };
            _views.Add(bottom);
            _views.Add(top);
            _layers.AddEntry(empty, bottom);
            _layers.AddEntry(empty, top);
            viewport.Update(Frame);

            Assert.That(viewport.Message?.Text, Is.EqualTo("Top's"));
        }

        [Test]
        public void ALayerRemoved_LeavesTheViewportsShowingIt_ShowingNone()
        {
            var layer = Layer("Gaze", new FakeLayerView("analysis/gaze", "Eye Gaze 1"));
            var viewport = Viewport();
            viewport.ShowLayer(layer);

            _layers.Remove(layer);

            Assert.That(viewport.Layer, Is.Null);
            Assert.That(viewport.ShownViews(), Is.Empty);
            Assert.That(viewport.Title, Is.EqualTo("Viewport"));
        }

        [Test]
        public void DrawingALayer_AllocatesNothingAFrame()
        {
            var layer = Layer("Gaze", new FakeLayerView("analysis/position", "Position Heatmap 1"),
                new FakeLayerView("analysis/gaze", "Eye Gaze 1") { Message = "Hello" },
                new FakeLayerView("visualizer/scanpath", "Scanpath 1"));
            var viewport = Viewport();
            viewport.ShowLayer(layer);
            viewport.Update(Frame);
            _ = viewport.Message;

            void Frames()
            {
                for (var i = 0; i < 100; i++)
                {
                    viewport.Update(Frame);
                    _ = viewport.Drawn;
                    _ = viewport.Message;
                }
            }

            Assert.That(Frames, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void ABufferRemoved_SaysToChooseAnother()
        {
            var viewport = Viewport();
            viewport.ChooseKind(ViewKind.Buffers);

            _views.Remove(_depth);

            Assert.That(viewport.ShowsNoView, Is.True);
            Assert.That(viewport.Message?.Text, Is.EqualTo("Buffer deleted. Choose another in Buffer."));
        }

        [Test]
        public void ALayoutSaved_OpensOnItsView_WithItsSettingsAndAspectRatio()
        {
            var viewport = Viewport();
            viewport.Aspect = 2;
            viewport.Show(_normals);
            _normals.Settings = "half opacity";

            var restored = Viewport(viewport.SaveState());

            Assert.That(restored.Aspect, Is.EqualTo(2));
            Assert.That(restored.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(restored.View, Is.SameAs(_normals));
            Assert.That(_normals.ShownSettings, Is.EqualTo("half opacity"));
        }

        [Test]
        public void ALayoutSavedOnAResult_OpensOnTheRender_WithoutAMessage(
            [Values("analysis/gone", "")] string viewId)
        {
            var viewport = Viewport(
                $"{{\"aspect\":0,\"viewKind\":\"Analysis\",\"viewId\":\"{viewId}\",\"viewState\":\"x\"}}");

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Rgb));
            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.Message, Is.Null);
        }

        [Test]
        public void ALayoutSavedBeforeTheViews_ShowsItsBufferWithItsSettings()
        {
            var viewport = Viewport(
                "{\"aspect\":2,\"view\":{\"viewName\":\"Depth\",\"colormapName\":\"Magma\",\"opacity\":0.5}," +
                "\"viewKind\":\"Buffers\"}");

            Assert.That(viewport.Aspect, Is.EqualTo(2));
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(viewport.View, Is.SameAs(_depth));
            var settings = JsonUtility.FromJson<BufferViewSettings>(_depth.ShownSettings);
            Assert.That(settings.opacity, Is.EqualTo(0.5f));
            Assert.That(settings.colormap, Is.EqualTo(Colormap.Magma));
        }

        [Test]
        public void ALayoutSavingItsBufferAsANumber_ShowsThatBuffer()
        {
            var viewport = Viewport("{\"aspect\":0,\"view\":{\"view\":" + (int)BufferView.Normals + "}}");

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(viewport.View, Is.SameAs(_normals));
        }

        [Test]
        public void ALayoutSavedBeforeTheView_ShowsTheRender([Values(null, "3", "Free;3")] string state)
        {
            var viewport = Viewport(state);

            // 16:9 without a saved state.
            Assert.That(viewport.Aspect, Is.EqualTo(state == null ? 1 : 3));
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Rgb));
            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.Title, Is.EqualTo("Viewport"));
        }
    }
}
