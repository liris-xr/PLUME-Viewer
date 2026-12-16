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
        // The XR camera the viewer suggested by default, that of the record it was set up for: other records do not
        // have it, the hint falling back to the main camera.
        private const string DefaultXRCameraId = "33b60d91957b471caf8b05fbcfd37d5d";

        public Record Record;
        public TimeRange Range;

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

        // The frame chosen in the panel's gaze frame field, which only the analysis reads (see EyeGazeFrameField), and
        // what is left to choose there, if anything.
        internal EyeGazeCoordinateSystem? ChosenFrame;
        internal bool UseHeadPose;
        internal string MissingGazeChoice;

        // The gaze samples of the record, then the gaze frame, the user's to choose when the record does not tell it.
        protected override void OnValidate()
        {
            if (Record != null &&
                EyeGazeDiagnostics.MissingSamples(Record.InputActions, PositionAction, RotationAction) is { } missing)
                throw new ParameterException(nameof(PositionAction), missing);
            if (MissingGazeChoice != null)
                throw new ParameterException("gaze-frame", MissingGazeChoice);
        }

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
    public class EyeGazeAnalysisResult : AnalysisModuleResult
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
