using System;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Blue noise over a receiver's mesh, sampled on the GPU: samples no closer than the spacing, every point of the
    // surface near one, about as many as the area holds, kept as a triangle and barycentric weights; shared by the sets
    // of the same spacing while one uses them.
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
            Object.DestroyImmediate(_mesh);
            _mesh = Cube();

            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);

            Assert.That(ClosestPair(_sampler.ReadPositions()), Is.GreaterThanOrEqualTo(Spacing * 0.999f));
        }

        // Near-maximal: a point of the surface further than the spacing from every sample could have been one.
        [Test]
        public void EveryPointOfTheSurface_IsNearASample()
        {
            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);
            var samples = _sampler.ReadPositions();
            var random = new System.Random(1);

            var distances = Enumerable.Range(0, 2000)
                .Select(_ => new Vector3((float)random.NextDouble(), 0, (float)random.NextDouble()))
                .Select(point => samples.Min(sample => Vector3.Distance(sample, point))).ToList();

            Assert.That(distances.Count(distance => distance > Spacing), Is.LessThanOrEqualTo(20), "1% at most");
            Assert.That(distances.Max(), Is.LessThan(1.5f * Spacing));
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
        public void ASurfaceSmallerThanTheSpacing_StillGetsASample()
        {
            _sampler = PoissonDiskSampler.Sample(_mesh, 10, Vector3.one);

            Assert.That(_sampler.SampleCount, Is.EqualTo(1));
        }

        [Test]
        public void EverySample_IsATriangleAndBarycentricWeightsInIt()
        {
            var sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);
            _sampler = sampler;

            var points = sampler.ReadPoints();
            Assert.That(points.Length, Is.EqualTo(sampler.SampleCount));
            foreach (var point in points)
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
            Assert.That(drawn.target & GraphicsBuffer.Target.Raw, Is.EqualTo((GraphicsBuffer.Target)0), "not raw");
            var data = new float[drawn.count * drawn.stride / 4];
            drawn.GetData(data);
            Assert.That(new Vector3(data[2 * drawn.stride / 4], data[2 * drawn.stride / 4 + 1],
                data[2 * drawn.stride / 4 + 2]), Is.EqualTo(new Vector3(1, 0, 1)), "the mesh as drawn");
        }

        // A large receiver, 500k triangles over ~100 m², at the default spacing: about 0.1 s on an RTX 3090.
        [Test]
        public void ALargeMesh_IsSampledAtTheDefaultSpacing_InWellUnderASecond()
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

            Object.DestroyImmediate(_mesh);
            _mesh = new Mesh { indexFormat = IndexFormat.UInt32, vertices = vertices, triangles = triangles };

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            _sampler = PoissonDiskSampler.Sample(_mesh, new PoissonDiskSampler().Spacing, Vector3.one);

            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(1000));
            Assert.That(_sampler.SampleCount, Is.GreaterThan(60000));
        }

        [Test]
        public void ASpacingOfZero_CannotBeSampled()
        {
            Assert.Throws<MeshSamplingException>(() => PoissonDiskSampler.Sample(_mesh, 0, Vector3.one));
        }

        // Two heatmaps generated one after the other on the same receivers: each its own values, at the same samples,
        // so that one can be subtracted from the other; freed with the last set using them.
        [Test]
        public void TheSetsOfTheSameSpacing_ShareTheSamples_AndCombine_UntilTheLastIsDisposed()
        {
            var replay = PlayerContext.CreatePlayerContext(new Record(null), null, false);
            var go = new GameObject("Floor", typeof(MeshFilter), typeof(MeshRenderer));
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = _mesh;
                var floor = go.GetComponent<MeshRenderer>();
                replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), go.GetInstanceID());
                replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), _mesh.GetInstanceID());

                var first = Sampled(new PoissonDiskSampler { Spacing = Spacing });
                var second = Sampled(new PoissonDiskSampler { Spacing = Spacing });
                var a = ValuesOf(first);
                var b = ValuesOf(second);
                Assert.That(b.Sampler, Is.SameAs(a.Sampler), "the same samples");
                Assert.That(b.ValuesBuffer, Is.Not.SameAs(a.ValuesBuffer), "values of its own");

                a.ValuesBuffer.SetData(Enumerable.Repeat(3f, a.ValuesBuffer.count).ToArray());
                b.ValuesBuffer.SetData(Enumerable.Range(0, b.ValuesBuffer.count).Select(i => (float)i).ToArray());
                first.Apply(second, (x, y) => x - y);
                var difference = new float[a.ValuesBuffer.count];
                a.ValuesBuffer.GetData(difference);
                Assert.That(difference, Is.EqualTo(Enumerable.Range(0, difference.Length).Select(i => 3f - i)));

                var other = Sampled(new PoissonDiskSampler { Spacing = 2 * Spacing });
                var c = ValuesOf(other);
                Assert.That(c.Sampler, Is.Not.SameAs(a.Sampler), "another spacing, other samples");
                Assert.Throws<ArgumentException>(() => first.Apply(other, (x, y) => x - y));
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                other.Dispose();

                first.Dispose();
                LogAssert.NoUnexpectedReceived();
                // Freed with the last: its readable copy of the mesh destroyed.
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                second.Dispose();

                var again = Sampled(new PoissonDiskSampler { Spacing = Spacing });
                Assert.That(ValuesOf(again).Sampler, Is.Not.SameAs(a.Sampler), "sampled anew");
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                again.Dispose();

                SpatialValues Sampled(PoissonDiskSampler sampler) => new(sampler);

                MeshHeatmapValues ValuesOf(SpatialValues values) =>
                    values.Store.ValuesOf(replay, floor, (SurfaceSampler)values.Sampler);
            }
            finally
            {
                Object.DestroyImmediate(go);
                PlayerContext.Destroy(replay);
            }
        }

        // Exports and statistics read the values with the samples' positions, in the same order.
        [Test]
        public void TheValuesExported_AreAtTheirSamples()
        {
            _sampler = PoissonDiskSampler.Sample(_mesh, Spacing, Vector3.one);
            using var values = new MeshHeatmapValues(_sampler.Retain());
            var positions = _sampler.ReadPositions();
            values.ValuesBuffer.SetData(positions.Select(position => position.x + 2 * position.z).ToArray());

            var points = values.ReadPoints();

            Assert.That(points.Select(point => point.Position), Is.EqualTo(positions));
            foreach (var (position, value) in points)
                Assert.That(value, Is.EqualTo(position.x + 2 * position.z).Within(1e-5f));
            foreach (var position in positions)
                Assert.That(position.y, Is.EqualTo(0).Within(1e-6f), "on the square");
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
        private static Mesh Cube()
        {
            var corners = Enumerable.Range(0, 8)
                .Select(i => new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1) * 0.5f).ToArray();
            var faces = new[]
            {
                0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1,
                2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3
            };
            return new Mesh { vertices = corners, triangles = faces };
        }
    }
}
