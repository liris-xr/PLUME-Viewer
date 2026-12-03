using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class RendererPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            if (rawSample.Payload is RendererCreate rendererCreate)
            {
                var type = RecordTypes.Find<Renderer>(rendererCreate.Type);
                if (type != null)
                    ctx.GetOrCreateComponentByIdentifier(rendererCreate.Component, type);
            }
            else if (rawSample.Payload is RendererDestroy rendererDestroy)
            {
                ctx.TryDestroyComponentByIdentifier(rendererDestroy.Component);
            }
            else if (rawSample.Payload is RendererUpdate rendererUpdate)
            {
                // Null for the renderers of types that are not replayed (e.g. tilemaps).
                var r = ctx.GetOrCreateComponentByIdentifier<Renderer>(rendererUpdate.Component);

                if (r == null)
                    return;

                if (rendererUpdate.HasEnabled)
                {
                    r.enabled = rendererUpdate.Enabled;
                }

                if (rendererUpdate.LocalBounds != null)
                {
                    r.localBounds = rendererUpdate.LocalBounds.ToEngineType();
                }

                if (rendererUpdate.Materials != null)
                {
                    var materials = rendererUpdate.Materials;
                    r.sharedMaterials = materials.Ids.Select(ctx.GetOrDefaultAssetByIdentifier<Material>).ToArray();

                    // The getter copies the array.
                    var sharedMaterials = r.sharedMaterials;
                    for (var materialIdx = 0; materialIdx < sharedMaterials.Length; ++materialIdx)
                    {
                        ctx.TryAddAssetIdentifierCorrespondence(materials.Ids[materialIdx],
                            sharedMaterials[materialIdx]);
                    }
                }

                if (rendererUpdate.HasLightmapIndex)
                {
                    r.lightmapIndex = rendererUpdate.LightmapIndex;
                }

                if (rendererUpdate.LightmapScaleOffset != null)
                {
                    r.lightmapScaleOffset = rendererUpdate.LightmapScaleOffset.ToEngineType();
                }

                if (rendererUpdate.HasRealtimeLightmapIndex)
                {
                    r.realtimeLightmapIndex = rendererUpdate.RealtimeLightmapIndex;
                }

                if (rendererUpdate.RealtimeLightmapScaleOffset != null)
                {
                    r.realtimeLightmapScaleOffset = rendererUpdate.RealtimeLightmapScaleOffset.ToEngineType();
                }

                if (rendererUpdate.HasLightProbeUsage)
                    r.lightProbeUsage = rendererUpdate.LightProbeUsage.ToEngineType();
                if (rendererUpdate.HasReflectionProbeUsage)
                    r.reflectionProbeUsage = rendererUpdate.ReflectionProbeUsage.ToEngineType();
                if (rendererUpdate.ProbeAnchor != null)
                    r.probeAnchor = ctx.GetOrCreateTransformByIdentifier(rendererUpdate.ProbeAnchor);
                if (rendererUpdate.HasSortingLayerId)
                    r.sortingLayerID = rendererUpdate.SortingLayerId;
                if (rendererUpdate.HasSortingOrder)
                    r.sortingOrder = rendererUpdate.SortingOrder;
                if (rendererUpdate.HasShadowCastingMode)
                    r.shadowCastingMode = rendererUpdate.ShadowCastingMode.ToEngineType();
                if (rendererUpdate.HasReceiveShadows)
                    r.receiveShadows = rendererUpdate.ReceiveShadows;
                if (rendererUpdate.HasRenderingLayerMask)
                    r.renderingLayerMask = rendererUpdate.RenderingLayerMask;
            }
        }
    }
}