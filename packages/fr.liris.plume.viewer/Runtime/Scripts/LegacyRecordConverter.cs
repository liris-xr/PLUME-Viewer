using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using K4os.Compression.LZ4;
using K4os.Compression.LZ4.Streams;
using PLUME.Sample;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME
{
    /// <summary>
    /// Converts a record of the format before record-scoped ids, whose samples refer to game objects, components and
    /// assets by GUID, to the current format: each GUID gets an id, declared before it is first used. The record is
    /// copied, the original left as it is.
    /// </summary>
    public sealed class LegacyRecordConverter
    {
        // The fields of the identifiers before record-scoped ids: a GUID, then the game object's transform GUID, the
        // component's game object identifier or the asset's bundle path.
        private const int LegacyGuidField = 1;
        private const int LegacySecondField = 2;

        private const string NoGuid = "00000000-0000-0000-0000-000000000000";

        // The fields of each message type that are identifiers or hold some, nested.
        private static readonly Dictionary<MessageDescriptor, FieldDescriptor[]> IdentifierFields = new();

        private readonly Dictionary<string, uint> _gameObjectIds = new();
        private readonly Dictionary<string, uint> _componentIds = new();

        // By GUID and path: the sub-assets of a file (e.g. the meshes of a model) share its GUID.
        private readonly Dictionary<(string, string), uint> _assetIds = new();

        // Every declaration, written again at the start of each keyframe segment, and those to write before the sample
        // being converted.
        private readonly List<IMessage> _declarations = new();
        private readonly List<IMessage> _pendingDeclarations = new();

        private LegacyRecordConverter()
        {
        }

        /// <summary>
        /// The converted copy of the record: next to it, so that it is replayed with the same asset bundle.
        /// </summary>
        public static string ConvertedPath(string recordPath) => Path.Combine(Path.GetDirectoryName(recordPath) ?? "",
            Path.GetFileNameWithoutExtension(recordPath) + "_converted" + Path.GetExtension(recordPath));

        /// <summary>Whether the record refers to objects by GUID, read from its first samples referring to one.</summary>
        public static bool IsLegacy(string recordPath, TypeRegistry registry)
        {
            using var file = File.OpenRead(recordPath);
            using var stream = RecordLoader.IsLZ4Compressed(file)
                ? LZ4Stream.Decode(file, leaveOpen: true)
                : (Stream)file;
            var reader = new SampleReader(stream, registry);

            bool? legacy = null;
            while (legacy == null && reader.Read())
            {
                var payload = reader.ParsePayload();
                if (payload is GameObjectDeclaration or ComponentDeclaration or AssetDeclaration)
                    return false;

                foreach (var message in MessagesOf(payload, registry))
                {
                    ReplaceIdentifiers(message, identifier =>
                    {
                        // An identifier of no object has no field in either format.
                        if (identifier.CalculateSize() > 0)
                            legacy ??= IdOf(identifier) == 0;
                        return identifier;
                    });
                }
            }

            return legacy ?? false;
        }

        /// <summary>
        /// Writes the converted copy of the record, and its .meta file, on the calling thread. Both are written to
        /// temporary files first: a conversion that fails or is cancelled leaves no copy behind.
        /// </summary>
        public static void Convert(string recordPath, string convertedPath, TypeRegistry registry,
            Action<float> progress, CancellationToken cancellationToken)
        {
            var temporaryPath = convertedPath + ".tmp";
            var temporaryMetaPath = convertedPath + ".meta.tmp";

            try
            {
                var (metadata, metrics) =
                    new LegacyRecordConverter().Write(recordPath, temporaryPath, registry, progress, cancellationToken);

                using (var meta = File.Create(temporaryMetaPath))
                {
                    metadata.WriteDelimitedTo(meta);
                    metrics.WriteDelimitedTo(meta);
                }

                File.Delete(convertedPath + ".meta");
                File.Move(temporaryMetaPath, convertedPath + ".meta");
                File.Move(temporaryPath, convertedPath);
            }
            finally
            {
                File.Delete(temporaryPath);
                File.Delete(temporaryMetaPath);
            }
        }

        private (RecordMetadata, RecordMetrics) Write(string recordPath, string convertedPath, TypeRegistry registry,
            Action<float> progress, CancellationToken cancellationToken)
        {
            RecordMetadata metadata = null;
            var metrics = new RecordMetrics { IsSequential = true };

            using var input = File.OpenRead(recordPath);
            using var output = File.Create(convertedPath);
            var compressed = RecordLoader.IsLZ4Compressed(input);

            // One LZ4 frame per keyframe segment in both files, the converted one starting with every declaration so
            // far, as the recorder writes them.
            while (input.Position < input.Length)
            {
                var segmentOffset = (ulong)output.Position;
                var keyframeListed = false;

                using var segmentInput = compressed ? LZ4Stream.Decode(input, leaveOpen: true) : (Stream)input;
                using var segmentOutput = LZ4Stream.Encode(output, LZ4Level.L00_FAST, leaveOpen: true);
                var reader = new SampleReader(segmentInput, registry);

                foreach (var declaration in _declarations)
                    WriteSample(segmentOutput, null, declaration);

                try
                {
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        progress(input.Position / (float)input.Length);

                        // Of types this viewer does not know: not replayed either way.
                        var payload = reader.ParsePayload();
                        if (payload == null)
                            continue;

                        metadata ??= payload as RecordMetadata;
                        ConvertIdentifiers(payload, registry);

                        foreach (var declaration in _pendingDeclarations)
                            WriteSample(segmentOutput, null, declaration);
                        _pendingDeclarations.Clear();
                        WriteSample(segmentOutput, reader.Timestamp, payload);

                        if (reader.Timestamp is { } timestamp)
                        {
                            metrics.IsSequential &= timestamp >= metrics.Duration;
                            metrics.Duration = Math.Max(metrics.Duration, timestamp);
                        }

                        if (payload is Frame { Keyframe: true } keyframe && !keyframeListed)
                        {
                            metrics.Keyframes.Add(new Sample.Keyframe
                            {
                                Timestamp = reader.Timestamp ?? 0, FrameNumber = keyframe.FrameNumber,
                                Offset = segmentOffset
                            });
                            keyframeListed = true;
                        }
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidProtocolBufferException)
                {
                    // As when it is loaded: what was written before is converted.
                    Debug.LogWarning($"The record is truncated at {input.Position} of {input.Length} bytes: the " +
                                     $"samples after it are not converted.\n{e.GetType().Name}: {e.Message}");
                    break;
                }

                if (!compressed)
                    break;
            }

            return (metadata ?? new RecordMetadata(), metrics);
        }

        private static void WriteSample(Stream stream, ulong? timestamp, IMessage payload)
        {
            var sample = new PackedSample { Payload = Any.Pack(payload) };
            if (timestamp is { } time)
                sample.Timestamp = time;
            sample.WriteDelimitedTo(stream);
        }

        private void ConvertIdentifiers(IMessage payload, TypeRegistry registry)
        {
            if (payload is not Frame frame)
            {
                ReplaceIdentifiers(payload, ConvertIdentifier);
                return;
            }

            foreach (var data in frame.Data)
            {
                var message = data.Unpack(registry);
                if (message == null)
                    continue;
                ReplaceIdentifiers(message, ConvertIdentifier);
                data.Value = message.ToByteString();
            }
        }

        private IMessage ConvertIdentifier(IMessage identifier)
        {
            var (guid, second) = ReadLegacyIdentifier(identifier.ToByteString());

            return identifier switch
            {
                GameObjectIdentifier => new GameObjectIdentifier { Id = GameObjectId(guid, second) },
                ComponentIdentifier => new ComponentIdentifier { Id = ComponentId(guid, second) },
                _ => new AssetIdentifier { Id = AssetId(guid, second) }
            };
        }

        private uint GameObjectId(string guid, ByteString transformGuid)
        {
            if (TryAssignId(_gameObjectIds, guid, guid, out var id))
            {
                var transform = transformGuid.ToStringUtf8();
                Declare(new GameObjectDeclaration
                    { Id = id, Guid = guid, TransformGuid = IsGuid(transform) ? transform : NoGuid });
            }

            return id;
        }

        private uint ComponentId(string guid, ByteString gameObject)
        {
            if (TryAssignId(_componentIds, guid, guid, out var id))
            {
                var (gameObjectGuid, transformGuid) = ReadLegacyIdentifier(gameObject);
                // Declared before the component.
                var gameObjectId = GameObjectId(gameObjectGuid, transformGuid);
                Declare(new ComponentDeclaration
                    { Id = id, Guid = guid, GameObject = new GameObjectIdentifier { Id = gameObjectId } });
            }

            return id;
        }

        private uint AssetId(string guid, ByteString assetBundlePath)
        {
            var path = assetBundlePath.ToStringUtf8();
            if (TryAssignId(_assetIds, (guid, path), guid, out var id))
                Declare(new AssetDeclaration { Id = id, Guid = guid, AssetBundlePath = path });

            return id;
        }

        // The id of the key, and whether it is new, to declare: 0, never declared, for no object (empty or zero GUID).
        private static bool TryAssignId<TKey>(Dictionary<TKey, uint> ids, TKey key, string guid, out uint id)
        {
            if (ids.TryGetValue(key, out id))
                return false;

            id = IsGuid(guid) ? (uint)ids.Count + 1 : 0;
            ids[key] = id;
            return id != 0;
        }

        private void Declare(IMessage declaration)
        {
            _declarations.Add(declaration);
            _pendingDeclarations.Add(declaration);
        }

        private static bool IsGuid(string guid) => Guid.TryParse(guid, out var parsed) && parsed != Guid.Empty;

        // Read from its unknown fields: the current identifier types only have the id.
        private static (string Guid, ByteString Second) ReadLegacyIdentifier(ByteString identifier)
        {
            var guid = "";
            var second = ByteString.Empty;
            var input = identifier.CreateCodedInput();

            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case LegacyGuidField:
                        guid = input.ReadString();
                        break;
                    case LegacySecondField:
                        second = input.ReadBytes();
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }

            return (guid, second);
        }

        private static uint IdOf(IMessage identifier) => identifier switch
        {
            GameObjectIdentifier gameObject => gameObject.Id,
            ComponentIdentifier component => component.Id,
            AssetIdentifier asset => asset.Id,
            _ => 0
        };

        // The payload, or the data of a frame.
        private static IEnumerable<IMessage> MessagesOf(IMessage payload, TypeRegistry registry) => payload switch
        {
            Frame frame => frame.Data.Select(data => data.Unpack(registry)).Where(message => message != null),
            null => Enumerable.Empty<IMessage>(),
            _ => new[] { payload }
        };

        private static bool IsIdentifier(MessageDescriptor type) => type == GameObjectIdentifier.Descriptor ||
                                                                    type == ComponentIdentifier.Descriptor ||
                                                                    type == AssetIdentifier.Descriptor;

        /// <summary>Replaces each identifier in the message, nested ones included, by what it is mapped to.</summary>
        private static void ReplaceIdentifiers(IMessage message, Func<IMessage, IMessage> map)
        {
            foreach (var field in FieldsHoldingIdentifiers(message.Descriptor))
            {
                if (field.IsRepeated)
                {
                    var values = (IList)field.Accessor.GetValue(message);
                    for (var i = 0; i < values.Count; i++)
                        values[i] = Replace((IMessage)values[i], map);
                }
                else if (field.Accessor.GetValue(message) is IMessage value)
                {
                    field.Accessor.SetValue(message, Replace(value, map));
                }
            }
        }

        private static IMessage Replace(IMessage message, Func<IMessage, IMessage> map)
        {
            if (IsIdentifier(message.Descriptor))
                return map(message);

            ReplaceIdentifiers(message, map);
            return message;
        }

        private static FieldDescriptor[] FieldsHoldingIdentifiers(MessageDescriptor type)
        {
            lock (IdentifierFields)
            {
                if (IdentifierFields.TryGetValue(type, out var fields))
                    return fields;

                // None while computed: a message type nesting itself does not recurse forever.
                IdentifierFields[type] = Array.Empty<FieldDescriptor>();
                fields = type.Fields.InFieldNumberOrder()
                    .Where(field => field.FieldType == FieldType.Message && !field.IsMap &&
                                    (IsIdentifier(field.MessageType) ||
                                     FieldsHoldingIdentifiers(field.MessageType).Length > 0))
                    .ToArray();
                IdentifierFields[type] = fields;
                return fields;
            }
        }
    }
}
