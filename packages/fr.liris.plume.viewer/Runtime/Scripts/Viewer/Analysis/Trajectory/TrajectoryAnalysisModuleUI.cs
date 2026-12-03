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
        public TextField TeleportationToleranceTextField { get; private set; }
        public TextField DecimationToleranceTextField { get; private set; }
        public Toggle IncludeRotations { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            ObjectField = Options.Q<ObjectPickerField>("object-id");
            MarkersField = Options.Q<MarkerPickerField>("markers");
            TeleportationSegments = Options.Q<Toggle>("teleportation-segments");
            TeleportationToleranceTextField = Options.Q<TextField>("teleportation-tolerance");
            DecimationToleranceTextField = Options.Q<TextField>("decimation-tolerance");
            IncludeRotations = Options.Q<Toggle>("include-rotations");
        }

        protected override bool IsShown(TrajectoryAnalysisModuleResult result)
        {
            return module.GetVisibleResults().Contains(result);
        }

        protected override void BindResultEntry(VisualElement resultEntry, TrajectoryAnalysisModuleResult result)
        {
            var parameters = result.GenerationParameters;
            var markersStr = string.Join(",", parameters.VisibleMarkers);

            resultEntry.Q("object-id").Q<Label>("value").text = string.Join(",", parameters.ObjectIdentifier);
            resultEntry.Q("markers").Q<Label>("value").text = markersStr.Length > 0 ? markersStr : "None";
            resultEntry.Q("markers").Q<Label>("value").style.unityFontStyleAndWeight =
                markersStr.Length > 0 ? FontStyle.Normal : FontStyle.Italic;
            resultEntry.Q("teleportation-tolerance").Q<Label>("value").text =
                parameters.TeleportationTolerance.ToString(CultureInfo.InvariantCulture);
            resultEntry.Q("decimation-tolerance").Q<Label>("value").text =
                parameters.DecimationTolerance.ToString(CultureInfo.InvariantCulture);
            resultEntry.Q("include-rotations").Q<Toggle>("value").value = parameters.IncludeRotations;
            resultEntry.Q("include-rotations").Q<Toggle>("value").SetEnabled(false);
            resultEntry.Q("start-time").Q<Label>("value").text = FormatTime(parameters.StartTime);
            resultEntry.Q("end-time").Q<Label>("value").text = FormatTime(parameters.EndTime);
            resultEntry.Q("segments-count").Q<Label>("value").text = result.Segments.Length.ToString();
        }

        public override string GetTitle()
        {
            return "Trajectory";
        }
    }
}