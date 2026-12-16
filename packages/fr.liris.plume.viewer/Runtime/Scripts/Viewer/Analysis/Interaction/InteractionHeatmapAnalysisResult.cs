using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;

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
    public class InteractionHeatmapAnalysisResult : AnalysisModuleResult, IHeatmapSource
    {
        public InteractionAnalysisModuleParameters GenerationParameters { get; }

        // Mapping between interactors record identifier and number of interactions
        public readonly Dictionary<Guid, int> Interactions = new();

        public int TotalInteractionCount { get; private set; }

        public int MaxInteractionCount { get; private set; }

        private List<float> _sortedCounts;

        public InteractionHeatmapAnalysisResult()
        {
        }

        public InteractionHeatmapAnalysisResult(InteractionAnalysisModuleParameters generationParameters)
        {
            GenerationParameters = generationParameters;
        }

        /// <summary>Counts one more interaction with an interactable, by its GameObject's record identifier.</summary>
        public void Add(Guid interactable)
        {
            var count = Interactions[interactable] = Interactions.GetValueOrDefault(interactable) + 1;
            MaxInteractionCount = Math.Max(MaxInteractionCount, count);
            TotalInteractionCount++;
            _sortedCounts = null;
            NotifyValuesAdded();
        }

        public string ValueName => "Interactions";

        public string Unit => "interactions";

        public (string Name, float Value) Total => ("all interactions", TotalInteractionCount);

        public Vector2? Range => new Vector2(0, MaxInteractionCount);

        public IReadOnlyList<float> SortedValues => _sortedCounts ??=
            Interactions.Values.Where(count => count > 0).Select(count => (float)count).OrderBy(count => count).ToList();

        /// <summary>The count of the nearest interacted object up from the one drawn, itself included: an interacted
        /// object inside another shows its own count.</summary>
        public float ValueOf(Component drawn)
        {
            for (var t = drawn.transform; t != null; t = t.parent)
            {
                var id = ReplayObjects.GetRecordIdentifier(t.gameObject);
                if (id != Guid.Empty && Interactions.TryGetValue(id, out var count) && count > 0)
                    return count;
            }

            return 0;
        }

        // The values of the objects are recorded with their draws.
        public int MaterialsVersion => Version;

        // One value for the whole object.
        public Material MaterialOf(Component drawn, int subMesh) => null;

        public override void Save(Stream outputStream)
        {
            throw new NotImplementedException();
        }

        public override void Load(Stream inputStream)
        {
            throw new NotImplementedException();
        }
    }
}