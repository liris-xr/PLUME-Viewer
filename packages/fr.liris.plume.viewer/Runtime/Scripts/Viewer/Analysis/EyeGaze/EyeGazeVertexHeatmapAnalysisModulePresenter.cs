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
        public EyeGazeCoordinateSystem defaultCoordinateSystem = EyeGazeCoordinateSystem.Camera;
        public float defaultFovealVisionOpticalAxisAngle = 2.5f;
        public float defaultNSigmas = 4f;

        private Coroutine _generationCoroutine;

        protected override void Start()
        {
            base.Start();

            ui.GenerateButton.clicked += OnClickGenerate;
            ui.CancelButton.clicked += OnClickCancel;
            ui.XrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultXrCameraId), ObjectHints.Tagged("MainCamera"));
            ui.ProjectionReceiversField.Hint = ObjectHints.Guids(defaultProjectionReceiversIds);
            ui.GazePositionBindingField.Hint = InputBindingHints.Paths(defaultGazePositionBindingPath);
            ui.GazeRotationBindingField.Hint = InputBindingHints.Paths(defaultGazeRotationBindingPath);
            ui.EyeGazeCoordinateSystemEnumField.value = defaultCoordinateSystem;
            ui.FovealAngleField.value = defaultFovealVisionOpticalAxisAngle;
            ui.NSigmasField.value = defaultNSigmas;

            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;
        }

        private void OnClickGenerate()
        {
            module.SetVisibleResult(null);
            ui.GenerateButton.SetEnabled(false);

            var parameters = new EyeGazeAnalysisModuleParameters
            {
                XrCameraIdentifier = ui.XrCameraField.References.FirstOrDefault(),
                ReceiversIdentifiers = ui.ProjectionReceiversField.References.ToArray(),
                IncludeReceiversChildren = ui.IncludeReceiversChildrenToggle.value,
                StartTime = ui.TimeRange.StartTime,
                EndTime = ui.TimeRange.EndTime,
                CoordinateSystem = (EyeGazeCoordinateSystem)ui.EyeGazeCoordinateSystemEnumField.value,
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

            _generationCoroutine = StartCoroutine(
                module.GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters, onFinish));
        }

        private void OnClickCancel()
        {
            if (_generationCoroutine == null) return;
            StopCoroutine(_generationCoroutine);
            module.CancelGenerate();
            module.SetVisibleResult(null);
            ui.RefreshResults();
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
