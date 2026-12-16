using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using K4os.Compression.LZ4.Streams;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer;

namespace PLUME.Tests
{
    public class RecordStreamingTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Sample.Unity.Frame.Descriptor,
            Marker.Descriptor, RecordMetadata.Descriptor, GraphicsSettings.Descriptor, TransformUpdate.Descriptor);

        private string _path;

        [TearDown]
        public void DeleteRecord() => File.Delete(_path);

        // One LZ4 frame per segment, starting with a keyframe. Each frame holds a marker labelled with its timestamp,
        // and a reparenting of a transform for frames at multiples of 20.
        private Record LoadRecord(params ulong[][] segments)
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            using (var file = File.Create(_path))
            {
                foreach (var timestamps in segments)
                {
                    using var stream = LZ4Stream.Encode(file, leaveOpen: true);
                    new PackedSample { Payload = Any.Pack(new RecordMetadata()) }.WriteDelimitedTo(stream);
                    new PackedSample { Payload = Any.Pack(new GraphicsSettings()) }.WriteDelimitedTo(stream);

                    foreach (var timestamp in timestamps)
                    {
                        var frame = new Sample.Unity.Frame { Keyframe = timestamp == timestamps[0] };
                        frame.Data.Add(Any.Pack(new Marker { Label = timestamp.ToString() }));
                        frame.Data.Add(Any.Pack(new TransformUpdate
                            { ParentTransform = timestamp % 20 == 0 ? new ComponentIdentifier() : null }));
                        new PackedSample { Timestamp = timestamp, Payload = Any.Pack(frame) }.WriteDelimitedTo(stream);
                    }
                }
            }

            return Load();
        }

        private Record Load()
        {
            using var loader = new RecordLoader(_path, Registry);
            return loader.Load();
        }

        private static string LabelOf(FrameSample frame) => ((Marker)frame.Data[0].Payload).Label;

        [Test]
        public void IndexesFramesAndDecodesThemOnDemand()
        {
            using var record = LoadRecord(new ulong[] { 10, 20 }, new ulong[] { 30, 40 }, new ulong[] { 50 });

            Assert.AreEqual(50, record.Duration);
            CollectionAssert.AreEqual(new ulong[] { 10, 30, 50 }, record.Keyframes.Select(frame => frame.Timestamp));
            CollectionAssert.AreEqual(new[] { "10", "20", "30", "40", "50" }, record.Frames.Select(LabelOf));
        }

        [Test]
        public void KeepsObjectSamplesWithoutDecodingFrames()
        {
            using var record = LoadRecord(new ulong[] { 10, 20 }, new ulong[] { 30, 40 });

            CollectionAssert.AreEqual(new ulong[] { 20, 40 }, record.ObjectSamples.Select(sample => sample.Timestamp));
        }

        [Test]
        public void KeepsDecodedOnlyTheNeededSegmentAndTheNext()
        {
            using var record = LoadRecord(new ulong[] { 10, 20 }, new ulong[] { 30 }, new ulong[] { 40 });

            Assert.AreEqual("40", LabelOf(record.Frames[3]));
            Assert.IsFalse(record.AreFramesDecoded(10, 20));

            var watch = Stopwatch.StartNew();
            while (!record.AreFramesDecoded(10, 30))
            {
                Assert.Less(watch.ElapsedMilliseconds, 5000);
                Thread.Sleep(1);
            }

            Assert.AreEqual("10", LabelOf(record.Frames[0]));
        }

        // E.g. an asset's data a keyframe refers to, in an earlier segment.
        [Test]
        public void ReadsAFrameOnItsOwnWithoutDecodingItsSegment()
        {
            using var record = LoadRecord(new ulong[] { 10, 20 }, new ulong[] { 30 }, new ulong[] { 40 });

            var watch = Stopwatch.StartNew();
            while (!record.AreFramesDecoded(40, 40))
            {
                Assert.Less(watch.ElapsedMilliseconds, 5000);
                Thread.Sleep(1);
            }

            Assert.AreEqual("20", ((Marker)record.FrameDataAt(20)[0].Payload).Label);
            Assert.IsEmpty(record.FrameDataAt(25));
            Assert.IsFalse(record.DecodedRanges().Any(range => range.StartNanoseconds == 10));
        }

        [Test]
        public void ReplaysATruncatedRecordUpToWhereItIsCut()
        {
            LoadRecord(new ulong[] { 10, 20 }, new ulong[] { 30, 40 }).Dispose();
            using (var file = File.OpenWrite(_path))
                file.SetLength(file.Length - 10);

            using var record = Load();

            Assert.That(record.Frames.Count, Is.InRange(2, 3));
            CollectionAssert.AreEqual(record.Frames.Select(frame => frame.Timestamp.ToString()),
                record.Frames.Select(LabelOf));
        }
    }
}
