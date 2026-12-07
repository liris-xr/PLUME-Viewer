using System;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// An analysis' result, as a view the viewports list, named as its analysis' panel numbers it: the same view while
    /// it is generated, filling, and once complete.
    /// </summary>
    public sealed class AnalysisResultView : IViewportView
    {
        private readonly Action _cancelGeneration;

        /// <param name="cancelGeneration">Cancels the generation of the result, while it is generated.</param>
        public AnalysisResultView(AnalysisModuleResult result, string name, Action cancelGeneration = null)
        {
            Result = result;
            Name = name;
            _cancelGeneration = cancelGeneration;
            // Of this session only: results are not saved with the record.
            Id = $"analysis/{Guid.NewGuid():N}";
        }

        public AnalysisModuleResult Result { get; }
        public string Id { get; }

        /// <summary>E.g. "Position Heatmap #2", numbered again as results are deleted.</summary>
        public string Name { get; set; }

        public string Category => ViewportViews.Analysis;

        public IViewportViewInstance Show(ViewportSlots slots, string savedState)
        {
            if (Result is MeshHeatmapResult heatmap)
                return new ShowingProgress(new MeshHeatmapViewInstance(heatmap, slots, savedState), this, slots);

            // shortcut: shows the render, the result's panel showing it in the scene for every viewport with its show
            // button; step 4 draws the interaction heatmaps and the trajectories per viewport too.
            slots.HidesOutline = true;
            return new RenderInstance();
        }

        // The view of a result, with how far the result is generated.
        private sealed class ShowingProgress : IViewportViewInstance
        {
            private readonly IViewportViewInstance _shown;
            private readonly AnalysisResultView _view;
            private readonly ViewportSlots _slots;

            public ShowingProgress(IViewportViewInstance shown, AnalysisResultView view, ViewportSlots slots)
            {
                _shown = shown;
                _view = view;
                _slots = slots;
            }

            public void Update(in ViewportFrame frame)
            {
                _slots.Progress = _view.Result.Progress is { } progress
                    ? new ViewportProgress(progress, _view._cancelGeneration)
                    : null;
                _shown.Update(frame);
            }

            public string SaveState() => _shown.SaveState();

            public void Dispose() => _shown.Dispose();
        }

        private sealed class RenderInstance : IViewportViewInstance
        {
            public void Update(in ViewportFrame frame)
            {
            }

            public string SaveState() => null;

            public void Dispose()
            {
            }
        }
    }
}
