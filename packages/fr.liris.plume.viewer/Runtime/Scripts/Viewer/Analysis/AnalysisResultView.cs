using System;
using System.Collections.Generic;

namespace PLUME.Viewer
{
    /// <summary>
    /// A complete analysis' result, as a view the viewports list, under the name the user gave it or the default one,
    /// showing its first data set the viewports show (see <see cref="DataSet.Show"/>). Each further one has a view of
    /// its own, named after it, e.g. "Eye Gaze 1 · Fixations" (see <see cref="ShownIndex"/>).
    /// </summary>
    public sealed class AnalysisResultView : IViewportView
    {
        private string _customName;

        public AnalysisResultView(AnalysisResult result, ResultDescription description)
        {
            Result = result;
            Description = description;
            Created = DateTime.Now;
            // Of this session only: results are not saved with the record.
            Id = $"analysis/{Guid.NewGuid():N}";
        }

        /// <summary>The result shown.</summary>
        public AnalysisResult Result { get; }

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
        private int _shownIndex;
        private ResultDescription _description;
        private string _name;
        private string _caption;

        /// <summary>When the result was generated.</summary>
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
            ShownIndex > 0 && Result.ShownDataSets is var dataSets && ShownIndex < dataSets.Count
                ? $"{CustomName ?? Description.DefaultName} · {dataSets[ShownIndex].Name}"
                : CustomName ?? Description.DefaultName;

        /// <summary>Atop the viewports showing it: its name, followed by what it is generated from, e.g. "Position
        /// Heatmap 3 · Main → PB Ground · 0:00–0:19.7".</summary>
        public string Caption => _caption ??= $"{Name} · {Description.Summary}";

        public string Category => ViewportViews.Analysis;
        public IReadOnlyList<string> Warnings => Result.Warnings;

        /// <summary>Whether a viewport can show the result, rather than its tables only (see <see cref="DataSet.Show"/>):
        /// its view is then listed and offered to the analysis layers.</summary>
        public static bool CanShow(AnalysisResult result) => result.ShownDataSets.Count > 0;

        public IViewportViewInstance Show(ViewportSlots slots, string savedState) =>
            new ShowingDataSet(this, slots, savedState);

        // The view of the result's data set, its settings remembered per type of result, and per data set after its
        // first; with its caption.
        private sealed class ShowingDataSet : IViewportViewInstance
        {
            private readonly AnalysisResultView _view;
            private readonly ViewportSlots _slots;
            private readonly IViewportViewInstance _shown;

            public ShowingDataSet(AnalysisResultView view, ViewportSlots slots, string savedState)
            {
                _view = view;
                _slots = slots;
                var result = view.Result;
                var dataSets = result.ShownDataSets;
                if (view.ShownIndex >= dataSets.Count)
                    throw new NotSupportedException($"{result.GetType().Name} can't be shown in a viewport.");

                var dataSet = dataSets[view.ShownIndex];
                var kind = result.GetType().Name + (view.ShownIndex > 0 ? $"/{dataSet.Name}" : "");
                _shown = dataSet.Show(result, slots, savedState, kind);
            }

            public void Update(in ViewportFrame frame)
            {
                _slots.Caption = _view.Caption;
                _shown.Update(frame);
            }

            public string SaveState() => _shown.SaveState();

            public void Dispose() => _shown.Dispose();
        }
    }
}
