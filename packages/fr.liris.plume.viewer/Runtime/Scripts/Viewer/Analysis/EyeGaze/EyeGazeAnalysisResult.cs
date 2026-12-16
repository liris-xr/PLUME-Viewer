using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;
using PLUME.Viewer.Gaze;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>What the eye gaze heatmap tells the gaze duration of.</summary>
    public enum EyeGazeGranularity
    {
        /// <summary>Each object as a whole: the time the centre of the gaze hits it (see <see cref="GazeHits"/>), of
        /// every object the XR camera draws.</summary>
        Object,

        /// <summary>The vertices of the receivers' meshes (see <see cref="HeatmapSamplePoints.MeshVertices"/>).
        /// </summary>
        Vertex,

        /// <summary>Points uniform over the receivers' surfaces (see
        /// <see cref="HeatmapSamplePoints.UniformOverSurfaces"/>).</summary>
        Surface
    }

    public struct EyeGazeAnalysisModuleParameters : IAnalysisParameters
    {
        public Guid XrCameraIdentifier;
        public Guid[] ReceiversIdentifiers;
        public bool IncludeReceiversChildren;
        /// <summary>The frame the user chose for the gaze, null to read the one the record guarantees.</summary>
        public EyeGazeCoordinateSystem? ChosenFrame;

        /// <summary>Whether to read the head pose as the gaze when there is no eye tracker.</summary>
        public bool UseHeadPose;
        public float FovealVisionOpticalAxisAngle;
        public float NSigmas;
        public EyeGazeGranularity Granularity;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        public float SamplesPerSquareMeter;

        /// <summary>Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze Position".</summary>
        public string GazePositionAction;

        /// <summary>Name of the input action of the gaze rotation, e.g. "XRI Head/Eye Gaze Rotation".</summary>
        public string GazeRotationAction;

        /// <summary>The sample points of the vertex and surface granularities.</summary>
        public HeatmapSamplePoints SamplePoints => Granularity == EyeGazeGranularity.Vertex
            ? HeatmapSamplePoints.MeshVertices
            : HeatmapSamplePoints.UniformOverSurfaces;

        // Per object, every object hit counts: no receivers.
        public string MissingInput(Record record) =>
            (XrCameraIdentifier == Guid.Empty ? "Choose the XR camera to generate." : null)
            ?? EyeGazeDiagnostics.MissingSamples(record.InputActions, GazePositionAction, GazeRotationAction)
            ?? (Granularity == EyeGazeGranularity.Object
                ? null
                : AnalysisParameters.MissingReceivers(ReceiversIdentifiers));

        /// <summary>The card of the result generated with these parameters.</summary>
        /// <param name="peak">Its peak gaze duration, in seconds.</param>
        /// <param name="gazeFrame">The frame its gaze was read in, null for none.</param>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        public ResultCard Describe(float peak, EyeGazeFrameReport gazeFrame, Func<Guid, string> nameOf)
        {
            var gazeSource = new[]
            {
                new ResultParameter("XR camera", new[] { XrCameraIdentifier }),
                new ResultParameter("Position action", GazePositionAction),
                new ResultParameter("Rotation action", GazeRotationAction),
                new ResultParameter("Gaze relative to", gazeFrame?.ToString() ?? "")
            };
            var camera = ResultCard.Brief(new[] { XrCameraIdentifier }, "cameras", nameOf);

            if (Granularity == EyeGazeGranularity.Object)
                return new ResultCard($"{camera} → all objects (per object)",
                    $"Peak gaze duration: {peak:0.###} s",
                    "Total gaze duration on the most-viewed object: the time the centre of the gaze hits it " +
                    "(computed from raw gaze rather than fixations).",
                    gazeSource.Append(new ResultParameter("Granularity", "Object")).ToArray());

            return new ResultCard(
                $"{camera} → {ResultCard.Brief(ReceiversIdentifiers, "receivers", nameOf)} " +
                $"(per {Granularity.ToString().ToLowerInvariant()})",
                $"Peak gaze duration: {peak:0.###} s",
                "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an absolute-duration " +
                "heatmap, computed from raw gaze rather than fixations).",
                gazeSource.Concat(new[]
                {
                    new ResultParameter("Receivers", ReceiversIdentifiers),
                    new ResultParameter("Include children", IncludeReceiversChildren),
                    new ResultParameter("Foveal angle (°)", $"{FovealVisionOpticalAxisAngle:0.##}°"),
                    new ResultParameter("Spread (σ)", $"{NSigmas:0.##}"),
                    new ResultParameter("Granularity", Granularity == EyeGazeGranularity.Surface
                        ? $"Surface ({SamplesPerSquareMeter:0.##}/m²)"
                        : "Vertex")
                }).ToArray());
        }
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

    /// <summary>A result of the eye gaze heatmap, whatever its granularity: what its card and notes tell.</summary>
    internal interface IEyeGazeResult
    {
        EyeGazeAnalysisModuleParameters Parameters { get; }

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        EyeGazeFrameReport GazeFrame { get; set; }

        /// <summary>The peak gaze duration, in seconds.</summary>
        float MaxValue { get; }
    }

    /// <summary>The eye gaze heatmap per vertex or per surface: the gaze duration at the receivers' sample points.
    /// </summary>
    public class EyeGazeAnalysisResult : MeshHeatmapResult, IEyeGazeResult
    {
        public EyeGazeAnalysisModuleParameters Parameters { get; }

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public EyeGazeFrameReport GazeFrame { get; set; }

        public EyeGazeAnalysisResult(EyeGazeAnalysisModuleParameters parameters)
            : base("Gaze duration", parameters.SamplePoints, parameters.NSigmas, parameters.SamplesPerSquareMeter)
        {
            Parameters = parameters;
        }
    }

    /// <summary>The eye gaze heatmap per object: the time the gaze hits each object, as a whole.</summary>
    public class EyeGazeObjectsResult : ObjectValuesResult, IEyeGazeResult
    {
        public EyeGazeAnalysisModuleParameters Parameters { get; }

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public EyeGazeFrameReport GazeFrame { get; set; }

        public EyeGazeObjectsResult(EyeGazeAnalysisModuleParameters parameters)
            : base("Gaze duration", "s", "all gaze on objects")
        {
            Parameters = parameters;
        }
    }
}