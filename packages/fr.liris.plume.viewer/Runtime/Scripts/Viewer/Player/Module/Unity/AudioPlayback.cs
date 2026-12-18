using System;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Where the clip of a recorded audio source plays, on the record clock (in seconds), from its playback commands,
    /// seeks and polled state, so that the replay can start, stop or move the clip wherever the timeline is: when
    /// playing on, after a seek, or after a pause of the viewer. A scheduled command takes effect at the time of its
    /// event plus its delay.
    /// </summary>
    internal sealed class AudioPlayback
    {
        // Whether the source plays: started and neither paused nor stopped, though it may only start later
        // (scheduled) or be held by the listener pause.
        private bool _playing;

        // Paused by the application: UnPause resumes from _position.
        private bool _paused;

        // Held by the recorded AudioListener.pause: the clip does not advance.
        private bool _held;

        // While playing, the clip is at _position at _anchorTime and advances by _rate from there; the clip is not
        // heard before _anchorTime (a scheduled start). Otherwise, the position it resumes from.
        private double _anchorTime;
        private double _position;
        private double _rate = 1;

        // The clip stops then (SetScheduledEndTime).
        private double _endTime = double.PositiveInfinity;

        // Set by a seek while the source does not play: the next play starts there.
        private double _startPosition;

        // The record has the polled state of a frame before its commands: a play or stop the polled state did, and the
        // state before it, for the command of the same instant to tell what it was (UnPause, PlayOneShot, Pause).
        private double _polledPlayTime = double.NaN;
        private bool _pausedBeforePolledPlay;
        private double _positionBeforePolledPlay;
        private double _startPositionBeforePolledPlay;
        private double _polledStopTime = double.NaN;
        private double _positionAtPolledStop;

        /// <summary>How many times the clip was moved while playing: the replay moves the clip then, however
        /// little.</summary>
        public int Seeks { get; private set; }

        /// <summary>Play or PlayDelayed, PlayScheduled: plays the clip from the start, after the delay.</summary>
        public void Play(double time, double delay)
        {
            _playing = true;
            _paused = false;
            _anchorTime = time + Math.Max(delay, 0);
            // After a play the polled state started at the same instant, which took the start position already.
            _position = time == _polledPlayTime ? _startPositionBeforePolledPlay : _startPosition;
            _startPosition = 0;
            _endTime = double.PositiveInfinity;
        }

        /// <summary>SetScheduledStartTime: moves the start of a play not started yet.</summary>
        public void SetScheduledStart(double time, double delay)
        {
            if (_playing && _anchorTime > time)
                _anchorTime = time + Math.Max(delay, 0);
        }

        /// <summary>SetScheduledEndTime: stops the clip after the delay.</summary>
        public void SetScheduledEnd(double time, double delay)
        {
            _endTime = time + Math.Max(delay, 0);
        }

        public void Stop()
        {
            _playing = false;
            _paused = false;
            _position = 0;
            _startPosition = 0;
        }

        public void Pause(double time)
        {
            if (!_playing)
            {
                // Stopped by the polled state first: paused where it was then.
                if (time == _polledStopTime)
                {
                    _paused = true;
                    _position = _positionAtPolledStop;
                }

                return;
            }

            _position = PositionAt(time);
            _playing = false;
            _paused = true;
        }

        public void UnPause(double time)
        {
            if (!_paused)
            {
                // Started by the polled state first: it resumes rather than starts over.
                if (time == _polledPlayTime && _pausedBeforePolledPlay)
                {
                    _position = _positionBeforePolledPlay;
                    _anchorTime = time;
                }

                return;
            }

            _paused = false;
            _playing = true;
            _anchorTime = time;
            _endTime = double.PositiveInfinity;
        }

        /// <summary>
        /// PlayOneShot. The polled state has the source playing while a one-shot plays: that is not a play of its
        /// clip.
        /// </summary>
        public void PlayOneShot(double time)
        {
            if (time != _polledPlayTime || !_playing)
                return;

            _playing = false;
            _paused = _pausedBeforePolledPlay;
            _position = _positionBeforePolledPlay;
        }

        /// <summary>The application set the position, in seconds of the clip.</summary>
        public void Seek(double time, double position)
        {
            if (_playing)
            {
                // A play not started yet starts from there.
                _anchorTime = Math.Max(_anchorTime, time);
                _position = position;
                Seeks++;
            }
            else if (_paused)
            {
                _position = position;
            }
            else
            {
                _startPosition = position;
            }
        }

        /// <summary>The pitch: how fast the clip advances.</summary>
        public void SetRate(double time, double rate)
        {
            Reanchor(time);
            _rate = rate;
        }

        /// <summary>Whether the recorded AudioListener.pause holds the source.</summary>
        public void SetHeld(double time, bool held)
        {
            if (held == _held)
                return;

            Reanchor(time);
            _held = held;
        }

        /// <summary>
        /// The polled AudioSource.isPlaying. A play no command started (e.g. play on awake, or a keyframe replayed
        /// after a seek) starts from the start, or from <paramref name="position"/>; a clip that ended stops.
        /// </summary>
        /// <param name="position">Where the clip is then, in seconds of the clip, as a keyframe records it: a playing
        /// clip goes on from there at the current rate; a clip not playing is paused there (a stopped one has no
        /// position), so that UnPause resumes from there.</param>
        public void SetPlaying(double time, bool playing, double? position = null)
        {
            if (playing && !_playing && !_held)
            {
                _polledPlayTime = time;
                _pausedBeforePolledPlay = _paused;
                _positionBeforePolledPlay = _position;
                _startPositionBeforePolledPlay = _startPosition;
                Play(time, 0);
            }
            else if (!playing && _playing && time >= _anchorTime && !_held)
            {
                _polledStopTime = time;
                _positionAtPolledStop = PositionAt(time);
                Stop();
            }

            if (!position.HasValue)
                return;

            // Where the replay already has it, give or take a frame: not a seek of the application.
            if (playing && _playing)
            {
                _anchorTime = Math.Max(_anchorTime, time);
                _position = position.Value;
            }
            else if (!playing && !_playing)
            {
                _paused = true;
                _position = position.Value;
            }
        }

        /// <summary>Where the clip is heard at <paramref name="time"/>, in seconds of the clip.</summary>
        /// <param name="length">The clip's length, in seconds.</param>
        /// <returns>False when the clip is not heard then: not playing, not started yet, held or ended.</returns>
        public bool TryGetPosition(double time, double length, bool loop, out double position)
        {
            position = 0;
            if (!_playing || _held || time < _anchorTime || time >= _endTime || length <= 0)
                return false;

            position = PositionAt(time);
            if (loop)
            {
                position %= length;
                if (position < 0)
                    position += length;
                return true;
            }

            return position >= 0 && position < length;
        }

        private double PositionAt(double time)
        {
            if (!_playing || _held || time <= _anchorTime)
                return _position;
            return _position + (time - _anchorTime) * _rate;
        }

        // From now on, the clip advances from where it is.
        private void Reanchor(double time)
        {
            if (!_playing || time <= _anchorTime)
                return;

            _position = PositionAt(time);
            _anchorTime = time;
        }
    }
}
