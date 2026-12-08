using System;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModulePresenter : AnalysisModuleWithResultsPresenter<
        PositionHeatmapAnalysisModule, PositionHeatmapAnalysisResult, PositionHeatmapAnalysisModuleUI>
    {
        public string defaultProjectionCasterId = "";
        public string defaultProjectionReceiversIds = "";

        protected override void Start()
        {
            base.Start();

            ui.GenerateButton.clicked += OnClickGenerate;
            ui.CancelButton.clicked += OnClickCancel;
            ui.ProjectionCasterField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultProjectionCasterId), ObjectHints.Tagged("MainCamera"));
            ui.ProjectionReceiversField.Hint = ObjectHints.Guids(defaultProjectionReceiversIds);

            ui.clickedDeleteResult += OnClickDeleteResult;
            ui.clickedExportResult += OnClickExportResult;
            ui.toggledResultVisibility += OnToggleResultVisibility;
        }

        protected override string MissingInput() =>
            ui.ProjectionCasterField.References.Count == 0
                ? "Choose a caster to generate."
                : module.CheckProjectionInputs(player.Record, ui.TimeRange.StartTime, ui.TimeRange.EndTime,
                    ui.ProjectionReceiversField.References, HeatmapSamplePoints.UniformOverSurfaces);

        private void OnClickGenerate()
        {
            var parameters = new PositionHeatmapAnalysisModuleParameters
            {
                CasterIdentifier = ui.ProjectionCasterField.References.FirstOrDefault(),
                CasterOffset = ui.ProjectionCasterOffsetField.value,
                ReceiversIdentifiers = ui.ProjectionReceiversField.References.ToArray(),
                StartTime = ui.TimeRange.StartTime,
                EndTime = ui.TimeRange.EndTime,
                IncludeReceiversChildren = ui.IncludeReceiversChildrenToggle.value
            };

            var onFinishCallback = new Action<PositionHeatmapAnalysisResult>(result =>
            {
                module.AddResult(result);
                module.SetVisibleResult(result);

                if (player.GetVisibleHeatmapModule() != module)
                {
                    player.SetVisibleHeatmapModule(module);
                }

                ui.RefreshResults();
            });

            module.Generate(module.GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters,
                onFinishCallback));
        }

        private void OnClickCancel()
        {
            module.CancelGeneration();
        }

        private void OnClickDeleteResult(PositionHeatmapAnalysisResult result)
        {
            if (module.GetVisibleResult() == result && player.GetVisibleHeatmapModule() == module)
            {
                player.SetVisibleHeatmapModule(null);
            }

            module.RemoveResult(result);
            ui.RefreshResults();
        }

        private void OnClickExportResult(PositionHeatmapAnalysisResult result)
        {
            module.ExportResult(result);
        }

        private void OnToggleResultVisibility(PositionHeatmapAnalysisResult result, bool visible)
        {
            // Disable show/hide when generating
            if (player.GetModuleGenerating() == null)
            {
                if (visible)
                {
                    module.SetVisibleResult(result);

                    if (player.GetVisibleHeatmapModule() != module)
                    {
                        player.SetVisibleHeatmapModule(module);
                    }
                }
                else if (module.GetVisibleResult() == result)
                {
                    module.SetVisibleResult(null);

                    if (player.GetVisibleHeatmapModule() == module)
                    {
                        player.SetVisibleHeatmapModule(null);
                    }
                }
            }

            ui.RefreshResults();
        }
    }
}