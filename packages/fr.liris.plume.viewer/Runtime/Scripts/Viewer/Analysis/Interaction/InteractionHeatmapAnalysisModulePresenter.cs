using System;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModulePresenter : MonoBehaviour
    {
        public Player.Player player;
        
        public string defaultInteractorsIds = "";
        public string defaultInteractablesIds = "";
        public InteractionType defaultInteractionType = InteractionType.Hover;

        public InteractionHeatmapAnalysisModule module;
        public InteractionHeatmapAnalysisModuleUI ui;

        public void Start()
        {
            ui.GenerateButton.clicked += OnClickGenerate;
            ui.InteractorsIdsTextField.value = defaultInteractorsIds;
            ui.InteractablesIdsTextField.value = defaultInteractablesIds;
            ui.InteractionTypeEnumField.value = defaultInteractionType;
            ui.InteractionTypeEnumField.FitInputToChoices();

            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;

            ui.RefreshTimeRangeLimits();
            ui.TimeRange.Reset();

            player.onVisibleHeatmapModuleChanged += OnVisibleHeatmapModuleChanged;
            player.onGeneratingModuleChanged += OnGeneratingModuleChanged;
        }

        private void OnDestroy()
        {
            if (player == null)
                return;

            player.onVisibleHeatmapModuleChanged -= OnVisibleHeatmapModuleChanged;
            player.onGeneratingModuleChanged -= OnGeneratingModuleChanged;
        }

        // TODO: remove, quick and dirty fix to prevent heatmap results to be visible while another type of heatmap is being shown
        private void OnVisibleHeatmapModuleChanged(AnalysisModule visibleModule)
        {
            if (visibleModule != null && visibleModule != module)
            {
                module.SetVisibleResult(null);
                ui.RefreshResults();
            }
        }

        // TODO: remove, quick and dirty fix to prevent heatmap results to be visible while another type of heatmap is being shown
        private void OnGeneratingModuleChanged(AnalysisModule generatingModule)
        {
            if (generatingModule != null && generatingModule != module)
            {
                module.SetVisibleResult(null);
                ui.RefreshResults();
            }
        }

        private void OnClickGenerate()
        {
            module.SetVisibleResult(null);

            var interactorsIds = ui.InteractorsIdsTextField.value.Trim().Split(",").Where(s => s.Length > 0).Select(Guid.Parse).ToArray();
            var interactablesIds =
                ui.InteractablesIdsTextField.value.Trim().Split(",").Where(s => s.Length > 0).Select(Guid.Parse).ToArray();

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

            ui.GenerateButton.text = "Generating...";
            ui.GenerateButton.SetEnabled(false);

            var onFinishCallback = new Action<InteractionHeatmapAnalysisResult>(result =>
            {
                ui.GenerateButton.text = "Generate";
                ui.GenerateButton.SetEnabled(true);
                module.AddResult(result);
                module.SetVisibleResult(result);

                if (player.GetVisibleHeatmapModule() != module)
                {
                    player.SetVisibleHeatmapModule(module);
                }

                ui.RefreshResults();
            });

            module.GenerateHeatmap(player.Record, generationParameters, onFinishCallback);
        }

        public void FixedUpdate()
        {
            // TODO: remove, quick and dirty fix to prevent heatmap results to be visible while another type of heatmap is being generated
            var otherModuleGenerating = player.GetModuleGenerating() != null && player.GetModuleGenerating() != module;
            ui.GenerateButton.SetEnabled(!otherModuleGenerating);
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