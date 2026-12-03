using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeVertexHeatmapAnalysisModuleUI
        : AnalysisModuleWithResultsUI<EyeGazeVertexHeatmapAnalysisModule, EyeGazeVertexHeatmapResult>
    {
        public ObjectPickerField XrCameraField { get; private set; }
        public ObjectPickerField ProjectionReceiversField { get; private set; }
        public InputBindingField GazePositionBindingField { get; private set; }
        public InputBindingField GazeRotationBindingField { get; private set; }
        public Toggle IncludeReceiversChildrenToggle { get; private set; }
        public EnumField EyeGazeCoordinateSystemEnumField { get; private set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NSigmasField { get; private set; }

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
        }

        protected override bool IsShown(EyeGazeVertexHeatmapResult result)
        {
            return module.GetVisibleResult() == result;
        }

        protected override void BindResultEntry(VisualElement resultEntry, EyeGazeVertexHeatmapResult result)
        {
            resultEntry.Q("xr-camera").Q<Label>("value").text = result.Parameters.XrCameraIdentifier.ToString();
            resultEntry.Q("projection-receivers").Q<Label>("value").text =
                string.Join(",", result.Parameters.ReceiversIdentifiers);
            resultEntry.Q("start-time").Q<Label>("value").text = FormatTime(result.Parameters.StartTime);
            resultEntry.Q("end-time").Q<Label>("value").text = FormatTime(result.Parameters.EndTime);
        }

        public override string GetTitle() => "Eye Gaze Vertex Heatmap";
    }
}
