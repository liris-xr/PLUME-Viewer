using System;
using System.IO;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using K4os.Compression.LZ4.Streams;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer.Player;
using PLUME.Viewer.Player.Module.Unity;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    public class RuntimeAssetIdsTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Sample.Unity.Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, AssetDeclaration.Descriptor, MeshCreate.Descriptor);

        private static readonly Guid AssetGuid = Guid.NewGuid();
        private static readonly AssetIdentifier MeshId = new() { Id = 1 };
        private static readonly AssetIdentifier OtherSubAssetId = new() { Id = 2 };

        private string _path;

        [TearDown]
        public void DeleteRecord() => File.Delete(_path);

        // A mesh created at runtime in two keyframes, and a second asset of the same file (same GUID).
        private Record LoadRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            using (var file = File.Create(_path))
            {
                void WriteSegment(ulong time)
                {
                    using var stream = LZ4Stream.Encode(file, leaveOpen: true);
                    new PackedSample { Payload = Any.Pack(new RecordMetadata()) }.WriteDelimitedTo(stream);
                    new PackedSample { Payload = Any.Pack(new GraphicsSettings()) }.WriteDelimitedTo(stream);
                    foreach (var id in new[] { MeshId.Id, OtherSubAssetId.Id })
                        new PackedSample
                        {
                            Payload = Any.Pack(new AssetDeclaration { Id = id, Guid = AssetGuid.ToString() })
                        }.WriteDelimitedTo(stream);

                    var frame = new Sample.Unity.Frame { Keyframe = true };
                    frame.Data.Add(Any.Pack(new MeshCreate { Mesh = MeshId }));
                    new PackedSample { Timestamp = time, Payload = Any.Pack(frame) }.WriteDelimitedTo(stream);
                }

                WriteSegment(0);
                WriteSegment(30);
            }

            using var loader = new RecordLoader(_path, Registry);
            return loader.Load();
        }

        [Test]
        public void RuntimeAssetCreatedAgainFromAKeyframe_ResolvesToItsGuid()
        {
            using var record = LoadRecord();
            var host = new GameObject("Modules", typeof(MeshPlayerModule));
            var replay = new Replay(record, null, host.transform, true);
            var ctx = replay.Context;
            Mesh first = null, second = null;
            try
            {
                ReplayTests.Seek(replay, 0);
                first = ctx.GetOrDefaultAssetByIdentifier<Mesh>(MeshId);

                // From the keyframe at 30, which resets the module: it destroys the first mesh.
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                ReplayTests.Seek(replay, 30);
                second = ctx.GetOrDefaultAssetByIdentifier<Mesh>(MeshId);

                Assert.AreNotSame(first, second);
                Assert.AreEqual(AssetGuid, ctx.GetRecordIdentifier(second.GetInstanceID()));
                Assert.AreEqual(second.GetInstanceID(), ctx.GetReplayInstanceId(AssetGuid));
                Assert.AreEqual(Guid.Empty, ctx.GetRecordIdentifier(first.GetInstanceID()));
            }
            finally
            {
                // Resets the module again, which destroys the second mesh.
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                replay.Dispose();
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void SubAssetsOfAFile_EachResolveToItsGuid()
        {
            using var record = LoadRecord();
            var host = new GameObject("Modules");
            var replay = new Replay(record, null, host.transform, true);
            var ctx = replay.Context;
            var mesh = new Mesh();
            var otherMesh = new Mesh();
            try
            {
                ctx.TryAddAssetIdentifierCorrespondence(MeshId, mesh);
                ctx.TryAddAssetIdentifierCorrespondence(OtherSubAssetId, otherMesh);

                Assert.AreEqual(AssetGuid, ctx.GetRecordIdentifier(mesh.GetInstanceID()));
                Assert.AreEqual(AssetGuid, ctx.GetRecordIdentifier(otherMesh.GetInstanceID()));
            }
            finally
            {
                replay.Dispose();
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(otherMesh);
                Object.DestroyImmediate(host);
            }
        }
    }
}
