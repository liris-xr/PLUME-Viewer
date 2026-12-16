using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    [ParametersLayout("position_heatmap_options")]
    public class PositionHeatmapAnalysisModuleParameters : AnalysisParameters
    {
        // The caster the viewer's scenes suggested by default, that of the record they were set up for: other records
        // do not have it, the hint falling back to the main camera.
        private const string DefaultCasterId = "33b60d91957b471caf8b05fbcfd37d5d";

        public Record Record;
        public TimeRange Range;

        [Header("Source")]
        [Hint(DefaultCasterId, Tag = "MainCamera")]
        public RecordedObject<Transform> Caster;

        [Unit("m")]
        [Tooltip("Added to the caster's position, in world space. Y = 1 projects from 1 m above it.")]
        public Vector3 CasterOffset;

        [Header("Targets")]
        public RecordedObjectSet<Renderer> Receivers = RecordedObjectSet<Renderer>.All;

        [AllowEmpty]
        [Tooltip("Objects that neither block nor receive, e.g. a ceiling or a lamp above the caster.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [Unit("m")]
        [Tooltip("Half the side of the square projected around the caster, at the edge of the spread.")]
        public float Radius = 0.5f;

        [Unit("σ")]
        [Tooltip("Gaussian footprint width, in standard deviations")]
        public float Spread = 4;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        [Unit("samples/m²")]
        public float Density = 1000;
    }

    public class PositionHeatmapAnalysisResult : AnalysisModuleResult
    {
        [Unit("s")]
        public readonly SpatialValues PresenceDuration;

        public PositionHeatmapAnalysisResult(SpatialValues presenceDuration) => PresenceDuration = presenceDuration;
    }
}
