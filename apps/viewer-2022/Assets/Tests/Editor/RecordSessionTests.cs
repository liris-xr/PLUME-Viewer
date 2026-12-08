using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using K4os.Compression.LZ4.Streams;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.TestTools;

namespace PLUME.Tests
{
    /// <summary>
    /// Opens records written to a folder of their own, with a bundle archive next to them that fails to load: no test
    /// bundle loads, which needs one built for this Unity version. Switching to a record's render pipeline and
    /// diffusion profiles, after its bundle is loaded, is not reached.
    /// </summary>
    public class RecordSessionTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, GameObjectUpdate.Descriptor);

        private readonly List<RecordSession> _sessions = new();
        private string _folder;
        private string[] _extractedBefore;

        /// <summary>Answers the files in turn, then cancels; answers the conversion, or never when not set.</summary>
        private sealed class ScriptedPrompts : IRecordPrompts
        {
            public readonly Queue<string> Files = new();
            public readonly List<string> Asked = new();
            public bool? Convert;

            public UniTask<string> AskForFileAsync(string title, string extension, string folder,
                CancellationToken cancellation)
            {
                Asked.Add(title);
                return UniTask.FromResult(Files.Count > 0 ? Files.Dequeue() : null);
            }

            public UniTask<bool> AskToConvertAsync(string convertedPath, CancellationToken cancellation)
            {
                Asked.Add("Convert");
                return Convert is { } convert ? UniTask.FromResult(convert) : UniTask.Never<bool>(cancellation);
            }
        }

        [SetUp]
        public void CreateFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(_folder);
            _extractedBefore = BundleFolders();
        }

        // Every session undone, as the next test's sessions wait for it.
        [UnityTearDown]
        public IEnumerator DisposeSessions() => Run(async () =>
        {
            foreach (var session in _sessions)
                session.Dispose();

            foreach (var session in _sessions)
                await session.Undone.Timeout(TimeSpan.FromSeconds(10), DelayType.Realtime);

            _sessions.Clear();
            Directory.Delete(_folder, true);
        });

        // An iterator the compiler makes, as the test runner sets its state, over the test's task.
        private static IEnumerator Run(Func<UniTask> test)
        {
            var task = test();
            while (!task.Status.IsCompleted())
                yield return null;
            task.GetAwaiter().GetResult();
        }

        private RecordSession Open(string recordPath, IRecordPrompts prompts)
        {
            var session = RecordSession.Open(recordPath, prompts, Registry, null);
            _sessions.Add(session);
            return session;
        }

        private static UniTask Until(Func<bool> condition) =>
            UniTask.WaitUntil(condition).Timeout(TimeSpan.FromSeconds(10), DelayType.Realtime);

        // The folders the bundles are extracted to.
        private static string[] BundleFolders() => Directory.GetDirectories(Path.GetTempPath(), "plume_bundle_*");

        // Those of the test's sessions: other viewers' are there before.
        private string[] ExtractedBundles() => BundleFolders().Except(_extractedBefore).ToArray();

        // One frame, whose game object is identified as before record-scoped ids in a legacy record.
        private string WriteRecord(string name, bool legacy)
        {
            var path = Path.Combine(_folder, name);
            using var file = File.Create(path);
            using var stream = LZ4Stream.Encode(file, leaveOpen: true);
            new PackedSample { Payload = Any.Pack(new RecordMetadata()) }.WriteDelimitedTo(stream);
            new PackedSample { Payload = Any.Pack(new GraphicsSettings()) }.WriteDelimitedTo(stream);

            var frame = new Frame { Keyframe = true };
            if (legacy)
                frame.Data.Add(Any.Pack(new GameObjectUpdate { Id = LegacyGameObject() }));
            new PackedSample { Timestamp = 10, Payload = Any.Pack(frame) }.WriteDelimitedTo(stream);
            return path;
        }

        // A GUID and its transform's: fields unknown to the current type, as LegacyRecordConverterTests writes them.
        private static GameObjectIdentifier LegacyGameObject()
        {
            var bytes = new MemoryStream();
            var output = new CodedOutputStream(bytes);
            output.WriteTag(1, WireFormat.WireType.LengthDelimited);
            output.WriteString(Guid.NewGuid().ToString());
            output.WriteTag(2, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFromUtf8(Guid.NewGuid().ToString()));
            output.Flush();
            return GameObjectIdentifier.Parser.ParseFrom(bytes.ToArray());
        }

        // Next to the records, found without asking. Its asset bundle, when given, is not one.
        private void WriteBundle(byte[] assetBundle = null)
        {
            using var archive = ZipFile.Open(Path.Combine(_folder, "plume_bundle.zip"), ZipArchiveMode.Create);
            if (assetBundle == null)
                return;

            using var entry = archive.CreateEntry("plume_assets").Open();
            entry.Write(assetBundle, 0, assetBundle.Length);
        }

        [Test]
        public void CancellingTheRecordPromptWaitsForARecord()
        {
            var prompts = new ScriptedPrompts();
            var session = Open(null, prompts);

            Assert.IsTrue(session.IsWaitingForRecord);
            Assert.IsNull(session.Error);
            CollectionAssert.AreEqual(new[] { "Open record" }, prompts.Asked);
        }

        [Test]
        public void CancellingTheBundlePromptAsksForTheRecordAgain()
        {
            var prompts = new ScriptedPrompts();
            prompts.Files.Enqueue(WriteRecord("record.plm", legacy: false));
            var session = Open(null, prompts);

            Assert.IsTrue(session.IsWaitingForRecord);
            Assert.IsNull(session.Error);
            CollectionAssert.AreEqual(new[] { "Open record", "Open asset bundle", "Open record" }, prompts.Asked);
            CollectionAssert.IsEmpty(ExtractedBundles());
        }

        [UnityTest]
        public IEnumerator RefusingToConvertALegacyRecordFailsTheConversion() => Run(async () =>
        {
            WriteBundle();
            var recordPath = WriteRecord("legacy.plm", legacy: true);
            LogAssert.Expect(LogType.Error, new Regex("^Failed while converting the record to the current format"));

            var session = Open(recordPath, new ScriptedPrompts { Convert = false });
            await Until(() => session.Error != null);

            StringAssert.Contains("not converted", session.Error);
            StringAssert.Contains("Failed while converting the record to the current format", session.Error);
            Assert.IsFalse(session.IsWaitingForRecord);
            Assert.IsFalse(File.Exists(LegacyRecordConverter.ConvertedPath(recordPath)));
        });

        [UnityTest]
        public IEnumerator ASessionLoadsItsBundleOnceTheSessionBeforeIsUndone() => Run(async () =>
        {
            WriteBundle();
            // Its bundle extracted, it waits for the user to convert it.
            var firstPrompts = new ScriptedPrompts();
            var first = Open(WriteRecord("legacy.plm", legacy: true), firstPrompts);
            await Until(() => firstPrompts.Asked.Contains("Convert") && ExtractedBundles().Length == 1);
            var firstBundle = ExtractedBundles().Single();

            // Would extract its bundle right away, with nothing to ask.
            var second = Open(WriteRecord("record.plm", legacy: false), new ScriptedPrompts());
            await UniTask.DelayFrame(10);

            CollectionAssert.AreEqual(new[] { firstBundle }, ExtractedBundles());
            Assert.IsNull(second.Error);

            LogAssert.Expect(LogType.Error, new Regex("^Failed while reading the record and its asset bundle"));
            first.Dispose();
            await Until(() => second.Error != null);

            Assert.IsFalse(Directory.Exists(firstBundle));
            Assert.IsNull(first.Error);
            StringAssert.Contains("does not contain an asset bundle", second.Error);
            Assert.AreEqual(1, ExtractedBundles().Length);
        });

        [UnityTest]
        public IEnumerator AFailedBundleIsReportedAndLeavesNothingLoaded() => Run(async () =>
        {
            WriteBundle(new byte[] { 1, 2, 3, 4 });
            var loadedBefore = AssetBundle.GetAllLoadedAssetBundles().Count();
            // Also logged by Unity, reading the corrupt bundle and the missing scene bundle.
            LogAssert.ignoreFailingMessages = true;

            var session = Open(WriteRecord("record.plm", legacy: false), new ScriptedPrompts());
            await Until(() => session.Error != null);

            StringAssert.Contains("corrupt", session.Error);
            StringAssert.Contains("Failed while reading the record and its asset bundle", session.Error);

            session.Dispose();
            await session.Undone.Timeout(TimeSpan.FromSeconds(10), DelayType.Realtime);

            Assert.AreEqual(loadedBefore, AssetBundle.GetAllLoadedAssetBundles().Count());
            CollectionAssert.IsEmpty(ExtractedBundles());
        });
    }
}
