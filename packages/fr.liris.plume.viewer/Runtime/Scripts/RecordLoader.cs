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
using UnityEngine;
using UnityEngine.Profiling;

namespace PLUME
{
    public class RecordLoader : IDisposable
    {
        private const uint LZ4MagicNumber = 0x184D2204;

        private readonly string _path;
        private readonly Stream _file;
        private readonly bool _compressed;
        private readonly TypeRegistry _sampleTypeRegistry;

        public float Progress { get; private set; }

        public LoadingStatus Status { get; private set; }

        /// <summary>The bundle paths of the assets of the record's first frame, once it is read, before the rest of
        /// the record.</summary>
        public IReadOnlyList<string> FirstFrameAssets { get; private set; }

        public RecordLoader(string recordPath, TypeRegistry sampleTypeRegistry)
        {
            Status = LoadingStatus.NotLoading;
            Progress = 0;

            _path = recordPath;
            _sampleTypeRegistry = sampleTypeRegistry;
            _file = File.Open(recordPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            _compressed = IsLZ4Compressed(_file);
        }

        public async UniTask<Record> LoadAsync()
        {
            Status = LoadingStatus.Loading;
            Progress = 0;

            Record record = null;
            var loadingThread = new Thread(() =>
            {
                Profiler.BeginThreadProfiling("PLUME", "RecordLoader.LoadAsync");
                record = Load();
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

            _file.Close();

            if (record.metadata == null || record.graphicsSettings == null)
            {
                record.Dispose();
                throw new InvalidDataException("The record has no metadata or no graphics settings.");
            }

            return record;
        }

        /// <summary>
        /// Reads the record on the calling thread: its samples, and its frames without their data, which the record
        /// decodes on demand. A truncated record is read up to where it is cut off.
        /// </summary>
        internal Record Load()
        {
            var decoder = new FrameDecoder(_path, _compressed, _sampleTypeRegistry);
            var record = new Record(decoder);
            var segment = decoder.AddSegment(0);
            var stream = _compressed ? LZ4Stream.Decode(_file, leaveOpen: true) : _file;
            var reader = new SampleReader(stream, _sampleTypeRegistry);

            while (true)
            {
                try
                {
                    // A compressed record is a sequence of LZ4 frames, one per keyframe segment: a decoder ends with
                    // its frame, the next frame is decoded by a new one.
                    if (!reader.Read())
                    {
                        if (!_compressed || _file.Position >= _file.Length)
                            break;

                        stream.Dispose();
                        segment = decoder.AddSegment(_file.Position);
                        stream = LZ4Stream.Decode(_file, leaveOpen: true);
                        reader = new SampleReader(stream, _sampleTypeRegistry);
                        continue;
                    }

                    Progress = _file.Position / (float)_file.Length;

                    if (reader.Type == Frame.Descriptor)
                    {
                        var (frameNumber, isKeyframe, isSnapshot) = reader.ReadFrameHeader();
                        record.AddFrame(segment.AddFrame(reader.Timestamp ?? 0, frameNumber, isKeyframe, isSnapshot));
                        record.AddObjectSamples(reader.ParseFrameData(Record.IsObjectSample));
                        // Resolved by this thread, which declares the ids.
                        FirstFrameAssets ??= reader.ParseFrameData()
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
                    Debug.LogWarning($"The record is truncated at {_file.Position} of {_file.Length} bytes: the " +
                                     $"samples after it are not loaded.\n{e.GetType().Name}: {e.Message}");
                    break;
                }
            }

            stream.Dispose();
            decoder.Start();
            return record;
        }

        internal static bool IsLZ4Compressed(Stream fileStream)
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
            _file.Dispose();
        }

        public enum LoadingStatus
        {
            NotLoading,
            Loading,
            Done
        }
    }
}
