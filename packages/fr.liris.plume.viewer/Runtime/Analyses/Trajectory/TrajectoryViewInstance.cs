using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Trajectory
{
    /// <summary>Display settings of a trajectory in one viewport, saved with the layout: its color map colors its
    /// time, from the start to the end.</summary>
    [Serializable]
    public sealed class TrajectoryDisplaySettings : ColorScaleSettings
    {
        /// <summary>In meters.</summary>
        public float lineWidth = 0.02f;

        public bool showMarkers = true;
        public bool showRotations = true;

        // Blue at the start, red at the end, as the trajectories were before they had a color map.
        protected override Colormap DefaultColormap => Colormap.Turbo;
    }

    /// <summary>
    /// A trajectory shown in one viewport, as annotations of its render: its lines, in the colors of their time on its
    /// color scale, and the labels of its markers at their points. Nothing is added to the scene, which the other
    /// viewports' cameras render too.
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

        private readonly TrajectoryAnalysisModuleResult _result;
        private readonly ViewportSlots _slots;
        private readonly ColorScale<TrajectoryDisplaySettings> _scale;
        private readonly TrajectoryDisplaySettings _settings;

        // What is drawn, again once the result or the settings changed: the lines, and the points of the markers in
        // time order.
        private readonly List<(Vector3[] Points, Color[] Colors, float Width, bool Dotted)> _lines = new();
        private readonly List<TrajectorySegmentPoint> _markers = new();

        private int _settingsVersion;
        private (int SettingsVersion, int ResultVersion)? _builtFor;

        /// <param name="savedState">The <see cref="SaveState"/> of a layout, or null for the settings last used.
        /// </param>
        public TrajectoryViewInstance(TrajectoryAnalysisModuleResult result, ViewportSlots slots, string savedState)
        {
            _result = result;
            _slots = slots;
            _scale = new ColorScale<TrajectoryDisplaySettings>(slots, savedState, "TrajectoryDisplay",
                () => _settingsVersion++);
            _settings = _scale.Settings;
            slots.Settings = CreateSettings();
            slots.ToolbarControl = LineWidthControl();
        }

        public string SaveState() => _scale.SaveState();

        public void Update(in ViewportFrame frame)
        {
            _slots.Legend = _scale.Legend("Time", (float)_result.TimeRange.Start, (float)_result.TimeRange.End, "s");

            // At most once a frame while the result fills.
            var builtFor = (_settingsVersion, _result.Version);
            if (!_builtFor.Equals(builtFor))
            {
                Build();
                _builtFor = builtFor;
            }

            var annotations = _slots.Annotations;
            foreach (var (points, colors, width, dotted) in _lines)
                annotations.AddLine(points, colors, width, dotted);
            if (_settings.showMarkers)
            {
                foreach (var point in _markers)
                    annotations.AddLabel(point.Position, point.Marker.Label);
            }
        }

        public void Dispose()
        {
        }

        // Each segment, the teleportation to the next and its rotation axes; then the markers.
        private void Build()
        {
            var parameters = _result.GenerationParameters;
            var width = _settings.lineWidth;
            _lines.Clear();

            for (var i = 0; i < _result.Segments.Count; i++)
            {
                var segment = _result.Segments[i];
                if (segment.Count == 0)
                    continue;

                _lines.Add((segment.Select(point => point.Position).ToArray(),
                    segment.Select(point => ColorAt(point.Time)).ToArray(), width, false));

                if (parameters.TeleportSegments && i < _result.Segments.Count - 1 &&
                    _result.Segments[i + 1].Count > 0)
                {
                    var from = segment[^1];
                    var to = _result.Segments[i + 1][0];
                    _lines.Add((new[] { from.Position, to.Position },
                        new[] { Faded(ColorAt(from.Time)), Faded(ColorAt(to.Time)) },
                        width * TeleportationWidthFactor, true));
                }

                if (!parameters.IncludeRotations || !_settings.showRotations)
                    continue;

                foreach (var point in segment.Where(point => point.Rotation.HasValue))
                {
                    var rotation = point.Rotation.Value;
                    AddAxis(point.Position, rotation * Vector3.right, Color.red, width);
                    AddAxis(point.Position, rotation * Vector3.up, Color.green, width);
                    AddAxis(point.Position, rotation * Vector3.forward, Color.blue, width);
                }
            }

            _markers.Clear();
            _markers.AddRange(_result.Segments.SelectMany(segment => segment).Where(point => point.Marker != null)
                .OrderBy(point => point.Time));
        }

        private void AddAxis(Vector3 origin, Vector3 direction, Color color, float width)
        {
            color.a = _settings.opacity;
            _lines.Add((new[] { origin, origin + direction * RotationAxesLength }, new[] { color, color }, width,
                false));
        }

        private static Color Faded(Color color)
        {
            color.a *= TeleportationAlpha;
            return color;
        }

        /// <summary>The color of <paramref name="time"/> on the trajectory's color scale, as its legend shows it: the
        /// first of its color map at the start, the last at the end, at its opacity.</summary>
        public Color ColorAt(double time)
        {
            var range = _result.TimeRange;
            var elapsed = Math.Max(time, range.Start) - range.Start;
            return _scale.ColorAt(range.Duration == 0 ? 0 : (float)(elapsed / range.Duration));
        }

        // The colors, then what is drawn, applied as they change and remembered for the next trajectories.
        private VisualElement CreateSettings()
        {
            var fields = new VisualElement();
            _scale.AddColormap(fields);
            _scale.AddOpacity(fields, "Blends the trajectory over the render.");
            _scale.Add(fields, new Toggle("Markers:"), _settings.showMarkers, v => _settings.showMarkers = v,
                "The labels of the markers, at the points of the trajectory at their time.");
            if (_result.GenerationParameters.IncludeRotations)
                _scale.Add(fields, new Toggle("Rotations:"), _settings.showRotations, v => _settings.showRotations = v,
                    "The axes of the object's rotation at each point: X red, Y green, Z blue.");
            return fields;
        }

        // The setting changed most while looking at a trajectory, to see it from afar or its detail up close.
        private ToolbarControlSpec LineWidthControl() =>
            ToolbarControlSpec.Numeric("Line width",MinLineWidth, MaxLineWidth, "m", _settings.lineWidth, width =>
            {
                _settings.lineWidth = width;
                _slots.ToolbarControl = LineWidthControl();
                _scale.SettingsChanged();
            });
    }
}
