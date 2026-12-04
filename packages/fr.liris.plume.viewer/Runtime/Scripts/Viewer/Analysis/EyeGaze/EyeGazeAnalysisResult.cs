using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;
using UnityEngine;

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
                return "This record has no eye gaze position samples of this action. " +
                       DescribeActionMismatch(inputActionSamples, positionAction, InputAction.ValueOneofCase.Vector3);

            if (!rotationSamples.Any())
                return "This record has no eye gaze rotation samples of this action. " +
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
                ? $"The record has no action of {expectedValueCase} values."
                : $"Recorded actions of {expectedValueCase} values: {string.Join(", ", candidates)}";

            if (string.IsNullOrWhiteSpace(action))
                return "No action is chosen. " + choose;

            var recorded = samples.Where(s => s.Payload.Name == action).Select(s => s.Payload.ValueCase)
                .Where(c => c != InputAction.ValueOneofCase.None).Distinct().ToList();

            return recorded.Count == 0
                ? $"No action '{action}' is recorded. {choose}"
                : $"The action '{action}' records {string.Join("/", recorded)} values where {expectedValueCase} is " +
                  $"required. {choose}";
        }
    }

    public class EyeGazeAnalysisResult : MeshHeatmapResult
    {
        public EyeGazeAnalysisModuleParameters Parameters;

        /// <summary>The frame the gaze was read in, and the gaze left out.</summary>
        public EyeGazeFrameReport GazeFrame;

        public EyeGazeAnalysisResult(EyeGazeAnalysisModuleParameters parameters, ComputeBuffer minValueBuffer,
            ComputeBuffer maxValueBuffer, Dictionary<int, MeshSamplerResult> samplerResults)
            : base(minValueBuffer, maxValueBuffer, samplerResults)
        {
            Parameters = parameters;
        }
    }
}