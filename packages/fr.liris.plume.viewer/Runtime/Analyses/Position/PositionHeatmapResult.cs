using UnityEngine;

namespace PLUME.Viewer.Analyses.Position
{
    [ParametersLayout("position_heatmap_options")]
    public class PositionHeatmapParameters : AnalysisParameters
    {
        // The caster the viewer's scenes suggested by default, that of the record they were set up for: other records
        // do not have it, the hint falling back to the main camera.
        private const string DefaultCasterId = "33b60d91957b471caf8b05fbcfd37d5d";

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

        [Tooltip("Triangle grid: evenly spaced points over every triangle, for a density.\nPoisson disk: blue " +
                 "noise, points no closer than a spacing, the same density whatever the triangles.")]
        public SurfaceSampling Sampling = SurfaceSampling.TriangleGrid;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        [Unit("samples/m²")]
        [RelevantIf(nameof(IsGrid))]
        public float Density = 1000;

        /// <summary>The least distance between two Poisson disk samples.</summary>
        [Unit("m")]
        [RelevantIf(nameof(IsPoisson))]
        public float Spacing = 0.03f;

        private bool IsGrid => Sampling == SurfaceSampling.TriangleGrid;

        private bool IsPoisson => Sampling == SurfaceSampling.PoissonDisk;
    }

    public class PositionHeatmapResult : AnalysisResult
    {
        [Unit("s")]
        public readonly SpatialValues PresenceDuration;

        public PositionHeatmapResult(SpatialValues presenceDuration) => PresenceDuration = presenceDuration;
    }
}
