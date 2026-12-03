using System;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModuleUI : AnalysisModuleWithResultsUI<PositionHeatmapAnalysisModule,
        PositionHeatmapAnalysisResult>
    {
        public Action<PositionHeatmapAnalysisResult> clickedExportResult;

        public ObjectPickerField ProjectionCasterField { get; private set; }
        public Vector3Field ProjectionCasterOffsetField { get; private set; }
        public ObjectPickerField ProjectionReceiversField { get; private set; }
        public Toggle IncludeReceiversChildrenToggle { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            ProjectionCasterField = Options.Q<ObjectPickerField>("projection-caster");
            ProjectionCasterOffsetField = Options.Q<Vector3Field>("projection-caster-offset");
            ProjectionReceiversField = Options.Q<ObjectPickerField>("projection-receivers");
            IncludeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
        }

        protected override bool IsShown(PositionHeatmapAnalysisResult result)
        {
            return module.GetVisibleResult() == result;
        }

        protected override void BindResultEntry(VisualElement resultEntry, PositionHeatmapAnalysisResult result)
        {
            resultEntry.Q("projection-caster").Q<Label>("value").text = result.Parameters.CasterIdentifier.ToString();
            resultEntry.Q("projection-caster-offset").Q<Label>("value").text =
                result.Parameters.CasterOffset.ToString();
            resultEntry.Q("projection-receivers").Q<Label>("value").text =
                string.Join(",", result.Parameters.ReceiversIdentifiers);
            resultEntry.Q("start-time").Q<Label>("value").text = FormatTime(result.Parameters.StartTime);
            resultEntry.Q("end-time").Q<Label>("value").text = FormatTime(result.Parameters.EndTime);
            resultEntry.Q<Button>("export-btn").clicked += () => clickedExportResult?.Invoke(result);
        }

        public override string GetTitle()
        {
            return "Position heatmap";
        }
    }
}