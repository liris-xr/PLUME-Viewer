using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class
        TrajectoryAnalysisModuleUI : AnalysisModuleWithResultsUI<TrajectoryAnalysisModule,
        TrajectoryAnalysisModuleResult, TrajectoryAnalysisModuleParameters>
    {
        public string defaultObjectId = "";
        /// <summary>Marker labels shown by default, separated by commas.</summary>
        public string defaultMarkers = "";
        public float defaultTeleportationTolerance = 0.1f;
        public bool defaultTeleportationSegments = true;
        public float defaultDecimationTolerance = 0.01f;
        public bool defaultIncludeRotations;

        private ObjectPickerField _objectField;
        private MarkerPickerField _markersField;
        private Toggle _teleportationSegments;
        private FloatField _teleportationToleranceField;
        private FloatField _decimationToleranceField;
        private Toggle _includeRotations;

        protected new void Awake()
        {
            base.Awake();

            _objectField = Options.Q<ObjectPickerField>("object-id");
            _markersField = Options.Q<MarkerPickerField>("markers");
            _teleportationSegments = Options.Q<Toggle>("teleportation-segments");
            _teleportationToleranceField = Options.Q<FloatField>("teleportation-tolerance");
            _decimationToleranceField = Options.Q<FloatField>("decimation-tolerance");
            _includeRotations = Options.Q<Toggle>("include-rotations");
        }

        protected new void Start()
        {
            base.Start();

            _objectField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultObjectId),
                ObjectHints.Tagged("MainCamera"));
            _markersField.value = string.Join("\n", defaultMarkers.Split(',').Select(marker => marker.Trim()));
            _teleportationToleranceField.value = defaultTeleportationTolerance;
            _teleportationSegments.value = defaultTeleportationSegments;
            _decimationToleranceField.value = defaultDecimationTolerance;
            _includeRotations.value = defaultIncludeRotations;
        }

        protected override TrajectoryAnalysisModuleParameters ReadParameters() => new()
        {
            ObjectIdentifier = _objectField.References.FirstOrDefault(),
            VisibleMarkers = _markersField.Labels.ToArray(),
            IncludeRotations = _includeRotations.value,
            TeleportationSegments = _teleportationSegments.value,
            TeleportationTolerance = _teleportationToleranceField.value,
            DecimationTolerance = _decimationToleranceField.value,
            StartTime = TimeRange.StartTime,
            EndTime = TimeRange.EndTime
        };

        protected override IEnumerator GenerationOf(TrajectoryAnalysisModuleParameters parameters) =>
            module.GenerateTrajectory(player.Record, player.RecordAssetBundle, parameters);

        protected override ResultCard CardOf(TrajectoryAnalysisModuleResult result, Func<Guid, string> nameOf) =>
            result.GenerationParameters.Describe(result.Segments.Count, nameOf);

        public override string GetTitle()
        {
            return ViewerDockPanels.Trajectory;
        }
    }
}
