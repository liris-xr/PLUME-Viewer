using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    /// <summary>
    /// What a viewport shows at points of the world, through <see cref="Annotations"/>: which labels are kept where
    /// they overlap, the ribbons of the lines, and, rendered by a camera of the built-in pipeline looking along +Z, a
    /// label dimmed behind a cube and an addon's view drawing a path and a labelled point.
    /// </summary>
    public class AnnotationsTests
    {
        // A view as an addon writes one, with the package's public types only: a red path across the middle of the
        // view, and its end labelled.
        private sealed class PathView : IViewportView
        {
            public string Id => "addon/path";
            public string Name => "Path";
            public string Category => ViewportViews.Analysis;
            public string Caption => Name;
            public IReadOnlyList<string> Warnings => Array.Empty<string>();

            public IViewportViewInstance Show(ViewportSlots slots, string savedState) => new Shown(slots);

            private sealed class Shown : IViewportViewInstance
            {
                private static readonly Vector3[] Path = { new(-1, 0, 5), new(1, 0, 5) };

                private readonly ViewportSlots _slots;

                public Shown(ViewportSlots slots) => _slots = slots;

                public void Update(in ViewportFrame frame)
                {
                    _slots.Annotations.AddLine(Path, new[] { Color.red, Color.red }, 0.5f);
                    _slots.Annotations.AddLabel(Path[1], "End");
                }

                public string SaveState() => null;

                public void Dispose()
                {
                }
            }
        }

        private RenderPipelineAsset _defaultPipeline;
        private RenderPipelineAsset _qualityPipeline;
        private RenderTexture _target;
        private Camera _camera;

        [SetUp]
        public void SetUp()
        {
            _defaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _qualityPipeline = QualitySettings.renderPipeline;
            GraphicsSettings.defaultRenderPipeline = null;
            QualitySettings.renderPipeline = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            _target = new RenderTexture(64, 64, 24) { name = "AnnotationsTests target" };
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.targetTexture = _target;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            _camera.nearClipPlane = 0.1f;
            _camera.farClipPlane = 100;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_camera.gameObject);
            _target.Release();
            Object.DestroyImmediate(_target);
            GraphicsSettings.defaultRenderPipeline = _defaultPipeline;
            QualitySettings.renderPipeline = _qualityPipeline;
        }

        [Test]
        public void TheFirstAndLastLabelsAreKeptFirst_ThenTheOthersInOrder()
        {
            var middle = new Rect(0, 0, 50, 10);

            // All in one place: the first only.
            Assert.That(Annotations.LabelsShown(new Rect?[] { middle, middle, middle }),
                Is.EqualTo(new[] { true, false, false }));
            // The last overlaps the second: kept before it.
            Assert.That(Annotations.LabelsShown(new Rect?[] { new Rect(100, 0, 50, 10), middle, middle }),
                Is.EqualTo(new[] { true, false, true }));
            Assert.That(Annotations.LabelsShown(new Rect?[] { middle }), Is.EqualTo(new[] { true }));
            Assert.That(Annotations.LabelsShown(new Rect?[0]), Is.Empty);
        }

        [Test]
        public void ALabelOverlappingOneKeptBeforeIsHidden()
        {
            var shown = Annotations.LabelsShown(new Rect?[]
            {
                new Rect(0, 0, 50, 10),
                new Rect(40, 5, 50, 10),
                new Rect(100, 0, 50, 10),
                new Rect(85, 0, 10, 10)
            });

            // The second overlaps the first; the last, kept second, overlaps none kept before it.
            Assert.That(shown, Is.EqualTo(new[] { true, false, true, true }));
        }

        [Test]
        public void ALabelOutOfViewIsHiddenAndHidesNothing()
        {
            var shown = Annotations.LabelsShown(new Rect?[] { null, new Rect(0, 0, 50, 10) });

            Assert.That(shown, Is.EqualTo(new[] { false, true }));
        }

        [Test]
        public void KeepingLabelsIsDeterministic()
        {
            var rects = Enumerable.Range(0, 20).Select(i => (Rect?)new Rect(i * 7, i % 3 * 4, 20, 10)).ToArray();

            Assert.That(Annotations.LabelsShown(rects), Is.EqualTo(Annotations.LabelsShown(rects)));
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

        [Test]
        public void ALabelBehindTheRendersGeometry_IsDimmed()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.position = new Vector3(0, 0, 4.5f);
            using var annotations = new Annotations();

            // The depth is read a frame or so after the camera rendered it.
            for (var frame = 0; frame < 4; frame++)
            {
                annotations.AddLabel(new Vector3(0, 0, 8), "Behind");
                annotations.AddLabel(new Vector3(0, 1, 3), "In front");
                annotations.Draw(_camera);
                _camera.Render();
                AsyncGPUReadback.WaitAllRequests();
            }

            Object.DestroyImmediate(cube);
            var dimmed = annotations.Element.Query<Label>().ToList()
                .ToDictionary(label => label.text, label => label.ClassListContains("viewport-label--occluded"));
            Assert.That(dimmed, Is.EqualTo(new Dictionary<string, bool> { ["Behind"] = true, ["In front"] = false }));
        }

        [Test]
        public void AnAddonsView_DrawsAPathInTheRender_AndItsLabelledPoint()
        {
            var view = new PathView();
            using var layers = new ViewportLayers(new VisualElement(), _target, () => _camera, new VisualElement(),
                new VisualElement());
            var host = new ViewportViewHost(new ViewportViews(new IViewportView[] { view }), layers.Overlay,
                layers.Annotations, null);
            try
            {
                host.Show(view, null);
                host.Update(new ViewportFrame(_camera, 0, new Vector2Int(_target.width, _target.height), 0, null));
                layers.Annotations.Draw(_camera);
                _camera.Render();

                var image = new Texture2D(_target.width, _target.height, TextureFormat.RGBA32, false);
                RenderTexture.active = _target;
                image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
                RenderTexture.active = null;
                var onPath = image.GetPixel(image.width / 2, image.height / 2);
                var offPath = image.GetPixel(image.width / 2, image.height * 9 / 10);
                Object.DestroyImmediate(image);

                Assert.That((onPath.r, onPath.g, onPath.b), Is.EqualTo((1f, 0f, 0f)).Using(new ColorChannels()));
                Assert.That((offPath.r, offPath.g, offPath.b), Is.EqualTo((0f, 0f, 0f)).Using(new ColorChannels()));
                Assert.That(layers.Annotations.Element.Query<Label>().ToList()
                    .Where(label => label.style.display != DisplayStyle.None).Select(label => label.text),
                    Is.EqualTo(new[] { "End" }));
            }
            finally
            {
                host.Dispose();
            }
        }

        // Equal within a few steps of 8 bits.
        private sealed class ColorChannels : IEqualityComparer<(float, float, float)>
        {
            public bool Equals((float, float, float) a, (float, float, float) b) =>
                Mathf.Abs(a.Item1 - b.Item1) < 0.01f && Mathf.Abs(a.Item2 - b.Item2) < 0.01f &&
                Mathf.Abs(a.Item3 - b.Item3) < 0.01f;

            public int GetHashCode((float, float, float) color) => 0;
        }
    }
}
