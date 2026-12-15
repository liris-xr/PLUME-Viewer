using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// A replay of a record: its objects (see <see cref="Context"/>), the player modules that play them, its play
    /// position, and its turn at Unity's scene. The main replay is the one the viewer shows and the only one heard.
    /// Another one (e.g. an analysis's) takes the scene while it plays, and hands it back to the main replay once
    /// disposed.
    /// </summary>
    public sealed class Replay : IDisposable
    {
        private readonly PlayerModule[] _playerModules;

        // The copies of the player modules a replay other than the main one plays with, destroyed with it.
        private readonly GameObject _playerModulesCopy;

        // Nothing is played since the replay started, from a keyframe or not: the next window then starts at Time
        // inclusive instead of exclusive, so that the samples at that time are played once.
        private bool _nothingPlayed = true;

        /// <summary>The objects replayed, with their record identifiers.</summary>
        public PlayerContext Context { get; }

        /// <summary>The time replayed: everything up to it is played, once <see cref="IsTimePlayed"/>.</summary>
        public ulong Time { get; private set; }

        /// <summary>Whether the samples at <see cref="Time"/> are played: not until the replay first plays.</summary>
        public bool IsTimePlayed => !_nothingPlayed;

        /// <param name="playerModulesRoot">The player modules: the main replay plays with them, another one with copies,
        /// as they keep state (created materials, simulations...) that the main replay must not share.</param>
        /// <param name="isMain">Whether it is the main replay, the one heard, to which the others hand the scene back.
        /// </param>
        internal Replay(Record record, RecordAssetBundle assets, Transform playerModulesRoot, bool isMain)
        {
            if (isMain)
            {
                _playerModules = playerModulesRoot.GetComponentsInChildren<PlayerModule>();
            }
            else
            {
                // Inactive, so that the copies only play the samples they are given.
                _playerModulesCopy = new GameObject("Player modules copy");
                _playerModulesCopy.SetActive(false);
                _playerModulesCopy.transform.SetParent(playerModulesRoot.parent, false);
                Object.Instantiate(playerModulesRoot.gameObject, _playerModulesCopy.transform);
                _playerModules = _playerModulesCopy.GetComponentsInChildren<PlayerModule>(true);
            }

            Context = PlayerContext.CreatePlayerContext(record, assets, isMain);
        }

        // The first time not played yet: Time itself while nothing is played.
        private ulong NextTime => _nothingPlayed ? Time : Time + 1;

        /// <summary>
        /// Replays up to <paramref name="time"/>: from the last keyframe at or before it, which creates every object
        /// again, when the time is behind <see cref="Time"/> or that keyframe past it (the frames in between are not
        /// played), else on from <see cref="Time"/>.
        /// </summary>
        /// <returns>False, nothing played, while the frames to play are not decoded: their decoding is requested.
        /// </returns>
        public bool TrySeek(ulong time)
        {
            var record = Context.Record;
            var keyframeTime = record.KeyframeTimeAtOrBefore(time);
            var fromKeyframe = time < Time || keyframeTime > Time;

            if (!record.AreFramesDecoded(fromKeyframe ? keyframeTime : NextTime, time))
                return false;

            if (fromKeyframe)
            {
                // Over the objects replayed so far: those the keyframe does not hold are destroyed once it is played.
                foreach (var playerModule in _playerModules)
                    playerModule.ResetReplay();
                Context.ReplayFromKeyframe();

                Time = keyframeTime;
                _nothingPlayed = true;
            }

            PlayUntil(time);
            return true;
        }

        /// <summary>Plays on from <see cref="Time"/> up to <paramref name="time"/>, e.g. while playing.</summary>
        /// <returns>False, nothing played, while the frames to play are not decoded: their decoding is requested.
        /// </returns>
        public bool TryPlayUntil(ulong time)
        {
            if (!Context.Record.AreFramesDecoded(NextTime, time))
                return false;

            PlayUntil(time);
            return true;
        }

        /// <summary>
        /// Seeks the first of <paramref name="times"/>, in increasing order, then plays on to each next one, calling
        /// <paramref name="played"/> with the index of each time once it is played. Run as a coroutine: it waits for
        /// the frames to be decoded, and yields every 33 ms not to freeze the viewer.
        /// </summary>
        public IEnumerator PlayThrough(IReadOnlyList<ulong> times, Action<int> played)
        {
            // The time sliced in this viewer frame: restarted after each yield, the rest of the viewer frame then not
            // taken from the slice.
            var slice = Stopwatch.StartNew();

            for (var i = 0; i < times.Count; i++)
            {
                if (slice.ElapsedMilliseconds > 33)
                {
                    yield return null;
                    slice.Restart();
                }

                while (!(i == 0 ? TrySeek(times[i]) : TryPlayUntil(times[i])))
                {
                    yield return null;
                    slice.Restart();
                }

                played(i);
            }
        }

        // The frames and the samples recorded outside frames from NextTime up to the time, merged by timestamp.
        private void PlayUntil(ulong time)
        {
            if (time < Time || time == Time && !_nothingPlayed)
                return;

            var record = Context.Record;
            Context.Play(_playerModules, record.Frames.GetInTimeRange(NextTime, time),
                record.OtherSamples.GetInTimeRange(NextTime, time));

            Time = time;
            _nothingPlayed = false;
        }

        /// <summary>
        /// Resets the player modules, which also restores what they changed outside the replay (e.g. the bundle
        /// materials), and forgets the replay's objects, unloading its scenes. A replay other than the main one hands
        /// the scene back to it.
        /// </summary>
        public void Dispose()
        {
            foreach (var playerModule in _playerModules)
                playerModule.ResetReplay();

            PlayerContext.Destroy(Context);

            if (_playerModulesCopy != null)
                Object.DestroyImmediate(_playerModulesCopy);
        }
    }
}
