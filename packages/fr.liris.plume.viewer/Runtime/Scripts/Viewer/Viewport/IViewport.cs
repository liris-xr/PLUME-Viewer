namespace PLUME.Viewer
{
    /// <summary>
    /// A viewport as <see cref="ViewportViews"/> lists it: the kind of views it shows and the analysis layer over its
    /// render, which a new result's layer shows in. A <see cref="ViewportViewModel"/>, or a stand-in in tests.
    /// </summary>
    public interface IViewport
    {
        /// <summary>E.g. "Viewport 2".</summary>
        string Name { get; }

        /// <summary>The kind of views chosen in its View field.</summary>
        ViewKind Kind { get; }

        /// <summary>The analysis layer chosen over its render, null for none.</summary>
        AnalysisLayer Layer { get; }

        /// <summary>Shows <paramref name="layer"/> over its render, as chosen in its Analysis Layer field; null for
        /// none.</summary>
        void ShowLayer(AnalysisLayer layer);
    }
}
