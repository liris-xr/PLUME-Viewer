namespace PLUME.Viewer
{
    /// <summary>
    /// A viewport as <see cref="ViewportViews"/> lists it: the view it shows, which the analyses place their results
    /// in. A <see cref="Viewport"/>, or one without a player in tests.
    /// </summary>
    public interface IViewport
    {
        /// <summary>E.g. "Viewport 2".</summary>
        string Name { get; }

        /// <summary>The view shown, null for the render or none.</summary>
        IViewportView View { get; }

        /// <summary>The category of the views of the kind chosen in its View field, e.g.
        /// <see cref="ViewportViews.Analysis"/>; null for the render.</summary>
        string ViewCategory { get; }

        /// <summary>Shows <paramref name="view"/>, as chosen in the field of its kind.</summary>
        void Show(IViewportView view);
    }
}
