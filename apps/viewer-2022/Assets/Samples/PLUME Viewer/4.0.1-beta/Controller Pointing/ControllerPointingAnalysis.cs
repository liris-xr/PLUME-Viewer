using System;
using System.Threading.Tasks;
using PLUME.Viewer.Analysis;
using UnityEngine;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Samples.ControllerPointing
{
    public enum PointingMode
    {
        // Where the rays land on the receivers' surfaces.
        Surface,

        // The object hit at the centre of each ray, as a whole.
        Object
    }

    /// <summary>The time the controllers' rays pointed at each part of the scene's surfaces, or at each object.</summary>
    public class ControllerPointingParameters : AnalysisParameters
    {
        public Record Record;
        public TimeRange Range;

        [Hint("LeftHand Controller", "RightHand Controller")]
        public RecordedObject<Transform>[] Controllers = { };

        public PointingMode Mode = PointingMode.Surface;

        [RelevantIf(nameof(PerSurface))]
        public RecordedObjectSet<Renderer> Receivers = RecordedObjectSet<Renderer>.All;

        [AllowEmpty]
        [Tooltip("Objects that neither block nor receive, e.g. a HUD in front of the camera.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [RelevantIf(nameof(PerSurface))]
        [Unit("samples/m²")] public float SampleDensity = 1000;

        [RelevantIf(nameof(PerSurface))]
        [Unit("m")] public float RayWidth = 0.1f;

        private bool PerSurface => Mode == PointingMode.Surface;
    }

    public class ControllerPointing : Analysis<ControllerPointingParameters, ControllerPointingResult>
    {
        public override string Title => "Controller Pointing";

        public override async Task<ControllerPointingResult> Generate(ControllerPointingParameters parameters)
        {
            var perSurface = parameters.Mode == PointingMode.Surface;
            var pointingDuration = perSurface
                ? new SpatialValues(parameters.Record.Resolve(parameters.Receivers),
                    new TriangleGridSampler { Density = parameters.SampleDensity })
                : new SpatialValues(new ObjectSampler());

            await foreach (var frame in parameters.Record.ReplayFramesAsync(parameters.Range))
            {
                // The controllers' own models must not block their rays.
                frame.Hide(parameters.Controllers);
                frame.Hide(parameters.Ignored);

                foreach (var controller in parameters.Controllers)
                {
                    var controllerTransform = frame.Find(controller);
                    if (controllerTransform == null)
                        continue;

                    if (perSurface)
                    {
                        var ray = Projection.Orthographic(controllerTransform.position, controllerTransform.forward,
                            controllerTransform.up, height: parameters.RayWidth);
                        pointingDuration.Add(ray,
                            sample => frame.Duration * Falloff.Gaussian(Length(sample.ProjectedPosition)));
                    }
                    else if (frame.Raycast(new Ray(controllerTransform.position, controllerTransform.forward)) is
                             { } hit && hit.Object.Guid != Guid.Empty)
                    {
                        pointingDuration.Add(hit.Object.Guid, frame.Duration);
                    }
                }
            }

            return new ControllerPointingResult(pointingDuration);
        }
    }

    public class ControllerPointingResult : AnalysisModuleResult
    {
        [Unit("s")]
        public readonly SpatialValues PointingDuration;

        public ControllerPointingResult(SpatialValues pointingDuration) => PointingDuration = pointingDuration;
    }
}
