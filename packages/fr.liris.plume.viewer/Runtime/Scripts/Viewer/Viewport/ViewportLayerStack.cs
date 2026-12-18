using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// The visible entries of the analysis layer a viewport shows, each shown by a <see cref="ViewportViewHost"/> of
    /// its own, isolated from the others: one that throws is closed with its message, the others go on. Updated from the
    /// top entry down: below the first whose image covers the render at full opacity, nothing is updated nor drawn,
    /// the camera's render included. Each view's display settings are kept while it is hidden, and shown again with it.
    /// </summary>
    public sealed class ViewportLayerStack : IDisposable
    {
        private readonly ViewportViews _views;
        private readonly VisualElement _overlay;
        private readonly Annotations _annotations;
        private readonly Action _stateChanged;

        // The hosts of the visible entries, the bottom one first, each with its own part of the views' UI.
        private readonly List<(IViewportView View, ViewportViewHost Host, VisualElement Overlay)> _shown = new();

        // What is drawn this frame, the bottom one first, with its name; reused from frame to frame.
        private readonly List<(ViewportSlots Slots, string Name)> _drawn = new();

        // The display settings of each view, by id, kept while it is hidden.
        private readonly Dictionary<string, string> _states = new();

        /// <param name="overlay">The views' UI over the render, see <see cref="ViewportSlots.Overlay"/>.</param>
        /// <param name="annotations">What the viewport shows at points of the world, shared by the entries.</param>
        /// <param name="stateChanged">Saves the layout, when a view asks to.</param>
        public ViewportLayerStack(ViewportViews views, VisualElement overlay, Annotations annotations,
            Action stateChanged)
        {
            _views = views;
            _overlay = overlay;
            _annotations = annotations;
            _stateChanged = stateChanged;
        }

        /// <summary>The layer shown, null for none.</summary>
        public AnalysisLayer Layer { get; private set; }

        /// <summary>What was drawn by the last <see cref="Update"/>, the bottom one first, with its view's name.
        /// </summary>
        public IReadOnlyList<(ViewportSlots Slots, string Name)> Drawn => _drawn;

        /// <summary>The views shown, the bottom one first, with their slots, e.g. for their settings.</summary>
        public IEnumerable<(IViewportView View, ViewportSlots Slots)> Shown
        {
            get
            {
                foreach (var (view, host, _) in _shown)
                {
                    if (host.View != null)
                        yield return (view, host.Slots);
                }
            }
        }

        /// <summary>Why an entry was closed after it threw, the top one's first; null for none.</summary>
        public string Failure
        {
            get
            {
                for (var i = _shown.Count - 1; i >= 0; i--)
                {
                    if (_shown[i].Host.Failure != null)
                        return _shown[i].Host.Failure;
                }

                return null;
            }
        }

        /// <summary>Shows the visible entries of <paramref name="layer"/>, none for null; or shows them again once
        /// the layer changed: those already shown stay as they are, a failed one closed.</summary>
        public void Show(AnalysisLayer layer)
        {
            Layer = layer;
            var entries = layer?.Entries;
            var visible = 0;
            for (var i = 0; entries != null && i < entries.Count; i++)
            {
                if (!entries[i].Visible)
                    continue;

                var view = entries[i].View;
                var at = IndexOf(view);
                if (at < 0)
                    _shown.Insert(visible, ShowView(view));
                else if (at != visible)
                {
                    var shown = _shown[at];
                    _shown.RemoveAt(at);
                    _shown.Insert(visible, shown);
                }

                visible++;
            }

            // What was drawn stays until the next update, those hidden cleared: no frame without the others.
            while (_shown.Count > visible)
                Hide(_shown.Count - 1);
        }

        /// <summary>Updates the entries shown, from the top one down to the first covering the render.</summary>
        public void Update(in ViewportFrame frame)
        {
            _drawn.Clear();
            var bottom = 0;
            for (var i = _shown.Count - 1; i >= 0; i--)
            {
                var host = _shown[i].Host;
                host.Update(frame);
                var slots = host.Slots;
                if (host.View != null && slots.Layer != null && slots.CoversRender && slots.Opacity >= 1)
                {
                    bottom = i;
                    break;
                }
            }

            for (var i = bottom; i < _shown.Count; i++)
            {
                if (_shown[i].Host.View is { } view)
                    _drawn.Add((_shown[i].Host.Slots, view.Name));
            }
        }

        public void Dispose()
        {
            while (_shown.Count > 0)
                Hide(_shown.Count - 1);
            _drawn.Clear();
        }

        private int IndexOf(IViewportView view)
        {
            for (var i = 0; i < _shown.Count; i++)
            {
                if (_shown[i].View == view)
                    return i;
            }

            return -1;
        }

        private (IViewportView, ViewportViewHost, VisualElement) ShowView(IViewportView view)
        {
            var overlay = new VisualElement { pickingMode = PickingMode.Ignore };
            overlay.AddToClassList("viewport-overlay");
            _overlay.Add(overlay);
            var host = new ViewportViewHost(_views, overlay, _annotations, _stateChanged);
            host.Show(view, _states.TryGetValue(view.Id, out var state) ? state : null);
            return (view, host, overlay);
        }

        private void Hide(int index)
        {
            var (view, host, overlay) = _shown[index];
            _shown.RemoveAt(index);
            if (host.View != null && host.SaveState() is { } state)
                _states[view.Id] = state;
            host.Dispose();
            overlay.RemoveFromHierarchy();
        }
    }
}
