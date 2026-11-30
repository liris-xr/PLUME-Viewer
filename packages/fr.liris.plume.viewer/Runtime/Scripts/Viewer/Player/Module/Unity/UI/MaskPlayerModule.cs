using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    /// <summary>
    /// Replays Mask (stencil) and RectMask2D (rect clipping) components.
    /// </summary>
    public class MaskPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case MaskCreate maskCreate:
                    ctx.GetOrCreateComponentByIdentifier<Mask>(maskCreate.Component);
                    break;
                case MaskDestroy maskDestroy:
                    ctx.TryDestroyComponentByIdentifier(maskDestroy.Component);
                    break;
                case MaskUpdate maskUpdate:
                {
                    var mask = ctx.GetOrCreateComponentByIdentifier<Mask>(maskUpdate.Component);

                    if (mask == null)
                        break;

                    if (maskUpdate.HasEnabled)
                        mask.enabled = maskUpdate.Enabled;

                    if (maskUpdate.HasShowMaskGraphic)
                        mask.showMaskGraphic = maskUpdate.ShowMaskGraphic;

                    break;
                }
                case RectMask2DCreate rectMask2DCreate:
                    ctx.GetOrCreateComponentByIdentifier<RectMask2D>(rectMask2DCreate.Component);
                    break;
                case RectMask2DDestroy rectMask2DDestroy:
                    ctx.TryDestroyComponentByIdentifier(rectMask2DDestroy.Component);
                    break;
                case RectMask2DUpdate rectMask2DUpdate:
                {
                    var rectMask2D = ctx.GetOrCreateComponentByIdentifier<RectMask2D>(rectMask2DUpdate.Component);

                    if (rectMask2D == null)
                        break;

                    if (rectMask2DUpdate.HasEnabled)
                        rectMask2D.enabled = rectMask2DUpdate.Enabled;

                    if (rectMask2DUpdate.Padding != null)
                        rectMask2D.padding = rectMask2DUpdate.Padding.ToEngineType();

                    if (rectMask2DUpdate.Softness != null)
                        rectMask2D.softness = Vector2Int.RoundToInt(rectMask2DUpdate.Softness.ToEngineType());

                    break;
                }
            }
        }
    }
}
