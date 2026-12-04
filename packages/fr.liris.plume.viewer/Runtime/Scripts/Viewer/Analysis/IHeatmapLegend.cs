using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>A heatmap analysis, whose shown result colors the replay, with the legend of those colors.</summary>
    public interface IHeatmapLegend
    {
        /// <summary>What the colors of the shown result show, e.g. "Eye gaze", and those colors, from the lowest
        /// value of <paramref name="range"/> to its highest, in <paramref name="unit"/>; false while no result is
        /// shown.</summary>
        bool TryGetLegend(out string name, out Texture2D gradient, out Vector2 range, out string unit);
    }
}
