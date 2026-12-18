using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer
{
    /// <summary>
    /// The views the viewports can show, and the viewports open, owned by the player: buffers are listed from the
    /// start, analyses list their results as they are generated and deleted.
    /// </summary>
    public sealed class ViewportViews
    {
        /// <summary>The category of the buffer views.</summary>
        public const string Buffers = "Buffers";

        /// <summary>The category of the analyses' results.</summary>
        public const string Analysis = "Analysis";

        private readonly List<IViewportView> _views;
        private readonly List<IViewport> _viewports = new();

        public ViewportViews(IEnumerable<IViewportView> views)
        {
            _views = views.ToList();
        }

        /// <summary>Raised once the views listed, their names, the viewports open or the view one shows changed.
        /// </summary>
        public event Action Changed;

        /// <summary>Raised when a view is removed, with why for the user or null, before <see cref="Changed"/>: the
        /// viewports showing it hide it.</summary>
        public event Action<IViewportView, string> Removed;

        /// <summary>Opens a viewport showing a view, set by the main window.</summary>
        internal Action<IViewportView> openNewViewport;

        public IReadOnlyList<IViewportView> All => _views;

        /// <summary>The viewports open, in the order they were opened.</summary>
        public IReadOnlyList<IViewport> Viewports => _viewports;

        public IEnumerable<IViewportView> InCategory(string category) => _views.Where(v => v.Category == category);

        /// <summary>Whether a view of the category is open, without allocating, e.g. for what is asked every frame.
        /// </summary>
        public bool AnyInCategory(string category)
        {
            foreach (var view in _views)
            {
                if (view.Category == category)
                    return true;
            }

            return false;
        }

        /// <returns>The view of that id, or null.</returns>
        public IViewportView Find(string id) => id == null ? null : _views.FirstOrDefault(v => v.Id == id);

        public void Add(IViewportView view)
        {
            _views.Add(view);
            NotifyChanged();
        }

        /// <param name="why">Why it was removed, e.g. "Generation cancelled.", told by the viewports that showed it;
        /// null for a deletion.</param>
        public void Remove(IViewportView view, string why = null)
        {
            if (!_views.Remove(view))
                return;

            Removed?.Invoke(view, why);
            NotifyChanged();
        }

        /// <summary>Opens a viewport beside the others, showing <paramref name="view"/>.</summary>
        public void OpenNewViewport(IViewportView view) => openNewViewport?.Invoke(view);

        /// <summary>
        /// Where a new result shows: in the viewports showing a result of the same analysis, else in the first one in
        /// the Analysis view showing no result; in none, for a new viewport to open, when there is neither.
        /// </summary>
        /// <param name="viewports">The view each viewport shows, and the category of views it is set to, null for the
        /// render.</param>
        /// <returns>The indices of the viewports.</returns>
        internal static List<int> PlacesOfNewResult(IReadOnlyList<(IViewportView View, string Category)> viewports,
            Func<IViewportView, bool> isOfSameAnalysis)
        {
            var places = Enumerable.Range(0, viewports.Count)
                .Where(i => viewports[i].View != null && isOfSameAnalysis(viewports[i].View)).ToList();
            if (places.Count > 0)
                return places;

            var empty = Enumerable.Range(0, viewports.Count)
                .Where(i => viewports[i].View == null && viewports[i].Category == Analysis);
            return empty.Take(1).ToList();
        }

        /// <summary>Raises <see cref="Changed"/>, e.g. once views were renamed.</summary>
        public void NotifyChanged() => Changed?.Invoke();

        internal void Add(IViewport viewport)
        {
            _viewports.Add(viewport);
            NotifyChanged();
        }

        internal void Remove(IViewport viewport)
        {
            _viewports.Remove(viewport);
            NotifyChanged();
        }
    }
}
