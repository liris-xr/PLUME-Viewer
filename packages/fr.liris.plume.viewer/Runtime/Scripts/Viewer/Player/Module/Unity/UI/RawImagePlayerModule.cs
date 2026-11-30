using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    public class RawImagePlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case RawImageCreate rawImageCreate:
                    ctx.GetOrCreateComponentByIdentifier<RawImage>(rawImageCreate.Component);
                    break;
                case RawImageDestroy rawImageDestroy:
                    ctx.TryDestroyComponentByIdentifier(rawImageDestroy.Component);
                    break;
                case RawImageUpdate rawImageUpdate:
                {
                    var rawImage = ctx.GetOrCreateComponentByIdentifier<RawImage>(rawImageUpdate.Component);

                    if (rawImage == null)
                        break;

                    if (rawImageUpdate.Texture != null)
                    {
                        rawImage.texture = ctx.GetOrDefaultAssetByIdentifier<Texture>(rawImageUpdate.Texture);
                        ctx.TryAddAssetIdentifierCorrespondence(rawImageUpdate.Texture, rawImage.texture);
                    }

                    if (rawImageUpdate.UvRect != null)
                        rawImage.uvRect = rawImageUpdate.UvRect.ToEngineType();

                    break;
                }
            }
        }
    }
}
