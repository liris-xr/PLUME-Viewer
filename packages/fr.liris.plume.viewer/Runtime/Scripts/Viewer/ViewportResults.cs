using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Analysis;

namespace PLUME.Viewer
{
    /// <summary>
    /// The analyses' results the viewports can show, and the viewports open: the analyses' panels list their results
    /// here, each viewport in its Analysis view shows one of them.
    /// </summary>
    public static class ViewportResults
    {
        private static readonly List<(string Analysis, Func<IEnumerable<AnalysisModuleResult>> Results)> Sources =
            new();

        private static readonly List<PreviewPanel> OpenViewports = new();

        /// <summary>Raised once the results listed, the viewports open or the result one shows changed.</summary>
        public static event Action changed;

        /// <summary>Opens a viewport showing a result, set by the main window.</summary>
        internal static Action<IViewportResult> openNewViewport;

        /// <summary>The viewports open, in the order they were opened.</summary>
        public static IReadOnlyList<PreviewPanel> Viewports => OpenViewports;

        /// <summary>
        /// The results the viewports can show, by analysis, each named as its analysis' panel numbers it, e.g.
        /// "Position Heatmap #2".
        /// </summary>
        public static IEnumerable<(string Name, IViewportResult Result)> Results =>
            Sources.SelectMany(source => source.Results()
                .Select((result, index) => (Name: $"{source.Analysis} #{index + 1}", Result: result as IViewportResult))
                .Where(entry => entry.Result != null));

        /// <summary>Lists the results of an analysis, those that are <see cref="IViewportResult"/>s.</summary>
        /// <param name="analysis">The analysis' name, e.g. "Position Heatmap".</param>
        public static void AddSource(string analysis, Func<IEnumerable<AnalysisModuleResult>> results)
        {
            Sources.Add((analysis, results));
            NotifyChanged();
        }

        public static void RemoveSource(string analysis)
        {
            Sources.RemoveAll(source => source.Analysis == analysis);
            NotifyChanged();
        }

        /// <summary>The name of a result listed, e.g. "Position Heatmap #2", or null.</summary>
        public static string NameOf(IViewportResult result) =>
            Results.FirstOrDefault(entry => entry.Result == result).Name;

        /// <summary>Opens a viewport beside the others, showing <paramref name="result"/>.</summary>
        public static void OpenNewViewport(IViewportResult result)
        {
            openNewViewport?.Invoke(result);
        }

        /// <summary>Raises <see cref="changed"/>, e.g. once results were generated or deleted.</summary>
        public static void NotifyChanged()
        {
            changed?.Invoke();
        }

        internal static void Add(PreviewPanel viewport)
        {
            OpenViewports.Add(viewport);
            NotifyChanged();
        }

        internal static void Remove(PreviewPanel viewport)
        {
            OpenViewports.Remove(viewport);
            NotifyChanged();
        }
    }
}
