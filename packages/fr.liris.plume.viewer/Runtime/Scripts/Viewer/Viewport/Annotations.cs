using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// What a viewport shows at points of the world, added anew every frame: by its view, in its update (see
    /// <see cref="ViewportSlots.Annotations"/>), and by what every viewport shows, e.g. the eye gaze (see
    /// <see cref="EveryViewport"/>). Lines are drawn in the render, for the viewport's camera only, facing it, hidden by
    /// the render's geometry. Over the view's layer, and in screenshots as on screen, from the bottom: an image drawn
    /// for the camera, rings around points, then labels at points, dimmed behind the render's geometry and left out
    /// where they overlap.
    /// </summary>
    public sealed class Annotations : IDisposable
    {
        // Labels behind the render's depth by more than this share of their distance, or a few centimetres, are
        // dimmed: their own line may be drawn in the depth.
        private const float OcclusionTolerance = 0.02f;
        private const float MinOcclusionTolerance = 0.05f;
        private const string OccludedClass = "viewport-label--occluded";

        // The viewport-label style's, in points.
        private static readonly Vector2 LabelPadding = new(4, 1);
        private const float LabelMargin = 4;

        // Each label's bottom centre at its point, as the viewport-label style places it.
        private static readonly Vector2 LabelPivot = new(0.5f, 1);

        private const float RingBorderWidth = 2f;

        private readonly Material _lineMaterial = Resources.Load<Material>("Materials/TrajectoryLine");
        private readonly Material _dottedLineMaterial = Resources.Load<Material>("Materials/TrajectoryDottedLine");

        // The lines added this frame, their points one line after the other, and those the meshes were last built
        // from, for that camera.
        private List<Vector3> _points = new();
        private List<Color> _colors = new();
        private List<(int Count, float Width, bool Dotted)> _lines = new();
        private List<Vector3> _builtPoints = new();
        private List<Color> _builtColors = new();
        private List<(int Count, float Width, bool Dotted)> _builtLines = new();
        private (Matrix4x4 CameraToWorld, Matrix4x4 Projection)? _builtFor;

        // In world space, facing the camera they were built for.
        private Mesh _solid;
        private Mesh _dotted;

        private readonly List<(Vector3 Center, float AngularRadius)> _rings = new();
        private readonly List<(Vector3 Point, string Text)> _labels = new();
        private Action<RenderTexture> _drawImage;

        private readonly VisualElement _image = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _ringLayer = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _labelLayer = new() { pickingMode = PickingMode.Ignore };
        private RenderTexture _imageTarget;

        // A label shown, by its order added, and whether its point was last seen behind the render's depth.
        private sealed class PinnedLabel
        {
            public Label Element;
            public bool Occluded;
            public bool Reading;
        }

        private readonly List<PinnedLabel> _pinned = new();

        // The render's depth, read a frame late under each label shown.
        private PreviewBuffer _depth;
        private bool _disposed;

        public Annotations()
        {
            Element.AddToClassList("viewport-overlay");
            foreach (var layer in new[] { _image, _ringLayer, _labelLayer })
            {
                layer.AddToClassList("viewport-overlay");
                Element.Add(layer);
            }
        }

        /// <summary>Raised every frame for each viewport shown, before its camera renders: what every viewport shows,
        /// e.g. the eye gaze, adds its annotations for that camera.</summary>
        public static event Action<Annotations, Camera> EveryViewport;

        /// <summary>Stretched over the render, above the view's layer.</summary>
        internal VisualElement Element { get; } = new() { pickingMode = PickingMode.Ignore };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => EveryViewport = null;

        /// <summary>Adds, for this frame, a line through <paramref name="points"/> in the color of each, as a
        /// <see cref="ColorScale{T}"/> gives them (in sRGB, their alpha their opacity): a ribbon
        /// <paramref name="width"/> meters wide facing the camera, dotted or plain. A single point is a square as wide.
        /// </summary>
        /// <exception cref="ArgumentException">Not one color per point.</exception>
        public void AddLine(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float width, bool dotted = false)
        {
            if (colors.Count != points.Count)
                throw new ArgumentException("One color per point.", nameof(colors));
            if (points.Count == 0)
                return;

            _points.AddRange(points);
            _colors.AddRange(colors);
            _lines.Add((points.Count, width, dotted));
        }

        /// <summary>Adds, for this frame, <paramref name="text"/> above <paramref name="point"/>. Where labels overlap,
        /// the first and the last added are kept, then the others in order: along a path, its ends first.</summary>
        public void AddLabel(Vector3 point, string text) => _labels.Add((point, text));

        /// <summary>The labels added for this frame so far, e.g. for tests.</summary>
        internal IReadOnlyList<(Vector3 Point, string Text)> Labels => _labels;

        /// <summary>Adds, for this frame, a white ring around <paramref name="center"/>, its radius the angle
        /// <paramref name="angularRadius"/>, in degrees, as the camera sees it at the centre of its view; e.g. the
        /// foveal angle around where the gaze lands.</summary>
        public void AddRing(Vector3 center, float angularRadius) => _rings.Add((center, angularRadius));

        /// <summary>Draws, for this frame, an image over the render: <paramref name="draw"/> clears and draws the
        /// texture it is given, the size the render is shown at. The last one given is drawn.</summary>
        public void DrawImage(Action<RenderTexture> draw) => _drawImage = draw;

        /// <summary>
        /// Which labels are shown, of their rectangles in the order added, null for a label out of view: those not
        /// overlapping a label kept before them, the first and the last added kept first, then the others in order.
        /// </summary>
        public static bool[] LabelsShown(IReadOnlyList<Rect?> rects)
        {
            var shown = new bool[rects.Count];
            var kept = new List<Rect>();
            var byPriority = rects.Count > 1
                ? new[] { 0, rects.Count - 1 }.Concat(Enumerable.Range(1, rects.Count - 2))
                : Enumerable.Range(0, rects.Count);
            foreach (var i in byPriority)
            {
                if (rects[i] is not { } rect || kept.Any(other => other.Overlaps(rect)))
                    continue;

                kept.Add(rect);
                shown[i] = true;
            }

            return shown;
        }

        /// <summary>Draws what was added this frame, and what every viewport shows, for <paramref name="camera"/>
        /// about to render; what is added next is for the next frame. Called once a frame, after the view's update.
        /// </summary>
        internal void Draw(Camera camera)
        {
            // Their failure is logged and the viewport goes on drawing, as a view's closes the view only.
            try
            {
                EveryViewport?.Invoke(this, camera);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            DrawLines(camera);
            UpdateImage();
            PlaceRings(camera);
            PlaceLabels(camera);
        }

        /// <summary>Draws the image, the rings and the labels shown, from the bottom, as the screen shows them.
        /// </summary>
        internal void Compose(IScreenshotCanvas canvas)
        {
            if (Shown(_image))
                canvas.Draw(_imageTarget);

            // From the element's points to shares of the image.
            var shown = Element.layout.size;
            if (shown.y > 0)
            {
                foreach (var ring in _ringLayer.Children().Where(Shown))
                {
                    var rect = ring.layout;
                    canvas.DrawRing(
                        new Rect(rect.x / shown.x, rect.y / shown.y, rect.width / shown.x, rect.height / shown.y),
                        ring.resolvedStyle.borderTopWidth / shown.y);
                }
            }

            foreach (var label in _labelLayer.Children().OfType<Label>().Where(Shown))
                canvas.DrawLabel(label, new Vector2(label.style.left.value.value, label.style.top.value.value) / 100,
                    LabelPivot);
        }

        public void Dispose()
        {
            _disposed = true;
            _depth?.Dispose();
            CoreUtils.Destroy(_solid);
            CoreUtils.Destroy(_dotted);
            if (_imageTarget == null)
                return;

            _imageTarget.Release();
            CoreUtils.Destroy(_imageTarget);
        }

        private static bool Shown(VisualElement element) => element.style.display != DisplayStyle.None;

        // Built again only once the camera or the lines changed, then drawn for this frame and this camera only.
        private void DrawLines(Camera camera)
        {
            var builtFor = (camera.cameraToWorldMatrix, camera.projectionMatrix);
            var changed = !_lines.SequenceEqual(_builtLines) || !_points.SequenceEqual(_builtPoints) ||
                          !_colors.SequenceEqual(_builtColors);
            if (changed || _lines.Count > 0 && !_builtFor.Equals(builtFor))
            {
                BuildLines(camera);
                _builtFor = builtFor;
                (_builtLines, _lines) = (_lines, _builtLines);
                (_builtPoints, _points) = (_points, _builtPoints);
                (_builtColors, _colors) = (_colors, _builtColors);
            }

            _lines.Clear();
            _points.Clear();
            _colors.Clear();
            Draw(_solid, _lineMaterial, camera);
            Draw(_dotted, _dottedLineMaterial, camera);
        }

        private void BuildLines(Camera camera)
        {
            var eye = new RibbonEye(camera.transform.position, camera.transform.forward, camera.transform.up,
                camera.orthographic);
            var solid = new RibbonMesh();
            var dotted = new RibbonMesh();
            var colors = _colors.Select(Drawn).ToList();
            var start = 0;
            foreach (var (count, width, isDotted) in _lines)
            {
                (isDotted ? dotted : solid).Add(_points.GetRange(start, count), colors.GetRange(start, count), width,
                    eye);
                start += count;
            }

            solid.WriteTo(_solid ??=
                new Mesh { name = "PLUME annotation lines", hideFlags = HideFlags.HideAndDontSave });
            dotted.WriteTo(_dotted ??=
                new Mesh { name = "PLUME annotation dotted lines", hideFlags = HideFlags.HideAndDontSave });
        }

        // Vertex colors are drawn as they are: in linear space, which the sRGB colors given are converted to.
        private static Color Drawn(Color color) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;

        // For this frame and this camera only.
        private static void Draw(Mesh mesh, Material material, Camera camera)
        {
            if (mesh == null || mesh.vertexCount == 0)
                return;

            // A layer the camera renders, whichever it is.
            var layer = 0;
            while (layer < 31 && (camera.cullingMask & (1 << layer)) == 0)
                layer++;

            Graphics.RenderMesh(new RenderParams(material)
                {
                    camera = camera, layer = layer, worldBounds = mesh.bounds,
                    shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
                }, mesh, 0,
                Matrix4x4.identity);
        }

        // At the size shown, not the camera's: scaled down, a line of a pixel breaks into dots or vanishes.
        private void UpdateImage()
        {
            var draw = _drawImage;
            _drawImage = null;
            _image.style.display = draw != null ? DisplayStyle.Flex : DisplayStyle.None;
            if (draw == null)
                return;

            // shortcut: in points, not pixels (Unity 2022 has no scaledPixelsPerPoint), a bit soft on scaled panels.
            var width = Mathf.Max(1, Mathf.RoundToInt(Element.layout.width));
            var height = Mathf.Max(1, Mathf.RoundToInt(Element.layout.height));
            if (_imageTarget == null || _imageTarget.width != width || _imageTarget.height != height)
            {
                if (_imageTarget != null)
                {
                    _imageTarget.Release();
                    CoreUtils.Destroy(_imageTarget);
                }

                _imageTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
                    { name = "PLUME annotations image" };
                _image.style.backgroundImage = Background.FromRenderTexture(_imageTarget);
            }

            try
            {
                draw(_imageTarget);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            _image.MarkDirtyRepaint();
        }

        // Around its centre, its radius the angle on the camera's vertical field of view; hidden behind the camera.
        private void PlaceRings(Camera camera)
        {
            while (_ringLayer.childCount < _rings.Count)
            {
                var ring = new VisualElement { pickingMode = PickingMode.Ignore };
                ring.style.position = Position.Absolute;
                ring.style.borderTopWidth = ring.style.borderBottomWidth =
                    ring.style.borderLeftWidth = ring.style.borderRightWidth = RingBorderWidth;
                ring.style.borderTopColor = ring.style.borderBottomColor =
                    ring.style.borderLeftColor = ring.style.borderRightColor = Color.white;
                _ringLayer.Add(ring);
            }

            var size = Element.layout.size;
            for (var i = 0; i < _ringLayer.childCount; i++)
            {
                var ring = _ringLayer[i];
                var point = i < _rings.Count ? camera.WorldToViewportPoint(_rings[i].Center) : Vector3.zero;
                ring.style.display = point.z > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                if (point.z <= 0)
                    continue;

                // m11 is 1 / tan(half the vertical field of view), whatever the camera's projection settings.
                var radius = Mathf.Tan(_rings[i].AngularRadius * Mathf.Deg2Rad) * camera.projectionMatrix.m11 *
                             size.y / 2;
                ring.style.width = ring.style.height = radius * 2;
                ring.style.borderTopLeftRadius = ring.style.borderTopRightRadius =
                    ring.style.borderBottomLeftRadius = ring.style.borderBottomRightRadius = radius;
                ring.style.left = point.x * size.x - radius;
                ring.style.top = (1 - point.y) * size.y - radius;
            }

            _rings.Clear();
        }

        // Each label above its point, hidden behind the camera, outside its view, or where it overlaps a label kept
        // before it; dimmed when its point was behind the render's depth.
        private void PlaceLabels(Camera camera)
        {
            if (_labels.Count > 0)
                _depth ??= new PreviewBuffer();
            _depth?.Track(_labels.Count > 0 ? camera : null);

            while (_pinned.Count < _labels.Count)
            {
                var label = new Label { pickingMode = PickingMode.Ignore };
                label.AddToClassList("viewport-label");
                _labelLayer.Add(label);
                _pinned.Add(new PinnedLabel { Element = label });
            }

            var overlay = _labelLayer.layout.size;
            var points = _labels.Select(label => camera.WorldToViewportPoint(label.Point)).ToList();
            var rects = new Rect?[_labels.Count];
            for (var i = 0; i < _labels.Count; i++)
            {
                _pinned[i].Element.text = _labels[i].Text;
                rects[i] = LabelRect(_pinned[i].Element, points[i], overlay);
            }

            var shown = LabelsShown(rects);
            for (var i = 0; i < _pinned.Count; i++)
            {
                var pinned = _pinned[i];
                var label = pinned.Element;
                label.style.display = i < shown.Length && shown[i] ? DisplayStyle.Flex : DisplayStyle.None;
                if (!Shown(label))
                    continue;

                label.style.left = Length.Percent(points[i].x * 100);
                label.style.top = Length.Percent((1 - points[i].y) * 100);
                label.EnableInClassList(OccludedClass, pinned.Occluded);
                ReadDepth(pinned, points[i]);
            }

            _labels.Clear();
        }

        // The label's rectangle in the overlay, above its point, as the viewport-label style places it; null when the
        // point is behind the camera or outside its view.
        private static Rect? LabelRect(Label label, Vector3 viewportPoint, Vector2 overlay)
        {
            if (viewportPoint.z <= 0 || viewportPoint.x < 0 || viewportPoint.x > 1 || viewportPoint.y < 0 ||
                viewportPoint.y > 1)
                return null;

            var size = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined, 0,
                VisualElement.MeasureMode.Undefined) + new Vector2(LabelPadding.x * 2, LabelPadding.y * 2);
            var anchor = new Vector2(viewportPoint.x * overlay.x, (1 - viewportPoint.y) * overlay.y - LabelMargin);
            return new Rect(anchor.x - size.x / 2, anchor.y - size.y, size.x, size.y);
        }

        // Whether the label's point is behind the render's depth there, read a frame or so late, one read at a time.
        private void ReadDepth(PinnedLabel label, Vector3 viewportPoint)
        {
            var depth = _depth.Texture;
            if (label.Reading || depth == null)
                return;

            label.Reading = true;
            var x = Mathf.Clamp((int)(viewportPoint.x * depth.width), 0, depth.width - 1);
            var y = Mathf.Clamp((int)(viewportPoint.y * depth.height), 0, depth.height - 1);
            AsyncGPUReadback.Request(depth, 0, x, 1, y, 1, 0, 1, TextureFormat.RFloat, request =>
            {
                label.Reading = false;
                if (_disposed || request.hasError)
                    return;

                // 0 before the camera rendered the depth; far away where nothing is drawn.
                var sceneDepth = request.GetData<float>()[0];
                var tolerance = Mathf.Max(MinOcclusionTolerance, OcclusionTolerance * viewportPoint.z);
                label.Occluded = sceneDepth > 0 && sceneDepth < viewportPoint.z - tolerance;
            });
        }
    }

    /// <summary>Where a ribbon is seen from, which it faces.</summary>
    internal readonly struct RibbonEye
    {
        public Vector3 Position { get; }
        public Vector3 Forward { get; }
        public Vector3 Up { get; }
        public bool Orthographic { get; }

        public RibbonEye(Vector3 position, Vector3 forward, Vector3 up, bool orthographic)
        {
            Position = position;
            Forward = forward;
            Up = up;
            Orthographic = orthographic;
        }

        /// <summary>The direction from <paramref name="point"/> to the eye.</summary>
        public Vector3 ToEye(Vector3 point) => Orthographic ? -Forward : (Position - point).normalized;
    }

    /// <summary>
    /// Polylines as ribbons of a width facing an eye, as a line renderer aligned to the view draws them, with their
    /// colors and, along them, a texture coordinate in widths, which repeats a dotted texture.
    /// </summary>
    internal sealed class RibbonMesh
    {
        public readonly List<Vector3> Vertices = new();
        public readonly List<Color> Colors = new();
        public readonly List<Vector2> Uvs = new();
        public readonly List<int> Triangles = new();

        /// <summary>Adds a ribbon along <paramref name="points"/>; a single point is a square, as wide.</summary>
        public void Add(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float width, RibbonEye eye)
        {
            if (points.Count == 1)
            {
                var half = eye.Up * (width / 2);
                Add(new[] { points[0] - half, points[0] + half }, new[] { colors[0], colors[0] }, width, eye);
                return;
            }

            var first = Vertices.Count;
            var length = 0f;
            var side = Vector3.zero;
            for (var i = 0; i < points.Count; i++)
            {
                var tangent = points[Math.Min(i + 1, points.Count - 1)] - points[Math.Max(i - 1, 0)];
                var across = Vector3.Cross(tangent, eye.ToEye(points[i]));
                // Kept from the point before where the line runs towards the eye, or doubles back.
                if (across.sqrMagnitude > 1e-12f)
                    side = across.normalized * (width / 2);

                if (i > 0)
                    length += Vector3.Distance(points[i - 1], points[i]);

                Vertices.Add(points[i] - side);
                Vertices.Add(points[i] + side);
                Colors.Add(colors[i]);
                Colors.Add(colors[i]);
                Uvs.Add(new Vector2(length / width, 0));
                Uvs.Add(new Vector2(length / width, 1));

                if (i == 0)
                    continue;

                var v = first + 2 * i;
                Triangles.AddRange(new[] { v - 2, v - 1, v, v - 1, v + 1, v });
            }
        }

        /// <summary>Replaces what <paramref name="mesh"/> holds.</summary>
        public void WriteTo(Mesh mesh)
        {
            mesh.Clear();
            mesh.indexFormat = Vertices.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(Vertices);
            mesh.SetColors(Colors);
            mesh.SetUVs(0, Uvs);
            mesh.SetTriangles(Triangles, 0);
            mesh.RecalculateBounds();
        }
    }
}
