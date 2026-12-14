using System;
using System.Collections;
using System.Linq;
using PLUME.Sample.Unity.XRITK;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : AnalysisModule<InteractionHeatmapAnalysisResult,
        InteractionAnalysisModuleParameters>
    {
        // The interactors the viewer's scenes suggested by default, those of the record they were set up for: other
        // records do not have them, the field then left empty.
        private const string DefaultInteractorsIds = "d2b9aa1ad6df4749beda14904c7ff4b3,dc709be51b374502b87ecda1dffe4785";
        private const string DefaultInteractablesIds = "";
        private const InteractionType DefaultInteractionType = InteractionType.Select;

        private ObjectPickerField _interactorsField;
        private ObjectPickerField _interactablesField;
        private EnumField _interactionTypeEnumField;

        public override string Title => "Interaction Heatmap";

        protected internal override string OptionsPath => "UI/Uxml/Analysis/Interaction/interaction_heatmap_options";

        internal override int Order => 2;

        protected override InteractionHeatmapAnalysisResult NewResult(InteractionAnalysisModuleParameters parameters) =>
            new(parameters);

        protected override IEnumerator Fill(InteractionHeatmapAnalysisResult result,
            InteractionAnalysisModuleParameters parameters)
        {
            foreach (var interaction in Queries.Interactions())
            {
                if (parameters.InteractionType == InteractionType.Hover &&
                    interaction.Type != XRITKInteractionType.HoverEnter)
                    continue;
                if (parameters.InteractionType == InteractionType.Select &&
                    interaction.Type != XRITKInteractionType.SelectEnter)
                    continue;
                if (parameters.InteractionType == InteractionType.Activate &&
                    interaction.Type != XRITKInteractionType.ActivateEnter)
                    continue;

                if (!parameters.InteractorsIds.Contains(interaction.Interactor)) continue;

                if (parameters.InteractablesIds.Length > 0 &&
                    !parameters.InteractablesIds.Contains(interaction.Interactable)) continue;

                result.Add(interaction.Interactable, 1);
            }

            yield break;
        }

        protected internal override void SetUpOptions(VisualElement options)
        {
            _interactorsField = options.Q<ObjectPickerField>("interactors");
            _interactablesField = options.Q<ObjectPickerField>("interactables");
            _interactionTypeEnumField = options.Q<EnumField>("interaction-type");

            _interactorsField.Hint = ObjectHints.Guids(DefaultInteractorsIds);
            _interactablesField.Hint = ObjectHints.Guids(DefaultInteractablesIds);
            _interactionTypeEnumField.value = DefaultInteractionType;
        }

        protected internal override InteractionAnalysisModuleParameters ReadParameters() => new()
        {
            InteractorsIds = _interactorsField.References.ToArray(),
            InteractablesIds = _interactablesField.References.ToArray(),
            InteractionType = (InteractionType)_interactionTypeEnumField.value
        };

        protected override string EmptyWarning(InteractionAnalysisModuleParameters parameters) =>
            $"No {parameters.InteractionType.ToString().ToLowerInvariant()} interaction of these interactors in this " +
            "time range.";

        protected internal override ResultCard CardOf(InteractionHeatmapAnalysisResult result,
            Func<Guid, string> nameOf) => result.GenerationParameters.Describe((int)result.MaxValue, nameOf);
    }
}
