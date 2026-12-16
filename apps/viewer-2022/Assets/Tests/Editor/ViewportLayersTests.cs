using System.Collections.Generic;
using System.IO;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // What a viewport draws over its render and what its screenshots draw, without a GPU: the screenshots' draws are
    // recorded, and the views are stand-ins filling the slots as each kind of view does.
    public class ViewportLayersTests
    {
        public enum ViewKind
        {
            Buffer,
            Heatmap,
            Trajectory
        }

        // Records the draws of a screenshot as the names of the textures and the texts of the labels.
        private sealed class RecordingCanvas : IScreenshotCanvas
        {
            public readonly List<string> Drawn = new();
            public readonly List<(string Text, Vector2 Pin, Vector2 Pivot)> Labels = new();

            public void Copy(Texture render) => Drawn.Add(render.name);

            public void Draw(Texture layer)
            {
                if (layer != null)
                    Drawn.Add(layer.name);
            }

            public void DrawRing(Rect bounds, float width) => Drawn.Add("ring");

            public void DrawLabel(Label label, Vector2 pin, Vector2 pivot)
            {
                Drawn.Add(label.text);
                Labels.Add((label.text, pin, pivot));
            }

            // The texts of the labels shown in the element, as the screen walks them.
            public void DrawInCorner(VisualElement element, Vector2 inset)
            {
                if (element.style.display == DisplayStyle.None)
                    return;

                if (element is Label { text: { Length: > 0 } text })
                    Drawn.Add(text);
                foreach (var child in element.Children())
                    DrawInCorner(child, inset);
            }

            public void Fill(Color color) => Drawn.Add("fill");
        }

        private readonly List<Object> _textures = new();
        private VisualElement _render;
        private ViewportLayers _layers;
        private ViewportSlots _slots;

        [SetUp]
        public void SetUp()
        {
            _render = new VisualElement();
            _layers = new ViewportLayers(_render, Texture("render"), () => null, new VisualElement(),
                new VisualElement());
            _slots = new ViewportSlots(_layers.Overlay, _layers.Labels, null);
        }

        [TearDown]
        public void TearDown()
        {
            _layers.Dispose();
            foreach (var texture in _textures)
                Object.DestroyImmediate(texture);
            _textures.Clear();
        }

        private RenderTexture Texture(string name)
        {
            var texture = new RenderTexture(4, 4, 0) { name = name };
            _textures.Add(texture);
            return texture;
        }

        // As each kind fills its slots: a buffer view at half opacity, with its tooltip; a heatmap at full opacity;
        // a trajectory's marker labels, one of them left out where it overlaps another.
        private void FillSlotsAs(ViewKind kind)
        {
            switch (kind)
            {
                case ViewKind.Buffer:
                    _slots.Overlay.Add(new Label("Cube") { style = { display = DisplayStyle.None } });
                    _slots.Layer = Texture("buffer");
                    _slots.Opacity = 0.5f;
                    _slots.CoversRender = true;
                    _slots.HidesOutline = true;
                    break;
                case ViewKind.Heatmap:
                    _slots.Layer = Texture("heatmap");
                    _slots.Opacity = 1;
                    _slots.CoversRender = true;
                    _slots.HidesOutline = true;
                    _slots.Caption = "Position Heatmap 1";
                    break;
                case ViewKind.Trajectory:
                    _slots.Labels.Add(Pinned("Start", 25, 40));
                    _slots.Labels.Add(Pinned("Overlapped", 26, 40, DisplayStyle.None));
                    _slots.Labels.Add(Pinned("End", 75, 60));
                    _slots.Caption = "Trajectory 1";
                    break;
            }
        }

        private static Label Pinned(string text, float left, float top, DisplayStyle display = DisplayStyle.Flex) =>
            new(text) { style = { left = Length.Percent(left), top = Length.Percent(top), display = display } };

        private List<string> Screenshot()
        {
            var canvas = new RecordingCanvas();
            _layers.Compose(canvas);
            return canvas.Drawn;
        }

        // What the screen draws over the render, in the order UI Toolkit draws its tree: the textures shown as
        // backgrounds and the texts of the labels shown; not the view's UI, e.g. a tooltip.
        private List<string> Screen()
        {
            var drawn = new List<string>();

            void Visit(VisualElement element)
            {
                if (element.style.display == DisplayStyle.None || element == _layers.Overlay)
                    return;

                if (element.resolvedStyle.backgroundImage.renderTexture is { } texture)
                    drawn.Add(texture.name);
                if (element is Label { text: { Length: > 0 } text })
                    drawn.Add(text);
                foreach (var child in element.Children())
                    Visit(child);
            }

            Visit(_render);
            return drawn;
        }

        [Test]
        public void TheScreenshotDrawsWhatTheScreenShows_InItsOrder([Values] ViewKind kind)
        {
            FillSlotsAs(kind);
            _layers.Show(_slots, false, null);

            var screenshot = Screenshot();

            Assert.That(screenshot, Is.EqualTo(Screen()));
            Assert.That(screenshot[0], Is.EqualTo("render"));
            Assert.That(screenshot, Has.Count.GreaterThan(1));
        }

        [Test]
        public void TheLegend_IsInTheScreenshot_AsTheScreenShowsIt_UnderTheCaption()
        {
            FillSlotsAs(ViewKind.Heatmap);
            _slots.Legend = new LegendSpec("Duration", null, 0, 19.2f, "s");
            _layers.Show(_slots, false, "Position Heatmap 1");

            var expected = new[] { "render", "heatmap", "Position Heatmap 1", "Duration", "0 s", "19.2 s",
                "Position Heatmap 1" };
            Assert.That(Screen(), Is.EqualTo(expected));
            Assert.That(Screenshot(), Is.EqualTo(expected));

            _slots.Legend = null;
            _layers.Show(_slots, false, "Position Heatmap 1");
            Assert.That(Screenshot(), Is.EqualTo(new[] { "render", "heatmap", "Position Heatmap 1" }));
        }

        [Test]
        public void TheGazeIsAboveTheViewLayer_OnScreenAndInTheScreenshot()
        {
            FillSlotsAs(ViewKind.Heatmap);
            // As a frame of gaze draws it, its circle not shown.
            _layers.Gaze.style.backgroundImage = Background.FromRenderTexture(Texture("gaze"));
            _layers.Gaze[0].style.display = DisplayStyle.None;
            _layers.Show(_slots, false, null);

            var expected = new[] { "render", "heatmap", "gaze", "Position Heatmap 1" };
            Assert.That(Screen(), Is.EqualTo(expected));
            Assert.That(Screenshot(), Is.EqualTo(expected));
        }

        [Test]
        public void AHeatmapAtFullOpacity_TurnsTheCameraOff_AndHidesTheOutline([Values(0.5f, 1f)] float opacity)
        {
            FillSlotsAs(ViewKind.Heatmap);
            _slots.Opacity = opacity;
            _layers.Show(_slots, false, null);

            Assert.That(_layers.CameraRenders, Is.EqualTo(opacity < 1));
            Assert.That(_layers.OutlineHidden, Is.True);
        }

        [Test]
        public void TheRenderShowsTheOutline_AndAKindShowingNoViewHidesTheRenderAndTheOutline()
        {
            _layers.Show(_slots, false, null);
            Assert.That(_layers.CameraRenders, Is.True);
            Assert.That(_layers.OutlineHidden, Is.False);

            _layers.Show(_slots, true, null);
            Assert.That(_layers.CameraRenders, Is.False);
            Assert.That(_layers.OutlineHidden, Is.True);
            Assert.That(Screenshot(), Is.EqualTo(new[] { "render", "fill" }));
        }

        [Test]
        public void TrajectoryLabels_AreDrawnInTheScreenshot_AtTheirPoints()
        {
            FillSlotsAs(ViewKind.Trajectory);
            _layers.Show(_slots, false, null);
            var canvas = new RecordingCanvas();

            _layers.Compose(canvas);

            Assert.That(canvas.Labels, Is.EqualTo(new[]
            {
                ("Start", new Vector2(0.25f, 0.4f), new Vector2(0.5f, 1)),
                ("End", new Vector2(0.75f, 0.6f), new Vector2(0.5f, 1)),
                ("Trajectory 1", Vector2.zero, Vector2.zero)
            }));
            Assert.That(_layers.CameraRenders, Is.True);
            Assert.That(_layers.OutlineHidden, Is.False);
        }

        [Test]
        public void CancellingTheSave_FreesTheImageOnce([Values] bool imageReadFirst)
        {
            var image = new Texture2D(1, 1);
            var read = new UniTaskCompletionSource<(Texture2D, string)>();
            var path = new UniTaskCompletionSource<string>();
            var freed = new List<Texture2D>();
            var written = 0;

            ViewportScreenshot.Save(read.Task, UniTask.FromResult<(RawView, string)>((null, "No data.")), path.Task,
                (_, _) => written++, freed.Add).Forget();
            if (imageReadFirst)
                read.TrySetResult((image, null));
            path.TrySetResult(null);
            if (!imageReadFirst)
                read.TrySetResult((image, null));

            Assert.That(freed, Is.EqualTo(new[] { image }));
            Assert.That(written, Is.Zero);
            Object.DestroyImmediate(image);
        }

        [Test]
        public void SavingTheImage_WritesIt_AndFreesItOnce()
        {
            var image = new Texture2D(1, 1);
            var file = Path.Combine(Path.GetTempPath(), $"{System.Guid.NewGuid():N}.png");
            var freed = new List<Texture2D>();
            try
            {
                ViewportScreenshot.Save(UniTask.FromResult<(Texture2D, string)>((image, null)),
                    UniTask.FromResult<(RawView, string)>((null, "No data.")), UniTask.FromResult(file),
                    (_, _) => Assert.Fail("The data was written."), freed.Add).Forget();

                Assert.That(File.Exists(file), Is.True);
                Assert.That(freed, Is.EqualTo(new[] { image }));
            }
            finally
            {
                File.Delete(file);
                Object.DestroyImmediate(image);
            }
        }
    }
}
