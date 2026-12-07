using System;
using System.Linq;
using PLUME.Sample.Unity;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModulePresenter : AnalysisModuleWithResultsPresenter<
        EyeGazeAnalysisModule, EyeGazeAnalysisResult, EyeGazeAnalysisModuleUI>
    {
        public string defaultXrCameraId = "";
        public string defaultProjectionReceiversIds = "";
        public float defaultFovealVisionOpticalAxisAngle = 2.5f;
        public float defaultNSigmas = 4f;
        public float defaultSamplesPerSquareMeter = 1000f;

        protected override void Start()
        {
            base.Start();

            ui.GenerateButton.clicked += OnClickGenerate;
            ui.CancelButton.clicked += OnClickCancel;
            ui.XrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultXrCameraId), ObjectHints.Tagged("MainCamera"));
            ui.ProjectionReceiversField.Hint = ObjectHints.Guids(defaultProjectionReceiversIds);
            ui.GazePositionActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/position");
            ui.GazeRotationActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/rotation");
            ui.FovealAngleField.value = defaultFovealVisionOpticalAxisAngle;
            ui.NSigmasField.value = defaultNSigmas;
            ui.SamplesPerSquareMeterField.value = defaultSamplesPerSquareMeter;
            
            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.clickedExportResult += OnClickExportResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;
        }

        private Record _sourceRecord;

        protected override void FixedUpdate()
        {
            base.FixedUpdate();

            if (!player.IsRecordLoaded)
                return;

            // One gaze source per record, shared with the other gaze modules.
            if (_sourceRecord != player.Record)
            {
                _sourceRecord = player.Record;
                EyeGazeSourceSettings.For(player.Record).Bind(ui.XrCameraField, ui.GazePositionActionField,
                    ui.GazeRotationActionField, ui.GazeFrameField);
            }

            ui.GazeFrameField.Refresh(player.Record, ui.XrCameraField.References.FirstOrDefault(),
                ui.GazePositionActionField.ActionName, ui.GazeRotationActionField.ActionName, ui.TimeRange.StartTime,
                ui.TimeRange.EndTime);
        }

        protected override string MissingInput() =>
            ui.XrCameraField.References.Count == 0 ? "Choose the XR camera to generate."
            : MissingSamples(ui.GazePositionActionField.ActionName, ui.GazeRotationActionField.ActionName)
              ?? ui.GazeFrameField.MissingInput
              ?? module.CheckProjectionInputs(player.Record, ui.TimeRange.StartTime, ui.TimeRange.EndTime,
                  ui.ProjectionReceiversField.References, (HeatmapSamplePoints)ui.SamplePointsField.value);

        // The samples are read again only once the actions change, the record's samples being many.
        private (Record Record, string Position, string Rotation) _checkedActions;
        private string _missingSamples;

        private string MissingSamples(string positionAction, string rotationAction)
        {
            var actions = (player.Record, positionAction, rotationAction);
            if (actions == _checkedActions)
                return _missingSamples;

            _checkedActions = actions;
            var inputActions = player.Record.InputActions;
            _missingSamples = EyeGazeDiagnostics.DescribeMissingSamples(inputActions,
                EyeGazeSamples.Of(inputActions, positionAction, InputAction.ValueOneofCase.Vector3), positionAction,
                EyeGazeSamples.Of(inputActions, rotationAction, InputAction.ValueOneofCase.Quaternion),
                rotationAction);
            return _missingSamples;
        }

        private void OnClickGenerate()
        {
            var generationParameters = new EyeGazeAnalysisModuleParameters
            {
                XrCameraIdentifier = ui.XrCameraField.References.FirstOrDefault(),
                ReceiversIdentifiers = ui.ProjectionReceiversField.References.ToArray(),
                IncludeReceiversChildren = ui.IncludeReceiversChildrenToggle.value,
                StartTime = ui.TimeRange.StartTime,
                EndTime = ui.TimeRange.EndTime,
                ChosenFrame = ui.GazeFrameField.ChosenFrame,
                UseHeadPose = ui.GazeFrameField.UseHeadPose,
                FovealVisionOpticalAxisAngle = ui.FovealAngleField.value,
                NSigmas = ui.NSigmasField.value,
                SamplePoints = (HeatmapSamplePoints)ui.SamplePointsField.value,
                SamplesPerSquareMeter = ui.SamplesPerSquareMeterField.value,
                GazePositionAction = ui.GazePositionActionField.ActionName,
                GazeRotationAction = ui.GazeRotationActionField.ActionName
            };

            var onFinishCallback = new Action<EyeGazeAnalysisResult>(result =>
            {
                module.AddResult(result);
                module.SetVisibleResult(result);

                if (player.GetVisibleHeatmapModule() != module)
                {
                    player.SetVisibleHeatmapModule(module);
                }

                ui.RefreshResults();
            });

            module.Generate(module.GenerateHeatmap(player.Record, player.RecordAssetBundle, generationParameters,
                onFinishCallback));
        }

        private void OnClickCancel()
        {
            module.CancelGeneration();
        }

        private void OnClickDeleteResult(EyeGazeAnalysisResult result)
        {
            if (module.GetVisibleResult() == result && player.GetVisibleHeatmapModule() == module)
            {
                player.SetVisibleHeatmapModule(null);
            }

            module.RemoveResult(result);
            ui.RefreshResults();
        }

        private void OnClickExportResult(EyeGazeAnalysisResult result)
        {
            module.ExportResult(result);
        }

        private void OnToggleResultVisibility(EyeGazeAnalysisResult result, bool visible)
        {
            // Disable show/hide when generating
            if (player.GetModuleGenerating() == null)
            {
                if (visible)
                {
                    module.SetVisibleResult(result);

                    if (player.GetVisibleHeatmapModule() != module)
                    {
                        player.SetVisibleHeatmapModule(module);
                    }
                }
                else if (module.GetVisibleResult() == result)
                {
                    module.SetVisibleResult(null);

                    if (player.GetVisibleHeatmapModule() == module)
                    {
                        player.SetVisibleHeatmapModule(null);
                    }
                }
            }

            ui.RefreshResults();
        }
    }
}