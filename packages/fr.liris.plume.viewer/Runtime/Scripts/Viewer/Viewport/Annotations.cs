using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>What the render's geometry in front of a line or a disc does to it.</summary>
    public enum Occlusion
    {
        /// <summary>Hides it, as a surface of the scene would be.</summary>
        Hidden,

        /// <summary>Dims it: what is behind the geometry still shows, faintly.</summary>
        Dimmed,

        /// <summary>Nothing: it is drawn over the geometry.</summary>
        None
    }

    /// <summary>
    /// What a viewport shows at points of the world, added anew every frame: by its view, in its update (see
    /// <see cref="ViewportSlots.Annotations"/>), and by what every viewport shows, e.g. the eye gaze (see
    /// <see cref="EveryViewport"/>). Over the view's layer, and in screenshots as on screen, from the bottom: an image
    /// drawn for the camera with the lines and discs over it, antialiased, hidden or dimmed behind the render's
    /// geometry as asked (see <see cref="Occlusion"/>); rings around points; then labels at points, dimmed behind the
    /// render's geometry, fanned out where they would overlap, a leader line from each moved to its point, the details
    /// of the one hovered under it (not in screenshots). The render's depth is read as it was rendered last: a frame
    /// late; over a view covering the render, which the camera then does not render, it is the view's own.
    /// </summary>
    public sealed class Annotations : IDisposable
    {
        // Labels behind the render's depth by more than this share of their distance, or a few centimetres, are
        // dimmed: their own line may be drawn in the depth.
        private const float OcclusionTolerance = 0.02f;
        private const float MinOcclusionTolerance = 0.05f;
        private const string OccludedClass = "viewport-label--occluded";

        // The viewport-label style's, in points.
        private static readonly Vector2 LabelPadding = new(6, 1);
        private const float LabelMargin = 4;

        // From a label moved aside to its point: thin, light with a dark outline, to read on any background.
        private const float LeaderWidth = 1;
        private static readonly Color LeaderColor = new(1, 1, 1, 0.85f);
        private static readonly Color LeaderOutline = new(0, 0, 0, 0.35f);

        // Each label's bottom centre at its point, as the viewport-label style places it.
        private static readonly Vector2 LabelPivot = new(0.5f, 1);

        // How far a label moves to leave one kept before it, in label sizes, at most.
        private const int LabelRings = 3;

        private const float RingBorderWidth = 2f;

        // Around the screen lines and the discs, in pixels.
        private const float OutlineWidth = 1.5f;

        // Of a line or a disc dimmed behind the render's geometry.
        private const float DimmedOpacity = 0.3f;

        // Hidden/PLUME/Annotation's passes.
        private const int LinesPass = 0;
        private const int DiscsPass = 1;

        private static readonly int ViewProjectionProperty = Shader.PropertyToID("_PlumeViewProjection");
        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");
        private static readonly int FlipYProperty = Shader.PropertyToID("_PlumeFlipY");
        private static readonly int TargetProperty = Shader.PropertyToID("_PlumeTarget");
        private static readonly int SceneDepthProperty = Shader.PropertyToID("_PlumeSceneDepth");
        private static readonly int HasDepthProperty = Shader.PropertyToID("_PlumeHasDepth");
        private static readonly int DepthParamsProperty = Shader.PropertyToID("_PlumeDepthParams");
        private static readonly int CameraDepthProperty = Shader.PropertyToID("_CameraDepthTexture");

        private readonly Material _material;
        // Hidden/PLUME/PreviewDepth, whose pass 0 makes a covering view's depth linear, as the camera's.
        private readonly Material _linearDepth;

        // The lines and discs added this frame, and those the meshes were last built from.
        private StrokeMesh _strokes = new();
        private StrokeMesh _built = new();
        private Mesh _lineMesh;
        private Mesh _discMesh;

        private readonly List<(Vector3 Center, float AngularRadius)> _rings = new();
        private readonly List<(Vector3 Point, string Text, string Details)> _labels = new();
        private Action<RenderTexture> _drawImage;

        private readonly VisualElement _image = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _ringLayer = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _labelLayer = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _details = new Label { pickingMode = PickingMode.Ignore }.AsWritten();
        private RenderTexture _imageTarget;

        // A label shown, by its order added, and whether its point was last seen behind the render's depth.
        private sealed class PinnedLabel
        {
            public Label Element;
            public string Details;
            public bool Occluded;
            public bool Reading;

            // The depth of its point when its read was requested, and the callback reading it, made once.
            public float Depth;
            public Action<AsyncGPUReadbackRequest> OnDepthRead;
        }

        private readonly List<PinnedLabel> _pinned = new();
        private PinnedLabel _hovered;

        // Reused every frame, not to allocate them for each frame drawn.
        private readonly List<Vector3> _labelPoints = new();
        private readonly List<Rect?> _labelRects = new();
        private readonly List<Vector2?> _labelOffsets = new();
        private readonly List<Rect> _placedLabels = new();
        private readonly List<Color> _drawnColors = new();
        private readonly Vector3[] _leaderPoints = new Vector3[2];
        private readonly Color[] _leaderColors = new Color[2];
        private CommandBuffer _commands;

        // The render's depth, read by the lines and discs, and a frame late under each label shown: the camera's, or
        // that of the view covering the render, made linear into _coverDepth.
        private PreviewBuffer _depth;
        private RenderTexture _coverDepth;
        private Texture _sceneDepth;
        private bool _disposed;

        public Annotations()
        {
            _material = new Material(Resources.Load<Shader>("Shaders/Annotation"))
                { hideFlags = HideFlags.HideAndDontSave };
            _linearDepth = new Material(Resources.Load<Shader>("Shaders/PreviewDepth"))
                { hideFlags = HideFlags.HideAndDontSave };
            Element.AddToClassList("viewport-overlay");
            foreach (var layer in new[] { _image, _ringLayer, _labelLayer })
            {
                layer.AddToClassList("viewport-overlay");
                Element.Add(layer);
            }

            // Atop the labels, out of the label layer screenshots draw.
            _details.style.position = Position.Absolute;
            _details.AddToClassList("preview-tooltip");
            Element.Add(_details);
        }

        /// <summary>Raised every frame for each viewport shown, before its camera renders: what every viewport shows,
        /// e.g. the eye gaze, adds its annotations for that camera.</summary>
        public static event Action<Annotations, Camera> EveryViewport;

        /// <summary>Stretched over the render, above the view's layer.</summary>
        internal VisualElement Element { get; } = new() { pickingMode = PickingMode.Ignore };

        /// <summary>The image drawn this frame, with the lines and discs, e.g. for tests; null before any.</summary>
        internal RenderTexture Image => _imageTarget;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => EveryViewport = null;

        /// <summary>Adds, for this frame, a line through <paramref name="points"/> in the color of each, as a
        /// <see cref="ColorScale{T}"/> gives them (in sRGB, their alpha their opacity): <paramref name="width"/> metres
        /// wide, as wide on screen as a ribbon facing the camera, dotted or plain, hidden behind the render's geometry.
        /// A single point is a round dot as wide.
        /// </summary>
        /// <exception cref="ArgumentException">Not one color per point.</exception>
        public void AddLine(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float width, bool dotted = false)
        {
            CheckColors(points, colors);
            _strokes.AddLine(points, DrawnColors(colors), 0, width, Color.clear, 0, Opacity(Occlusion.Hidden), dotted);
        }

        /// <summary>Adds, for this frame, a line through <paramref name="points"/> in the color of each (in sRGB, their
        /// alpha their opacity), <paramref name="pixels"/> wide on screen whatever its distance, with an
        /// <paramref name="outline"/> of a pixel and a half on each side, none when clear.</summary>
        /// <exception cref="ArgumentException">Not one color per point.</exception>
        public void AddScreenLine(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float pixels,
            Color outline, Occlusion occlusion)
        {
            CheckColors(points, colors);
            _strokes.AddLine(points, DrawnColors(colors), pixels, 0, Drawn(outline),
                outline.a > 0 ? OutlineWidth : 0, Opacity(occlusion), false);
        }

        // The colors as drawn, in a list reused by every line: the strokes copy them as they are added.
        private IReadOnlyList<Color> DrawnColors(IReadOnlyList<Color> colors)
        {
            _drawnColors.Clear();
            for (var i = 0; i < colors.Count; i++)
                _drawnColors.Add(Drawn(colors[i]));
            return _drawnColors;
        }

        /// <summary>Adds, for this frame, a disc of <paramref name="radius"/> metres around <paramref name="center"/>,
        /// facing <paramref name="normal"/>, e.g. lying on a surface: filled with <paramref name="fill"/> (in sRGB, its
        /// alpha its opacity), with an <paramref name="outline"/> of a pixel and a half outside it, none when clear.
        /// </summary>
        public void AddDisc(Vector3 center, Vector3 normal, float radius, Color fill, Color outline,
            Occlusion occlusion) =>
            _strokes.AddDisc(center, normal, radius, Drawn(fill), Drawn(outline), outline.a > 0 ? OutlineWidth : 0,
                Opacity(occlusion));

        /// <summary>Adds, for this frame, a cone from <paramref name="apex"/> to a base of <paramref name="radius"/>
        /// metres around <paramref name="baseCentre"/>, filled with <paramref name="color"/> (in sRGB, its alpha its
        /// opacity): from its apex, widening to its base, drawn round, facing the camera.</summary>
        public void AddCone(Vector3 apex, Vector3 baseCentre, float radius, Color color, Occlusion occlusion) =>
            _strokes.AddCone(apex, baseCentre, radius, Drawn(color), Opacity(occlusion));

        /// <summary>Adds, for this frame, <paramref name="text"/> above <paramref name="point"/>. Where labels would
        /// overlap, the first and the last added keep their place, then the others in order: along a path, its ends
        /// first; the others move aside, a label's size at a time (see <see cref="LabelOffsets"/>). Hovered, it shows
        /// <paramref name="details"/> under it, unless null, e.g. what a label sums up.</summary>
        public void AddLabel(Vector3 point, string text, string details = null) =>
            _labels.Add((point, text, details));

        /// <summary>The labels added for this frame so far, e.g. for tests.</summary>
        internal IReadOnlyList<(Vector3 Point, string Text, string Details)> Labels => _labels;

        /// <summary>The lines and discs added for this frame so far, e.g. for tests.</summary>
        internal StrokeMesh Strokes => _strokes;

        /// <summary>Adds, for this frame, a white ring around <paramref name="center"/>, its radius the angle
        /// <paramref name="angularRadius"/>, in degrees, as the camera sees it at the centre of its view; e.g. the
        /// foveal angle around where the gaze lands.</summary>
        public void AddRing(Vector3 center, float angularRadius) => _rings.Add((center, angularRadius));

        /// <summary>Draws, for this frame, an image over the render: <paramref name="draw"/> clears and draws the
        /// texture it is given, the size the render is shown at. The last one given is drawn, the lines and discs over
        /// it.</summary>
        public void DrawImage(Action<RenderTexture> draw) => _drawImage = draw;

        /// <summary>
        /// Where each label goes from its place, in points, of their rectangles in the order added, null for a label
        /// out of view: the first and the last added at their place, then the others in order, each at the first place
        /// overlapping no label placed before it, around its own, nearest first: above, aside, then below it, a label's
        /// size away, then two; where every place overlaps, the least overlapping. No label is hidden.
        /// </summary>
        public static Vector2?[] LabelOffsets(IReadOnlyList<Rect?> rects)
        {
            var offsets = new List<Vector2?>();
            LabelOffsets(rects, offsets, new List<Rect>());
            return offsets.ToArray();
        }

        // Into lists reused every frame: offsets the result, placed the rectangles placed so far.
        private static void LabelOffsets(IReadOnlyList<Rect?> rects, List<Vector2?> offsets, List<Rect> placed)
        {
            offsets.Clear();
            placed.Clear();
            for (var i = 0; i < rects.Count; i++)
                offsets.Add(null);

            for (var order = 0; order < rects.Count; order++)
            {
                // The first, the last, then the others in order.
                var i = order == 0 || rects.Count == 1 ? order : order == 1 ? rects.Count - 1 : order - 1;
                if (rects[i] is not { } rect)
                    continue;

                var best = Vector2.zero;
                var bestOverlap = float.PositiveInfinity;
                for (var place = 0; place < LabelPlaceCount; place++)
                {
                    var offset = LabelPlace(place, rect.size);
                    var moved = new Rect(rect.position + offset, rect.size);
                    var overlap = 0f;
                    foreach (var other in placed)
                        overlap += OverlapArea(other, moved);
                    if (overlap >= bestOverlap)
                        continue;

                    (best, bestOverlap) = (offset, overlap);
                    if (overlap == 0)
                        break;
                }

                placed.Add(new Rect(rect.position + best, rect.size));
                offsets[i] = best;
            }
        }

        private const int LabelPlaceCount = 1 + 8 * LabelRings;

        // Its own place, then around it on rings a label's size apart: up first, the screen's y going down.
        private static Vector2 LabelPlace(int place, Vector2 size)
        {
            if (place == 0)
                return Vector2.zero;

            var ring = (place - 1) / 8 + 1;
            var angle = ((place - 1) % 8 * 45 - 90) * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(angle) * size.x, Mathf.Sin(angle) * size.y) * ring;
        }

        private static float OverlapArea(Rect a, Rect b) =>
            Mathf.Max(0, Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin)) *
            Mathf.Max(0, Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin));

        /// <summary>Draws what was added this frame, and what every viewport shows, for <paramref name="camera"/>
        /// about to render; what is added next is for the next frame. Called once a frame, after the view's update.
        /// </summary>
        /// <param name="cover">The view's layer covering the render, which the camera then does not render: its depth
        /// buffer, drawn with the camera's matrices, is the render's depth; none when null or without one.</param>
        internal void Draw(Camera camera, RenderTexture cover = null)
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

            var readsDepth = _labels.Count > 0 || !_strokes.IsEmpty;
            var covered = readsDepth && cover != null && cover.depth > 0;
            if (readsDepth && !covered)
                _depth ??= new PreviewBuffer();
            _depth?.Track(readsDepth && !covered ? camera : null);
            _sceneDepth = covered ? CoverDepth(camera, cover) : _depth?.Texture;

            // The labels first: the leaders of those moved are lines of the image.
            PlaceLabels(camera);
            UpdateImage(camera);
            PlaceRings(camera);
        }

        // The linear eye depth of the covering view's layer, as the camera's: far where it drew nothing.
        private RenderTexture CoverDepth(Camera camera, RenderTexture cover)
        {
            if (_coverDepth == null || _coverDepth.width != cover.width || _coverDepth.height != cover.height)
            {
                if (_coverDepth != null)
                {
                    _coverDepth.Release();
                    CoreUtils.Destroy(_coverDepth);
                }

                _coverDepth = new RenderTexture(cover.width, cover.height, 0, RenderTextureFormat.RFloat)
                    { name = "PLUME annotations depth" };
            }

            _linearDepth.SetVector(DepthParamsProperty, new Vector4(camera.nearClipPlane, camera.farClipPlane,
                camera.orthographic ? 1 : 0, SystemInfo.usesReversedZBuffer ? 1 : 0));
            _linearDepth.SetTexture(CameraDepthProperty, cover, RenderTextureSubElement.Depth);
            var cmd = Commands("PLUME annotations depth");
            cmd.SetRenderTarget(_coverDepth);
            cmd.DrawProcedural(Matrix4x4.identity, _linearDepth, 0, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(cmd);
            return _coverDepth;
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
            _commands?.Release();
            CoreUtils.Destroy(_material);
            CoreUtils.Destroy(_linearDepth);
            if (_coverDepth != null)
            {
                _coverDepth.Release();
                CoreUtils.Destroy(_coverDepth);
            }

            CoreUtils.Destroy(_lineMesh);
            CoreUtils.Destroy(_discMesh);
            if (_imageTarget == null)
                return;

            _imageTarget.Release();
            CoreUtils.Destroy(_imageTarget);
        }

        private static bool Shown(VisualElement element) => element.style.display != DisplayStyle.None;

        private static void CheckColors(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors)
        {
            if (colors.Count != points.Count)
                throw new ArgumentException("One color per point.", nameof(colors));
        }

        private static float Opacity(Occlusion occlusion) => occlusion switch
        {
            Occlusion.Hidden => 0,
            Occlusion.Dimmed => DimmedOpacity,
            _ => 1
        };

        // Vertex colors are drawn as they are: in linear space, which the sRGB colors given are converted to.
        private static Color Drawn(Color color) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;

        // At the size shown, not the camera's: scaled down, a line of a pixel breaks into dots or vanishes. The
        // camera's before the element is laid out.
        private void UpdateImage(Camera camera)
        {
            var draw = _drawImage;
            _drawImage = null;
            var shown = draw != null || !_strokes.IsEmpty;
            _image.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (!shown)
                return;

            // shortcut: in points, not pixels (Unity 2022 has no scaledPixelsPerPoint), a bit soft on scaled panels.
            var layout = Element.layout.size;
            var width = layout.x >= 1 ? Mathf.RoundToInt(layout.x) : camera.pixelWidth;
            var height = layout.y >= 1 ? Mathf.RoundToInt(layout.y) : camera.pixelHeight;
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
                if (draw != null)
                    draw(_imageTarget);
                else
                    Clear(_imageTarget);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            DrawStrokes(camera);
            _image.MarkDirtyRepaint();
        }

        private void Clear(RenderTexture target)
        {
            var cmd = Commands("PLUME annotations clear");
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, Color.clear);
            Graphics.ExecuteCommandBuffer(cmd);
        }

        // One command buffer, emptied for each use: its commands are copied as it is executed.
        private CommandBuffer Commands(string name)
        {
            _commands ??= new CommandBuffer();
            _commands.Clear();
            _commands.name = name;
            return _commands;
        }

        // Built again only once they changed, then drawn over the image with the camera's matrices.
        private void DrawStrokes(Camera camera)
        {
            if (!_strokes.Equals(_built))
            {
                _lineMesh ??= new Mesh { name = "PLUME annotation lines", hideFlags = HideFlags.HideAndDontSave };
                _discMesh ??= new Mesh { name = "PLUME annotation discs", hideFlags = HideFlags.HideAndDontSave };
                _strokes.WriteTo(_lineMesh, _discMesh);
                (_strokes, _built) = (_built, _strokes);
            }

            _strokes.Clear();
            if (_built.IsEmpty)
                return;

            var projection = camera.projectionMatrix;
            var gpuProjection = GL.GetGPUProjectionMatrix(projection, true);
            _material.SetMatrix(ViewProjectionProperty, projection * camera.worldToCameraMatrix);
            _material.SetMatrix(ViewProperty, camera.worldToCameraMatrix);
            _material.SetFloat(FlipYProperty, Mathf.Sign(gpuProjection.m11 * projection.m11));
            // m11 is 1 / tan(half the vertical field of view), or 2 / the orthographic height.
            _material.SetVector(TargetProperty, new Vector4(_imageTarget.width, _imageTarget.height,
                projection.m11 * _imageTarget.height / 2, 0));
            var depth = _sceneDepth;
            _material.SetFloat(HasDepthProperty, depth != null ? 1 : 0);
            if (depth != null)
                _material.SetTexture(SceneDepthProperty, depth);

            var cmd = Commands("PLUME annotation lines and discs");
            cmd.SetRenderTarget(_imageTarget);
            if (_lineMesh.vertexCount > 0)
                cmd.DrawMesh(_lineMesh, Matrix4x4.identity, _material, 0, LinesPass);
            if (_discMesh.vertexCount > 0)
                cmd.DrawMesh(_discMesh, Matrix4x4.identity, _material, 0, DiscsPass);
            Graphics.ExecuteCommandBuffer(cmd);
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

        // Each label above its point, hidden behind the camera or outside its view, moved aside from those placed
        // before it, with a leader line to its point; dimmed when its point was behind the render's depth.
        private void PlaceLabels(Camera camera)
        {
            while (_pinned.Count < _labels.Count)
            {
                var label = new Label { pickingMode = PickingMode.Ignore }.AsWritten();
                label.AddToClassList("viewport-label");
                _labelLayer.Add(label);
                var pinned = new PinnedLabel { Element = label };
                pinned.OnDepthRead = request => OnDepthRead(pinned, request);
                label.RegisterCallback<PointerEnterEvent>(_ => _hovered = pinned);
                label.RegisterCallback<PointerLeaveEvent>(_ =>
                {
                    if (_hovered == pinned)
                        _hovered = null;
                });
                _pinned.Add(pinned);
            }

            var overlay = _labelLayer.layout.size;
            var points = _labelPoints;
            var rects = _labelRects;
            points.Clear();
            rects.Clear();
            for (var i = 0; i < _labels.Count; i++)
            {
                points.Add(camera.WorldToViewportPoint(_labels[i].Point));
                _pinned[i].Element.text = _labels[i].Text;
                _pinned[i].Details = _labels[i].Details;
                // Only those with details catch the pointer, the others let it through to the render.
                _pinned[i].Element.pickingMode = _labels[i].Details != null ? PickingMode.Position : PickingMode.Ignore;
                rects.Add(LabelRect(_pinned[i].Element, points[i], overlay));
            }

            var offsets = _labelOffsets;
            LabelOffsets(rects, offsets, _placedLabels);
            _details.style.display = DisplayStyle.None;
            for (var i = 0; i < _pinned.Count; i++)
            {
                var pinned = _pinned[i];
                var label = pinned.Element;
                var offset = i < offsets.Count ? offsets[i] : null;
                label.style.display = offset != null ? DisplayStyle.Flex : DisplayStyle.None;
                if (offset is not { } moved)
                    continue;

                var shift = overlay.x > 0 && overlay.y > 0 ? moved / overlay : Vector2.zero;
                label.style.left = Length.Percent((points[i].x + shift.x) * 100);
                label.style.top = Length.Percent((1 - points[i].y + shift.y) * 100);
                label.EnableInClassList(OccludedClass, pinned.Occluded);
                ReadDepth(pinned, points[i]);
                // Moved, in an overlay laid out.
                if (shift != Vector2.zero)
                    AddLeader(camera, _labels[i].Point, points[i].z, rects[i].Value, moved, overlay);
                if (pinned == _hovered && pinned.Details != null)
                {
                    _details.text = pinned.Details;
                    _details.style.display = DisplayStyle.Flex;
                    _details.style.left = rects[i].Value.xMin + moved.x;
                    _details.style.top = rects[i].Value.yMax + moved.y + LabelMargin;
                }
            }

            _labels.Clear();
        }

        // From the point to the nearest edge of its label moved by offset, in the overlay's points: a line at the
        // point's depth, which the camera sees as drawn on screen.
        private void AddLeader(Camera camera, Vector3 point, float depth, Rect rect, Vector2 offset, Vector2 overlay)
        {
            var moved = new Rect(rect.position + offset, rect.size);
            var from = new Vector2(rect.center.x, rect.yMax + LabelMargin);
            var to = new Vector2(Mathf.Clamp(from.x, moved.xMin, moved.xMax),
                Mathf.Clamp(from.y, moved.yMin, moved.yMax));
            var end = camera.ViewportToWorldPoint(new Vector3(to.x / overlay.x, 1 - to.y / overlay.y, depth));
            _leaderPoints[0] = point;
            _leaderPoints[1] = end;
            _leaderColors[0] = _leaderColors[1] = Drawn(LeaderColor);
            _strokes.AddLine(_leaderPoints, _leaderColors, LeaderWidth, 0, Drawn(LeaderOutline), OutlineWidth,
                Opacity(Occlusion.None), false);
        }

        // The label's rectangle in the overlay, above its point, as the viewport-label style places it; null when the
        // point is behind the camera or outside its view.
        private static Rect? LabelRect(Label label, Vector3 viewportPoint, Vector2 overlay)
        {
            if (viewportPoint.z <= 0 || viewportPoint.x < 0 || viewportPoint.x > 1 || viewportPoint.y < 0 ||
                viewportPoint.y > 1)
                return null;

            var text = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined, 0,
                VisualElement.MeasureMode.Undefined);
            // Not a number for a label made this frame, its style not resolved yet: measured empty until it is, for its
            // leader not to be placed at no point.
            if (!float.IsFinite(text.x) || !float.IsFinite(text.y))
                text = Vector2.zero;
            var size = text + new Vector2(LabelPadding.x * 2, LabelPadding.y * 2);
            var anchor = new Vector2(viewportPoint.x * overlay.x, (1 - viewportPoint.y) * overlay.y - LabelMargin);
            return new Rect(anchor.x - size.x / 2, anchor.y - size.y, size.x, size.y);
        }

        // Whether the label's point is behind the render's depth there, read a frame or so late, one read at a time.
        private void ReadDepth(PinnedLabel label, Vector3 viewportPoint)
        {
            var depth = _sceneDepth;
            if (label.Reading || depth == null)
                return;

            label.Reading = true;
            label.Depth = viewportPoint.z;
            var x = Mathf.Clamp((int)(viewportPoint.x * depth.width), 0, depth.width - 1);
            var y = Mathf.Clamp((int)(viewportPoint.y * depth.height), 0, depth.height - 1);
            AsyncGPUReadback.Request(depth, 0, x, 1, y, 1, 0, 1, TextureFormat.RFloat, label.OnDepthRead);
        }

        private void OnDepthRead(PinnedLabel label, AsyncGPUReadbackRequest request)
        {
            label.Reading = false;
            if (_disposed || request.hasError)
                return;

            // 0 before the camera rendered the depth; far away where nothing is drawn.
            var sceneDepth = request.GetData<float>()[0];
            var tolerance = Mathf.Max(MinOcclusionTolerance, OcclusionTolerance * label.Depth);
            label.Occluded = sceneDepth > 0 && sceneDepth < label.Depth - tolerance;
        }
    }

    /// <summary>
    /// The lines and discs of the annotations as the vertices <c>Hidden/PLUME/Annotation</c> reads: a quad per segment
    /// and per disc, which its vertex shader places on screen, of any camera.
    /// </summary>
    internal sealed class StrokeMesh : IEquatable<StrokeMesh>
    {
        public readonly List<Vector3> LineVertices = new();
        public readonly List<Color> LineColors = new();
        // Per line vertex: (-1 at its segment's start, 1 at its end; its side, -1 or 1; width in pixels; in metres),
        // (the segment's other end; metres along the line), outline color, (outline width in pixels; opacity behind
        // the geometry; dash period in metres, 0 for none; width in metres at the segment's other end).
        public readonly List<Vector4> LineCorners = new();
        public readonly List<Vector4> LineOthers = new();
        public readonly List<Vector4> LineOutlines = new();
        public readonly List<Vector4> LineStyles = new();

        public readonly List<Vector3> DiscVertices = new();
        public readonly List<Color> DiscColors = new();
        // Per disc vertex: (corner along its axes, in radii; radius in metres; 0), (centre; 0), outline color,
        // (outline width in pixels; opacity behind the geometry; 0; 0).
        public readonly List<Vector4> DiscCorners = new();
        public readonly List<Vector4> DiscCentres = new();
        public readonly List<Vector4> DiscOutlines = new();
        public readonly List<Vector4> DiscStyles = new();

        public bool IsEmpty => LineVertices.Count == 0 && DiscVertices.Count == 0;

        /// <summary>A segment between each two points in a row; a single point is a segment of no length, a dot.
        /// Dotted, a dash and a gap of a width each.</summary>
        public void AddLine(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float pixels, float metres,
            Color outline, float outlineWidth, float behind, bool dotted)
        {
            if (points.Count == 0)
                return;

            var dash = dotted ? 2 * Mathf.Max(metres, 0.005f) : 0;
            var along = 0f;
            for (var i = 0; i < Math.Max(points.Count - 1, 1); i++)
            {
                var j = Math.Min(i + 1, points.Count - 1);
                AddSegment(points[i], points[j], colors[i], colors[j], pixels, metres, metres, along, outline,
                    outlineWidth, behind, dash);
                along += Vector3.Distance(points[i], points[j]);
            }
        }

        /// <summary>A cone as its outline on screen: a segment from its apex, of no width, to its base's centre, as
        /// wide as the base there, round at it.</summary>
        public void AddCone(Vector3 apex, Vector3 baseCentre, float radius, Color color, float behind) =>
            AddSegment(apex, baseCentre, color, color, 0, 0, 2 * radius, 0, Color.clear, 0, behind, 0);

        private void AddSegment(Vector3 start, Vector3 end, Color startColor, Color endColor, float pixels,
            float startMetres, float endMetres, float along, Color outline, float outlineWidth, float behind,
            float dash)
        {
            var length = Vector3.Distance(start, end);
            for (var endIndex = 0; endIndex < 2; endIndex++)
            {
                var atEnd = endIndex == 1;
                var (self, other) = atEnd ? (end, start) : (start, end);
                var (metres, otherMetres) = atEnd ? (endMetres, startMetres) : (startMetres, endMetres);
                for (var side = -1; side <= 1; side += 2)
                {
                    LineVertices.Add(self);
                    LineColors.Add(atEnd ? endColor : startColor);
                    LineCorners.Add(new Vector4(atEnd ? 1 : -1, side, pixels, metres));
                    LineOthers.Add(new Vector4(other.x, other.y, other.z, atEnd ? along + length : along));
                    LineOutlines.Add(outline);
                    LineStyles.Add(new Vector4(outlineWidth, behind, dash, otherMetres));
                }
            }
        }

        /// <summary>A quad around the disc in its plane.</summary>
        public void AddDisc(Vector3 center, Vector3 normal, float radius, Color fill, Color outline,
            float outlineWidth, float behind)
        {
            var rotation = Quaternion.LookRotation(normal.sqrMagnitude > 0 ? normal : Vector3.forward);
            var style = new Vector4(outlineWidth, behind, 0, 0);
            foreach (var corner in DiscQuad)
            {
                DiscVertices.Add(center + rotation * new Vector3(corner.x, corner.y, 0) * radius);
                DiscColors.Add(fill);
                DiscCorners.Add(new Vector4(corner.x, corner.y, radius, 0));
                DiscCentres.Add(new Vector4(center.x, center.y, center.z, 0));
                DiscOutlines.Add(outline);
                DiscStyles.Add(style);
            }
        }

        public void Clear()
        {
            LineVertices.Clear();
            LineColors.Clear();
            LineCorners.Clear();
            LineOthers.Clear();
            LineOutlines.Clear();
            LineStyles.Clear();
            DiscVertices.Clear();
            DiscColors.Clear();
            DiscCorners.Clear();
            DiscCentres.Clear();
            DiscOutlines.Clear();
            DiscStyles.Clear();
        }

        private static readonly Vector2[] DiscQuad = { new(-1, -1), new(1, -1), new(-1, 1), new(1, 1) };

        // The triangles of the quads, reused for every mesh written.
        private static readonly List<int> Triangles = new();

        /// <summary>Replaces what the meshes hold: two triangles per quad.</summary>
        public void WriteTo(Mesh lines, Mesh discs)
        {
            Write(lines, LineVertices, LineColors, LineCorners, LineOthers, LineOutlines, LineStyles);
            Write(discs, DiscVertices, DiscColors, DiscCorners, DiscCentres, DiscOutlines, DiscStyles);
        }

        private static void Write(Mesh mesh, List<Vector3> vertices, List<Color> colors, List<Vector4> uv0,
            List<Vector4> uv1, List<Vector4> uv2, List<Vector4> uv3)
        {
            mesh.Clear();
            mesh.indexFormat = vertices.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetUVs(2, uv2);
            mesh.SetUVs(3, uv3);
            Triangles.Clear();
            for (var quad = 0; quad < vertices.Count / 4; quad++)
            {
                var v = quad * 4;
                // The corners in the order added: start or bottom first, then the side.
                Triangles.Add(v);
                Triangles.Add(v + 1);
                Triangles.Add(v + 2);
                Triangles.Add(v + 1);
                Triangles.Add(v + 3);
                Triangles.Add(v + 2);
            }

            mesh.SetTriangles(Triangles, 0);
        }

        // Compared every frame: indexed, as SequenceEqual allocates its enumerators.
        public bool Equals(StrokeMesh other) =>
            other != null && Same(LineVertices, other.LineVertices) && Same(LineColors, other.LineColors) &&
            Same(LineCorners, other.LineCorners) && Same(LineOthers, other.LineOthers) &&
            Same(LineOutlines, other.LineOutlines) && Same(LineStyles, other.LineStyles) &&
            Same(DiscVertices, other.DiscVertices) && Same(DiscColors, other.DiscColors) &&
            Same(DiscCorners, other.DiscCorners) && Same(DiscCentres, other.DiscCentres) &&
            Same(DiscOutlines, other.DiscOutlines) && Same(DiscStyles, other.DiscStyles);

        private static bool Same<T>(List<T> a, List<T> b) where T : IEquatable<T>
        {
            if (a.Count != b.Count)
                return false;

            for (var i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                    return false;
            }

            return true;
        }

        public override bool Equals(object obj) => Equals(obj as StrokeMesh);

        public override int GetHashCode() => LineVertices.Count ^ DiscVertices.Count << 16;
    }
}
