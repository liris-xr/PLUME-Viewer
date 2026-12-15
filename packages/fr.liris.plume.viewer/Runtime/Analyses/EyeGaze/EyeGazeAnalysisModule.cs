using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the sample points of the receivers seen in a square frustum around the gaze, twice the
    /// foveal angle wide, get φ(min(r, 1)·nSigmas): the standard normal density at r, their distance to the gaze on the
    /// frustum's image as a fraction of its half width (see <see cref="HeatmapProjection"/>). Per object, the object the
    /// centre of the gaze hits gets the time the frame is held (see <see cref="GazeHits"/>).
    /// </summary>
    public class EyeGazeAnalysisModule : AnalysisModule<EyeGazeAnalysisResult, EyeGazeAnalysisModuleParameters>
    {
        // The fields of the panel shared with the eye gaze visualizer, and its gaze frame field.
        private ObjectPickerField _xrCameraField;
        private InputActionField _positionActionField;
        private InputActionField _rotationActionField;
        private EyeGazeFrameField _gazeFrameField;
        private FloatField _fovealAngleField;
        private FloatField _spreadField;

        private Record _sourceRecord;

        private HeatmapProjection _projection;
        private GazeHits _hits;

        public override string Title => "Eye Gaze Heatmap";

        protected override int Order => 1;

        // Made on first use: edit mode, e.g. in tests, calls no Awake.
        private HeatmapProjection Projection => _projection ??= new HeatmapProjection(gameObject);
        private GazeHits Hits => _hits ??= new GazeHits();

        protected override EyeGazeAnalysisResult NewResult(EyeGazeAnalysisModuleParameters parameters) =>
            new(parameters);

        protected override IEnumerator Fill(EyeGazeAnalysisResult result, EyeGazeAnalysisModuleParameters parameters)
        {
            var gaze = new GazeOverTime(Record, parameters.XRCamera, parameters.PositionAction,
                parameters.RotationAction, parameters.ChosenFrame, parameters.UseHeadPose);
            var lens = GazeOverTime.Lens(parameters.FovealAngle);
            var perObject = parameters.Granularity == EyeGazeGranularity.Object;
            if (!perObject)
                Projection.Begin(result, Queries, parameters.Receivers, parameters.IncludeChildren, lens);

            // No gaze to project or to hit anything before the first sample, while tracking is lost, or when left out.
            yield return Queries.HeldFrames(frame =>
            {
                if (perObject)
                    Hits.AddTimeToObjectHit(frame, gaze, lens, result);
                else
                    Projection.Add(frame, gaze.At(frame).Pose, frame.Held / 1e9f);
            });

            // Per object, the hits not read back yet.
            if (perObject)
                AsyncGPUReadback.WaitAllRequests();
            else
                Projection.End();

            if (Queries.Missing("XR camera", parameters.XRCamera) is { } missing)
                FailGeneration(missing);

            var report = gaze.Report(result.StartTime, result.EndTime);
            if (report.Tally.WithGaze > 0 && report.Tally.Used == 0)
                FailGeneration($"No usable gaze {RecordQueries.Between(result.StartTime, result.EndTime)}. Most of " +
                               $"it is excluded because {report.Tally.MainReason}.\n" +
                               string.Join("\n", report.Tally.DescribeExclusionsByLine()));

            result.GazeFrame = report;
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

        protected override void RefreshOptions(EyeGazeAnalysisModuleParameters parameters, ulong startTime,
            ulong endTime)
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

            _gazeFrameField.Refresh(Record, parameters.XRCamera, parameters.PositionAction, parameters.RotationAction,
                startTime, endTime);
            parameters.ChosenFrame = _gazeFrameField.ChosenFrame;
            parameters.UseHeadPose = _gazeFrameField.UseHeadPose;
        }

        // The gaze samples of the record, then the gaze frame, the user's to choose when the record does not tell it.
        protected override string MissingInput(EyeGazeAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ??
            EyeGazeDiagnostics.MissingSamples(Record.InputActions, parameters.PositionAction,
                parameters.RotationAction) ??
            _gazeFrameField.MissingInput ??
            (parameters.Granularity == EyeGazeGranularity.Object
                ? null
                : Projection.CheckSupport(parameters.SamplePoints));

        protected override string EmptyWarning(EyeGazeAnalysisModuleParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? "The gaze hits no object in this time range."
                : "No heat on any receiver. The gaze never hits these receivers.";

        protected override ResultCard CardOf(EyeGazeAnalysisResult result, Func<Guid, string> nameOf)
        {
            var parameters = result.Parameters;
            var camera = ResultCard.Brief(new[] { parameters.XRCamera }, "cameras", nameOf);
            var rows = ResultCard.RowsOf(parameters)
                .Append(new ResultParameter("Gaze relative to", result.GazeFrame?.ToString() ?? "")).ToList();

            if (parameters.Granularity == EyeGazeGranularity.Object)
                return new ResultCard($"{camera} → all objects (per object)",
                    $"Peak gaze duration: {result.MaxValue:0.###} s",
                    "Total gaze duration on the most-viewed object: the time the centre of the gaze hits it " +
                    "(computed from raw gaze rather than fixations).", rows);

            return new ResultCard(
                $"{camera} → {ResultCard.Brief(parameters.Receivers, "receivers", nameOf)} " +
                $"(per {parameters.Granularity.ToString().ToLowerInvariant()})",
                $"Peak gaze duration: {result.MaxValue:0.###} s",
                "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an absolute-duration " +
                "heatmap, computed from raw gaze rather than fixations).", rows);
        }

        // The gaze used, part of the result's provenance.
        protected override void AddNotes(VisualElement notes, EyeGazeAnalysisResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            notes.Add(exclusions);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _projection?.Dispose();
            _hits?.Dispose();
        }
    }
}
