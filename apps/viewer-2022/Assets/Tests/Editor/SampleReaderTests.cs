using System.IO;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Sample.Unity;

namespace PLUME.Tests
{
    public class SampleReaderTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Frame.Descriptor, Marker.Descriptor);

        private static readonly Any Unknown = new()
            { TypeUrl = "type.googleapis.com/unknown.Type", Value = ByteString.CopyFromUtf8("unknown") };

        private static SampleReader ReaderOf(params PackedSample[] samples)
        {
            var stream = new MemoryStream();
            foreach (var sample in samples)
                sample.WriteDelimitedTo(stream);
            stream.Position = 0;
            return new SampleReader(stream, Registry);
        }

        [Test]
        public void ReadsTimestampAndPayload()
        {
            var marker = new Marker { Label = "start" };
            var reader = ReaderOf(new PackedSample { Timestamp = 5, Payload = Any.Pack(marker) },
                new PackedSample { Payload = Any.Pack(marker) });

            Assert.IsTrue(reader.Read());
            Assert.AreEqual(5, reader.Timestamp);
            Assert.AreEqual(Marker.Descriptor, reader.Type);
            Assert.AreEqual(marker, reader.ParsePayload());

            Assert.IsTrue(reader.Read());
            Assert.IsNull(reader.Timestamp);

            Assert.IsFalse(reader.Read());
        }

        [Test]
        public void ReadsFrameHeaderAndDataOfKnownTypes()
        {
            var marker = new Marker { Label = "data" };
            var frame = new Frame { FrameNumber = 3, Keyframe = true, Data = { Any.Pack(marker), Unknown } };
            var reader = ReaderOf(new PackedSample { Timestamp = 7, Payload = Any.Pack(frame) });

            Assert.IsTrue(reader.Read());
            Assert.AreEqual((3, true, false), reader.ReadFrameHeader());

            var data = reader.ParseFrameData();
            Assert.AreEqual(1, data.Count);
            Assert.AreEqual(marker, data[0].Payload);
            Assert.AreEqual(7, data[0].Timestamp);
        }

        [Test]
        public void SkipsPayloadsOfUnknownTypes()
        {
            var reader = ReaderOf(new PackedSample { Timestamp = 1, Payload = Unknown });

            Assert.IsTrue(reader.Read());
            Assert.IsNull(reader.Type);
            Assert.IsNull(reader.ParsePayload());
        }

        [Test]
        public void ThrowsOnSampleCutOff()
        {
            var stream = new MemoryStream();
            new PackedSample { Timestamp = 1, Payload = Any.Pack(new Marker { Label = "cut" }) }.WriteDelimitedTo(stream);
            stream.SetLength(stream.Length - 2);
            stream.Position = 0;

            Assert.Throws<EndOfStreamException>(() => new SampleReader(stream, Registry).Read());
        }
    }
}
