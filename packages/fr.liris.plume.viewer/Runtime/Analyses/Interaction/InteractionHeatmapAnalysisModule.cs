using System;
using System.Linq;
using System.Threading.Tasks;
using PLUME.Sample.Unity.XRITK;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : Analysis<InteractionAnalysisModuleParameters,
        InteractionHeatmapAnalysisResult>
    {
        public override string Title => "Interaction Heatmap";

        protected override int Order => 2;

        protected override InteractionHeatmapAnalysisResult NewResult(InteractionAnalysisModuleParameters parameters) =>
            new(parameters);

        protected override Task Fill(InteractionHeatmapAnalysisResult result,
            InteractionAnalysisModuleParameters parameters)
        {
            foreach (var interaction in parameters.Queries.Interactions())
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

                if (!parameters.Interactables.Contains(interaction.Interactable)) continue;

                result.Add(interaction.Interactable.Guid, 1);
            }

            return Task.CompletedTask;
        }

        protected override string EmptyWarning(InteractionAnalysisModuleParameters parameters) =>
            $"No {parameters.Interaction.ToString().ToLowerInvariant()} interaction of these interactors in this " +
            "time range.";

        protected override ResultCard CardOf(InteractionHeatmapAnalysisResult result, Func<Guid, string> nameOf)
        {
            var parameters = result.GenerationParameters;
            var chosen = ResultCard.Brief(parameters.Interactables.Objects, "interactables", nameOf);
            var interactables = parameters.Interactables.Scope switch
            {
                RecordedObjectScope.Only => chosen,
                RecordedObjectScope.AllExcept when chosen.Length > 0 => $"all interactables except {chosen}",
                _ => "all interactables"
            };
            return new ResultCard($"{ResultCard.Brief(parameters.Interactors, "interactors", nameOf)} → {interactables}",
                $"Max interactions: {(int)result.MaxValue}", null, parameters);
        }
    }
}
