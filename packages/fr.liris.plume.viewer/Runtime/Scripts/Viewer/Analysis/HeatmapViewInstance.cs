using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// A heatmap shown in one viewport, with display settings of its own: what the viewport's camera sees, drawn
    /// again (see <see cref="ViewportRedraw"/>) in the colors of the values of its source (see
    /// <see cref="HeatmapDrawing"/>), the objects without at the value 0, and the no surface style behind them. Without
    /// post-processing: the colors are the color map's, lit from the camera. Covers the render at full opacity, mixed
    /// with it otherwise (see <see cref="LayerComposite"/>).
    /// </summary>
    public sealed class HeatmapViewInstance : IViewportViewInstance
    {
        /// <summary>Draws the values of a heatmap, see <c>MeshHeatmap.cginc</c>.</summary>
        public static Shader Shader => Resources.Load<Shader>("Shaders/MeshHeatmap");

        private static readonly int EyeProperty = Shader.PropertyToID("_PlumeEye");
        private static readonly int MappingProperty = Shader.PropertyToID("_PlumeHeatmapMapping");
        private static readonly int OpacityProperty = Shader.PropertyToID("_PlumeHeatmapOpacity");
        private static readonly int ColormapProperty = Shader.PropertyToID("_PlumeHeatmapColormap");

        // Passes of Hidden/PLUME/MeshHeatmap.
        private const int ValuesPass = 0;
        private const int NoSurfacePass = 1;

        private static readonly List<string> RangeChoices = new() { "Auto", "Manual" };

        // The auto range of each heatmap shown with a link, by view (see HeatmapDisplaySettings.link).
        private static readonly Dictionary<HeatmapViewInstance, (string Link, Vector2 Range)> LinkedRanges = new();

        private readonly SpatialValues _source;
        private readonly AnalysisResult _result;
        private readonly HeatmapDrawing _drawing;
        private readonly ViewportSlots _slots;
        private readonly ColorScale<HeatmapDisplaySettings> _scale;
        private readonly HeatmapDisplaySettings _settings;
        private readonly ViewportRedraw _redraw = new();

        // Draws the objects whose values are whole, by the value of each draw.
        private readonly Material _objectValues = new(Shader) { hideFlags = HideFlags.HideAndDontSave };
        private RenderTexture _target;

        // The mapping last drawn, which Manual starts from.
        private HeatmapMapping _mapping;

        // Fields whose label, value or state follow other settings.
        private FloatField _minField;
        private FloatField _maxField;
        private VisualElement _percentiles;

        /// <param name="savedState">The <see cref="SaveState"/> of a layout, or null for the settings last used.
        /// </param>
        /// <param name="kind">The kind of heatmap whose settings last used it starts from, e.g. the type of the result
        /// holding the values; the values' type by default.</param>
        /// <param name="result">The result holding the values, telling why they are empty; null for none.</param>
        public HeatmapViewInstance(SpatialValues source, ViewportSlots slots, string savedState, string kind = null,
            AnalysisResult result = null)
        {
            _source = source;
            _result = result;
            _drawing = new HeatmapDrawing(source);
            _slots = slots;
            // The settings last used are remembered for each kind of heatmap.
            _scale = new ColorScale<HeatmapDisplaySettings>(slots, savedState,
                "HeatmapDisplay." + (kind ?? source.GetType().Name), RefreshSettings);
            _settings = _scale.Settings;

            slots.Settings = CreateSettings();
            // Only the render shows outlines, which would hide the heatmap's colors.
            slots.HidesOutline = true;
        }

        // The values' unit shown, and what turns the source's into it.
        private (string Unit, float Factor) ShownUnit => _settings.relative && _source.Total.Value > 0
            ? ("%", 100 / _source.Total.Value)
            : (_source.Unit, 1);

        public string SaveState() => _scale.SaveState();

        public void Update(in ViewportFrame frame)
        {
            var camera = frame.Camera;
            var replay = frame.Replay;
            var sorted = _source.SortedValues;
            Vector2? range = sorted == null ? null
                : sorted.Count == 0 ? Vector2.zero
                : new Vector2(sorted[0], sorted[sorted.Count - 1]);
            _slots.Message = range == Vector2.zero && _result?.Progress == null
                ? (NoHeatMessage(_result), HelpBoxMessageType.Warning)
                : null;
            var shown = camera != null && ReplayObjects.IsAvailable && range != null;
            if (!shown)
            {
                LinkedRanges.Remove(this);
                _slots.Layer = null;
                _slots.CoversRender = false;
                _slots.Legend = null;
                return;
            }

            var percentiles = _settings.percentileRange && !_settings.manualRange
                ? HeatmapMapping.Percentiles(sorted, _settings.lowPercentile, _settings.highPercentile)
                : null;
            var autoRange = Linked(HeatmapMapping.AutoRange(_settings, range.Value, percentiles));
            _mapping = HeatmapMapping.Of(_settings, autoRange, range.Value.y);
            _slots.Opacity = _settings.opacity;
            _slots.CoversRender = !_mapping.Transparent;
            // None until the auto range has values, rather than an empty one.
            _slots.Legend = _settings.manualRange || autoRange != Vector2.zero ? Legend() : null;

            var target = Target(camera.pixelWidth, camera.pixelHeight);
            // While the result fills, only the values and the range change: the draws are executed again, unrecorded.
            var imageVersion = HashCode.Combine(_mapping.ShaderParameters, _settings.opacity, _settings.colormap,
                _source.Version);
            // The objects the generation hid are known once it ends.
            _redraw.Draw(target, camera, frame.ReplayVersion,
                HashCode.Combine(_drawing.Version, _source.Hidden.Count),
                (cmd, drawn) => Record(cmd, target, camera, replay, drawn), cmd => SetParameters(cmd, camera),
                imageVersion);
            _slots.Layer = target;
        }

        // The union of the auto ranges of the heatmaps shown with the same link as this one, its own included; its own
        // without a link.
        private Vector2 Linked(Vector2 autoRange)
        {
            if (string.IsNullOrEmpty(_settings.link))
            {
                LinkedRanges.Remove(this);
                return autoRange;
            }

            LinkedRanges[this] = (_settings.link, autoRange);
            foreach (var (link, range) in LinkedRanges.Values)
            {
                if (link == _settings.link)
                    autoRange = new Vector2(Mathf.Min(autoRange.x, range.x), Mathf.Max(autoRange.y, range.y));
            }

            return autoRange;
        }

        /// <summary>Why a heatmap has no heat, as its result's warnings tell.</summary>
        internal static string NoHeatMessage(AnalysisResult result) =>
            result?.Warnings.Count > 0 ? result.WarningsText : "No receiver got any heat.";

        public void Dispose()
        {
            LinkedRanges.Remove(this);
            _redraw.Dispose();
            _drawing.Dispose();
            CoreUtils.Destroy(_objectValues);
            if (_target == null)
                return;

            _target.Release();
            CoreUtils.Destroy(_target);
            _target = null;
        }

        // The colors of this viewport, read by the draws.
        private void SetParameters(CommandBuffer cmd, Camera camera)
        {
            // Of its view, not its transform: an XR eye's view is off the camera's (see MainCamera.Eye). Its backward
            // direction, and its position with w = 1.
            var cameraToWorld = camera.cameraToWorldMatrix;
            var eye = camera.orthographic ? cameraToWorld.GetColumn(2) : cameraToWorld.GetColumn(3);
            cmd.SetGlobalVector(EyeProperty, eye);
            cmd.SetGlobalVector(MappingProperty, _mapping.ShaderParameters);
            cmd.SetGlobalFloat(OpacityProperty, _settings.opacity);
            cmd.SetGlobalTexture(ColormapProperty, _settings.ColormapTexture);
        }

        // The objects of the replay with their values, but those the generation hid, e.g. a vignette in front of the
        // camera that would cover the view, then the no surface style behind them.
        private void Record(CommandBuffer cmd, RenderTexture target, Camera camera, PlayerContext replay,
            IReadOnlyList<Component> drawn)
        {
            if (VisibilityBuffer.HiddenOf(replay, _source.Hidden) is { } hidden)
                drawn = drawn.Where(component => !hidden(component)).ToList();

            // The value of each draw is the object's, as MeshHeatmap.cginc reads it.
            ObjectIdRenderer.Record(cmd, target, camera.worldToCameraMatrix, camera.projectionMatrix, drawn,
                i => new Vector4(_drawing.ValueOf(replay, drawn[i]), 0, 0, 0), _objectValues, ValuesPass,
                materialOf: (component, subMesh) => _drawing.MaterialOf(replay, component, subMesh));

            // Where no surface was drawn, the depth the clear left.
            cmd.SetRenderTarget(target);
            cmd.DrawProcedural(Matrix4x4.identity, _objectValues, NoSurfacePass, MeshTopology.Triangles, 3);
        }

        // The target shown, of that size, with a depth buffer and no multisampling.
        private RenderTexture Target(int width, int height)
        {
            if (_target != null && _target.width == width && _target.height == height)
                return _target;

            if (_target != null)
            {
                _target.Release();
                CoreUtils.Destroy(_target);
            }

            _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
                { hideFlags = HideFlags.HideAndDontSave };
            return _target;
        }

        // The mapping as drawn, in the unit shown, its scale named when it is not linear.
        private LegendSpec Legend()
        {
            var (unit, factor) = ShownUnit;
            var title = _settings.scale == HeatmapScale.Linear
                ? _source.ValueName
                : $"{_source.ValueName} ({ScaleName(_settings.scale)})";
            return _scale.Legend(title, _mapping.Min * factor, _mapping.Max * factor, unit, _mapping.Ticks(factor),
                _mapping.ClipsAbove);
        }

        private static string ScaleName(HeatmapScale scale) => scale == HeatmapScale.SquareRoot ? "sqrt" : "log";

        // The main settings, then the others under Advanced, applied as they change and remembered for the next
        // heatmaps of this kind.
        private VisualElement CreateSettings()
        {
            var fields = new VisualElement();

            _scale.AddColormap(fields);
            _scale.Add(fields, new DropdownField("Range:", RangeChoices, 0),
                RangeChoices[_settings.manualRange ? 1 : 0], v =>
                {
                    // From the range shown, else from 0 to 1, rather than one unrelated to the values.
                    if (!_settings.manualRange && v == RangeChoices[1])
                        (_settings.min, _settings.max) = _mapping.Max > _mapping.Min
                            ? (_mapping.Min, _mapping.Max)
                            : (0, 1);
                    _settings.manualRange = v == RangeChoices[1];
                }, "Auto: over the values, 0 included, centred on 0 for a diverging color map. Manual: values " +
                   "above Max get its color.");
            _minField = new FloatField();
            _maxField = new FloatField();
            _scale.Add(fields, _minField, 0, v => _settings.min = v / ShownUnit.Factor);
            _scale.Add(fields, _maxField, 0, v => _settings.max = v / ShownUnit.Factor);
            // Rounded again once typed in, when the focus has left.
            foreach (var field in new[] { _minField, _maxField })
                field.RegisterCallback<FocusOutEvent>(_ => field.schedule.Execute(RefreshSettings));
            _scale.AddOpacity(fields, "Blends the heatmap over the render.");

            var advanced = new Foldout { text = "Advanced", value = false };
            fields.Add(advanced);
            _scale.Add(advanced, new EnumField("Scale:", HeatmapScale.Linear), _settings.scale,
                v => _settings.scale = (HeatmapScale)v,
                "Log and Square root spread the low values over more colors, to tell them apart.");
            _scale.Add(advanced, new Toggle("Percentiles:"), _settings.percentileRange,
                v => _settings.percentileRange = v,
                "Auto range between two percentiles of the values other than 0, rather than over all of them.");
            _percentiles = new VisualElement();
            advanced.Add(_percentiles);
            _scale.Add(_percentiles, new FloatField("Low (%):"), _settings.lowPercentile,
                v => _settings.lowPercentile = Mathf.Clamp(v, 0, 100));
            _scale.Add(_percentiles, new FloatField("High (%):"), _settings.highPercentile,
                v => _settings.highPercentile = Mathf.Clamp(v, 0, 100));
            _scale.Add(advanced, new EnumField("Below min:", HeatmapBelowMin.ColormapMinimum), _settings.belowMin,
                v => _settings.belowMin = (HeatmapBelowMin)v,
                "Transparent: values at or below Min, and what is not a receiver, show the render under the heatmap.");
            _scale.Add(advanced, new TextField("Link:"), _settings.link, v => _settings.link = v,
                "Heatmaps with the same link share one auto range, the union of their values', to compare them in " +
                "the same colors, e.g. two participants. Empty: not linked.");
            var total = _source.Total;
            if (total.Value > 0)
            {
                var valuesChoices = new List<string> { $"Absolute ({_source.Unit})", "Relative (%)" };
                _scale.Add(advanced, new DropdownField("Values:", valuesChoices, 0),
                    valuesChoices[_settings.relative ? 1 : 0], v => _settings.relative = v == valuesChoices[1],
                    $"Relative: as a share of {total.Name}. Exports keep the absolute values.");
            }

            RefreshSettings();
            return fields;
        }

        // The manual range in the unit shown, only when manual; the percentiles only for the auto range.
        private void RefreshSettings()
        {
            var (unit, factor) = ShownUnit;
            _minField.label = $"Min ({unit}):";
            _maxField.label = $"Max ({unit}):";
            ShowRounded(_minField, _settings.min * factor);
            ShowRounded(_maxField, _settings.max * factor);
            var manual = _settings.manualRange ? DisplayStyle.Flex : DisplayStyle.None;
            _minField.style.display = _maxField.style.display = manual;
            _percentiles.SetEnabled(_settings.percentileRange && !_settings.manualRange);
        }

        // Shows the value as the legend does, keeping it exact; not while typed in, which it would round.
        private static void ShowRounded(FloatField field, float value)
        {
            if (field.focusController?.focusedElement is VisualElement focused &&
                (focused == field || field.Contains(focused)))
                return;

            field.formatString = ColormapLegend.FormatOf(value);
            field.SetValueWithoutNotify(value);
        }
    }
}
