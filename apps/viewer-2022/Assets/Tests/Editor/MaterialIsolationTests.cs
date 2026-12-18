using System;
using System.IO;
using Google.Protobuf.Reflection;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer;
using PLUME.Viewer.Player;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Gives the object of MaterialIsolationTests' record a renderer drawing a material of the bundle, shared by every
    // replay as the bundle's are.
    internal sealed class BundleMaterialPlayerModule : PlayerModule
    {
        public Material bundle;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            if (!ctx.HasRuntimeAsset(MaterialIsolationTests.MaterialId))
                ctx.AddRuntimeAsset(MaterialIsolationTests.MaterialId, bundle);

            var r = ctx.GetOrCreateComponentByIdentifier<MeshRenderer>(new ComponentIdentifier { Id = 10 });
            // When created: then the replay's material player module replaces it.
            if (r.sharedMaterial == null)
                r.sharedMaterial = bundle;
        }
    }

    // Each replay, the main one and an analysis' copy, sees the bundle's materials as the record changed them at its
    // own time, never as another replay did: an object's material green at 10, red at 20.
    public class MaterialIsolationTests
    {
        internal static readonly AssetIdentifier MaterialId = new() { Id = 1 };

        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(PLUME.Sample.Unity.Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, GameObjectDeclaration.Descriptor,
            ComponentDeclaration.Descriptor, AssetDeclaration.Descriptor, GameObjectUpdate.Descriptor,
            TransformUpdate.Descriptor, MaterialUpdate.Descriptor);

        private string _path;
        private Record _record;
        private GameObject _modules;
        private Material _bundle;
        private Replay _main;

        private static MaterialUpdate Colored(Color color) => new()
        {
            Material = MaterialId,
            Properties =
            {
                new MaterialProperty
                {
                    Name = "_Color",
                    ColorValue = new PLUME.Sample.Common.Color { R = color.r, G = color.g, B = color.b, A = color.a }
                }
            }
        };

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            using (var file = File.Create(_path))
            using (var segment = ReplayTests.Segment(file))
            {
                var transform = Guid.NewGuid().ToString();
                ReplayTests.Write(segment, new GameObjectDeclaration
                    { Id = 1, Guid = Guid.NewGuid().ToString(), TransformGuid = transform });
                ReplayTests.Write(segment, new ComponentDeclaration
                    { Id = 1, Guid = transform, GameObject = new GameObjectIdentifier { Id = 1 } });
                ReplayTests.Write(segment, new ComponentDeclaration
                    { Id = 10, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
                ReplayTests.Write(segment, new AssetDeclaration { Id = 1, Guid = Guid.NewGuid().ToString() });
                ReplayTests.Write(segment, ReplayTests.FrameOf(true, ReplayTests.Create(1, "Object")), 0);
                ReplayTests.Write(segment, ReplayTests.FrameOf(false, Colored(Color.green)), 10);
                ReplayTests.Write(segment, ReplayTests.FrameOf(false, Colored(Color.red)), 20);
                ReplayTests.Write(segment, ReplayTests.FrameOf(false, ReplayTests.Move(1, 1)), 30);
            }

            using (var loader = new RecordLoader(_path, Registry))
                _record = loader.Load();
            _bundle = new Material(Shader.Find("Hidden/Internal-Colored")) { color = Color.white };
            _modules = RecordQueriesTests.Modules();
            _modules.AddComponent<MaterialPlayerModule>();
            _modules.AddComponent<BundleMaterialPlayerModule>().bundle = _bundle;
            _main = new Replay(_record, null, _modules.transform, true);
        }

        [TearDown]
        public void TearDown()
        {
            _main?.Dispose();
            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_bundle);
            _record.Dispose();
            File.Delete(_path);
        }

        private static Material MaterialOf(PlayerContext replay) =>
            replay.GetOrCreateComponentByIdentifier<MeshRenderer>(new ComponentIdentifier { Id = 10 }).sharedMaterial;

        [Test]
        public void AnAnalysisReplayingAnotherTime_NeverChangesTheMaterialTheViewerShows()
        {
            ReplayTests.Seek(_main, 15);
            Assert.That(MaterialOf(_main.Context).color, Is.EqualTo(Color.green));

            var seen = Color.clear;
            using (var queries = new RecordQueries(_record, null, _modules.transform,
                       TimeRange.FromNanoseconds(25, 35)))
            {
                RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
                {
                    seen = MaterialOf(frame.Context).color;
                    Assert.That(MaterialOf(_main.Context).color, Is.EqualTo(Color.green), "during the generation");
                }));
                // The analysis' instance, destroyed with its replay: at the end of the frame, which edit mode does not
                // allow.
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            }

            Assert.That(seen, Is.EqualTo(Color.red), "the analysis sees its own time");
            Assert.That(MaterialOf(_main.Context).color, Is.EqualTo(Color.green), "after the generation");
            Assert.That(_bundle.color, Is.EqualTo(Color.white), "the bundle's never written");
            // The main replay's, destroyed with it.
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            _main.Dispose();
            _main = null;
        }

        [Test]
        public void AReplaySeekingBack_DrawsTheBundlesMaterialAgain()
        {
            ReplayTests.Seek(_main, 15);
            var instance = MaterialOf(_main.Context);
            Assert.That(instance, Is.Not.SameAs(_bundle));

            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            ReplayTests.Seek(_main, 5);

            Assert.That(MaterialOf(_main.Context), Is.SameAs(_bundle));
            Assert.That(_bundle.color, Is.EqualTo(Color.white));
        }
    }
}
