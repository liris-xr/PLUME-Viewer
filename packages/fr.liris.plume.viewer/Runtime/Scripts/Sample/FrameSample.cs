using System.Collections.Generic;

namespace PLUME.Sample
{
    public class FrameSample : ISample
    {
        public ulong Timestamp { get; }
        public bool HasTimestamp => true;

        public readonly int FrameNumber;
        public readonly List<RawSample> Data;

        /// <summary>Whether the frame creates every live object with its full state, so replays can start from it.</summary>
        public readonly bool IsKeyframe;

        public FrameSample(ulong timestamp, int frameNumber, List<RawSample> data, bool isKeyframe = false)
        {
            Timestamp = timestamp;
            FrameNumber = frameNumber;
            Data = data;
            IsKeyframe = isKeyframe;
        }
    }
}