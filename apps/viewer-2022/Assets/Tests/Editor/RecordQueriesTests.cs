using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf.Reflection;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.LSL;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XRITK;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // The questions the analyses ask a record, answered as they ask them.
    public class RecordQueriesTests
    {
        private static readonly TypeRegistry Registry = TypeRegistry.FromMessages(PLUME.Sample.Unity.Frame.Descriptor,
            RecordMetadata.Descriptor, GraphicsSettings.Descriptor, GameObjectDeclaration.Descriptor,
            ComponentDeclaration.Descriptor, GameObjectUpdate.Descriptor, TransformUpdate.Descriptor,
            XRITKInteraction.Descriptor, StreamOpen.Descriptor, StreamSample.Descriptor);

        internal static readonly Guid Parent = Guid.NewGuid();
        internal static readonly Guid Child = Guid.NewGuid();
        internal static readonly Guid Late = Guid.NewGuid();

        // As analyses' parameters reference them.
        internal static readonly RecordedObject<GameObject> ParentObject = new(Parent);
        internal static readonly RecordedObject<GameObject> ChildObject = new(Child);
        internal static readonly RecordedObject<GameObject> LateObject = new(Late);

        private string _path;
        private Record _record;
        private GameObject _modules;
        private readonly List<RecordQueries> _queries = new();

        private static string Header(string name, string format, int channels) =>
            $"<info><name>{name}</name><channel_format>{format}</channel_format>" +
            $"<channel_count>{channels}</channel_count><nominal_srate>99.5</nominal_srate></info>";

        // A parent scaled by 2 at the origin with a child moving 1 along x every frame, an object created at 20, an
        // interaction, and LSL streams, written to a file and loaded.
        internal static Record WriteRecord(string path)
        {
            using (var file = File.Create(path))
            using (var segment = ReplayTests.Segment(file))
            {
                var guids = new[] { Parent, Child, Late };
                for (uint id = 1; id <= guids.Length; id++)
                {
                    var transform = Guid.NewGuid();
                    ReplayTests.Write(segment, new GameObjectDeclaration
                        { Id = id, Guid = guids[id - 1].ToString(), TransformGuid = transform.ToString() });
                    ReplayTests.Write(segment, new ComponentDeclaration
                        { Id = id, Guid = transform.ToString(), GameObject = new GameObjectIdentifier { Id = id } });
                }

                ReplayTests.Write(segment, new StreamOpen { StreamId = "ecg", XmlHeader = Header("ECG", "float32", 2) },
                    0);
                ReplayTests.Write(segment, new StreamOpen { StreamId = "log", XmlHeader = Header("Log", "string", 1) },
                    0);
                ReplayTests.Write(segment, ReplayTests.FrameOf(true, ReplayTests.Create(1, "Parent"),
                    new TransformUpdate
                    {
                        Component = new ComponentIdentifier { Id = 1 },
                        LocalScale = new PLUME.Sample.Common.Vector3 { X = 2, Y = 2, Z = 2 }
                    },
                    ReplayTests.Create(2, "Child"),
                    new TransformUpdate
                    {
                        Component = new ComponentIdentifier { Id = 2 },
                        ParentTransform = new ComponentIdentifier { Id = 1 }
                    },
                    ReplayTests.Move(2, 1)), 0);
                ReplayTests.Write(segment, new StreamSample
                    { StreamId = "ecg", FloatValues = new StreamSample.Types.RepeatedFloat { Value = { 1, 2 } } }, 5);
                ReplayTests.Write(segment, ReplayTests.FrameOf(false, ReplayTests.Move(2, 2)), 10);
                // Without the second channel's value.
                ReplayTests.Write(segment, new StreamSample
                    { StreamId = "ecg", FloatValues = new StreamSample.Types.RepeatedFloat { Value = { 3 } } }, 15);
                ReplayTests.Write(segment, ReplayTests.FrameOf(false, ReplayTests.Move(2, 3),
                    ReplayTests.Create(3, "Late"), new XRITKInteraction
                    {
                        Interactor = new ComponentIdentifier { Id = 1 },
                        Interactable = new ComponentIdentifier { Id = 2 },
                        Type = XRITKInteractionType.SelectEnter
                    }), 20);
                // The recorder reconnected to the stream.
                ReplayTests.Write(segment, new StreamOpen { StreamId = "ecg", XmlHeader = Header("ECG", "float32", 2) },
                    25);
                ReplayTests.Write(segment, ReplayTests.FrameOf(false, ReplayTests.Move(2, 4)), 30);
            }

            using var loader = new RecordLoader(path, Registry);
            return loader.Load();
        }

        // The player modules the replays of the frames held play with copies of.
        internal static GameObject Modules() =>
            new("Modules", typeof(GameObjectPlayerModule), typeof(TransformPlayerModule));

        [SetUp]
        public void LoadRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = WriteRecord(_path);
            _modules = Modules();
        }

        [TearDown]
        public void DisposeRecord()
        {
            foreach (var queries in _queries)
                queries.Dispose();
            _queries.Clear();
            Object.DestroyImmediate(_modules);
            _record.Dispose();
            File.Delete(_path);
        }

        private RecordQueries Queries(ulong start, ulong end)
        {
            var queries = new RecordQueries(_record, null, _modules.transform, TimeRange.FromNanoseconds(start, end));
            _queries.Add(queries);
            return queries;
        }

        // Runs a generation asking these queries to its end, going on at each frame as the viewer does, once the
        // frames are decoded by another thread. The continuations its awaits post to Unity's synchronization context,
        // e.g. after a frame that took longer than its time slice, run there too, as the editor's loop would run them.
        internal static void Run(RecordQueries queries, Task generating)
        {
            var context = SynchronizationContext.Current;
            var runPosted = context?.GetType().GetMethod("Exec", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var watch = Stopwatch.StartNew();
            while (!generating.IsCompleted)
            {
                Assert.Less(watch.ElapsedMilliseconds, 5000);
                Thread.Sleep(1);
                queries.Resume();
                runPosted?.Invoke(context, null);
            }

            generating.GetAwaiter().GetResult();
        }

        // The result an analysis generates with these parameters over [start, end] of the record, as the viewer runs
        // it, without its panel: a failed generation throws its error.
        internal static TResult Generate<TParameters, TResult>(Analysis<TParameters, TResult> analysis,
            TParameters parameters, Record record, GameObject modules, ulong start, ulong end)
            where TParameters : AnalysisParameters, new() where TResult : AnalysisModuleResult
        {
            var range = TimeRange.FromNanoseconds(start, end);
            foreach (var parameter in AnalysisParameter.Of(typeof(TParameters))
                         .Where(parameter => parameter.Type == typeof(TimeRange)))
                parameter.Field.SetValue(parameters, range);

            using var queries = new RecordQueries(record, null, modules.transform, range);
            TResult result = null;
            void Keep(TResult generated) => result = generated;
            analysis.Generated += Keep;
            try
            {
                Run(queries, analysis.Run(parameters, queries));
            }
            finally
            {
                analysis.Generated -= Keep;
            }

            if (analysis.Status != AnalysisStatus.Done)
                throw new AssertionException($"The generation ended {analysis.Status}: {analysis.Error}");
            return result;
        }

        [Test]
        public void ARangeStartingBetweenFrames_HoldsTheStateAtItsStart_ForItsWholeLength()
        {
            var held = new List<(double Time, double Duration, Vector3 Position)>();

            var queries = Queries(15, 35);
            Run(queries, queries.HeldFrames(
                frame => held.Add((frame.Time, frame.Duration, frame.PoseOf(ChildObject).Value.Position))));

            // The frame at 10 holds [15, 20), the child then at 2 in its parent scaled by 2.
            Assert.That(held.Select(frame => (TimeRange.ToNanoseconds(frame.Time),
                TimeRange.ToNanoseconds(frame.Duration), frame.Position)), Is.EqualTo(new[]
            {
                (10UL, 5UL, new Vector3(4, 0, 0)), (20UL, 10UL, new Vector3(6, 0, 0)), (30UL, 5UL, new Vector3(8, 0, 0))
            }));
            Assert.That(held.Sum(frame => frame.Duration), Is.EqualTo(TimeRange.ToSeconds(35 - 15)).Within(1e-15));
        }

        [Test]
        public void APose_HasTheLocalToWorldMatrix_ItsParentsScaleIncluded()
        {
            var poses = new List<ObjectPose>();

            var queries = Queries(0, 5);
            Run(queries, queries.HeldFrames(frame => poses.Add(frame.PoseOf(ChildObject).Value)));

            var pose = poses.Single();
            Assert.That(pose.Position, Is.EqualTo(new Vector3(2, 0, 0)));
            Assert.That(pose.LocalToWorld.lossyScale, Is.EqualTo(new Vector3(2, 2, 2)));
            Assert.That(pose.LocalToWorld.MultiplyPoint3x4(Vector3.right), Is.EqualTo(new Vector3(4, 0, 0)));
        }

        [Test]
        public void AnObjectMissingFromEveryFrameHeld_IsWarnedOfOnce()
        {
            var warnings = 0;
            void Count(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Warning && message.Contains(Late.ToString()))
                    warnings++;
            }

            var queries = Queries(0, 15);
            Application.logMessageReceived += Count;
            try
            {
                // Held at 0 and 10, before it is created.
                Run(queries, queries.HeldFrames(frame =>
                {
                    Assert.IsNull(frame.ObjectOf(Late));
                    Assert.IsNull(frame.PoseOf(LateObject));
                    Assert.IsNotNull(frame.ObjectOf(Parent));
                }));

                Assert.That(queries.Missing("object", LateObject), Is.EqualTo(
                    $"The object isn't in the scene {RecordQueries.Between(TimeRange.FromNanoseconds(0, 15))}. Choose another object or " +
                    "widen the time range."));
                Assert.That(warnings, Is.EqualTo(1));
                Assert.That(queries.Missing("object", ParentObject), Is.Null);
                Assert.That(queries.Missing("receiver", ParentObject, LateObject),
                    Is.EqualTo($"1 of 2 receivers aren't in the scene {RecordQueries.Between(TimeRange.FromNanoseconds(0, 15))}."));
            }
            finally
            {
                Application.logMessageReceived -= Count;
            }
        }

        [Test]
        public void AnObjectInSomeFrameHeld_IsNotMissing()
        {
            var queries = Queries(15, 35);
            Run(queries, queries.HeldFrames(frame => frame.ObjectOf(Late)));

            Assert.That(queries.Missing("object", LateObject), Is.Null);
        }

        [Test]
        public void AnObjectHidden_IsHiddenWithItsChildren_InItsFrameOnly()
        {
            var hidden = new List<(bool Parent, bool Child)>();

            // Held at 0 and 10, hidden at 0: still found there.
            var queries = Queries(0, 15);
            Run(queries, queries.HeldFrames(frame =>
            {
                if (hidden.Count == 0)
                    frame.Hide(ParentObject);
                hidden.Add((frame.IsHidden(frame.ObjectOf(Parent).transform),
                    frame.IsHidden(frame.ObjectOf(Child).transform)));
            }));

            Assert.That(hidden, Is.EqualTo(new[] { (true, true), (false, false) }));
        }

        [Test]
        public void Interactions_AreByTheirGameObjects()
        {
            Assert.That(_record.Interactions(TimeRange.FromNanoseconds(0, 30)).Select(interaction => (interaction.Time, interaction.Type,
                    interaction.Interactor.Guid, interaction.Interactable.Guid)),
                Is.EqualTo(new[] { (TimeRange.ToSeconds(20), XRITKInteractionType.SelectEnter, Parent, Child) }));
            Assert.That(_record.Interactions(TimeRange.FromNanoseconds(0, 15)), Is.Empty);
        }

        [Test]
        public void LslChannels_AreTheNumericStreamsChannels_WithTheirSamples()
        {
            var channels = Queries(0, 0).LslChannels();

            // Once for the stream opened again, without the string stream.
            Assert.That(channels.Select(channel => (channel.StreamName, channel.NominalSamplingRate, channel.Index)),
                Is.EqualTo(new[] { ("ECG", 99.5f, 0), ("ECG", 99.5f, 1) }));
            Assert.That(channels[0].Times, Is.EqualTo(new double[] { 5, 15 }));
            Assert.That(channels[0].Values, Is.EqualTo(new float[] { 1, 3 }));
            Assert.That(channels[1].Times, Is.EqualTo(new double[] { 5 }));
            Assert.That(channels[1].Values, Is.EqualTo(new float[] { 2 }));
        }

        [Test]
        public void LslChannels_ReadTheSamplingRate_WhateverTheCulture()
        {
            var culture = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            try
            {
                Assert.That(Queries(0, 0).LslChannels()[0].NominalSamplingRate, Is.EqualTo(99.5f));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }
    }
}
