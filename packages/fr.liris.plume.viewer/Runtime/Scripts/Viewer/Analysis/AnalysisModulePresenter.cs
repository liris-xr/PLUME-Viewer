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

        // Generating is offered while no module generates, and once the projection receivers are picked (none would
        // receive anything); the generation of this module shows its progress instead, and can be cancelled.
        protected virtual void FixedUpdate()
        {
            var generating = module.IsGenerating;
            var otherModuleGenerating = player.GetModuleGenerating() != null && player.GetModuleGenerating() != module;
            var receiversMissing = ui.ProjectionReceiversField is { References: { Count: 0 } };
            ui.GenerateButton.SetEnabled(!generating && !otherModuleGenerating && !receiversMissing);
            ui.SetGenerationMessage(generating ? null : module.GenerationMessage);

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