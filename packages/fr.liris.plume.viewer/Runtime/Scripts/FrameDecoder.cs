using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using K4os.Compression.LZ4.Streams;
using PLUME.Sample;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME
{
    /// <summary>
    /// Decodes the frames of a record file on demand, on a thread of its own, segment by segment: a segment is an LZ4
    /// frame of the file, which a keyframe starts. Only the segment last needed and the next one are kept decoded.
    /// </summary>
    internal sealed class FrameDecoder : IDisposable
    {
        internal sealed class Segment
        {
            public readonly FrameDecoder Decoder;
            public readonly int Index;
            public readonly long Offset;
            public readonly List<FrameSample> Frames = new();

            // The data of the first DecodedCount frames, null when the segment is not decoded.
            public List<RawSample>[] Data;
            public int DecodedCount;

            public Segment(FrameDecoder decoder, int index, long offset)
            {
                Decoder = decoder;
                Index = index;
                Offset = offset;
            }

            public bool IsDecoded => DecodedCount == Frames.Count;

            public FrameSample AddFrame(ulong timestamp, int frameNumber, bool isKeyframe, bool isSnapshot)
            {
                var frame = new FrameSample(timestamp, frameNumber, isKeyframe, isSnapshot, this, Frames.Count);
                Frames.Add(frame);
                return frame;
            }
        }

        private readonly string _path;
        private readonly bool _compressed;
        private readonly TypeRegistry _registry;
        private readonly List<Segment> _segments = new();
        private readonly object _lock = new();
        private Thread _thread;
        private int _needed;
        private bool _disposed;
        private int _decodedChanges;

        public FrameDecoder(string path, bool compressed, TypeRegistry registry)
        {
            _path = path;
            _compressed = compressed;
            _registry = registry;
        }

        /// <summary>Adds the segment starting at the offset of the file, before <see cref="Start"/>.</summary>
        public Segment AddSegment(long offset)
        {
            var segment = new Segment(this, _segments.Count, offset);
            _segments.Add(segment);
            return segment;
        }

        /// <summary>Starts decoding, from the first segment, once every segment is added.</summary>
        public void Start()
        {
            _thread = new Thread(DecodeNeededSegments) { Name = "PLUME frame decoder", IsBackground = true };
            _thread.Start();
        }

        /// <summary>The data of the frame, waiting for its decoding.</summary>
        public List<RawSample> GetData(FrameSample frame)
        {
            lock (_lock)
            {
                while (frame.Segment.DecodedCount <= frame.Index)
                {
                    if (_disposed)
                        throw new ObjectDisposedException(nameof(FrameDecoder));
                    // Again after each wait: another reader may have needed another segment meanwhile.
                    Need(frame.Segment);
                    Monitor.Wait(_lock);
                }

                return frame.Segment.Data[frame.Index];
            }
        }

        /// <summary>
        /// The data of the frame, read on its own if its segment is not decoded, without decoding it for playback: e.g.
        /// an asset's data a keyframe refers to, in an earlier segment.
        /// </summary>
        public List<RawSample> ReadData(FrameSample frame)
        {
            lock (_lock)
            {
                if (frame.Segment.DecodedCount > frame.Index)
                    return frame.Segment.Data[frame.Index];
            }

            var frameIndex = 0;
            foreach (var reader in ReadFrames(frame.Segment))
            {
                if (frameIndex++ == frame.Index)
                    return reader.ParseFrameData();
            }

            throw new InvalidDataException("A segment of the record has fewer frames than when it was loaded.");
        }

        /// <summary>Whether the frames from first to last are decoded, requesting their decoding if not.</summary>
        public bool AreDecoded(FrameSample first, FrameSample last)
        {
            lock (_lock)
            {
                Need(first.Segment);
                for (var index = first.Segment.Index; index < last.Segment.Index; index++)
                {
                    if (!_segments[index].IsDecoded)
                        return false;
                }

                return last.Segment.DecodedCount > last.Index;
            }
        }

        /// <summary>Incremented when frames are decoded or evicted.</summary>
        public int DecodedChanges => Volatile.Read(ref _decodedChanges);

        /// <summary>The time ranges of the decoded frames, one per segment with decoded frames.</summary>
        public List<(ulong Start, ulong End)> DecodedRanges()
        {
            var ranges = new List<(ulong, ulong)>();
            lock (_lock)
            {
                foreach (var segment in _segments)
                {
                    if (segment.DecodedCount == 0)
                        continue;

                    // A decoded segment is played until the next one starts.
                    var next = segment.Index + 1 < _segments.Count ? _segments[segment.Index + 1] : null;
                    var end = segment.IsDecoded && next?.Frames.Count > 0
                        ? next.Frames[0].Timestamp
                        : segment.Frames[segment.DecodedCount - 1].Timestamp;
                    ranges.Add((segment.Frames[0].Timestamp, end));
                }
            }

            return ranges;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                Monitor.PulseAll(_lock);
            }

            _thread?.Join();
        }

        // Under the lock: the other segments than this one and the next are evicted.
        private void Need(Segment segment)
        {
            if (segment.Index == _needed)
                return;

            _needed = segment.Index;
            foreach (var other in _segments)
            {
                if (other.Index == _needed || other.Index == _needed + 1)
                    continue;
                other.Data = null;
                other.DecodedCount = 0;
            }

            _decodedChanges++;
            Monitor.PulseAll(_lock);
        }

        // Under the lock.
        private Segment NextToDecode()
        {
            for (var index = _needed; index <= _needed + 1 && index < _segments.Count; index++)
            {
                if (!_segments[index].IsDecoded)
                    return _segments[index];
            }

            return null;
        }

        private void DecodeNeededSegments()
        {
            while (true)
            {
                Segment segment;
                List<RawSample>[] data;
                lock (_lock)
                {
                    while ((segment = NextToDecode()) == null && !_disposed)
                        Monitor.Wait(_lock);
                    if (_disposed)
                        return;
                    data = segment.Data ??= new List<RawSample>[segment.Frames.Count];
                }

                try
                {
                    Decode(segment, data);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidProtocolBufferException)
                {
                    // Read before by the loader: only a file changed since can fail, its frames are replayed empty.
                    Debug.LogError($"Frames of the record could not be decoded: they are not replayed.\n{e}");
                    lock (_lock)
                    {
                        if (segment.Data != data)
                            continue;
                        for (var index = segment.DecodedCount; index < data.Length; index++)
                            data[index] = new List<RawSample>();
                        segment.DecodedCount = data.Length;
                        _decodedChanges++;
                        Monitor.PulseAll(_lock);
                    }
                }
            }
        }

        // Decodes the frames of the segment not decoded yet, until it is evicted or another segment is needed more.
        private void Decode(Segment segment, List<RawSample>[] data)
        {
            int decodedCount;
            lock (_lock)
                decodedCount = segment.DecodedCount;

            var frameIndex = 0;
            foreach (var reader in ReadFrames(segment))
            {
                if (frameIndex == data.Length)
                    return;
                if (frameIndex < decodedCount)
                {
                    frameIndex++;
                    continue;
                }

                var frameData = reader.ParseFrameData();
                lock (_lock)
                {
                    if (segment.Data != data || _disposed)
                        return;

                    data[frameIndex++] = frameData;
                    segment.DecodedCount = frameIndex;
                    _decodedChanges++;
                    Monitor.PulseAll(_lock);

                    if (NextToDecode() != segment)
                        return;
                }
            }

            if (frameIndex < data.Length)
                throw new InvalidDataException("A segment of the record has fewer frames than when it was loaded.");
        }

        // The reader at each frame of the segment, read from the file.
        private IEnumerable<SampleReader> ReadFrames(Segment segment)
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            file.Position = segment.Offset;
            using var stream = _compressed ? LZ4Stream.Decode(file, leaveOpen: true) : (Stream)file;
            var reader = new SampleReader(stream, _registry);

            while (reader.Read())
            {
                if (reader.Type == Frame.Descriptor)
                    yield return reader;
            }
        }
    }
}
