using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using PLUME.Sample.Unity.XRITK;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : AnalysisModuleWithResults<InteractionHeatmapAnalysisResult>
    {
        /// <summary>Generates a heatmap, filled as the interactions are counted: run with
        /// <see cref="AnalysisModuleWithResults{T}.Generate"/>.</summary>
        public IEnumerator GenerateHeatmap(Record record,
            InteractionAnalysisModuleParameters parameters,
            Action<InteractionHeatmapAnalysisResult> finishCallback)
        {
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

            var result = new InteractionHeatmapAnalysisResult(parameters);
            BeginResult(result);

            var samples = record.ObjectSamples.GetInTimeRange(parameters.StartTime, parameters.EndTime);

            // The time sliced in this viewer frame, restarted after each yield, as the mesh heatmaps'.
            var slice = Stopwatch.StartNew();

            for (var i = 0; i < samples.Count; i++)
            {
                if (slice.ElapsedMilliseconds > 33)
                {
                    yield return null;
                    slice.Restart();
                }

                GenerationProgress = (float)i / samples.Count;
                if (samples[i].Payload is not XRITKInteraction interaction)
                    continue;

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

                result.Add(interactableGameObjectGuid);
            }

            GenerationProgress = 1;

            if (result.TotalInteractionCount == 0)
            {
                FailGeneration($"No {parameters.InteractionType.ToString().ToLowerInvariant()} interaction of these " +
                               "interactors in this time range.");
                yield break;
            }

            finishCallback(result);
        }
    }
}
