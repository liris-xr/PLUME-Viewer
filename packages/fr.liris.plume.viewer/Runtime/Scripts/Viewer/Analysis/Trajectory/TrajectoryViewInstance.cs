using System;
using System.Collections.Generic;
using System.Linq;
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
    /// the colors of their time; and the labels of its markers in the viewport's overlay, at their points. Nothing is
    /// added to the scene, which the other viewports' cameras render too.
    /// </summary>
    public sealed class TrajectoryViewInstance : IViewportViewInstance
    {
        private const float RotationAxesLength = 0.1f;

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

        // The label of each point with a marker, added as the result fills.
        private readonly Dictionary<TrajectorySegmentPoint, Label> _markers = new();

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
        }

        public string SaveState() => JsonUtility.ToJson(_settings);

        public void Update(in ViewportFrame frame)
        {
            var camera = frame.Camera;
            foreach (var label in _markers.Values)
                label.style.display = DisplayStyle.None;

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

            if (_settings.showMarkers)
                PlaceMarkers(camera);
        }

        public void Dispose()
        {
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
            foreach (var point in _result.Segments.SelectMany(segment => segment))
            {
                if (point.Marker == null || _markers.ContainsKey(point))
                    continue;

                var label = new Label(point.Marker.Label) { pickingMode = PickingMode.Ignore };
                label.AddToClassList("viewport-label");
                label.style.display = DisplayStyle.None;
                _slots.Overlay.Add(label);
                _markers.Add(point, label);
            }
        }

        // Each label above its point, hidden behind the camera or outside its view.
        private void PlaceMarkers(Camera camera)
        {
            foreach (var (marked, label) in _markers)
            {
                var point = camera.WorldToViewportPoint(marked.Position);
                if (point.z <= 0 || point.x < 0 || point.x > 1 || point.y < 0 || point.y > 1)
                    continue;

                label.style.display = DisplayStyle.Flex;
                label.style.left = Length.Percent(point.x * 100);
                label.style.top = Length.Percent((1 - point.y) * 100);
            }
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
                    _settingsVersion++;
                    _slots.NotifyStateChanged();
                });
                fields.Add(field);
            }

            Add(new FloatField("Line width (m):"), _settings.lineWidth, v => _settings.lineWidth = Mathf.Max(0.001f, v));
            Add(new Toggle("Markers:"), _settings.showMarkers, v => _settings.showMarkers = v,
                "The labels of the markers, at the points of the trajectory at their time.");
            if (_result.GenerationParameters.IncludeRotations)
                Add(new Toggle("Rotations:"), _settings.showRotations, v => _settings.showRotations = v,
                    "The axes of the object's rotation at each point: X red, Y green, Z blue.");
            return fields;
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
