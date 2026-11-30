using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    /// <summary>
    /// Replays the color multiplier of canvas renderers: Selectable tints, toggle checkmarks and other CrossFade
    /// transitions.
    /// </summary>
    public class CanvasRendererPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case CanvasRendererCreate canvasRendererCreate:
                    ctx.GetOrCreateComponentByIdentifier<CanvasRenderer>(canvasRendererCreate.Component);
                    break;
                case CanvasRendererDestroy canvasRendererDestroy:
                    ctx.TryDestroyComponentByIdentifier(canvasRendererDestroy.Component);
                    break;
                case CanvasRendererUpdate canvasRendererUpdate:
                {
                    var canvasRenderer =
                        ctx.GetOrCreateComponentByIdentifier<CanvasRenderer>(canvasRendererUpdate.Component);

                    if (canvasRenderer == null)
                        break;

                    if (canvasRendererUpdate.HasCullTransparentMesh)
                        canvasRenderer.cullTransparentMesh = canvasRendererUpdate.CullTransparentMesh;

                    if (canvasRendererUpdate.Color != null)
                        canvasRenderer.SetColor(canvasRendererUpdate.Color.ToEngineType());

                    break;
                }
            }
        }
    }
}
