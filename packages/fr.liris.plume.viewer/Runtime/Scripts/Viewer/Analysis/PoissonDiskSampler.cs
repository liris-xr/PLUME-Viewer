using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer
{
    /// <summary>
    /// Blue noise over a receiver's mesh: points no closer than <see cref="Spacing"/> to one another in the world,
    /// about as many per square metre everywhere whatever the triangles, each a triangle and barycentric weights so
    /// that they follow the mesh as it moves or deforms. Sampled on the GPU, other points each time; the sets of the
    /// same spacing share each receiver's samples while one uses them, so that they combine point by point. Its values
    /// are shown blended between the nearest points facing the same way (see <see cref="MeshColorLayout"/>).
    /// </summary>
    public sealed class PoissonDiskSampler : SurfaceSampler
    {
        /// <summary>The least distance between two samples, in metres in the world. Read when the first receiver is
        /// sampled.</summary>
        [Unit("m")] public float Spacing = 0.03f;

        internal const string Kernels = "Shaders/PoissonDiskSampler";

        // Candidates per square of the spacing's side: about 15 per sample kept, enough to nearly fill the surface.
        private const float CandidatesPerSpacingSquared = 10;

        // The trials of a candidate per cell before the last takes each cell's remaining ones in turn: a cell r / √3
        // wide holds about 3 candidates where the surface is flat.
        private const int Trials = 2;

        private const int Phases = 27;
        private const int GroupSize = 64;
        private const int ScanGroupSize = 256;

        // A candidate: its point, its number, its triangle and its mesh.
        private const int CandidateStride = 24;

        // The candidates tested at once, 27 phases of 2^15 buckets: 28 MB with their buckets, whatever the spacing.
        private const int ChunkCandidates = 27 << 15;

        // The display's texels per spacing: the blend, twice the spacing wide, then spans 4 texels.
        private const float TexelsPerSpacing = 2;

        // The largest patch, in texels along a side: a triangle longer than 2048 half spacings is shown coarser.
        private const int MaxPatchResolution = 2048;

        // The samplings of every template of a spacing, by receiver key, while a set uses them.
        private static readonly Dictionary<float, Dictionary<int, SurfaceSampler>> SamplingsBySpacing = new();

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

        /// <summary>The Poisson disk samples of <paramref name="mesh"/>, which need not be readable.</summary>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled. Nothing is left allocated.</exception>
        internal static PoissonDiskSampler Sample(Mesh mesh, float spacing, Vector3 worldScale) =>
            (PoissonDiskSampler)new PoissonDiskSampler { Spacing = spacing }.Instantiate(mesh, worldScale);

        private protected override Dictionary<int, SurfaceSampler> Samplings
        {
            get
            {
                if (!SamplingsBySpacing.TryGetValue(Spacing, out var samplings))
                    SamplingsBySpacing.Add(Spacing, samplings = new Dictionary<int, SurfaceSampler>());
                return samplings;
            }
        }

        /// <summary>The samples, in their display order (see <see cref="ReadPositions"/>), read back.</summary>
        internal Point[] ReadPoints()
        {
            var points = new Point[SampleCount];
            _points.GetData(points);
            return points;
        }

        private protected override void Initialize(Mesh mesh, Vector3 worldScale) =>
            InitializeAll(new SurfaceSampler[] { this }, new[] { mesh }, new[] { worldScale });

        // Every mesh in one pass on the GPU (see PoissonDiskSampler.compute), its dispatches shared: their candidates a
        // chunk at a time, each tested against the samples of its mesh only; then each mesh's samples to its clone.
        private protected override void InitializeAll(IReadOnlyList<SurfaceSampler> clones, IReadOnlyList<Mesh> meshes,
            IReadOnlyList<Vector3> worldScales)
        {
            var count = clones.Count;
            var samplers = new PoissonDiskSampler[count];
            var copies = new Mesh[count];
            var owned = new List<GraphicsBuffer>();
            var temporary = new List<GraphicsBuffer>();

            void Release(GraphicsBuffer buffer)
            {
                temporary.Remove(buffer);
                buffer.Release();
            }

            GraphicsBuffer Temporary(int length, int stride)
            {
                var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, length), stride);
                temporary.Add(buffer);
                return buffer;
            }

            try
            {
                if (!(Spacing > 0))
                    throw new MeshSamplingException($"Mesh '{meshes[0].name}' cannot be sampled {Spacing} m apart.");

                var shader = Resources.Load<ComputeShader>(Kernels);
                var firstVertex = new int[count + 1];
                var firstTriangle = new uint[count + 1];
                var made = MakeReadableMeshCopies(meshes, out var subMeshFirstTriangles);
                Array.Copy(made, copies, count);
                for (var m = 0; m < count; m++)
                {
                    samplers[m] = (PoissonDiskSampler)clones[m];
                    var subMeshFirstTriangle = subMeshFirstTriangles[m];
                    copies[m].indexBufferTarget |= GraphicsBuffer.Target.Raw;
                    copies[m].vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                    var vertexBuffer = copies[m].GetVertexBuffer(0);
                    owned.Add(vertexBuffer);
                    var indexBuffer = copies[m].GetIndexBuffer();
                    owned.Add(indexBuffer);
                    if (indexBuffer.count < 3)
                        throw new MeshSamplingException($"Mesh '{meshes[m].name}' has no triangles to sample.");
                    samplers[m].SetSamples(shader, copies[m], vertexBuffer, indexBuffer, subMeshFirstTriangle, 0);
                    firstVertex[m + 1] = firstVertex[m] + vertexBuffer.count;
                    firstTriangle[m + 1] = firstTriangle[m] + (uint)indexBuffer.count / 3;
                }

                // The meshes' triangles in one list, in the world's scale, with their candidates.
                var triangleCount = (int)firstTriangle[count];
                var positions = Temporary(firstVertex[count], 12);
                var triangles = Temporary(triangleCount, 12);
                var meshFirstTriangle = Temporary(count, sizeof(uint));
                meshFirstTriangle.SetData(firstTriangle, 0, 0, count);
                var triangleStarts = Temporary(triangleCount + 1, sizeof(uint));
                Clear(shader, triangleStarts, 0, triangleCount + 1);
                shader.SetFloat("density", CandidatesPerSpacingSquared / (Spacing * Spacing));
                shader.SetInt("n_meshes", count);
                shader.SetInt("n_triangles", triangleCount);
                shader.SetFloat("inverse_cell_size", Mathf.Sqrt(3) / Spacing);
                shader.SetFloat("radius_squared", Spacing * Spacing);

                void BindBatch(int kernel)
                {
                    Bind(shader, kernel, "batch_positions", positions);
                    Bind(shader, kernel, "batch_triangles", triangles);
                    shader.SetBuffer(kernel, "mesh_first_triangle", meshFirstTriangle);
                    Bind(shader, kernel, "triangle_start", triangleStarts);
                }

                var gather = shader.FindKernel("gather_triangles");
                BindBatch(gather);
                for (var m = 0; m < count; m++)
                {
                    samplers[m].BindMesh(shader, gather, worldScales[m]);
                    shader.SetInt("first_vertex", firstVertex[m]);
                    shader.SetInt("first_triangle", (int)firstTriangle[m]);
                    var meshTriangles = (int)(firstTriangle[m + 1] - firstTriangle[m]);
                    shader.SetInt("n_mesh_triangles", meshTriangles);
                    Dispatch(shader, gather, meshTriangles);
                }

                Scan(shader, triangleStarts, triangleCount + 1, Temporary);
                var read = new uint[count + 1];
                triangleStarts.GetData(read, 0, triangleCount, 1);
                if (read[0] > int.MaxValue)
                    throw new MeshSamplingException(
                        $"Meshes covering about {read[0] / CandidatesPerSpacingSquared * Spacing * Spacing:N0} m² in " +
                        $"the world are too large to sample {Spacing} m apart: sample them further apart.");
                var candidateCount = (int)read[0];

                // The chunks' candidates and buckets, the same buffers for each.
                var chunkSize = Math.Min(candidateCount, ChunkCandidates);
                var maxBucketsPerPhase = Mathf.NextPowerOfTwo((chunkSize + Phases - 1) / Phases);
                var candidates = Temporary(chunkSize, CandidateStride);
                var bucketStarts = Temporary(maxBucketsPerPhase * Phases + 1, sizeof(uint));
                var bucketFill = Temporary(maxBucketsPerPhase * Phases, sizeof(uint));
                var keptCount = Temporary(2, sizeof(uint));
                // The samples kept, grown as needed, and their grid, rebuilt after each chunk but the last.
                var keptIds = Temporary(candidateCount / 8 + 1024, sizeof(uint));
                var keptStarts = Temporary(1, sizeof(uint));
                var keptFill = Temporary(1, sizeof(uint));
                var keptSorted = Temporary(1, CandidateStride);
                var kept = 0;
                var gridded = 0;

                var kernels = new[]
                {
                    "cell_counts", "place_candidates", "select_samples", "count_kept", "append_kept", "kept_cells",
                    "place_kept", "mesh_count", "mesh_scatter", "hash_count", "hash_place"
                }.ToDictionary(name => name, shader.FindKernel);
                foreach (var kernel in kernels.Values)
                    BindBatch(kernel);

                for (var first = 0; first < candidateCount; first += chunkSize)
                {
                    var chunk = Math.Min(chunkSize, candidateCount - first);
                    var bucketsPerPhase = Mathf.NextPowerOfTwo((chunk + Phases - 1) / Phases);
                    var buckets = bucketsPerPhase * Phases;
                    shader.SetInt("first_candidate", first);
                    shader.SetInt("n_candidates", chunk);
                    shader.SetInt("buckets_per_phase", bucketsPerPhase);
                    shader.SetInt("n_kept", gridded);
                    shader.SetInt("kept_buckets", Mathf.NextPowerOfTwo(Math.Max(1, gridded)));
                    foreach (var kernel in kernels.Values)
                    {
                        Bind(shader, kernel, "bucket_start", bucketStarts);
                        shader.SetBuffer(kernel, "bucket_fill", bucketFill);
                        shader.SetBuffer(kernel, "candidates", candidates);
                        shader.SetBuffer(kernel, "kept_count", keptCount);
                        shader.SetBuffer(kernel, "kept_ids", keptIds);
                        Bind(shader, kernel, "kept_start", keptStarts);
                        shader.SetBuffer(kernel, "kept_fill", keptFill);
                        Bind(shader, kernel, "kept_sorted", keptSorted);
                    }

                    Clear(shader, bucketStarts, 0, buckets + 1);
                    Clear(shader, bucketFill, 0, buckets);
                    Dispatch(shader, kernels["cell_counts"], chunk);
                    Scan(shader, bucketStarts, buckets + 1, Temporary);
                    Dispatch(shader, kernels["place_candidates"], chunk);
                    Clear(shader, bucketFill, 0, buckets);

                    for (var trial = 0; trial <= Trials; trial++)
                    {
                        shader.SetInt("trial", trial);
                        shader.SetInt("sweep", trial == Trials ? 1 : 0);
                        for (var phase = 0; phase < Phases; phase++)
                        {
                            shader.SetInt("phase", phase);
                            Dispatch(shader, kernels["select_samples"], bucketsPerPhase);
                        }
                    }

                    keptCount.SetData(new[] { 0u, (uint)kept });
                    Dispatch(shader, kernels["count_kept"], chunk);
                    keptCount.GetData(read, 0, 0, 1);
                    var keptNow = kept + (int)read[0];
                    if (keptNow > keptIds.count)
                    {
                        var grown = Temporary(Math.Max(keptNow, 2 * keptIds.count), sizeof(uint));
                        Copy(shader, keptIds, grown, kept);
                        Release(keptIds);
                        keptIds = grown;
                        shader.SetBuffer(kernels["append_kept"], "kept_ids", keptIds);
                    }

                    Dispatch(shader, kernels["append_kept"], chunk);
                    kept = keptNow;
                    if (first + chunk >= candidateCount)
                        break;

                    // The grid of the samples kept so far, for the next chunks.
                    var keptBuckets = Mathf.NextPowerOfTwo(kept);
                    if (keptBuckets > keptFill.count || kept > keptSorted.count)
                    {
                        Release(keptStarts);
                        Release(keptFill);
                        Release(keptSorted);
                        keptStarts = Temporary(keptBuckets + 1, sizeof(uint));
                        keptFill = Temporary(keptBuckets, sizeof(uint));
                        keptSorted = Temporary(kept, CandidateStride);
                    }

                    gridded = kept;
                    shader.SetInt("n_kept", kept);
                    shader.SetInt("kept_buckets", keptBuckets);
                    foreach (var name in new[] { "kept_cells", "place_kept" })
                    {
                        shader.SetBuffer(kernels[name], "kept_ids", keptIds);
                        Bind(shader, kernels[name], "kept_start", keptStarts);
                        shader.SetBuffer(kernels[name], "kept_fill", keptFill);
                        Bind(shader, kernels[name], "kept_sorted", keptSorted);
                    }

                    Clear(shader, keptStarts, 0, keptBuckets + 1);
                    Clear(shader, keptFill, 0, keptBuckets);
                    Dispatch(shader, kernels["kept_cells"], kept);
                    Scan(shader, keptStarts, keptBuckets + 1, Temporary);
                    Dispatch(shader, kernels["place_kept"], kept);
                }

                // Grouped by mesh, each mesh's then ordered by the bake's hash grid, cells twice the spacing wide
                // (MeshColorBake.compute).
                var meshStarts = Temporary(count + 1, sizeof(uint));
                var meshFill = Temporary(count, sizeof(uint));
                var meshIds = Temporary(kept, sizeof(uint));
                Clear(shader, meshStarts, 0, count + 1);
                Clear(shader, meshFill, 0, count);
                shader.SetInt("n_kept", kept);
                foreach (var name in new[] { "mesh_count", "mesh_scatter", "hash_count", "hash_place" })
                {
                    shader.SetBuffer(kernels[name], "kept_ids", keptIds);
                    Bind(shader, kernels[name], "mesh_start", meshStarts);
                    shader.SetBuffer(kernels[name], "mesh_fill", meshFill);
                    shader.SetBuffer(kernels[name], "mesh_ids", meshIds);
                }

                Dispatch(shader, kernels["mesh_count"], kept);
                Scan(shader, meshStarts, count + 1, Temporary);
                Dispatch(shader, kernels["mesh_scatter"], kept);
                meshStarts.GetData(read);

                shader.SetFloat("points_inverse_radius", 1 / (2 * Spacing));
                for (var m = 0; m < count; m++)
                {
                    var sampleCount = (int)(read[m + 1] - read[m]);
                    var tableSize = 2 * sampleCount + 1;
                    var points = Owned(sampleCount, Marshal.SizeOf<Point>());
                    var pointPositions = Owned(sampleCount, 12);
                    var normals = Owned(sampleCount, 12);
                    var cellStarts = Owned(tableSize + 1, sizeof(uint));
                    var cellFill = Temporary(tableSize, sizeof(uint));
                    Clear(shader, cellStarts, 0, tableSize + 1);
                    Clear(shader, cellFill, 0, tableSize);
                    shader.SetInt("points_table_size", tableSize);
                    shader.SetInt("first_sample", (int)read[m]);
                    shader.SetInt("n_samples", sampleCount);
                    shader.SetInt("first_triangle", (int)firstTriangle[m]);
                    Bind(shader, kernels["hash_count"], "cell_start", cellStarts);
                    Dispatch(shader, kernels["hash_count"], sampleCount);
                    Scan(shader, cellStarts, tableSize + 1, Temporary);
                    var place = kernels["hash_place"];
                    samplers[m].BindMesh(shader, place, worldScales[m]);
                    Bind(shader, place, "cell_start", cellStarts);
                    shader.SetBuffer(place, "cell_fill", cellFill);
                    shader.SetBuffer(place, "sorted_points", points);
                    shader.SetBuffer(place, "sorted_positions", pointPositions);
                    shader.SetBuffer(place, "sorted_normals", normals);
                    Dispatch(shader, place, sampleCount);

                    var sampler = samplers[m];
                    sampler.SampleCount = sampleCount;
                    sampler._points = points;
                    sampler._positions = pointPositions;
                    sampler._normals = normals;
                    sampler._cellStarts = cellStarts;
                    sampler._scale = worldScales[m];
                }
            }
            catch (Exception e)
            {
                foreach (var buffer in owned)
                    buffer.Release();
                foreach (var copy in copies)
                {
                    if (copy != null)
                        Object.Destroy(copy);
                }

                if (e is MeshSamplingException)
                    throw;

                throw new MeshSamplingException($"Meshes could not be sampled: {e.Message}", e);
            }
            finally
            {
                foreach (var buffer in temporary)
                    buffer.Release();
            }

            GraphicsBuffer Owned(int length, int stride)
            {
                var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, length), stride);
                owned.Add(buffer);
                return buffer;
            }
        }

        // Binds a mesh's rest pose, as MeshData.cginc declares it, and its scale in the world.
        private void BindMesh(ComputeShader shader, int kernel, Vector3 worldScale)
        {
            shader.SetBuffer(kernel, "vertex_buffer", VertexBuffer);
            shader.SetInt("vertex_buffer_stride", VertexBuffer.stride);
            shader.SetInt("vertex_buffer_position_offset", VertexPositionOffset);
            shader.SetInt("vertex_buffer_normal_offset", VertexNormalOffset);
            shader.SetBuffer(kernel, "index_buffer", IndexBuffer);
            shader.SetInt("index_buffer_stride", IndexBuffer.stride);
            shader.SetVector("scale", worldScale);
        }

        // A buffer under its read-only name and the one its maker writes it by (PoissonDiskSampler.compute).
        private static void Bind(ComputeShader shader, int kernel, string name, GraphicsBuffer buffer)
        {
            shader.SetBuffer(kernel, name, buffer);
            var written = name switch
            {
                "batch_positions" => "batch_positions_out",
                "batch_triangles" => "batch_triangles_out",
                "kept_sorted" => "kept_sorted_out",
                _ => name.Replace("_start", "_tally")
            };
            shader.SetBuffer(kernel, written, buffer);
        }

        private static void Dispatch(ComputeShader shader, int kernel, int threads)
        {
            if (threads > 0)
                shader.SplitDispatch(kernel, (threads + GroupSize - 1) / GroupSize, 1);
        }

        private static void Clear(ComputeShader shader, GraphicsBuffer buffer, uint value, int count)
        {
            var kernel = shader.FindKernel("clear");
            shader.SetBuffer(kernel, "clear_target", buffer);
            shader.SetInt("clear_count", count);
            shader.SetInt("clear_value", (int)value);
            Dispatch(shader, kernel, count);
        }

        // The first values of a buffer into another.
        private static void Copy(ComputeShader shader, GraphicsBuffer source, GraphicsBuffer destination, int count)
        {
            var kernel = shader.FindKernel("copy");
            shader.SetBuffer(kernel, "scan_buffer", source);
            shader.SetBuffer(kernel, "clear_target", destination);
            shader.SetInt("clear_count", count);
            Dispatch(shader, kernel, count);
        }

        // An exclusive prefix sum of the first count values, in place: blocks scanned, their sums scanned likewise,
        // then added.
        private static void Scan(ComputeShader shader, GraphicsBuffer buffer, int count,
            Func<int, int, GraphicsBuffer> temporaryBuffer)
        {
            var blocks = (count + ScanGroupSize - 1) / ScanGroupSize;
            var sums = temporaryBuffer(blocks, sizeof(uint));
            var scanBlocks = shader.FindKernel("scan_blocks");
            shader.SetInt("scan_count", count);
            shader.SetBuffer(scanBlocks, "scan_buffer", buffer);
            shader.SetBuffer(scanBlocks, "scan_sums", sums);
            shader.SplitDispatch(scanBlocks, blocks, 1);
            if (blocks == 1)
                return;

            Scan(shader, sums, blocks, temporaryBuffer);
            var scanAdd = shader.FindKernel("scan_add");
            shader.SetInt("scan_count", count);
            shader.SetBuffer(scanAdd, "scan_buffer", buffer);
            shader.SetBuffer(scanAdd, "scan_sums", sums);
            shader.SplitDispatch(scanAdd, blocks, 1);
        }

        internal static Vector3 PositionOf(Point point, Vector3[] vertices, int[] triangles)
        {
            var t = (int)point.Triangle * 3;
            var v0 = vertices[triangles[t]];
            return v0 + (vertices[triangles[t + 1]] - v0) * point.Weights.x +
                   (vertices[triangles[t + 2]] - v0) * point.Weights.y;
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
            return Array.ConvertAll(ReadPoints(), point => PositionOf(point, vertices, triangles));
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
