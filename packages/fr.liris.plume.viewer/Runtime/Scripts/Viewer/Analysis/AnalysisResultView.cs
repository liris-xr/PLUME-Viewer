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
    /// same view while it is generated, showing its progress only, and once complete, showing it.
    /// </summary>
    public sealed class AnalysisResultView : IViewportView
    {
        private readonly Action _cancelGeneration;
        private readonly Func<float> _progress;
        private string _customName;

        /// <param name="result">The result, or null while it is generated (see <see cref="Result"/>).</param>
        /// <param name="cancelGeneration">Cancels the generation of the result, while it is generated.</param>
        /// <param name="progress">How much of the generation is done, from 0 to 1, while it is generated.</param>
        public AnalysisResultView(AnalysisModuleResult result, ResultDescription description,
            Action cancelGeneration = null, Func<float> progress = null)
        {
            Result = result;
            Description = description;
            _cancelGeneration = cancelGeneration;
            _progress = progress;
            Created = DateTime.Now;
            // Of this session only: results are not saved with the record.
            Id = $"analysis/{Guid.NewGuid():N}";
        }

        /// <summary>The result shown, null while it is generated: set once complete.</summary>
        public AnalysisModuleResult Result { get; internal set; }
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
        public IReadOnlyList<string> Warnings => Result?.Warnings ?? Array.Empty<string>();

        /// <summary>Whether a viewport can show the results of this type, rather than their values only (see
        /// <see cref="AnalysisModuleResult.TableOf"/>): their view is then listed and offered in "Show in".</summary>
        public static bool CanShow(AnalysisModuleResult result) => CanShow(result.GetType());

        /// <inheritdoc cref="CanShow(AnalysisModuleResult)"/>
        public static bool CanShow(Type resultType) =>
            typeof(IHeatmapSource).IsAssignableFrom(resultType) ||
            typeof(IShownInViewports).IsAssignableFrom(resultType) || AnalysisModuleResult.HasDataSets(resultType);

        public IViewportViewInstance Show(ViewportSlots slots, string savedState) =>
            new ShowingProgress(this, slots, savedState);

        // The view of a result, with its caption: how far the result is generated, then the result once complete.
        private sealed class ShowingProgress : IViewportViewInstance
        {
            private readonly AnalysisResultView _view;
            private readonly ViewportSlots _slots;
            private readonly string _savedState;
            private IViewportViewInstance _shown;

            public ShowingProgress(AnalysisResultView view, ViewportSlots slots, string savedState)
            {
                _view = view;
                _slots = slots;
                _savedState = savedState;
                ShowResult();
            }

            public void Update(in ViewportFrame frame)
            {
                _slots.Caption = _view.Caption;
                _slots.Progress = _view.Result == null && _view._progress != null
                    ? new ViewportProgress(_view._progress(), _view._cancelGeneration)
                    : null;
                ShowResult();
                _shown?.Update(frame);
            }

            // Once the result is complete, its view: its heatmap, its settings remembered per type of result, or its own.
            private void ShowResult()
            {
                if (_shown != null || _view.Result is not { } result)
                    return;

                _shown = result.Shown switch
                {
                    IHeatmapSource heatmap => new HeatmapViewInstance(heatmap, _slots, _savedState,
                        result.GetType().Name),
                    IShownInViewports own => own.Show(_slots, _savedState),
                    _ => throw new NotSupportedException($"{result.GetType().Name} can't be shown in a viewport.")
                };
            }

            public string SaveState() => _shown?.SaveState() ?? _savedState;

            public void Dispose() => _shown?.Dispose();
        }
    }
}
