using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    // cf. https://developer.tobii.com/xr/learn/technical-information/coordinate-systems/#eye-tracking-coordinate-system
    public enum EyeGazeCoordinateSystem
    {
        TrackingSpace,
        World,
        Camera
    }

    public struct EyeGazeAnalysisModuleParameters
    {
        public Guid XrCameraIdentifier;
        public Guid[] ReceiversIdentifiers;
        public bool IncludeReceiversChildren;
        public ulong StartTime;
        public ulong EndTime;
        /// <summary>The frame the user chose for the gaze, null to read the one the record guarantees.</summary>
        public EyeGazeCoordinateSystem? ChosenFrame;

        /// <summary>Whether to read the head pose as the gaze when there is no eye tracker.</summary>
        public bool UseHeadPose;
        public float FovealVisionOpticalAxisAngle;
        public float NSigmas;
        public HeatmapSamplePoints SamplePoints;

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        public float SamplesPerSquareMeter;

        /// <summary>Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze Position".</summary>
        public string GazePositionAction;

        /// <summary>Name of the input action of the gaze rotation, e.g. "XRI Head/Eye Gaze Rotation".</summary>
        public string GazeRotationAction;
    }

    public static class EyeGazeDiagnostics
    {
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

    public class EyeGazeAnalysisResult : MeshHeatmapResult
    {
        public EyeGazeAnalysisModuleParameters Parameters;

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public EyeGazeFrameReport GazeFrame;

        public EyeGazeAnalysisResult(EyeGazeAnalysisModuleParameters parameters)
            : base(parameters.SamplePoints, parameters.StartTime, parameters.EndTime)
        {
            Parameters = parameters;
        }

        public override string ValueName => "Gaze duration";
    }
}