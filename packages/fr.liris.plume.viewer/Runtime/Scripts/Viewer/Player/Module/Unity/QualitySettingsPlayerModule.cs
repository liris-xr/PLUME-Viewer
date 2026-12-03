using PLUME.Sample.Unity.Settings;
using PLUME.Viewer.Analysis;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class QualitySettingsPlayerModule : PlayerModule
    {
        // Restored on destroy: in the editor, a render pipeline switched in play mode stays switched afterwards.
        private RenderPipelineAsset _viewerRenderPipeline;
        private int _viewerQualityLevel;
        private bool _renderPipelineReplaced;
        private bool _missingRenderPipelineReported;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            if (rawSample.Payload is QualitySettingsUpdate qualitySettingsUpdate)
            {
                // While a heatmap owns the render pipeline (switched to URP), do not let the record's replayed
                // pipeline reset it back to HDRP.
                if (HeatmapPipelineSwitcher.IsActive)
                    return;

                if (!_renderPipelineReplaced)
                {
                    _viewerRenderPipeline = QualitySettings.renderPipeline;
                    _viewerQualityLevel = QualitySettings.GetQualityLevel();
                    _renderPipelineReplaced = true;
                }

                // Before the render pipeline, which changing the level also changes. A level the viewer lacks is
                // skipped.
                if (qualitySettingsUpdate.HasLevel && qualitySettingsUpdate.Level >= 0 &&
                    qualitySettingsUpdate.Level < QualitySettings.names.Length &&
                    qualitySettingsUpdate.Level != QualitySettings.GetQualityLevel())
                    QualitySettings.SetQualityLevel(qualitySettingsUpdate.Level, true);

                // The level's render pipeline, or else the default one, renders the record. Recorded again at every
                // keyframe: only a change is applied.
                var renderPipelineId = qualitySettingsUpdate.RenderPipelineAsset ??
                                       Player.Instance.Record.graphicsSettings.DefaultRenderPipelineAsset;
                var renderPipelinePath = ctx.Ids.GetAssetBundlePath(renderPipelineId);
                if (string.IsNullOrEmpty(renderPipelinePath))
                    return;

                var renderPipeline = RecordRenderPipelines.Renderable(
                    ctx.GetOrDefaultAssetByIdentifier<RenderPipelineAsset>(renderPipelineId));
                if (renderPipeline != null)
                {
                    // The level's own asset as recorded, or none for the record's default one, set by the player,
                    // to render: a level of the viewer's with an asset would override it.
                    var levelRenderPipeline = qualitySettingsUpdate.RenderPipelineAsset != null ? renderPipeline : null;
                    if (QualitySettings.renderPipeline != levelRenderPipeline)
                        QualitySettings.renderPipeline = levelRenderPipeline;
                }
                else if (!_missingRenderPipelineReported)
                {
                    _missingRenderPipelineReported = true;
                    Debug.LogWarning("The record's render pipeline asset is not in its bundle " +
                                     $"({renderPipelinePath}): replaying with the viewer's render " +
                                     "pipeline.");
                }
            }
        }

        private void OnDestroy()
        {
            if (_renderPipelineReplaced && !HeatmapPipelineSwitcher.IsActive)
            {
                QualitySettings.SetQualityLevel(_viewerQualityLevel, true);
                QualitySettings.renderPipeline = _viewerRenderPipeline;
            }
        }
    }
}