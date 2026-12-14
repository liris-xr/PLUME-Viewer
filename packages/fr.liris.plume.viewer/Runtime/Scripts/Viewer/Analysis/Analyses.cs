using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The analyses of the viewer, each with its panel: every public <see cref="AnalysisModule{TResult,TParameters}"/>
    /// of the assemblies loaded, the viewer's and its addons', with no list to add them to. Each is created under the
    /// player once the main window opens, and set up for the record once it is loaded.
    /// </summary>
    internal sealed class Analyses : IDisposable
    {
        private readonly Player.Player _player;
        private readonly List<AnalysisPanel> _panels;
        private bool _opened;

        public Analyses(Player.Player player) : this(player, Find())
        {
        }

        /// <param name="types">The analyses to create, subclasses of
        /// <see cref="AnalysisModule{TResult,TParameters}"/>.</param>
        internal Analyses(Player.Player player, IEnumerable<Type> types)
        {
            _player = player;
            _panels = types.Select(type =>
                {
                    var host = new GameObject(type.Name);
                    host.transform.SetParent(player.transform, false);
                    return (IPanelAnalysis)host.AddComponent(type);
                })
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
                Open(_player.Record.Duration);

            if (!_opened)
                return;

            foreach (var panel in _panels)
                panel.Refresh();
        }

        /// <summary>Sets the panels up for the record loaded, of this duration in nanoseconds.</summary>
        internal void Open(ulong duration)
        {
            _opened = true;
            foreach (var panel in _panels)
                panel.Open(duration);
        }

        public void Dispose()
        {
            foreach (var panel in _panels)
                panel.Dispose();
        }

        /// <summary>
        /// The public analyses, not abstract, of the assemblies loaded that can have some: the viewer's and those
        /// referencing it, e.g. an addon's. An internal one, e.g. of a test, is left out.
        /// </summary>
        internal static IEnumerable<Type> Find()
        {
            var viewer = typeof(Analyses).Assembly;
            var viewerName = viewer.GetName().Name;
            return AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => assembly == viewer || !assembly.IsDynamic &&
                    assembly.GetReferencedAssemblies().Any(name => name.Name == viewerName))
                .SelectMany(assembly => assembly.GetExportedTypes())
                .Where(type => !type.IsAbstract && !type.ContainsGenericParameters &&
                               typeof(IPanelAnalysis).IsAssignableFrom(type));
        }
    }
}
