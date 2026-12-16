using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;
using PLUME.Viewer.Gaze;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>What the eye gaze heatmap tells the gaze duration of.</summary>
    public enum EyeGazeGranularity
    {
        /// <summary>Each object as a whole: the time the centre of the gaze hits it (see
        /// <see cref="GazeOverTime.HitAt"/>), of every object the XR camera draws (see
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
        // The objects the viewer suggested by default, those of the record it was set up for: other records do not
        // have them, the hints falling back to the main camera, or to nothing.
        private const string DefaultXRCameraId = "33b60d91957b471caf8b05fbcfd37d5d";
        private const string DefaultReceiversIds =
            "eff8c3343341490e902a0c4a24ea12c0,b507c89f32e34f53a8467bda16b67400,c9515f9fa25549bcbe001fd97a3627b7," +
            "9cba7a46d6b145d79c53dc9a802c0e3f,0b85fe0febdd4abe9f5600ad30902015,222c32f08ecb4bd2a350caf86392a9af," +
            "724845965db1492a8546b3ee69f9acce,3d0ffc7f53c94a25bd32f90c295d9022,e802dd7ca0fb412eb28a4509cebf8bf4," +
            "6ae3ea8c98a14585b5070799a7a57da3,d431ae4868ee41aaa29a6addff6a7a77,4b1765337c844d619a4e23d0a5cacf62," +
            "2425bf36288a4265879cda31cad50e1d,ac6c22c54c624599b2ef9a527d79c0b9,7a5e7664a16f4914819e946b97404d7b," +
            "6b5cb1fb4c414623a751015d281fb0d4,a424c73c158b40a0a559fa30656bf047,d1c19d282f47433ca0edcd56b7062616," +
            "eb852e276a8f4de5844efb64c8eed496,fa7fab7c9195438083b63222bc19195d,207e8dcd1e754079b269c4451dd8d854," +
            "9721437ede2d4716b78110475638f34e,0982134598f84dc09929cf81170a76d8,40298d078b87450085ad6a589b04e005";

        [Hint(DefaultXRCameraId, Tag = "MainCamera")]
        public RecordedObject<Camera> XRCamera;

        /// <summary>Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze Position".</summary>
        [Hint("<EyeGaze>/pose/position")]
        public string PositionAction;

        /// <summary>Name of the input action of the gaze rotation, e.g. "XRI Head/Eye Gaze Rotation".</summary>
        [Hint("<EyeGaze>/pose/rotation")]
        public string RotationAction;

        [Header("Targets")]
        [Tooltip("Object: the time the centre of the gaze hits each object, as a whole, of every object the XR " +
                 "camera draws.\nVertex: the receivers' mesh vertices: lighter and exports per vertex, but only as " +
                 "fine as the mesh. Coarse on large low-poly faces.\nSurface: evenly spaced points over every " +
                 "triangle of the receivers: same resolution everywhere, independent of the mesh.")]
        public EyeGazeGranularity Granularity = EyeGazeGranularity.Surface;

        // Per object, every object hit counts: no receivers.
        [Hint(DefaultReceiversIds)]
        [RelevantIf(nameof(IsProjected))]
        public RecordedObject<GameObject>[] Receivers = { };

        [RelevantIf(nameof(IsProjected))]
        public bool IncludeChildren = true;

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

        public TimeRange Range;

        // The frame chosen in the panel's gaze frame field, which only the analysis reads (see EyeGazeFrameField).
        internal EyeGazeCoordinateSystem? ChosenFrame;
        internal bool UseHeadPose;

        /// <summary>The sample points of the granularity.</summary>
        public HeatmapSamplePoints SamplePoints => Granularity switch
        {
            EyeGazeGranularity.Object => HeatmapSamplePoints.Objects,
            EyeGazeGranularity.Vertex => HeatmapSamplePoints.MeshVertices,
            _ => HeatmapSamplePoints.UniformOverSurfaces
        };

        // Per vertex or per surface, projected through a lens around the gaze.
        private bool IsProjected => Granularity != EyeGazeGranularity.Object;

        private bool IsPerSurface => Granularity == EyeGazeGranularity.Surface;
    }

    public static class EyeGazeDiagnostics
    {
        // A record's samples are many: they are read again only once the record or the actions change.
        private static (object InputActions, string Position, string Rotation, string Missing) _lastMissingSamples;

        /// <summary>Why the record has no gaze samples of these actions, for the user, or null if it has some.
        /// </summary>
        /// <param name="inputActions">The input action samples of the record.</param>
        public static string MissingSamples(IReadOnlySamplesSortedList<RawSample<InputAction>> inputActions,
            string positionAction, string rotationAction)
        {
            var last = _lastMissingSamples;
            if (last.InputActions == inputActions && last.Position == positionAction && last.Rotation == rotationAction)
                return last.Missing;

            var missing = DescribeMissingSamples(inputActions,
                GazeOverTime.SamplesOf(inputActions, positionAction, InputAction.ValueOneofCase.Vector3),
                positionAction,
                GazeOverTime.SamplesOf(inputActions, rotationAction, InputAction.ValueOneofCase.Quaternion),
                rotationAction);
            _lastMissingSamples = (inputActions, positionAction, rotationAction, missing);
            return missing;
        }

        /// <summary>Why the record has no gaze samples of these actions, for the user, or null if it has some.
        /// </summary>
        public static string DescribeMissingSamples(IEnumerable<RawSample<InputAction>> inputActionSamples,
            IEnumerable<RawSample<InputAction>> positionSamples, string positionAction,
            IEnumerable<RawSample<InputAction>> rotationSamples, string rotationAction)
        {
            if (!positionSamples.Any())
                return "No gaze position samples for this action. " +
                       DescribeActionMismatch(inputActionSamples, positionAction, InputAction.ValueOneofCase.Vector3);

            if (!rotationSamples.Any())
                return "No gaze rotation samples for this action. " +
                       DescribeActionMismatch(inputActionSamples, rotationAction,
                           InputAction.ValueOneofCase.Quaternion);

            return null;
        }

        /// <summary>
        /// Explains why a gaze action yielded no usable sample, listing the recorded actions of the expected type.
        /// </summary>
        public static string DescribeActionMismatch(IEnumerable<RawSample<InputAction>> inputActionSamples,
            string action, InputAction.ValueOneofCase expectedValueCase)
        {
            var samples = inputActionSamples.ToList();
            var candidates = samples.Where(s => s.Payload.ValueCase == expectedValueCase)
                .Select(s => s.Payload.Name).Distinct().OrderBy(name => name).ToList();
            var choose = candidates.Count == 0
                ? $"The record has no {expectedValueCase} actions."
                : $"{expectedValueCase} actions in this record: {string.Join(", ", candidates)}.";

            if (string.IsNullOrWhiteSpace(action))
                return "Choose an action. " + choose;

            var recorded = samples.Where(s => s.Payload.Name == action).Select(s => s.Payload.ValueCase)
                .Where(c => c != InputAction.ValueOneofCase.None).Distinct().ToList();

            if (recorded.Count == 0)
                return $"\"{action}\" isn't in this record. {choose}";

            // A position action holds a Vector3, a rotation one a Quaternion: the other one's type hints at a swap.
            var otherFieldCase = expectedValueCase == InputAction.ValueOneofCase.Vector3
                ? InputAction.ValueOneofCase.Quaternion
                : InputAction.ValueOneofCase.Vector3;
            var swapped = recorded.Contains(otherFieldCase) ? "Are position and rotation swapped? " : "";
            return $"\"{action}\" records {string.Join("/", recorded)} values, and this needs {expectedValueCase}. " +
                   $"{swapped}{choose}";
        }
    }

    /// <summary>The eye gaze heatmap: the gaze duration on each object as a whole, or at the receivers' sample points,
    /// as its granularity tells.</summary>
    public class EyeGazeAnalysisResult : MeshHeatmapResult
    {
        public EyeGazeAnalysisModuleParameters Parameters { get; }

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public EyeGazeFrameReport GazeFrame { get; set; }

        public EyeGazeAnalysisResult(EyeGazeAnalysisModuleParameters parameters)
            : base("Gaze duration", parameters.SamplePoints, parameters.Spread, parameters.Density)
        {
            Parameters = parameters;
        }

        // Per object, a share of all the gaze on objects rather than of the duration analysed.
        public override (string Name, float Value) Total => SamplePoints == HeatmapSamplePoints.Objects
            ? ("all gaze on objects", ObjectValuesSum)
            : base.Total;
    }
}