using System;
using System.Linq;
using PLUME.Viewer.Pickers;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class TrajectoryAnalysisModulePresenter : AnalysisModuleWithResultsPresenter<
        TrajectoryAnalysisModule, TrajectoryAnalysisModuleResult, TrajectoryAnalysisModuleUI>
    {
        public string defaultObjectId = "";
        /// <summary>Marker labels shown by default, separated by commas.</summary>
        public string defaultMarkers = "";
        public float defaultTeleportationTolerance = 0.1f;
        public bool defaultTeleportationSegments = true;
        public float defaultDecimationTolerance = 0.01f;
        public bool defaultIncludeRotations;

        protected override void Start()
        {
            base.Start();

            ui.GenerateButton.clicked += OnClickGenerate;
            ui.CancelButton.clicked += OnClickCancel;
            ui.ObjectField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultObjectId), ObjectHints.Tagged("MainCamera"));
            ui.MarkersField.value = string.Join("\n", defaultMarkers.Split(',').Select(marker => marker.Trim()));
            ui.TeleportationToleranceField.value = defaultTeleportationTolerance;
            ui.TeleportationSegments.value = defaultTeleportationSegments;
            ui.DecimationToleranceField.value = defaultDecimationTolerance;
            ui.IncludeRotations.value = defaultIncludeRotations;

            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;
        }

        // The trajectories do not change the materials of the replay, unlike the heatmaps.
        protected override void OnVisibleHeatmapModuleChanged(AnalysisModule visibleModule)
        {
        }

        protected override string MissingInput() =>
            ui.ObjectField.References.Count == 0 ? "Choose an object to generate." : null;

        private void OnClickGenerate()
        {
            var objectId = ui.ObjectField.References.FirstOrDefault();
            var markers = ui.MarkersField.Labels.ToArray();
            var teleportationSegments = ui.TeleportationSegments.value;
            var includeRotations = ui.IncludeRotations.value;
            var startTime = ui.TimeRange.StartTime;
            var endTime = ui.TimeRange.EndTime;

            var onFinishCallback = new Action<TrajectoryAnalysisModuleResult>(result =>
            {
                module.AddResult(result);
                module.SetResultVisibility(result, true);
                ui.RefreshResults();
            });

            var parameters = new TrajectoryAnalysisModuleParameters();
            parameters.ObjectIdentifier = objectId;
            parameters.VisibleMarkers = markers;
            parameters.IncludeRotations = includeRotations;
            parameters.TeleportationSegments = teleportationSegments;
            parameters.TeleportationTolerance = ui.TeleportationToleranceField.value;
            parameters.DecimationTolerance = ui.DecimationToleranceField.value;
            parameters.StartTime = startTime;
            parameters.EndTime = endTime;

            module.Generate(module.GenerateTrajectory(player.Record, player.RecordAssetBundle, parameters,
                onFinishCallback));
        }

        private void OnClickCancel()
        {
            module.CancelGeneration();
        }

        private void OnClickDeleteResult(TrajectoryAnalysisModuleResult result)
        {
            module.RemoveResult(result);
            ui.RefreshResults();
        }

        private void OnToggleResultVisibility(TrajectoryAnalysisModuleResult result, bool visible)
        {
            // Disable show/hide when generating
            if (player.GetModuleGenerating() == null)
            {
                module.SetResultVisibility(result, visible);
            }

            ui.RefreshResults();
        }
    }
}