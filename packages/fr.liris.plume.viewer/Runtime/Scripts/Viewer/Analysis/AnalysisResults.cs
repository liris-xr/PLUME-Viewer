using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// The results of an analysis, from the moment a generation completes one until it is deleted: each is numbered
    /// and named, its views listed for the analysis layers to stack (those of its data sets the viewports show, and of
    /// the visualizers drawing it), renamed, exported and deleted. Its analysis' panel draws the results, offers each
    /// new one to the layers and forwards the user's actions here.
    /// </summary>
    public sealed class AnalysisResults<TParameters, TResult> : IDisposable
        where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
    {
        private readonly Analysis<TParameters, TResult> _module;
        private readonly ViewportViews _views;
        private readonly Func<TResult, int, ResultDescription> _describe;
        private readonly Func<TResult, Func<string>, IReadOnlyList<IViewportView>> _visualize;
        private readonly Action<TResult> _closeVisualizers;
        private readonly List<TResult> _results = new();

        // The view of each result; listed by the viewports if they can show it.
        private readonly Dictionary<TResult, AnalysisResultView> _resultViews = new();

        // The views of the further data sets of each result the viewports show, after its first.
        private readonly Dictionary<TResult, List<AnalysisResultView>> _dataSetViews = new();

        // The views of the visualizers drawing each result.
        private readonly Dictionary<TResult, IReadOnlyList<IViewportView>> _visualizerViews = new();

        // Where each result was last exported, or why it was not.
        private readonly Dictionary<TResult, (string Text, string Destination, bool Failed)> _exports = new();

        /// <param name="describe">What a result is, for the user, given its number among the results, from 1.</param>
        /// <param name="visualize">Opens the visualizers drawing a result, given its name, as views; or null for none.
        /// </param>
        /// <param name="closeVisualizers">Closes those visualizers, as the result is deleted; or null for none.</param>
        public AnalysisResults(Analysis<TParameters, TResult> module, ViewportViews views,
            Func<TResult, int, ResultDescription> describe,
            Func<TResult, Func<string>, IReadOnlyList<IViewportView>> visualize = null,
            Action<TResult> closeVisualizers = null)
        {
            _module = module;
            _views = views;
            _describe = describe;
            _visualize = visualize;
            _closeVisualizers = closeVisualizers;
            _module.Generated += OnGenerated;
        }

        /// <summary>Raised once a result was added, deleted, renamed or exported.
        /// </summary>
        public event Action Changed;

        /// <summary>Raised once a generation completed a result, its views listed, after <see cref="Changed"/>.
        /// </summary>
        public event Action<TResult> Added;

        /// <summary>The complete results, in the order they were generated.</summary>
        public IReadOnlyList<TResult> All => _results;

        /// <summary>The view of a result, with its name.</summary>
        public AnalysisResultView ViewOf(TResult result) => _resultViews[result];

        /// <summary>The views of a result's data sets the viewports show: its own, of the first, then one per further
        /// data set.</summary>
        public IReadOnlyList<AnalysisResultView> ViewsOf(TResult result) =>
            new[] { _resultViews[result] }.Concat(_dataSetViews.GetValueOrDefault(result) ??
                                                   Enumerable.Empty<AnalysisResultView>()).ToList();

        /// <summary>The views of a result an analysis layer stacks: those of its data sets the viewports show, then
        /// those of the visualizers drawing it; none for a result of tables only.</summary>
        public IReadOnlyList<IViewportView> LayerViewsOf(TResult result) =>
            (AnalysisResultView.CanShow(result) ? ViewsOf(result) : Enumerable.Empty<IViewportView>())
            .Concat(_visualizerViews.GetValueOrDefault(result) ?? Array.Empty<IViewportView>()).ToList();

        /// <summary>What the last export of a result wrote, and where, or why it failed; null before any.</summary>
        public (string Text, string Destination, bool Failed)? ExportOf(TResult result) =>
            _exports.TryGetValue(result, out var export) ? export : null;

        /// <summary>Deletes a result: its visualizers are closed, its views leave every layer and the viewports
        /// showing them, then it is released. The next ones are numbered again.</summary>
        public void Delete(TResult result)
        {
            if (!_results.Remove(result))
                return;

            _closeVisualizers?.Invoke(result);

            foreach (var view in ViewsOf(result).Concat(_visualizerViews.GetValueOrDefault(result) ??
                                                         Array.Empty<IViewportView>()))
                _views.Remove(view);
            _resultViews.Remove(result);
            _dataSetViews.Remove(result);
            _visualizerViews.Remove(result);
            _exports.Remove(result);
            result.Release();
            Refresh();
        }

        /// <param name="name">The name the user gave it; empty for the default one.</param>
        public void Rename(TResult result, string name)
        {
            foreach (var view in ViewsOf(result))
                view.CustomName = name;
            Refresh();
        }

        /// <summary>Writes an export of a result, then keeps what was written where, or why it was not.</summary>
        /// <param name="write">Writes it, and returns what it wrote, before the destination, e.g. "Exported 12 files
        /// to".</param>
        public void Export(TResult result, string destination, Func<string> write)
        {
            var name = _resultViews[result].Name;
            try
            {
                _exports[result] = (write(), destination, false);
                Debug.Log($"Exported {name} to {destination}");
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                _exports[result] = ($"Export failed: {e.Message}", null, true);
                Debug.LogError($"{name} can't be exported to {destination}: {e.Message}");
            }

            Refresh();
        }

        /// <summary>Closes the results' visualizers, hides the results from the viewports and releases them, e.g. once
        /// the viewer closes.</summary>
        public void Dispose()
        {
            _module.Generated -= OnGenerated;
            foreach (var result in _results)
                _closeVisualizers?.Invoke(result);
            foreach (var view in _resultViews.Values.Concat(_dataSetViews.Values.SelectMany(views => views))
                         .Concat(_visualizerViews.Values.SelectMany(views => views)))
                _views.Remove(view);
            _resultViews.Clear();
            _dataSetViews.Clear();
            _visualizerViews.Clear();
            foreach (var result in _results)
                result.Release();
            _results.Clear();
        }

        // A generation completed: its result is added, its views listed.
        private void OnGenerated(TResult result)
        {
            _results.Add(result);
            var view = new AnalysisResultView(result, _describe(result, _results.Count));
            _resultViews[result] = view;
            if (AnalysisResultView.CanShow(result))
                _views.Add(view);

            var dataSetViews = Enumerable.Range(1, Math.Max(0, result.ShownDataSets.Count - 1))
                .Select(index => new AnalysisResultView(result, view.Description) { ShownIndex = index }).ToList();
            foreach (var dataSetView in dataSetViews)
                _views.Add(dataSetView);
            _dataSetViews[result] = dataSetViews;

            var visualizerViews = _visualize?.Invoke(result, () => view.Name) ?? Array.Empty<IViewportView>();
            foreach (var visualizerView in visualizerViews)
                _views.Add(visualizerView);
            _visualizerViews[result] = visualizerViews;

            Refresh();
            Added?.Invoke(result);
        }

        // Numbered again, e.g. once a result before them was deleted; the viewports then retitled.
        private void Refresh()
        {
            for (var i = 0; i < _results.Count; i++)
            {
                foreach (var view in ViewsOf(_results[i]))
                    view.Description = _describe(_results[i], i + 1);
            }

            _views.NotifyChanged();
            Changed?.Invoke();
        }
    }
}
