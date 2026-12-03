using System;
using System.IO;
using System.Linq;
using System.Threading;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using K4os.Compression.LZ4.Streams;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;

namespace PLUME.Tests
{
    public class LegacyRecordConverterTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, GameObjectUpdate.Descriptor,
            TransformUpdate.Descriptor, MeshFilterUpdate.Descriptor, GameObjectDeclaration.Descriptor,
            ComponentDeclaration.Descriptor, AssetDeclaration.Descriptor);

        // Two meshes of one model: sub-assets of a file, which share its GUID.
        private static readonly Guid Model = Guid.NewGuid();
        private static readonly string[] Meshes = { "Custom:Mesh:Assets/model.fbx:a", "Custom:Mesh:Assets/model.fbx:b" };

        private static readonly Guid GameObject = Guid.NewGuid();
        private static readonly Guid Transform = Guid.NewGuid();

        private string _path;
        private string _convertedPath;

        [TearDown]
        public void DeleteRecords()
        {
            foreach (var path in new[] { _path, _convertedPath, _convertedPath + ".meta" })
                File.Delete(path);
        }

        // An identifier as recorded before record-scoped ids: its fields are unknown to the current type, and kept.
        private static T Legacy<T>(MessageParser<T> parser, string guid, ByteString second) where T : IMessage<T>
        {
            var bytes = new MemoryStream();
            var output = new CodedOutputStream(bytes);
            output.WriteTag(1, WireFormat.WireType.LengthDelimited);
            output.WriteString(guid);
            output.WriteTag(2, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(second);
            output.Flush();
            return parser.ParseFrom(bytes.ToArray());
        }

        private static GameObjectIdentifier LegacyGameObject() => Legacy(GameObjectIdentifier.Parser,
            GameObject.ToString(), ByteString.CopyFromUtf8(Transform.ToString()));

        private static ComponentIdentifier LegacyComponent(Guid guid) =>
            Legacy(ComponentIdentifier.Parser, guid.ToString(), LegacyGameObject().ToByteString());

        // Two frames: the transform's game object named, and the transform reparented to the root.
        private void WriteLegacyRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".plm");
            _convertedPath = LegacyRecordConverter.ConvertedPath(_path);

            using var file = File.Create(_path);
            using var stream = LZ4Stream.Encode(file, leaveOpen: true);
            new PackedSample { Payload = Any.Pack(new RecordMetadata { Name = "legacy" }) }.WriteDelimitedTo(stream);
            new PackedSample { Payload = Any.Pack(new GraphicsSettings()) }.WriteDelimitedTo(stream);

            foreach (var timestamp in new ulong[] { 10, 20 })
            {
                var frame = new Frame { Keyframe = timestamp == 10 };
                frame.Data.Add(Any.Pack(new GameObjectUpdate { Id = LegacyGameObject(), Name = "object" }));
                frame.Data.Add(Any.Pack(new TransformUpdate
                    { Component = LegacyComponent(Transform), ParentTransform = LegacyComponent(Guid.Empty) }));
                foreach (var mesh in Meshes)
                {
                    frame.Data.Add(Any.Pack(new MeshFilterUpdate
                    {
                        Component = LegacyComponent(Transform),
                        Mesh = Legacy(AssetIdentifier.Parser, Model.ToString(), ByteString.CopyFromUtf8(mesh))
                    }));
                }
                new PackedSample { Timestamp = timestamp, Payload = Any.Pack(frame) }.WriteDelimitedTo(stream);
            }
        }

        [Test]
        public void ConvertsIdentifiersToDeclaredIds()
        {
            WriteLegacyRecord();
            var original = File.ReadAllBytes(_path);

            Assert.IsTrue(LegacyRecordConverter.IsLegacy(_path, Registry));
            LegacyRecordConverter.Convert(_path, _convertedPath, Registry, _ => { }, CancellationToken.None);

            CollectionAssert.AreEqual(original, File.ReadAllBytes(_path));
            Assert.IsFalse(LegacyRecordConverter.IsLegacy(_convertedPath, Registry));

            using var loader = new RecordLoader(_convertedPath, Registry);
            using var record = loader.Load();
            var ids = record.Ids;

            foreach (var frame in record.Frames)
            {
                var gameObject = ((GameObjectUpdate)frame.Data[0].Payload).Id;
                var transform = (TransformUpdate)frame.Data[1].Payload;

                Assert.AreEqual(GameObject, ids.GetGuid(gameObject));
                Assert.AreEqual(Transform, ids.GetTransformGuid(gameObject));
                Assert.AreEqual(Transform, ids.GetGuid(transform.Component));
                Assert.AreEqual(GameObject, ids.GetGuid(ids.GetGameObject(transform.Component)));
                Assert.AreEqual(0, transform.ParentTransform.Id);

                CollectionAssert.AreEqual(Meshes, frame.Data.Skip(2)
                    .Select(data => ids.GetAssetBundlePath(((MeshFilterUpdate)data.Payload).Mesh)));
            }
        }

        [Test]
        public void WritesTheMetaFileOfTheConvertedRecord()
        {
            WriteLegacyRecord();
            LegacyRecordConverter.Convert(_path, _convertedPath, Registry, _ => { }, CancellationToken.None);

            using var meta = File.OpenRead(_convertedPath + ".meta");
            Assert.AreEqual("legacy", RecordMetadata.Parser.ParseDelimitedFrom(meta).Name);
            var metrics = RecordMetrics.Parser.ParseDelimitedFrom(meta);
            Assert.AreEqual(20, metrics.Duration);
            Assert.AreEqual(new ulong[] { 10 }, metrics.Keyframes.Select(keyframe => keyframe.Timestamp).ToArray());
        }

        [Test]
        public void LeavesNoCopyWhenCancelled()
        {
            WriteLegacyRecord();

            Assert.Throws<OperationCanceledException>(() => LegacyRecordConverter.Convert(_path, _convertedPath,
                Registry, _ => { }, new CancellationToken(true)));
            Assert.IsFalse(File.Exists(_convertedPath));
        }
    }
}
