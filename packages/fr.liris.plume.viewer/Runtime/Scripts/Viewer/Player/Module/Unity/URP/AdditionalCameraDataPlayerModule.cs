using PLUME.Sample;
using PLUME.Sample.Unity.URP;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace PLUME.Viewer.Player.Module.Unity.URP
{
    public class AdditionalCameraDataPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case AdditionalCameraDataCreate camDataCreate:
                    ctx.GetOrCreateComponentByIdentifier<UniversalAdditionalCameraData>(camDataCreate.Component);
                    break;
                case AdditionalCameraDataUpdate camDataUpdate:
                {
                    var camData =
                        ctx.GetOrCreateComponentByIdentifier<UniversalAdditionalCameraData>(camDataUpdate.Component);
                    if (camData == null)
                        break;

                    if (camDataUpdate.HasRenderShadows)
                        camData.renderShadows = camDataUpdate.RenderShadows;
                    if (camDataUpdate.HasRequiresDepthOption)
                        camData.requiresDepthOption = camDataUpdate.RequiresDepthOption.ToEngineType();
                    if (camDataUpdate.HasRequiresColorOption)
                        camData.requiresColorOption = camDataUpdate.RequiresColorOption.ToEngineType();
                    if (camDataUpdate.HasRenderType)
                        camData.renderType = camDataUpdate.RenderType.ToEngineType();
                    if (camDataUpdate.HasRequiresDepthTexture)
                        camData.requiresDepthTexture = camDataUpdate.RequiresDepthTexture;
                    if (camDataUpdate.HasRequiresColorTexture)
                        camData.requiresColorTexture = camDataUpdate.RequiresColorTexture;
                    if (camDataUpdate.HasVolumeLayerMask)
                        camData.volumeLayerMask = camDataUpdate.VolumeLayerMask;
                    if (camDataUpdate.VolumeTrigger != null)
                        camData.volumeTrigger = ctx.GetOrCreateTransformByIdentifier(camDataUpdate.VolumeTrigger);
                    if (camDataUpdate.HasRenderPostProcessing)
                        camData.renderPostProcessing = camDataUpdate.RenderPostProcessing;
                    if (camDataUpdate.HasAntialiasing)
                        camData.antialiasing = camDataUpdate.Antialiasing.ToEngineType();
                    if (camDataUpdate.HasAntialiasingQuality)
                        camData.antialiasingQuality = camDataUpdate.AntialiasingQuality.ToEngineType();
                    if (camDataUpdate.HasStopNan)
                        camData.stopNaN = camDataUpdate.StopNan;
                    if (camDataUpdate.HasDithering)
                        camData.dithering = camDataUpdate.Dithering;
                    if (camDataUpdate.HasAllowXrRendering)
                        camData.allowXRRendering = camDataUpdate.AllowXrRendering;
                    break;
                }
            }
        }
    }
}