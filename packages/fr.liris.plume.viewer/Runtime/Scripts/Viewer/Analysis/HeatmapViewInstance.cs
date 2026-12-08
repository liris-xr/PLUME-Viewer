using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A heatmap shown in one viewport, with display settings of its own: what the viewport's camera sees, drawn
    /// again (see <see cref="ViewportRedraw"/>) in the colors of the values of its source, the objects without at the
    /// value 0, and the no surface style behind them. Without post-processing: the colors are the color map's, lit
    /// from the camera. Covers the render at full opacity, mixed with it otherwise (see <see cref="LayerComposite"/>).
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

        // The display settings last used, for each kind of heatmap, saved for the next viewports showing one.
        private const string DefaultsPrefsKey = "PLUME.Viewer.HeatmapDisplay.";

        private static readonly List<string> RangeChoices = new() { "Auto", "Manual" };
        private readonly IHeatmapSource _source;
        private readonly ViewportSlots _slots;
        private readonly HeatmapDisplaySettings _settings;
        private readonly ViewportRedraw _redraw = new();
        private readonly VisualElement _image = new() { pickingMode = PickingMode.Ignore };
        private readonly LayerComposite _composite;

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
        public HeatmapViewInstance(IHeatmapSource source, ViewportSlots slots, string savedState)
        {
            _source = source;
            _slots = slots;
            var state = string.IsNullOrEmpty(savedState)
                ? PlayerPrefs.GetString(DefaultsKey, "")
                : savedState;
            _settings = string.IsNullOrEmpty(state)
                ? new HeatmapDisplaySettings()
                : JsonUtility.FromJson<HeatmapDisplaySettings>(state);

            _image.style.position = UnityEngine.UIElements.Position.Absolute;
            _image.style.left = _image.style.top = _image.style.right = _image.style.bottom = 0;
            slots.Overlay.Add(_image);
            _composite = new LayerComposite(_image);
            slots.Settings = CreateSettings();
            // Only the render shows outlines, which would hide the heatmap's colors.
            slots.HidesOutline = true;
        }

        private string DefaultsKey => DefaultsPrefsKey + _source.GetType().Name;

        // The values' unit shown, and what turns the source's into it.
        private (string Unit, float Factor) ShownUnit => _settings.relative && _source.Total.Value > 0
            ? ("%", 100 / _source.Total.Value)
            : (_source.Unit, 1);

        public string SaveState() => JsonUtility.ToJson(_settings);

        public void Update(in ViewportFrame frame)
        {
            var camera = frame.Camera;
            var range = _source.Range;
            var result = _source as AnalysisModuleResult;
            _slots.Message = range is { y: <= 0 } && result?.Progress == null
                ? (NoHeatMessage(result), HelpBoxMessageType.Warning)
                : null;
            var shown = camera != null && ReplayObjects.IsAvailable && range != null;
            _image.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (!shown)
            {
                _slots.CoversRender = false;
                _slots.Legend = null;
                return;
            }

            var percentiles = _settings.percentileRange && !_settings.manualRange
                ? HeatmapMapping.Percentiles(_source.SortedValues, _settings.lowPercentile, _settings.highPercentile)
                : null;
            _mapping = HeatmapMapping.Of(_settings, range.Value.y, percentiles);
            _slots.CoversRender = _settings.opacity >= 1 && !_mapping.Transparent;
            // None until the auto range has values, rather than an empty one.
            _slots.Legend = _settings.manualRange || range.Value.y > 0 ? Legend() : null;

            var target = Target(camera.pixelWidth, camera.pixelHeight);
            // While the result fills, only the values and the range change: the draws are executed again, unrecorded.
            var imageVersion = HashCode.Combine(_mapping.ShaderParameters, _settings.opacity, _settings.colormap,
                _source.Version);
            _redraw.Draw(target, camera, frame.ReplayVersion, _source.MaterialsVersion,
                (cmd, drawn) => Record(cmd, target, camera, drawn), cmd => SetParameters(cmd, camera), imageVersion);
            _composite.Show(target, camera, _slots.CoversRender);
            _image.MarkDirtyRepaint();
        }

        /// <summary>Why a heatmap has no heat, as its result's warnings tell.</summary>
        internal static string NoHeatMessage(AnalysisModuleResult result) =>
            result?.Warnings.Count > 0 ? result.WarningsText : "No receiver got any heat.";

        public void Dispose()
        {
            _composite.Dispose();
            _redraw.Dispose();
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
            var eye = camera.orthographic
                ? (Vector4)(-camera.transform.forward)
                : new Vector4(camera.transform.position.x, camera.transform.position.y, camera.transform.position.z, 1);
            cmd.SetGlobalVector(EyeProperty, eye);
            cmd.SetGlobalVector(MappingProperty, _mapping.ShaderParameters);
            cmd.SetGlobalFloat(OpacityProperty, _settings.opacity);
            cmd.SetGlobalTexture(ColormapProperty, ColormapField.Texture(_settings.colormap));
        }

        // The objects with their values, then the no surface style behind them.
        private void Record(CommandBuffer cmd, RenderTexture target, Camera camera, IReadOnlyList<Component> drawn)
        {
            // The value of each draw is the object's, as MeshHeatmap.cginc reads it.
            ObjectIdRenderer.Record(cmd, target, camera.worldToCameraMatrix, camera.projectionMatrix, drawn,
                i => new Vector4(_source.ValueOf(drawn[i]), 0, 0, 0), _objectValues, ValuesPass,
                materialOf: _source.MaterialOf);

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
            return new LegendSpec(title, ColormapField.Texture(_settings.colormap), _mapping.Min * factor,
                _mapping.Max * factor, unit, _mapping.Ticks(factor), _mapping.ClipsAbove);
        }

        private static string ScaleName(HeatmapScale scale) => scale == HeatmapScale.SquareRoot ? "sqrt" : "log";

        // The main settings, then the others under Advanced, applied as they change and remembered for the next
        // heatmaps of this kind.
        private VisualElement CreateSettings()
        {
            var fields = new VisualElement();

            void Add<T>(VisualElement parent, BaseField<T> field, T value, Action<T> set, string tooltip = null)
            {
                field.SetValueWithoutNotify(value);
                field.tooltip = tooltip;
                field.RegisterValueChangedCallback(evt =>
                {
                    set(evt.newValue);
                    RefreshSettings();
                    PlayerPrefs.SetString(DefaultsKey, SaveState());
                    _slots.NotifyStateChanged();
                });
                parent.Add(field);
            }

            Add(fields, new ColormapField("Color map:"), _settings.colormap, v => _settings.colormap = v);
            Add(fields, new DropdownField("Range:", RangeChoices, 0), RangeChoices[_settings.manualRange ? 1 : 0],
                v =>
                {
                    // From the range shown, or the values' if none is yet, rather than one unrelated to them.
                    if (!_settings.manualRange && v == RangeChoices[1])
                        (_settings.min, _settings.max) = _mapping.Max > _mapping.Min
                            ? (_mapping.Min, _mapping.Max)
                            : (0, _source.Range?.y ?? 1);
                    _settings.manualRange = v == RangeChoices[1];
                }, "Auto: from 0 to the highest value. Manual: values above Max get its color.");
            _minField = new FloatField();
            _maxField = new FloatField();
            Add(fields, _minField, 0, v => _settings.min = Mathf.Max(0, v / ShownUnit.Factor));
            Add(fields, _maxField, 0, v => _settings.max = Mathf.Max(0, v / ShownUnit.Factor));
            // Rounded again once typed in, when the focus has left.
            foreach (var field in new[] { _minField, _maxField })
                field.RegisterCallback<FocusOutEvent>(_ => field.schedule.Execute(RefreshSettings));
            Add(fields, new Slider("Opacity:", 0, 1) { showInputField = true }, _settings.opacity,
                v => _settings.opacity = v, "Blends the heatmap over the render.");

            var advanced = new Foldout { text = "Advanced", value = false };
            fields.Add(advanced);
            Add(advanced, new EnumField("Scale:", HeatmapScale.Linear), _settings.scale,
                v => _settings.scale = (HeatmapScale)v,
                "Log and Square root spread the low values over more colors, to tell them apart.");
            Add(advanced, new Toggle("Percentiles:"), _settings.percentileRange,
                v => _settings.percentileRange = v,
                "Auto range between two percentiles of the values above 0, rather than from 0 to the highest.");
            _percentiles = new VisualElement();
            advanced.Add(_percentiles);
            Add(_percentiles, new FloatField("Low (%):"), _settings.lowPercentile,
                v => _settings.lowPercentile = Mathf.Clamp(v, 0, 100));
            Add(_percentiles, new FloatField("High (%):"), _settings.highPercentile,
                v => _settings.highPercentile = Mathf.Clamp(v, 0, 100));
            Add(advanced, new EnumField("Below min:", HeatmapBelowMin.ColormapMinimum), _settings.belowMin,
                v => _settings.belowMin = (HeatmapBelowMin)v,
                "Transparent: values at or below Min, and what is not a receiver, show the render under the heatmap.");
            var total = _source.Total;
            if (total.Value > 0)
            {
                var valuesChoices = new List<string> { $"Absolute ({_source.Unit})", "Relative (%)" };
                Add(advanced, new DropdownField("Values:", valuesChoices, 0), valuesChoices[_settings.relative ? 1 : 0],
                    v => _settings.relative = v == valuesChoices[1],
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
