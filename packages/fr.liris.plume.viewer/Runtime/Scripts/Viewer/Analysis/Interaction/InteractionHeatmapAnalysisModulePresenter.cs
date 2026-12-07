using System;
using System.Linq;
using PLUME.Viewer.Pickers;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModulePresenter : AnalysisModuleWithResultsPresenter<
        InteractionHeatmapAnalysisModule, InteractionHeatmapAnalysisResult, InteractionHeatmapAnalysisModuleUI>
    {
        public string defaultInteractorsIds = "";
        public string defaultInteractablesIds = "";
        public InteractionType defaultInteractionType = InteractionType.Hover;

        protected override void Start()
        {
            base.Start();

            ui.GenerateButton.clicked += OnClickGenerate;
            ui.CancelButton.clicked += module.CancelGeneration;
            ui.InteractorsField.Hint = ObjectHints.Guids(defaultInteractorsIds);
            ui.InteractablesField.Hint = ObjectHints.Guids(defaultInteractablesIds);
            ui.InteractionTypeEnumField.value = defaultInteractionType;

            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;
        }

        protected override string MissingInput() =>
            ui.InteractorsField.References.Count == 0 ? "Add at least one interactor to generate." : null;

        private void OnClickGenerate()
        {
            var interactorsIds = ui.InteractorsField.References.ToArray();
            var interactablesIds =
                ui.InteractablesField.References.ToArray();

            var interactionType = (InteractionType)ui.InteractionTypeEnumField.value;
            var startTime = ui.TimeRange.StartTime;
            var endTime = ui.TimeRange.EndTime;

            var generationParameters = new InteractionAnalysisModuleParameters
            {
                InteractorsIds = interactorsIds,
                InteractablesIds = interactablesIds,
                InteractionType = interactionType,
                StartTime = startTime,
                EndTime = endTime
            };

            var onFinishCallback = new Action<InteractionHeatmapAnalysisResult>(result =>
            {
                module.AddResult(result);
                module.SetVisibleResult(result);

                if (player.GetVisibleHeatmapModule() != module)
                {
                    player.SetVisibleHeatmapModule(module);
                }

                ui.RefreshResults();
            });

            module.Generate(module.GenerateHeatmap(player.Record, generationParameters, onFinishCallback));
        }

        private void OnClickDeleteResult(InteractionHeatmapAnalysisResult result)
        {
            if (module.GetVisibleResult() == result && player.GetVisibleHeatmapModule() == module)
            {
                player.SetVisibleHeatmapModule(null);
            }

            module.RemoveResult(result);
            ui.RefreshResults();
        }

        private void OnToggleResultVisibility(InteractionHeatmapAnalysisResult result, bool visible)
        {
            // Disable show/hide when generating
            if (player.GetModuleGenerating() == null)
            {
                if (visible)
                {
                    module.SetVisibleResult(result);

                    if (player.GetVisibleHeatmapModule() != module)
                    {
                        player.SetVisibleHeatmapModule(module);
                    }
                }
                else if (module.GetVisibleResult() == result)
                {
                    module.SetVisibleResult(null);

                    if (player.GetVisibleHeatmapModule() == module)
                    {
                        player.SetVisibleHeatmapModule(null);
                    }
                }
            }

            ui.RefreshResults();
        }
    }
}