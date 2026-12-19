using System.Threading.Tasks;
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
        public SurfaceSampling Sampling = SurfaceSampling.TriangleGrid;

        [RelevantIf(nameof(PerGrid))]
        [Unit("samples/m²")] public float SampleDensity = 1000;

        [RelevantIf(nameof(PerPoissonDisk))]
        [Unit("m")] public float SampleSpacing = 0.03f;

        [RelevantIf(nameof(PerSurface))]
        [Unit("m")] public float RayWidth = 0.1f;

        private bool PerSurface => Mode == PointingMode.Surface;

        private bool PerGrid => PerSurface && Sampling == SurfaceSampling.TriangleGrid;

        private bool PerPoissonDisk => PerSurface && Sampling == SurfaceSampling.PoissonDisk;
    }

    public class ControllerPointing : Analysis<ControllerPointingParameters, ControllerPointingResult>
    {
        public override string Title => "Controller Pointing";

        public override async Task<ControllerPointingResult> Generate(ControllerPointingParameters parameters)
        {
            var perSurface = parameters.Mode == PointingMode.Surface;
            var pointingDuration = perSurface
                ? new SpatialValues(parameters.Sampling == SurfaceSampling.PoissonDisk
                        ? new PoissonDiskSampler { Spacing = parameters.SampleSpacing }
                        : new TriangleGridSampler { Density = parameters.SampleDensity },
                    Record.Resolve(parameters.Receivers))
                : new SpatialValues(new ObjectSampler());

            await foreach (var frame in Record.ReplayFramesAsync(parameters.Range))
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
                        pointingDuration.Add(frame, ray,
                            sample => frame.Duration * Falloff.Gaussian(Length(sample.ProjectedPosition)));
                    }
                    else if (frame.Pick(new Ray(controllerTransform.position, controllerTransform.forward)) is
                             { } hit && !hit.Object.IsEmpty)
                    {
                        pointingDuration.Add(hit.Object, frame.Duration);
                    }
                }
            }

            return new ControllerPointingResult(pointingDuration);
        }
    }

    public class ControllerPointingResult : AnalysisResult
    {
        [Unit("s")]
        public readonly SpatialValues PointingDuration;

        public ControllerPointingResult(SpatialValues pointingDuration) => PointingDuration = pointingDuration;
    }
}
