#if HDRP_ENABLED
using PLUME.Sample.Unity.HDRP;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    public class StaticLightingSkyPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case StaticLightingSkyCreate skyCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<StaticLightingSky>(skyCreate.Component);
                    break;
                }
                case StaticLightingSkyDestroy skyDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(skyDestroy.Component);
                    break;
                }
                case StaticLightingSkyUpdate update:
                {
                    var sky = ctx.GetOrCreateComponentByIdentifier<StaticLightingSky>(update.Component);
                    if (sky == null)
                        break;

                    if (update.HasEnabled)
                        sky.enabled = update.Enabled;
                    if (update.Profile != null)
                        sky.profile = ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(update.Profile);
                    if (update.HasStaticLightingSkyUniqueId)
                        sky.staticLightingSkyUniqueID = update.StaticLightingSkyUniqueId;
                    if (update.HasStaticLightingCloudsUniqueId)
                        sky.staticLightingCloudsUniqueID = update.StaticLightingCloudsUniqueId;
                    break;
                }
            }
        }
    }
}
#endif
