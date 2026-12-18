using System;
using System.Collections.Generic;
using PLUME.Viewer.Visualizers;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>How the values spread over the color map, between the ends of the range.</summary>
    public enum HeatmapScale
    {
        Linear,

        /// <summary>Three decades below the end of the range: detail among the low values.</summary>
        Log,
        [InspectorName("Square root")] SquareRoot
    }

    /// <summary>What a heatmap shows where the values are at or below the start of its range.</summary>
    public enum HeatmapBelowMin
    {
        /// <summary>The first color of the color map, as the objects that are not receivers.</summary>
        [InspectorName("Color map minimum")] ColormapMinimum,

        /// <summary>Nothing: the render shows through, under the values above the range's start.</summary>
        Transparent
    }

    /// <summary>
    /// The display settings of a heatmap in one viewport, saved with the layout: how its values are colored, never
    /// the values themselves. Values are in seconds; <see cref="relative"/> only shows them as a share of the duration
    /// analysed.
    /// </summary>
    [Serializable]
    public sealed class HeatmapDisplaySettings : ColorScaleSettings
    {
        /// <summary>From <see cref="min"/> to <see cref="max"/>; else over the result's values, 0 included, or between
        /// their percentiles when <see cref="percentileRange"/> (see <see cref="HeatmapMapping.AutoRange"/>).</summary>
        public bool manualRange;

        public float min;
        public float max = 1;
        public HeatmapScale scale = HeatmapScale.Linear;
        public bool percentileRange;
        public float lowPercentile = 1;
        public float highPercentile = 99;
        public HeatmapBelowMin belowMin = HeatmapBelowMin.ColormapMinimum;
        public bool relative;

        /// <summary>Heatmaps with the same link, whichever their result, share one auto range: the union of their
        /// values', so that the same value gets the same color in each; none when empty.</summary>
        public string link = "";

        protected override Colormap DefaultColormap => Colormap.Turbo;

        public HeatmapDisplaySettings Clone() => JsonUtility.FromJson<HeatmapDisplaySettings>(JsonUtility.ToJson(this));
    }

    /// <summary>
    /// The colors of a heatmap's values, as <c>MeshHeatmap.cginc</c> draws them: the position of each value on the
    /// color map, from 0 at <see cref="Min"/> to 1 at <see cref="Max"/>, clamped. Values in seconds.
    /// </summary>
    public readonly struct HeatmapMapping : IEquatable<HeatmapMapping>
    {
        // The decades the log scale spans below the range's end.
        private const float LogDecades = 3;
        private static readonly float LogFactor = Mathf.Pow(10, LogDecades) - 1;

        public float Min { get; }
        public float Max { get; }
        public HeatmapScale Scale { get; }

        /// <summary>Whether values at or below <see cref="Min"/> show nothing.</summary>
        public bool Transparent { get; }

        /// <summary>Whether some values are above <see cref="Max"/>, all shown in its color.</summary>
        public bool ClipsAbove { get; }

        public HeatmapMapping(float min, float max, HeatmapScale scale, bool transparent, bool clipsAbove)
        {
            Min = min;
            // An empty range would divide by 0.
            Max = Mathf.Max(max, min + 1e-6f);
            Scale = scale;
            Transparent = transparent;
            ClipsAbove = clipsAbove;
        }

        /// <summary>The mapping of <paramref name="settings"/>: their manual range, else
        /// <paramref name="autoRange"/>.</summary>
        /// <param name="autoRange">See <see cref="AutoRange"/>, or the union of those of linked heatmaps.</param>
        /// <param name="highest">The highest value, above the range's end clipped.</param>
        public static HeatmapMapping Of(HeatmapDisplaySettings settings, Vector2 autoRange, float highest)
        {
            var range = settings.manualRange ? new Vector2(settings.min, settings.max) : autoRange;
            return new HeatmapMapping(range.x, range.y, settings.scale,
                settings.belowMin == HeatmapBelowMin.Transparent, highest > Mathf.Max(range.y, range.x + 1e-6f));
        }

        /// <summary>
        /// The auto range of values from <paramref name="values"/>.x to <paramref name="values"/>.y: between their
        /// percentiles when the settings ask for them and they are known, else over them with 0 included; centred on
        /// 0 for a diverging color map (see <see cref="ColormapField.IsDiverging"/>).
        /// </summary>
        /// <param name="percentiles">The values at the settings' percentiles, null while unknown.</param>
        public static Vector2 AutoRange(HeatmapDisplaySettings settings, Vector2 values, Vector2? percentiles)
        {
            var range = settings.percentileRange && percentiles is { } p
                ? p
                : new Vector2(Mathf.Min(0, values.x), Mathf.Max(0, values.y));
            if (!ColormapField.IsDiverging(settings.colormap))
                return range;

            var extent = Mathf.Max(Mathf.Abs(range.x), Mathf.Abs(range.y));
            return new Vector2(-extent, extent);
        }

        public bool Equals(HeatmapMapping other) => Min.Equals(other.Min) && Max.Equals(other.Max) &&
                                                     Scale == other.Scale && Transparent == other.Transparent &&
                                                     ClipsAbove == other.ClipsAbove;

        public override bool Equals(object obj) => obj is HeatmapMapping other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Min, Max, Scale, Transparent, ClipsAbove);

        /// <summary>The shader's parameters: (min, max, scale, 1 when transparent below min).</summary>
        public Vector4 ShaderParameters => new(Min, Max, (float)Scale, Transparent ? 1 : 0);

        /// <summary>Where <paramref name="value"/> is on the color map, from 0 to 1.</summary>
        public float Position(float value)
        {
            var x = Mathf.Clamp01((value - Min) / (Max - Min));
            return Scale switch
            {
                HeatmapScale.Log => Mathf.Log(1 + LogFactor * x) / Mathf.Log(1 + LogFactor),
                HeatmapScale.SquareRoot => Mathf.Sqrt(x),
                _ => x
            };
        }

        /// <summary>The value at <paramref name="position"/> on the color map, the inverse of
        /// <see cref="Position"/>.</summary>
        public float ValueAt(float position)
        {
            position = Mathf.Clamp01(position);
            var x = Scale switch
            {
                HeatmapScale.Log => (Mathf.Pow(1 + LogFactor, position) - 1) / LogFactor,
                HeatmapScale.SquareRoot => position * position,
                _ => position
            };
            return Min + x * (Max - Min);
        }

        /// <summary>
        /// Values marked under the legend's bar of a scale that is not linear, where the bar does not tell them: near
        /// its quarters, rounded to two significant digits, each at its exact position. None for a linear scale.
        /// </summary>
        /// <param name="unit">Multiplies the values shown, e.g. into a share of the duration.</param>
        public List<(float Position, float Value)> Ticks(float unit)
        {
            var ticks = new List<(float Position, float Value)>();
            if (Scale == HeatmapScale.Linear)
                return ticks;

            foreach (var quarter in new[] { 0.25f, 0.5f, 0.75f })
            {
                var value = RoundSignificant(ValueAt(quarter) * unit, 2) / unit;
                var position = Position(value);
                if (position > 0.05f && position < 0.95f && !ticks.Exists(tick => Mathf.Abs(tick.Position - position) < 0.1f))
                    ticks.Add((position, value * unit));
            }

            return ticks;
        }

        /// <summary>The values at two percentiles of those of <paramref name="sorted"/> other than 0, where nothing
        /// was added, the nearest ranks; null for none.</summary>
        /// <param name="sorted">Values in increasing order.</param>
        public static Vector2? Percentiles(IReadOnlyList<float> sorted, float low, float high)
        {
            if (sorted == null)
                return null;

            // The zeros lie between the negative values and the positive ones.
            var firstZero = SpatialValues.FirstIndex(sorted, value => value >= 0);
            var zeros = SpatialValues.FirstIndex(sorted, value => value > 0) - firstZero;
            var count = sorted.Count - zeros;
            if (count == 0)
                return null;

            float At(float percentile)
            {
                var rank = SpatialValues.NearestRank(percentile, count);
                return sorted[rank < firstZero ? rank : rank + zeros];
            }

            return new Vector2(At(Mathf.Min(low, high)), At(Mathf.Max(low, high)));
        }

        private static float RoundSignificant(float value, int digits)
        {
            if (value == 0)
                return value;

            var scale = Mathf.Pow(10, Mathf.Floor(Mathf.Log10(Mathf.Abs(value))) - digits + 1);
            return Mathf.Round(value / scale) * scale;
        }
    }
}
