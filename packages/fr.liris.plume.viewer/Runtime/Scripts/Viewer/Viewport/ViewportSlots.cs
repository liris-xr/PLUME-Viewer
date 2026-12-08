using System;
using System.Collections.Generic;
using UnityEngine;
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

        /// <param name="overlay">The layer over the render, emptied when the view is hidden.</param>
        /// <param name="stateChanged">Saves the layout, as <see cref="NotifyStateChanged"/> asks.</param>
        public ViewportSlots(VisualElement overlay, Action stateChanged)
        {
            Overlay = overlay;
            _stateChanged = stateChanged;
        }

        /// <summary>The 2D layer over the render, stretched to it, under the viewport's indicators.</summary>
        public VisualElement Overlay { get; }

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

        /// <summary>Whether the view covers the whole render, which the camera can then skip.</summary>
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
