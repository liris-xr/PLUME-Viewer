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

                var reader = new SampleReader(_stream, _sampleTypeRegistry);

                while (true)
                {
                    try
                    {
                        // A compressed record is a sequence of LZ4 frames, one per keyframe segment: a decoder ends
                        // with its frame, the next frame is decoded by a new one.
                        if (!reader.Read())
                        {
                            if (!_compressed || _baseStream.Position >= _baseStream.Length)
                                break;

                            _stream.Dispose();
                            _stream = LZ4Stream.Decode(_baseStream, leaveOpen: true);
                            reader = new SampleReader(_stream, _sampleTypeRegistry);
                            continue;
                        }

                        Progress = _baseStream.Position / (float)_baseStream.Length;

                        if (reader.Type == Frame.Descriptor)
                        {
                            var (frameNumber, isKeyframe) = reader.ReadFrameHeader();
                            var frame = new FrameSample(reader.Timestamp ?? 0, frameNumber, reader.ParseFrameData(),
                                isKeyframe);
                            record.AddFrame(frame);
                            // Resolved by this thread, which declares the ids.
                            FirstFrameAssets ??= frame.Data
                                .SelectMany(sample => AssetReferences.In(sample.Payload))
                                .Select(record.Ids.GetAssetBundlePath).Where(path => path != null).Distinct()
                                .ToList();
                            continue;
                        }

                        var timestamp = reader.Timestamp;
                        switch (reader.ParsePayload())
                        {
                            // Written again at the start of every keyframe segment.
                            case RecordMetadata metadata:
                                record.metadata ??= metadata;
                                break;
                            case GraphicsSettings graphicsSettings:
                                record.graphicsSettings ??= graphicsSettings;
                                break;
                            case GameObjectDeclaration declaration:
                                record.Ids.Declare(declaration);
                                break;
                            case ComponentDeclaration declaration:
                                record.Ids.Declare(declaration);
                                break;
                            case AssetDeclaration declaration:
                                record.Ids.Declare(declaration);
                                break;
                            case Marker marker:
                                record.AddMarkerSample(new RawSample<Marker>(timestamp, marker));
                                break;
                            case InputAction inputAction:
                                record.AddInputActionSample(new RawSample<InputAction>(timestamp, inputAction));
                                break;
                            case StreamSample streamSample:
                                record.AddStreamSample(new RawSample<StreamSample>(timestamp, streamSample));
                                break;
                            case StreamOpen streamOpen:
                                record.AddStreamOpenSample(new RawSample<StreamOpen>(timestamp, streamOpen));
                                break;
                            case StreamClose streamClose:
                                record.AddStreamCloseSample(new RawSample<StreamClose>(timestamp, streamClose));
                                break;
                            case { } other:
                                record.AddOtherSample(RawSampleUtils.Wrap(timestamp, other));
                                break;
                        }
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