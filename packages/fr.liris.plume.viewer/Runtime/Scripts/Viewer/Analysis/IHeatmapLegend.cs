using PLUME.Viewer.Visualizers;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>A heatmap analysis, whose shown result colors the replay, with the legend of those colors.</summary>
    public interface IHeatmapLegend
    {
        /// <summary>The colors of the values, from the lowest, which receivers with no values show.</summary>
        Colormap Colormap { get; set; }

        /// <summary>What the colors of the shown result show, e.g. "Eye gaze", and those colors, from the lowest
        /// value of <paramref name="range"/> to its highest, in <paramref name="unit"/>; false while no result is
        /// shown.</summary>
        bool TryGetLegend(out string name, out Texture2D gradient, out Vector2 range, out string unit);
    }

    /// <summary>A heatmap result, shown over the replay.</summary>
    public interface IHeatmapResult
    {
        /// <summary>How much it covers the replay, from 0, hidden, to 1, the default.</summary>
        float Opacity { get; set; }
    }
}
