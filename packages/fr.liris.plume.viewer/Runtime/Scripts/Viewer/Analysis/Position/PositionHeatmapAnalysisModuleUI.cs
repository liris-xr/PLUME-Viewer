using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModuleUI : AnalysisModuleWithResultsUI<PositionHeatmapAnalysisModule,
        PositionHeatmapAnalysisResult, PositionHeatmapAnalysisModuleParameters>
    {
        public string defaultProjectionCasterId = "";
        public string defaultProjectionReceiversIds = "";

        private ObjectPickerField _projectionCasterField;
        private Vector3Field _projectionCasterOffsetField;
        private Toggle _includeReceiversChildrenToggle;

        protected new void Awake()
        {
            base.Awake();

            _projectionCasterField = Options.Q<ObjectPickerField>("projection-caster");
            _projectionCasterOffsetField = Options.Q<Vector3Field>("projection-caster-offset");
            _includeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
        }

        protected new void Start()
        {
            base.Start();

            _projectionCasterField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultProjectionCasterId),
                ObjectHints.Tagged("MainCamera"));
            ProjectionReceiversField.Hint = ObjectHints.Guids(defaultProjectionReceiversIds);
        }

        protected override PositionHeatmapAnalysisModuleParameters ReadParameters() => new()
        {
            CasterIdentifier = _projectionCasterField.References.FirstOrDefault(),
            CasterOffset = _projectionCasterOffsetField.value,
            ReceiversIdentifiers = ProjectionReceiversField.References.ToArray(),
            StartTime = TimeRange.StartTime,
            EndTime = TimeRange.EndTime,
            IncludeReceiversChildren = _includeReceiversChildrenToggle.value
        };

        protected override string MissingInput(PositionHeatmapAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? module.CheckProjectionSupport(HeatmapSamplePoints.UniformOverSurfaces);

        protected override IEnumerator GenerationOf(PositionHeatmapAnalysisModuleParameters parameters) =>
            module.GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters);

        protected override ResultCard CardOf(PositionHeatmapAnalysisResult result, Func<Guid, string> nameOf) =>
            result.Parameters.Describe(result.MaxValue, nameOf);

        public override string GetTitle()
        {
            return ViewerDockPanels.PositionHeatmap;
        }
    }
}
