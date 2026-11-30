using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays trails from their recorded points: the trail does not emit from its replayed motion, and its points do
    /// not expire with the viewer's time, so a paused or sought replay shows the recorded trail.
    /// </summary>
    public class TrailRendererPlayerModule : PlayerModule
    {
        // Long enough for a record, finite to keep the trail's age computations valid.
        private const float PointLifetime = 1e6f;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case TrailRendererCreate trailRendererCreate:
                {
                    var trailRenderer =
                        ctx.GetOrCreateComponentByIdentifier<TrailRenderer>(trailRendererCreate.Component);
                    if (trailRenderer == null)
                        break;

                    trailRenderer.emitting = false;
                    trailRenderer.time = PointLifetime;
                    break;
                }
                case TrailRendererDestroy trailRendererDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(trailRendererDestroy.Component);
                    break;
                }
                case TrailRendererPositionsUpdate positionsUpdate:
                {
                    var trailRenderer = ctx.GetOrCreateComponentByIdentifier<TrailRenderer>(positionsUpdate.Component);
                    if (trailRenderer == null)
                        break;

                    // Packed x, y, z triplets.
                    var coordinates = positionsUpdate.Positions;
                    var positions = new Vector3[coordinates.Count / 3];
                    for (var i = 0; i < positions.Length; i++)
                        positions[i] = new Vector3(coordinates[3 * i], coordinates[3 * i + 1], coordinates[3 * i + 2]);

                    trailRenderer.Clear();
                    trailRenderer.AddPositions(positions);
                    break;
                }
                case TrailRendererUpdate trailRendererUpdate:
                {
                    var trailRenderer =
                        ctx.GetOrCreateComponentByIdentifier<TrailRenderer>(trailRendererUpdate.Component);
                    if (trailRenderer == null)
                        break;

                    if (trailRendererUpdate.HasMinVertexDistance)
                        trailRenderer.minVertexDistance = trailRendererUpdate.MinVertexDistance;
                    if (trailRendererUpdate.WidthCurve != null)
                        trailRenderer.widthCurve = trailRendererUpdate.WidthCurve.ToEngineType();
                    if (trailRendererUpdate.HasWidthMultiplier)
                        trailRenderer.widthMultiplier = trailRendererUpdate.WidthMultiplier;
                    if (trailRendererUpdate.Color != null)
                        trailRenderer.colorGradient = trailRendererUpdate.Color.ToEngineType();
                    if (trailRendererUpdate.HasCornerVertices)
                        trailRenderer.numCornerVertices = trailRendererUpdate.CornerVertices;
                    if (trailRendererUpdate.HasEndCapVertices)
                        trailRenderer.numCapVertices = trailRendererUpdate.EndCapVertices;
                    if (trailRendererUpdate.HasAlignment)
                        trailRenderer.alignment = trailRendererUpdate.Alignment.ToEngineType();
                    if (trailRendererUpdate.HasTextureMode)
                        trailRenderer.textureMode = trailRendererUpdate.TextureMode.ToEngineType();
                    if (trailRendererUpdate.TextureScale != null)
                        trailRenderer.textureScale = trailRendererUpdate.TextureScale.ToEngineType();
                    if (trailRendererUpdate.HasShadowBias)
                        trailRenderer.shadowBias = trailRendererUpdate.ShadowBias;
                    if (trailRendererUpdate.HasGenerateLightingData)
                        trailRenderer.generateLightingData = trailRendererUpdate.GenerateLightingData;
                    if (trailRendererUpdate.HasMaskInteraction)
                        trailRenderer.maskInteraction = trailRendererUpdate.MaskInteraction.ToEngineType();
                    break;
                }
            }
        }
    }
}
