using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// The views a viewport shows, stacked from the bottom: the visible entries of the analysis layer chosen over its
    /// render, or the buffer chosen alone. Each is shown by a <see cref="ViewportViewHost"/> of its own, isolated from
    /// the others: one that throws is closed with its message, the others go on. Updated from the top view down: below
    /// the first hiding the render (<see cref="ViewportSlots.HidesRender"/>), nothing is updated nor drawn, the camera's
    /// render included. Each view's display settings are kept while it is hidden, and shown again with it.
    /// </summary>
    public sealed class ViewportLayerStack : IDisposable
    {
        private readonly ViewportViews _views;
        private readonly VisualElement _overlay;
        private readonly Annotations _annotations;
        private readonly Action _stateChanged;

        // The hosts of the views shown, the bottom one first, each with its own part of the views' UI.
        private readonly List<(IViewportView View, ViewportViewHost Host, VisualElement Overlay)> _shown = new();

        // What is drawn, the bottom one first, with its name; reused from frame to frame.
        private readonly List<(ViewportSlots Slots, string Name)> _drawn = new();

        // The display settings of each view, by id, kept while it is hidden.
        private readonly Dictionary<string, string> _states = new();

        // Inside Show or Update: a view closed meanwhile is told once they return, the stack then safe to show again.
        private bool _busy;
        private bool _closedWhileBusy;

        /// <param name="overlay">The views' UI over the render, see <see cref="ViewportSlots.Overlay"/>.</param>
        /// <param name="annotations">What the viewport shows at points of the world, shared by the views.</param>
        /// <param name="stateChanged">Saves the layout, when a view asks to.</param>
        public ViewportLayerStack(ViewportViews views, VisualElement overlay, Annotations annotations,
            Action stateChanged)
        {
            _views = views;
            _overlay = overlay;
            _annotations = annotations;
            _stateChanged = stateChanged;
        }

        /// <summary>Raised once the host of a view closed it: it threw, or was removed.</summary>
        public event Action Closed;

        /// <summary>What is drawn as of the last <see cref="Show"/> or <see cref="Update"/>, the bottom one first, with
        /// its view's name: from the top one hiding the render up, if any.</summary>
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

        /// <summary>The host of the top view, e.g. the buffer's, even once closed; null for none.</summary>
        public ViewportViewHost Top => _shown.Count > 0 ? _shown[^1].Host : null;

        /// <summary>Why a view was closed after it threw, the top one's first; null for none.</summary>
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

        /// <summary>Shows <paramref name="views"/>, the bottom one first, with the display settings each last had
        /// here: those already shown stay as they are, a failed one closed.</summary>
        public void Show(IReadOnlyList<IViewportView> views)
        {
            _busy = true;
            for (var i = 0; i < views.Count; i++)
            {
                var at = IndexOf(views[i]);
                if (at < 0)
                    _shown.Insert(i, ShowView(views[i]));
                else if (at != i)
                {
                    var shown = _shown[at];
                    _shown.RemoveAt(at);
                    _shown.Insert(i, shown);
                }
            }

            while (_shown.Count > views.Count)
                Hide(_shown.Count - 1);
            CollectDrawn();
            Return();
        }

        /// <summary>Keeps the display settings the view of <paramref name="viewId"/> is shown with next, e.g. saved
        /// with a layout.</summary>
        public void KeepState(string viewId, string state) => _states[viewId] = state;

        /// <summary>Updates the views shown, from the top one down to the first hiding the render.</summary>
        public void Update(in ViewportFrame frame)
        {
            _busy = true;
            for (var i = _shown.Count - 1; i >= 0; i--)
            {
                var host = _shown[i].Host;
                host.Update(frame);
                if (Hides(host))
                    break;
            }

            CollectDrawn();
            Return();
        }

        public void Dispose()
        {
            while (_shown.Count > 0)
                Hide(_shown.Count - 1);
            _drawn.Clear();
        }

        private static bool Hides(ViewportViewHost host) => host.View != null && host.Slots.HidesRender;

        private void CollectDrawn()
        {
            _drawn.Clear();
            var bottom = _shown.Count - 1;
            while (bottom > 0 && !Hides(_shown[bottom].Host))
                bottom--;
            for (var i = Math.Max(bottom, 0); i < _shown.Count; i++)
            {
                if (_shown[i].Host.View is { } view)
                    _drawn.Add((_shown[i].Host.Slots, view.Name));
            }
        }

        private void Return()
        {
            _busy = false;
            if (!_closedWhileBusy)
                return;

            _closedWhileBusy = false;
            Closed?.Invoke();
        }

        private void OnClosed()
        {
            if (_busy)
                _closedWhileBusy = true;
            else
                Closed?.Invoke();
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
            // Before showing it: a view failing to show is closed by it.
            host.Closed += OnClosed;
            host.Show(view, _states.TryGetValue(view.Id, out var state) ? state : null);
            return (view, host, overlay);
        }

        private void Hide(int index)
        {
            var (view, host, overlay) = _shown[index];
            _shown.RemoveAt(index);
            host.Closed -= OnClosed;
            if (host.View != null && host.SaveState() is { } state)
                _states[view.Id] = state;
            host.Dispose();
            overlay.RemoveFromHierarchy();
        }
    }
}
