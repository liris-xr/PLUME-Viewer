using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Trajectory
{
    /// <summary>Display settings of a trajectory in one viewport, saved with the layout.</summary>
    [Serializable]
    public sealed class TrajectoryDisplaySettings
    {
        /// <summary>In meters.</summary>
        public float lineWidth = 0.02f;

        public bool showMarkers = true;
        public bool showRotations = true;
    }

    /// <summary>
    /// A trajectory shown in one viewport, over its render: lines drawn for the viewport's camera only, facing it, in
    /// the colors of their time; and the labels of its markers in the viewport's overlay, at their points, dimmed behind
    /// the render's geometry and left out where they overlap. Nothing is added to the scene, which the other viewports'
    /// cameras render too.
    /// </summary>
    public sealed class TrajectoryViewInstance : IViewportViewInstance
    {
        private const float RotationAxesLength = 0.1f;

        // In meters.
        private const float MinLineWidth = 0.001f;
        private const float MaxLineWidth = 1;

        // Teleportations are wider, half transparent and dotted.
        private const float TeleportationWidthFactor = 1.4f;
        private const float TeleportationAlpha = 0.5f;

        private static readonly Color StartColor = Color.blue;
        private static readonly Color EndColor = Color.red;

        private readonly TrajectoryAnalysisModuleResult _result;
        private readonly ViewportSlots _slots;
        private readonly TrajectoryDisplaySettings _settings;
        private readonly Material _lineMaterial = Resources.Load<Material>("Materials/TrajectoryLine");
        private readonly Material _dottedLineMaterial = Resources.Load<Material>("Materials/TrajectoryDottedLine");

        // In world space, rebuilt to face the camera whenever it or the settings change.
        private readonly Mesh _lines = new() { name = "PLUME trajectory lines", hideFlags = HideFlags.HideAndDontSave };

        private readonly Mesh _teleportations = new()
            { name = "PLUME trajectory teleportations", hideFlags = HideFlags.HideAndDontSave };

        private readonly Texture2D _legendGradient;

        // Labels behind the render's depth by more than this share of their distance, or a few centimetres, are
        // dimmed: their own line may be drawn in the depth.
        private const float OcclusionTolerance = 0.02f;
        private const float MinOcclusionTolerance = 0.05f;
        private const string OccludedClass = "viewport-label--occluded";

        // The viewport-label style's, in points.
        private static readonly Vector2 LabelPadding = new(4, 1);
        private const float LabelMargin = 4;

        // A marker's label, and whether its point was last seen behind the render's depth.
        private sealed class MarkerLabel
        {
            public TrajectorySegmentPoint Point;
            public Label Label;
            public bool Occluded;
            public bool Reading;
        }

        // The labels of the markers, added as the result fills, in the order kept where they overlap.
        private readonly List<MarkerLabel> _markers = new();

        // The render's depth, read a frame late under each label shown.
        private readonly PreviewBuffer _depth = new();
        private bool _disposed;

        private int _settingsVersion;
        private (Matrix4x4 CameraToWorld, Matrix4x4 Projection, int SettingsVersion, int ResultVersion)? _builtFor;

        /// <param name="savedState">The <see cref="SaveState"/> of a layout, or null for the default settings.
        /// </param>
        public TrajectoryViewInstance(TrajectoryAnalysisModuleResult result, ViewportSlots slots, string savedState)
        {
            _result = result;
            _slots = slots;
            _settings = string.IsNullOrEmpty(savedState)
                ? new TrajectoryDisplaySettings()
                : JsonUtility.FromJson<TrajectoryDisplaySettings>(savedState);

            _legendGradient = new Texture2D(256, 1, TextureFormat.RGBA32, false)
                { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            _legendGradient.SetPixels(Enumerable.Range(0, 256)
                .Select(i => Color.Lerp(StartColor, EndColor, i / 255f)).ToArray());
            _legendGradient.Apply();
            var parameters = result.GenerationParameters;
            slots.Legend = new LegendSpec("Time", _legendGradient, parameters.StartTime / 1e9f,
                parameters.EndTime / 1e9f, "s");
            slots.Settings = CreateSettings();
            slots.ToolbarControl = LineWidthControl();
        }

        public string SaveState() => JsonUtility.ToJson(_settings);

        public void Update(in ViewportFrame frame)
        {
            var camera = frame.Camera;
            foreach (var marker in _markers)
                marker.Label.style.display = DisplayStyle.None;

            if (camera == null)
                return;

            // At most once a frame while the result fills.
            var builtFor = (camera.cameraToWorldMatrix, camera.projectionMatrix, _settingsVersion, _result.Version);
            if (!_builtFor.Equals(builtFor))
            {
                if (_builtFor?.ResultVersion != _result.Version)
                    AddMarkerLabels();
                BuildMeshes(camera);
                _builtFor = builtFor;
            }

            Draw(_lines, _lineMaterial, camera);
            Draw(_teleportations, _dottedLineMaterial, camera);

            _depth.Track(_settings.showMarkers && _markers.Count > 0 ? camera : null);
            if (_settings.showMarkers)
                PlaceMarkers(camera);
        }

        public void Dispose()
        {
            _disposed = true;
            _depth.Dispose();
            CoreUtils.Destroy(_lines);
            CoreUtils.Destroy(_teleportations);
            CoreUtils.Destroy(_legendGradient);
        }

        // For this frame and this camera only.
        private static void Draw(Mesh mesh, Material material, Camera camera)
        {
            if (mesh.vertexCount == 0)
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

        // The labels of the markers the result got since, in the overlay.
        private void AddMarkerLabels()
        {
            var labelled = _markers.Select(marker => marker.Point).ToHashSet();
            var markers = _markers.ToList();
            foreach (var point in _result.Segments.SelectMany(segment => segment))
            {
                if (point.Marker == null || labelled.Contains(point))
                    continue;

                var label = new Label(point.Marker.Label) { pickingMode = PickingMode.Ignore };
                label.AddToClassList("viewport-label");
                label.style.display = DisplayStyle.None;
                _slots.Overlay.Add(label);
                markers.Add(new MarkerLabel { Point = point, Label = label });
            }

            _markers.Clear();
            _markers.AddRange(ByLabelPriority(markers.OrderBy(marker => marker.Point.Time).ToList()));
        }

        // Each label above its point, hidden behind the camera, outside its view, or where it overlaps a label kept
        // before it; dimmed when its point was behind the render's depth.
        private void PlaceMarkers(Camera camera)
        {
            var overlay = _slots.Overlay.layout.size;
            var points = _markers.Select(marker => camera.WorldToViewportPoint(marker.Point.Position)).ToList();
            var rects = _markers.Select((marker, i) => LabelRect(marker.Label, points[i], overlay)).ToList();
            var shown = Declutter(rects);

            for (var i = 0; i < _markers.Count; i++)
            {
                if (!shown[i])
                    continue;

                var marker = _markers[i];
                marker.Label.style.display = DisplayStyle.Flex;
                marker.Label.style.left = Length.Percent(points[i].x * 100);
                marker.Label.style.top = Length.Percent((1 - points[i].y) * 100);
                marker.Label.EnableInClassList(OccludedClass, marker.Occluded);
                ReadDepth(marker, points[i]);
            }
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

        // Whether the marker's point is behind the render's depth there, read a frame or so late, one read at a time.
        private void ReadDepth(MarkerLabel marker, Vector3 viewportPoint)
        {
            var depth = _depth.Texture;
            if (marker.Reading || depth == null)
                return;

            marker.Reading = true;
            var x = Mathf.Clamp((int)(viewportPoint.x * depth.width), 0, depth.width - 1);
            var y = Mathf.Clamp((int)(viewportPoint.y * depth.height), 0, depth.height - 1);
            AsyncGPUReadback.Request(depth, 0, x, 1, y, 1, 0, 1, TextureFormat.RFloat, request =>
            {
                marker.Reading = false;
                if (_disposed || request.hasError)
                    return;

                // 0 before the camera rendered the depth; far away where nothing is drawn.
                var sceneDepth = request.GetData<float>()[0];
                var tolerance = Mathf.Max(MinOcclusionTolerance, OcclusionTolerance * viewportPoint.z);
                marker.Occluded = sceneDepth > 0 && sceneDepth < viewportPoint.z - tolerance;
            });
        }

        /// <summary>The labels in the order kept where they overlap: the first and last, then the others in order.
        /// </summary>
        internal static IEnumerable<T> ByLabelPriority<T>(IReadOnlyList<T> inTimeOrder)
        {
            if (inTimeOrder.Count == 0)
                yield break;

            yield return inTimeOrder[0];
            if (inTimeOrder.Count > 1)
                yield return inTimeOrder[^1];
            for (var i = 1; i < inTimeOrder.Count - 1; i++)
                yield return inTimeOrder[i];
        }

        /// <summary>Which labels are shown, in the order kept: those not shown (null) and those overlapping a label
        /// kept before them are not.</summary>
        internal static bool[] Declutter(IReadOnlyList<Rect?> rects)
        {
            var shown = new bool[rects.Count];
            var kept = new List<Rect>();
            for (var i = 0; i < rects.Count; i++)
            {
                if (rects[i] is not { } rect || kept.Any(other => other.Overlaps(rect)))
                    continue;

                kept.Add(rect);
                shown[i] = true;
            }

            return shown;
        }

        private void BuildMeshes(Camera camera)
        {
            var parameters = _result.GenerationParameters;
            var eye = new RibbonEye(camera.transform.position, camera.transform.forward, camera.transform.up,
                camera.orthographic);
            var lines = new RibbonMesh();
            var teleportations = new RibbonMesh();
            var width = _settings.lineWidth;

            for (var i = 0; i < _result.Segments.Count; i++)
            {
                var segment = _result.Segments[i];
                if (segment.Count == 0)
                    continue;

                lines.Add(segment.Select(point => point.Position).ToList(),
                    segment.Select(point => ColorAt(point.Time)).ToList(), width, eye);

                if (parameters.TeleportationSegments && i < _result.Segments.Count - 1 &&
                    _result.Segments[i + 1].Count > 0)
                {
                    var from = segment[^1];
                    var to = _result.Segments[i + 1][0];
                    teleportations.Add(new[] { from.Position, to.Position },
                        new[] { Transparent(ColorAt(from.Time)), Transparent(ColorAt(to.Time)) },
                        width * TeleportationWidthFactor, eye);
                }

                if (!parameters.IncludeRotations || !_settings.showRotations)
                    continue;

                foreach (var point in segment.Where(point => point.Rotation.HasValue))
                {
                    var rotation = point.Rotation.Value;
                    AddAxis(lines, point.Position, rotation * Vector3.right, Color.red, width, eye);
                    AddAxis(lines, point.Position, rotation * Vector3.up, Color.green, width, eye);
                    AddAxis(lines, point.Position, rotation * Vector3.forward, Color.blue, width, eye);
                }
            }

            lines.WriteTo(_lines);
            teleportations.WriteTo(_teleportations);
        }

        private static void AddAxis(RibbonMesh mesh, Vector3 origin, Vector3 direction, Color color, float width,
            RibbonEye eye) =>
            mesh.Add(new[] { origin, origin + direction * RotationAxesLength }, new[] { color, color }, width, eye);

        private static Color Transparent(Color color) => new(color.r, color.g, color.b, TeleportationAlpha);

        private Color ColorAt(ulong time)
        {
            var parameters = _result.GenerationParameters;
            var duration = parameters.EndTime - Math.Min(parameters.StartTime, parameters.EndTime);
            return Color.Lerp(StartColor, EndColor,
                duration == 0 ? 0 : (time - Math.Min(parameters.StartTime, time)) / (float)duration);
        }

        private VisualElement CreateSettings()
        {
            var fields = new VisualElement();

            void Add<T>(BaseField<T> field, T value, Action<T> set, string tooltip = null)
            {
                field.SetValueWithoutNotify(value);
                field.tooltip = tooltip;
                field.RegisterValueChangedCallback(evt =>
                {
                    set(evt.newValue);
                    SettingsChanged();
                });
                fields.Add(field);
            }

            Add(new Toggle("Markers:"), _settings.showMarkers, v => _settings.showMarkers = v,
                "The labels of the markers, at the points of the trajectory at their time.");
            if (_result.GenerationParameters.IncludeRotations)
                Add(new Toggle("Rotations:"), _settings.showRotations, v => _settings.showRotations = v,
                    "The axes of the object's rotation at each point: X red, Y green, Z blue.");
            return fields;
        }

        // The setting changed most while looking at a trajectory, to see it from afar or its detail up close.
        private ToolbarControlSpec LineWidthControl() =>
            ToolbarControlSpec.Numeric("Line width",MinLineWidth, MaxLineWidth, "m", _settings.lineWidth, width =>
            {
                _settings.lineWidth = width;
                _slots.ToolbarControl = LineWidthControl();
                SettingsChanged();
            });

        private void SettingsChanged()
        {
            _settingsVersion++;
            _slots.NotifyStateChanged();
        }
    }

    /// <summary>Where a ribbon is seen from, which it faces.</summary>
    public readonly struct RibbonEye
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
    public sealed class RibbonMesh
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
