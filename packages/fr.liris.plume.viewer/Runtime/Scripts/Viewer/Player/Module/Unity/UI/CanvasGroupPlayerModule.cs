using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    public class CanvasGroupPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case CanvasGroupCreate canvasGroupCreate:
                    ctx.GetOrCreateComponentByIdentifier<CanvasGroup>(canvasGroupCreate.Component);
                    break;
                case CanvasGroupDestroy canvasGroupDestroy:
                    ctx.TryDestroyComponentByIdentifier(canvasGroupDestroy.Component);
                    break;
                case CanvasGroupUpdate canvasGroupUpdate:
                {
                    var canvasGroup = ctx.GetOrCreateComponentByIdentifier<CanvasGroup>(canvasGroupUpdate.Component);

                    if (canvasGroup == null)
                        break;

                    if (canvasGroupUpdate.HasEnabled)
                        canvasGroup.enabled = canvasGroupUpdate.Enabled;

                    if (canvasGroupUpdate.HasAlpha)
                        canvasGroup.alpha = canvasGroupUpdate.Alpha;

                    if (canvasGroupUpdate.HasInteractable)
                        canvasGroup.interactable = canvasGroupUpdate.Interactable;

                    if (canvasGroupUpdate.HasBlocksRaycasts)
                        canvasGroup.blocksRaycasts = canvasGroupUpdate.BlocksRaycasts;

                    if (canvasGroupUpdate.HasIgnoreParentGroups)
                        canvasGroup.ignoreParentGroups = canvasGroupUpdate.IgnoreParentGroups;

                    break;
                }
            }
        }
    }
}
