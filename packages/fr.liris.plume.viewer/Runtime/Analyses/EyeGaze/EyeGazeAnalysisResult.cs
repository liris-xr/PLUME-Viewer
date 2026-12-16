using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>What the eye gaze heatmap tells the gaze duration of.</summary>
    public enum EyeGazeGranularity
    {
        /// <summary>Each object as a whole: the time the centre of the gaze hits it (see
        /// <see cref="GazeSource.Pick"/>), of every object the XR camera draws (see
        /// <see cref="HeatmapSamplePoints.Objects"/>).</summary>
        Object,

        /// <summary>The vertices of the receivers' meshes (see <see cref="HeatmapSamplePoints.MeshVertices"/>).
        /// </summary>
        Vertex,

        /// <summary>Points uniform over the receivers' surfaces (see
        /// <see cref="HeatmapSamplePoints.UniformOverSurfaces"/>).</summary>
        Surface
    }

    [ParametersLayout("eye_gaze_heatmap_options")]
    public class EyeGazeAnalysisModuleParameters : AnalysisParameters
    {
        public Record Record;
        public TimeRange Range;

        public GazeSource Gaze;

        [Header("Targets")]
        [Tooltip("Object: the time the centre of the gaze hits each object, as a whole, of every object the XR " +
                 "camera draws.\nVertex: the receivers' mesh vertices: lighter and exports per vertex, but only as " +
                 "fine as the mesh. Coarse on large low-poly faces.\nSurface: evenly spaced points over every " +
                 "triangle of the receivers: same resolution everywhere, independent of the mesh.")]
        public EyeGazeGranularity Granularity = EyeGazeGranularity.Surface;

        // Per object, every object hit counts: no receivers.
        [RelevantIf(nameof(IsProjected))]
        public RecordedObjectSet<Renderer> Receivers = RecordedObjectSet<Renderer>.All;

        [AllowEmpty]
        [Tooltip("Objects that neither block nor receive, e.g. a HUD or a vignette in front of the camera.")]
        public RecordedObject<GameObject>[] Ignored = { };

        /// <summary>
        /// Angle in degrees between the optical axis of the eye and the fovea boundary (5° in total when considering
        /// both sides). The fovea is a small region in the retina where visual acuity is the highest. 2.5° is made to
        /// correspond to <see cref="Spread"/> standard deviations of the projected normal distribution.
        /// </summary>
        [Unit("°")]
        [RelevantIf(nameof(IsProjected))]
        public float FovealAngle = 2.5f;

        [Unit("σ")]
        [Tooltip("Gaussian footprint width, in standard deviations")]
        [RelevantIf(nameof(IsProjected))]
        public float Spread = 4;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        [Unit("samples/m²")]
        [RelevantIf(nameof(IsPerSurface))]
        public float Density = 1000;

        // Per vertex or per surface, projected through a lens around the gaze.
        private bool IsProjected => Granularity != EyeGazeGranularity.Object;

        private bool IsPerSurface => Granularity == EyeGazeGranularity.Surface;
    }

    /// <summary>The eye gaze heatmap: the gaze duration on each object as a whole, or at the receivers' sample points,
    /// as its granularity tells.</summary>
    public class EyeGazeAnalysisResult : AnalysisResult
    {
        [Unit("s")]
        public readonly SpatialValues GazeDuration;

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public readonly EyeGazeFrameReport GazeFrame;

        public EyeGazeAnalysisResult(SpatialValues gazeDuration, EyeGazeFrameReport gazeFrame)
        {
            GazeDuration = gazeDuration;
            GazeFrame = gazeFrame;
        }
    }
}
