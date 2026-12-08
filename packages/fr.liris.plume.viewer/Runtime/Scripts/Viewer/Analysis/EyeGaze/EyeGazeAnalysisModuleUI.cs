using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModuleUI : AnalysisModuleWithResultsUI<EyeGazeAnalysisModule, EyeGazeAnalysisResult>
    {
        public Action<EyeGazeAnalysisResult> clickedExportResult;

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
            ResultsFoldout.Insert(0, MeshHeatmapOverlay.CreateOpacitySlider());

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

        protected override bool IsShown(EyeGazeAnalysisResult result)
        {
            return module.GetVisibleResult() == result;
        }

        protected override void BindResultEntry(VisualElement resultEntry, EyeGazeAnalysisResult result)
        {
            var parameters = result.Parameters;
            resultEntry.Q("sample-points").Q<Label>("value").text =
                parameters.SamplePoints == HeatmapSamplePoints.UniformOverSurfaces
                    ? $"Uniform over surfaces ({parameters.SamplesPerSquareMeter:0.##}/m²)"
                    : "Mesh vertices";
            var catalog = RecordObjectCatalog.For(player.Record);
            ShowObjects(resultEntry.Q("xr-camera").Q<Label>("value"), catalog, new[] { parameters.XrCameraIdentifier });
            ShowObjects(resultEntry.Q("projection-receivers").Q<Label>("value"), catalog,
                parameters.ReceiversIdentifiers);
            resultEntry.Q("start-time").Q<Label>("value").text = FormatTime(parameters.StartTime);
            resultEntry.Q("end-time").Q<Label>("value").text = FormatTime(parameters.EndTime);
            resultEntry.Q("gaze-frame").Q<Label>("value").text = result.GazeFrame?.ToString() ?? "";
            var exclusions = new EyeGazeExclusionsFoldout();
            exclusions.Show(result.GazeFrame?.Tally);
            resultEntry.Q("gaze-frame").Q("frame").Add(exclusions);
            resultEntry.Q<Button>("export-btn").clicked += () => clickedExportResult?.Invoke(result);
        }

        // The objects by the names the hierarchy shows, with their paths and ids in the tooltip.
        private static void ShowObjects(Label label, RecordObjectCatalog catalog, IEnumerable<Guid> objects)
        {
            var infos = objects.Select(guid => (Guid: guid, Info: catalog.TryGet(guid, out var info) ? info : null))
                .ToList();
            label.text = string.Join(", ", infos.Select(o => o.Info?.Name ?? o.Guid.ToString("N")));
            label.tooltip = string.Join("\n", infos.Select(o => $"{o.Info?.Path ?? "Missing object"} (ID: {o.Guid:N})"));
        }

        public override string GetTitle()
        {
            return "Eye Gaze Heatmap";
        }
    }
}