using PLUME.Sample.Unity.URP;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class VolumePlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case VolumeCreate volumeCreate:
                    ctx.GetOrCreateComponentByIdentifier<Volume>(volumeCreate.Component);
                    break;
                case VolumeUpdateEnabled volumeUpdateEnabled:
                {
                    var volume = ctx.GetOrCreateComponentByIdentifier<Volume>(volumeUpdateEnabled.Component);
                    volume.enabled = volumeUpdateEnabled.Enabled;
                    break;
                }
                case VolumeUpdate volumeUpdate:
                {
                    var volume = ctx.GetOrCreateComponentByIdentifier<Volume>(volumeUpdate.Component);
                    if (volumeUpdate.HasIsGlobal)
                        volume.isGlobal = volumeUpdate.IsGlobal;
                    if (volumeUpdate.HasBlendDistance)
                        volume.blendDistance = volumeUpdate.BlendDistance;
                    if (volumeUpdate.HasWeight)
                        volume.weight = volumeUpdate.Weight;
                    if (volumeUpdate.HasPriority)
                        volume.priority = volumeUpdate.Priority;
                    if (volumeUpdate.SharedProfile != null)
                        volume.sharedProfile =
                            ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(volumeUpdate.SharedProfile);
                    break;
                }
            }
        }
    }
}