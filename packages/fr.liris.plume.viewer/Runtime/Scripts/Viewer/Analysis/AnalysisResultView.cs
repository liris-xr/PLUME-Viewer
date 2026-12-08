using System;
using PLUME.Viewer.Analysis.Trajectory;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// An analysis' result, as a view the viewports list, under the name the user gave it or the default one: the
    /// same view while it is generated, filling, and once complete.
    /// </summary>
    public sealed class AnalysisResultView : IViewportView
    {
        private readonly Action _cancelGeneration;
        private string _customName;

        /// <param name="cancelGeneration">Cancels the generation of the result, while it is generated.</param>
        public AnalysisResultView(AnalysisModuleResult result, ResultDescription description,
            Action cancelGeneration = null)
        {
            Result = result;
            Description = description;
            _cancelGeneration = cancelGeneration;
            Created = DateTime.Now;
            // Of this session only: results are not saved with the record.
            Id = $"analysis/{Guid.NewGuid():N}";
        }

        public AnalysisModuleResult Result { get; }
        public string Id { get; }

        /// <summary>Updated by its analysis' panel, e.g. once results before it are deleted.</summary>
        public ResultDescription Description { get; set; }

        /// <summary>When the result started to be generated.</summary>
        public DateTime Created { get; }

        /// <summary>The name the user gave it, or null for <see cref="ResultDescription.DefaultName"/>; set empty, it
        /// is null again.</summary>
        public string CustomName
        {
            get => _customName;
            set => _customName = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>E.g. "Position · Main → PB Ground · 0:00–0:19.7", or the name the user gave it.</summary>
        public string Name => CustomName ?? Description.DefaultName;

        /// <summary>E.g. "Position #3", or the name the user gave it, cut short with an ellipsis: for a tab.</summary>
        public string ShortName => CustomName == null
            ? $"{Description.Kind} {Description.ShortId}"
            : CustomName.Length <= MaxShortNameLength
                ? CustomName
                : CustomName[..(MaxShortNameLength - 1)].TrimEnd() + "…";

        private const int MaxShortNameLength = 24;

        /// <summary>Atop the viewports showing it: its name, followed by its default one when renamed, which says
        /// what it is generated from.</summary>
        public string Caption => CustomName == null ? Name : $"{CustomName} · {Description.DefaultName}";

        public string Category => ViewportViews.Analysis;

        /// <summary>Whether a viewport can show <paramref name="result"/>, rather than its values only (see
        /// <see cref="AnalysisModuleResult.Table"/>): its view is then listed and offered in "Show in".</summary>
        public static bool CanShow(AnalysisModuleResult result) =>
            result is IHeatmapSource or TrajectoryAnalysisModuleResult;

        public IViewportViewInstance Show(ViewportSlots slots, string savedState)
        {
            IViewportViewInstance shown = Result switch
            {
                IHeatmapSource heatmap => new HeatmapViewInstance(heatmap, slots, savedState),
                TrajectoryAnalysisModuleResult trajectory => new TrajectoryViewInstance(trajectory, slots, savedState),
                _ => throw new NotSupportedException($"{Result.GetType().Name} can't be shown in a viewport.")
            };
            return new ShowingProgress(shown, this, slots);
        }

        // The view of a result, with its caption and how far the result is generated.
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
                _slots.Caption = _view.Caption;
                _slots.Progress = _view.Result.Progress is { } progress
                    ? new ViewportProgress(progress, _view._cancelGeneration)
                    : null;
                _shown.Update(frame);
            }

            public string SaveState() => _shown.SaveState();

            public void Dispose() => _shown.Dispose();
        }
    }
}
