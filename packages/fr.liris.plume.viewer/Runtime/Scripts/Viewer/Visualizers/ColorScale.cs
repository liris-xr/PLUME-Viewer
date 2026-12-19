using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// What every color scale saves with the layout: its color map, by name, and its opacity over the render. A view's
    /// display settings derive from it, see <see cref="ColorScale{T}"/>.
    /// </summary>
    [Serializable]
    public abstract class ColorScaleSettings : ISerializationCallbackReceiver
    {
        [NonSerialized] public Colormap colormap;

        // Saved by name, which a reordered enum keeps; an unknown one is read as the default.
        [SerializeField] private string colormapName;

        /// <summary>From 0, the render alone, to 1.</summary>
        public float opacity = 1;

        protected ColorScaleSettings()
        {
            colormap = DefaultColormap;
        }

        /// <summary>The color map of new settings, and of settings saved with one no longer known.</summary>
        protected abstract Colormap DefaultColormap { get; }

        /// <summary>The colors of <see cref="colormap"/>, from the first to the last, in a texture one texel high.
        /// </summary>
        public Texture2D ColormapTexture => ColormapField.Texture(colormap);

        public virtual void OnBeforeSerialize() => colormapName = colormap.ToString();

        public virtual void OnAfterDeserialize() => colormap = ParseName(colormapName, DefaultColormap);

        // By name only: Enum.TryParse would also take a number.
        protected static T ParseName<T>(string name, T fallback) where T : struct, Enum =>
            name != null && Enum.IsDefined(typeof(T), name) ? (T)Enum.Parse(typeof(T), name) : fallback;
    }

    /// <summary>
    /// The colors of a view in one viewport, whichever view, an addon's too: its settings, those of the layout or else
    /// the last ones of its kind; the fields editing them, applied as they change; the color of a position on its color
    /// map; and its legend. Each kind of views remembers its last settings across sessions, as the next views' of that
    /// kind.
    /// </summary>
    /// <typeparam name="T">The view's display settings, saved with the layout.</typeparam>
    public sealed class ColorScale<T> where T : ColorScaleSettings, new()
    {
        private const string RememberedPrefsKey = "PLUME.Viewer.";

        private readonly ViewportSlots _slots;
        private readonly string _rememberedKey;
        private readonly Action _changed;

        /// <param name="savedState">The <see cref="SaveState"/> of a layout, or null for the last settings of its kind.
        /// </param>
        /// <param name="kind">The views sharing their last settings, e.g. "TrajectoryDisplay".</param>
        /// <param name="changed">What the view does once its settings changed, e.g. draws again; or null.</param>
        public ColorScale(ViewportSlots slots, string savedState, string kind, Action changed = null)
        {
            _slots = slots;
            _rememberedKey = RememberedPrefsKey + kind;
            _changed = changed;
            var state = string.IsNullOrEmpty(savedState) ? PlayerPrefs.GetString(_rememberedKey, "") : savedState;
            Settings = string.IsNullOrEmpty(state) ? new T() : JsonUtility.FromJson<T>(state);
        }

        public T Settings { get; }

        public string SaveState() => JsonUtility.ToJson(Settings);

        /// <summary>
        /// Applies the settings changed: the view's own reaction, then they are remembered for the next views of its
        /// kind and the layout is saved. The fields call it; a view calls it once it changed them otherwise, e.g. from
        /// its toolbar control.
        /// </summary>
        public void SettingsChanged()
        {
            _changed?.Invoke();
            PlayerPrefs.SetString(_rememberedKey, SaveState());
            _slots.NotifyStateChanged();
        }

        /// <summary>Adds a field showing <paramref name="value"/> to <paramref name="parent"/>, which sets the values
        /// chosen and applies them (see <see cref="SettingsChanged"/>).</summary>
        public void Add<TValue>(VisualElement parent, BaseField<TValue> field, TValue value, Action<TValue> set,
            string tooltip = null)
        {
            field.SetValueWithoutNotify(value);
            field.tooltip = tooltip;
            field.RegisterValueChangedCallback(evt =>
            {
                set(evt.newValue);
                SettingsChanged();
            });
            parent.Add(field);
        }

        public void AddColormap(VisualElement parent) =>
            Add(parent, new ColormapField("Color map:"), Settings.colormap, v => Settings.colormap = v);

        /// <param name="tooltip">E.g. "Blends the heatmap over the render."</param>
        public void AddOpacity(VisualElement parent, string tooltip) =>
            Add(parent, new Slider("Opacity:", 0, 1) { showInputField = true }, Settings.opacity,
                v => Settings.opacity = v, tooltip);

        /// <summary>The color at <paramref name="position"/> on the color map, from 0 its first color to 1 its last,
        /// clamped, as the legend shows it (in sRGB), its alpha the opacity.</summary>
        public Color ColorAt(float position)
        {
            var color = Settings.ColormapTexture.GetPixelBilinear(Mathf.Clamp01(position), 0.5f);
            color.a = Settings.opacity;
            return color;
        }

        /// <summary>The legend of the color map from <paramref name="min"/> to <paramref name="max"/>, see
        /// <see cref="LegendSpec"/>.</summary>
        public LegendSpec Legend(string title, float min, float max, string unit,
            IReadOnlyList<(float Position, float Value)> ticks = null, bool clipsAbove = false) =>
            new(title, Settings.ColormapTexture, min, max, unit, ticks, clipsAbove);
    }
}
