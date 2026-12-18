using System;
using System.Collections.Generic;

namespace PLUME.Viewer
{
    /// <summary>
    /// An analysis' result, as a view the viewports list, under the name the user gave it or the default one: the
    /// same view while it is generated, showing its progress only, and once complete, showing its first data set the
    /// viewports show (see <see cref="DataSet.Show"/>). Each further one has a view of its own, named after it, e.g.
    /// "Eye Gaze 1 · Fixations" (see <see cref="ShownIndex"/>).
    /// </summary>
    public sealed class AnalysisResultView : IViewportView
    {
        private readonly Action _cancelGeneration;
        private readonly Func<float> _progress;
        private string _customName;

        /// <param name="result">The result, or null while it is generated (see <see cref="Result"/>).</param>
        /// <param name="cancelGeneration">Cancels the generation of the result, while it is generated.</param>
        /// <param name="progress">How much of the generation is done, from 0 to 1, while it is generated.</param>
        public AnalysisResultView(AnalysisResult result, ResultDescription description,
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
        public AnalysisResult Result
        {
            get => _result;
            internal set => (_result, _name, _caption) = (value, null, null);
        }
        public string Id { get; }

        /// <summary>Which of its result's data sets the viewports show it shows: 0, the first, for the result's own
        /// view.</summary>
        public int ShownIndex
        {
            get => _shownIndex;
            internal set => (_shownIndex, _name, _caption) = (value, null, null);
        }

        /// <summary>Updated by its <see cref="AnalysisResults{T}"/>, e.g. once results before it are deleted.</summary>
        public ResultDescription Description
        {
            get => _description;
            set => (_description, _name, _caption) = (value, null, null);
        }

        // What Name and Caption are made of, and them once made: asked every frame by the viewports showing it, they
        // are made again only once one of these is set.
        private AnalysisResult _result;
        private int _shownIndex;
        private ResultDescription _description;
        private string _name;
        private string _caption;

        /// <summary>When the result started to be generated.</summary>
        public DateTime Created { get; }

        /// <summary>The name the user gave it, or null for <see cref="ResultDescription.DefaultName"/>; set empty, it
        /// is null again.</summary>
        public string CustomName
        {
            get => _customName;
            set => (_customName, _name, _caption) = (string.IsNullOrWhiteSpace(value) ? null : value.Trim(), null, null);
        }

        /// <summary>E.g. "Position Heatmap 3", or the name the user gave it; followed by its data set's for a further
        /// one, e.g. "Eye Gaze 1 · Fixations".</summary>
        public string Name => _name ??=
            ShownIndex > 0 && Result?.ShownDataSets is { } dataSets && ShownIndex < dataSets.Count
                ? $"{CustomName ?? Description.DefaultName} · {dataSets[ShownIndex].Name}"
                : CustomName ?? Description.DefaultName;

        /// <summary>Atop the viewports showing it: its name, followed by what it is generated from, e.g. "Position
        /// Heatmap 3 · Main → PB Ground · 0:00–0:19.7".</summary>
        public string Caption => _caption ??= $"{Name} · {Description.Summary}";

        public string Category => ViewportViews.Analysis;
        public IReadOnlyList<string> Warnings => Result?.Warnings ?? Array.Empty<string>();

        /// <summary>Whether a viewport can show the result, rather than its tables only (see <see cref="DataSet.Show"/>):
        /// its view is then listed and offered in "Show in".</summary>
        public static bool CanShow(AnalysisResult result) => result.ShownDataSets.Count > 0;

        /// <summary>Whether a viewport can show the results of this type, by the data sets it declares.</summary>
        public static bool CanShow(Type resultType) => AnalysisResult.HasShownDataSets(resultType);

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

            // Once the result is complete, the view of its data set, its settings remembered per type of result, and
            // per data set after its first.
            private void ShowResult()
            {
                if (_shown != null || _view.Result is not { } result)
                    return;

                var dataSets = result.ShownDataSets;
                if (_view.ShownIndex >= dataSets.Count)
                    throw new NotSupportedException($"{result.GetType().Name} can't be shown in a viewport.");

                var dataSet = dataSets[_view.ShownIndex];
                var kind = result.GetType().Name + (_view.ShownIndex > 0 ? $"/{dataSet.Name}" : "");
                _shown = dataSet.Show(result, _slots, _savedState, kind);
            }

            public string SaveState() => _shown?.SaveState() ?? _savedState;

            public void Dispose() => _shown?.Dispose();
        }
    }
}
