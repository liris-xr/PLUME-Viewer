using System.Collections;
using System.Collections.Generic;

namespace PLUME.Sample
{
    public class FrameSample : ISample
    {
        public ulong Timestamp { get; }
        public bool HasTimestamp => true;

        public readonly int FrameNumber;

        /// <summary>Whether the frame creates every live object with its full state, so replays can start from it.</summary>
        public readonly bool IsKeyframe;

        /// <summary>
        /// Whether the keyframe holds nothing but that state, the frame before it holding its changes: replays only
        /// play it when they start from it.
        /// </summary>
        public readonly bool IsSnapshot;

        internal readonly FrameDecoder.Segment Segment;

        /// <summary>The frame's position in its <see cref="Segment"/>.</summary>
        internal readonly int Index;

        internal FrameSample(ulong timestamp, int frameNumber, bool isKeyframe, bool isSnapshot,
            FrameDecoder.Segment segment, int index)
        {
            Timestamp = timestamp;
            FrameNumber = frameNumber;
            IsKeyframe = isKeyframe;
            IsSnapshot = isSnapshot;
            Segment = segment;
            Index = index;
        }

        /// <summary>The frame's samples, decoded from the record file: waits for their decoding.</summary>
        public List<RawSample> Data => Segment.Decoder.GetData(this);

        /// <summary>Whether <see cref="Data"/> is decoded, requesting its decoding if not: polled to wait for it.</summary>
        public bool IsDecoded() => Segment.Decoder.AreDecoded(this, this);
    }

    public static class FrameSampleExtensions
    {
        /// <summary>Waits in a coroutine, without blocking, for the data of the frames to be decoded.</summary>
        public static IEnumerator WaitUntilDecoded(this IEnumerable<FrameSample> frames)
        {
            foreach (var frame in frames)
            {
                while (!frame.IsDecoded())
                    yield return null;
            }
        }
    }
}
