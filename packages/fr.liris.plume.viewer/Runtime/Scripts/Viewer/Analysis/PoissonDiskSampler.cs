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
    /// shown blended between the nearest points.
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

        private protected override string ShaderPath => Kernels;

        private static readonly int PointsBufferProperty = Shader.PropertyToID("points_buffer");
        private static readonly int PointsPositionProperty = Shader.PropertyToID("points_position_buffer");
        private static readonly int PointsCellStartProperty = Shader.PropertyToID("points_cell_start_buffer");
        private static readonly int PointsCellSizeProperty = Shader.PropertyToID("points_cell_size");
        private static readonly int PointsTableSizeProperty = Shader.PropertyToID("points_table_size");
        private static readonly int PointsScaleProperty = Shader.PropertyToID("points_scale");
        private static readonly int SamplesValueProperty = Shader.PropertyToID("samples_value_buffer");
        private static readonly int VertexBufferProperty = Shader.PropertyToID("vertex_buffer");
        private static readonly int VertexBufferStrideProperty = Shader.PropertyToID("vertex_buffer_stride");
        private static readonly int PositionOffsetProperty = Shader.PropertyToID("vertex_buffer_position_offset");

        /// <summary>A sample: a triangle of the mesh and the barycentric weights of its second and third corners.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Point
        {
            public uint Triangle;
            public Vector2 Weights;
        }

        // A clone's samples, see Initialize: for the projection, and for the display, their positions in the rest
        // pose scaled to the world and where each cell of a spatial hash starts in them.
        private GraphicsBuffer _indexBuffer;
        private GraphicsBuffer _points;
        private GraphicsBuffer _positions;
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
            GraphicsBuffer cellStarts = null;

            try
            {
                if (!(Spacing > 0))
                    throw new MeshSamplingException($"Mesh '{mesh.name}' cannot be sampled {Spacing} m apart.");

                readableMeshCopy = MakeReadableMeshCopy(mesh, out _);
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
                cellStarts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, starts.Length, sizeof(uint));
                cellStarts.SetData(starts);

                SetSamples(Resources.Load<ComputeShader>(Kernels), readableMeshCopy, vertexBuffer, sorted.Length);
                _indexBuffer = indexBuffer;
                _points = points;
                _positions = positions;
                _cellStarts = cellStarts;
                _scale = worldScale;
                _cpuPoints = sorted;
            }
            catch (Exception e)
            {
                cellStarts?.Release();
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
        /// Properties of Triangular Meshes"). Deterministic: the same inputs give the same samples.
        /// </summary>
        /// <param name="vertices">The vertices, in metres in the world.</param>
        /// <exception cref="MeshSamplingException">The surface holds more samples than a GPU buffer.</exception>
        internal static Point[] Distribute(Vector3[] vertices, int[] triangles, float spacing, string meshName = "")
        {
            var triangleCount = triangles.Length / 3;

            // Candidates drawn by area: a triangle by its share of the cumulative area, then a point uniform in it.
            var cumulativeArea = new double[triangleCount];
            var area = 0.0;
            for (var t = 0; t < triangleCount; t++)
                cumulativeArea[t] = area += TriangleArea(vertices, triangles, t);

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
                        free[i] = !grid.IsNear(positions[i]);
                    }
                });

                for (var i = 0; i < batchChunks * ChunkSize; i++)
                    if (free[i] && !grid.IsNear(positions[i]))
                        grid.Add(points[i], positions[i]);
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
            private readonly List<int> _next = new();
            private readonly float _spacing;
            private long[] _keys = NewKeys(1 << 12);
            private int[] _heads = new int[1 << 12];
            private int _cells;

            internal SpatialHash(float spacing) => _spacing = spacing;

            /// <summary>Whether a sample kept is closer than the spacing. Safe from several threads between adds.
            /// </summary>
            internal bool IsNear(Vector3 position)
            {
                var cellSize = 2 * _spacing;
                var (x, sx) = Cell(position.x / cellSize);
                var (y, sy) = Cell(position.y / cellSize);
                var (z, sz) = Cell(position.z / cellSize);

                // Its own cell first, where a closer sample most often is.
                if (IsNear(Key(x, y, z), position))
                    return true;
                for (var dx = 0; dx <= 1; dx++)
                for (var dy = 0; dy <= 1; dy++)
                for (var dz = 0; dz <= 1; dz++)
                    if ((dx | dy | dz) != 0 && IsNear(Key(x + dx * sx, y + dy * sy, z + dz * sz), position))
                        return true;
                return false;
            }

            internal void Add(Point point, Vector3 position)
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
                _next.Add(_heads[slot]);
                _heads[slot] = Points.Count - 1;
            }

            private bool IsNear(long key, Vector3 position)
            {
                var slot = Slot(_keys, key);
                if (_keys[slot] == Empty)
                    return false;
                var spacingSquared = _spacing * _spacing;
                for (var sample = _heads[slot]; sample >= 0; sample = _next[sample])
                    if ((_positions[sample] - position).sqrMagnitude < spacingSquared)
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
        /// The samples ordered by the cell of a spatial hash their position falls in, as the display finds them
        /// (<c>MeshHeatmapPoints.shader</c>): their positions, and where each of the hash's entries starts in them,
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

        // As cell_hash in MeshHeatmapPoints.shader (Teschner et al. 2003).
        private static uint CellHash((int X, int Y, int Z) cell, uint tableSize) =>
            unchecked((uint)cell.X * 73856093u ^ (uint)cell.Y * 19349663u ^ (uint)cell.Z * 83492791u) % tableSize;

        private static (int, int, int) CellOf(Vector3 position, float cellSize) =>
            (Mathf.FloorToInt(position.x / cellSize), Mathf.FloorToInt(position.y / cellSize),
                Mathf.FloorToInt(position.z / cellSize));

        // Uniform over the triangle.
        private static Point RandomPoint(System.Random random, int triangle)
        {
            var root = Math.Sqrt(random.NextDouble());
            var u = random.NextDouble();
            return new Point
                { Triangle = (uint)triangle, Weights = new Vector2((float)(root * (1 - u)), (float)(root * u)) };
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
            shader.SetBuffer(kernel, "index_buffer", _indexBuffer);
            shader.SetInt("index_buffer_stride", _indexBuffer.stride);
            shader.SetBuffer(kernel, PointsBufferProperty, _points);
            shader.SetBuffer(kernel, SamplesValueProperty, values);
            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out _, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(SampleCount / (float)threadGroupSizeX), 1);
        }

        // Every submesh finds the samples around its fragments in the same hash, by the rest pose of its vertices.
        internal override void SetValues(Material material, int subMesh, GraphicsBuffer values)
        {
            material.shader = Resources.Load<Shader>("Shaders/MeshHeatmapPoints");
            material.SetBuffer(VertexBufferProperty, VertexBuffer);
            material.SetInteger(VertexBufferStrideProperty, VertexBuffer.stride);
            material.SetInteger(PositionOffsetProperty, VertexPositionOffset);
            material.SetVector(PointsScaleProperty, _scale);
            material.SetBuffer(PointsPositionProperty, _positions);
            material.SetBuffer(PointsCellStartProperty, _cellStarts);
            material.SetFloat(PointsCellSizeProperty, 2 * Spacing);
            material.SetInteger(PointsTableSizeProperty, _cellStarts.count - 1);
            material.SetBuffer(SamplesValueProperty, values);
        }

        internal override Vector3[] ReadPositions()
        {
            var vertices = ReadVertexPositions();
            var indices = ReadIndices(_indexBuffer);
            var triangles = Array.ConvertAll(indices, index => (int)index);
            return Array.ConvertAll(_cpuPoints, point => PositionOf(point, vertices, triangles));
        }

        private protected override void Free()
        {
            _points?.Dispose();
            _positions?.Dispose();
            _cellStarts?.Dispose();
            _indexBuffer?.Dispose();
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
