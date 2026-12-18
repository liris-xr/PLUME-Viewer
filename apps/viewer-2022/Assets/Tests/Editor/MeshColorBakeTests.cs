using System;
using System.Collections.Generic;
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
    // The values of a receiver's mesh baked for display in a Mesh Color Texture: the grid copied, the points blended with
    // those facing the same way, seamless across shared sides; vertex values, and points on meshes finer than them, at the
    // vertices; one bake per set shown, shared by its views.
    public class MeshColorBakeTests
    {
        private readonly List<Object> _created = new();
        private readonly List<SurfaceSampler> _samplers = new();
        private readonly List<IDisposable> _disposed = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var disposed in _disposed)
                disposed.Dispose();
            _disposed.Clear();
            // A sampler's readable copy of the mesh is destroyed at the end of the frame, which edit mode does not allow.
            foreach (var sampler in _samplers)
            {
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                sampler.Dispose();
            }

            _samplers.Clear();
            foreach (var created in _created)
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        // A square of that side in the XY plane, in two triangles sharing its diagonal, facing -Z.
        private Mesh Square(float side = 1)
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, new Vector3(side, 0), new Vector3(side, side), new Vector3(0, side) },
                triangles = new[] { 0, 2, 1, 0, 3, 2 }
            };
            mesh.RecalculateNormals();
            _created.Add(mesh);
            return mesh;
        }

        // A grid about as dense as Poisson points that far apart.
        private static SurfaceSampler Sample(Type samplerType, Mesh mesh, float spacing) =>
            samplerType == typeof(TriangleGridSampler)
                ? TriangleGridSampler.Sample(mesh, 1 / (spacing * spacing), Vector3.one)
                : PoissonDiskSampler.Sample(mesh, spacing, Vector3.one);

        private T Sampled<T>(T sampler) where T : SurfaceSampler
        {
            _samplers.Add(sampler);
            return sampler;
        }

        // Values at the samples, by their position in the mesh.
        private GraphicsBuffer Values(SurfaceSampler sampler, Func<int, Vector3, float> value)
        {
            var values = sampler.NewValues();
            _disposed.Add(values);
            var positions = sampler.ReadPositions();
            values.SetData(positions.Select((position, i) => value(i, position)).ToArray());
            return values;
        }

        private BakedValues Bake(SurfaceSampler sampler, GraphicsBuffer values)
        {
            var baked = new BakedValues();
            _disposed.Add(baked);
            sampler.Bake(values, baked);
            return baked;
        }

        // The values the texels stand for: the texture holds them divided by the scale beside it.
        private static float[] Texels(BakedValues baked)
        {
            var request = AsyncGPUReadback.Request(baked.Texture);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False);
            var scale = new uint[1];
            baked.Scale.GetData(scale);
            var factor = BitConverter.Int32BitsToSingle((int)scale[0]);
            return request.GetData<ushort>().Select(texel => Mathf.HalfToFloat(texel) * factor).ToArray();
        }

        // Within 16 bits' precision of a value of that magnitude, the scale's.
        private static NUnit.Framework.Constraints.Constraint Near(float value, float magnitude) =>
            Is.EqualTo(value).Within(1e-3f * magnitude);

        private static float TexelAt(float[] texels, MeshColorLayout layout, Vector2Int texel) =>
            texels[texel.y * layout.Width + texel.x];

        // As the display filters the texture: bilinear between the texels around the triangle's weights w.
        private static float Filtered(float[] texels, MeshColorLayout layout, int triangle, int level, Vector2 w)
        {
            var patch = layout.PatchOf(triangle, level);
            var origin = layout.Texel(triangle, level, 0, 0);
            var xy = w * patch.R;
            var t = patch.Flipped ? origin + new Vector2(-xy.x, -xy.y) : origin + xy;
            var i = new Vector2Int(Mathf.FloorToInt(t.x), Mathf.FloorToInt(t.y));
            var f = t - i;
            float At(int dx, int dy) =>
                texels[Mathf.Min(i.y + dy, layout.Height - 1) * layout.Width + Mathf.Min(i.x + dx, layout.Width - 1)];
            return Mathf.Lerp(Mathf.Lerp(At(0, 0), At(1, 0), f.x), Mathf.Lerp(At(0, 1), At(1, 1), f.x), f.y);
        }

        // The weights of a triangle's first two corners at a point of its plane.
        private static Vector2 Weights(Mesh mesh, int triangle, Vector3 point)
        {
            var t = mesh.triangles;
            var v = mesh.vertices;
            var (origin, d0, d1) = MeshColorLayout.Duals(v[t[3 * triangle]], v[t[3 * triangle + 1]],
                v[t[3 * triangle + 2]]);
            return new Vector2(Vector3.Dot(d0, point - origin), Vector3.Dot(d1, point - origin));
        }

        // A triangle alone: no side or corner shared, its values as they are, whatever their magnitude.
        [TestCase(1f)]
        [TestCase(1e6f)]
        [TestCase(1e-6f)]
        public void TheGrid_IsCopiedAsItIs_ItsSamplesAtTheTexelCentres(float magnitude)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            _created.Add(mesh);
            var sampler = Sampled(TriangleGridSampler.Sample(mesh, 200, Vector3.one));
            var values = Values(sampler, (i, _) => (i % 7 + 1) * magnitude);
            var texels = Texels(Bake(sampler, values));
            var layout = sampler.Layout;

            var r = layout.PatchOf(0, 0).R;
            Assert.That(r, Is.GreaterThan(4).And.EqualTo(Mathf.ClosestPowerOfTwo(r)), "a lattice, a power of two");
            // Numbered as the grid numbers its samples: rows from the second corner.
            var sample = 0;
            for (var row = 0; row <= r; row++)
            for (var col = 0; col <= row; col++, sample++)
                Assert.That(TexelAt(texels, layout, layout.Texel(0, 0, col, r - row)),
                    Near((sample % 7 + 1) * magnitude, 7 * magnitude), $"({col}, {r - row})");
        }

        // Inside each triangle its own samples; on the side and corners they share, the mean of both.
        [Test]
        public void TheGrid_ShowsTheMeanOfTheTrianglesOnTheSidesTheyShare()
        {
            var mesh = Square();
            var sampler = Sampled(TriangleGridSampler.Sample(mesh, 200, Vector3.one));
            var values = Values(sampler, (i, _) => i % 2);
            var texels = Texels(Bake(sampler, values));
            var layout = sampler.Layout;
            var r = layout.PatchOf(0, 0).R;
            Assert.That(layout.PatchOf(1, 0).R, Is.EqualTo(r));

            // Triangle 0's diagonal (its first two corners, x + y = r) is triangle 1's side from its third corner to
            // its first (y = 0): both hold the mean of their two samples at each point.
            var first = 0;
            var second = (r + 1) * (r + 2) / 2;
            for (var x = 1; x < r; x++)
            {
                var a = (first + Index(x, r - x, r)) % 2;
                var b = (second + Index(x, 0, r)) % 2;
                Assert.That(TexelAt(texels, layout, layout.Texel(0, 0, x, r - x)), Near((a + b) / 2f, 1), $"x {x}");
                Assert.That(TexelAt(texels, layout, layout.Texel(1, 0, x, 0)), Near((a + b) / 2f, 1), $"x {x}");
            }

            // Inside, each its own.
            Assert.That(TexelAt(texels, layout, layout.Texel(0, 0, 1, 1)), Near((first + Index(1, 1, r)) % 2, 1));
        }

        // The grid's sample at a lattice point, as SurfaceSamples.cginc numbers them.
        private static int Index(int x, int y, int r)
        {
            var row = r - y;
            return x + row * (row + 1) / 2;
        }

        // Patches of resolution 1 would hold them only: they are drawn at the vertices, interpolated exactly.
        [Test]
        public void TheVertices_AreShownAtTheVertices_AsTheyAre()
        {
            var sampler = Sampled(VertexSampler.Of(Square()));
            var vertexValues = new[] { 1f, 3, float.NaN, -2 };
            var baked = Bake(sampler, Values(sampler, (i, _) => vertexValues[i]));

            Assert.That(sampler.Layout, Is.Null, "no patches");
            var shown = new float[4];
            baked.VertexValues.GetData(shown);
            Assert.That(shown, Is.EqualTo(new[] { 1f, 3, 0, -2 }), "a sample without a value shows as 0");
        }

        [Test]
        public void ThePoints_AreBlendedSmoothly_TheSameEveryTime()
        {
            var mesh = Square();
            var sampler = Sampled(PoissonDiskSampler.Sample(mesh, 0.05f, Vector3.one));
            // A slope: blending averages it locally.
            var values = Values(sampler, (_, position) => position.x);
            var first = Texels(Bake(sampler, values));
            var layout = sampler.Layout;

            for (var triangle = 0; triangle < 2; triangle++)
            {
                var r = layout.PatchOf(triangle, 0).R;
                for (var x = 0; x <= r; x++)
                for (var y = 0; x + y <= r; y++)
                {
                    var point = PointOf(mesh, triangle, x / (float)r, y / (float)r);
                    Assert.That(TexelAt(first, layout, layout.Texel(triangle, 0, x, y)),
                        Is.EqualTo(point.x).Within(0.06f), $"triangle {triangle} at {point}");
                }
            }

            Assert.That(Texels(Bake(sampler, values)), Is.EqualTo(first), "the same bake");
        }

        private static Vector3 PointOf(Mesh mesh, int triangle, float w0, float w1)
        {
            var t = mesh.triangles;
            var v = mesh.vertices;
            return v[t[3 * triangle]] * w0 + v[t[3 * triangle + 1]] * w1 + v[t[3 * triangle + 2]] * (1 - w0 - w1);
        }

        // Two squares a centimetre apart, back to back: the front facing -Z, the back +Z.
        private Mesh ThinWall()
        {
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    Vector3.zero, new Vector3(1, 0), new Vector3(1, 1), new Vector3(0, 1),
                    new Vector3(0, 0, 0.01f), new Vector3(1, 0, 0.01f), new Vector3(1, 1, 0.01f),
                    new Vector3(0, 1, 0.01f)
                },
                triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7 }
            };
            mesh.RecalculateNormals();
            _created.Add(mesh);
            return mesh;
        }

        // Patches are the triangles' own at every level: only the points' blend reaches across, and skips the points
        // facing the other way.
        [TestCase(typeof(TriangleGridSampler))]
        [TestCase(typeof(PoissonDiskSampler))]
        public void NoValue_LeaksThroughAThinWall(Type samplerType)
        {
            // The wall is a fifth of the spacing thick: within the blend's reach of both sides.
            var sampler = Sampled(Sample(samplerType, ThinWall(), 0.05f));
            var values = Values(sampler, (_, position) => position.z < 0.005f ? 1 : 0);
            if (sampler is PoissonDiskSampler)
            {
                // Each side covered on its own, as a lone square would be: ~0.7 / r² per m².
                var front = sampler.ReadPositions().Count(position => position.z < 0.005f);
                Assert.That(front, Is.InRange(0.55f / (0.05f * 0.05f), 0.75f / (0.05f * 0.05f)));
                Assert.That(sampler.SampleCount - front, Is.InRange(0.55f / (0.05f * 0.05f), 0.75f / (0.05f * 0.05f)));
            }

            var texels = Texels(Bake(sampler, values));
            var layout = sampler.Layout;

            for (var triangle = 0; triangle < 4; triangle++)
            {
                var isFront = triangle < 2;
                var r = layout.PatchOf(triangle, 0).R;
                for (var level = 0; level < layout.LevelsOf(triangle); level++)
                {
                    var levelR = layout.PatchOf(triangle, level).R;
                    for (var x = 0; x <= levelR; x++)
                    for (var y = 0; x + y <= levelR; y++)
                        Assert.That(TexelAt(texels, layout, layout.Texel(triangle, level, x, y)),
                            Is.EqualTo(isFront ? 1 : 0).Within(1e-3f),
                            $"{(isFront ? "front" : "back")} triangle {triangle}, level {level} of r {r}");
                }
            }
        }

        // The shared side of the square, from (0, 0) to (1, 1), filtered from either triangle at every level.
        [TestCase(typeof(TriangleGridSampler))]
        [TestCase(typeof(PoissonDiskSampler))]
        public void ASideSharedByTwoTriangles_ShowsTheSameValuesFromBoth(Type samplerType)
        {
            var mesh = Square();
            var sampler = Sampled(Sample(samplerType, mesh, 0.05f));
            var values = Values(sampler, (_, position) => Mathf.Sin(5 * position.x) + position.y * position.y);
            var texels = Texels(Bake(sampler, values));
            var layout = sampler.Layout;
            Assert.That(layout.PatchOf(0, 0).R, Is.EqualTo(layout.PatchOf(1, 0).R), "the same resolution");

            for (var level = 0; level < layout.LevelsOf(0); level++)
            {
                for (var s = 0f; s <= 1; s += 0.0625f)
                {
                    var point = new Vector3(s, s);
                    Assert.That(Filtered(texels, layout, 0, level, Weights(mesh, 0, point)),
                        Is.EqualTo(Filtered(texels, layout, 1, level, Weights(mesh, 1, point))).Within(4e-3f),
                        $"level {level} at {point}");
                }
            }
        }

        // A long triangle and a short one on the side from (0, 0) to (1, 0): finer lattices on the long one, yet the
        // side filtered from either is the same at every level the display reads, each triangle's last kept beyond.
        [TestCase(typeof(TriangleGridSampler))]
        [TestCase(typeof(PoissonDiskSampler))]
        public void ASideSharedByTrianglesOfDifferentResolutions_ShowsTheSameValuesFromBoth(Type samplerType)
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(0.5f, 3), new Vector3(0.5f, -0.1f) },
                triangles = new[] { 0, 1, 2, 1, 0, 3 }
            };
            mesh.RecalculateNormals();
            _created.Add(mesh);
            var sampler = Sampled(Sample(samplerType, mesh, 0.05f));
            var values = Values(sampler, (_, position) => Mathf.Sin(7 * position.x) + position.y);
            var texels = Texels(Bake(sampler, values));
            var layout = sampler.Layout;
            Assert.That(layout.PatchOf(0, 0).R, Is.GreaterThan(layout.PatchOf(1, 0).R), "different resolutions");

            var levels = Mathf.Max(layout.LevelsOf(0), layout.LevelsOf(1));
            for (var level = 0; level < levels; level++)
            {
                var long_ = Mathf.Min(level, layout.LevelsOf(0) - 1);
                var short_ = Mathf.Min(level, layout.LevelsOf(1) - 1);
                for (var s = 0f; s <= 1; s += 1 / 64f)
                {
                    var point = new Vector3(s, 0);
                    Assert.That(Filtered(texels, layout, 0, long_, Weights(mesh, 0, point)),
                        Near(Filtered(texels, layout, 1, short_, Weights(mesh, 1, point)), 2),
                        $"level {level} at {point}");
                }
            }
        }

        [Test]
        public void ThePatches_NeverShareATexel_AtAnyLevel()
        {
            var resolutions = new[] { 1, 1, 1, 7, 7, 30, 4, 4, 4, 2, 100, 13 };
            var packing = MeshColorLayout.Pack(resolutions, 4096).Value;
            var used = new HashSet<(int, int)>();

            for (var triangle = 0; triangle < resolutions.Length; triangle++)
            {
                Assert.That(packing.Levels[triangle], Is.EqualTo(MeshColorLayout.LevelCount(resolutions[triangle])));
                for (var level = 0; level < packing.Levels[triangle]; level++)
                {
                    var patch = packing.Patches[packing.FirstPatch[triangle] + level];
                    int ox = (int)(patch.Origin & 0xFFFF), oy = (int)(patch.Origin >> 16), r = patch.R;
                    // The lattice and the texels past its third side.
                    for (var x = 0; x <= r; x++)
                    for (var y = 0; x + y <= r + 1; y++)
                    {
                        if (x + y == r + 1 && (x == 0 || y == 0))
                            continue;
                        var texel = patch.Flipped ? (ox + r + 3 - x, oy + r - y) : (ox + x, oy + y);
                        Assert.That(texel.Item1, Is.InRange(0, packing.Width - 1));
                        Assert.That(texel.Item2, Is.InRange(0, packing.Height - 1));
                        Assert.That(used.Add(texel), Is.True, $"triangle {triangle}, level {level}, ({x}, {y})");
                    }
                }
            }
        }

        [Test]
        public void AMeshNotReadable_IsLeftAsItIs()
        {
            var mesh = Square();
            mesh.UploadMeshData(true);
            var target = mesh.vertexBufferTarget;
            var sampler = Sampled(TriangleGridSampler.Sample(mesh, 100, Vector3.one));
            Bake(sampler, Values(sampler, (i, _) => i));

            Assert.That(mesh.isReadable, Is.False);
            Assert.That(mesh.vertexBufferTarget, Is.EqualTo(target), "no raw target on the replayed mesh");
            Assert.That(mesh.vertexCount, Is.EqualTo(4));
        }

        [Test]
        public void ADrawing_IsSharedByTheViewsOfASet_AndReleasedWithTheLast()
        {
            var replay = PlayerContext.CreatePlayerContext(new Record(null), null, false);
            var go = new GameObject("Wall", typeof(MeshFilter), typeof(MeshRenderer));
            _created.Add(go);
            var mesh = Square();
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), go.GetInstanceID());
            replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), mesh.GetInstanceID());
            var result = new SpatialValues(new VertexSampler()) { Name = "Wear", Unit = "mm" };
            try
            {
                result.SetVertexValues(replay, go.GetComponent<MeshRenderer>(), new[] { 0, 1f, 2, 3 });
                var first = HeatmapDrawing.Of(result);
                var second = HeatmapDrawing.Of(result);
                Assert.That(second, Is.SameAs(first), "one bake per set");

                var material = first.MaterialOf(replay, go.GetComponent<MeshRenderer>(), 0);
                Assert.That(material, Is.Not.Null);
                first.Dispose();
                Assert.That(material != null, Is.True, "kept for the other view");
                second.Dispose();
                Assert.That(material == null, Is.True, "released with the last");
                using var again = HeatmapDrawing.Of(result);
                Assert.That(again, Is.Not.SameAs(first), "made again once shown again");
            }
            finally
            {
                LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                result.Dispose();
                PlayerContext.Destroy(replay);
            }
        }
    }
}
