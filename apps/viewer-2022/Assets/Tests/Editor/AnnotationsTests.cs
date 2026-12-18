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
    /// What a viewport shows at points of the world, through <see cref="Annotations"/>: where labels go where they
    /// would overlap, the quads of the lines and discs, and, rendered by a camera of the built-in pipeline looking
    /// along +Z, a label dimmed behind a cube, lines hidden or dimmed behind it, and an addon's view drawing a path and
    /// a labelled point.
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

        // Where each label ends up, of its rectangle and offset.
        private static Rect?[] Placed(IReadOnlyList<Rect?> rects)
        {
            var offsets = Annotations.LabelOffsets(rects);
            return rects.Select((rect, i) => rect is { } r && offsets[i] is { } offset
                ? new Rect(r.position + offset, r.size)
                : (Rect?)null).ToArray();
        }

        [Test]
        public void LabelsInOnePlace_FanOutAroundIt_NoneHidden_TheFirstKeptInPlace()
        {
            var middle = new Rect(0, 0, 50, 10);
            var rects = new Rect?[] { middle, middle, middle, middle };

            var offsets = Annotations.LabelOffsets(rects);
            var placed = Placed(rects);

            Assert.That(offsets[0], Is.EqualTo(Vector2.zero));
            Assert.That(offsets.All(offset => offset != null), "none hidden");
            for (var i = 0; i < placed.Length; i++)
            for (var j = i + 1; j < placed.Length; j++)
                Assert.That(placed[i].Value.Overlaps(placed[j].Value), Is.False, $"{i} and {j} overlap");
            // Slightly: a label's size away at most.
            Assert.That(offsets.Max(offset => Mathf.Abs(offset.Value.x)), Is.LessThanOrEqualTo(50));
            Assert.That(offsets.Max(offset => Mathf.Abs(offset.Value.y)), Is.LessThanOrEqualTo(10));
        }

        [Test]
        public void ALabelOverlappingNone_StaysAtItsPlace()
        {
            var offsets = Annotations.LabelOffsets(new Rect?[] { new Rect(0, 0, 50, 10), new Rect(100, 0, 50, 10) });

            Assert.That(offsets, Is.EqualTo(new Vector2?[] { Vector2.zero, Vector2.zero }));
        }

        [Test]
        public void ALabelOutOfView_IsHidden_AndMovesNothing()
        {
            var offsets = Annotations.LabelOffsets(new Rect?[] { null, new Rect(0, 0, 50, 10) });

            Assert.That(offsets, Is.EqualTo(new Vector2?[] { null, Vector2.zero }));
        }

        [Test]
        public void PlacingLabelsIsDeterministic()
        {
            var rects = Enumerable.Range(0, 20).Select(i => (Rect?)new Rect(i * 7, i % 3 * 4, 20, 10)).ToArray();

            Assert.That(Annotations.LabelOffsets(rects), Is.EqualTo(Annotations.LabelOffsets(rects)));
        }

        [Test]
        public void ALine_IsAQuadPerSegment_EachCornerKnowingItsSegmentsOtherEnd()
        {
            var strokes = new StrokeMesh();

            strokes.AddLine(new[] { Vector3.zero, Vector3.right, Vector3.up },
                new[] { Color.blue, Color.red, Color.green }, 3, 0, Color.black, 1.5f, 0.3f, false);

            Assert.That(strokes.LineVertices, Has.Count.EqualTo(8));
            // The first segment: its start's corners, then its end's.
            Assert.That(strokes.LineVertices.Take(4), Is.EqualTo(new[] { Vector3.zero, Vector3.zero, Vector3.right,
                Vector3.right }));
            Assert.That(strokes.LineCorners.Take(4).Select(corner => (corner.x, corner.y)),
                Is.EqualTo(new[] { (-1f, -1f), (-1f, 1f), (1f, -1f), (1f, 1f) }));
            Assert.That((Vector3)strokes.LineOthers[0], Is.EqualTo(Vector3.right));
            Assert.That((Vector3)strokes.LineOthers[2], Is.EqualTo(Vector3.zero));
            // The metres along the line at each corner's end.
            Assert.That(strokes.LineOthers[6].w, Is.EqualTo(1 + Mathf.Sqrt(2)).Within(1e-5f));
            Assert.That(strokes.LineStyles[0], Is.EqualTo(new Vector4(1.5f, 0.3f, 0, 0)));
        }

        [Test]
        public void APointAlone_IsADotOfNoLength()
        {
            var strokes = new StrokeMesh();

            strokes.AddLine(new[] { Vector3.one }, new[] { Color.blue }, 0, 0.2f, Color.clear, 0, 0, false);

            Assert.That(strokes.LineVertices, Has.Count.EqualTo(4));
            Assert.That(strokes.LineVertices.Concat(strokes.LineOthers.Select(other => (Vector3)other)),
                Has.All.EqualTo(Vector3.one));
        }

        [Test]
        public void ACone_IsASegmentFromItsApex_OfNoWidth_ToItsBase_AsWideAsIt()
        {
            var strokes = new StrokeMesh();

            strokes.AddCone(Vector3.zero, Vector3.forward, 0.25f, Color.yellow, 0.3f);

            Assert.That(strokes.LineVertices, Is.EqualTo(new[] { Vector3.zero, Vector3.zero, Vector3.forward,
                Vector3.forward }));
            // Each corner's width in metres, then the other end's.
            Assert.That(strokes.LineCorners.Select(corner => corner.w), Is.EqualTo(new[] { 0, 0, 0.5f, 0.5f }));
            Assert.That(strokes.LineStyles.Select(style => style.w), Is.EqualTo(new[] { 0.5f, 0.5f, 0, 0 }));
        }

        [Test]
        public void ADisc_IsAQuadInItsPlane_AsWideAsItsDiameter()
        {
            var strokes = new StrokeMesh();

            strokes.AddDisc(Vector3.one, Vector3.up, 0.5f, Color.white, Color.black, 1.5f, 1);

            Assert.That(strokes.DiscVertices, Has.Count.EqualTo(4));
            foreach (var vertex in strokes.DiscVertices)
            {
                Assert.That(vertex.y, Is.EqualTo(1).Within(1e-5f), "in its plane");
                Assert.That(Vector3.Distance(vertex, Vector3.one), Is.EqualTo(0.5f * Mathf.Sqrt(2)).Within(1e-5f));
            }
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
            var dimmed = annotations.Element.Query<Label>(className: "viewport-label").ToList()
                .ToDictionary(label => label.text, label => label.ClassListContains("viewport-label--occluded"));
            Assert.That(dimmed, Is.EqualTo(new Dictionary<string, bool> { ["Behind"] = true, ["In front"] = false }));
        }

        [TestCase(Occlusion.Hidden, 0f)]
        [TestCase(Occlusion.Dimmed, 0.3f)]
        [TestCase(Occlusion.None, 1f)]
        public void ALineBehindTheRendersGeometry_IsHiddenOrDimmed_AndOneInFrontShown(Occlusion occlusion,
            float behind)
        {
            // Across the view, behind the cube at its centre, and in front of it lower down.
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.position = new Vector3(0, 0, 4.5f);
            using var annotations = new Annotations();

            // The lines read the depth as the camera rendered it last.
            for (var frame = 0; frame < 3; frame++)
            {
                annotations.AddScreenLine(new[] { new Vector3(-3, 0, 8), new Vector3(3, 0, 8) },
                    new[] { Color.white, Color.white }, 6, Color.clear, occlusion);
                annotations.AddScreenLine(new[] { new Vector3(-3, -1, 3), new Vector3(3, -1, 3) },
                    new[] { Color.white, Color.white }, 6, Color.clear, occlusion);
                annotations.Draw(_camera);
                _camera.Render();
            }

            Object.DestroyImmediate(cube);
            var image = Read(annotations.Image);
            var behindCube = image.GetPixel(image.width / 2, image.height / 2).a;
            var inFront = image.GetPixel(image.width / 2, image.height / 2 - 18).a;
            Object.DestroyImmediate(image);
            Assert.That(behindCube, Is.EqualTo(behind).Within(0.02f));
            Assert.That(inFront, Is.EqualTo(1).Within(0.02f));
        }

        // From behind the camera, as an eye gaze seen from afar, far into the view over a wide wall 4 m away: where it
        // is drawn over the wall, it is in front of it, as its depth is taken in perspective, not linearly on screen.
        [Test]
        public void ALineGoingAwayInFrontOfTheRendersGeometry_IsShown()
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = new Vector3(0, 0, 4.5f);
            wall.transform.localScale = new Vector3(3, 3, 1);
            using var annotations = new Annotations();

            for (var frame = 0; frame < 3; frame++)
            {
                annotations.AddScreenLine(new[] { new Vector3(0, 0.4f, -1), new Vector3(0, 0, 20) },
                    new[] { Color.white, Color.white }, 6, Color.clear, Occlusion.Hidden);
                annotations.Draw(_camera);
                _camera.Render();
            }

            Object.DestroyImmediate(wall);
            // 0.2 above the centre of the view, of tan(30°) at its top: where the line is 1.74 m from the camera.
            var image = Read(annotations.Image);
            var overWall = image.GetPixel(image.width / 2, image.height / 2 + 11).a;
            Object.DestroyImmediate(image);
            Assert.That(overWall, Is.EqualTo(1).Within(0.02f));
        }

        [Test]
        public void ALineBehindTheGeometryOfAViewCoveringTheRender_IsDimmed()
        {
            // The view drew a cube with the camera's matrices into its layer; the camera renders nothing.
            var cover = new RenderTexture(_target.width, _target.height, 24);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var material = new Material(Shader.Find("Unlit/Color"));
            var cmd = new CommandBuffer();
            cmd.SetRenderTarget(cover);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetViewProjectionMatrices(_camera.worldToCameraMatrix, _camera.projectionMatrix);
            cmd.DrawMesh(cube.GetComponent<MeshFilter>().sharedMesh, Matrix4x4.Translate(new Vector3(0, 0, 4.5f)),
                material);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            Object.DestroyImmediate(material);
            Object.DestroyImmediate(cube);
            using var annotations = new Annotations();

            annotations.AddScreenLine(new[] { new Vector3(-3, 0, 8), new Vector3(3, 0, 8) },
                new[] { Color.white, Color.white }, 6, Color.clear, Occlusion.Dimmed);
            annotations.AddScreenLine(new[] { new Vector3(-3, -1, 3), new Vector3(3, -1, 3) },
                new[] { Color.white, Color.white }, 6, Color.clear, Occlusion.Dimmed);
            annotations.Draw(_camera, cover);

            var image = Read(annotations.Image);
            var behindCube = image.GetPixel(image.width / 2, image.height / 2).a;
            var inFront = image.GetPixel(image.width / 2, image.height / 2 - 18).a;
            Object.DestroyImmediate(image);
            cover.Release();
            Object.DestroyImmediate(cover);
            Assert.That(behindCube, Is.EqualTo(0.3f).Within(0.02f));
            Assert.That(inFront, Is.EqualTo(1).Within(0.02f));
        }

        private static Texture2D Read(RenderTexture texture)
        {
            var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            RenderTexture.active = texture;
            image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
            RenderTexture.active = null;
            return image;
        }

        [Test]
        public void AnAddonsView_DrawsAPathOverTheRender_AndItsLabelledPoint()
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

                var image = Read(layers.Annotations.Image);
                var onPath = image.GetPixel(image.width / 2, image.height / 2);
                var offPath = image.GetPixel(image.width / 2, image.height * 9 / 10);
                Object.DestroyImmediate(image);

                Assert.That((onPath.r, onPath.g, onPath.b), Is.EqualTo((1f, 0f, 0f)).Using(new ColorChannels()));
                Assert.That(onPath.a, Is.EqualTo(1).Within(0.01f));
                Assert.That(offPath.a, Is.EqualTo(0).Within(0.01f));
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
