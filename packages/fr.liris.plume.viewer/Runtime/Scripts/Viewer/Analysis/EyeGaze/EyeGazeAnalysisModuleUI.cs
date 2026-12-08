using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModuleUI : AnalysisModuleWithResultsUI<EyeGazeAnalysisModule, EyeGazeAnalysisResult>
    {
        public ObjectPickerField XrCameraField { get; private set; }
        public InputActionField GazePositionActionField { get; private set; }
        public InputActionField GazeRotationActionField { get; private set; }
        public EyeGazeFrameField GazeFrameField { get; private set; }
        public Toggle IncludeReceiversChildrenToggle { get; set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NSigmasField { get; private set; }
        public EnumField SamplePointsField { get; private set; }
        public FloatField SamplesPerSquareMeterField { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            XrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            GazePositionActionField = Options.Q<InputActionField>("gaze-position-action");
            GazeRotationActionField = Options.Q<InputActionField>("gaze-rotation-action");
            IncludeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
            GazeFrameField = Options.Q<EyeGazeFrameField>("gaze-frame");
            FovealAngleField = Options.Q<FloatField>("foveal-angle");
            NSigmasField = Options.Q<FloatField>("n-sigmas");
            SamplePointsField = Options.Q<EnumField>("sample-points");
            SamplesPerSquareMeterField = Options.Q<FloatField>("samples-per-sqm");

            // The density is that of the points uniform over surfaces.
            SamplePointsField.RegisterValueChangedCallback(_ => ShowDensityField());
            ShowDensityField();
        }

        private void ShowDensityField()
        {
            SamplesPerSquareMeterField.style.display =
                (HeatmapSamplePoints)SamplePointsField.value == HeatmapSamplePoints.UniformOverSurfaces
                    ? DisplayStyle.Flex
                    : DisplayStyle.None;
        }

        protected override string ResultKind => "Eye gaze";

        protected override (ulong StartTime, ulong EndTime, string Source, string Outcome) SummaryOf(
            EyeGazeAnalysisResult result) =>
            (result.Parameters.StartTime, result.Parameters.EndTime,
                $"{Brief(new[] { result.Parameters.XrCameraIdentifier }, "cameras")} → " +
                Brief(result.Parameters.ReceiversIdentifiers, "receivers"),
                $"Peak gaze duration: {result.MaxValue:0.###} s");

        protected override void BindResultEntry(VisualElement resultEntry, EyeGazeAnalysisResult result)
        {
            var parameters = result.Parameters;
            var camera = new[] { parameters.XrCameraIdentifier };
            resultEntry.Q<Label>("result-outcome").tooltip =
                "Accumulated gaze duration at the most-viewed point, Gaussian-weighted (like an absolute-duration " +
                "heatmap, computed from raw gaze rather than fixations).";

            // The gaze used, part of the result's provenance.
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            resultEntry.Q("result-notes").Add(exclusions);

            ShowObjects(resultEntry.Q("xr-camera").Q<Label>("value"), camera);
            resultEntry.Q("gaze-position-action").Q<Label>("value").text = parameters.GazePositionAction;
            resultEntry.Q("gaze-rotation-action").Q<Label>("value").text = parameters.GazeRotationAction;
            resultEntry.Q("gaze-frame").Q<Label>("value").text = result.GazeFrame?.ToString() ?? "";
            ShowObjects(resultEntry.Q("projection-receivers").Q<Label>("value"), parameters.ReceiversIdentifiers);
            resultEntry.Q("include-children").Q<Label>("value").text = YesNo(parameters.IncludeReceiversChildren);
            resultEntry.Q("foveal-angle").Q<Label>("value").text = $"{parameters.FovealVisionOpticalAxisAngle:0.##}°";
            resultEntry.Q("n-sigmas").Q<Label>("value").text = $"{parameters.NSigmas:0.##}";
            resultEntry.Q("sample-points").Q<Label>("value").text =
                parameters.SamplePoints == HeatmapSamplePoints.UniformOverSurfaces
                    ? $"Uniform over surfaces ({parameters.SamplesPerSquareMeter:0.##}/m²)"
                    : "Mesh vertices";
            resultEntry.Q<Button>("export-btn").clicked += () => ExportToFolder(result,
                (folder, name) => MeshHeatmapExport.Existing(result, folder, name),
                (folder, name) => MeshHeatmapExport.Write(result, folder, name));
        }

        public override string GetTitle()
        {
            return ViewerDockPanels.EyeGazeHeatmap;
        }
    }
}