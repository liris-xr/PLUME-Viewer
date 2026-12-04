using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analysis.EyeGaze;

namespace PLUME.Tests
{
    public class EyeGazeSamplesTests
    {
        private static IReadOnlySamplesSortedList<RawSample<InputAction>> Samples(
            params (ulong Time, InputActionPhase Phase)[] samples)
        {
            var list = new SamplesSortedList<RawSample<InputAction>>();
            foreach (var (time, phase) in samples)
                list.Add(new RawSample<InputAction>(time, new InputAction { Phase = phase }));
            return list.AsReadOnly();
        }

        [Test]
        public void ConstantValueRecordedOnce_HoldsUntilCanceled()
        {
            // A value action reports changes only: a gaze origin that never moves is performed once.
            var samples = Samples((60_000_000, InputActionPhase.Started), (60_000_000, InputActionPhase.Performed),
                (19_000_000_000, InputActionPhase.Canceled));

            Assert.IsNull(EyeGazeSamples.At(samples, 10_000_000));
            Assert.IsNotNull(EyeGazeSamples.At(samples, 10_000_000_000));
            Assert.IsNull(EyeGazeSamples.At(samples, 19_500_000_000));
        }
    }
}
