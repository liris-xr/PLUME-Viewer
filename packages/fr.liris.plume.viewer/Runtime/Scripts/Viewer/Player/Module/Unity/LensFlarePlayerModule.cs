using PLUME.Sample.Unity;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class LensFlarePlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case LensFlareCreate lensFlareCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<LensFlareComponentSRP>(lensFlareCreate.Component);
                    break;
                }
                case LensFlareDestroy lensFlareDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(lensFlareDestroy.Component);
                    break;
                }
                case LensFlareUpdate update:
                {
                    var flare = ctx.GetOrCreateComponentByIdentifier<LensFlareComponentSRP>(update.Component);
                    if (flare == null)
                        break;

                    if (update.HasEnabled)
                        flare.enabled = update.Enabled;
                    if (update.LensFlareData != null)
                        flare.lensFlareData = ctx.GetOrDefaultAssetByIdentifier<LensFlareDataSRP>(update.LensFlareData);
                    if (update.HasIntensity)
                        flare.intensity = update.Intensity;
                    if (update.HasScale)
                        flare.scale = update.Scale;
                    if (update.HasMaxAttenuationDistance)
                        flare.maxAttenuationDistance = update.MaxAttenuationDistance;
                    if (update.HasMaxAttenuationScale)
                        flare.maxAttenuationScale = update.MaxAttenuationScale;
                    if (update.DistanceAttenuationCurve != null)
                        flare.distanceAttenuationCurve = update.DistanceAttenuationCurve.ToEngineType();
                    if (update.ScaleByDistanceCurve != null)
                        flare.scaleByDistanceCurve = update.ScaleByDistanceCurve.ToEngineType();
                    if (update.HasAttenuationByLightShape)
                        flare.attenuationByLightShape = update.AttenuationByLightShape;
                    if (update.RadialScreenAttenuationCurve != null)
                        flare.radialScreenAttenuationCurve = update.RadialScreenAttenuationCurve.ToEngineType();
                    if (update.HasUseOcclusion)
                        flare.useOcclusion = update.UseOcclusion;
                    if (update.HasOcclusionRadius)
                        flare.occlusionRadius = update.OcclusionRadius;
                    if (update.HasSampleCount)
                        flare.sampleCount = update.SampleCount;
                    if (update.HasOcclusionOffset)
                        flare.occlusionOffset = update.OcclusionOffset;
                    if (update.HasAllowOffScreen)
                        flare.allowOffScreen = update.AllowOffScreen;
                    if (update.HasVolumetricCloudOcclusion)
#if UNITY_6000_0_OR_NEWER
                        flare.environmentOcclusion = update.VolumetricCloudOcclusion;
#else
                        flare.volumetricCloudOcclusion = update.VolumetricCloudOcclusion;
#endif
                    break;
                }
            }
        }
    }
}
