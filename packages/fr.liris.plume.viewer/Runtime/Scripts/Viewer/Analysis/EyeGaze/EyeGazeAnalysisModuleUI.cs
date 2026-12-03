using System;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModuleUI : AnalysisModuleWithResultsUI<EyeGazeAnalysisModule, EyeGazeAnalysisResult>
    {
        public Action<EyeGazeAnalysisResult> clickedExportResult;

        public ObjectPickerField XrCameraField { get; private set; }
        public ObjectPickerField ProjectionReceiversField { get; private set; }
        public InputBindingField GazePositionBindingField { get; private set; }
        public InputBindingField GazeRotationBindingField { get; private set; }
        public EnumField EyeGazeCoordinateSystemEnumField { get; private set; }
        public Toggle IncludeReceiversChildrenToggle { get; set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NSigmasField { get; private set; }
        public FloatField SamplesPerSquareMeterField { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            XrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            ProjectionReceiversField = Options.Q<ObjectPickerField>("projection-receivers");
            GazePositionBindingField = Options.Q<InputBindingField>("gaze-position-binding");
            GazeRotationBindingField = Options.Q<InputBindingField>("gaze-rotation-binding");
            IncludeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
            EyeGazeCoordinateSystemEnumField = Options.Q<EnumField>("coordinate-system");
            FovealAngleField = Options.Q<FloatField>("foveal-angle");
            NSigmasField = Options.Q<FloatField>("n-sigmas");
            SamplesPerSquareMeterField = Options.Q<FloatField>("samples-per-sqm");
        }

        protected override bool IsShown(EyeGazeAnalysisResult result)
        {
            return module.GetVisibleResult() == result;
        }

        protected override void BindResultEntry(VisualElement resultEntry, EyeGazeAnalysisResult result)
        {
            resultEntry.Q("xr-camera").Q<Label>("value").text = result.Parameters.XrCameraIdentifier.ToString();
            resultEntry.Q("projection-receivers").Q<Label>("value").text =
                string.Join(",", result.Parameters.ReceiversIdentifiers);
            resultEntry.Q("start-time").Q<Label>("value").text = FormatTime(result.Parameters.StartTime);
            resultEntry.Q("end-time").Q<Label>("value").text = FormatTime(result.Parameters.EndTime);
            resultEntry.Q<Button>("export-btn").clicked += () => clickedExportResult?.Invoke(result);
        }

        public override string GetTitle()
        {
            return "Eye Gaze Heatmap";
        }
    }
}