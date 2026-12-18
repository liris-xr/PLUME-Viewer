using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // What a viewport draws over its render and what its screenshots draw, without a GPU: the screenshots' draws are
    // recorded, the views are stand-ins filling the slots as each kind of view does, and their camera renders nothing.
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
        private Camera _camera;

        [SetUp]
        public void SetUp()
        {
            _render = new VisualElement();
            _layers = new ViewportLayers(_render, Texture("render"), () => null, new VisualElement());
            _slots = new ViewportSlots(_layers.Overlay, _layers.Annotations, null);
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.targetTexture = Texture("camera");
        }

        [TearDown]
        public void TearDown()
        {
            _layers.Dispose();
            Object.DestroyImmediate(_camera.gameObject);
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

        // As each kind fills its slots in a frame: a buffer view at half opacity, with its tooltip; a heatmap at full
        // opacity; a trajectory's marker labels, one of them behind the camera left out.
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
                    _slots.Annotations.AddLabel(PointAt(0.25f, 0.4f), "Start");
                    _slots.Annotations.AddLabel(-_camera.transform.forward, "Behind");
                    _slots.Annotations.AddLabel(PointAt(0.75f, 0.6f), "End");
                    _slots.Caption = "Trajectory 1";
                    break;
            }

            _layers.Annotations.Draw(_camera);
        }

        // In front of the camera, at that point of the render from its top left.
        private Vector3 PointAt(float x, float y) => _camera.ViewportToWorldPoint(new Vector3(x, 1 - y, 5));

        // The slots shown, of a view of that name.
        private (ViewportSlots, string)[] Shown(string name = null) => new[] { (_slots, name) };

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
            _layers.Show(Shown(), false);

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
            _layers.Show(Shown("Position Heatmap 1"), false);

            var expected = new[] { "render", "heatmap", "Position Heatmap 1", "Duration", "0 s", "19.2 s",
                "Position Heatmap 1" };
            Assert.That(Screen(), Is.EqualTo(expected));
            Assert.That(Screenshot(), Is.EqualTo(expected));

            _slots.Legend = null;
            _layers.Show(Shown("Position Heatmap 1"), false);
            Assert.That(Screenshot(), Is.EqualTo(new[] { "render", "heatmap", "Position Heatmap 1" }));
        }

        [Test]
        public void TheAnnotations_OfTheViewAndOfEveryViewport_AreAboveTheViewLayer_OnScreenAndInTheScreenshot()
        {
            FillSlotsAs(ViewKind.Heatmap);
            _slots.Annotations.AddLabel(PointAt(0.5f, 0.5f), "Marker");
            // As the eye gaze draws its footprint and ray in every viewport.
            var drawn = 0;
            void Gaze(Annotations annotations, Camera camera) => annotations.DrawImage(_ => drawn++);
            Annotations.EveryViewport += Gaze;
            try
            {
                _layers.Annotations.Draw(_camera);
            }
            finally
            {
                Annotations.EveryViewport -= Gaze;
            }

            _layers.Show(Shown(), false);

            var expected = new[] { "render", "heatmap", "PLUME annotations image", "Marker", "Position Heatmap 1" };
            Assert.That(drawn, Is.EqualTo(1));
            Assert.That(Screen(), Is.EqualTo(expected));
            Assert.That(Screenshot(), Is.EqualTo(expected));
        }

        [Test]
        public void StackedViews_AreMixedOverTheTopOneCoveringTheRender_TheirLegendsTopFirst()
        {
            var below = new ViewportSlots(_layers.Overlay, _layers.Annotations, null)
                { Layer = Texture("trajectory"), Opacity = 0.5f, CoversRender = true };
            var position = new ViewportSlots(_layers.Overlay, _layers.Annotations, null)
            {
                Layer = Texture("position"), CoversRender = true, HidesOutline = true,
                Legend = new LegendSpec("Presence", null, 0, 5, "s")
            };
            var gaze = new ViewportSlots(_layers.Overlay, _layers.Annotations, null)
            {
                Layer = Texture("gaze"), Opacity = 0.5f, CoversRender = true,
                Legend = new LegendSpec("Gaze", null, 0, 2, "s")
            };

            _layers.Show(new[] { (below, "Trajectory 1"), (position, "Position Heatmap 1"), (gaze, "Eye Gaze 1") },
                false);

            Assert.That(_layers.CameraRenders, Is.False, "under the position heatmap covering it");
            Assert.That(_layers.CoveringLayer.name, Is.EqualTo("position"));
            Assert.That(_layers.OutlineHidden, Is.True);
            var expected = new[]
            {
                "render", "PLUME layer composite", "Eye Gaze 1", "Gaze", "0 s", "2 s", "Position Heatmap 1",
                "Presence", "0 s", "5 s"
            };
            Assert.That(Screen(), Is.EqualTo(expected));
            Assert.That(Screenshot(), Is.EqualTo(expected));
        }

        [Test]
        public void AHeatmapAtFullOpacity_TurnsTheCameraOff_AndHidesTheOutline([Values(0.5f, 1f)] float opacity)
        {
            FillSlotsAs(ViewKind.Heatmap);
            _slots.Opacity = opacity;
            _layers.Show(Shown(), false);

            Assert.That(_layers.CameraRenders, Is.EqualTo(opacity < 1));
            Assert.That(_layers.OutlineHidden, Is.True);
        }

        [Test]
        public void TheRenderShowsTheOutline_AndAKindShowingNoViewHidesTheRenderAndTheOutline()
        {
            _layers.Show(Shown(), false);
            Assert.That(_layers.CameraRenders, Is.True);
            Assert.That(_layers.OutlineHidden, Is.False);

            _layers.Show(Shown(), true);
            Assert.That(_layers.CameraRenders, Is.False);
            Assert.That(_layers.OutlineHidden, Is.True);
            Assert.That(Screenshot(), Is.EqualTo(new[] { "render", "fill" }));
        }

        [Test]
        public void TrajectoryLabels_AreDrawnInTheScreenshot_AtTheirPoints()
        {
            FillSlotsAs(ViewKind.Trajectory);
            _layers.Show(Shown(), false);
            var canvas = new RecordingCanvas();

            _layers.Compose(canvas);

            Assert.That(canvas.Labels.Select(label => (label.Text, Rounded(label.Pin), label.Pivot)), Is.EqualTo(new[]
            {
                ("Start", new Vector2(0.25f, 0.4f), new Vector2(0.5f, 1)),
                ("End", new Vector2(0.75f, 0.6f), new Vector2(0.5f, 1)),
                ("Trajectory 1", Vector2.zero, Vector2.zero)
            }));
            Assert.That(_layers.CameraRenders, Is.True);
            Assert.That(_layers.OutlineHidden, Is.False);
        }

        // To a ten thousandth: the points went through the camera's matrices.
        private static Vector2 Rounded(Vector2 pin) =>
            new(Mathf.Round(pin.x * 1e4f) / 1e4f, Mathf.Round(pin.y * 1e4f) / 1e4f);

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
