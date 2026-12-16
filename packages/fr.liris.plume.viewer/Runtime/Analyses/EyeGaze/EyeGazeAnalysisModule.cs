using System;
using System.Threading.Tasks;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the receivers seen in a square frustum around the gaze, twice the foveal angle wide,
    /// from the XR camera's near plane on, get the seconds the frame is held times φ(min(r, 1)·nSigmas): the standard
    /// normal density at r, their distance to the gaze on the frustum's image as a fraction of its half width. Per
    /// object, the object the centre of the gaze hits gets the seconds the frame is held (see
    /// <see cref="GazeOverTime.HitAt"/>).
    /// </summary>
    public class EyeGazeAnalysisModule : Analysis<EyeGazeAnalysisModuleParameters, EyeGazeAnalysisResult>
    {
        // The fields of the panel shared with the eye gaze visualizer, and its gaze frame field.
        private ObjectPickerField _xrCameraField;
        private InputActionField _positionActionField;
        private InputActionField _rotationActionField;
        private EyeGazeFrameField _gazeFrameField;
        private FloatField _fovealAngleField;
        private FloatField _spreadField;

        private Record _sourceRecord;

        public override string Title => "Eye Gaze Heatmap";

        protected override int Order => 1;

        public override async Task<EyeGazeAnalysisResult> Generate(EyeGazeAnalysisModuleParameters parameters)
        {
            var record = parameters.Record;
            var perObject = parameters.Granularity == EyeGazeGranularity.Object;
            var gazeDuration = perObject
                ? new SpatialValues(new ObjectSampler())
                : new SpatialValues(record.Resolve(parameters.Receivers),
                    parameters.Granularity == EyeGazeGranularity.Vertex
                        ? new VertexSampler()
                        : new TriangleGridSampler { Density = parameters.Density });
            var gaze = new GazeOverTime(record, parameters.XRCamera.Guid, parameters.PositionAction,
                parameters.RotationAction, parameters.ChosenFrame, parameters.UseHeadPose);
            var spread = parameters.Spread;

            // No gaze to project or to hit anything before the first sample, while tracking is lost, or when left out.
            await foreach (var frame in record.ReplayFramesAsync(parameters.Range))
            {
                frame.Hide(parameters.Ignored);
                if (perObject)
                {
                    if (gaze.HitAt(frame) is { } hit && hit.Object.Guid != Guid.Empty)
                        gazeDuration.Add(hit.Object.Guid, frame.Duration);
                    continue;
                }

                var xrCamera = frame.Find(parameters.XRCamera);
                if (xrCamera == null || gaze.At(frame).Pose is not { } eye)
                    continue;

                var foveal = Projection.Perspective(eye.position, eye.forward, eye.up, parameters.FovealAngle * 2,
                    near: xrCamera.nearClipPlane, far: GazeOverTime.Far);
                gazeDuration.Add(foveal, sample =>
                    frame.Duration * Falloff.Gaussian(Saturate(Length(sample.ProjectedPosition)), spread));
            }

            var report = gaze.Report(parameters.Range);
            if (report.Tally.WithGaze > 0 && report.Tally.Used == 0)
                throw new AddonException($"No usable gaze {RecordQueries.Between(parameters.Range)}. Most of " +
                                         $"it is excluded because {report.Tally.MainReason}.\n" +
                                         string.Join("\n", report.Tally.DescribeExclusionsByLine()));

            return new EyeGazeAnalysisResult(gazeDuration, report);
        }

        protected override void SetUpOptions(VisualElement options)
        {
            _xrCameraField = options.Q<ObjectPickerField>(nameof(EyeGazeAnalysisModuleParameters.XRCamera));
            _positionActionField = options.Q<InputActionField>(nameof(EyeGazeAnalysisModuleParameters.PositionAction));
            _rotationActionField = options.Q<InputActionField>(nameof(EyeGazeAnalysisModuleParameters.RotationAction));
            _gazeFrameField = options.Q<EyeGazeFrameField>("gaze-frame");
            _fovealAngleField = options.Q<FloatField>(nameof(EyeGazeAnalysisModuleParameters.FovealAngle));
            _spreadField = options.Q<FloatField>(nameof(EyeGazeAnalysisModuleParameters.Spread));
        }

        protected override void RefreshOptions(EyeGazeAnalysisModuleParameters parameters)
        {
            if (Record == null)
                return;

            // One gaze source per record, shared with the other gaze modules.
            if (_sourceRecord != Record)
            {
                _sourceRecord = Record;
                EyeGazeSourceSettings.For(Record).Bind(_xrCameraField, _positionActionField, _rotationActionField,
                    _gazeFrameField, _fovealAngleField, _spreadField);
            }

            _gazeFrameField.Refresh(Record, parameters.XRCamera.Guid, parameters.PositionAction,
                parameters.RotationAction, parameters.Range);
            parameters.ChosenFrame = _gazeFrameField.ChosenFrame;
            parameters.UseHeadPose = _gazeFrameField.UseHeadPose;
            parameters.MissingGazeChoice = _gazeFrameField.MissingInput;
        }

        protected override string EmptyWarning(EyeGazeAnalysisModuleParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? "The gaze hits no object in this time range."
                : "No heat on any receiver. The gaze never hits these receivers.";

        protected override void Describe(EyeGazeAnalysisResult result, ResultCard card)
        {
            card.AddRow("Peak gaze duration", $"{result.GazeDuration.MaxValue:0.###} s",
                result.GazeDuration.SamplePoints == HeatmapSamplePoints.Objects
                    ? "Total gaze duration on the most-viewed object: the time the centre of the gaze hits it " +
                      "(computed from raw gaze rather than fixations)."
                    : "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an " +
                      "absolute-duration heatmap, computed from raw gaze rather than fixations).");
            card.AddRow("Gaze relative to", result.GazeFrame?.ToString() ?? "");
        }

        // The gaze used, part of the result's provenance.
        protected override void AddNotes(VisualElement notes, EyeGazeAnalysisResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            notes.Add(exclusions);
        }
    }
}
