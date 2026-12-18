using System;
using System.Collections.Generic;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using UnityEngine;
using UnityEngine.Audio;
using AudioRolloffMode = UnityEngine.AudioRolloffMode;
using AudioVelocityUpdateMode = UnityEngine.AudioVelocityUpdateMode;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>Where the replay is heard from.</summary>
    public enum HearFrom
    {
        /// <summary>The recorded enabled audio listener, as the recorded user heard it; the viewport camera while
        /// the record has none.</summary>
        RecordedListener,

        /// <summary>The camera of the viewport last used.</summary>
        ViewportCamera
    }

    /// <summary>
    /// Replays the audio sources (settings, commands and seeks), the audio listeners and the recorded audio settings
    /// that apply to the replay (listener volume and pause, Doppler factor). Only the main replay is heard: the
    /// analyses replay the record too, in replays of their own.
    /// <para>
    /// The clips are started, stopped and moved where the record says they are at the replayed time (see
    /// <see cref="AudioPlayback"/>), so the audio follows seeks and the viewer's pauses. The viewer mutes it while
    /// paused, buffering or playing at another speed than 1× (see <see cref="Player"/>).
    /// </para>
    /// </summary>
    public class AudioPlayerModule : PlayerModule
    {
        // Beyond it, a playing clip is moved to where the record has it, e.g. after a seek or a hitch of the viewer.
        private const double MaxDrift = 0.15;

        // The replay's clock steps by physics frames: a clip may end by itself up to about a step before the record has
        // it end, and its end is not played again then.
        private const float EndLagSteps = 2;

        // A one-shot is only played when replayed as it happens, not when the replay catches up (e.g. after a seek).
        private const double OneShotWindow = 0.1;

        /// <summary>Where the replay is heard from.</summary>
        public HearFrom hearFrom;

        private sealed class Source
        {
            public AudioSource Audio;
            public readonly AudioPlayback Playback = new();
            public float DopplerLevel = 1;
            public bool IgnoreListenerPause;

            // The replay started the clip, as opposed to one-shots, which go on by themselves.
            public bool Started;

            // The playback's seeks the clip was moved to.
            public int SyncedSeeks;
        }

        private readonly Dictionary<Guid, Source> _sources = new();
        private readonly List<(Source Source, AudioClip Clip, float VolumeScale, double Time)> _oneShots = new();

        // The replayed listeners, kept disabled: the replay is heard from _ears only.
        private readonly Dictionary<Guid, AudioListener> _listeners = new();
        private readonly List<Guid> _enabledListeners = new();
        private AudioListener _ears;

        private float _volume = 1;
        private bool _listenerPause;
        private float _dopplerFactor = 1;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            var time = rawSample.Timestamp / 1e9;

            switch (rawSample.Payload)
            {
                case AudioSourceCreate create:
                {
                    var source = GetOrCreateSource(ctx, create.Component, time);
                    if (source != null)
                        source.Audio.playOnAwake = false;
                    break;
                }
                case AudioSourceDestroy destroy:
                {
                    _sources.Remove(ctx.Ids.GetGuid(destroy.Component));
                    ctx.TryDestroyComponentByIdentifier(destroy.Component);
                    break;
                }
                case AudioSourceUpdate update:
                {
                    var source = GetOrCreateSource(ctx, update.Component, time);
                    if (source != null)
                        ApplyUpdate(ctx, source, update, time);
                    break;
                }
                case AudioSourceEvent sourceEvent when ctx.IsMain:
                {
                    var source = GetOrCreateSource(ctx, sourceEvent.Component, time);
                    if (source != null)
                        PlayEvent(ctx, source, sourceEvent, time);
                    break;
                }
                case AudioListenerCreate create:
                    GetOrCreateListener(ctx, create.Component);
                    break;
                case AudioListenerDestroy destroy:
                {
                    var id = ctx.Ids.GetGuid(destroy.Component);
                    _listeners.Remove(id);
                    _enabledListeners.Remove(id);
                    ctx.TryDestroyComponentByIdentifier(destroy.Component);
                    break;
                }
                case AudioListenerUpdate update:
                {
                    GetOrCreateListener(ctx, update.Component);
                    if (!update.HasEnabled)
                        break;

                    // The last one enabled is heard from, as a single one is expected.
                    var id = ctx.Ids.GetGuid(update.Component);
                    _enabledListeners.Remove(id);
                    if (update.Enabled)
                        _enabledListeners.Add(id);
                    break;
                }
                case AudioListenerGlobalUpdate global:
                {
                    _volume = global.Volume;
                    _listenerPause = global.Pause;
                    foreach (var source in _sources.Values)
                        source.Playback.SetHeld(time, _listenerPause && !source.IgnoreListenerPause);
                    break;
                }
                case AudioSettingsUpdate settings when settings.DopplerFactor != _dopplerFactor:
                {
                    _dopplerFactor = settings.DopplerFactor;
                    foreach (var source in _sources.Values)
                    {
                        if (source.Audio != null)
                            source.Audio.dopplerLevel = source.DopplerLevel * _dopplerFactor;
                    }

                    break;
                }
            }
        }

        // Stopped and forgotten, for a replay going on from a keyframe to start them again where the record has them.
        public override void ResetReplay()
        {
            foreach (var source in _sources.Values)
            {
                if (source.Audio != null)
                    source.Audio.Stop();
            }

            _sources.Clear();
            _oneShots.Clear();
            _listeners.Clear();
            _enabledListeners.Clear();
            _volume = 1;
            _listenerPause = false;
            _dopplerFactor = 1;
        }

        // Only the main replay's modules are active, so only the main replay is heard.
        private void LateUpdate()
        {
            var player = Player.Instance;
            if (player == null || player.GetMainPlayerContext() == null)
                return;

            PlaceEars(player);
            AudioListener.volume = _volume;

            // Synced again once heard: the one-shots of meanwhile are not.
            if (AudioListener.pause)
            {
                _oneShots.Clear();
                return;
            }

            Sync(player.GetReplayedTimeInNanoseconds() / 1e9);
        }

        /// <summary>Starts, stops or moves the clips to where the record has them at the time, in seconds, and plays
        /// the one-shots replayed as they happen.</summary>
        internal void Sync(double time)
        {
            foreach (var source in _sources.Values)
                Sync(source, time);

            foreach (var (source, clip, volumeScale, eventTime) in _oneShots)
            {
                if (time - eventTime <= OneShotWindow && source.Audio != null && source.Audio.isActiveAndEnabled &&
                    !(_listenerPause && !source.IgnoreListenerPause))
                    source.Audio.PlayOneShot(clip, volumeScale);
            }

            _oneShots.Clear();
        }

        private void OnDestroy()
        {
            if (_ears == null)
                return;

            Destroy(_ears.gameObject);
            AudioListener.volume = 1;
        }

        // Starts, stops or moves the clip to where the record has it at the time.
        private static void Sync(Source source, double time)
        {
            var audio = source.Audio;
            if (audio == null)
                return;

            var clip = audio.clip;
            if (clip == null || !audio.isActiveAndEnabled ||
                !source.Playback.TryGetPosition(time, clip.length, audio.loop, out var position))
            {
                if (source.Started)
                    audio.Stop();
                source.Started = false;
                return;
            }

            if (!source.Started || !audio.isPlaying)
            {
                if (source.Started && !audio.loop &&
                    clip.length - position <= EndLagSteps * Time.fixedDeltaTime * Math.Abs(audio.pitch))
                    return;

                audio.Play();
                audio.time = (float)position;
                source.Started = true;
                source.SyncedSeeks = source.Playback.Seeks;
                return;
            }

            var drift = Math.Abs(audio.time - position);
            if (audio.loop)
                drift = Math.Min(drift, clip.length - drift);
            // The application's seeks are replayed however short.
            if (drift > MaxDrift || source.SyncedSeeks != source.Playback.Seeks)
                audio.time = (float)position;
            source.SyncedSeeks = source.Playback.Seeks;
        }

        // The replay is heard from its own listener, as the replayed listeners may be several, or none.
        private void PlaceEars(Player player)
        {
            if (_ears == null)
            {
                var ears = new GameObject("Replay audio listener");
                DontDestroyOnLoad(ears);
                _ears = ears.AddComponent<AudioListener>();
            }

            var camera = player.GetCurrentPreviewCamera();
            var from = HeardFrom(camera != null ? camera.transform : null);
            if (from != null)
                _ears.transform.SetPositionAndRotation(from.position, from.rotation);
        }

        /// <summary>Where the replay is heard from (see <see cref="hearFrom"/>): the recorded listener enabled last,
        /// else the viewport camera.</summary>
        internal Transform HeardFrom(Transform viewportCamera)
        {
            if (hearFrom == HearFrom.RecordedListener && _enabledListeners.Count > 0 &&
                _listeners.TryGetValue(_enabledListeners[^1], out var listener) && listener != null)
                return listener.transform;
            return viewportCamera;
        }

        private Source GetOrCreateSource(PlayerContext ctx, ComponentIdentifier component, double time)
        {
            var id = ctx.Ids.GetGuid(component);
            if (_sources.TryGetValue(id, out var source) && source.Audio != null)
                return source;

            var audio = ctx.GetOrCreateComponentByIdentifier<AudioSource>(component);
            if (audio == null)
                return null;

            source = new Source { Audio = audio };
            source.Playback.SetHeld(time, _listenerPause);
            _sources[id] = source;
            return source;
        }

        private void GetOrCreateListener(PlayerContext ctx, ComponentIdentifier component)
        {
            var id = ctx.Ids.GetGuid(component);
            if (_listeners.TryGetValue(id, out var listener) && listener != null)
                return;

            listener = ctx.GetOrCreateComponentByIdentifier<AudioListener>(component);
            if (listener == null)
                return;

            // Unity hears from a single enabled listener: the replay's own.
            listener.enabled = false;
            _listeners[id] = listener;
        }

        private void ApplyUpdate(PlayerContext ctx, Source source, AudioSourceUpdate update, double time)
        {
            var audio = source.Audio;
            if (update.HasEnabled)
                audio.enabled = update.Enabled;
            if (update.AudioClip != null)
                audio.clip = ctx.GetOrDefaultAssetByIdentifier<AudioClip>(update.AudioClip);
            if (update.AudioMixerGroup != null)
                audio.outputAudioMixerGroup = ctx.GetOrDefaultAssetByIdentifier<AudioMixerGroup>(update.AudioMixerGroup);
            if (update.HasLoop)
                audio.loop = update.Loop;
            if (update.HasMute)
                audio.mute = update.Mute;
            if (update.HasVolume)
                audio.volume = update.Volume;
            if (update.HasPitch)
            {
                audio.pitch = update.Pitch;
                source.Playback.SetRate(time, update.Pitch);
            }

            if (update.HasStereoPan)
                audio.panStereo = update.StereoPan;
            if (update.HasPriority)
                audio.priority = update.Priority;
            if (update.HasBypassEffects)
                audio.bypassEffects = update.BypassEffects;
            if (update.HasBypassListenerEffects)
                audio.bypassListenerEffects = update.BypassListenerEffects;
            if (update.HasBypassReverbZones)
                audio.bypassReverbZones = update.BypassReverbZones;
            if (update.HasIgnoreListenerVolume)
                audio.ignoreListenerVolume = update.IgnoreListenerVolume;
            // Not applied: the viewer pauses every source through the listener (see Player); the recorded listener
            // pause is replayed by the playbacks instead.
            if (update.HasIgnoreListenerPause)
            {
                source.IgnoreListenerPause = update.IgnoreListenerPause;
                source.Playback.SetHeld(time, _listenerPause && !source.IgnoreListenerPause);
            }

            if (update.HasSpatialize)
                audio.spatialize = update.Spatialize;
            if (update.HasSpatializePostEffects)
                audio.spatializePostEffects = update.SpatializePostEffects;
            if (update.HasDopplerLevel)
            {
                source.DopplerLevel = update.DopplerLevel;
                audio.dopplerLevel = update.DopplerLevel * _dopplerFactor;
            }

            if (update.HasVelocityUpdateMode && update.VelocityUpdateMode != Sample.Unity.AudioVelocityUpdateMode.Unspecified)
                audio.velocityUpdateMode = (AudioVelocityUpdateMode)update.VelocityUpdateMode;
            if (update.HasRolloffMode && update.RolloffMode != Sample.Unity.AudioRolloffMode.Unspecified)
                audio.rolloffMode = (AudioRolloffMode)update.RolloffMode;
            if (update.HasMinDistance)
                audio.minDistance = update.MinDistance;
            if (update.HasMaxDistance)
                audio.maxDistance = update.MaxDistance;
            if (update.SpatialBlend != null)
                audio.SetCustomCurve(AudioSourceCurveType.SpatialBlend, update.SpatialBlend.ToEngineType());
            if (update.ReverbZoneMix != null)
                audio.SetCustomCurve(AudioSourceCurveType.ReverbZoneMix, update.ReverbZoneMix.ToEngineType());
            if (update.Spread != null)
                audio.SetCustomCurve(AudioSourceCurveType.Spread, update.Spread.ToEngineType());
            if (update.VolumeRolloff != null)
                audio.SetCustomCurve(AudioSourceCurveType.CustomRolloff, update.VolumeRolloff.ToEngineType());

            // Play on awake is not applied: the replay starts the clips itself, a play on awake being polled as
            // playing. A keyframe also says where a playing or paused clip is, for a replay starting from it.
            if (update.HasIsPlaying && ctx.IsMain)
            {
                var clip = audio.clip;
                double? position = update.HasTimeSamples && clip != null && clip.frequency > 0
                    ? (double)update.TimeSamples / clip.frequency
                    : null;
                source.Playback.SetPlaying(time, update.IsPlaying, position);
            }
        }

        private void PlayEvent(PlayerContext ctx, Source source, AudioSourceEvent sample, double time)
        {
            var playback = source.Playback;
            switch (sample.EventCase)
            {
                case AudioSourceEvent.EventOneofCase.Play:
                    playback.Play(time, sample.Play.Delay);
                    break;
                case AudioSourceEvent.EventOneofCase.PlayScheduled:
                    playback.Play(time, sample.PlayScheduled.Delay);
                    break;
                case AudioSourceEvent.EventOneofCase.SetScheduledStartTime:
                    playback.SetScheduledStart(time, sample.SetScheduledStartTime.Delay);
                    break;
                case AudioSourceEvent.EventOneofCase.SetScheduledEndTime:
                    playback.SetScheduledEnd(time, sample.SetScheduledEndTime.Delay);
                    break;
                case AudioSourceEvent.EventOneofCase.Stop:
                    playback.Stop();
                    break;
                case AudioSourceEvent.EventOneofCase.Pause:
                    playback.Pause(time);
                    break;
                case AudioSourceEvent.EventOneofCase.UnPause:
                    playback.UnPause(time);
                    break;
                case AudioSourceEvent.EventOneofCase.Seek:
                {
                    var clip = source.Audio.clip;
                    if (clip != null && clip.frequency > 0)
                        playback.Seek(time, (double)sample.Seek.TimeSamples / clip.frequency);
                    break;
                }
                case AudioSourceEvent.EventOneofCase.PlayOneShot:
                {
                    playback.PlayOneShot(time);
                    var clip = ctx.GetOrDefaultAssetByIdentifier<AudioClip>(sample.PlayOneShot.Clip);
                    if (clip != null)
                        _oneShots.Add((source, clip, sample.PlayOneShot.VolumeScale, time));
                    break;
                }
            }
        }
    }
}
