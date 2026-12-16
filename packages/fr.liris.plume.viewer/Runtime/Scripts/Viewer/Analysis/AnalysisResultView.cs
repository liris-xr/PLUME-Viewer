using System;
using System.Collections.Generic;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A result a viewport shows with a view of its own, e.g. a trajectory's lines and labels as annotations of the
    /// render (see <see cref="Annotations"/>), rather than as a heatmap (see <see cref="IHeatmapSource"/>).
    /// </summary>
    public interface IShownInViewports
    {
        /// <summary>Starts showing the result in one viewport: see <see cref="IViewportView.Show"/>.</summary>
        IViewportViewInstance Show(ViewportSlots slots, string savedState);
    }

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

        /// <summary>Updated by its <see cref="AnalysisResults{T}"/>, e.g. once results before it are deleted.</summary>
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

        /// <summary>E.g. "Position Heatmap 3", or the name the user gave it.</summary>
        public string Name => CustomName ?? Description.DefaultName;

        /// <summary>Atop the viewports showing it: its name, followed by what it is generated from, e.g. "Position
        /// Heatmap 3 · Main → PB Ground · 0:00–0:19.7".</summary>
        public string Caption => $"{Name} · {Description.Summary}";

        public string Category => ViewportViews.Analysis;
        public IReadOnlyList<string> Warnings => Result.Warnings;

        /// <summary>Whether a viewport can show <paramref name="result"/>, rather than its values only (see
        /// <see cref="AnalysisModuleResult.TableOf"/>): its view is then listed and offered in "Show in".</summary>
        public static bool CanShow(AnalysisModuleResult result) =>
            result is IHeatmapSource or IShownInViewports;

        public IViewportViewInstance Show(ViewportSlots slots, string savedState)
        {
            IViewportViewInstance shown = Result switch
            {
                IHeatmapSource heatmap => new HeatmapViewInstance(heatmap, slots, savedState),
                IShownInViewports own => own.Show(slots, savedState),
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
