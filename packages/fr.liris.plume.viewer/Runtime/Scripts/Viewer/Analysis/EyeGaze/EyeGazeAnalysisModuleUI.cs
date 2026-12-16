using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModuleUI : AnalysisModuleWithResultsUI<EyeGazeAnalysisModule, EyeGazeAnalysisResult,
        EyeGazeAnalysisModuleParameters>
    {
        public string defaultXrCameraId = "";
        public string defaultProjectionReceiversIds = "";
        public float defaultFovealVisionOpticalAxisAngle = 2.5f;
        public float defaultNSigmas = 4f;
        public float defaultSamplesPerSquareMeter = 1000f;

        private ObjectPickerField _xrCameraField;
        private InputActionField _gazePositionActionField;
        private InputActionField _gazeRotationActionField;
        private EyeGazeFrameField _gazeFrameField;
        private Toggle _includeReceiversChildrenToggle;
        private FloatField _fovealAngleField;
        private FloatField _nSigmasField;
        private EnumField _samplePointsField;
        private FloatField _samplesPerSquareMeterField;

        private Record _sourceRecord;

        protected new void Awake()
        {
            base.Awake();

            _xrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            _gazePositionActionField = Options.Q<InputActionField>("gaze-position-action");
            _gazeRotationActionField = Options.Q<InputActionField>("gaze-rotation-action");
            _includeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
            _gazeFrameField = Options.Q<EyeGazeFrameField>("gaze-frame");
            _fovealAngleField = Options.Q<FloatField>("foveal-angle");
            _nSigmasField = Options.Q<FloatField>("n-sigmas");
            _samplePointsField = Options.Q<EnumField>("sample-points");
            _samplesPerSquareMeterField = Options.Q<FloatField>("samples-per-sqm");

            // The density is that of the points uniform over surfaces.
            _samplePointsField.RegisterValueChangedCallback(_ => ShowDensityField());
            ShowDensityField();
        }

        protected new void Start()
        {
            base.Start();

            _xrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultXrCameraId),
                ObjectHints.Tagged("MainCamera"));
            ProjectionReceiversField.Hint = ObjectHints.Guids(defaultProjectionReceiversIds);
            _gazePositionActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/position");
            _gazeRotationActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/rotation");
            _fovealAngleField.value = defaultFovealVisionOpticalAxisAngle;
            _nSigmasField.value = defaultNSigmas;
            _samplesPerSquareMeterField.value = defaultSamplesPerSquareMeter;
        }

        protected override void FixedUpdate()
        {
            base.FixedUpdate();

            if (!player.IsRecordLoaded)
                return;

            // One gaze source per record, shared with the other gaze modules.
            if (_sourceRecord != player.Record)
            {
                _sourceRecord = player.Record;
                EyeGazeSourceSettings.For(player.Record).Bind(_xrCameraField, _gazePositionActionField,
                    _gazeRotationActionField, _gazeFrameField);
            }

            _gazeFrameField.Refresh(player.Record, _xrCameraField.References.FirstOrDefault(),
                _gazePositionActionField.ActionName, _gazeRotationActionField.ActionName, TimeRange.StartTime,
                TimeRange.EndTime);
        }

        private void ShowDensityField()
        {
            _samplesPerSquareMeterField.style.display =
                (HeatmapSamplePoints)_samplePointsField.value == HeatmapSamplePoints.UniformOverSurfaces
                    ? DisplayStyle.Flex
                    : DisplayStyle.None;
        }

        protected override EyeGazeAnalysisModuleParameters ReadParameters() => new()
        {
            XrCameraIdentifier = _xrCameraField.References.FirstOrDefault(),
            ReceiversIdentifiers = ProjectionReceiversField.References.ToArray(),
            IncludeReceiversChildren = _includeReceiversChildrenToggle.value,
            StartTime = TimeRange.StartTime,
            EndTime = TimeRange.EndTime,
            ChosenFrame = _gazeFrameField.ChosenFrame,
            UseHeadPose = _gazeFrameField.UseHeadPose,
            FovealVisionOpticalAxisAngle = _fovealAngleField.value,
            NSigmas = _nSigmasField.value,
            SamplePoints = (HeatmapSamplePoints)_samplePointsField.value,
            SamplesPerSquareMeter = _samplesPerSquareMeterField.value,
            GazePositionAction = _gazePositionActionField.ActionName,
            GazeRotationAction = _gazeRotationActionField.ActionName
        };

        // The gaze frame is the user's to choose when the record does not tell it.
        protected override string MissingInput(EyeGazeAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? _gazeFrameField.MissingInput ??
            module.CheckProjectionSupport(parameters.SamplePoints);

        protected override IEnumerator GenerationOf(EyeGazeAnalysisModuleParameters parameters) =>
            module.GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters);

        protected override ResultCard CardOf(EyeGazeAnalysisResult result, Func<Guid, string> nameOf) =>
            result.Parameters.Describe(result.MaxValue, result.GazeFrame, nameOf);

        // The gaze used, part of the result's provenance.
        protected override void AddNotes(VisualElement notes, EyeGazeAnalysisResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            notes.Add(exclusions);
        }

        public override string GetTitle()
        {
            return ViewerDockPanels.EyeGazeHeatmap;
        }
    }
}
