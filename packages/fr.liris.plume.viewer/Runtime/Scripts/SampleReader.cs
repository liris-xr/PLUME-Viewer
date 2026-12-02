using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using PLUME.Sample;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME
{
    /// <summary>
    /// Reads the length-delimited samples of a record stream one at a time, into a buffer reused for all of them: their
    /// containers (packed sample, <see cref="Any"/>, frame) are read in place, only payloads are parsed into messages.
    /// </summary>
    internal sealed class SampleReader
    {
        private static readonly uint TimestampTag =
            WireFormat.MakeTag(PackedSample.TimestampFieldNumber, WireFormat.WireType.Varint);

        private static readonly uint PayloadTag =
            WireFormat.MakeTag(PackedSample.PayloadFieldNumber, WireFormat.WireType.LengthDelimited);

        private static readonly uint TypeUrlTag =
            WireFormat.MakeTag(Any.TypeUrlFieldNumber, WireFormat.WireType.LengthDelimited);

        private static readonly uint ValueTag =
            WireFormat.MakeTag(Any.ValueFieldNumber, WireFormat.WireType.LengthDelimited);

        private static readonly uint FrameNumberTag =
            WireFormat.MakeTag(Frame.FrameNumberFieldNumber, WireFormat.WireType.Varint);

        private static readonly uint FrameDataTag =
            WireFormat.MakeTag(Frame.DataFieldNumber, WireFormat.WireType.LengthDelimited);

        private static readonly uint KeyframeTag =
            WireFormat.MakeTag(Frame.KeyframeFieldNumber, WireFormat.WireType.Varint);

        // Shared by the readers of every thread, so that each unknown type is reported once.
        private static readonly ConcurrentDictionary<string, bool> ReportedUnknownTypes = new();

        private readonly Stream _stream;
        private readonly TypeRegistry _registry;

        // The payload types by the hash of their type URL: found without decoding the URL of every sample.
        private readonly Dictionary<int, List<(byte[] Url, MessageDescriptor Type)>> _types = new();

        private byte[] _buffer = new byte[4096];
        private int _length;
        private int _payloadStart;
        private int _payloadEnd;

        public SampleReader(Stream stream, TypeRegistry registry)
        {
            _stream = stream;
            _registry = registry;
        }

        public ulong? Timestamp { get; private set; }

        /// <summary>The type of the sample's payload, null if it is not in the registry.</summary>
        public MessageDescriptor Type { get; private set; }

        /// <summary>
        /// Reads the next sample, or returns false at the end of the stream. A sample cut off by the end of the stream
        /// raises an <see cref="EndOfStreamException"/>, an invalid one an <see cref="InvalidDataException"/>.
        /// </summary>
        public bool Read()
        {
            _length = ReadLength();
            if (_length < 0)
                return false;

            if (_buffer.Length < _length)
                _buffer = new byte[Math.Max(_length, 2 * _buffer.Length)];
            ReadFully();

            Timestamp = null;
            Type = null;
            _payloadStart = _payloadEnd = 0;

            var position = 0;
            while (position < _length)
            {
                var tag = ReadTag(ref position);
                if (tag == TimestampTag)
                    Timestamp = ReadVarint(ref position);
                else if (tag == PayloadTag)
                    Type = ReadAny(ref position, out _payloadStart, out _payloadEnd);
                else
                    Skip(tag, ref position);
            }

            return true;
        }

        /// <summary>The sample's payload, null if its type is not in the registry.</summary>
        public IMessage ParsePayload() => Parse(Type, _payloadStart, _payloadEnd);

        /// <summary>The frame number and keyframe flag of the frame sample read, without reading its data.</summary>
        public (int FrameNumber, bool IsKeyframe) ReadFrameHeader()
        {
            var frameNumber = 0;
            var isKeyframe = false;

            var position = _payloadStart;
            while (position < _payloadEnd)
            {
                var tag = ReadTag(ref position);
                if (tag == FrameNumberTag)
                    frameNumber = (int)ReadVarint(ref position);
                else if (tag == KeyframeTag)
                    isKeyframe = ReadVarint(ref position) != 0;
                else
                    Skip(tag, ref position);
            }

            return (frameNumber, isKeyframe);
        }

        /// <summary>The data of the frame sample read, at its timestamp, without those of types not in the registry.</summary>
        public List<RawSample> ParseFrameData()
        {
            var data = new List<RawSample>();

            var position = _payloadStart;
            while (position < _payloadEnd)
            {
                var tag = ReadTag(ref position);
                if (tag != FrameDataTag)
                {
                    Skip(tag, ref position);
                    continue;
                }

                var type = ReadAny(ref position, out var valueStart, out var valueEnd);
                if (type != null)
                    data.Add(RawSampleUtils.Wrap(Timestamp, Parse(type, valueStart, valueEnd)));
            }

            return data;
        }

        private IMessage Parse(MessageDescriptor type, int start, int end) =>
            type?.Parser.ParseFrom(new ReadOnlySpan<byte>(_buffer, start, end - start));

        // Reads an Any field: returns the type of its value, whose bytes are those from valueStart to valueEnd.
        private MessageDescriptor ReadAny(ref int position, out int valueStart, out int valueEnd)
        {
            var end = ReadLengthDelimited(ref position);
            MessageDescriptor type = null;
            valueStart = valueEnd = position;

            while (position < end)
            {
                var tag = ReadTag(ref position);
                if (tag == TypeUrlTag)
                {
                    var urlEnd = ReadLengthDelimited(ref position);
                    type = FindType(new ReadOnlySpan<byte>(_buffer, position, urlEnd - position));
                    position = urlEnd;
                }
                else if (tag == ValueTag)
                {
                    valueEnd = ReadLengthDelimited(ref position);
                    valueStart = position;
                    position = valueEnd;
                }
                else
                {
                    Skip(tag, ref position);
                }
            }

            return type;
        }

        private MessageDescriptor FindType(ReadOnlySpan<byte> url)
        {
            var hash = 17;
            foreach (var b in url)
                hash = hash * 31 + b;

            if (!_types.TryGetValue(hash, out var candidates))
                _types[hash] = candidates = new List<(byte[], MessageDescriptor)>();

            foreach (var (candidateUrl, candidateType) in candidates)
            {
                if (url.SequenceEqual(candidateUrl))
                    return candidateType;
            }

            var typeUrl = Encoding.UTF8.GetString(url);
            var type = _registry.Find(Any.GetTypeName(typeUrl));
            candidates.Add((url.ToArray(), type));

            if (type == null && ReportedUnknownTypes.TryAdd(typeUrl, true))
                Debug.LogWarning($"Samples of type '{typeUrl}' are ignored: the type is not in the sample type " +
                                 "registry, so these recorded changes are not replayed.");
            return type;
        }

        private uint ReadTag(ref int position) => (uint)ReadVarint(ref position);

        // Returns the end of the field, starting at the position.
        private int ReadLengthDelimited(ref int position)
        {
            var length = ReadVarint(ref position);
            if (length > (ulong)(_length - position))
                throw new InvalidDataException("A field of a sample is cut off.");
            return position + (int)length;
        }

        private ulong ReadVarint(ref int position)
        {
            ulong value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (position >= _length)
                    throw new InvalidDataException("A field of a sample is cut off.");

                var b = _buffer[position++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return value;
            }

            throw new InvalidDataException("A varint of a sample is invalid.");
        }

        private void Skip(uint tag, ref int position)
        {
            switch (WireFormat.GetTagWireType(tag))
            {
                case WireFormat.WireType.Varint:
                    ReadVarint(ref position);
                    break;
                case WireFormat.WireType.Fixed64:
                    position += 8;
                    break;
                case WireFormat.WireType.LengthDelimited:
                    position = ReadLengthDelimited(ref position);
                    break;
                case WireFormat.WireType.Fixed32:
                    position += 4;
                    break;
                default:
                    throw new InvalidDataException($"A sample has a field of unsupported wire type in tag {tag}.");
            }

            if (position > _length)
                throw new InvalidDataException("A field of a sample is cut off.");
        }

        // The varint length of the next sample, -1 at the end of the stream.
        private int ReadLength()
        {
            var firstByte = _stream.ReadByte();
            if (firstByte < 0)
                return -1;

            var length = 0;
            var shift = 0;
            for (var b = firstByte; ; b = _stream.ReadByte(), shift += 7)
            {
                if (b < 0)
                    throw new EndOfStreamException("The length of a sample is cut off.");
                if (shift > 28)
                    throw new InvalidDataException("The length of a sample is invalid.");

                length |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    break;
            }

            if (length < 0)
                throw new InvalidDataException("The length of a sample is invalid.");
            return length;
        }

        private void ReadFully()
        {
            var read = 0;
            while (read < _length)
            {
                var n = _stream.Read(_buffer, read, _length - read);
                if (n == 0)
                    throw new EndOfStreamException($"A sample is cut off after {read} of its {_length} bytes.");
                read += n;
            }
        }
    }
}
