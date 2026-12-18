using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>The kinds of views a viewport's View field offers, the render first, over which an analysis layer is
    /// chosen. The views of the others are chosen in the field beside it.</summary>
    public enum ViewKind
    {
        Rgb,
        Buffers
    }

    /// <summary>
    /// What a viewport shows, without its UI: the kind of views chosen, the view each kind last showed and the display
    /// settings each view last had, restored when going back to them; the render again, with why, once a view fails;
    /// over the render, the analysis layer chosen, never over a buffer; and what its tab and its message say of it.
    /// <see cref="Viewport"/> draws it and forwards the user's choices to it.
    /// </summary>
    public sealed class ViewportViewModel : IViewport, IDisposable
    {
        /// <summary>The names of the kinds, as the View field lists them, e.g. "RGB".</summary>
        public static readonly IReadOnlyList<string> KindNames = new[] { "RGB", "Buffers" };

        // The categories of views of each kind, none for the render.
        private static readonly string[] KindCategories = { null, ViewportViews.Buffers };

        // A message of more lines shows the first ones and how many more, all of them in its tooltip.
        private const int MessageLinesShown = 3;

        private readonly ViewportViews _views;
        private readonly AnalysisLayers _layers;
        private readonly ViewportLayerStack _stack;

        // The buffer chosen, kept once removed to say why; null for none.
        private IViewportView _buffer;

        // The views the stack is told to show, reused.
        private readonly List<IViewportView> _chosen = new();

        // Why the buffer was closed as it threw, said over the render until another view is chosen.
        private string _failure;

        // The view each kind last showed.
        private readonly Dictionary<ViewKind, IViewportView> _lastShown = new();

        // The title and tooltip last told.
        private (string Title, string Tooltip) _tab;

        // The message last worked out, and what it was worked out from: asked every frame, worked out once that
        // changes, as it is a string built.
        private (string Failure, bool ShowsNoView, bool WasRemoved, string RemovalReason, AnalysisLayer Layer,
            bool ShowsNothing, (string, HelpBoxMessageType)? SlotMessage) _messageInputs;
        private (string Text, string Tooltip, HelpBoxMessageType Type)? _message;
        private bool _messageWorkedOut;
        // 16:9, the first preset after the recorded aspect, for a viewport with no saved state.
        private const int DefaultAspect = 1;

        private int _aspect = DefaultAspect;

        /// <param name="stack">Shows the buffer chosen, or the analysis layer chosen, disposed with it.</param>
        /// <param name="state">The <see cref="SaveState"/> of a saved layout, or null.</param>
        public ViewportViewModel(ViewportViews views, AnalysisLayers layers, ViewportLayerStack stack, string state)
        {
            _views = views;
            _layers = layers;
            _stack = stack;
            _stack.Closed += OnViewClosed;
            Restore(ParseState(state));
            _views.Add(this);
            _tab = (Title, TitleTooltip);
            _views.Changed += OnViewsChanged;
            _layers.Changed += OnLayersChanged;
        }

        /// <summary>Raised once what <see cref="SaveState"/> saves changed: the aspect ratio, the kind chosen or the
        /// view shown. A view tells when its display settings change through its slots. The layer chosen is not saved:
        /// it lasts the session, as the results.</summary>
        public event Action StateChanged;

        /// <summary>Raised once <see cref="Title"/> or <see cref="TitleTooltip"/> changed.</summary>
        public event Action TitleChanged;

        /// <summary>The kind of views chosen in its View field.</summary>
        public ViewKind Kind { get; private set; }

        /// <summary>The index of the aspect ratio chosen in its toolbar.</summary>
        public int Aspect
        {
            get => _aspect;
            set
            {
                if (_aspect == value)
                    return;

                _aspect = value;
                StateChanged?.Invoke();
            }
        }

        /// <summary>Its name, numbered while several are open, e.g. "Viewport 2".</summary>
        public string Name => _views.Viewports.Count > 1 ? $"Viewport {IndexOf(_views.Viewports, this) + 1}" : "Viewport";

        /// <summary>The buffer shown, null for the render or none.</summary>
        public IViewportView View => BufferHost?.View;

        /// <summary>The host of the buffer chosen, e.g. for its data, even once closed; null over the render.
        /// </summary>
        public ViewportViewHost BufferHost => Kind != ViewKind.Rgb ? _stack.Top : null;

        /// <summary>The analysis layer chosen over the render, null for none; kept while a buffer is shown, drawn only
        /// over the render.</summary>
        public AnalysisLayer Layer { get; private set; }

        /// <summary>Whether the layer is drawn: over the render only.</summary>
        public bool ShowsLayer => Kind == ViewKind.Rgb && Layer != null;

        /// <summary>Whether its kind shows no view, e.g. Buffers once its buffer was removed: the camera then renders
        /// nothing.</summary>
        public bool ShowsNoView => Kind != ViewKind.Rgb && View == null;

        /// <summary>What it draws over the render this frame, the bottom one first, with its view's name: the buffer,
        /// or the layer's entries drawn.</summary>
        public IReadOnlyList<(ViewportSlots Slots, string Name)> Drawn => _stack.Drawn;

        /// <summary>The views shown, the bottom one first, with their slots: the buffer, or the layer's entries.
        /// </summary>
        public IEnumerable<(IViewportView View, ViewportSlots Slots)> Shown => _stack.Shown;

        /// <summary>The title of its tab, short: its name, followed by the buffer or the layer it shows, e.g.
        /// "Viewport 2 · Depth".</summary>
        public string Title => Kind switch
        {
            ViewKind.Rgb => Layer != null ? $"{Name} · {Layer.Name}" : Name,
            _ => $"{Name} · {View?.Name ?? KindNames[(int)Kind]}"
        };

        /// <summary>The tooltip of its tab: its name, and what it shows in full.</summary>
        public string TitleTooltip => View != null ? $"{Name} · {View.Caption}" : Title;

        /// <summary>
        /// The message over its render: why its view failed first, else why its kind shows none, else the view's own;
        /// null for none. One of more lines than shown is cut after the first ones, with how many more, whole in its
        /// tooltip; the tooltip is null without a cut.
        /// </summary>
        public (string Text, string Tooltip, HelpBoxMessageType Type)? Message
        {
            get
            {
                var layer = ShowsLayer ? Layer : null;
                var buffer = BufferHost;
                var inputs = (_stack.Failure ?? _failure, ShowsNoView, buffer?.WasRemoved ?? false,
                    buffer?.RemovalReason, layer, layer != null && _stack.Top == null, TopMessage());
                if (_messageWorkedOut && inputs == _messageInputs)
                    return _message;

                _messageInputs = inputs;
                _messageWorkedOut = true;
                _message = WorkOutMessage();
                return _message;
            }
        }

        private (string Text, string Tooltip, HelpBoxMessageType Type)? WorkOutMessage()
        {
            var (failure, showsNoView, _, _, layer, showsNothing, slotMessage) = _messageInputs;
            (string Text, HelpBoxMessageType Type)? message = failure != null ? (failure, HelpBoxMessageType.Error)
                : showsNoView ? (EmptyViewText(), HelpBoxMessageType.Info)
                : showsNothing ? ($"{layer.Name} shows nothing. Add results to it, or show its entries, in the " +
                                  "Layers panel.", HelpBoxMessageType.Info)
                : slotMessage;
            if (message is not { } shown)
                return null;

            var lines = shown.Text.Split('\n');
            if (lines.Length <= MessageLinesShown)
                return (shown.Text, null, shown.Type);

            var kept = MessageLinesShown - 1;
            return ($"{string.Join("\n", lines.Take(kept))}\nand {lines.Length - kept} more", shown.Text,
                shown.Type);
        }

        // The message of the top view drawn saying one.
        private (string, HelpBoxMessageType)? TopMessage()
        {
            var drawn = _stack.Drawn;
            for (var i = drawn.Count - 1; i >= 0; i--)
            {
                if (drawn[i].Slots.Message is { } message)
                    return message;
            }

            return null;
        }

        /// <summary>The views a kind offers in the field beside it, none for the render.</summary>
        public IReadOnlyList<IViewportView> ViewsOf(ViewKind kind) => kind == ViewKind.Rgb
            ? Array.Empty<IViewportView>()
            : _views.InCategory(KindCategories[(int)kind]).ToList();

        /// <summary>Shows the view <paramref name="kind"/> last showed, else its first one, as chosen in the View
        /// field.</summary>
        public void ChooseKind(ViewKind kind)
        {
            var views = ViewsOf(kind);
            Show(kind, _lastShown.TryGetValue(kind, out var last) && views.Contains(last)
                ? last
                : views.FirstOrDefault());
        }

        /// <summary>Shows <paramref name="view"/>, as chosen in the field of its kind, with the display settings it
        /// last had here.</summary>
        public void Show(IViewportView view) => Show(KindOf(view), view);

        public void ShowLayer(AnalysisLayer layer)
        {
            if (layer == Layer)
                return;

            Layer = layer;
            _failure = null;
            ShowChosen();
            RefreshTitle();
            _views.NotifyChanged();
        }

        /// <summary>State saved with the layout: the aspect ratio and the view with its display settings. A viewport
        /// always opens on the main camera.</summary>
        public string SaveState()
        {
            return JsonUtility.ToJson(new State
            {
                aspect = Aspect, viewKind = Kind.ToString(), viewId = View?.Id,
                viewState = BufferHost?.SaveState()
            });
        }

        /// <summary>Updates the views shown for the frame about to render, see <see cref="ViewportViewHost.Update"/>:
        /// the buffer, or the layer's entries.</summary>
        public void Update(in ViewportFrame frame) => _stack.Update(frame);

        public void Dispose()
        {
            _stack.Closed -= OnViewClosed;
            _views.Changed -= OnViewsChanged;
            _layers.Changed -= OnLayersChanged;
            _stack.Dispose();
            _views.Remove(this);
        }

        private static ViewKind KindOf(IViewportView view) =>
            (ViewKind)Math.Max(0, Array.IndexOf(KindCategories, view.Category));

        private void Show(ViewKind kind, IViewportView view)
        {
            Kind = kind;
            _buffer = kind != ViewKind.Rgb ? view : null;
            _failure = null;
            if (view != null)
                _lastShown[kind] = view;

            ShowChosen();
            ViewChanged();
        }

        // The buffer chosen alone, else the visible entries of the layer over the render.
        private void ShowChosen()
        {
            _chosen.Clear();
            if (Kind != ViewKind.Rgb)
            {
                if (_buffer != null)
                    _chosen.Add(_buffer);
            }
            else if (Layer != null)
            {
                foreach (var entry in Layer.Entries)
                {
                    if (entry.Visible)
                        _chosen.Add(entry.View);
                }
            }

            _stack.Show(_chosen);
        }

        // A buffer that threw is replaced by the render, with why; one removed by its kind's empty state. The message
        // says why an entry of the layer closed.
        private void OnViewClosed()
        {
            if (Kind == ViewKind.Rgb)
                return;

            if (_stack.Failure is { } failure)
            {
                Kind = ViewKind.Rgb;
                _buffer = null;
                ShowChosen();
                _failure = failure;
            }

            ViewChanged();
        }

        // Its layer drawn again as it changed, or none once removed.
        private void OnLayersChanged()
        {
            if (Layer != null && !_layers.All.Contains(Layer))
                Layer = null;

            ShowChosen();
            // Its name, which the message may say, may have changed.
            _messageWorkedOut = false;
            RefreshTitle();
        }

        private void ViewChanged()
        {
            StateChanged?.Invoke();
            RefreshTitle();
            _views.NotifyChanged();
        }

        // Views are renamed, added and removed; viewports numbered again as they open and close.
        private void OnViewsChanged() => RefreshTitle();

        private void RefreshTitle()
        {
            var tab = (Title, TitleTooltip);
            if (tab == _tab)
                return;

            _tab = tab;
            TitleChanged?.Invoke();
        }

        private static int IndexOf(IReadOnlyList<IViewport> viewports, IViewport viewport)
        {
            for (var i = 0; i < viewports.Count; i++)
            {
                if (viewports[i] == viewport)
                    return i;
            }

            return -1;
        }

        // Of the buffers, the only kind with views to choose.
        private string EmptyViewText() => BufferHost is { WasRemoved: true } buffer
            ? $"{buffer.RemovalReason ?? "Buffer deleted."} Choose another in Buffer."
            : "No buffer shown. Choose one in Buffer.";

        // The view saved, its kind's field showing nothing when it no longer exists, e.g. a result of an earlier
        // session; the render for an unknown kind.
        private void Restore((int Aspect, string ViewKind, string ViewId, string ViewState) saved)
        {
            _aspect = saved.Aspect;
            Kind = Enum.TryParse(saved.ViewKind, out ViewKind kind) && Enum.IsDefined(typeof(ViewKind), kind)
                ? kind
                : ViewKind.Rgb;
            if (saved.ViewId == null)
                return;

            _stack.KeepState(saved.ViewId, saved.ViewState);
            var view = _views.Find(saved.ViewId);
            if (view != null)
                _lastShown[KindOf(view)] = view;

            if (Kind == ViewKind.Rgb)
                return;

            _buffer = view;
            ShowChosen();
        }

        [Serializable]
        private sealed class State
        {
            public int aspect;

            // By name; null in the layouts saved before the kinds.
            public string viewKind;

            // Those of the view shown, null for none.
            public string viewId;
            public string viewState;
        }

        // The layouts saved before the views: the buffer shown or last shown, and its settings.
        [Serializable]
        private sealed class BufferState
        {
            public BufferViewSettings view;
        }

        // The view and color map of the states that saved them as numbers.
        [Serializable]
        private sealed class NumberedState
        {
            public NumberedView view = new();
        }

        [Serializable]
        private sealed class NumberedView
        {
            public int view = -1;
            public int colormap = -1;
        }

        /// <summary>
        /// Reads a <see cref="SaveState"/>, also those saved before the views, with the buffer's settings as the
        /// view's (by names or numbers), and those saved before the view, as the aspect ratio index alone or after the
        /// camera ("camera;aspect"), which open on the render.
        /// </summary>
        private static (int Aspect, string ViewKind, string ViewId, string ViewState) ParseState(string state)
        {
            if (state == null || !state.StartsWith("{"))
            {
                var parts = (state ?? "").Split(';');
                return (int.TryParse(parts[^1], out var aspect) ? aspect : DefaultAspect, nameof(ViewKind.Rgb), null,
                    null);
            }

            var parsed = JsonUtility.FromJson<State>(state);
            var buffer = JsonUtility.FromJson<BufferState>(state).view;
            // Saved empty for none.
            var viewId = string.IsNullOrEmpty(parsed.viewId) ? null : parsed.viewId;
            if (viewId != null || buffer == null)
                return (parsed.aspect, parsed.viewKind, viewId, parsed.viewState);

            var numbered = JsonUtility.FromJson<NumberedState>(state).view;
            if (Enum.IsDefined(typeof(BufferView), numbered.view))
                buffer.view = (BufferView)numbered.view;
            if (Enum.IsDefined(typeof(Colormap), numbered.colormap))
                buffer.colormap = (Colormap)numbered.colormap;

            var kind = parsed.viewKind ?? (buffer.view == BufferView.Rgb ? nameof(ViewKind.Rgb) : nameof(ViewKind.Buffers));
            return buffer.view == BufferView.Rgb
                ? (parsed.aspect, kind, null, null)
                : (parsed.aspect, kind, BufferViewportView.IdOf(buffer.view), JsonUtility.ToJson(buffer));
        }
    }
}
