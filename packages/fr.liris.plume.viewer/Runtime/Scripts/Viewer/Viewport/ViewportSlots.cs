using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Where a view shows in its viewport: places the viewport owns and draws, and the resources freed with the view.
    /// The viewport clears them once the view is hidden, even if the view threw; a view therefore never removes what
    /// it added.
    /// </summary>
    public sealed class ViewportSlots
    {
        private readonly List<IDisposable> _owned = new();
        private readonly Action _stateChanged;

        /// <param name="overlay">The view's UI over the render, emptied when the view is hidden.</param>
        /// <param name="labels">The labels pinned to the render, emptied when the view is hidden.</param>
        /// <param name="stateChanged">Saves the layout, as <see cref="NotifyStateChanged"/> asks.</param>
        public ViewportSlots(VisualElement overlay, VisualElement labels, Action stateChanged)
        {
            Overlay = overlay;
            Labels = labels;
            _stateChanged = stateChanged;
        }

        /// <summary>The view's UI over the render, stretched to it, e.g. a tooltip: not in screenshots.</summary>
        public VisualElement Overlay { get; }

        /// <summary>Labels pinned to points of the render, in screenshots too: each placed by its style's left and top,
        /// in percent of the render, its bottom centre at the point, as the viewport-label style places it.</summary>
        public VisualElement Labels { get; }

        /// <summary>The view's image, stretched over the render, its alpha the view's opacity; or null.</summary>
        public RenderTexture Layer { get; set; }

        /// <summary>The view's opacity, which the alpha of its <see cref="Layer"/> holds.</summary>
        public float Opacity { get; set; } = 1;

        /// <summary>Drawn into the command buffer executed once the viewport's camera rendered, before the
        /// <see cref="Layer"/> is mixed with the render, e.g. from the camera's buffers; or null.</summary>
        public Action<CommandBuffer, Camera> AfterRender { get; set; }

        /// <summary>The content of the settings popover, its display settings; its button is disabled while null.
        /// </summary>
        public VisualElement Settings { get; set; }

        /// <summary>The one control the viewport's toolbar shows for the view, after the view's fields, or null; in the
        /// settings popover when the viewport is narrow.</summary>
        public ToolbarControlSpec? ToolbarControl { get; set; }

        /// <summary>The legend in the viewport's corner, or null.</summary>
        public LegendSpec? Legend { get; set; }

        /// <summary>What the view shows, atop the render and burned into its screenshots, e.g.
        /// "Position Heatmap 3 · Main → PB Ground · 0:00–0:19.7"; or null.</summary>
        public string Caption { get; set; }

        /// <summary>A message over the render, e.g. why the view shows nothing, or null.</summary>
        public (string Text, HelpBoxMessageType Type)? Message { get; set; }

        /// <summary>How far the data shown is generated, null once complete.</summary>
        public ViewportProgress? Progress { get; set; }

        /// <summary>Whether the <see cref="Layer"/> covers the whole render at full opacity, which the camera can then
        /// skip: not one transparent in places, nor one drawn from the camera's buffers.</summary>
        public bool CoversRender { get; set; }

        /// <summary>Whether the selection's outline is hidden, which would hide the view's colors.</summary>
        public bool HidesOutline { get; set; }

        /// <summary>Asks the viewport to save its layout, e.g. once a display setting changed.</summary>
        public void NotifyStateChanged() => _stateChanged?.Invoke();

        /// <summary>Frees <paramref name="disposable"/> once the view is hidden.</summary>
        /// <returns><paramref name="disposable"/>.</returns>
        public T Own<T>(T disposable) where T : IDisposable
        {
            _owned.Add(disposable);
            return disposable;
        }

        /// <summary>Frees what the view owned, each even if another throws, and empties the slots.</summary>
        internal void Clear()
        {
            // Latest first, as a stack of scopes.
            for (var i = _owned.Count - 1; i >= 0; i--)
            {
                try
                {
                    _owned[i].Dispose();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            _owned.Clear();
            Overlay.Clear();
            Labels.Clear();
            Layer = null;
            Opacity = 1;
            AfterRender = null;
            Settings = null;
            ToolbarControl = null;
            Legend = null;
            Caption = null;
            Message = null;
            Progress = null;
            CoversRender = false;
            HidesOutline = false;
        }
    }
}
