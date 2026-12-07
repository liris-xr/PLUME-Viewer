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

        protected override (ulong StartTime, ulong EndTime, string Outcome) SummaryOf(
            InteractionHeatmapAnalysisResult result) =>
            (result.GenerationParameters.StartTime, result.GenerationParameters.EndTime,
                $"Max interactions: {result.MaxInteractionCount}");

        protected override void BindResultEntry(VisualElement resultEntry, InteractionHeatmapAnalysisResult result)
        {
            var parameters = result.GenerationParameters;
            var allInteractables = parameters.InteractablesIds.Length == 0;
            resultEntry.Q<Label>("result-source").text =
                $"{Brief(parameters.InteractorsIds, "interactors")} → " +
                (allInteractables ? "all interactables" : Brief(parameters.InteractablesIds, "interactables"));
            ShowObjects(resultEntry.Q("interactors").Q<Label>("value"), parameters.InteractorsIds);
            var interactables = resultEntry.Q("interactables").Q<Label>("value");
            if (allInteractables)
                interactables.text = "All";
            else
                ShowObjects(interactables, parameters.InteractablesIds);
            resultEntry.Q("interaction-type").Q<Label>("value").text = parameters.InteractionType.ToString();
        }

        public override string GetTitle()
        {
            return ViewerDockPanels.InteractionHeatmap;
        }
    }
}