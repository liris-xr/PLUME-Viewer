using System.Collections.Generic;
using PLUME.Sample.Unity;
using UnityEngine;
using LOD = UnityEngine.LOD;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays LOD groups, so that the LOD is selected for the viewer's camera instead of every level being drawn.
    /// </summary>
    public class LODGroupPlayerModule : PlayerModule
    {
        private readonly List<Renderer> _renderers = new();

        /// <summary>Incremented when the levels of a replayed LOD group change.</summary>
        public static int LodsChanges { get; private set; }

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case LODGroupCreate lodGroupCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<LODGroup>(lodGroupCreate.Component);
                    break;
                }
                case LODGroupDestroy lodGroupDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(lodGroupDestroy.Component);
                    break;
                }
                case LODGroupUpdate lodGroupUpdate:
                {
                    var lodGroup = ctx.GetOrCreateComponentByIdentifier<LODGroup>(lodGroupUpdate.Component);
                    if (lodGroup == null)
                        break;

                    if (lodGroupUpdate.HasEnabled)
                        lodGroup.enabled = lodGroupUpdate.Enabled;
                    if (lodGroupUpdate.LocalReferencePoint != null)
                        lodGroup.localReferencePoint = lodGroupUpdate.LocalReferencePoint.ToEngineType();
                    if (lodGroupUpdate.HasSize)
                        lodGroup.size = lodGroupUpdate.Size;
                    if (lodGroupUpdate.HasFadeMode)
                        lodGroup.fadeMode = lodGroupUpdate.FadeMode.ToEngineType();
                    if (lodGroupUpdate.HasAnimateCrossFading)
                        lodGroup.animateCrossFading = lodGroupUpdate.AnimateCrossFading;
                    if (lodGroupUpdate.Lods != null)
                    {
                        lodGroup.SetLODs(ToEngineType(ctx, lodGroupUpdate.Lods));
                        LodsChanges++;
                    }
                    break;
                }
            }
        }

        // The renderers are created by their own modules, in the creation pass of the frame.
        private LOD[] ToEngineType(PlayerContext ctx, LODGroupUpdate.Types.LODs lodsPayload)
        {
            var lods = new LOD[lodsPayload.Lods.Count];

            for (var i = 0; i < lods.Length; i++)
            {
                var lodPayload = lodsPayload.Lods[i];
                _renderers.Clear();

                foreach (var rendererId in lodPayload.Renderers)
                {
                    var renderer = ctx.GetOrCreateComponentByIdentifier<Renderer>(rendererId);
                    if (renderer != null)
                        _renderers.Add(renderer);
                }

                lods[i] = new LOD(lodPayload.ScreenRelativeTransitionHeight, _renderers.ToArray())
                    { fadeTransitionWidth = lodPayload.FadeTransitionWidth };
            }

            return lods;
        }
    }
}
