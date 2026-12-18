using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Viewer
{
    /// <summary>
    /// Blue noise over a receiver's mesh: points no closer than <see cref="Spacing"/> to one another in the world,
    /// about as many per square metre everywhere whatever the triangles, each a triangle and barycentric weights so
    /// that they follow the mesh as it moves or deforms. Always the same points for the same mesh. Its values are
    /// shown blended between the nearest points facing the same way (see <see cref="MeshColorLayout"/>).
    /// </summary>
    public sealed class PoissonDiskSampler : SurfaceSampler
    {
        /// <summary>The least distance between two samples, in metres in the world. Read when the first receiver is
        /// sampled.</summary>
        [Unit("m")] public float Spacing = 0.03f;

        internal const string Kernels = "Shaders/PoissonDiskSampler";

        // Candidates thrown per square of the spacing's side: about 16 per sample kept, enough to nearly fill the
        // surface (cf. Corsini et al. 2012, which prunes ~10-20 times more).
        private const float CandidatesPerSpacingSquared = 10;

        // Candidates drawn from one seed, and tested in parallel at once.
        private const int ChunkSize = 1024;
        private const int ChunksPerBatch = 64;

        // The same points for the same mesh.
        private const int Seed = 0;

        // The display's texels per spacing: the blend, twice the spacing wide, then spans 4 texels.
        private const float TexelsPerSpacing = 2;

        // The largest patch, in texels along a side: a triangle longer than 2048 half spacings is shown coarser.
        private const int MaxPatchResolution = 2048;

        private protected override string ShaderPath => Kernels;

        private static readonly int PointsBufferProperty = Shader.PropertyToID("points_buffer");
        private static readonly int PointsPositionProperty = Shader.PropertyToID("points_position_buffer");
        private static readonly int PointsNormalProperty = Shader.PropertyToID("points_normal_buffer");
        private static readonly int PointsCellStartProperty = Shader.PropertyToID("points_cell_start_buffer");
        private static readonly int PointsRadiusProperty = Shader.PropertyToID("points_radius");
        private static readonly int PointsInverseRadiusProperty = Shader.PropertyToID("points_inverse_radius");
        private static readonly int PointsTableSizeProperty = Shader.PropertyToID("points_table_size");
        private static readonly int PointsScaleProperty = Shader.PropertyToID("points_scale");
        private static readonly int SamplesValueProperty = Shader.PropertyToID("samples_value_buffer");

        /// <summary>A sample: a triangle of the mesh and the barycentric weights of its second and third corners.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Point
        {
            public uint Triangle;
            public Vector2 Weights;
        }

        // A clone's samples, see Initialize: for the projection, and for the display, their positions and normals in
        // the rest pose scaled to the world and where each cell of a spatial hash starts in them.
        private GraphicsBuffer _points;
        private GraphicsBuffer _positions;
        private GraphicsBuffer _normals;
        private GraphicsBuffer _cellStarts;
        private Vector3 _scale;
        private Point[] _cpuPoints;

        /// <summary>The Poisson disk samples of <paramref name="mesh"/>, which need not be readable.</summary>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled. Nothing is left allocated.</exception>
        internal static PoissonDiskSampler Sample(Mesh mesh, float spacing, Vector3 worldScale) =>
            (PoissonDiskSampler)new PoissonDiskSampler { Spacing = spacing }.Instantiate(mesh, worldScale);

        /// <summary>The samples, in their display order (see <see cref="ReadPositions"/>).</summary>
        internal IReadOnlyList<Point> Points => _cpuPoints;

        private protected override void Initialize(Mesh mesh, Vector3 worldScale)
        {
            Mesh readableMeshCopy = null;
            GraphicsBuffer vertexBuffer = null;
            GraphicsBuffer indexBuffer = null;
            GraphicsBuffer points = null;
            GraphicsBuffer positions = null;
            GraphicsBuffer normals = null;
            GraphicsBuffer cellStarts = null;

            try
            {
                if (!(Spacing > 0))
                    throw new MeshSamplingException($"Mesh '{mesh.name}' cannot be sampled {Spacing} m apart.");

                readableMeshCopy = MakeReadableMeshCopy(mesh, out var subMeshFirstTriangle);
                readableMeshCopy.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                readableMeshCopy.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                var vertices = readableMeshCopy.vertices;
                var triangles = readableMeshCopy.triangles;
                if (triangles.Length == 0)
                    throw new MeshSamplingException($"Mesh '{mesh.name}' has no triangles to sample.");

                var scaled = Array.ConvertAll(vertices, vertex => Vector3.Scale(vertex, worldScale));
                var samples = Distribute(scaled, triangles, Spacing, mesh.name);
                var cellSize = 2 * Spacing;
                var (sorted, sortedPositions, starts) = HashGrid(samples, scaled, triangles, cellSize);

                vertexBuffer = readableMeshCopy.GetVertexBuffer(0);
                indexBuffer = readableMeshCopy.GetIndexBuffer();
                points = new GraphicsBuffer(GraphicsBuffer.Target.Structured, sorted.Length, Marshal.SizeOf<Point>());
                points.SetData(sorted);
                positions = new GraphicsBuffer(GraphicsBuffer.Target.Structured, sorted.Length, 12);
                positions.SetData(sortedPositions);
                normals = new GraphicsBuffer(GraphicsBuffer.Target.Structured, sorted.Length, 12);
                normals.SetData(Normals(sorted, readableMeshCopy.normals, scaled, triangles, worldScale));
                cellStarts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, starts.Length, sizeof(uint));
                cellStarts.SetData(starts);

                SetSamples(Resources.Load<ComputeShader>(Kernels), readableMeshCopy, vertexBuffer, indexBuffer,
                    subMeshFirstTriangle, sorted.Length);
                _points = points;
                _positions = positions;
                _normals = normals;
                _cellStarts = cellStarts;
                _scale = worldScale;
                _cpuPoints = sorted;
            }
            catch (Exception e)
            {
                cellStarts?.Release();
                normals?.Release();
                positions?.Release();
                points?.Release();
                indexBuffer?.Release();
                vertexBuffer?.Release();
                if (readableMeshCopy != null)
                    Object.Destroy(readableMeshCopy);

                if (e is MeshSamplingException)
                    throw;

                throw new MeshSamplingException($"Mesh '{mesh.name}' could not be sampled: {e.Message}", e);
            }
        }

        /// <summary>
        /// Poisson disk samples over triangles, no two closer than <paramref name="spacing"/>: dart throwing, uniform
        /// candidates over the surface in a random order, each kept unless a kept one is closer, found with a 3D
        /// spatial hash (cf. Corsini, Cignoni and Scopigno 2012, "Efficient and Flexible Sampling with Blue Noise
        /// Properties of Triangular Meshes"). Kept ones facing the other way, e.g. on the other side of a thin wall,
        /// are not in the way: each side is covered on its own. Deterministic: the same inputs give the same samples.
        /// </summary>
        /// <param name="vertices">The vertices, in metres in the world.</param>
        /// <exception cref="MeshSamplingException">The surface holds more samples than a GPU buffer.</exception>
        internal static Point[] Distribute(Vector3[] vertices, int[] triangles, float spacing, string meshName = "")
        {
            var triangleCount = triangles.Length / 3;

            // Candidates drawn by area: a triangle by its share of the cumulative area, then a point uniform in it.
            var cumulativeArea = new double[triangleCount];
            var normals = new Vector3[triangleCount];
            var area = 0.0;
            for (var t = 0; t < triangleCount; t++)
            {
                cumulativeArea[t] = area += TriangleArea(vertices, triangles, t);
                var v0 = vertices[triangles[3 * t]];
                normals[t] = Vector3.Cross(vertices[triangles[3 * t + 1]] - v0, vertices[triangles[3 * t + 2]] - v0)
                    .normalized;
            }

            // At most about 1.15 / r² samples per m², as a hexagonal packing, in values of 4 bytes.
            var maxSamples = Math.Min(SystemInfo.maxGraphicsBufferSize / sizeof(float), int.MaxValue);
            if (1.2 * area / (spacing * spacing) > maxSamples)
                throw new MeshSamplingException(
                    $"Mesh '{meshName}' covers {area:N0} m² in the world, more than a GPU buffer holds samples " +
                    $"{spacing} m apart for: sample it further apart.");

            // A surface smaller than the spacing still gets a sample.
            var candidates = Math.Max(1L, (long)Math.Ceiling(CandidatesPerSpacingSquared * area / (spacing * spacing)));
            var chunks = (candidates + ChunkSize - 1) / ChunkSize;
            var grid = new SpatialHash(spacing);
            var points = new Point[ChunkSize * ChunksPerBatch];
            var positions = new Vector3[points.Length];
            var free = new bool[points.Length];

            // In batches: the candidates drawn and tested against the samples kept so far in parallel, each chunk from
            // its own seed, then those still free kept in order, tested again against those just kept. The samples
            // kept so far only grow, so this keeps exactly what testing one candidate after the other would.
            for (var firstChunk = 0L; firstChunk < chunks; firstChunk += ChunksPerBatch)
            {
                var batchChunks = (int)Math.Min(ChunksPerBatch, chunks - firstChunk);
                var first = firstChunk;
                Parallel.For(0, batchChunks, chunk =>
                {
                    var random = new System.Random(unchecked(Seed + (int)(first + chunk)));
                    for (var i = chunk * ChunkSize; i < (chunk + 1) * ChunkSize; i++)
                    {
                        free[i] = false;
                        if ((first + chunk) * ChunkSize + i % ChunkSize >= candidates)
                            continue;
                        var triangle = Array.BinarySearch(cumulativeArea, random.NextDouble() * area);
                        triangle = Math.Min(triangle < 0 ? ~triangle : triangle, triangleCount - 1);
                        points[i] = RandomPoint(random, triangle);
                        positions[i] = PositionOf(points[i], vertices, triangles);
                        free[i] = !grid.IsNear(positions[i], normals[triangle]);
                    }
                });

                for (var i = 0; i < batchChunks * ChunkSize; i++)
                {
                    if (!free[i])
                        continue;
                    var normal = normals[points[i].Triangle];
                    if (!grid.IsNear(positions[i], normal))
                        grid.Add(points[i], positions[i], normal);
                }
            }

            return grid.Points.ToArray();
        }

        // Kept samples in cells twice as wide as the spacing, an open-addressing hash of their packed coordinates to the
        // last sample in each, chained: those closer than the spacing to a point are in its cell and the 7 next to the
        // nearest corner, 8 probes rather than 27 with cells as wide as the spacing.
        private sealed class SpatialHash
        {
            private const long Empty = long.MinValue;

            internal readonly List<Point> Points = new();
            private readonly List<Vector3> _positions = new();
            private readonly List<Vector3> _normals = new();
            private readonly List<int> _next = new();
            private readonly float _spacing;
            private long[] _keys = NewKeys(1 << 12);
            private int[] _heads = new int[1 << 12];
            private int _cells;

            internal SpatialHash(float spacing) => _spacing = spacing;

            /// <summary>Whether a sample kept is closer than the spacing, but one facing the other way (normals more
            /// than a right angle apart). Safe from several threads between adds.</summary>
            internal bool IsNear(Vector3 position, Vector3 normal)
            {
                var cellSize = 2 * _spacing;
                var (x, sx) = Cell(position.x / cellSize);
                var (y, sy) = Cell(position.y / cellSize);
                var (z, sz) = Cell(position.z / cellSize);

                // Its own cell first, where a closer sample most often is.
                if (IsNear(Key(x, y, z), position, normal))
                    return true;
                for (var dx = 0; dx <= 1; dx++)
                for (var dy = 0; dy <= 1; dy++)
                for (var dz = 0; dz <= 1; dz++)
                    if ((dx | dy | dz) != 0 && IsNear(Key(x + dx * sx, y + dy * sy, z + dz * sz), position, normal))
                        return true;
                return false;
            }

            internal void Add(Point point, Vector3 position, Vector3 normal)
            {
                if (2 * (_cells + 1) > _keys.Length)
                    Grow();
                var cellSize = 2 * _spacing;
                var key = Key(Mathf.FloorToInt(position.x / cellSize), Mathf.FloorToInt(position.y / cellSize),
                    Mathf.FloorToInt(position.z / cellSize));
                var slot = Slot(_keys, key);
                if (_keys[slot] == Empty)
                {
                    _keys[slot] = key;
                    _heads[slot] = -1;
                    _cells++;
                }

                Points.Add(point);
                _positions.Add(position);
                _normals.Add(normal);
                _next.Add(_heads[slot]);
                _heads[slot] = Points.Count - 1;
            }

            private bool IsNear(long key, Vector3 position, Vector3 normal)
            {
                var slot = Slot(_keys, key);
                if (_keys[slot] == Empty)
                    return false;
                var spacingSquared = _spacing * _spacing;
                for (var sample = _heads[slot]; sample >= 0; sample = _next[sample])
                    if ((_positions[sample] - position).sqrMagnitude < spacingSquared &&
                        Vector3.Dot(_normals[sample], normal) >= 0)
                        return true;
                return false;
            }

            private void Grow()
            {
                var keys = NewKeys(_keys.Length * 2);
                var heads = new int[keys.Length];
                for (var i = 0; i < _keys.Length; i++)
                {
                    if (_keys[i] == Empty)
                        continue;
                    var slot = Slot(keys, _keys[i]);
                    keys[slot] = _keys[i];
                    heads[slot] = _heads[i];
                }

                _keys = keys;
                _heads = heads;
            }

            // The cell along an axis, and towards which neighbour its nearest side is, within the spacing.
            private static (int Cell, int Side) Cell(float coordinate)
            {
                var cell = Mathf.FloorToInt(coordinate);
                return (cell, coordinate - cell < 0.5f ? -1 : 1);
            }

            // Wraps beyond 2^20 cells along an axis: cells sharing a key only cost distance checks.
            private static long Key(int x, int y, int z) =>
                (x & 0x1FFFFFL) | (y & 0x1FFFFFL) << 21 | (z & 0x1FFFFFL) << 42;

            // The key's slot, or the empty one it goes in: linear probing from a Fibonacci hash.
            private static int Slot(long[] keys, long key)
            {
                var mask = keys.Length - 1;
                var slot = (int)((ulong)(key * -7046029254386353131L) >> 40) & mask;
                while (keys[slot] != Empty && keys[slot] != key)
                    slot = (slot + 1) & mask;
                return slot;
            }

            private static long[] NewKeys(int capacity)
            {
                var keys = new long[capacity];
                Array.Fill(keys, Empty);
                return keys;
            }
        }

        /// <summary>
        /// The samples ordered by the cell of a spatial hash their position falls in, as the display's bake finds them
        /// (<c>MeshColorBake.compute</c>): their positions, and where each of the hash's entries starts in them,
        /// one more for the end.
        /// </summary>
        internal static (Point[] Points, Vector3[] Positions, uint[] CellStarts) HashGrid(Point[] points,
            Vector3[] vertices, int[] triangles, float cellSize)
        {
            var tableSize = (uint)(2 * points.Length + 1);
            var hashes = Array.ConvertAll(points,
                point => CellHash(CellOf(PositionOf(point, vertices, triangles), cellSize), tableSize));
            // A counting sort: stable, so that the order stays deterministic.
            var starts = new uint[tableSize + 1];
            foreach (var hash in hashes)
                starts[hash + 1]++;
            for (var i = 1; i < starts.Length; i++)
                starts[i] += starts[i - 1];

            var sorted = new Point[points.Length];
            var positions = new Vector3[points.Length];
            var placed = (uint[])starts.Clone();
            for (var i = 0; i < points.Length; i++)
            {
                var at = placed[hashes[i]]++;
                sorted[at] = points[i];
                positions[at] = PositionOf(points[i], vertices, triangles);
            }

            return (sorted, positions, starts);
        }

        // As cell_hash in MeshColorBake.compute (Teschner et al. 2003).
        private static uint CellHash((int X, int Y, int Z) cell, uint tableSize) =>
            unchecked((uint)cell.X * 73856093u ^ (uint)cell.Y * 19349663u ^ (uint)cell.Z * 83492791u) % tableSize;

        // By multiplying, as the bake does on the GPU, where a division is approximate: the same cell for a point.
        private static (int, int, int) CellOf(Vector3 position, float cellSize)
        {
            var inverse = 1 / cellSize;
            return (Mathf.FloorToInt(position.x * inverse), Mathf.FloorToInt(position.y * inverse),
                Mathf.FloorToInt(position.z * inverse));
        }

        // Uniform over the triangle.
        private static Point RandomPoint(System.Random random, int triangle)
        {
            var root = Math.Sqrt(random.NextDouble());
            var u = random.NextDouble();
            return new Point
                { Triangle = (uint)triangle, Weights = new Vector2((float)(root * (1 - u)), (float)(root * u)) };
        }

        /// <summary>
        /// The normal of each point as the projection takes it, its mesh's normals interpolated, else its triangle's,
        /// in the rest pose scaled to the world: the display's bake blends only points facing the same way, e.g. not
        /// those on the other side of a thin wall.
        /// </summary>
        /// <param name="normals">The rest pose's, possibly none.</param>
        /// <param name="scaled">The rest pose scaled to the world.</param>
        internal static Vector3[] Normals(Point[] points, Vector3[] normals, Vector3[] scaled, int[] triangles,
            Vector3 worldScale)
        {
            var inverseScale = new Vector3(1 / worldScale.x, 1 / worldScale.y, 1 / worldScale.z);
            var result = new Vector3[points.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var t = (int)points[i].Triangle * 3;
                var w = points[i].Weights;
                var normal = normals.Length == 0
                    ? Vector3.zero
                    : Vector3.Scale(normals[triangles[t]] * (1 - w.x - w.y) + normals[triangles[t + 1]] * w.x +
                                    normals[triangles[t + 2]] * w.y, inverseScale);
                if (normal.sqrMagnitude == 0)
                    normal = Vector3.Cross(scaled[triangles[t + 1]] - scaled[triangles[t]],
                        scaled[triangles[t + 2]] - scaled[triangles[t]]);
                result[i] = normal.normalized;
            }

            return result;
        }

        internal static Vector3 PositionOf(Point point, Vector3[] vertices, int[] triangles)
        {
            var t = (int)point.Triangle * 3;
            var v0 = vertices[triangles[t]];
            return v0 + (vertices[triangles[t + 1]] - v0) * point.Weights.x +
                   (vertices[triangles[t + 2]] - v0) * point.Weights.y;
        }

        private static float TriangleArea(Vector3[] vertices, int[] triangles, int triangle)
        {
            var t = triangle * 3;
            var v0 = vertices[triangles[t]];
            return Vector3.Cross(vertices[triangles[t + 1]] - v0, vertices[triangles[t + 2]] - v0).magnitude / 2;
        }

        internal override void Project(GraphicsBuffer values, RendererGeometry geometry)
        {
            var (shader, kernel) = ProjectionKernel;
            BindVertices(geometry);
            shader.SetInt("n_samples", SampleCount);
            shader.SetBuffer(kernel, "index_buffer", IndexBuffer);
            shader.SetInt("index_buffer_stride", IndexBuffer.stride);
            shader.SetBuffer(kernel, PointsBufferProperty, _points);
            shader.SetBuffer(kernel, SamplesValueProperty, values);
            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out _, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(SampleCount / (float)threadGroupSizeX), 1);
        }

        // Texels about half a spacing apart along each triangle's longest side, a power of two of them (see
        // MeshColorLayout); at the vertices when the triangles are
        // so fine that there would be more of them than of texels over the surface.
        private protected override int[] PatchResolutions(Vector3[] vertices, int[] triangles)
        {
            var texel = Spacing / TexelsPerSpacing;
            var resolutions = new int[triangles.Length / 3];
            var area = 0.0;
            for (var t = 0; t < resolutions.Length; t++)
            {
                var a = Vector3.Scale(vertices[triangles[3 * t]], _scale);
                var b = Vector3.Scale(vertices[triangles[3 * t + 1]], _scale);
                var c = Vector3.Scale(vertices[triangles[3 * t + 2]], _scale);
                area += Vector3.Cross(b - a, c - a).magnitude / 2;
                var longest = Mathf.Max((b - a).magnitude, Mathf.Max((c - b).magnitude, (a - c).magnitude));
                resolutions[t] = Mathf.Min(Mathf.ClosestPowerOfTwo(Mathf.Max(1, Mathf.RoundToInt(longest / texel))),
                    MaxPatchResolution);
            }

            return area / (texel * texel) < resolutions.Length ? null : resolutions;
        }

        private protected override string BakeSource => "points";

        private protected override void BindBakeSource(ComputeShader shader, int kernel, GraphicsBuffer values)
        {
            shader.SetVector(PointsScaleProperty, _scale);
            shader.SetBuffer(kernel, PointsPositionProperty, _positions);
            shader.SetBuffer(kernel, PointsNormalProperty, _normals);
            shader.SetBuffer(kernel, PointsCellStartProperty, _cellStarts);
            shader.SetFloat(PointsRadiusProperty, 2 * Spacing);
            shader.SetFloat(PointsInverseRadiusProperty, 1 / (2 * Spacing));
            shader.SetInt(PointsTableSizeProperty, _cellStarts.count - 1);
            shader.SetBuffer(kernel, SamplesValueProperty, values);
        }

        internal override Vector3[] ReadPositions()
        {
            var vertices = ReadVertexPositions();
            var indices = ReadIndices(IndexBuffer);
            var triangles = Array.ConvertAll(indices, index => (int)index);
            return Array.ConvertAll(_cpuPoints, point => PositionOf(point, vertices, triangles));
        }

        private protected override void Free()
        {
            _points?.Dispose();
            _positions?.Dispose();
            _normals?.Dispose();
            _cellStarts?.Dispose();
            base.Free();
        }
    }

    /// <summary>How an analysis places its values over the receivers' surfaces.</summary>
    public enum SurfaceSampling
    {
        /// <summary>A grid over each triangle, for a density (see <see cref="TriangleGridSampler"/>).</summary>
        TriangleGrid,

        /// <summary>Blue noise, a least spacing apart (see <see cref="PoissonDiskSampler"/>).</summary>
        PoissonDisk
    }
}
