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
    public class AssetDataReferenceTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Sample.Unity.Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, AssetDeclaration.Descriptor, MeshCreate.Descriptor,
            MeshUpdate.Descriptor, AssetDataReference.Descriptor);

        private static readonly AssetIdentifier MeshId = new() { Id = 1 };

        private string _path;

        [TearDown]
        public void DeleteRecord() => File.Delete(_path);

        // A mesh created with its data at 10, then a keyframe at 30, in another segment, referring to that data.
        private Record LoadRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            using (var file = File.Create(_path))
            {
                void WriteSegment(params (ulong Time, bool Keyframe, IMessage[] Data)[] frames)
                {
                    using var stream = LZ4Stream.Encode(file, leaveOpen: true);
                    new PackedSample { Payload = Any.Pack(new RecordMetadata()) }.WriteDelimitedTo(stream);
                    new PackedSample { Payload = Any.Pack(new GraphicsSettings()) }.WriteDelimitedTo(stream);
                    new PackedSample { Payload = Any.Pack(new AssetDeclaration { Id = 1, Guid = Guid.NewGuid().ToString() }) }
                        .WriteDelimitedTo(stream);

                    foreach (var (time, keyframe, data) in frames)
                    {
                        var frame = new Sample.Unity.Frame { Keyframe = keyframe };
                        foreach (var message in data)
                            frame.Data.Add(Any.Pack(message));
                        new PackedSample { Timestamp = time, Payload = Any.Pack(frame) }.WriteDelimitedTo(stream);
                    }
                }

                WriteSegment((0, true, Array.Empty<IMessage>()), (10, false, new IMessage[]
                {
                    new MeshCreate { Mesh = MeshId },
                    new MeshUpdate { Mesh = MeshId, Vertices = { 0, 0, 0, 0, 1, 0, 1, 0, 0 } }
                }));
                WriteSegment((30, true, new IMessage[]
                {
                    new MeshCreate { Mesh = MeshId },
                    new AssetDataReference { Asset = MeshId, Time = 10 }
                }));
            }

            using var loader = new RecordLoader(_path, Registry);
            return loader.Load();
        }

        [Test]
        public void ReplayFromAKeyframe_GetsTheDataItRefersTo()
        {
            using var record = LoadRecord();
            var host = new GameObject("Modules", typeof(MeshPlayerModule));
            var replay = new Replay(record, null, host.transform, true);
            Mesh mesh = null;
            try
            {
                ReplayTests.Seek(replay, 30);
                mesh = replay.Context.GetOrDefaultAssetByIdentifier<Mesh>(MeshId);

                Assert.AreEqual(3, mesh.vertexCount);
            }
            finally
            {
                // Resets the module, which destroys the mesh.
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                replay.Dispose();
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(host);
            }
        }
    }
}
