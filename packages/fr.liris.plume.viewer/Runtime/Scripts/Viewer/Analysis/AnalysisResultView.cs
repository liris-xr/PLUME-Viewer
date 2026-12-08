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

        // shortcut: shows the render, the result's panel showing it in every viewport with its show button; drawn
        // per viewport once results are ported to the viewport redraw.
        public IViewportViewInstance Show(ViewportSlots slots, string savedState)
        {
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
