using System;
using System.Collections;
using System.Linq;
using PLUME.Sample.Unity.XRITK;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : AnalysisModule<InteractionHeatmapAnalysisResult,
        InteractionAnalysisModuleParameters>
    {
        public override string Title => "Interaction Heatmap";

        protected override int Order => 2;

        protected override InteractionHeatmapAnalysisResult NewResult(InteractionAnalysisModuleParameters parameters) =>
            new(parameters);

        protected override IEnumerator Fill(InteractionHeatmapAnalysisResult result,
            InteractionAnalysisModuleParameters parameters)
        {
            foreach (var interaction in Queries.Interactions())
            {
                if (parameters.Interaction == InteractionType.Hover &&
                    interaction.Type != XRITKInteractionType.HoverEnter)
                    continue;
                if (parameters.Interaction == InteractionType.Select &&
                    interaction.Type != XRITKInteractionType.SelectEnter)
                    continue;
                if (parameters.Interaction == InteractionType.Activate &&
                    interaction.Type != XRITKInteractionType.ActivateEnter)
                    continue;

                if (!parameters.Interactors.Contains(interaction.Interactor)) continue;

                if (parameters.Interactables.Length > 0 &&
                    !parameters.Interactables.Contains(interaction.Interactable)) continue;

                result.Add(interaction.Interactable, 1);
            }

            yield break;
        }

        protected override string EmptyWarning(InteractionAnalysisModuleParameters parameters) =>
            $"No {parameters.Interaction.ToString().ToLowerInvariant()} interaction of these interactors in this " +
            "time range.";

        // No interactables chosen: all of them count.
        protected override ResultCard CardOf(InteractionHeatmapAnalysisResult result, Func<Guid, string> nameOf)
        {
            var parameters = result.GenerationParameters;
            return new ResultCard(
                $"{ResultCard.Brief(parameters.Interactors, "interactors", nameOf)} → " +
                (parameters.Interactables.Length == 0
                    ? "all interactables"
                    : ResultCard.Brief(parameters.Interactables, "interactables", nameOf)),
                $"Max interactions: {(int)result.MaxValue}", null, parameters);
        }
    }
}
