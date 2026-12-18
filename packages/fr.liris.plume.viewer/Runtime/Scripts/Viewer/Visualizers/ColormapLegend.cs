using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PLUME.UI.Element;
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
        private const float TickLabelSpacing = 4;

        private readonly Label _subject = new Label { pickingMode = PickingMode.Ignore }.AsWritten();
        private readonly Label _name = new Label { pickingMode = PickingMode.Ignore }.AsWritten();
        private readonly VisualElement _bar = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _min = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _max = new() { pickingMode = PickingMode.Ignore };
        private readonly List<VisualElement> _ticks = new();

        // What it shows, set again only once changed: the viewports show their legend every frame.
        private LegendSpec? _shown;
        private string _shownSubject;

        public ColormapLegend()
        {
            pickingMode = PickingMode.Ignore;
            AddToClassList("colormap-legend");
            _subject.AddToClassList("colormap-legend__subject");
            _name.AddToClassList("colormap-legend__name");
            _bar.AddToClassList("colormap-legend__bar");
            _min.AddToClassList("colormap-legend__label");
            _max.AddToClassList("colormap-legend__label");
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("colormap-legend__row");
            // Under the name when both do not fit side by side.
            var scale = new VisualElement { pickingMode = PickingMode.Ignore };
            scale.AddToClassList("colormap-legend__scale");
            scale.Add(_min);
            scale.Add(_bar);
            scale.Add(_max);
            row.Add(_name);
            row.Add(scale);
            Add(_subject);
            Add(row);
            Hide();
            _bar.RegisterCallback<GeometryChangedEvent>(_ => FitTickLabels());
        }

        /// <param name="subject">What shows the colors, e.g. a result's name, above them unless it is their title.
        /// </param>
        public void Show(LegendSpec legend, string subject)
        {
            style.display = DisplayStyle.Flex;
            if (_shown is { } shown && Same(shown, legend) && subject == _shownSubject)
                return;

            _shown = legend;
            _shownSubject = subject;
            _subject.text = subject;
            _subject.style.display = string.IsNullOrEmpty(subject) || subject == legend.Title
                ? DisplayStyle.None
                : DisplayStyle.Flex;
            _name.text = legend.Title;
            _bar.style.backgroundImage = legend.Gradient;
            _min.text = $"{Format(legend.Min)} {legend.Unit}".TrimEnd();
            _max.text = $"{Format(legend.Max)} {legend.Unit}{(legend.ClipsAbove ? " ▲" : "")}".TrimEnd();
            var ticks = legend.Ticks;

            var count = ticks?.Count ?? 0;
            EnableInClassList("colormap-legend--ticks", count > 0);
            while (_ticks.Count < count)
            {
                var tick = new VisualElement { pickingMode = PickingMode.Ignore };
                tick.AddToClassList("colormap-legend__tick");
                var label = new Label { pickingMode = PickingMode.Ignore };
                label.AddToClassList("colormap-legend__tick-label");
                tick.Add(label);
                _bar.Add(tick);
                _ticks.Add(tick);
            }

            for (var i = 0; i < _ticks.Count; i++)
            {
                _ticks[i].style.display = i < count ? DisplayStyle.Flex : DisplayStyle.None;
                if (i >= count)
                    continue;

                _ticks[i].style.left = Length.Percent(ticks[i].Position * 100);
                ((Label)_ticks[i][0]).text = Format(ticks[i].Value);
            }

            // Once the labels are laid out with their new text.
            schedule.Execute(FitTickLabels);
        }

        // The labels of the ticks are left out, the ticks kept, when two would overlap, e.g. in a narrow viewport.
        private void FitTickLabels()
        {
            var shown = _ticks.Where(tick => tick.resolvedStyle.display == DisplayStyle.Flex).ToList();
            var fit = true;
            for (var i = 1; i < shown.Count && fit; i++)
                fit = shown[i].layout.x - shown[i - 1].layout.x >=
                      (shown[i][0].layout.width + shown[i - 1][0].layout.width) / 2 + TickLabelSpacing;

            foreach (var tick in shown)
                tick[0].visible = fit;
            EnableInClassList("colormap-legend--ticks", shown.Count > 0 && fit);
        }

        public void Hide()
        {
            style.display = DisplayStyle.None;
        }

        private static bool Same(LegendSpec a, LegendSpec b)
        {
            if (a.Title != b.Title || a.Gradient != b.Gradient || !a.Min.Equals(b.Min) || !a.Max.Equals(b.Max) ||
                a.Unit != b.Unit || a.ClipsAbove != b.ClipsAbove || (a.Ticks?.Count ?? 0) != (b.Ticks?.Count ?? 0))
                return false;

            for (var i = 0; i < (a.Ticks?.Count ?? 0); i++)
            {
                if (a.Ticks[i] != b.Ticks[i])
                    return false;
            }

            return true;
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

        /// <summary>The format the legend shows a value in: three significant digits, with no exponent, e.g. "0.00234",
        /// "7.44", "22.6", "1234".</summary>
        public static string FormatOf(float value) => Mathf.Abs(value) >= 100 ? "0" : "G3";

        private static string Format(float value) => value.ToString(FormatOf(value), CultureInfo.InvariantCulture);
    }
}
