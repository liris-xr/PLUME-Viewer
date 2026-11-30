using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class SpriteRendererPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case SpriteRendererCreate spriteRendererCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<SpriteRenderer>(spriteRendererCreate.Component);
                    break;
                }
                case SpriteRendererDestroy spriteRendererDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(spriteRendererDestroy.Component);
                    break;
                }
                case SpriteRendererUpdate spriteRendererUpdate:
                {
                    var spriteRenderer =
                        ctx.GetOrCreateComponentByIdentifier<SpriteRenderer>(spriteRendererUpdate.Component);
                    if (spriteRenderer == null)
                        break;

                    if (spriteRendererUpdate.Sprite != null)
                        spriteRenderer.sprite = ctx.GetOrDefaultAssetByIdentifier<Sprite>(spriteRendererUpdate.Sprite);
                    if (spriteRendererUpdate.Color != null)
                        spriteRenderer.color = spriteRendererUpdate.Color.ToEngineType();
                    if (spriteRendererUpdate.HasFlipX)
                        spriteRenderer.flipX = spriteRendererUpdate.FlipX;
                    if (spriteRendererUpdate.HasFlipY)
                        spriteRenderer.flipY = spriteRendererUpdate.FlipY;
                    if (spriteRendererUpdate.HasDrawMode)
                        spriteRenderer.drawMode = spriteRendererUpdate.DrawMode.ToEngineType();
                    if (spriteRendererUpdate.Size != null)
                        spriteRenderer.size = spriteRendererUpdate.Size.ToEngineType();
                    if (spriteRendererUpdate.HasTileMode)
                        spriteRenderer.tileMode = spriteRendererUpdate.TileMode.ToEngineType();
                    if (spriteRendererUpdate.HasAdaptiveModeThreshold)
                        spriteRenderer.adaptiveModeThreshold = spriteRendererUpdate.AdaptiveModeThreshold;
                    if (spriteRendererUpdate.HasMaskInteraction)
                        spriteRenderer.maskInteraction = spriteRendererUpdate.MaskInteraction.ToEngineType();
                    if (spriteRendererUpdate.HasSpriteSortPoint)
                        spriteRenderer.spriteSortPoint = spriteRendererUpdate.SpriteSortPoint.ToEngineType();
                    break;
                }
            }
        }
    }
}
