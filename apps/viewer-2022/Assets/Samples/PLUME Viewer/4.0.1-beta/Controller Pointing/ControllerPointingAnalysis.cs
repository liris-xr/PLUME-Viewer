using System;
using System.Threading.Tasks;
using PLUME.Viewer.Analysis;
using UnityEngine;

namespace PLUME.Viewer.Samples.ControllerPointing
{
    public enum PointingMode
    {
        // Where the rays land on the receivers' surfaces.
        Surface,

        // Each object hit at the centre of a ray, as a whole.
        Object
    }

    public class ControllerPointingParameters : AnalysisParameters
    {
        [Header("Source")]
        [Hint("LeftHand Controller", "RightHand Controller")]
        public RecordedObject<Transform>[] Controllers = { };

        [Header("Targets")]
        public PointingMode Mode = PointingMode.Surface;

        [RelevantIf(nameof(PerSurface))]
        public RecordedObject<GameObject>[] Receivers = { };

        [AllowEmpty]
        [Tooltip("Objects that neither block nor receive, e.g. a HUD or a vignette in front of the camera.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [Unit("m")]
        [RelevantIf(nameof(PerSurface))]
        public float RayWidth = 0.1f;

        [Unit("σ")]
        [RelevantIf(nameof(PerSurface))]
        public float Spread = 4;

        [Unit("samples/m²")]
        [RelevantIf(nameof(PerSurface))]
        public float Density = 1000;

        public TimeRange Range;

        private bool PerSurface => Mode == PointingMode.Surface;
    }

    // Seconds pointed at, several controllers summed.
    public class ControllerPointingResult : MeshHeatmapResult
    {
        public ControllerPointingResult(ControllerPointingParameters parameters) : base("Pointing time",
            parameters.Mode == PointingMode.Surface
                ? HeatmapSamplePoints.UniformOverSurfaces
                : HeatmapSamplePoints.Objects,
            parameters.Spread, parameters.Density)
        {
            Parameters = parameters;
        }

        public ControllerPointingParameters Parameters { get; }
    }

    public class ControllerPointingAnalysis : Analysis<ControllerPointingParameters, ControllerPointingResult>
    {
        public override string Title => "Controller Pointing";

        public override async Task<ControllerPointingResult> Generate(ControllerPointingParameters parameters)
        {
            if (parameters.Mode == PointingMode.Surface &&
                HeatmapProjection.CheckSupport(HeatmapSamplePoints.UniformOverSurfaces) is { } unsupported)
                throw new AddonException(unsupported);

            var result = new ControllerPointingResult(parameters);
            var queries = parameters.Queries;
            var halfWidth = parameters.RayWidth / 2;
            using var projection = parameters.Mode == PointingMode.Surface ? new HeatmapProjection() : null;
            projection?.Begin(result, queries, parameters.Receivers, includeChildren: true,
                Matrix4x4.Ortho(-halfWidth, halfWidth, -halfWidth, halfWidth, 0, 1000));

            await queries.HeldFrames(frame =>
            {
                // The controllers' own models must not block their rays.
                frame.Hide(parameters.Controllers);
                frame.Hide(parameters.Ignored);
                foreach (var controller in parameters.Controllers)
                {
                    Pose? pointOfView = frame.PoseOf(controller) is { } pose
                        ? new Pose(pose.Position, pose.Rotation)
                        : null;
                    if (projection != null)
                        projection.Add(frame, pointOfView, frame.Duration);
                    else if (pointOfView is { } aim &&
                             frame.Raycast(new Ray(aim.position, aim.forward)) is { } hit &&
                             hit.Object.Guid != Guid.Empty)
                        result.Add(hit.Object.Guid, frame.Duration);
                }
            });
            projection?.End();
            return result;
        }

        protected override void Describe(ControllerPointingResult result, ResultCard card) =>
            card.AddRow("Peak pointing time", $"{result.MaxValue:0.###} s");
    }
}
