using PLUME.Viewer.Analyses.GazeFixations;
using UnityEngine;

namespace PLUME.Viewer.Analyses.EyeGaze
{
    /// <summary>What the eye gaze heatmap tells the gaze duration of.</summary>
    public enum EyeGazeGranularity
    {
        /// <summary>Each object as a whole: the time the centre of the gaze hits it (see
        /// <see cref="GazeSource.Pick"/>), of every object the XR camera draws (see <see cref="ObjectSampler"/>).
        /// </summary>
        Object,

        /// <summary>The vertices of the receivers' meshes (see <see cref="VertexSampler"/>).</summary>
        Vertex,

        /// <summary>Points uniform over the receivers' surfaces (see <see cref="TriangleGridSampler"/>).</summary>
        Surface,

        /// <summary>Blue noise over the receivers' surfaces, points no closer than a spacing (see
        /// <see cref="PoissonDiskSampler"/>).</summary>
        PoissonDisk
    }

    [ParametersLayout("eye_gaze_heatmap_options")]
    public class EyeGazeHeatmapParameters : AnalysisParameters
    {
        public TimeRange Range;

        public GazeSource Gaze;

        [Header("Targets")]
        [Tooltip("Object: the time the centre of the gaze hits each object, as a whole, of every object the XR " +
                 "camera draws.\nVertex: the receivers' mesh vertices: lighter and exports per vertex, but only as " +
                 "fine as the mesh. Coarse on large low-poly faces.\nSurface: evenly spaced points over every " +
                 "triangle of the receivers: same resolution everywhere, independent of the mesh.\nPoisson disk: blue " +
                 "noise over the receivers, points no closer than a spacing: the same density whatever the " +
                 "triangles, without the grid's regular pattern.")]
        public EyeGazeGranularity Granularity = EyeGazeGranularity.Surface;

        // Per object, every object hit counts: no receivers.
        [RelevantIf(nameof(IsProjected))]
        public RecordedObjectSet<Renderer> Receivers = RecordedObjectSet<Renderer>.All;

        [AllowEmpty]
        [Tooltip("Objects that neither block nor receive, e.g. a glass pane. Those attached to the XR camera already " +
                 "are, unless \"Objects on the camera catch the gaze\" is on.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [AllowEmpty]
        [Tooltip("Only the gaze within fixations counts: each fixation's time at its spot, on its object as it " +
                 "moves.")]
        public FixationParameters Fixations;

        /// <summary>
        /// Angle in degrees between the optical axis of the eye and the fovea boundary (5° in total when considering
        /// both sides). The fovea is a small region in the retina where visual acuity is the highest. 2.5° is made to
        /// correspond to <see cref="Spread"/> standard deviations of the projected normal distribution.
        /// </summary>
        [Unit("°")]
        [RelevantIf(nameof(IsFoveal))]
        public float FovealAngle = 2.5f;

        [Unit("σ")]
        [Tooltip("Gaussian footprint width, in standard deviations")]
        [RelevantIf(nameof(IsFoveal))]
        public float Spread = 4;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        [Unit("samples/m²")]
        [RelevantIf(nameof(IsPerSurface))]
        public float Density = 1000;

        /// <summary>The least distance between two Poisson disk samples.</summary>
        [Unit("m")]
        [RelevantIf(nameof(IsPoissonDisk))]
        public float Spacing = 0.03f;

        // Per vertex or per surface, projected through a lens around the gaze.
        private bool IsProjected => Granularity != EyeGazeGranularity.Object;

        // Projected through the foveal lens: with fixations, each is spread within its own radius instead.
        private bool IsFoveal => IsProjected && Fixations == null;

        private bool IsPerSurface => Granularity == EyeGazeGranularity.Surface;

        private bool IsPoissonDisk => Granularity == EyeGazeGranularity.PoissonDisk;
    }

    /// <summary>The eye gaze heatmap: the gaze duration on each object as a whole, or at the receivers' sample points,
    /// as its granularity tells; with fixations, the fixation time instead, and the fixations per object.</summary>
    public class EyeGazeHeatmapResult : AnalysisResult
    {
        /// <summary>Of all the gaze; null with fixations.</summary>
        [Unit("s")]
        public readonly SpatialValues GazeDuration;

        /// <summary>Of the gaze within fixations, each fixation's time at its spot; null without.</summary>
        [Unit("s")]
        public readonly SpatialValues FixationTime;

        /// <summary>With fixations, one row per object fixated: its fixations, fixation time, time to first fixation
        /// and revisits; null without.</summary>
        public readonly ValueTable FixationsPerObject;

        public EyeGazeHeatmapResult(SpatialValues gazeDuration) => GazeDuration = gazeDuration;

        public EyeGazeHeatmapResult(SpatialValues fixationTime, ValueTable fixationsPerObject)
        {
            FixationTime = fixationTime;
            FixationsPerObject = fixationsPerObject;
        }
    }
}
