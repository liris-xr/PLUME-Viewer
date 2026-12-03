#if HDRP_ENABLED
using System.Collections.Generic;
using PLUME.Sample;
using PLUME.Sample.Unity.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    /// <summary>
    /// Replays the record's default volume profile, which gives the sky, exposure and other volume defaults of every
    /// scene. Without it (not recorded, not in the bundle), the viewer's own defaults are used.
    /// <para>
    /// It is applied by a global volume just above HDRP's default profile (at the lowest priority), overridden by the
    /// scenes' volumes as the default profile is, rather than replacing the default profile: in a player build, the
    /// default profile also defines the volume component types the volume stacks are built with, so that replacing it
    /// leaves them mismatched. The viewer's own default profile lists every HDRP component type.
    /// </para>
    /// </summary>
    public class HDRPGlobalSettingsPlayerModule : PlayerModule
    {
        private Volume _defaultVolume;

        private readonly HashSet<string> _missingProfiles = new();

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            if (rawSample.Payload is not HDRPGlobalSettingsUpdate { DefaultVolumeProfile: not null } settingsUpdate)
                return;

            var profile = ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(settingsUpdate.DefaultVolumeProfile);

            if (profile == null)
            {
                var path = ctx.Ids.GetAssetBundlePath(settingsUpdate.DefaultVolumeProfile);
                if (_missingProfiles.Add(path))
                    Debug.LogWarning($"The record's default volume profile is not in its asset bundle ({path}): the " +
                                     "replay uses the viewer's own sky, exposure and other volume defaults. Build the " +
                                     "asset bundle again with the current recorder.");
                return;
            }

            if (_defaultVolume == null)
            {
                var go = new GameObject("Record Default Volume Profile");
                go.transform.SetParent(transform, false);
                _defaultVolume = go.AddComponent<Volume>();
                _defaultVolume.isGlobal = true;
                _defaultVolume.priority = float.MinValue / 2;
            }

            _defaultVolume.sharedProfile = profile;
        }
    }
}
#endif
