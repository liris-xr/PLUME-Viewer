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

        protected virtual void Start()
        {
            ui.RefreshTimeRangeLimits();
            ui.TimeRange.Reset();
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