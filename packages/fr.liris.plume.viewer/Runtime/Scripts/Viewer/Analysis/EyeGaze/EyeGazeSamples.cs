using PLUME.Sample.Unity;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public static class EyeGazeSamples
    {
        // Older than this, a gaze sample no longer tells where the user looks (eye trackers sample at 30 Hz or more).
        private const ulong MaxAgeNanoseconds = 200_000_000;

        /// <summary>
        /// The gaze sample in effect at <paramref name="time"/>, or null when there is none, when it is stale, or when
        /// the action was canceled (e.g. tracking lost), whose value is a default one.
        /// </summary>
        public static InputAction At(IReadOnlySamplesSortedList<RawSample<InputAction>> samples, ulong time)
        {
            var idx = samples.FirstIndexBeforeTimestamp(time);
            if (idx < 0)
                return null;

            var sample = samples[idx];
            if (sample.Payload.Phase == InputActionPhase.Canceled || time - sample.Timestamp > MaxAgeNanoseconds)
                return null;

            return sample.Payload;
        }
    }
}
