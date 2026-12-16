using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    [ParametersLayout("position_heatmap_options")]
    public class PositionHeatmapAnalysisModuleParameters : AnalysisParameters
    {
        // The objects the viewer's scenes suggested by default, those of the record they were set up for: other
        // records do not have them, the hints falling back to the main camera, or to nothing.
        private const string DefaultCasterId = "33b60d91957b471caf8b05fbcfd37d5d";
        private const string DefaultReceiversIds = "eff8c3343341490e902a0c4a24ea12c0";

        [Header("Source")]
        [Hint(DefaultCasterId, Tag = "MainCamera")]
        public RecordedObject<Transform> Caster;

        [Unit("m")]
        [Tooltip("Added to the caster's position, in world space. Y = 1 projects from 1 m above it.")]
        public Vector3 CasterOffset;

        [Header("Targets")]
        [Hint(DefaultReceiversIds)]
        public RecordedObject<GameObject>[] Receivers = { };

        public bool IncludeChildren = true;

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

        public TimeRange Range;
    }

    public class PositionHeatmapAnalysisResult : MeshHeatmapResult
    {
        public PositionHeatmapAnalysisModuleParameters Parameters;

        public PositionHeatmapAnalysisResult(PositionHeatmapAnalysisModuleParameters parameters)
            : base("Presence time", HeatmapSamplePoints.UniformOverSurfaces, parameters.Spread, parameters.Density)
        {
            Parameters = parameters;
        }
    }
}
