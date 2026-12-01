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
                    qualitySettingsUpdate.Level < QualitySettings.names.Length)
                    QualitySettings.SetQualityLevel(qualitySettingsUpdate.Level, true);

                if (qualitySettingsUpdate.RenderPipelineAsset != null)
                    QualitySettings.renderPipeline =
                        ctx.GetOrDefaultAssetByIdentifier<RenderPipelineAsset>(
                            qualitySettingsUpdate.RenderPipelineAsset);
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