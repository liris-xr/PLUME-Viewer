using System;

namespace PLUME.Viewer.Analysis
{
    /// <summary>An analysis' result, as a view the viewports list, named as its analysis' panel numbers it.</summary>
    public sealed class AnalysisResultView : IViewportView
    {
        public AnalysisResultView(AnalysisModuleResult result, string name)
        {
            Result = result;
            Name = name;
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
                return new MeshHeatmapViewInstance(heatmap, slots, savedState);

            // shortcut: shows the render, the result's panel showing it in the scene for every viewport with its show
            // button; step 4 draws the interaction heatmaps and the trajectories per viewport too.
            slots.HidesOutline = true;
            return new RenderInstance();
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
