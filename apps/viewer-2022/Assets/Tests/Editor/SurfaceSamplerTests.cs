using NUnit.Framework;
using PLUME.Viewer.Analysis;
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
            // 2 m² at 10 samples/m²: resolution 5, so (5 + 1)(5 + 2) / 2 = 21 samples.
            _sampler = TriangleGridSampler.Sample(_mesh, 10, Vector3.one * 2);

            Assert.That(_sampler.SampleCount, Is.EqualTo(21));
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
    }
}
