using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleWithResultsPresenter<TU, TV, TW> : MonoBehaviour
        where TU : AnalysisModuleWithResults<TV>
        where TV : AnalysisModuleResult
        where TW : AnalysisModuleWithResultsUI<TU, TV>
    {
        public Player.Player player;
        public TU module;
        public TW ui;

        // The module generating, and the results of this one shown when it started.
        private AnalysisModule _generatingModule;
        private readonly List<TV> _shownBeforeGeneration = new();
        private bool _visibleHeatmapBeforeGeneration;

        protected virtual void Start()
        {
            ui.RefreshTimeRangeLimits();
            ui.TimeRange.Reset();

            player.onVisibleHeatmapModuleChanged += OnVisibleHeatmapModuleChanged;
            player.onGeneratingModuleChanged += OnGeneratingModuleChanged;
        }

        protected virtual void OnDestroy()
        {
            if (player == null)
                return;

            player.onVisibleHeatmapModuleChanged -= OnVisibleHeatmapModuleChanged;
            player.onGeneratingModuleChanged -= OnGeneratingModuleChanged;
        }

        // The heatmap of another module, shown or being generated, would mix with the results of this one.
        protected virtual void OnVisibleHeatmapModuleChanged(AnalysisModule visibleModule)
        {
            HideResultsFor(visibleModule);
        }

        // Any generation hides the results, this module's too: they are shown again if it is cancelled or fails.
        private void OnGeneratingModuleChanged(AnalysisModule generatingModule)
        {
            if (generatingModule != null)
            {
                _generatingModule = generatingModule;
                _shownBeforeGeneration.Clear();
                _shownBeforeGeneration.AddRange(module.VisibleResults);
                _visibleHeatmapBeforeGeneration = player.GetVisibleHeatmapModule() == module;

                module.HideResults();
                ui.RefreshResults();
                return;
            }

            if (_generatingModule == null || _generatingModule.LastGenerationCompleted)
                return;

            _generatingModule = null;

            foreach (var result in _shownBeforeGeneration)
            {
                if (module.GetResultIndex(result) >= 0)
                    module.ShowResult(result);
            }

            if (_visibleHeatmapBeforeGeneration && _shownBeforeGeneration.Count > 0)
                player.SetVisibleHeatmapModule(module);

            ui.RefreshResults();
        }

        private void HideResultsFor(AnalysisModule otherModule)
        {
            if (otherModule == null || otherModule == module)
                return;

            module.HideResults();
            ui.RefreshResults();
        }

        /// <summary>
        /// The first input the module needs that is missing, as what to do, for the user, or null: generating waits for
        /// it, the button telling why. The module checks its inputs again once generating.
        /// </summary>
        protected abstract string MissingInput();

        // Generating is offered while no module generates, and once the inputs are complete, the first missing one
        // named above the button; the generation of this module shows its progress instead, and can be cancelled.
        protected virtual void FixedUpdate()
        {
            var generating = module.IsGenerating;
            var otherModuleGenerating = player.GetModuleGenerating() != null && player.GetModuleGenerating() != module;
            var missingInput = generating ? null
                : !player.IsRecordLoaded ? "Open a record to generate."
                : ui.TimeRange.EndTime < ui.TimeRange.StartTime
                    ? "The time range ends before it starts. Move the end after the start."
                : MissingInput();
            ui.GenerateButton.SetEnabled(!generating && !otherModuleGenerating && missingInput == null);
            ui.SetGenerationMessage(generating ? null
                : missingInput != null ? (missingInput, HelpBoxMessageType.Error)
                : module.GenerationMessage);
            ui.RefreshGeneration();

            if (ui.GeneratingPanel == null)
                return;

            ui.GenerateButton.style.display = generating ? DisplayStyle.None : DisplayStyle.Flex;
            ui.GeneratingPanel.style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;
            ui.CancelButton.SetEnabled(generating);

            if (generating)
                ui.GenerationProgressBar.value = module.GenerationProgress;
        }
    }
}