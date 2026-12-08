using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModuleUI : AnalysisModuleWithResultsUI<InteractionHeatmapAnalysisModule,
        InteractionHeatmapAnalysisResult, InteractionAnalysisModuleParameters>
    {
        public string defaultInteractorsIds = "";
        public string defaultInteractablesIds = "";
        public InteractionType defaultInteractionType = InteractionType.Hover;

        private ObjectPickerField _interactorsField;
        private ObjectPickerField _interactablesField;
        private EnumField _interactionTypeEnumField;

        protected new void Awake()
        {
            base.Awake();

            _interactorsField = Options.Q<ObjectPickerField>("interactors");
            _interactablesField = Options.Q<ObjectPickerField>("interactables");
            _interactionTypeEnumField = Options.Q<EnumField>("interaction-type");
        }

        protected new void Start()
        {
            base.Start();

            _interactorsField.Hint = ObjectHints.Guids(defaultInteractorsIds);
            _interactablesField.Hint = ObjectHints.Guids(defaultInteractablesIds);
            _interactionTypeEnumField.value = defaultInteractionType;
        }

        protected override InteractionAnalysisModuleParameters ReadParameters() => new()
        {
            InteractorsIds = _interactorsField.References.ToArray(),
            InteractablesIds = _interactablesField.References.ToArray(),
            InteractionType = (InteractionType)_interactionTypeEnumField.value,
            StartTime = TimeRange.StartTime,
            EndTime = TimeRange.EndTime
        };

        protected override IEnumerator GenerationOf(InteractionAnalysisModuleParameters parameters) =>
            module.GenerateHeatmap(player.Record, parameters);

        protected override ResultCard CardOf(InteractionHeatmapAnalysisResult result, Func<Guid, string> nameOf) =>
            result.GenerationParameters.Describe(result.MaxInteractionCount, nameOf);

        public override string GetTitle()
        {
            return ViewerDockPanels.InteractionHeatmap;
        }
    }
}
