using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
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
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Frame = PLUME.Sample.Unity.Frame;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    public class ReplayTests
    {
        /// <summary>
        /// Logged by the modules that destroy what they created at the end of the frame, which edit mode does not
        /// allow: the tests destroy it themselves.
        /// </summary>
        internal static readonly Regex EditModeDestroy = new("Destroy may not be called from edit mode");

        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, GameObjectDeclaration.Descriptor,
            ComponentDeclaration.Descriptor, GameObjectUpdate.Descriptor, GameObjectDestroy.Descriptor,
            TransformUpdate.Descriptor, RenderSettingsUpdate.Descriptor);

        private static readonly Guid A = Guid.NewGuid();
        private static readonly Guid ATransform = Guid.NewGuid();
        private static readonly Guid B = Guid.NewGuid();
        private static readonly Guid BTransform = Guid.NewGuid();

        private static readonly Color AmbientLight = new(0.5f, 0.25f, 0.125f);

        private string _path;
        private Record _record;
        private GameObject _modules;
        private GlobalRenderState _renderState;
        private readonly List<Replay> _replays = new();

        [SetUp]
        public void LoadRecord()
        {
            _renderState = new GlobalRenderState();
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            using (var file = File.Create(_path))
            {
                using (var segment = Segment(file))
                {
                    Write(segment, new GameObjectDeclaration
                        { Id = 1, Guid = A.ToString(), TransformGuid = ATransform.ToString() });
                    Write(segment, new ComponentDeclaration
                        { Id = 1, Guid = ATransform.ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
                    Write(segment, new GameObjectDeclaration
                        { Id = 2, Guid = B.ToString(), TransformGuid = BTransform.ToString() });
                    Write(segment, new ComponentDeclaration
                        { Id = 2, Guid = BTransform.ToString(), GameObject = new GameObjectIdentifier { Id = 2 } });

                    Write(segment, FrameOf(true, Create(1, "A"), Move(1, 0),
                        new RenderSettingsUpdate
                        {
                            FogDensity = 0.1f,
                            AmbientLightColor = new PLUME.Sample.Common.Color
                                { R = AmbientLight.r, G = AmbientLight.g, B = AmbientLight.b, A = AmbientLight.a }
                        }), 0);
                    Write(segment, FrameOf(false, Move(1, 1)), 10);
                    Write(segment, FrameOf(false, Create(2, "B"), Move(2, 5), Move(1, 2)), 20);
                }

                using (var segment = Segment(file))
                {
                    Write(segment, FrameOf(true, Create(1, "A"), Move(1, 3), Create(2, "B"), Move(2, 5),
                        new RenderSettingsUpdate { FogDensity = 0.3f }), 30);
                    Write(segment, FrameOf(false, new GameObjectDestroy { Id = new GameObjectIdentifier { Id = 2 } },
                        Move(1, 4)), 40);
                    // Outside frames, as the quality settings are recorded.
                    Write(segment, new TransformUpdate
                    {
                        Component = new ComponentIdentifier { Id = 1 },
                        LocalScale = new PLUME.Sample.Common.Vector3 { X = 2, Y = 2, Z = 2 }
                    }, 45);
                    Write(segment, FrameOf(false, new GameObjectUpdate
                        { Id = new GameObjectIdentifier { Id = 1 }, Active = false }), 50);
                }
            }

            using var loader = new RecordLoader(_path, Registry);
            _record = loader.Load();
            _modules = NewModules();
        }

        private static GameObject NewModules() => new("Modules", typeof(GameObjectPlayerModule),
            typeof(TransformPlayerModule), typeof(RenderSettingsPlayerModule));

        [TearDown]
        public void DisposeRecord()
        {
            for (var i = _replays.Count - 1; i >= 0; i--)
                _replays[i].Dispose();
            _replays.Clear();

            Object.DestroyImmediate(_modules);
            _record.Dispose();
            File.Delete(_path);
            _renderState.Restore();
        }

        internal static Stream Segment(Stream file)
        {
            var segment = LZ4Stream.Encode(file, leaveOpen: true);
            Write(segment, new RecordMetadata());
            Write(segment, new GraphicsSettings());
            return segment;
        }

        internal static void Write(Stream stream, IMessage payload, ulong? time = null)
        {
            var sample = new PackedSample { Payload = Any.Pack(payload) };
            if (time.HasValue)
                sample.Timestamp = time.Value;
            sample.WriteDelimitedTo(stream);
        }

        internal static Frame FrameOf(bool keyframe, params IMessage[] data)
        {
            var frame = new Frame { Keyframe = keyframe };
            foreach (var message in data)
                frame.Data.Add(Any.Pack(message));
            return frame;
        }

        internal static GameObjectUpdate Create(uint id, string name) =>
            new() { Id = new GameObjectIdentifier { Id = id }, Name = name, Active = true };

        internal static TransformUpdate Move(uint id, float x) => new()
        {
            Component = new ComponentIdentifier { Id = id },
            LocalPosition = new PLUME.Sample.Common.Vector3 { X = x }
        };

        private Replay Open(bool isMain)
        {
            var replay = new Replay(_record, null, _modules.transform, isMain);
            _replays.Add(replay);
            return replay;
        }

        /// <summary>Seeks once the frames are decoded, by another thread.</summary>
        internal static void Seek(Replay replay, ulong time)
        {
            var watch = Stopwatch.StartNew();
            while (!replay.TrySeek(time))
            {
                Assert.Less(watch.ElapsedMilliseconds, 5000);
                Thread.Sleep(1);
            }
        }

        private static void Run(IEnumerator coroutine)
        {
            var watch = Stopwatch.StartNew();
            while (coroutine.MoveNext())
            {
                Assert.Less(watch.ElapsedMilliseconds, 5000);
                Thread.Sleep(1);
            }
        }

        private static GameObject Find(Replay replay, Guid guid)
        {
            var instanceId = replay.Context.GetReplayInstanceId(guid);
            return instanceId.HasValue ? replay.Context.FindGameObjectByInstanceId(instanceId.Value) : null;
        }

        [Test]
        public void Seek_ForwardAndBack_ReplaysTheStateAtTheTime()
        {
            var replay = Open(true);

            Seek(replay, 20);
            var a = Find(replay, A);
            Assert.AreEqual(new Vector3(2, 0, 0), a.transform.localPosition);
            Assert.AreEqual("B", Find(replay, B).name);

            // Past the keyframe at 30, replayed from it.
            Seek(replay, 40);
            Assert.AreEqual(40UL, replay.Time);
            Assert.AreSame(a, Find(replay, A));
            Assert.AreEqual(new Vector3(4, 0, 0), a.transform.localPosition);
            Assert.IsNull(Find(replay, B));

            // Back, from the keyframe at 0, over the objects replayed so far.
            Seek(replay, 10);
            Assert.AreEqual(10UL, replay.Time);
            Assert.AreSame(a, Find(replay, A));
            Assert.AreEqual(A, replay.Context.GetRecordIdentifier(a.GetInstanceID()));
            Assert.AreEqual(new Vector3(1, 0, 0), a.transform.localPosition);
            Assert.IsNull(Find(replay, B));
        }

        [Test]
        public void AnObjectTheUserHid_StaysHidden_ReplayedAgain_UntilAnotherRecordIsReplayed()
        {
            var replay = Open(true);
            Seek(replay, 20);
            var b = Find(replay, B);
            HiddenObjects.SetHidden(replay.Context, B, true);
            Assert.IsTrue(HiddenObjects.Of(replay.Context)(b.transform));

            // Destroyed at 40, created again by the replay from the keyframe at 0.
            Seek(replay, 40);
            Seek(replay, 20);
            var replayed = Find(replay, B);
            Assert.AreNotSame(b, replayed);
            Assert.IsTrue(HiddenObjects.IsHidden(replay.Context, B));
            Assert.IsTrue(HiddenObjects.Of(replay.Context)(replayed.transform));
            Assert.IsFalse(HiddenObjects.Of(replay.Context)(Find(replay, A).transform));

            var other = PlayerContext.CreatePlayerContext(new Record(null), null, false);
            try
            {
                Assert.IsFalse(HiddenObjects.IsHidden(other, B));
                Assert.IsFalse(HiddenObjects.IsHidden(replay.Context, B), "forgotten once another record is replayed");
                Assert.IsNull(HiddenObjects.Of(replay.Context));
            }
            finally
            {
                PlayerContext.Destroy(other);
            }
        }

        [Test]
        public void OtherReplay_LeavesTheMainOneShown_AndHandsTheSceneBackOnceDisposed()
        {
            var main = Open(true);
            Seek(main, 20);
            var mainA = Find(main, A);

            var other = Open(false);
            Seek(other, 40);
            var otherA = Find(other, A);

            Assert.AreNotSame(mainA, otherA);
            Assert.IsTrue(otherA.activeInHierarchy);
            Assert.IsFalse(mainA.activeInHierarchy);
            Assert.IsTrue(main.Context.IsActiveInReplay(mainA));
            Assert.AreEqual(0.3f, RenderSettings.fogDensity);

            other.Dispose();

            Assert.IsTrue(otherA == null);
            Assert.IsTrue(mainA.activeInHierarchy);
            Assert.IsTrue(main.Context.IsActiveInReplay(mainA));
            Assert.AreEqual(0.1f, RenderSettings.fogDensity);
        }

        [Test]
        public void RangeReplay_MatchesTheMainReplayAtTheSameTime()
        {
            var main = Open(true);
            Seek(main, 50);

            // As the analyses replay a range: from the last frame before it, then frame by frame.
            var range = Open(false);
            var played = new List<int>();
            Run(range.PlayThrough(HeldFrames.Timestamps(_record, 35, 50), played.Add));

            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, played);
            Assert.AreEqual(50UL, range.Time);

            var mainA = Find(main, A);
            var rangeA = Find(range, A);
            Assert.AreEqual(mainA.name, rangeA.name);
            Assert.AreEqual(mainA.transform.localPosition, rangeA.transform.localPosition);
            // Recorded outside frames, merged with them.
            Assert.AreEqual(new Vector3(2, 2, 2), rangeA.transform.localScale);
            Assert.AreEqual(mainA.transform.localScale, rangeA.transform.localScale);
            Assert.AreEqual(main.Context.IsActiveInReplay(mainA), range.Context.IsActiveInReplay(rangeA));
            Assert.AreEqual(main.Context.GetRecordedUpdates(ATransform)[TransformUpdate.Descriptor],
                range.Context.GetRecordedUpdates(ATransform)[TransformUpdate.Descriptor]);
            Assert.IsNull(Find(main, B));
            Assert.IsNull(Find(range, B));
        }

        // Unity keeps render settings per scene and renders with the active scene's, which the player switches, e.g.
        // to create objects in their scene.
        [Test]
        public void RecordedRenderSettings_AreRenderedWith_WhicheverSceneIsActive()
        {
            const string scenePath = "Assets/ReplayTestsScene.unity";
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // Saved: only one untitled scene can be open.
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), scenePath);
            // Created again: closed with the scenes.
            _modules = NewModules();
            var otherScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

            try
            {
                var replay = Open(true);
                Seek(replay, 0);
                SceneManager.SetActiveScene(otherScene);
                Seek(replay, 10);

                Assert.AreEqual(AmbientLight, RenderSettings.ambientLight);
                Assert.AreEqual(0.1f, RenderSettings.fogDensity);
            }
            finally
            {
                EditorSceneManager.CloseScene(otherScene, true);
                AssetDatabase.DeleteAsset(scenePath);
            }
        }

        // As a UI item created at runtime is destroyed, its components each destroyed in any order: without errors.
        [Test]
        public void AComponentOthersRequire_IsDestroyedAfterThem_ATransformWithItsGameObject()
        {
            var item = new GameObject("Item", typeof(RectTransform));
            var image = item.AddComponent<UnityEngine.UI.Image>();
            var canvasRenderer = item.GetComponent<CanvasRenderer>();

            PlayerContext.DestroyComponent(item.transform);
            PlayerContext.DestroyComponent(canvasRenderer);

            Assert.That(item.GetComponent<RectTransform>(), Is.Not.Null);
            Assert.That(image == null && canvasRenderer == null, Is.True);
            Object.DestroyImmediate(item);
        }
    }
}
