using System.Collections.Generic;
using PLUME.Sample.Unity;
using UnityEngine;
using UnityEngine.Audio;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays audio sources' settings and playback. Only the main replay is heard: the analyses replay the record
    /// too, in contexts of their own.
    /// </summary>
    public class AudioSourcePlayerModule : PlayerModule
    {
        private readonly HashSet<AudioSource> _sources = new();

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case AudioSourceCreate audioSourceCreate:
                {
                    var source = ctx.GetOrCreateComponentByIdentifier<AudioSource>(audioSourceCreate.Component);
                    if (source != null)
                    {
                        source.playOnAwake = false;
                        _sources.Add(source);
                    }

                    break;
                }
                case AudioSourceDestroy audioSourceDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(audioSourceDestroy.Component);
                    break;
                }
                case AudioSourceUpdate update:
                {
                    var source = ctx.GetOrCreateComponentByIdentifier<AudioSource>(update.Component);
                    if (source != null)
                        ApplyUpdate(ctx, source, update);
                    break;
                }
                case AudioSourceEvent audioSourceEvent:
                {
                    var source = ctx.GetOrCreateComponentByIdentifier<AudioSource>(audioSourceEvent.Component);
                    if (source != null && IsHeard(ctx))
                        PlayEvent(ctx, source, audioSourceEvent);
                    break;
                }
            }
        }

        // Stopped, for a replay going on from a keyframe to start them again at their recorded position.
        public override void ResetReplay()
        {
            foreach (var source in _sources)
            {
                if (source != null)
                    source.Stop();
            }

            _sources.Clear();
        }

        private static bool IsHeard(PlayerContext ctx)
        {
            return Player.Instance != null && Player.Instance.GetMainPlayerContext() == ctx;
        }

        private static void ApplyUpdate(PlayerContext ctx, AudioSource source, AudioSourceUpdate update)
        {
            if (update.HasEnabled)
                source.enabled = update.Enabled;
            if (update.AudioClip != null)
                source.clip = ctx.GetOrDefaultAssetByIdentifier<AudioClip>(update.AudioClip);
            if (update.AudioMixerGroup != null)
                source.outputAudioMixerGroup = ctx.GetOrDefaultAssetByIdentifier<AudioMixerGroup>(update.AudioMixerGroup);
            if (update.HasMute)
                source.mute = update.Mute;
            if (update.HasBypassEffects)
                source.bypassEffects = update.BypassEffects;
            if (update.HasBypassListenerEffects)
                source.bypassListenerEffects = update.BypassListenerEffects;
            if (update.HasBypassReverbZones)
                source.bypassReverbZones = update.BypassReverbZones;
            if (update.HasPriority)
                source.priority = update.Priority;
            if (update.HasVolume)
                source.volume = update.Volume;
            if (update.HasPitch)
                source.pitch = update.Pitch;
            if (update.HasStereoPan)
                source.panStereo = update.StereoPan;
            if (update.SpatialBlend != null)
                source.SetCustomCurve(AudioSourceCurveType.SpatialBlend, update.SpatialBlend.ToEngineType());
            if (update.ReverbZoneMix != null)
                source.SetCustomCurve(AudioSourceCurveType.ReverbZoneMix, update.ReverbZoneMix.ToEngineType());
            if (update.HasDopplerLevel)
                source.dopplerLevel = update.DopplerLevel;
            if (update.Spread != null)
                source.SetCustomCurve(AudioSourceCurveType.Spread, update.Spread.ToEngineType());
            if (update.VolumeRolloff != null)
                source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, update.VolumeRolloff.ToEngineType());
            if (update.HasLoop)
                source.loop = update.Loop;
            if (update.HasRolloffMode)
                source.rolloffMode = (AudioRolloffMode)update.RolloffMode;
            if (update.HasMinDistance)
                source.minDistance = update.MinDistance;
            if (update.HasMaxDistance)
                source.maxDistance = update.MaxDistance;

            // The polled state, e.g. of a keyframe replayed after a seek: the position is only set when starting, as
            // setting it while playing would make the sound stutter.
            if (!update.HasIsPlaying || update.IsPlaying == source.isPlaying || !IsHeard(ctx))
                return;

            if (!update.IsPlaying)
            {
                source.Stop();
                return;
            }

            if (source.clip == null)
                return;

            if (update.HasTimeSamples && update.TimeSamples >= 0 && update.TimeSamples < source.clip.samples)
                source.timeSamples = update.TimeSamples;
            source.Play();
        }

        private static void PlayEvent(PlayerContext ctx, AudioSource source, AudioSourceEvent sample)
        {
            switch (sample.EventCase)
            {
                case AudioSourceEvent.EventOneofCase.Play:
                    source.PlayDelayed((float)sample.Play.Delay);
                    break;
                case AudioSourceEvent.EventOneofCase.Stop:
                    source.Stop();
                    break;
                case AudioSourceEvent.EventOneofCase.Pause:
                    source.Pause();
                    break;
                case AudioSourceEvent.EventOneofCase.UnPause:
                    source.UnPause();
                    break;
                case AudioSourceEvent.EventOneofCase.PlayOneShot:
                    var clip = ctx.GetOrDefaultAssetByIdentifier<AudioClip>(sample.PlayOneShot.Clip);
                    if (clip != null)
                        source.PlayOneShot(clip, sample.PlayOneShot.VolumeScale);
                    break;
            }
        }
    }
}
