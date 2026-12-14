using System;

namespace PLUME.Viewer.Analysis.Interaction
{
    public enum InteractionType
    {
        Hover,
        Select,
        Activate
    }

    public struct InteractionAnalysisModuleParameters : IAnalysisParameters
    {
        public Guid[] InteractorsIds;
        public Guid[] InteractablesIds;
        public InteractionType InteractionType;
        public ulong StartTime;
        public ulong EndTime;

        public string MissingInput(Record record) =>
            AnalysisParameters.MissingRecordOrTimeRange(record, StartTime, EndTime)
            ?? (InteractorsIds == null || InteractorsIds.Length == 0
                ? "Add at least one interactor to generate."
                : null);

        /// <summary>The card of the result generated with these parameters.</summary>
        /// <param name="maxInteractions">The most interactions with one interactable.</param>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        public ResultCard Describe(int maxInteractions, Func<Guid, string> nameOf)
        {
            // No interactables chosen: all of them count.
            var allInteractables = InteractablesIds.Length == 0;
            return new ResultCard(StartTime, EndTime,
                $"{ResultCard.Brief(InteractorsIds, "interactors", nameOf)} → " +
                (allInteractables ? "all interactables" : ResultCard.Brief(InteractablesIds, "interactables", nameOf)),
                $"Max interactions: {maxInteractions}", null,
                new[]
                {
                    new ResultParameter("Interactors", InteractorsIds),
                    allInteractables
                        ? new ResultParameter("Interactables", "All")
                        : new ResultParameter("Interactables", InteractablesIds),
                    new ResultParameter("Interaction", InteractionType.ToString())
                });
        }
    }

    /// <summary>How many times each interactable was interacted with: a heatmap of one value per object.</summary>
    public class InteractionHeatmapAnalysisResult : ObjectValuesResult
    {
        public InteractionAnalysisModuleParameters GenerationParameters { get; }

        public InteractionHeatmapAnalysisResult() : this(default)
        {
        }

        public InteractionHeatmapAnalysisResult(InteractionAnalysisModuleParameters generationParameters)
            : base("Interactions", "interactions", "all interactions")
        {
            GenerationParameters = generationParameters;
        }
    }
}