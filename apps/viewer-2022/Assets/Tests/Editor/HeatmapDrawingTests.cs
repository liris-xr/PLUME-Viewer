using System;
using System.Collections.Generic;
using NUnit.Framework;
using PLUME.Viewer.Player;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // How a heatmap view draws a result on the objects of the replay a viewport shows, the replay given: a whole object
    // in the value of the nearest object up from it, a receiver's submeshes with materials of their own. The results are
    // filled and drawn without a player.
    public class HeatmapDrawingTests
    {
        private static readonly Guid Building = new("0000000000000000000000000000000b");
        private static readonly Guid Door = new("0000000000000000000000000000000d");
        private static readonly Guid Handle = new("00000000000000000000000000000001");

        private PlayerContext _replay;
        private readonly List<Object> _created = new();

        [SetUp]
        public void SetUp()
        {
            Assert.That(Viewer.Player.Player.Instance, Is.Null, "no player");
            _replay = PlayerContext.CreatePlayerContext(new Record(null), null, false);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created)
                Object.DestroyImmediate(created);
            _created.Clear();
            PlayerContext.Destroy(_replay);
        }

        // A GameObject of the replay, which knows it by this record identifier (none for Guid.Empty).
        private Transform Replayed(string name, Guid gameObject, Transform parent = null, params Type[] components)
        {
            var go = new GameObject(name, components);
            if (parent == null)
                _created.Add(go);
            go.transform.SetParent(parent);
            _replay.TryAddIdentifierCorrespondence(gameObject, go.GetInstanceID());
            return go.transform;
        }

        [Test]
        public void AnObjectDrawn_ShowsTheValueOfTheNearestObjectUpFromIt()
        {
            var building = Replayed("Building", Building);
            var door = Replayed("Door", Door, building);
            var handle = Replayed("Handle", Handle, door);
            var screw = Replayed("Screw, made by the viewer", Guid.Empty, handle);
            var floor = Replayed("Floor", Guid.NewGuid());

            var result = new SpatialValues(new ObjectSampler()) { Name = "Dwell", Unit = "s" };
            using var drawing = new HeatmapDrawing(result);
            result.Add(Building, 5);
            var version = drawing.Version;
            result.Add(Handle, 2);
            // E.g. interactions with an object the record does not identify.
            result.Add(Guid.Empty, 7);

            Assert.That(drawing.Version, Is.Not.EqualTo(version), "the draws record the values");
            Assert.That(drawing.ValueOf(_replay, building), Is.EqualTo(5));
            Assert.That(drawing.ValueOf(_replay, door), Is.EqualTo(5), "its parent's");
            Assert.That(drawing.ValueOf(_replay, handle), Is.EqualTo(2), "its own, inside its parent");
            Assert.That(drawing.ValueOf(_replay, screw), Is.EqualTo(2), "its parent's, not the unidentified one's");
            Assert.That(drawing.ValueOf(_replay, floor), Is.Zero);
            Assert.That(drawing.MaterialOf(_replay, building, 0), Is.Null, "one value for the whole object");
        }

        [Test]
        public void AReceiversSubmeshes_AreDrawnWithMaterialsOfTheValuesOfItsMesh()
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.up, Vector3.right, new(1, 1, 0) },
                triangles = new[] { 0, 1, 2, 2, 1, 3 }
            };
            _created.Add(mesh);
            _replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), mesh.GetInstanceID());
            MeshRenderer Wall(string name, Guid gameObject)
            {
                var replayed = Replayed(name, gameObject, null, typeof(MeshFilter), typeof(MeshRenderer));
                replayed.GetComponent<MeshFilter>().sharedMesh = mesh;
                return replayed.GetComponent<MeshRenderer>();
            }

            var wall = Wall("Wall", Guid.NewGuid());
            var result = new SpatialValues(new VertexSampler()) { Name = "Wear", Unit = "mm" };
            var drawing = new HeatmapDrawing(result);
            try
            {
                Assert.That(drawing.Version, Is.Zero);
                result.SetVertexValues(_replay, wall, new[] { 0, 0.5f, 2, 1 });

                var material = drawing.MaterialOf(_replay, wall, 0);
                Assert.That(drawing.Version, Is.EqualTo(1), "a mesh got values");
                Assert.That(material.IsKeywordEnabled("_VERTICES"), Is.True, "values at the vertices");
                Assert.That(drawing.MaterialOf(_replay, wall, 0), Is.SameAs(material));
                Assert.That(drawing.MaterialOf(_replay, Wall("Other wall", Guid.NewGuid()), 0), Is.Null,
                    "another object of the same mesh");
                Assert.That(drawing.ValueOf(_replay, wall), Is.Zero, "values on the mesh's surface only");
            }
            finally
            {
                drawing.Dispose();
                // The values' readable copy of the mesh is destroyed at the end of the frame, which edit mode does not
                // allow.
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                result.Dispose();
            }
        }
    }
}
