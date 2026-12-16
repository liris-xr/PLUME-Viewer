using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The results of an analysis, from the moment a generation completes one until it is deleted: each is numbered
    /// and named, listed by the viewports and shown where a new result goes, renamed, exported and deleted. While a
    /// generation runs, its view shows its progress there; once it completes, its result, else the viewports tell why
    /// and show again the results it replaced. Its analysis' panel draws the results and forwards the user's actions
    /// here.
    /// </summary>
    public sealed class AnalysisResults<TParameters, TResult> : IDisposable
        where TParameters : AnalysisParameters, new() where TResult : AnalysisModuleResult
    {
        private readonly Analysis<TParameters, TResult> _module;
        private readonly ViewportViews _views;
        private readonly Func<TResult, int, ResultDescription> _describe;
        private readonly List<TResult> _results = new();

        // The view of each result; listed by the viewports if they can show it.
        private readonly Dictionary<TResult, AnalysisResultView> _resultViews = new();

        // Where each result was last exported, or why it was not.
        private readonly Dictionary<TResult, (string Text, string Destination, bool Failed)> _exports = new();

        // The view of the generation running, showing its progress, and the views of this analysis it replaced in
        // viewports, shown again if it ends without a result.
        private AnalysisResultView _generating;
        private readonly List<(IViewport Viewport, IViewportView Replaced)> _replaced = new();

        /// <param name="describe">What a result is, for the user, given its number among the results, from 1.</param>
        public AnalysisResults(Analysis<TParameters, TResult> module, ViewportViews views,
            Func<TResult, int, ResultDescription> describe)
        {
            _module = module;
            _views = views;
            _describe = describe;
            _module.Started += OnStarted;
            _module.Generated += OnGenerated;
            _module.Discarded += OnDiscarded;
        }

        /// <summary>Raised once a result was added, deleted, renamed or exported.
        /// </summary>
        public event Action Changed;

        /// <summary>The complete results, in the order they were generated.</summary>
        public IReadOnlyList<TResult> All => _results;

        /// <summary>The view of a result, with its name.</summary>
        public AnalysisResultView ViewOf(TResult result) => _resultViews[result];

        /// <summary>What the last export of a result wrote, and where, or why it failed; null before any.</summary>
        public (string Text, string Destination, bool Failed)? ExportOf(TResult result) =>
            _exports.TryGetValue(result, out var export) ? export : null;

        /// <summary>Deletes a result: the viewports showing it hide it, then it is released. The next ones are
        /// numbered again.</summary>
        public void Delete(TResult result)
        {
            if (!_results.Remove(result))
                return;

            _views.Remove(_resultViews[result]);
            _resultViews.Remove(result);
            _exports.Remove(result);
            result.Release();
            Refresh();
        }

        /// <param name="name">The name the user gave it; empty for the default one.</param>
        public void Rename(TResult result, string name)
        {
            _resultViews[result].CustomName = name;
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

        /// <summary>Hides the results from the viewports and releases them, e.g. once the viewer closes.</summary>
        public void Dispose()
        {
            _module.Started -= OnStarted;
            _module.Generated -= OnGenerated;
            _module.Discarded -= OnDiscarded;
            if (_generating != null)
                _views.Remove(_generating);
            _generating = null;
            foreach (var view in _resultViews.Values)
                _views.Remove(view);
            _resultViews.Clear();
            foreach (var result in _results)
                result.Release();
            _results.Clear();
        }

        // A generation started: its view shows its progress where a new result goes.
        private void OnStarted()
        {
            if (!AnalysisResultView.CanShow(typeof(TResult)))
                return;

            _generating = new AnalysisResultView(null, _describe(null, _results.Count + 1), _module.CancelGeneration,
                () => _module.Progress);
            _views.Add(_generating);
            ShowNew(_generating);
            Refresh();
        }

        // A generation completed: its result is added, and shown, in its view if it had one.
        private void OnGenerated(TResult result)
        {
            _results.Add(result);
            var view = _generating ?? new AnalysisResultView(result, _describe(result, _results.Count),
                _module.CancelGeneration);
            view.Result = result;
            _resultViews[result] = view;
            if (_generating == null && AnalysisResultView.CanShow(result))
            {
                _views.Add(view);
                ShowNew(view);
            }

            _generating = null;
            _replaced.Clear();
            Refresh();
        }

        // A generation ended without a result: the viewports showing its view hide it and tell why, e.g. "Position
        // Heatmap 2 was cancelled."; those it was shown in instead of other results show them again, if they show
        // nothing else since.
        private void OnDiscarded()
        {
            if (_generating == null)
                return;

            var reason = _module.Status == AnalysisStatus.Failed
                ? $"{_generating.Name} failed: {_module.Error}"
                : $"{_generating.Name} was cancelled.";
            _views.Remove(_generating, reason);
            foreach (var (viewport, replaced) in _replaced)
            {
                if (_views.Viewports.Contains(viewport) && viewport.View == null && _views.All.Contains(replaced))
                    viewport.Show(replaced);
            }

            _generating = null;
            _replaced.Clear();
            Refresh();
        }

        // A new result shows where ViewportViews.PlacesOfNewResult says, else in a new viewport.
        // The analysis' results are its own, not those of its type: e.g. the eye gaze heatmap's are of two types.
        private void ShowNew(AnalysisResultView view)
        {
            var viewports = _views.Viewports.ToList();
            var places = ViewportViews.PlacesOfNewResult(
                viewports.Select(viewport => (viewport.View, viewport.ViewCategory)).ToList(),
                shown => shown is AnalysisResultView resultView && _resultViews.ContainsValue(resultView));
            foreach (var viewport in places.Select(index => viewports[index]))
            {
                if (viewport.View is AnalysisResultView shown)
                    _replaced.Add((viewport, shown));
                viewport.Show(view);
            }

            if (places.Count == 0)
                _views.OpenNewViewport(view);
        }

        // Numbered again, e.g. once a result before them was deleted; the viewports then retitled.
        private void Refresh()
        {
            for (var i = 0; i < _results.Count; i++)
                _resultViews[_results[i]].Description = _describe(_results[i], i + 1);
            if (_generating != null)
                _generating.Description = _describe(null, _results.Count + 1);

            _views.NotifyChanged();
            Changed?.Invoke();
        }
    }
}
