using NUnit.Framework;
using PLUME.Viewer.Player.Module.Unity;

namespace PLUME.Tests
{
    public class AudioPlaybackTests
    {
        private const double Length = 10;

        private static double? At(AudioPlayback playback, double time, bool loop = false) =>
            playback.TryGetPosition(time, Length, loop, out var position) ? position : null;

        [Test]
        public void Play_WithDelay_IsHeardFromTheStartOnceTheDelayIsOver()
        {
            var playback = new AudioPlayback();
            playback.Play(2, 0.5);

            Assert.IsNull(At(playback, 2.4));
            Assert.AreEqual(0, At(playback, 2.5).Value, 1e-9);
            Assert.AreEqual(1.5, At(playback, 4).Value, 1e-9);
        }

        // The delay maps the DSP time the command targets onto the record clock: event time plus delay.
        [Test]
        public void ScheduledStartAndEnd_TakeEffectAtTheEventTimePlusTheirDelay()
        {
            var playback = new AudioPlayback();
            playback.Play(1, 3);
            playback.SetScheduledStart(2, 1);
            playback.SetScheduledEnd(2, 4);

            Assert.IsNull(At(playback, 2.9));
            Assert.AreEqual(2, At(playback, 5).Value, 1e-9);
            Assert.IsNull(At(playback, 6));
        }

        [Test]
        public void SetScheduledStart_OnceStarted_DoesNotMoveTheClip()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.SetScheduledStart(1, 2);

            Assert.AreEqual(1.5, At(playback, 1.5).Value, 1e-9);
        }

        [Test]
        public void Play_WithANegativeDelay_StartsAtTheEvent()
        {
            var playback = new AudioPlayback();
            playback.Play(1, -0.5);

            Assert.AreEqual(1, At(playback, 2).Value, 1e-9);
        }

        [Test]
        public void PauseThenUnPause_ResumesWhereItWas()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.Pause(2);

            Assert.IsNull(At(playback, 3));
            playback.UnPause(5);
            Assert.AreEqual(3, At(playback, 6).Value, 1e-9);
        }

        [Test]
        public void Stop_ThenPlay_StartsOver()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.Stop();
            Assert.IsNull(At(playback, 1));

            playback.UnPause(2);
            Assert.IsNull(At(playback, 3), "a stopped clip is not resumed");

            playback.Play(4, 0);
            Assert.AreEqual(1, At(playback, 5).Value, 1e-9);
        }

        [Test]
        public void Seek_MovesThePlayingClip_OrWhereTheNextPlayStarts()
        {
            var playback = new AudioPlayback();
            playback.Seek(0, 4);
            playback.Play(1, 0);
            Assert.AreEqual(5, At(playback, 2).Value, 1e-9);

            playback.Seek(3, 1);
            Assert.AreEqual(2, At(playback, 4).Value, 1e-9);
        }

        // As Unity does: Play starts where the application set the position last, in any state and even after the
        // clip ended, until Stop.
        [Test]
        public void Play_AfterTheClipEnded_StartsWhereTheLastSeekPutIt()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.Seek(1, 3);
            playback.SetPlaying(5, false);

            playback.Play(6, 0);
            Assert.AreEqual(4, At(playback, 7).Value, 1e-9);
            playback.SetPlaying(8, false);
            playback.Play(9, 0);
            Assert.AreEqual(4, At(playback, 10).Value, 1e-9);
        }

        [Test]
        public void Play_AfterASeekWhilePaused_StartsThere()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.Pause(1);
            playback.Seek(2, 3);
            playback.UnPause(3);
            playback.SetPlaying(10, false);

            playback.Play(11, 0);
            Assert.AreEqual(4, At(playback, 12).Value, 1e-9);
        }

        [Test]
        public void Stop_ForgetsWhereTheApplicationSetThePosition()
        {
            var playback = new AudioPlayback();
            playback.Seek(0, 3);
            playback.Stop();
            playback.Play(1, 0);
            Assert.AreEqual(1, At(playback, 2).Value, 1e-9);

            playback.Seek(3, 5);
            playback.Stop();
            playback.Play(4, 0);
            Assert.AreEqual(1, At(playback, 5).Value, 1e-9);
        }

        [Test]
        public void Rate_AdvancesTheClipFasterFromWhenItChanges()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.SetRate(2, 2);

            Assert.AreEqual(4, At(playback, 3).Value, 1e-9);
        }

        [Test]
        public void Held_ByTheListenerPause_DoesNotAdvance()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.SetHeld(1, true);

            Assert.IsNull(At(playback, 2));
            playback.SetHeld(4, false);
            Assert.AreEqual(2, At(playback, 5).Value, 1e-9);
        }

        [Test]
        public void EndOfClip_IsNotHeardUnlessLooping()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);

            Assert.IsNull(At(playback, 12));
            Assert.AreEqual(2, At(playback, 12, true).Value, 1e-9);
        }

        // E.g. a play on awake, or a keyframe of a record without the position of the playing clips.
        [Test]
        public void PolledPlaying_WithoutCommand_StartsFromTheStart_AndPolledStopStops()
        {
            var playback = new AudioPlayback();
            playback.SetPlaying(3, true);
            Assert.AreEqual(1, At(playback, 4).Value, 1e-9);

            playback.SetPlaying(5, false);
            Assert.IsNull(At(playback, 6));
        }

        // A seek past a keyframe replays from it: a long clip started before resumes where the keyframe has it, then
        // advances with the pitch and stays still while held.
        [Test]
        public void KeyframePosition_AfterASeek_ResumesALongClipThere()
        {
            const double length = 600;
            var playback = new AudioPlayback();
            playback.SetRate(20, 2);
            playback.SetPlaying(20, true, 300);

            Assert.IsTrue(playback.TryGetPosition(21.5, length, false, out var position));
            Assert.AreEqual(303, position, 1e-9);

            playback.SetHeld(22, true);
            playback.SetHeld(24, false);
            Assert.IsTrue(playback.TryGetPosition(25, length, false, out position));
            Assert.AreEqual(306, position, 1e-9);
        }

        // A seek past a keyframe where the clip is paused: UnPause after the seek resumes it where it was paused.
        [Test]
        public void KeyframePosition_OfAPausedClip_IsWhereUnPauseResumesAfterASeek()
        {
            const double length = 600;
            var playback = new AudioPlayback();
            playback.SetPlaying(20, false, 300);

            Assert.IsFalse(playback.TryGetPosition(21, length, false, out _));
            playback.UnPause(22);
            Assert.IsTrue(playback.TryGetPosition(23.5, length, false, out var position));
            Assert.AreEqual(301.5, position, 1e-9);
        }

        [Test]
        public void KeyframePosition_OfAClipPlayingOn_MovesItThere()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.SetPlaying(5, true, 4.5);

            Assert.AreEqual(5.5, At(playback, 6).Value, 1e-9);
        }

        // A record has a frame's polled state before its commands, at the same instant.
        [Test]
        public void Pause_AfterThePolledStop_PausesWhereTheClipWas()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.SetPlaying(2, false);
            playback.Pause(2);

            playback.UnPause(5);
            Assert.AreEqual(3, At(playback, 6).Value, 1e-9);
        }

        [Test]
        public void UnPause_AfterThePolledPlay_ResumesWhereTheClipWasPaused()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.Pause(2);
            playback.SetPlaying(5, true);
            playback.UnPause(5);

            Assert.AreEqual(3, At(playback, 6).Value, 1e-9);
        }

        [Test]
        public void PlayOneShot_AfterThePolledPlay_DoesNotPlayTheClip()
        {
            var playback = new AudioPlayback();
            playback.SetPlaying(1, true);
            playback.PlayOneShot(1);

            Assert.IsNull(At(playback, 2));
            playback.SetPlaying(3, false);
            Assert.IsNull(At(playback, 4));
        }

        [Test]
        public void PlayOneShot_WhileTheClipPlays_LetsItPlay()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 0);
            playback.PlayOneShot(1);

            Assert.AreEqual(2, At(playback, 2).Value, 1e-9);
        }

        [Test]
        public void Play_AfterThePolledPlay_StartsWhereASeekPutIt()
        {
            var playback = new AudioPlayback();
            playback.Seek(0, 4);
            playback.SetPlaying(1, true);
            playback.Play(1, 0);

            Assert.AreEqual(5, At(playback, 2).Value, 1e-9);
        }

        [Test]
        public void Seeks_CountTheApplicationsSeeksOfThePlayingClip_NotTheKeyframes()
        {
            var playback = new AudioPlayback();
            playback.Seek(0, 4);
            playback.Play(1, 0);
            playback.SetPlaying(2, true, 5);
            Assert.AreEqual(0, playback.Seeks);

            playback.Seek(3, 1);
            Assert.AreEqual(1, playback.Seeks);
        }

        [Test]
        public void PolledNotPlaying_BeforeAScheduledStart_KeepsTheSchedule()
        {
            var playback = new AudioPlayback();
            playback.Play(0, 2);
            playback.SetPlaying(1, false);

            Assert.AreEqual(1, At(playback, 3).Value, 1e-9);
        }
    }
}
