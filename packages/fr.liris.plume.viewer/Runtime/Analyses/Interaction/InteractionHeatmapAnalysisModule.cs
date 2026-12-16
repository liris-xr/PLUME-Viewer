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

        public override Task<InteractionHeatmapAnalysisResult> Generate(InteractionAnalysisModuleParameters parameters)
        {
            var interactions = new SpatialValues(new ObjectSampler());
            foreach (var interaction in parameters.Record.Interactions(parameters.Range))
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

                interactions.Add(interaction.Interactable.Guid, 1);
            }

            return Task.FromResult(new InteractionHeatmapAnalysisResult(interactions));
        }

        protected override string EmptyWarning(InteractionAnalysisModuleParameters parameters) =>
            $"No {parameters.Interaction.ToString().ToLowerInvariant()} interaction of these interactors in this " +
            "time range.";

        protected override void Describe(InteractionHeatmapAnalysisResult result, ResultCard card) =>
            card.AddRow("Max interactions", $"{(int)result.Interactions.MaxValue}");
    }
}
