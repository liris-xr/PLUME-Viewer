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

        /// <summary>
        /// Input action binding path of the gaze position sample (e.g. "&lt;EyeGaze&gt;/pose/position" or
        /// "&lt;VarjoHMD&gt;/eyeGaze/centerEyePosition").
        /// </summary>
        public string GazePositionBindingPath;

        /// <summary>
        /// Input action binding path of the gaze rotation sample (e.g. "&lt;EyeGaze&gt;/pose/rotation").
        /// </summary>
        public string GazeRotationBindingPath;
    }

    public static class EyeGazeDiagnostics
    {
        /// <summary>Why the record has no gaze samples for these bindings, for the user, or null if it has some.
        /// </summary>
        public static string DescribeMissingSamples(IEnumerable<RawSample<InputAction>> inputActionSamples,
            IEnumerable<RawSample<InputAction>> positionSamples, string positionBindingPath,
            IEnumerable<RawSample<InputAction>> rotationSamples, string rotationBindingPath)
        {
            if (!positionSamples.Any())
                return "This record has no eye gaze position samples for this binding. " +
                       DescribeBindingMismatch(inputActionSamples, positionBindingPath, InputAction.ValueOneofCase.Vector3);

            if (!rotationSamples.Any())
                return "This record has no eye gaze rotation samples for this binding. " +
                       DescribeBindingMismatch(inputActionSamples, rotationBindingPath,
                           InputAction.ValueOneofCase.Quaternion);

            return null;
        }

        /// <summary>
        /// Explains why a gaze binding path yielded no usable sample: either no recorded action carries that path, or
        /// the actions that do recorded a value of another type than the one the projection needs.
        /// </summary>
        public static string DescribeBindingMismatch(
            IEnumerable<RawSample<InputAction>> inputActionSamples,
            string bindingPath,
            InputAction.ValueOneofCase expectedValueCase)
        {
            var samples = inputActionSamples.ToList();

            if (string.IsNullOrWhiteSpace(bindingPath))
                return "The binding path is empty; set it to the recorded gaze binding path.";

            var matchingPath = samples
                .Where(s => s.Payload.BindingPaths.Contains(bindingPath))
                .ToList();

            if (matchingPath.Count == 0)
            {
                var recordedPaths = samples
                    .SelectMany(s => s.Payload.BindingPaths)
                    .Distinct()
                    .OrderBy(p => p)
                    .ToList();

                if (recordedPaths.Count == 0)
                    return $"No input action was recorded in this time range, so '{bindingPath}' cannot be found.";

                return $"No recorded input action uses the binding path '{bindingPath}'. " +
                       $"Recorded binding paths: {string.Join(", ", recordedPaths)}";
            }

            var recordedValueCases = matchingPath
                .Select(s => s.Payload.ValueCase)
                .Distinct()
                .OrderBy(c => c.ToString())
                .ToList();

            return $"{matchingPath.Count} recorded action(s) use the binding path '{bindingPath}', but their value is " +
                   $"{string.Join("/", recordedValueCases)} where {expectedValueCase} is required. " +
                   "The position and rotation binding paths are likely swapped.";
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