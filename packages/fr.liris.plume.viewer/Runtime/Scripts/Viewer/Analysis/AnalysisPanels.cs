using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer
{
    /// <summary>
    /// The analyses of the viewer, each with its panel: every public <see cref="Analysis{TParameters,TResult}"/> of the
    /// assemblies loaded, the viewer's and its addons', with no list to add them to. Each is created once the main
    /// window opens, and set up for the record once it is loaded.
    /// </summary>
    internal sealed class AnalysisPanels : IDisposable
    {
        private readonly Player.Player _player;
        private readonly List<AnalysisPanel> _panels;
        private bool _opened;

        public AnalysisPanels(Player.Player player) : this(player, Find())
        {
        }

        /// <param name="types">The analyses to create, subclasses of
        /// <see cref="Analysis{TParameters,TResult}"/>.</param>
        internal AnalysisPanels(Player.Player player, IEnumerable<Type> types)
        {
            _player = player;
            _panels = types.Select(type => (IPanelAnalysis)Activator.CreateInstance(type))
                .OrderBy(analysis => analysis.Order).ThenBy(analysis => analysis.Title, StringComparer.Ordinal)
                .Select(analysis => analysis.CreatePanel(player))
                .ToList();
        }

        /// <summary>The titles of the analyses, in the order of the Window menu.</summary>
        public IEnumerable<string> Titles => _panels.Select(panel => panel.Title);

        /// <returns>The panel of the analysis of that title, or null.</returns>
        public AnalysisPanel PanelOf(string title) => _panels.FirstOrDefault(panel => panel.Title == title);

        /// <summary>Refreshes the panels, every fixed frame: once the record is loaded, they are set up for it first.
        /// </summary>
        public void Refresh()
        {
            if (!_opened && _player.IsRecordLoaded)
                Open(_player.Record.FullRange);

            if (!_opened)
                return;

            foreach (var panel in _panels)
                panel.Refresh();
        }

        /// <summary>Sets the panels up for the record loaded, of this duration in nanoseconds.</summary>
        internal void Open(TimeRange fullRange)
        {
            _opened = true;
            foreach (var panel in _panels)
                panel.Open(fullRange);
        }

        /// <summary>Cancels the generation running, if any, and releases the results, e.g. once the viewer closes.
        /// </summary>
        public void Dispose()
        {
            foreach (var panel in _panels)
                panel.Dispose();
        }

        /// <summary>
        /// The public analyses, not abstract, of the assemblies loaded that reference the viewer: each built-in
        /// analysis' own, and the addons'. An internal one, e.g. of a test, is left out.
        /// </summary>
        internal static IEnumerable<Type> Find()
        {
            var viewerName = typeof(AnalysisPanels).Assembly.GetName().Name;
            return AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic &&
                                   assembly.GetReferencedAssemblies().Any(name => name.Name == viewerName))
                .SelectMany(assembly => assembly.GetExportedTypes())
                .Where(type => !type.IsAbstract && !type.ContainsGenericParameters &&
                               typeof(IPanelAnalysis).IsAssignableFrom(type));
        }
    }
}
