using System;
using System.Linq;
using System.Threading.Tasks;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the sample points of the receivers seen in a square frustum around the gaze, twice the
    /// foveal angle wide, get φ(min(r, 1)·nSigmas): the standard normal density at r, their distance to the gaze on the
    /// frustum's image as a fraction of its half width (see <see cref="HeatmapProjection"/>), from the XR camera's near
    /// plane on. Per object, the object the centre of the gaze hits gets the time the frame is held (see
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
            // The gaze samples of the record, then the gaze frame, the user's to choose when the record does not tell it.
            // TODO(package 5): these checked the inputs before Generate was offered; they now fail the generation.
            if ((EyeGazeDiagnostics.MissingSamples(Record.InputActions, parameters.PositionAction,
                        parameters.RotationAction) ??
                    _gazeFrameField?.MissingInput ??
                    (parameters.Granularity == EyeGazeGranularity.Object
                        ? null
                        : HeatmapProjection.CheckSupport(parameters.SamplePoints))) is { } missingInput)
                throw new AddonException(missingInput);

            var result = new EyeGazeAnalysisResult(parameters);
            var queries = parameters.Queries;
            var gaze = new GazeOverTime(queries.Record, parameters.XRCamera.Guid, parameters.PositionAction,
                parameters.RotationAction, parameters.ChosenFrame, parameters.UseHeadPose);
            using var projection = parameters.Granularity == EyeGazeGranularity.Object ? null : new HeatmapProjection();
            // The lens given at each frame, from the XR camera's near plane then.
            projection?.Begin(result, queries, parameters.Receivers, parameters.IncludeChildren, lens: null);

            // No gaze to project or to hit anything before the first sample, while tracking is lost, or when left out.
            await queries.HeldFrames(frame =>
            {
                frame.Hide(parameters.Ignored);
                if (projection != null)
                    projection.Add(frame, gaze.At(frame).Pose, frame.Duration,
                        gaze.LensAt(frame, parameters.FovealAngle));
                else if (gaze.HitAt(frame) is { } hit && hit.Object.Guid != Guid.Empty)
                    result.Add(hit.Object.Guid, frame.Duration);
            });
            projection?.End();

            var report = gaze.Report(parameters.Range);
            if (report.Tally.WithGaze > 0 && report.Tally.Used == 0)
                throw new AddonException($"No usable gaze {RecordQueries.Between(parameters.Range)}. Most of " +
                                         $"it is excluded because {report.Tally.MainReason}.\n" +
                                         string.Join("\n", report.Tally.DescribeExclusionsByLine()));

            result.GazeFrame = report;
            return result;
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
        }

        protected override string EmptyWarning(EyeGazeAnalysisModuleParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? "The gaze hits no object in this time range."
                : "No heat on any receiver. The gaze never hits these receivers.";

        protected override void Describe(EyeGazeAnalysisResult result, ResultCard card)
        {
            card.AddRow("Peak gaze duration", $"{result.MaxValue:0.###} s",
                result.Parameters.Granularity == EyeGazeGranularity.Object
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
