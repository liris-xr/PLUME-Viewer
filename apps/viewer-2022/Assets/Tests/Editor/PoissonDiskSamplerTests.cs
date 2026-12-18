using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Blue noise over a receiver's mesh: samples no closer than the spacing, about as many as the area holds, the same
    // every time, kept as a triangle and barycentric weights.
    public class PoissonDiskSamplerTests
    {
        private const float Spacing = 0.05f;

        private Mesh _mesh;
        private SurfaceSampler _sampler;

        [SetUp]
        public void SetUp()
        {
            // A 1 m square in two triangles.
            _mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 0, 1), Vector3.forward },
                triangles = new[] { 0, 2, 1, 0, 3, 2 }
            };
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
        public void OnAPlane_NoTwoSamplesAreCloserThanTheSpacing()
        {
            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);

            Assert.That(ClosestPair(_sampler.ReadPositions()), Is.GreaterThanOrEqualTo(Spacing * 0.999f));
        }

        [Test]
        public void OnACube_NoTwoSamplesAreCloserThanTheSpacing_AcrossItsEdges()
        {
            var cube = Cube();
            var points = PoissonDiskSampler.Distribute(cube.Vertices, cube.Triangles, Spacing);
            var positions = points.Select(point => PoissonDiskSampler.PositionOf(point, cube.Vertices, cube.Triangles));

            Assert.That(ClosestPair(positions.ToArray()), Is.GreaterThanOrEqualTo(Spacing * 0.999f));
        }

        // A maximal Poisson disk set covers about 0.7 / r² samples per square metre (random sequential adsorption
        // jams at 0.547 of the plane covered by disks of radius r / 2).
        [TestCase(1f)]
        [TestCase(2f)]
        public void TheSamples_AreAboutAsManyAsTheWorldAreaHolds(float scale)
        {
            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one * scale);

            var area = scale * scale;
            Assert.That(_sampler.SampleCount, Is.InRange(0.55f * area / (Spacing * Spacing),
                0.75f * area / (Spacing * Spacing)));
        }

        [Test]
        public void TheSameMesh_GetsTheSameSamples()
        {
            var sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);
            var points = sampler.Points.ToArray();
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            sampler.Dispose();

            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);

            Assert.That(((PoissonDiskSampler)_sampler).Points, Is.EqualTo(points));
        }

        [Test]
        public void EverySample_IsATriangleAndBarycentricWeightsInIt()
        {
            var sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);
            _sampler = sampler;

            Assert.That(sampler.Points.Count, Is.EqualTo(sampler.SampleCount));
            foreach (var point in sampler.Points)
            {
                Assert.That(point.Triangle, Is.LessThan(2));
                Assert.That(point.Weights.x, Is.InRange(0, 1));
                Assert.That(point.Weights.y, Is.InRange(0, 1));
                Assert.That(point.Weights.x + point.Weights.y, Is.LessThanOrEqualTo(1 + 1e-6f));
            }
        }

        // As a record's asset bundle loads meshes: sampled through a readable copy, drawn as before.
        [Test]
        public void AMeshThatIsNotReadable_IsSampled_AndKeepsItsVertices()
        {
            _mesh.UploadMeshData(true);

            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);

            Assert.That(_sampler.SampleCount, Is.GreaterThan(0));
            Assert.That(ClosestPair(_sampler.ReadPositions()), Is.GreaterThanOrEqualTo(Spacing * 0.999f));
            using var drawn = _mesh.GetVertexBuffer(0);
            var data = new float[drawn.count * drawn.stride / 4];
            drawn.GetData(data);
            Assert.That(new Vector3(data[2 * drawn.stride / 4], data[2 * drawn.stride / 4 + 1],
                data[2 * drawn.stride / 4 + 2]), Is.EqualTo(new Vector3(1, 0, 1)), "the mesh as drawn");
        }

        // A large receiver, 500k triangles over ~100 m², at the default spacing: about 0.15 s on a 24-thread desktop.
        [Test]
        public void ALargeMesh_IsSampledAtTheDefaultSpacing_InWellUnderTwoSeconds()
        {
            const int side = 500;
            var vertices = new Vector3[(side + 1) * (side + 1)];
            for (var i = 0; i <= side; i++)
            for (var j = 0; j <= side; j++)
                vertices[i * (side + 1) + j] = new Vector3(i / 50f, Mathf.Sin(i * 0.05f) * 0.3f, j / 50f);
            var triangles = new int[side * side * 6];
            for (int i = 0, t = 0; i < side; i++)
            for (var j = 0; j < side; j++, t += 6)
            {
                var corner = i * (side + 1) + j;
                triangles[t] = corner;
                triangles[t + 1] = corner + 1;
                triangles[t + 2] = corner + side + 2;
                triangles[t + 3] = corner;
                triangles[t + 4] = corner + side + 2;
                triangles[t + 5] = corner + side + 1;
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var points = PoissonDiskSampler.Distribute(vertices, triangles, new PoissonDiskSampler().Spacing);

            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(2000));
            Assert.That(points.Length, Is.GreaterThan(60000));
        }

        [Test]
        public void ASpacingOfZero_CannotBeSampled()
        {
            Assert.Throws<MeshSamplingException>(() => PoissonDiskSampler.Sample(_mesh, 0, Vector3.one));
        }

        private static float ClosestPair(Vector3[] positions)
        {
            var closest = float.PositiveInfinity;
            for (var i = 0; i < positions.Length; i++)
            for (var j = i + 1; j < positions.Length; j++)
                closest = Mathf.Min(closest, Vector3.Distance(positions[i], positions[j]));
            return closest;
        }

        // A 0.5 m cube, its six faces each in two triangles.
        private static (Vector3[] Vertices, int[] Triangles) Cube()
        {
            var corners = Enumerable.Range(0, 8)
                .Select(i => new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1) * 0.5f).ToArray();
            var faces = new[]
            {
                0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1,
                2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3
            };
            return (corners, faces);
        }
    }
}
