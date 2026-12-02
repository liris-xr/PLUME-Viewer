using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using K4os.Compression.LZ4.Streams;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Sample.LSL;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XRITK;
using UnityEngine;
using UnityEngine.Profiling;

namespace PLUME
{
    public class RecordLoader : IDisposable
    {
        private const uint LZ4MagicNumber = 0x184D2204;

        private Stream _baseStream;
        private Stream _stream;
        private readonly bool _compressed;

        public float Progress { get; private set; }

        public LoadingStatus Status { get; private set; }

        /// <summary>The bundle paths of the assets of the record's first frame, once it is decoded, before the rest of
        /// the record.</summary>
        public IReadOnlyList<string> FirstFrameAssets { get; private set; }

        private readonly TypeRegistry _sampleTypeRegistry;

        public RecordLoader(string recordPath, TypeRegistry sampleTypeRegistry)
        {
            Status = LoadingStatus.NotLoading;
            Progress = 0;

            _sampleTypeRegistry = sampleTypeRegistry;

            _baseStream = File.Open(recordPath, FileMode.Open, FileAccess.Read, FileShare.Read);

            _compressed = IsLZ4Compressed(_baseStream);
            _stream = _compressed ? LZ4Stream.Decode(_baseStream, leaveOpen: true) : _baseStream;
        }

        public async UniTask<Record> LoadAsync()
        {
            Status = LoadingStatus.Loading;
            Progress = 0;

            var record = new Record();

            var loadingThread = new Thread(() =>
            {
                Profiler.BeginThreadProfiling("PLUME", "RecordLoader.LoadAsync");

                while (true)
                {
                    try
                    {
                        var packedSample = ReadPackedSample(_stream);

                        // A compressed record is a sequence of LZ4 frames, one per keyframe segment: a decoder ends
                        // with its frame, the next frame is decoded by a new one.
                        if (packedSample == null)
                        {
                            if (!_compressed || _baseStream.Position >= _baseStream.Length)
                                break;

                            _stream.Dispose();
                            _stream = LZ4Stream.Decode(_baseStream, leaveOpen: true);
                            continue;
                        }

                        ulong? timestamp = packedSample.HasTimestamp ? packedSample.Timestamp : null;
                        var payload = packedSample.Payload;

                        // Written again at the start of every keyframe segment.
                        if (payload.Is(RecordMetadata.Descriptor))
                        {
                            record.metadata ??= payload.Unpack<RecordMetadata>();
                            continue;
                        }

                        if (payload.Is(GraphicsSettings.Descriptor))
                        {
                            record.graphicsSettings ??= payload.Unpack<GraphicsSettings>();
                            continue;
                        }

                        if (payload.Is(GameObjectDeclaration.Descriptor))
                        {
                            record.Ids.Declare(payload.Unpack<GameObjectDeclaration>());
                            continue;
                        }

                        if (payload.Is(ComponentDeclaration.Descriptor))
                        {
                            record.Ids.Declare(payload.Unpack<ComponentDeclaration>());
                            continue;
                        }

                        if (payload.Is(AssetDeclaration.Descriptor))
                        {
                            record.Ids.Declare(payload.Unpack<AssetDeclaration>());
                            continue;
                        }

                        var unpackedSample = RawSampleUtils.UnpackAsRawSample(timestamp, payload, _sampleTypeRegistry);

                        switch (unpackedSample)
                        {
                            case RawSample<Frame> frame:
                                // Unpack frame
                                var frameSample = UnpackFrame(frame);
                                record.AddFrame(frameSample);
                                // Resolved by this thread, which declares the ids.
                                FirstFrameAssets ??= frameSample.Data
                                    .SelectMany(sample => AssetReferences.In(sample.Payload))
                                    .Select(record.Ids.GetAssetBundlePath).Where(path => path != null).Distinct()
                                    .ToList();
                                break;
                            case RawSample<Marker> marker:
                                record.AddMarkerSample(marker);
                                break;
                            case RawSample<InputAction> inputAction:
                                record.AddInputActionSample(inputAction);
                                break;
                            case RawSample<StreamSample> streamSample:
                                record.AddStreamSample(streamSample);
                                break;
                            case RawSample<StreamOpen> streamOpen:
                                record.AddStreamOpenSample(streamOpen);
                                break;
                            case RawSample<StreamClose> streamClose:
                                record.AddStreamCloseSample(streamClose);
                                break;
                            case null:
                                break;
                            default:
                                record.AddOtherSample(unpackedSample);
                                break;
                        }

                        Progress = _baseStream.Position / (float)_baseStream.Length;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or InvalidProtocolBufferException)
                    {
                        // E.g. the recorder stopped without closing the file: what was written before is replayed.
                        Debug.LogWarning($"The record is truncated at {_baseStream.Position} of {_baseStream.Length} " +
                                         $"bytes: the samples after it are not loaded.\n{e.GetType().Name}: {e.Message}");
                        break;
                    }
                }

                Profiler.EndThreadProfiling();
            })
            {
                Name = "RecordLoader.LoadAsync"
            };

            loadingThread.Start();

            // Wait until thread finishes loading the record.
            await UniTask.WaitUntil(() => !loadingThread.IsAlive);
            
            Status = LoadingStatus.Done;
            Progress = 1;

            _stream.Close();
            _stream = null;
            _baseStream.Close();

            if (record.metadata == null || record.graphicsSettings == null)
                throw new InvalidDataException("The record has no metadata or no graphics settings.");

            return record;
        }

        /// <summary>
        /// Reads a length-delimited sample, or returns null at the end of the stream. A sample cut off by the end of the
        /// stream raises an <see cref="EndOfStreamException"/>.
        /// </summary>
        private static PackedSample ReadPackedSample(Stream stream)
        {
            var firstByte = stream.ReadByte();
            if (firstByte < 0)
                return null;

            // Varint length, 7 bits per byte, least significant group first.
            var length = 0;
            var shift = 0;
            for (var b = firstByte; ; b = stream.ReadByte(), shift += 7)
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

            var buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = stream.Read(buffer, read, length - read);
                if (n == 0)
                    throw new EndOfStreamException($"A sample is cut off after {read} of its {length} bytes.");
                read += n;
            }

            return PackedSample.Parser.ParseFrom(buffer);
        }

        private FrameSample UnpackFrame(ISample<Frame> frame)
        {
            // Samples of types this viewer does not know (e.g. from a newer recorder) unpack as null: skipped.
            var unpackedFrameData = frame.Payload.Data.Select(frameData =>
                    RawSampleUtils.UnpackAsRawSample(frame.Timestamp, frameData, _sampleTypeRegistry))
                .Where(sample => sample != null).ToList();
            return new FrameSample(frame.Timestamp, frame.Payload.FrameNumber, unpackedFrameData,
                frame.Payload.Keyframe);
        }

        private static bool IsLZ4Compressed(Stream fileStream)
        {
            // Read magic number
            var magicNumber = new byte[4];
            _ = fileStream.Read(magicNumber, 0, 4);
            fileStream.Seek(0, SeekOrigin.Begin);
            var compressed = BitConverter.ToUInt32(magicNumber, 0) == LZ4MagicNumber;
            return compressed;
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _baseStream.Dispose();
        }

        public enum LoadingStatus
        {
            NotLoading,
            Loading,
            Done
        }
    }
}