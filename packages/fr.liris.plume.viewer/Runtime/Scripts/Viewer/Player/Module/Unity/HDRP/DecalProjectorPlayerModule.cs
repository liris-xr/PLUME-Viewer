#if HDRP_ENABLED
using PLUME.Sample.Unity.HDRP;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    public class DecalProjectorPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case DecalProjectorCreate decalProjectorCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<DecalProjector>(decalProjectorCreate.Component);
                    break;
                }
                case DecalProjectorDestroy decalProjectorDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(decalProjectorDestroy.Component);
                    break;
                }
                case DecalProjectorUpdate update:
                {
                    var projector = ctx.GetOrCreateComponentByIdentifier<DecalProjector>(update.Component);
                    if (projector == null)
                        break;

                    if (update.HasEnabled)
                        projector.enabled = update.Enabled;
                    if (update.Material != null)
                        projector.material = ctx.GetOrDefaultAssetByIdentifier<Material>(update.Material);
                    if (update.Size != null)
                        projector.size = update.Size.ToEngineType();
                    if (update.Pivot != null)
                        projector.pivot = update.Pivot.ToEngineType();
                    if (update.UvScale != null)
                        projector.uvScale = update.UvScale.ToEngineType();
                    if (update.UvBias != null)
                        projector.uvBias = update.UvBias.ToEngineType();
                    if (update.HasFadeFactor)
                        projector.fadeFactor = update.FadeFactor;
                    if (update.HasDrawDistance)
                        projector.drawDistance = update.DrawDistance;
                    if (update.HasFadeScale)
                        projector.fadeScale = update.FadeScale;
                    if (update.HasStartAngleFade)
                        projector.startAngleFade = update.StartAngleFade;
                    if (update.HasEndAngleFade)
                        projector.endAngleFade = update.EndAngleFade;
                    if (update.HasDecalLayerMask)
#if UNITY_6000_0_OR_NEWER
                        projector.decalLayerMask =
                            (UnityEngine.Rendering.HighDefinition.RenderingLayerMask)update.DecalLayerMask;
#else
                        projector.decalLayerMask = (DecalLayerEnum)update.DecalLayerMask;
#endif
                    if (update.HasScaleMode)
                        projector.scaleMode = update.ScaleMode.ToEngineType();
                    if (update.HasAffectsTransparency)
                        projector.affectsTransparency = update.AffectsTransparency;
                    break;
                }
            }
        }
    }
}
#endif
