using System;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModuleUI : AnalysisModuleWithResultsUI<EyeGazeAnalysisModule, EyeGazeAnalysisResult>
    {
        public Player.Player player;

        public VisualTreeAsset resultEntryTemplate;

        public Action<EyeGazeAnalysisResult> clickedDeleteResult;
        public Action<EyeGazeAnalysisResult> clickedExportResult;
        public Action<EyeGazeAnalysisResult, bool> toggledResultVisibility;

        public Button GenerateButton { get; private set; }
        public ProgressBar GenerationProgressBar { get; private set; }
        public VisualElement GeneratingPanel { get; private set; }
        public Button CancelButton { get; private set; }
        public ObjectPickerField XrCameraField { get; private set; }
        public ObjectPickerField ProjectionReceiversField { get; private set; }
        public InputBindingField GazePositionBindingField { get; private set; }
        public InputBindingField GazeRotationBindingField { get; private set; }
        public TimeRangeElement TimeRange { get; private set; }
        public EnumField EyeGazeCoordinateSystemEnumField { get; private set; }
        public Toggle IncludeReceiversChildrenToggle { get; set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NSigmasField { get; private set; }
        public FloatField SamplesPerSquareMeterField { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            GenerateButton = Options.Q<Button>("generate-btn");
            GeneratingPanel = Options.Q("generating");
            CancelButton = GeneratingPanel.Q<Button>("cancel-btn");
            GenerationProgressBar = GeneratingPanel.Q<ProgressBar>("progress-bar");
            XrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            ProjectionReceiversField = Options.Q<ObjectPickerField>("projection-receivers");
            GazePositionBindingField = Options.Q<InputBindingField>("gaze-position-binding");
            GazeRotationBindingField = Options.Q<InputBindingField>("gaze-rotation-binding");
            IncludeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
            TimeRange = Options.Q<TimeRangeElement>("time-range");
            EyeGazeCoordinateSystemEnumField = Options.Q<EnumField>("coordinate-system");
            FovealAngleField = Options.Q<FloatField>("foveal-angle");
            NSigmasField = Options.Q<FloatField>("n-sigmas");
            SamplesPerSquareMeterField = Options.Q<FloatField>("samples-per-sqm");
        }

        public override void RefreshResults()
        {
            if (module.GetResultsCount() > 0)
            {
                ResultsEmptyLabel.style.display = DisplayStyle.None;
                ResultsFoldout.style.display = DisplayStyle.Flex;
            }
            else
            {
                ResultsEmptyLabel.style.display = DisplayStyle.Flex;
                ResultsFoldout.style.display = DisplayStyle.None;
            }

            Results.Clear();

            for (var resultIdx = 0; resultIdx < module.GetResultsCount(); ++resultIdx)
            {
                var result = module.GetResults().ElementAt(resultIdx);

                var resultEntry = resultEntryTemplate.Instantiate();
                var startTimeStr = TimeSpan.FromMilliseconds(result.Parameters.StartTime / 1_000_000.0)
                    .ToString(@"hh\:mm\:ss\.fff");
                var endTimeStr = TimeSpan.FromMilliseconds(result.Parameters.EndTime / 1_000_000.0)
                    .ToString(@"hh\:mm\:ss\.fff");
                var projectionReceiversIds = string.Join(",", result.Parameters.ReceiversIdentifiers);

                resultEntry.Q("xr-camera").Q<Label>("value").text = result.Parameters.XrCameraIdentifier.ToString();
                resultEntry.Q("projection-receivers").Q<Label>("value").text = projectionReceiversIds;
                resultEntry.Q("start-time").Q<Label>("value").text = startTimeStr;
                resultEntry.Q("end-time").Q<Label>("value").text = endTimeStr;

                resultEntry.Q<Label>("result-index").text = $"#{resultIdx + 1}";
                resultEntry.Q<Button>("delete-btn").clicked += () => clickedDeleteResult?.Invoke(result);
                resultEntry.Q<Button>("export-btn").clicked += () => clickedExportResult?.Invoke(result);
                resultEntry.Q<ToggleButton>("show-btn").toggled +=
                    state => toggledResultVisibility?.Invoke(result, state);
                resultEntry.Q<ToggleButton>("show-btn").SetStateWithoutNotify(module.GetVisibleResult() == result);

                Results.Add(resultEntry);
            }
        }

        public void RefreshTimeRangeLimits()
        {
            TimeRange.LowLimit = 0u;
            TimeRange.HighLimit = player.Record.Duration;
        }

        public override string GetTitle()
        {
            return "Eye Gaze Heatmap";
        }
    }
}