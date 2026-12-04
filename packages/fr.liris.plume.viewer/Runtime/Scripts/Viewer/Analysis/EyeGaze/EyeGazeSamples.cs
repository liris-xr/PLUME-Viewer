using PLUME.Sample.Unity;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public static class EyeGazeSamples
    {
        /// <summary>The samples of the action with values of this type, e.g. Vector3 for a gaze position.</summary>
        public static IReadOnlySamplesSortedList<RawSample<InputAction>> Of(
            IReadOnlySamplesSortedList<RawSample<InputAction>> inputActions, string action,
            InputAction.ValueOneofCase valueType) =>
            inputActions?.Where(s => s.Payload.Name == action && s.Payload.ValueCase == valueType);

        /// <summary>
        /// The gaze sample in effect at <paramref name="time"/>: the last one before it, which holds until the next one
        /// since a value action only reports changes (e.g. a constant gaze origin is recorded once). Null when there is
        /// none, or when the action was canceled (e.g. tracking lost), whose value is a default one.
        /// </summary>
        public static RawSample<InputAction> At(IReadOnlySamplesSortedList<RawSample<InputAction>> samples, ulong time)
        {
            var idx = samples.FirstIndexBeforeTimestamp(time);
            if (idx < 0)
                return null;

            var sample = samples[idx];
            return sample.Payload.Phase == InputActionPhase.Canceled ? null : sample;
        }
    }
}
