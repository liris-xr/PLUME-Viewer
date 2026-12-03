using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    public class ImagePlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case ImageCreate imageCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<Image>(imageCreate.Component);
                    break;
                }
                case ImageDestroy imageDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(imageDestroy.Component);
                    break;
                }
                case ImageUpdate imageUpdate:
                {
                    var img = ctx.GetOrCreateComponentByIdentifier<Image>(imageUpdate.Component);
                    if (img == null)
                        break;

                    if (imageUpdate.HasType)
                    {
                        img.type = imageUpdate.Type.ToEngineType();
                    }

                    if (imageUpdate.Sprite != null)
                    {
                        img.sprite = ctx.GetOrDefaultAssetByIdentifier<Sprite>(imageUpdate.Sprite);
                        ctx.TryAddAssetIdentifierCorrespondence(imageUpdate.Sprite, img.sprite);
                    }

                    if (imageUpdate.HasPreserveAspect)
                        img.preserveAspect = imageUpdate.PreserveAspect;

                    if (imageUpdate.HasFillCenter)
                        img.fillCenter = imageUpdate.FillCenter;

                    if (imageUpdate.HasFillMethod)
                        img.fillMethod = (Image.FillMethod)imageUpdate.FillMethod;

                    if (imageUpdate.HasFillAmount)
                        img.fillAmount = imageUpdate.FillAmount;

                    if (imageUpdate.HasFillClockwise)
                        img.fillClockwise = imageUpdate.FillClockwise;

                    if (imageUpdate.HasFillOrigin)
                        img.fillOrigin = imageUpdate.FillOrigin;

                    if (imageUpdate.HasUseSpriteMesh)
                        img.useSpriteMesh = imageUpdate.UseSpriteMesh;

                    if (imageUpdate.HasPixelsPerUnitMultiplier)
                        img.pixelsPerUnitMultiplier = imageUpdate.PixelsPerUnitMultiplier;

                    break;
                }
            }
        }
    }
}