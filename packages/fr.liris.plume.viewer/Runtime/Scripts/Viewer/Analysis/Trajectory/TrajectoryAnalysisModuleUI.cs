using System.Globalization;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class
        TrajectoryAnalysisModuleUI : AnalysisModuleWithResultsUI<TrajectoryAnalysisModule,
        TrajectoryAnalysisModuleResult>
    {
        public ObjectPickerField ObjectField { get; private set; }
        public MarkerPickerField MarkersField { get; private set; }
        public Toggle TeleportationSegments { get; private set; }
        public FloatField TeleportationToleranceField { get; private set; }
        public FloatField DecimationToleranceField { get; private set; }
        public Toggle IncludeRotations { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            ObjectField = Options.Q<ObjectPickerField>("object-id");
            MarkersField = Options.Q<MarkerPickerField>("markers");
            TeleportationSegments = Options.Q<Toggle>("teleportation-segments");
            TeleportationToleranceField = Options.Q<FloatField>("teleportation-tolerance");
            DecimationToleranceField = Options.Q<FloatField>("decimation-tolerance");
            IncludeRotations = Options.Q<Toggle>("include-rotations");
        }

        protected override bool IsShown(TrajectoryAnalysisModuleResult result)
        {
            return module.GetVisibleResults().Contains(result);
        }

        protected override (ulong StartTime, ulong EndTime, string Outcome) SummaryOf(
            TrajectoryAnalysisModuleResult result) =>
            (result.GenerationParameters.StartTime, result.GenerationParameters.EndTime,
                $"Segments: {result.Segments.Length}");

        protected override void BindResultEntry(VisualElement resultEntry, TrajectoryAnalysisModuleResult result)
        {
            var parameters = result.GenerationParameters;
            var markersStr = string.Join(", ", parameters.VisibleMarkers);
            var trajectoryObject = new[] { parameters.ObjectIdentifier };

            resultEntry.Q<Label>("result-source").text = Brief(trajectoryObject, "objects");
            ShowObjects(resultEntry.Q("object-id").Q<Label>("value"), trajectoryObject);
            resultEntry.Q("markers").Q<Label>("value").text = markersStr.Length > 0 ? markersStr : "None";
            resultEntry.Q("markers").Q<Label>("value").style.unityFontStyleAndWeight =
                markersStr.Length > 0 ? FontStyle.Normal : FontStyle.Italic;
            resultEntry.Q("include-rotations").Q<Label>("value").text = YesNo(parameters.IncludeRotations);
            resultEntry.Q("teleportation-tolerance").Q<Label>("value").text =
                parameters.TeleportationTolerance.ToString(CultureInfo.InvariantCulture);
            resultEntry.Q("teleportation-segments").Q<Label>("value").text = YesNo(parameters.TeleportationSegments);
            resultEntry.Q("decimation-tolerance").Q<Label>("value").text =
                parameters.DecimationTolerance.ToString(CultureInfo.InvariantCulture);
        }

        public override string GetTitle()
        {
            return ViewerDockPanels.Trajectory;
        }
    }
}