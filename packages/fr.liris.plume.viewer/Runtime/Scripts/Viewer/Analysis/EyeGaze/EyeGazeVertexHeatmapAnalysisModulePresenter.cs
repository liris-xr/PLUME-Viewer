using System;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeVertexHeatmapAnalysisModulePresenter : AnalysisModuleWithResultsPresenter<
        EyeGazeVertexHeatmapAnalysisModule, EyeGazeVertexHeatmapResult, EyeGazeVertexHeatmapAnalysisModuleUI>
    {
        public string defaultXrCameraId = "";
        public string defaultProjectionReceiversIds = "";
        public string defaultGazePositionBindingPath = "<EyeGaze>/pose/position";
        public string defaultGazeRotationBindingPath = "<EyeGaze>/pose/rotation";
        public float defaultFovealVisionOpticalAxisAngle = 2.5f;
        public float defaultNSigmas = 4f;

        protected override void Start()
        {
            base.Start();

            ui.GenerateButton.clicked += OnClickGenerate;
            ui.CancelButton.clicked += OnClickCancel;
            ui.XrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultXrCameraId), ObjectHints.Tagged("MainCamera"));
            ui.ProjectionReceiversField.Hint = ObjectHints.Guids(defaultProjectionReceiversIds);
            ui.GazePositionBindingField.Hint = InputBindingHints.Paths(defaultGazePositionBindingPath);
            ui.GazeRotationBindingField.Hint = InputBindingHints.Paths(defaultGazeRotationBindingPath);
            ui.FovealAngleField.value = defaultFovealVisionOpticalAxisAngle;
            ui.NSigmasField.value = defaultNSigmas;

            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;
        }

        protected override void FixedUpdate()
        {
            base.FixedUpdate();

            if (!player.IsRecordLoaded)
                return;

            ui.GazeFrameField.Refresh(player.Record, ui.XrCameraField.References.FirstOrDefault(),
                ui.GazePositionBindingField.Path, ui.GazeRotationBindingField.Path, ui.TimeRange.StartTime,
                ui.TimeRange.EndTime);

            if (!ui.GazeFrameField.ReadyToGenerate)
                ui.GenerateButton.SetEnabled(false);
        }

        private void OnClickGenerate()
        {
            var parameters = new EyeGazeAnalysisModuleParameters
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
                GazePositionBindingPath = ui.GazePositionBindingField.Path,
                GazeRotationBindingPath = ui.GazeRotationBindingField.Path
            };

            var onFinish = new Action<EyeGazeVertexHeatmapResult>(result =>
            {
                module.AddResult(result);
                module.SetVisibleResult(result);

                if (player.GetVisibleHeatmapModule() != module)
                    player.SetVisibleHeatmapModule(module);

                ui.RefreshResults();
            });

            module.Generate(module.GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters, onFinish));
        }

        private void OnClickCancel()
        {
            module.CancelGeneration();
        }

        private void OnClickDeleteResult(EyeGazeVertexHeatmapResult result)
        {
            if (module.GetVisibleResult() == result && player.GetVisibleHeatmapModule() == module)
                player.SetVisibleHeatmapModule(null);

            module.RemoveResult(result);
            ui.RefreshResults();
        }

        private void OnToggleResultVisibility(EyeGazeVertexHeatmapResult result, bool visible)
        {
            if (player.GetModuleGenerating() != null)
                return;

            if (visible)
            {
                module.SetVisibleResult(result);

                if (player.GetVisibleHeatmapModule() != module)
                    player.SetVisibleHeatmapModule(module);
            }
            else if (module.GetVisibleResult() == result)
            {
                module.SetVisibleResult(null);

                if (player.GetVisibleHeatmapModule() == module)
                    player.SetVisibleHeatmapModule(null);
            }

            ui.RefreshResults();
        }
    }
}
