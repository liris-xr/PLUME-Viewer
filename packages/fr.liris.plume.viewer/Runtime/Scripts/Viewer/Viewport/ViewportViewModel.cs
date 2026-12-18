using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>The kinds of views a viewport's View field offers, the render first. The views of the others are chosen
    /// in the field beside it.</summary>
    public enum ViewKind
    {
        Rgb,
        Buffers,
        Analysis
    }

    /// <summary>
    /// What a viewport shows, without its UI: the kind of views chosen, the view each kind last showed and the display
    /// settings each view last had, restored when going back to them; the render again, with why, once a view fails;
    /// and what its tab and its message say of it. <see cref="Viewport"/> draws it and forwards the user's choices to
    /// it; the analyses place their results in it.
    /// </summary>
    public sealed class ViewportViewModel : IViewport, IDisposable
    {
        /// <summary>The names of the kinds, as the View field lists them, e.g. "RGB".</summary>
        public static readonly IReadOnlyList<string> KindNames = new[] { "RGB", "Buffers", "Analysis" };

        // The categories of views of each kind, and the label of the field choosing one, none for the render.
        private static readonly string[] KindCategories = { null, ViewportViews.Buffers, ViewportViews.Analysis };
        private static readonly string[] ViewChoiceLabels = { null, "Buffer", "Result" };

        // A result titles its tab alone, cut with an ellipsis past this length if the user gave it a long name.
        private const int MaxShortNameLength = 24;

        // A message of more lines shows the first ones and how many more, all of them in its tooltip.
        private const int MessageLinesShown = 3;

        private readonly ViewportViews _views;
        private readonly ViewportViewHost _host;

        // The view each kind last showed, and the display settings each view last had, kept while another is shown.
        private readonly Dictionary<ViewKind, IViewportView> _lastShown = new();
        private readonly Dictionary<string, string> _viewStates = new();

        // The title and tooltip last told, and the progress they told, in percent, null for none.
        private (string Title, string Tooltip) _tab;
        private int? _tabProgress;

        // The message last worked out, and what it was worked out from: asked every frame, worked out once that
        // changes, as it is a string built.
        private (string Failure, bool ShowsNoView, ViewKind Kind, bool WasRemoved, string RemovalReason, bool NoResults,
            (string, HelpBoxMessageType)? SlotMessage) _messageInputs;
        private (string Text, string Tooltip, HelpBoxMessageType Type)? _message;
        private bool _messageWorkedOut;
        // 16:9, the first preset after the recorded aspect, for a viewport with no saved state.
        private const int DefaultAspect = 1;

        private int _aspect = DefaultAspect;

        /// <param name="host">Shows its views, disposed with it.</param>
        /// <param name="state">The <see cref="SaveState"/> of a saved layout, or null.</param>
        public ViewportViewModel(ViewportViews views, ViewportViewHost host, string state)
        {
            _views = views;
            _host = host;
            _host.Closed += OnViewClosed;
            Restore(ParseState(state));
            _views.Add(this);
            _tab = (Title, TitleTooltip);
            _views.Changed += OnViewsChanged;
        }

        /// <summary>Raised once what <see cref="SaveState"/> saves changed: the aspect ratio, the kind chosen or the
        /// view shown. A view tells when its display settings change through its slots.</summary>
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

        /// <summary>The view shown, null for the render or none.</summary>
        public IViewportView View => _host.View;

        /// <summary>The category of the views of its <see cref="Kind"/>, e.g. <see cref="ViewportViews.Analysis"/>;
        /// null for the render.</summary>
        public string ViewCategory => KindCategories[(int)Kind];

        /// <summary>Whether its kind shows no view, e.g. the Analysis view without results: the camera then renders
        /// nothing.</summary>
        public bool ShowsNoView => Kind != ViewKind.Rgb && View == null;

        /// <summary>The title of its tab, short: its name, followed by the buffer it shows, e.g. "Viewport 2 · Depth";
        /// the result it shows alone instead, a long name cut, e.g. "Position Heatmap 3 · 45 %" while generated.
        /// </summary>
        public string Title => Kind switch
        {
            ViewKind.Rgb => Name,
            ViewKind.Analysis when View != null => $"{Shortened(View.Name)}{ProgressText}",
            _ => $"{Name} · {View?.Name ?? KindNames[(int)Kind]}{ProgressText}"
        };

        /// <summary>The tooltip of its tab: its name, and what it shows in full, e.g. "Viewport 2 · Position Heatmap 3 ·
        /// Main → PB Ground · 0:00–0:19.7".</summary>
        public string TitleTooltip => View != null ? $"{Name} · {View.Caption}" : Title;

        /// <summary>What its progress bar says while the data of the view shown is generated, e.g. "Generating
        /// Position Heatmap 3 · 45 %"; null once complete.</summary>
        public string GeneratingText => _host.Slots.Progress != null ? $"Generating {View.Name}{ProgressText}" : null;

        /// <summary>
        /// The message over its render: why its view failed first, else why its kind shows none, else the view's own;
        /// null for none. One of more lines than shown is cut after the first ones, with how many more, whole in its
        /// tooltip; the tooltip is null without a cut.
        /// </summary>
        public (string Text, string Tooltip, HelpBoxMessageType Type)? Message
        {
            get
            {
                var inputs = (_host.Failure, ShowsNoView, Kind, _host.WasRemoved, _host.RemovalReason,
                    Kind == ViewKind.Analysis && !_views.AnyInCategory(ViewportViews.Analysis), _host.Slots.Message);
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
            var message = _host.Failure != null ? (_host.Failure, HelpBoxMessageType.Error)
                : ShowsNoView ? (EmptyViewText(), HelpBoxMessageType.Info)
                : _host.Slots.Message;
            if (message is not { } shown)
                return null;

            var lines = shown.Text.Split('\n');
            if (lines.Length <= MessageLinesShown)
                return (shown.Text, null, shown.Type);

            var kept = MessageLinesShown - 1;
            return ($"{string.Join("\n", lines.Take(kept))}\nand {lines.Length - kept} more", shown.Text,
                shown.Type);
        }

        // How far the data of the view shown is generated, after a separator, e.g. " · 45 %"; empty once complete.
        private string ProgressText => _host.Slots.Progress is { } progress
            ? $" · {Mathf.FloorToInt(progress.Value * 100)} %"
            : "";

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

        /// <summary>State saved with the layout: the aspect ratio and the view with its display settings. A viewport
        /// always opens on the main camera.</summary>
        public string SaveState()
        {
            return JsonUtility.ToJson(new State
            {
                aspect = Aspect, viewKind = Kind.ToString(), viewId = View?.Id, viewState = _host.SaveState()
            });
        }

        /// <summary>Updates the view shown for the frame about to render, see <see cref="ViewportViewHost.Update"/>.
        /// </summary>
        public void Update(in ViewportFrame frame)
        {
            _host.Update(frame);
            // The view's update tells how far its data is generated, which the title shows: told again once that
            // changes only, as the title is a string built. The other changes are told as they happen.
            var progress = _host.Slots.Progress is { } shown ? Mathf.FloorToInt(shown.Value * 100) : (int?)null;
            if (progress != _tabProgress)
                RefreshTitle();
        }

        public void Dispose()
        {
            _host.Closed -= OnViewClosed;
            _views.Changed -= OnViewsChanged;
            _host.Dispose();
            _views.Remove(this);
        }

        private static ViewKind KindOf(IViewportView view) =>
            (ViewKind)Math.Max(0, Array.IndexOf(KindCategories, view.Category));

        private static string Shortened(string name) => name.Length <= MaxShortNameLength
            ? name
            : name[..(MaxShortNameLength - 1)].TrimEnd() + "…";

        private void Show(ViewKind kind, IViewportView view)
        {
            Kind = kind;
            if (view == null || view != _host.View)
            {
                if (_host.View != null)
                    _viewStates[_host.View.Id] = _host.SaveState();
                _host.Show(view, view != null && _viewStates.TryGetValue(view.Id, out var state) ? state : null);
            }

            if (view != null)
                _lastShown[kind] = view;

            ViewChanged();
        }

        // A view that threw is replaced by the render; one removed by its kind's empty state.
        private void OnViewClosed()
        {
            if (_host.Failure != null)
                Kind = ViewKind.Rgb;

            ViewChanged();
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
            _tabProgress = _host.Slots.Progress is { } progress ? Mathf.FloorToInt(progress.Value * 100) : null;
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

        private string EmptyViewText()
        {
            var label = ViewChoiceLabels[(int)Kind];
            var noResults = Kind == ViewKind.Analysis && ViewsOf(ViewKind.Analysis).Count == 0;
            if (_host.WasRemoved)
                return $"{_host.RemovalReason ?? $"{label} deleted."} " +
                       (noResults ? "Generate one from Window ▸ Analysis." : $"Choose another in {label}.");
            if (!noResults)
                return $"No {label.ToLowerInvariant()} shown. Choose one in {label}.";
            return "No result to show. Generate one from Window ▸ Analysis.";
        }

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

            _viewStates[saved.ViewId] = saved.ViewState;
            var view = _views.Find(saved.ViewId);
            if (view != null)
                _lastShown[KindOf(view)] = view;

            if (Kind != ViewKind.Rgb)
                _host.Restore(saved.ViewId, saved.ViewState);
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
