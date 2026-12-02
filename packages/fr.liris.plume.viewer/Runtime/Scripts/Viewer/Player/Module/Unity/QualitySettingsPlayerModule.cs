using PLUME.Sample.Unity.Settings;
using PLUME.Viewer.Analysis;
using UnityEngine;
using UnityEngine.Rendering;
#if HDRP_16_OR_NEWER
using UnityEngine.Rendering.HighDefinition;
#endif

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
                if (string.IsNullOrEmpty(renderPipelineId?.AssetBundlePath))
                    return;

                var renderPipeline = ctx.GetOrDefaultAssetByIdentifier<RenderPipelineAsset>(renderPipelineId);
                if (renderPipeline != null)
                {
                    if (qualitySettingsUpdate.RenderPipelineAsset != null &&
                        QualitySettings.renderPipeline != renderPipeline)
                    {
#if HDRP_16_OR_NEWER
                        EnlargeReflectionProbeAtlas(renderPipeline);
#endif
                        QualitySettings.renderPipeline = renderPipeline;
                    }
                }
                else if (!_missingRenderPipelineReported)
                {
                    _missingRenderPipelineReported = true;
                    Debug.LogWarning("The record's render pipeline asset is not in its bundle " +
                                     $"({renderPipelineId.AssetBundlePath}): replaying with the viewer's render " +
                                     "pipeline.");
                }
            }
        }

#if HDRP_16_OR_NEWER
        // The viewer can show all of a record's reflection probes at once, e.g. after a seek, which the record's atlas
        // may not fit (a 256 px probe takes 1024x1024 of it: 16 of them in 4096x4096). Enlarged on the asset loaded from
        // the bundle, before the pipeline is created from it; never saved.
        private static void EnlargeReflectionProbeAtlas(RenderPipelineAsset renderPipeline)
        {
            const ReflectionProbeTextureCacheResolution minimum = ReflectionProbeTextureCacheResolution.Resolution8192x8192;

            if (renderPipeline is not HDRenderPipelineAsset hdrp)
                return;

            var settings = hdrp.currentPlatformRenderPipelineSettings;

            // Non-square resolutions are width << 16 | height.
            var resolution = (int)settings.lightLoopSettings.reflectionProbeTexCacheSize;
            var width = resolution >> 16 == 0 ? resolution : resolution >> 16;
            if ((long)width * (resolution & 0xFFFF) >= (long)minimum * (int)minimum)
                return;

            settings.lightLoopSettings.reflectionProbeTexCacheSize = minimum;
            hdrp.currentPlatformRenderPipelineSettings = settings;
        }
#endif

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