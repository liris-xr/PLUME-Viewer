using System;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // The samples of a receiver's mesh, where a heatmap keeps its values: on a grid over each triangle, as many as its
    // area in the world holds at a density, or at the mesh's vertices.
    public class SurfaceSamplerTests
    {
        // A right triangle with sides of 1 m: 0.5 m².
        private static readonly Vector3 P0 = Vector3.zero, P1 = Vector3.right, P2 = Vector3.forward;

        private Mesh _mesh;
        private SurfaceSampler _sampler;

        [SetUp]
        public void SetUp()
        {
            _mesh = new Mesh { vertices = new[] { P0, P1, P2 }, triangles = new[] { 0, 1, 2 } };
        }

        [TearDown]
        public void TearDown()
        {
            // The sampler's readable copy of the mesh is destroyed at the end of the frame, which edit mode does not
            // allow.
            if (_sampler != null)
            {
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                _sampler.Dispose();
            }

            Object.DestroyImmediate(_mesh);
        }

        [Test]
        public void ATriangleGrid_HasTheSamplesOfItsArea_OnALattice()
        {
            // 10 samples/m² over 0.5 m²: resolution 2, so (2 + 1)(2 + 2) / 2 = 6 samples, row by row from the second
            // corner.
            _sampler = TriangleGridSampler.Sample(_mesh, 10, Vector3.one);

            Assert.That(_sampler.SampleCount, Is.EqualTo(6));
            Assert.That(_sampler.ReadPositions(), Is.EqualTo(new[]
                { P1, (P1 + P2) / 2, (P0 + P1) / 2, P2, (P0 + P2) / 2, P0 }));
        }

        [Test]
        public void ATriangleGrid_ScaledInTheWorld_HasTheSamplesOfItsWorldArea()
        {
            // 2 m² at 10 samples/m²: about resolution 4.8, the nearest power of two 4, so (4 + 1)(4 + 2) / 2 = 15
            // samples.
            _sampler = TriangleGridSampler.Sample(_mesh, 10, Vector3.one * 2);

            Assert.That(_sampler.SampleCount, Is.EqualTo(15));
        }

        [Test]
        public void ATriangleGridOfMoreSamplesThanABufferHolds_CannotBeSampled()
        {
            // The readable copy of the mesh, destroyed once sampling fails: see TearDown.
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);

            var e =Assert.Throws<MeshSamplingException>(() => TriangleGridSampler.Sample(_mesh, 1e10f, Vector3.one));

            StringAssert.Contains("A GPU buffer holds at most", e.Message);
        }

        [Test]
        public void Vertices_AreOneSampleEach()
        {
            _sampler = VertexSampler.Of(_mesh);

            Assert.That(_sampler.SampleCount, Is.EqualTo(3));
            Assert.That(_sampler.ReadPositions(), Is.EqualTo(new[] { P0, P1, P2 }));
        }

        // As a record's asset bundle loads meshes: the projection reads its vertices, and it is drawn as before.
        [Test]
        public void AMeshThatIsNotReadable_KeepsItsVertices_ReadByTheProjection()
        {
            _mesh.UploadMeshData(true);
            var receiver = new GameObject("Receiver", typeof(MeshFilter), typeof(MeshRenderer));
            receiver.GetComponent<MeshFilter>().sharedMesh = _mesh;
            using var copies = new RendererGeometry.Copies();

            using (var geometry = RendererGeometry.Of(receiver.GetComponent<MeshRenderer>(), copies))
                Assert.That(Positions(geometry.Vertices, geometry.PositionOffset), Is.EqualTo(new[] { P0, P1, P2 }));

            Object.DestroyImmediate(receiver);
            using var drawn = _mesh.GetVertexBuffer(0);
            Assert.That(Positions(drawn, 0), Is.EqualTo(new[] { P0, P1, P2 }), "the mesh as drawn");
        }

        // As the surface locator reads them, of a mesh drawn as before.
        [Test]
        public void TheIndicesOfAMeshThatIsNotReadable_AreKept_ReadByTheLocator()
        {
            _mesh.UploadMeshData(true);

            using (var indices = SurfaceLocator.RawIndices(_mesh))
                Assert.That(Indices(indices).Take(3), Is.EqualTo(new ushort[] { 0, 1, 2 }));

            using var drawn = _mesh.GetIndexBuffer();
            Assert.That(Indices(drawn).Take(3), Is.EqualTo(new ushort[] { 0, 1, 2 }), "the mesh as drawn");
        }

        // 16-bit, as a mesh of a few vertices holds them.
        private static ushort[] Indices(GraphicsBuffer indices)
        {
            var data = new byte[indices.count * indices.stride];
            indices.GetData(data);
            return Enumerable.Range(0, data.Length / 2).Select(i => BitConverter.ToUInt16(data, i * 2)).ToArray();
        }

        private static Vector3[] Positions(GraphicsBuffer vertices, int offset)
        {
            var data = new byte[vertices.count * vertices.stride];
            vertices.GetData(data);
            return Enumerable.Range(0, vertices.count).Select(i => i * vertices.stride + offset)
                .Select(at => new Vector3(BitConverter.ToSingle(data, at), BitConverter.ToSingle(data, at + 4),
                    BitConverter.ToSingle(data, at + 8))).ToArray();
        }
    }
}
