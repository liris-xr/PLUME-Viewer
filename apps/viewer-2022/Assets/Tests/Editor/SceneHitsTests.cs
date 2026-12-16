using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Player;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Gives objects a plane facing up, as the mesh player modules give a recorded mesh: its renderer is one of the
    // replay's components, by the identifier the record declares for it.
    internal sealed class RecordedPlanesPlayerModule : PlayerModule
    {
        public Mesh plane;
        public uint[] renderers;
        public PipelineSmokeTests.Hiding hiding;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            foreach (var id in renderers)
            {
                var r = ctx.GetOrCreateComponentByIdentifier<MeshRenderer>(new ComponentIdentifier { Id = id });
                if (r.TryGetComponent<MeshFilter>(out _))
                    continue;

                r.gameObject.AddComponent<MeshFilter>().sharedMesh = plane;
                PipelineSmokeTests.Hide(r, hiding);
            }
        }
    }

    // What a point of view, e.g. the gaze, hits, read back from the GPU, on RecordQueriesTests' record: its parent, at
    // the origin and scaled by 2, and its child, moving 1 along x in the parent every frame, each get a plane of 1 m by
    // 1 m facing up.
    public class SceneHitsTests
    {
        private const string GazePosition = "Gaze position";
        private const string GazeRotation = "Gaze rotation";

        private static readonly Quaternion Down = Quaternion.Euler(90, 0, 0);
        private static readonly Matrix4x4 Lens = GazeOverTime.Lens(2.5f);

        private string _path;
        private Record _record;
        private GameObject _modules;
        private Mesh _plane;
        private SceneHits _hits;
        private readonly List<RecordQueries> _queries = new();

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            // The renderers of the parent and of the child.
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 10, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 11, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 2 } });

            _modules = RecordQueriesTests.Modules();
            _plane = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f),
                    new Vector3(0.5f, 0, -0.5f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            var planes = _modules.AddComponent<RecordedPlanesPlayerModule>();
            planes.plane = _plane;
            planes.renderers = new uint[] { 10, 11 };
            _hits = new SceneHits(GazeOverTime.Resolution);
        }

        [TearDown]
        public void TearDown()
        {
            // Its texture and material are destroyed at the end of the frame, which edit mode does not allow.
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            _hits.Dispose();

            foreach (var queries in _queries)
                queries.Dispose();
            _queries.Clear();
            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_plane);
            _record.Dispose();
            File.Delete(_path);
        }

        private RecordQueries Queries(ulong start, ulong end)
        {
            var queries = new RecordQueries(_record, null, _modules.transform, TimeRange.FromNanoseconds(start, end));
            _queries.Add(queries);
            return queries;
        }

        // Looking from there, in the world, from that time on.
        private void Gaze(ulong time, Vector3 position, Quaternion rotation)
        {
            _record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
            {
                Name = GazePosition, Phase = InputActionPhase.Performed,
                Vector3 = new PLUME.Sample.Common.Vector3 { X = position.x, Y = position.y, Z = position.z }
            }));
            _record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
            {
                Name = GazeRotation, Phase = InputActionPhase.Performed,
                Quaternion = new PLUME.Sample.Common.Quaternion
                    { X = rotation.x, Y = rotation.y, Z = rotation.z, W = rotation.w }
            }));
        }

        [Test]
        public void TheGaze_HitsTheObjectAtItsCentre_OrNothing()
        {
            var hits = new List<SceneHit?>();

            // At the frame at 0, 1 m above the parent's plane.
            var queries = Queries(0, 5);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                _hits.Draw(frame.Context, null, new Pose(Vector3.up, Down), Lens, hits.Add);
                _hits.Draw(frame.Context, null, new Pose(Vector3.up, Quaternion.Euler(-90, 0, 0)), Lens, hits.Add);
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(hits.Count, Is.EqualTo(2));
            var down = hits[0].Value;
            Assert.That(down.Object.Guid, Is.EqualTo(RecordQueriesTests.Parent));
            Assert.That(down.Renderer.name, Is.EqualTo("Parent"));
            Assert.That(down.Distance, Is.EqualTo(1).Within(1e-3));
            Assert.That(Vector3.Distance(down.Point, Vector3.zero), Is.LessThan(1e-3));
            Assert.That(Vector3.Distance(down.Normal, Vector3.up), Is.LessThan(1e-3));
            Assert.That(hits[1], Is.Null);
        }

        [Test]
        public void TheTimeTheGazeHitsEachObject_IsTheTimeItsFramesAreHeld()
        {
            // Down on the parent's plane from 5, on the child's from 25, where the frame at 30 has the child, 8 along
            // x; the child, without a camera, as the XR camera, which then draws every renderer.
            Gaze(5, Vector3.up, Down);
            Gaze(25, new Vector3(8, 1, 0), Down);
            var gaze = new GazeOverTime(_record, RecordQueriesTests.Child, GazePosition, GazeRotation,
                EyeGazeCoordinateSystem.World);
            var result = new SpatialValues("Gaze duration", "s", "all gaze on objects");

            // Each frame its analysis replays, the hits read back once they are all drawn.
            var queries = Queries(10, 35);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
                gaze.AddTimeToObjectHit(_hits, frame, Lens, result)));
            AsyncGPUReadback.WaitAllRequests();

            // The frames at 10 and 20 hold 20 ns on the parent; the one at 30, 5 ns on the child.
            var values = result.TableOf(_ => "").Rows
                .Select(row => (Id: (string)row[1], Seconds: (float)row[2])).ToList();
            Assert.That(values.Select(value => value.Id),
                Is.EqualTo(new[] { RecordQueriesTests.Parent.ToString("N"), RecordQueriesTests.Child.ToString("N") }));
            Assert.That(values[0].Seconds, Is.EqualTo(20e-9f).Within(0.1).Percent);
            Assert.That(values[1].Seconds, Is.EqualTo(5e-9f).Within(0.1).Percent);
        }

        [Test]
        public void TheGaze_SeesThroughAnObjectHiddenInTheFrame()
        {
            // Down on the parent's plane, with nothing under it.
            Gaze(5, Vector3.up, Down);
            var gaze = new GazeOverTime(_record, RecordQueriesTests.Child, GazePosition, GazeRotation,
                EyeGazeCoordinateSystem.World);
            var result = new SpatialValues("Gaze duration", "s", "all gaze on objects");

            var queries = Queries(10, 15);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                frame.Hide(RecordQueriesTests.ParentObject);
                gaze.AddTimeToObjectHit(_hits, frame, Lens, result);
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(result.IsEmpty, Is.True);
        }

        [Test]
        public void TheVisualizersStatus_NamesTheObjectTheGazeHits()
        {
            var table = new SceneHit(RecordQueriesTests.ParentObject, null, Vector3.zero, Vector3.up, 1.5f);
            string NameOf(Guid gameObject) => gameObject == RecordQueriesTests.Parent ? "Table" : "?";

            Assert.That(EyeGazeVisualizer.StatusOf(table, NameOf), Is.EqualTo("Looking at: Table"));
            Assert.That(EyeGazeVisualizer.StatusOf(null, NameOf),
                Is.EqualTo("The gaze hits no surface within 1000 m."));
        }
    }
}
