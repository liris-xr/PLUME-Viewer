using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity.XRITK;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : AnalysisModuleWithResults<InteractionHeatmapAnalysisResult>
    {
        /// <summary>Generates a heatmap, at once: run with <see cref="AnalysisModuleWithResults{T}.Generate"/>.
        /// </summary>
        public IEnumerator GenerateHeatmap(Record record,
            InteractionAnalysisModuleParameters parameters,
            Action<InteractionHeatmapAnalysisResult> finishCallback)
        {
            Dictionary<Guid, int> interactions = new();

            var totalInteractionsCount = 0;
            var maxInteractionsCount = 0;

            var inputsFailure = record == null ? "Open a record to generate."
                : parameters.EndTime < parameters.StartTime
                    ? "The time range ends before it starts. Move the end after the start."
                : parameters.InteractorsIds == null || parameters.InteractorsIds.Length == 0
                    ? "Add at least one interactor to generate."
                : null;

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            var interactionSamples = record.ObjectSamples.GetInTimeRange(parameters.StartTime, parameters.EndTime)
                .Select(sample => sample.Payload).OfType<XRITKInteraction>();
            
            foreach (var interaction in interactionSamples)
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

                var interactorGameObjectGuid = record.Ids.GetGuid(record.Ids.GetGameObject(interaction.Interactor));
                var interactableGameObjectGuid =
                    record.Ids.GetGuid(record.Ids.GetGameObject(interaction.Interactable));

                if (!parameters.InteractorsIds.Contains(interactorGameObjectGuid)) continue;

                if (parameters.InteractablesIds.Length > 0 &&
                    !parameters.InteractablesIds.Contains(interactableGameObjectGuid)) continue;

                var nInteractions = interactions.GetValueOrDefault(interactableGameObjectGuid, 0);
                interactions[interactableGameObjectGuid] = nInteractions + 1;

                maxInteractionsCount = Math.Max(maxInteractionsCount, interactions[interactableGameObjectGuid]);
                totalInteractionsCount++;
            }

            if (totalInteractionsCount == 0)
            {
                FailGeneration($"No {parameters.InteractionType.ToString().ToLowerInvariant()} interaction of these " +
                               "interactors in this time range.");
                yield break;
            }

            var result = new InteractionHeatmapAnalysisResult(parameters, interactions, totalInteractionsCount,
                maxInteractionsCount);

            finishCallback(result);
            yield break;
        }
    }
}
