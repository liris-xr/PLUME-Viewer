using UnityEngine;

namespace PLUME.Viewer.Analysis.Interaction
{
    public enum InteractionType
    {
        Hover,
        Select,
        Activate
    }

    public class InteractionAnalysisModuleParameters : AnalysisParameters
    {
        // The interactors the viewer's scenes suggested by default, those of the record they were set up for: other
        // records do not have them, the field then left empty.
        private const string DefaultInteractorsIds = "d2b9aa1ad6df4749beda14904c7ff4b3,dc709be51b374502b87ecda1dffe4785";

        [Header("Source")]
        [Hint(DefaultInteractorsIds)]
        [RequiredComponents("XRBaseInteractor")]
        public RecordedObject<GameObject>[] Interactors = { };

        [Header("Targets")]
        [RequiredComponents("XRBaseInteractable")]
        public RecordedObjectSet<GameObject> Interactables = RecordedObjectSet<GameObject>.All;

        [Header("Settings")]
        public InteractionType Interaction = InteractionType.Select;

        public TimeRange Range;
    }

    /// <summary>How many times each interactable was interacted with: a heatmap of one value per object.</summary>
    public class InteractionHeatmapAnalysisResult : SpatialValues
    {
        public InteractionAnalysisModuleParameters GenerationParameters { get; }

        public InteractionHeatmapAnalysisResult() : this(new InteractionAnalysisModuleParameters())
        {
        }

        public InteractionHeatmapAnalysisResult(InteractionAnalysisModuleParameters generationParameters)
            : base("Interactions", "interactions", "all interactions")
        {
            GenerationParameters = generationParameters;
        }
    }
}
