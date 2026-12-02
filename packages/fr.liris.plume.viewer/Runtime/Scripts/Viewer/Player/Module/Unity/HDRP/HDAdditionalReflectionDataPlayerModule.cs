#if HDRP_ENABLED
using System.Collections.Generic;
using PLUME.Sample.Unity.HDRP;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    /// <summary>
    /// Replays the HDRP data of reflection probes, from which HDRP reads their textures and volumes. The component is
    /// added along with the probe's ReflectionProbe.
    /// </summary>
    public class HDAdditionalReflectionDataPlayerModule : PlayerModule
    {
#if HDRP_16_OR_NEWER
        // Every replayed probe, which the atlas is fitted to whenever a frame is played: whatever changed meanwhile,
        // e.g. the record's pipeline applied after the probes are created, or their objects activated.
        private readonly HashSet<HDProbe> _probes = new();

        public override void OnFramePlayed(PlayerContext ctx)
        {
            _probes.RemoveWhere(probe => probe == null);
            ReflectionProbeAtlas.Fit(_probes);
        }
#endif

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case HDAdditionalReflectionDataCreate reflectionDataCreate:
                {
                    Track(ctx.GetOrCreateComponentByIdentifier<HDAdditionalReflectionData>(
                        reflectionDataCreate.Component));
                    break;
                }
                case HDAdditionalReflectionDataDestroy reflectionDataDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(reflectionDataDestroy.Component);
                    break;
                }
                case HDAdditionalReflectionDataUpdate update:
                {
                    var probe = ctx.GetOrCreateComponentByIdentifier<HDAdditionalReflectionData>(update.Component);
                    if (probe == null)
                        break;

                    Track(probe);
                    if (update.HasEnabled)
                        probe.enabled = update.Enabled;
                    if (update.HasMode)
                        probe.mode = update.Mode.ToEngineType();
                    if (update.BakedTexture != null)
                        probe.bakedTexture = ctx.GetOrDefaultAssetByIdentifier<Texture>(update.BakedTexture);
                    if (update.CustomTexture != null)
                        probe.customTexture = ctx.GetOrDefaultAssetByIdentifier<Texture>(update.CustomTexture);
                    if (update.HasMultiplier)
                        probe.multiplier = update.Multiplier;
                    if (update.HasWeight)
                        probe.weight = update.Weight;
                    if (update.HasFadeDistance)
                        probe.fadeDistance = update.FadeDistance;
                    if (update.HasRangeCompressionFactor)
                        probe.rangeCompressionFactor = update.RangeCompressionFactor;
                    if (update.HasLightLayers)
#if UNITY_6000_0_OR_NEWER
                        probe.lightLayers = (UnityEngine.Rendering.HighDefinition.RenderingLayerMask)update.LightLayers;
#else
                        probe.lightLayers = (LightLayerEnum)update.LightLayers;
#endif
                    if (update.ProxyVolume != null)
                        probe.proxyVolume =
                            ctx.GetOrCreateComponentByIdentifier<ReflectionProxyVolumeComponent>(update.ProxyVolume);
                    if (update.InfluenceVolume != null)
                    {
                        ApplyInfluenceVolume(probe.influenceVolume, update.InfluenceVolume);
                        // HDRP copies the influence to the reflection probe's bounds, which culling uses, only when the
                        // probe is enabled or edited: the probe was enabled with the default influence.
                        probe.PrepareCulling();
                    }

                    break;
                }
            }
        }

        private void Track(HDProbe probe)
        {
#if HDRP_16_OR_NEWER
            if (probe != null)
                _probes.Add(probe);
#endif
        }

        private static void ApplyInfluenceVolume(UnityEngine.Rendering.HighDefinition.InfluenceVolume volume,
            Sample.Unity.HDRP.InfluenceVolume payload)
        {
            volume.shape = payload.Shape.ToEngineType();
            volume.boxSize = payload.BoxSize.ToEngineType();
            volume.boxBlendDistancePositive = payload.BoxBlendDistancePositive.ToEngineType();
            volume.boxBlendDistanceNegative = payload.BoxBlendDistanceNegative.ToEngineType();
            volume.boxBlendNormalDistancePositive = payload.BoxBlendNormalDistancePositive.ToEngineType();
            volume.boxBlendNormalDistanceNegative = payload.BoxBlendNormalDistanceNegative.ToEngineType();
            volume.boxSideFadePositive = payload.BoxSideFadePositive.ToEngineType();
            volume.boxSideFadeNegative = payload.BoxSideFadeNegative.ToEngineType();
            volume.sphereRadius = payload.SphereRadius;
            volume.sphereBlendDistance = payload.SphereBlendDistance;
            volume.sphereBlendNormalDistance = payload.SphereBlendNormalDistance;
        }
    }
}
#endif
