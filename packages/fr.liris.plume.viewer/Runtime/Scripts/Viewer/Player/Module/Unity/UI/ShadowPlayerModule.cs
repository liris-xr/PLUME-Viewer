using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    /// <summary>
    /// Replays Shadow and Outline mesh effects.
    /// </summary>
    public class ShadowPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case ShadowCreate shadowCreate:
                    if (shadowCreate.Outline)
                        ctx.GetOrCreateComponentByIdentifier<Outline>(shadowCreate.Component);
                    else
                        ctx.GetOrCreateComponentByIdentifier<Shadow>(shadowCreate.Component);
                    break;
                case ShadowDestroy shadowDestroy:
                    ctx.TryDestroyComponentByIdentifier(shadowDestroy.Component);
                    break;
                case ShadowUpdate shadowUpdate:
                {
                    var shadow = ctx.GetOrCreateComponentByIdentifier<Shadow>(shadowUpdate.Component);

                    if (shadow == null)
                        break;

                    if (shadowUpdate.HasEnabled)
                        shadow.enabled = shadowUpdate.Enabled;

                    if (shadowUpdate.EffectColor != null)
                        shadow.effectColor = shadowUpdate.EffectColor.ToEngineType();

                    if (shadowUpdate.EffectDistance != null)
                        shadow.effectDistance = shadowUpdate.EffectDistance.ToEngineType();

                    if (shadowUpdate.HasUseGraphicAlpha)
                        shadow.useGraphicAlpha = shadowUpdate.UseGraphicAlpha;

                    break;
                }
            }
        }
    }
}
