using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element.Docking;
using PLUME.Viewer.Inspector;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// The panels of the main window. The hierarchy, analyses, visualizers, markers and timeline exist once, their
    /// contents moved between the dock area and a hidden store; inspectors and previews are created on demand.
    /// </summary>
    internal sealed class ViewerDockPanels : IDockPanelFactory, IDisposable
    {
        public const string Hierarchy = "Hierarchy";
        public const string Inspector = "Inspector";
        public const string Preview = "Preview";
        public const string PositionHeatmap = "Position Heatmap";
        public const string EyeGazeHeatmap = "Eye Gaze Heatmap";
        public const string InteractionHeatmap = "Interaction Heatmap";
        public const string Trajectory = "Trajectory";
        public const string Visualizers = "Visualizers";
        public const string Markers = "Markers";
        public const string Timeline = "Timeline";

        private const string IconsPath = "UI/Images/Dark/";

        public IReadOnlyList<DockPanelKind> Kinds { get; } = new[]
        {
            new DockPanelKind { Name = Hierarchy, Icon = IconsPath + "hierarchy" },
            new DockPanelKind { Name = Inspector, Icon = IconsPath + "inspector", Multiple = true },
            // Named "Preview" in saved layouts.
            new DockPanelKind { Name = Preview, Title = "Viewport", Icon = IconsPath + "preview", Multiple = true },
            Analysis(PositionHeatmap),
            Analysis(EyeGazeHeatmap),
            Analysis(InteractionHeatmap),
            Analysis(Trajectory),
            new DockPanelKind { Name = Visualizers, Icon = IconsPath + "visualizers", Scrollable = true },
            new DockPanelKind { Name = Markers, Icon = IconsPath + "marker" },
            new DockPanelKind { Name = Timeline, Icon = IconsPath + "timeline" }
        };

        // A saved layout's former "Analysis" panel, of all the analyses, is dropped as a kind that no longer exists.
        private static DockPanelKind Analysis(string name) => new()
            { Name = name, Family = "Analysis", Icon = IconsPath + "analysis", Scrollable = true };

        /// <summary>The previews open, updated every frame by the main window.</summary>
        public IReadOnlyCollection<Viewport> Previews => _previews.Values;

        private readonly MainWindowUI _ui;
        private readonly Player.Player _player;
        private readonly Dictionary<DockPanel, Viewport> _previews = new();
        private DockPanel _hierarchy;

        // The view the preview being opened shows.
        private IViewportView _openedView;

        public ViewerDockPanels(MainWindowUI ui, Player.Player player)
        {
            _ui = ui;
            _player = player;

            ViewerSelection.revealRequested += OnRevealRequested;
            player.Views.openNewViewport = OpenPreview;
        }

        // The previews' overlays render in hooks of their own: torn down with the viewer, e.g. on exiting play mode.
        public void Dispose()
        {
            ViewerSelection.revealRequested -= OnRevealRequested;
            _player.Views.openNewViewport = null;

            foreach (var preview in _previews.Values)
                preview.Dispose();
            _previews.Clear();
        }

        // Beside the other previews, showing the view.
        private void OpenPreview(IViewportView view)
        {
            _openedView = view;
            try
            {
                _ui.Dock.Open(Preview, Preview);
            }
            finally
            {
                _openedView = null;
            }
        }

        // Brings the hierarchy forward, wherever it is docked, to show a revealed object.
        private void OnRevealRequested(Guid _)
        {
            if (_hierarchy?.Tabs != null)
                _ui.Dock.Select(_hierarchy);
        }

        /// <summary>
        /// The preview in the middle, the hierarchy on the left, the inspector, position heatmap, visualizers and markers
        /// on the right, the timeline with the playback controls at the bottom.
        /// </summary>
        public static DockNode DefaultLayout(IDockPanelFactory factory)
        {
            DockTabs Tabs(params string[] kinds)
            {
                return new DockTabs(kinds.Select(kind => factory.Create(kind, null)).Where(p => p != null).ToArray());
            }

            var right = Tabs(Inspector, PositionHeatmap, Visualizers, Markers);
            right.Active = 1;

            var top = new DockSplit(false, 0, 280, Tabs(Hierarchy), new DockSplit(false, 1, 400, Tabs(Preview), right));
            return new DockSplit(true, 1, 260, top, Tabs(Timeline));
        }

        public DockPanel Create(string kind, string state)
        {
            var panel = kind switch
            {
                Hierarchy => _hierarchy = new DockPanel(kind, _ui.HierarchyContainer),
                PositionHeatmap or EyeGazeHeatmap or InteractionHeatmap or Trajectory =>
                    new DockPanel(kind, _ui.AnalysisPanel(kind)),
                Visualizers => new DockPanel(kind, _ui.VisualizersContainer),
                Markers => new DockPanel(kind, _ui.MarkersContainer),
                Timeline => new DockPanel(kind, _ui.TimelineContainer),
                Inspector => CreateInspector(state),
                Preview => CreatePreview(state),
                _ => null
            };

            if (panel != null)
                panel.Icon = Kinds.First(k => k.Name == kind).Icon;

            return panel;
        }

        public void Release(DockPanel panel)
        {
            if (_previews.Remove(panel, out var preview))
            {
                preview.Dispose();
                Viewport.ActivateIfNone(_previews.Values.FirstOrDefault());
            }
            else if (panel.Kind != Inspector)
            {
                _ui.PanelStore.Add(panel.Content);
            }
        }

        private DockPanel CreateInspector(string state)
        {
            var inspector = new InspectorPanel();
            var panel = new DockPanel(Inspector, inspector) { Lockable = true };

            if (Guid.TryParse(state, out var locked))
                inspector.Lock(locked);

            // Locked from its padlock or from its tab's menu.
            panel.lockChanged += isLocked =>
            {
                if (isLocked)
                    inspector.Lock(inspector.Inspected);
                else
                    inspector.Unlock();
            };
            inspector.lockChanged += isLocked =>
            {
                panel.Locked = isLocked;
                _ui.Dock.RequestSave();
            };
            panel.SaveState = () => inspector.IsLocked ? inspector.Inspected.ToString("N") : null;
            return panel;
        }

        private DockPanel CreatePreview(string state)
        {
            DockPanel panel = null;
            Viewport preview = null;
            preview = new Viewport(_player, state,
                () => _ui.Dock.ToggleMaximize(panel.Tabs), () => panel.Tabs != null && _ui.Dock.IsMaximized(panel.Tabs),
                () =>
                {
                    panel.Title = preview.Title;
                    panel.Tooltip = preview.TitleTooltip;
                    _ui.Dock.RequestSave();
                });
            panel = new DockPanel(Preview, preview.Root)
                { Title = preview.Title, Tooltip = preview.TitleTooltip, SaveState = preview.SaveState };
            _previews.Add(panel, preview);

            if (_openedView != null)
                preview.Show(_openedView);

            return panel;
        }
    }
}
