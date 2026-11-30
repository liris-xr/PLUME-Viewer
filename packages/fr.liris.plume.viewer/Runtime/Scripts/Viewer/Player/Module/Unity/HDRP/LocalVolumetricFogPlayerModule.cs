#if HDRP_ENABLED
using PLUME.Sample.Unity.HDRP;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    public class LocalVolumetricFogPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case LocalVolumetricFogCreate fogCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<LocalVolumetricFog>(fogCreate.Component);
                    break;
                }
                case LocalVolumetricFogDestroy fogDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(fogDestroy.Component);
                    break;
                }
                case LocalVolumetricFogUpdate update:
                {
                    var fog = ctx.GetOrCreateComponentByIdentifier<LocalVolumetricFog>(update.Component);
                    if (fog == null)
                        break;

                    if (update.HasEnabled)
                        fog.enabled = update.Enabled;

                    var p = fog.parameters;
                    if (update.Albedo != null)
                        p.albedo = update.Albedo.ToEngineType();
                    if (update.HasMeanFreePath)
                        p.meanFreePath = update.MeanFreePath;
                    if (update.HasBlendingMode)
                        p.blendingMode = update.BlendingMode.ToEngineType();
                    if (update.HasPriority)
                        p.priority = update.Priority;
                    if (update.Size != null)
                        p.size = update.Size.ToEngineType();
                    if (update.VolumeMask != null)
                        p.volumeMask = ctx.GetOrDefaultAssetByIdentifier<Texture>(update.VolumeMask);
                    if (update.MaterialMask != null)
                        p.materialMask = ctx.GetOrDefaultAssetByIdentifier<Material>(update.MaterialMask);
                    if (update.HasMaskMode)
                        p.maskMode = update.MaskMode.ToEngineType();
                    if (update.TextureScrollingSpeed != null)
                        p.textureScrollingSpeed = update.TextureScrollingSpeed.ToEngineType();
                    if (update.TextureTiling != null)
                        p.textureTiling = update.TextureTiling.ToEngineType();
                    if (update.TextureOffset != null)
                        p.textureOffset = update.TextureOffset.ToEngineType();
                    if (update.PositiveFade != null)
                        p.positiveFade = update.PositiveFade.ToEngineType();
                    if (update.NegativeFade != null)
                        p.negativeFade = update.NegativeFade.ToEngineType();
                    if (update.HasInvertFade)
                        p.invertFade = update.InvertFade;
                    if (update.HasDistanceFadeStart)
                        p.distanceFadeStart = update.DistanceFadeStart;
                    if (update.HasDistanceFadeEnd)
                        p.distanceFadeEnd = update.DistanceFadeEnd;
                    if (update.HasFalloffMode)
                        p.falloffMode = update.FalloffMode.ToEngineType();
                    fog.parameters = p;
                    break;
                }
            }
        }
    }
}
#endif
