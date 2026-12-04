using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// An entry of the legend of the colors drawn over a preview, e.g. "Depth 0.4 m [gradient] 7.8 m": what the
    /// colors show, and the gradient between the values its ends stand for, with their unit. The preview places the
    /// entries, the visualizers and analyses fill them.
    /// </summary>
    public sealed class ColormapLegend : VisualElement
    {
        private const int GradientWidth = 256;

        private readonly Label _name = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _bar = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _min = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _max = new() { pickingMode = PickingMode.Ignore };

        public ColormapLegend()
        {
            pickingMode = PickingMode.Ignore;
            AddToClassList("colormap-legend");
            _name.AddToClassList("colormap-legend__name");
            _bar.AddToClassList("colormap-legend__bar");
            _min.AddToClassList("colormap-legend__label");
            _max.AddToClassList("colormap-legend__label");
            Add(_name);
            Add(_min);
            Add(_bar);
            Add(_max);
            Hide();
        }

        /// <param name="name">What the colors show, e.g. "Depth".</param>
        /// <param name="gradient">The colors from <paramref name="min"/> to <paramref name="max"/>, in a texture one
        /// texel high.</param>
        /// <param name="unit">Of the values, e.g. "m"; empty for counts.</param>
        public void Show(string name, Texture2D gradient, float min, float max, string unit)
        {
            style.display = DisplayStyle.Flex;
            _name.text = name;
            _bar.style.backgroundImage = gradient;
            _min.text = $"{Format(min)} {unit}".TrimEnd();
            _max.text = $"{Format(max)} {unit}".TrimEnd();
        }

        public void Hide()
        {
            style.display = DisplayStyle.None;
        }

        /// <summary>A gradient for <see cref="Show"/>, of the color <paramref name="colorAt"/> gives from 0 to 1.
        /// </summary>
        public static Texture2D Gradient(Func<float, Color> colorAt)
        {
            var gradient = new Texture2D(GradientWidth, 1, TextureFormat.RGBA32, false)
                { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            for (var x = 0; x < GradientWidth; x++)
                gradient.SetPixel(x, 0, colorAt(x / (GradientWidth - 1f)));
            gradient.Apply();
            return gradient;
        }

        // Three significant digits, with no exponent: "0.00234", "7.44", "22.6", "1234".
        private static string Format(float value) =>
            value.ToString(Mathf.Abs(value) >= 100 ? "0" : "G3", CultureInfo.InvariantCulture);
    }
}
