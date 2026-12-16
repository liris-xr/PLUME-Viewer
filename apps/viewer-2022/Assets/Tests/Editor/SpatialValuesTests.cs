using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Player;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Values per object, as an analysis adds them by the record identifiers of the GameObjects: their reductions, the
    // range viewports color the objects over, and the table of its card. Values over a mesh, as an analysis sets them
    // per vertex from the CPU: found again by the renderer, read back from the GPU, and exported as a point cloud.
    public class SpatialValuesTests
    {
        private static readonly Guid Building = new("0000000000000000000000000000000b");
        private static readonly Guid Door = new("0000000000000000000000000000000d");
        private static readonly Guid Handle = new("00000000000000000000000000000001");

        private static readonly Vector3[] Vertices =
            { Vector3.zero, Vector3.up, Vector3.right, new(1, 1, 0) };

        private static readonly float[] Values = { 0, 0.5f, 2, 1 };

        private PlayerContext _replay;
        private Mesh _mesh;
        private MeshRenderer _wall;
        private SpatialValues _result;
        private string _folder;
        private readonly List<GameObject> _replayed = new();

        [SetUp]
        public void SetUp()
        {
            _replay = PlayerContext.CreatePlayerContext(new Record(null), null, false);
            _mesh = new Mesh { vertices = Vertices, triangles = new[] { 0, 1, 2, 2, 1, 3 } };
            _wall = Replayed("Wall", Guid.NewGuid());
            _replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), _mesh.GetInstanceID());
            _result = new SpatialValues(new VertexSampler()) { Name = "Wear", Unit = "mm" };
            _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(_folder);

            _result.SetVertexValues(_replay, _wall, Values);
        }

        [TearDown]
        public void TearDown()
        {
            // The values' readable copy of the mesh is destroyed at the end of the frame, which edit mode does not
            // allow.
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            _result.Dispose();
            foreach (var go in _replayed)
                Object.DestroyImmediate(go);
            _replayed.Clear();
            Object.DestroyImmediate(_mesh);
            PlayerContext.Destroy(_replay);
            Directory.Delete(_folder, true);
        }

        // A renderer of the mesh, whose GameObject the replay knows by this record identifier (none for Guid.Empty).
        private MeshRenderer Replayed(string name, Guid gameObject)
        {
            var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            _replayed.Add(go);
            go.GetComponent<MeshFilter>().sharedMesh = _mesh;
            _replay.TryAddIdentifierCorrespondence(gameObject, go.GetInstanceID());
            return go.GetComponent<MeshRenderer>();
        }

        [Test]
        public void TheInteractionHeatmap_IsReadAsItCompletes_ItsPercentilesOfTheValuesOtherThanZero()
        {
            var values = new SpatialValues(new ObjectSampler());
            values.Add(Building, 1);
            values.Add(Door, 4);
            values.Add(Handle, 0);
            values.Add(Building, 1);
            // Named and given its unit from the result's field.
            new InteractionHeatmapAnalysisResult(values).Complete(default, new InteractionAnalysisModuleParameters());

            CollectionAssert.AreEqual(new[] { 0f, 2f, 4f }, values.SortedValues);
            Assert.That(values.Max(), Is.EqualTo(4));
            Assert.That(values.Unit, Is.EqualTo("interactions"));
            Assert.That(values.Total, Is.EqualTo(("all interactions", 6f)));
            Assert.That(HeatmapMapping.Percentiles(values.SortedValues, 0, 100), Is.EqualTo(new Vector2(2, 4)));
        }

        [Test]
        public void SignedValuesPerObject_AreReduced_ThoseWithoutANumberLeftOut()
        {
            var values = new SpatialValues(new ObjectSampler());
            Assert.That((values.Max(), values.Sum(), values.Mean(), values.IsEmpty), Is.EqualTo((0f, 0f, 0f, true)));

            values.Add(Building, -2);
            values.Add(Door, 4);
            values.Add(Handle, 1.5);
            values.Add(Handle, -0.5);
            values.Add(Guid.NewGuid(), float.NaN);

            Assert.That(values.IsEmpty, Is.False);
            Assert.That((values.Max(), values.Sum(), values.Mean()), Is.EqualTo((4f, 3f, 1f)));
            Assert.That((values.Percentile(0), values.Percentile(50), values.Percentile(100)),
                Is.EqualTo((-2f, 1f, 4f)));
            Assert.That((values.CountAbove(-3), values.CountAbove(1), values.CountAbove(4)), Is.EqualTo((3, 1, 0)));
            Assert.That(HeatmapMapping.Percentiles(values.SortedValues, 0, 100), Is.EqualTo(new Vector2(-2, 4)));

            values.Apply(value => -value);
            Assert.That((values.ValueOf(Door), values.Max()), Is.EqualTo((-4f, 2f)));
        }

        [Test]
        public void TheTableListsTheValuesPerObjectHighestFirst_NoneOverMeshes()
        {
            var result = new SpatialValues(new ObjectSampler()) { Name = "Dwell", Unit = "s" };
            Assert.That(result.TableOf(_ => "").ToCsv(), Is.EqualTo("Object,ID,Dwell (s)\r\n"), "an empty one");
            result.Add(Door, 1.5f);
            result.Add(Building, 3);

            // Named as the card names them.
            Assert.That(result.TableOf(id => id == Door ? "Door" : "Building").ToCsv(), Is.EqualTo(
                "Object,ID,Dwell (s)\r\n" +
                $"Building,{Building:N},3\r\n" +
                $"Door,{Door:N},1.5\r\n"));
            Assert.That(_result.TableOf(_ => ""), Is.Null);
        }

        [Test]
        public void ValuesAreAddedPerObject_OrOverMeshes_NotBoth()
        {
            var perObject = new SpatialValues(new ObjectSampler());

            Assert.Throws<InvalidOperationException>(() => _result.Add(Door, 1));
            Assert.Throws<InvalidOperationException>(() => perObject.SetVertexValues(_replay, _wall, Values));
            Assert.That(perObject.Store.ValuesOf(_replay, _wall), Is.Null, "looked up only");
            Assert.Throws<ArgumentException>(() => perObject.Add(_result), "values of another kind");
        }

        [Test]
        public void ValuesSetPerVertex_AreThoseOfTheRendererOnly()
        {
            Assert.That(_result.Store.ValuesOf(_replay, _wall)?.Sampler.SampleCount, Is.EqualTo(Vertices.Length));
            Assert.That(_result.Store.ValuesOf(_replay, Replayed("Other wall", Guid.NewGuid())), Is.Null,
                "another object of the same mesh");
            Assert.That(_result.Store.ValuesOf(_replay, Replayed("Made by the viewer", Guid.Empty)), Is.Null);
            Assert.Throws<ArgumentException>(() => _result.SetVertexValues(_replay, _wall, new[] { 1f }));
        }

        [Test]
        public void TheValuesAreReadBack_AFewFramesLateForAView_AtOnceForAReduction()
        {
            Assert.That(_result.SortedValues, Is.Null, "until read");

            AsyncGPUReadback.WaitAllRequests();

            CollectionAssert.AreEqual(new[] { 0f, 0.5f, 1, 2 }, _result.SortedValues);
            Assert.That(HeatmapMapping.Percentiles(_result.SortedValues, 0, 100), Is.EqualTo(new Vector2(0.5f, 2)),
                "of the values other than 0");
            _result.SetVertexValues(_replay, _wall, new[] { -1f, 0, 0, 0 });
            Assert.That((_result.Max(), _result.Sum(), _result.CountAbove(-1)), Is.EqualTo((0f, -1f, 3)));
            Assert.That(_result.IsEmpty, Is.False, "negative values are values");
            Assert.That((_result.Unit, _result.Total), Is.EqualTo(("mm", ((string)null, 0f))), "no sum over meshes");
        }

        [Test]
        public void ValuesExportAsAPointCloud_OneFilePerMesh()
        {
            var result = new Worn(_result);
            Assert.That(ResultExport.Write(result, _folder, "Wear 1", _ => ""), Is.EqualTo(1));
            Assert.That(ResultExport.Existing(result, _folder, "Wear 1", _ => ""), Is.EqualTo(1));

            var file = Directory.GetFiles(_folder).Single();
            StringAssert.StartsWith("Wear_1_Wear_Wall_", Path.GetFileName(file));
            var lines = File.ReadAllLines(file);
            Assert.That(lines, Does.Contain("element vertex 4"));
            var points = lines.SkipWhile(line => line != "end_header").Skip(1)
                .Select(line => line.Split(' ').Select(n => float.Parse(n, CultureInfo.InvariantCulture)).ToArray())
                .ToList();
            Assert.That(points.Select(p => new Vector3(p[0], p[1], p[2])), Is.EqualTo(Vertices));
            Assert.That(points.Select(p => p[3]), Is.EqualTo(Values));
        }

        // The result holding the values, as its analysis returns it.
        private sealed class Worn : AnalysisResult
        {
            public readonly SpatialValues Wear;

            public Worn(SpatialValues wear) => Wear = wear;
        }
    }
}
