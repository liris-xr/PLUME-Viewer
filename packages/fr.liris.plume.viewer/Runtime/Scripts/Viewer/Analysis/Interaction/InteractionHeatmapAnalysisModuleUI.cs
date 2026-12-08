using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModuleUI : AnalysisModuleWithResultsUI<InteractionHeatmapAnalysisModule,
        InteractionHeatmapAnalysisResult>
    {
        public ObjectPickerField InteractorsField { get; private set; }
        public ObjectPickerField InteractablesField { get; private set; }
        public EnumField InteractionTypeEnumField { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            InteractorsField = Options.Q<ObjectPickerField>("interactors");
            InteractablesField = Options.Q<ObjectPickerField>("interactables");
            InteractionTypeEnumField = Options.Q<EnumField>("interaction-type");
        }

        protected override bool IsShown(InteractionHeatmapAnalysisResult result)
        {
            return module.GetVisibleResult() == result;
        }

        protected override void BindResultEntry(VisualElement resultEntry, InteractionHeatmapAnalysisResult result)
        {
            var parameters = result.GenerationParameters;
            ShowObjects(resultEntry.Q("interactors").Q<Label>("value"), parameters.InteractorsIds);
            var interactables = resultEntry.Q("interactables").Q<Label>("value");
            if (parameters.InteractablesIds.Length == 0)
                interactables.text = "All";
            else
                ShowObjects(interactables, parameters.InteractablesIds);
            resultEntry.Q("interaction-type").Q<Label>("value").text = parameters.InteractionType.ToString();
            resultEntry.Q("max-value").Q<Label>("value").text = $"{result.MaxInteractionCount} interactions";
            resultEntry.Q("start-time").Q<Label>("value").text = FormatTime(parameters.StartTime);
            resultEntry.Q("end-time").Q<Label>("value").text = FormatTime(parameters.EndTime);
        }

        public override string GetTitle()
        {
            return "Interaction Heatmap";
        }
    }
}