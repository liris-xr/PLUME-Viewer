using System;
using System.Diagnostics;
using System.IO;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer;
using PLUME.Viewer.Player;
using PLUME.Viewer.Player.Module.Unity;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Frame = PLUME.Sample.Unity.Frame;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;
using static PLUME.Tests.ReplayTests;

namespace PLUME.Tests
{
    public class AudioReplayTests
    {
        private const int SourceCount = 200;

        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, GameObjectDeclaration.Descriptor,
            ComponentDeclaration.Descriptor, GameObjectUpdate.Descriptor, AudioListenerCreate.Descriptor,
            AudioListenerUpdate.Descriptor, AudioListenerGlobalUpdate.Descriptor, AudioSourceCreate.Descriptor,
            AudioSourceUpdate.Descriptor, AudioSourceEvent.Descriptor, AudioSettingsUpdate.Descriptor);

        // Game objects 1 and 2 hold a listener each (components 1001 and 1002), the others a source each.
        private const uint FirstListener = 1001;
        private const uint FirstSource = 2001;

        private string _path;
        private Record _record;
        private GameObject _modules;
        private AudioPlayerModule _audio;
        private Replay _replay;
        private AudioClip _clip;

        private static ComponentIdentifier Component(uint id) => new() { Id = id };

        [SetUp]
        public void LoadRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            using (var file = File.Create(_path))
            using (var segment = Segment(file))
            {
                for (uint go = 1; go <= 2 + SourceCount; go++)
                {
                    Write(segment, new GameObjectDeclaration
                        { Id = go, Guid = Guid.NewGuid().ToString(), TransformGuid = Guid.NewGuid().ToString() });
                    Write(segment, new ComponentDeclaration
                    {
                        Id = go <= 2 ? FirstListener + go - 1 : FirstSource + go - 3, Guid = Guid.NewGuid().ToString(),
                        GameObject = new GameObjectIdentifier { Id = go }
                    });
                }

                var keyframe = FrameOf(true, Create(1, "Listener 1"), Create(2, "Listener 2"),
                    new AudioListenerCreate { Component = Component(FirstListener) },
                    new AudioListenerCreate { Component = Component(FirstListener + 1) },
                    new AudioListenerUpdate { Component = Component(FirstListener), Enabled = true },
                    new AudioListenerUpdate { Component = Component(FirstListener + 1), Enabled = false },
                    new AudioSettingsUpdate { DopplerFactor = 0.5f, RolloffScale = 1 });
                for (uint i = 0; i < SourceCount; i++)
                {
                    keyframe.Data.Add(Any.Pack(Create(3 + i, $"Source {i}")));
                    keyframe.Data.Add(Any.Pack(
                        new AudioSourceCreate { Component = Component(FirstSource + i) }));
                    keyframe.Data.Add(Any.Pack(new AudioSourceUpdate
                    {
                        Component = Component(FirstSource + i), Enabled = true, Loop = true, Pitch = 1, Volume = 1,
                        DopplerLevel = 1, RolloffMode = Sample.Unity.AudioRolloffMode.Linear, IsPlaying = false
                    }));
                }

                Write(segment, keyframe, 0);
                // Every source starts playing a second later, half of them with a scheduled delay.
                var play = FrameOf(false,
                    new AudioListenerUpdate { Component = Component(FirstListener + 1), Enabled = true });
                for (uint i = 0; i < SourceCount; i++)
                {
                    var sourceEvent = new AudioSourceEvent { Component = Component(FirstSource + i) };
                    if (i % 2 == 0)
                        sourceEvent.Play = new AudioSourceEvent.Types.Play();
                    else
                        sourceEvent.PlayScheduled = new AudioSourceEvent.Types.PlayScheduled
                            { DspTime = 100, Delay = 0.5 };
                    play.Data.Add(Any.Pack(sourceEvent));
                }

                Write(segment, play, 1_000_000_000);
            }

            using var loader = new RecordLoader(_path, Registry);
            _record = loader.Load();
            _modules = new GameObject("Modules", typeof(GameObjectPlayerModule), typeof(TransformPlayerModule),
                typeof(AudioPlayerModule));
            _audio = _modules.GetComponent<AudioPlayerModule>();
            _replay = new Replay(_record, null, _modules.transform, true);
            _clip = AudioClip.Create("Tone", 44100 * 4, 1, 44100, false);
        }

        [TearDown]
        public void DisposeRecord()
        {
            _replay.Dispose();
            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_clip);
            _record.Dispose();
            File.Delete(_path);
        }

        private AudioSource Source(uint index)
        {
            var instanceId = _replay.Context.GetReplayInstanceId(
                _replay.Context.Ids.GetGuid(Component(FirstSource + index)));
            return instanceId.HasValue ? (AudioSource)EditorUtility.InstanceIDToObject(instanceId.Value) : null;
        }

        [Test]
        public void Listeners_AreReplayedDisabled_AndTheLastEnabledIsHeardFrom()
        {
            var camera = new GameObject("Viewport camera").transform;
            try
            {
                Seek(_replay, 0);
                var first = _audio.HeardFrom(camera);
                Assert.AreEqual("Listener 1", first.name);
                Assert.IsFalse(first.GetComponent<AudioListener>().enabled, "only the replay's own listener is heard");

                Seek(_replay, 1_000_000_000);
                Assert.AreEqual("Listener 2", _audio.HeardFrom(camera).name);

                _audio.hearFrom = HearFrom.ViewportCamera;
                Assert.AreSame(camera, _audio.HeardFrom(camera));
            }
            finally
            {
                Object.DestroyImmediate(camera.gameObject);
            }
        }

        [Test]
        public void Settings_AreAppliedWithTheRecordedDopplerFactor()
        {
            Seek(_replay, 0);
            var source = Source(0);

            Assert.AreEqual(0.5f, source.dopplerLevel);
            Assert.AreEqual(UnityEngine.AudioRolloffMode.Linear, source.rolloffMode);
            Assert.IsTrue(source.loop);
            Assert.IsFalse(source.playOnAwake);
        }

        // 200 sources playing: syncing them every frame must not allocate, nor take long.
        [Test]
        public void Sync_ManySourcesPlaying_DoesNotAllocate()
        {
            Seek(_replay, 1_000_000_000);
            for (uint i = 0; i < SourceCount; i++)
                Source(i).clip = _clip;

            const double start = 1.6;
            _audio.Sync(start);
            _audio.Sync(start + 0.01);

            const int frames = 100;
            var watch = Stopwatch.StartNew();
            Assert.That(() =>
            {
                for (var frame = 0; frame < frames; frame++)
                    _audio.Sync(start + 0.02 + frame * 0.011);
            }, Is.Not.AllocatingGCMemory());
            watch.Stop();

            TestContext.Out.WriteLine($"Sync of {SourceCount} sources: {watch.Elapsed.TotalMilliseconds / frames:F3} ms");
        }
    }
}
