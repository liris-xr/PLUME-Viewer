using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>A result a viewport can show, in place of the replay as recorded: e.g. a heatmap or a trajectory.
    /// </summary>
    public interface IViewportResult
    {
        /// <summary>Starts showing the result in a viewport, until the display is disposed.</summary>
        IViewportDisplay CreateDisplay();
    }

    /// <summary>
    /// A result shown in one viewport: drawn only by the renders <see cref="BeginRender"/> and
    /// <see cref="EndRender"/> enclose, each of a single camera, the other viewports seeing the replay unchanged.
    /// </summary>
    public interface IViewportDisplay : IDisposable
    {
        /// <summary>How much it covers the replay, from 0, hidden, to 1, the default.</summary>
        float Opacity { get; }

        /// <summary>Changes the replay for <paramref name="camera"/>, which renders next.</summary>
        /// <param name="viewport">The viewport's camera: <paramref name="camera"/> itself, or the viewport's camera
        /// when a copy of it renders the result, to blend it over the viewport's render.</param>
        void BeginRender(Camera camera, Camera viewport);

        /// <summary>Gives back what <see cref="BeginRender"/> changed, once <paramref name="camera"/> rendered.
        /// </summary>
        void EndRender(Camera camera);

        /// <summary>What its colors show, e.g. "Gaze duration", and those colors, from the lowest value of
        /// <paramref name="range"/> to its highest, in <paramref name="unit"/>; false for a result without.</summary>
        bool TryGetLegend(out string name, out Texture2D gradient, out Vector2 range, out string unit);

        /// <summary>The fields of its display settings, e.g. its color map, applied as they change; null for none.
        /// </summary>
        VisualElement CreateSettings();
    }
}
