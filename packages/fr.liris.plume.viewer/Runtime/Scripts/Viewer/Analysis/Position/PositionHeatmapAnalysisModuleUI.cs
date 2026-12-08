using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModuleUI : AnalysisModuleWithResultsUI<PositionHeatmapAnalysisModule,
        PositionHeatmapAnalysisResult>
    {
        public ObjectPickerField ProjectionCasterField { get; private set; }
        public Vector3Field ProjectionCasterOffsetField { get; private set; }
        public Toggle IncludeReceiversChildrenToggle { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            ProjectionCasterField = Options.Q<ObjectPickerField>("projection-caster");
            ProjectionCasterOffsetField = Options.Q<Vector3Field>("projection-caster-offset");
            IncludeReceiversChildrenToggle = Options.Q<Toggle>("include-receivers-children");
        }

        protected override string ResultKind => "Position";

        protected override (ulong StartTime, ulong EndTime, string Source, string Outcome) SummaryOf(
            PositionHeatmapAnalysisResult result) =>
            (result.Parameters.StartTime, result.Parameters.EndTime,
                $"{Brief(new[] { result.Parameters.CasterIdentifier }, "objects")} → " +
                Brief(result.Parameters.ReceiversIdentifiers, "receivers"),
                $"Peak presence time: {result.MaxValue:0.###} s");

        protected override void BindResultEntry(VisualElement resultEntry, PositionHeatmapAnalysisResult result)
        {
            var parameters = result.Parameters;
            var caster = new[] { parameters.CasterIdentifier };
            resultEntry.Q<Label>("result-outcome").tooltip =
                "Accumulated presence time at the most-occupied point, Gaussian-weighted.";
            ShowObjects(resultEntry.Q("projection-caster").Q<Label>("value"), caster);
            resultEntry.Q("projection-caster-offset").Q<Label>("value").text = parameters.CasterOffset.ToString();
            ShowObjects(resultEntry.Q("projection-receivers").Q<Label>("value"), parameters.ReceiversIdentifiers);
            resultEntry.Q("include-children").Q<Label>("value").text = YesNo(parameters.IncludeReceiversChildren);
            resultEntry.Q<Button>("export-btn").clicked += () => ExportToFolder(result,
                (folder, name) => MeshHeatmapExport.Existing(result, folder, name),
                (folder, name) => MeshHeatmapExport.Write(result, folder, name));
        }

        public override string GetTitle()
        {
            return ViewerDockPanels.PositionHeatmap;
        }
    }
}