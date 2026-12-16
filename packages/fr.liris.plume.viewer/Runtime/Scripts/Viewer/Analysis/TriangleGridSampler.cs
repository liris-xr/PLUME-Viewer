using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Samples evenly spaced over every triangle of a receiver's mesh, on a regular grid (Mesh Colors, cf.
    /// http://www.cemyuksel.com/research/meshcolors/): a triangle of resolution r has (r + 1)(r + 2) / 2 samples, r set
    /// by its area in the world for a density. Its values are shown interpolated over each triangle, which only a
    /// geometry shader passes on.
    /// </summary>
    public sealed class TriangleGridSampler : SurfaceSampler
    {
        internal const string ShaderPath = "Shaders/TriangleGridSampler";

        private static readonly int TrianglesResolutionProperty = Shader.PropertyToID("triangles_resolution_buffer");
        private static readonly int TrianglesSamplesIndexOffsetProperty =
            Shader.PropertyToID("triangles_samples_index_offset_buffer");
        private static readonly int SamplesValueProperty = Shader.PropertyToID("samples_value_buffer");
        private static readonly int TriangleOffsetProperty = Shader.PropertyToID("triangle_offset");

        private readonly GraphicsBuffer _indexBuffer;
        private readonly ComputeBuffer _trianglesResolutionBuffer;
        private readonly ComputeBuffer _trianglesSamplesIndexOffsetBuffer;
        private readonly int _maxSamplesPerTriangle;

        // For each submesh of the sampled mesh, index of its first triangle in the sampled triangles, or -1 when the
        // submesh is not made of triangles and was not sampled.
        private readonly int[] _subMeshFirstTriangle;

        private TriangleGridSampler(ComputeShader shader, Mesh readableMesh, GraphicsBuffer vertexBuffer,
            GraphicsBuffer indexBuffer, ComputeBuffer trianglesResolutionBuffer,
            ComputeBuffer trianglesSamplesIndexOffsetBuffer, int sampleCount, int maxSamplesPerTriangle,
            int[] subMeshFirstTriangle) : base(shader, readableMesh, vertexBuffer, sampleCount)
        {
            _indexBuffer = indexBuffer;
            _trianglesResolutionBuffer = trianglesResolutionBuffer;
            _trianglesSamplesIndexOffsetBuffer = trianglesSamplesIndexOffsetBuffer;
            _maxSamplesPerTriangle = maxSamplesPerTriangle;
            _subMeshFirstTriangle = subMeshFirstTriangle;
        }

        private int TriangleCount => _trianglesResolutionBuffer.count;

        /// <summary>
        /// The grid samples of <paramref name="mesh"/>, which need not be readable, for about
        /// <paramref name="samplesPerSquareMeter"/> in the world.
        /// </summary>
        /// <param name="worldScale">Lossy world scale of the object. This is used to take into account any stretching
        /// of meshes that would result in more samples to be generated.</param>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled. Nothing is left allocated.</exception>
        public static TriangleGridSampler Sample(Mesh mesh, float samplesPerSquareMeter, Vector3 worldScale)
        {
            Mesh readableMeshCopy = null;
            GraphicsBuffer vertexBuffer = null;
            GraphicsBuffer indexBuffer = null;
            ComputeBuffer trianglesResolutionBuffer = null;
            ComputeBuffer trianglesSamplesIndexOffsetBuffer = null;

            try
            {
                var shader = Resources.Load<ComputeShader>(ShaderPath);
                using var trianglesMaxResolutionBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));

                readableMeshCopy = MakeReadableMeshCopy(mesh, out var subMeshFirstTriangle);
                readableMeshCopy.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                readableMeshCopy.vertexBufferTarget |= GraphicsBuffer.Target.Raw;

                vertexBuffer = readableMeshCopy.GetVertexBuffer(0);
                var vertexBufferPositionOffset = readableMeshCopy.GetVertexAttributeOffset(VertexAttribute.Position);
                indexBuffer = readableMeshCopy.GetIndexBuffer();

                var nTriangles = (uint)(indexBuffer.count / 3);

                if (nTriangles == 0)
                    throw new MeshSamplingException($"Mesh '{mesh.name}' has no triangles to sample.");

                // Specifically set the initial value to 0 in the buffer to prevent undefined behaviour of InterlockedMax
                trianglesMaxResolutionBuffer.SetData(new uint[] { 0 });

                trianglesResolutionBuffer = new ComputeBuffer((int)nTriangles, Marshal.SizeOf(typeof(uint)));
                trianglesSamplesIndexOffsetBuffer = new ComputeBuffer((int)nTriangles, Marshal.SizeOf(typeof(uint)));

                ComputeTrianglesResolution(shader,
                    worldScale,
                    samplesPerSquareMeter,
                    nTriangles,
                    trianglesResolutionBuffer,
                    trianglesMaxResolutionBuffer,
                    indexBuffer,
                    vertexBuffer,
                    vertexBufferPositionOffset);

                // Counted on the CPU in 64 bits: a 32-bit total silently wraps on large meshes.
                var totalSamples = ComputeTrianglesSamplesIndexOffsets(
                    trianglesResolutionBuffer,
                    trianglesSamplesIndexOffsetBuffer);

                // Sample indices are 32-bit and the values buffer has a maximum size in bytes.
                var maxSamples = Math.Min(SystemInfo.maxGraphicsBufferSize / Marshal.SizeOf(typeof(float)), int.MaxValue);

                if (totalSamples > (ulong)maxSamples)
                {
                    throw new MeshSamplingException(
                        $"Mesh '{mesh.name}' covers about {totalSamples / samplesPerSquareMeter:N0} m² in the world " +
                        $"(scale {worldScale}), which needs {totalSamples:N0} samples at {samplesPerSquareMeter} " +
                        $"samples/m². A GPU buffer holds at most {maxSamples:N0} samples here, about " +
                        $"{maxSamples / samplesPerSquareMeter:N0} m² at this density.");
                }

                var triangleResolutionMaxArr = new uint[1];
                trianglesMaxResolutionBuffer.GetData(triangleResolutionMaxArr);

                return new TriangleGridSampler(shader, readableMeshCopy, vertexBuffer, indexBuffer,
                    trianglesResolutionBuffer, trianglesSamplesIndexOffsetBuffer, (int)totalSamples,
                    (int)GridSampleCount(triangleResolutionMaxArr[0]), subMeshFirstTriangle);
            }
            catch (Exception e)
            {
                trianglesSamplesIndexOffsetBuffer?.Release();
                trianglesResolutionBuffer?.Release();
                indexBuffer?.Release();
                vertexBuffer?.Release();
                if (readableMeshCopy != null)
                    Object.Destroy(readableMeshCopy);

                if (e is MeshSamplingException)
                    throw;

                // Any other failure (unexpected mesh layout, GPU allocation) only concerns this mesh.
                throw new MeshSamplingException($"Mesh '{mesh.name}' could not be sampled: {e.Message}", e);
            }
        }

        // The samples of a triangle of this resolution, as grid_sample_count in SurfaceSamples.cginc.
        private static ulong GridSampleCount(uint resolution)
        {
            return ((ulong)resolution + 1) * ((ulong)resolution + 2) / 2u;
        }

        // The barycentric weights of a sample of a triangle, as grid_sample_weights in SurfaceSamples.cginc.
        private static Vector3 GridSampleWeights(uint sampleIdx, uint triangleResolution)
        {
            var row = (uint)Math.Ceiling((-3 + Math.Sqrt(8.0 * sampleIdx + 9.0)) / 2.0);
            var col = sampleIdx - row * (row + 1) / 2u;

            var wi = col / (float)triangleResolution;
            var wj = 1 - row / (float)triangleResolution;
            var wk = 1 - (wi + wj);

            return new Vector3(wi, wj, wk);
        }

        private static void ComputeTrianglesResolution(
            ComputeShader shader,
            Vector3 worldScale,
            float samplesPerSqMeter,
            uint nTriangles,
            ComputeBuffer trianglesResolutionBuffer,
            ComputeBuffer trianglesMaxResolutionBuffer,
            GraphicsBuffer indexBuffer,
            GraphicsBuffer vertexBuffer,
            int vertexBufferPositionOffset)
        {
            var computeTrianglesResolutionsKernel = shader.FindKernel("compute_triangles_resolution");
            shader.SetVector("scale", worldScale);
            shader.SetInt("n_triangles", (int)nTriangles);
            shader.SetFloat("samples_density", samplesPerSqMeter);
            shader.SetBuffer(computeTrianglesResolutionsKernel, "index_buffer", indexBuffer);
            shader.SetInt("index_buffer_stride", indexBuffer.stride);
            shader.SetBuffer(computeTrianglesResolutionsKernel, "vertex_buffer", vertexBuffer);
            shader.SetInt("vertex_buffer_stride", vertexBuffer.stride);
            shader.SetInt("vertex_buffer_position_offset", vertexBufferPositionOffset);
            shader.SetBuffer(computeTrianglesResolutionsKernel, "triangles_resolution_buffer",
                trianglesResolutionBuffer);
            shader.SetBuffer(computeTrianglesResolutionsKernel, "triangles_max_resolution_buffer",
                trianglesMaxResolutionBuffer);
            shader.GetKernelThreadGroupSizes(computeTrianglesResolutionsKernel, out var threadGroupSize, out _, out _);
            var totalNumberOfGroupsX = Mathf.CeilToInt(nTriangles / (float)threadGroupSize);
            shader.SplitDispatch(computeTrianglesResolutionsKernel, totalNumberOfGroupsX, 1);
        }

        /// <returns>The total number of samples. The offsets are only valid when it fits in 32 bits.</returns>
        private static ulong ComputeTrianglesSamplesIndexOffsets(
            ComputeBuffer trianglesResolutionBuffer,
            ComputeBuffer trianglesSamplesIndexOffsetBuffer)
        {
            // CPU implementation of prefix sum
            var nTriangles = trianglesResolutionBuffer.count;

            var trianglesResolutionArr = new uint[nTriangles];
            trianglesResolutionBuffer.GetData(trianglesResolutionArr);

            var exclusivePrefixSum = new uint[nTriangles];
            var total = 0ul;

            for (var i = 0; i < nTriangles; ++i)
            {
                exclusivePrefixSum[i] = (uint)total;
                total += GridSampleCount(trianglesResolutionArr[i]);
            }

            trianglesSamplesIndexOffsetBuffer.SetData(exclusivePrefixSum);

            // GPU Implementation
            // TODO: implement parallel prefix sum
            // var kernel = shader.FindKernel("compute_triangles_samples_index_offset");
            //
            // shader.SetBuffer(kernel, "triangles_resolution_buffer", trianglesResolutionBuffer);
            // shader.SetBuffer(kernel, "triangles_samples_index_offset_buffer", trianglesSamplesIndexOffsetBuffer);
            // shader.Dispatch(kernel, 1, 1, 1);

            return total;
        }

        internal override ComputeBuffer NewValues()
        {
            var values = new ComputeBuffer(SampleCount, Marshal.SizeOf(typeof(float)));
            var shader = ProjectionKernel.Shader;
            var kernel = shader.FindKernel("clear_samples_value");
            shader.SetInt("n_samples", SampleCount);
            shader.SetBuffer(kernel, "samples_value_buffer", values);
            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSize, out _, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(SampleCount / (float)threadGroupSize), 1);
            return values;
        }

        internal override void Project(ComputeBuffer values, GraphicsBuffer pose, int posePositionOffset)
        {
            var (shader, kernel) = ProjectionKernel;
            BindVertices(pose, posePositionOffset);
            shader.SetInt("n_triangles", TriangleCount);
            shader.SetBuffer(kernel, "index_buffer", _indexBuffer);
            shader.SetInt("index_buffer_stride", _indexBuffer.stride);
            shader.SetBuffer(kernel, "triangles_resolution_buffer", _trianglesResolutionBuffer);
            shader.SetBuffer(kernel, "triangles_samples_index_offset_buffer", _trianglesSamplesIndexOffsetBuffer);
            shader.SetBuffer(kernel, "samples_value_buffer", values);

            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out var threadGroupSizeY, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(TriangleCount / (float)threadGroupSizeX),
                Mathf.CeilToInt(_maxSamplesPerTriangle / (float)threadGroupSizeY));
        }

        // Mesh Colors interpolate the values over each triangle, which only a geometry shader passes on.
        internal override void SetValues(Material material, int subMesh, ComputeBuffer values)
        {
            // Index of the submesh's first triangle in the sampled triangles, -1 when it is not made of triangles and
            // was not sampled. Materials beyond the submesh count draw the last submesh again, as Unity does.
            var firstTriangle = _subMeshFirstTriangle.Length > 0
                ? _subMeshFirstTriangle[Mathf.Min(subMesh, _subMeshFirstTriangle.Length - 1)]
                : 0;
            if (firstTriangle < 0)
                return;

            material.shader = Resources.Load<Shader>("Shaders/MeshHeatmapSamples");
            material.SetBuffer(TrianglesResolutionProperty, _trianglesResolutionBuffer);
            material.SetBuffer(TrianglesSamplesIndexOffsetProperty, _trianglesSamplesIndexOffsetBuffer);
            material.SetBuffer(SamplesValueProperty, values);
            material.SetInteger(TriangleOffsetProperty, firstTriangle);
        }

        internal override Vector3[] ReadPositions()
        {
            var vertices = ReadVertexPositions();
            var indices = ReadIndices(_indexBuffer);
            var trianglesResolution = new uint[TriangleCount];
            _trianglesResolutionBuffer.GetData(trianglesResolution);

            // The samples of each triangle follow those of the triangle before (see
            // ComputeTrianglesSamplesIndexOffsets).
            var positions = new Vector3[SampleCount];
            var pointIdx = 0;

            for (var triangleIdx = 0; triangleIdx < trianglesResolution.Length; ++triangleIdx)
            {
                var triangleResolution = trianglesResolution[triangleIdx];
                var v0 = vertices[indices[triangleIdx * 3]];
                var v1 = vertices[indices[triangleIdx * 3 + 1]];
                var v2 = vertices[indices[triangleIdx * 3 + 2]];
                var nSamples = GridSampleCount(triangleResolution);

                for (var sampleIdx = 0u; sampleIdx < nSamples; sampleIdx++)
                {
                    var weights = GridSampleWeights(sampleIdx, triangleResolution);
                    positions[pointIdx++] = v0 * weights.x + v1 * weights.y + v2 * weights.z;
                }
            }

            return positions;
        }

        public override void Dispose()
        {
            _trianglesResolutionBuffer?.Dispose();
            _trianglesSamplesIndexOffsetBuffer?.Dispose();
            _indexBuffer?.Dispose();
            base.Dispose();
        }
    }

    /// <summary>A mesh that cannot be sampled (no triangles, more samples than one buffer holds, or another failure).</summary>
    public class MeshSamplingException : Exception
    {
        public MeshSamplingException(string message) : base(message)
        {
        }

        public MeshSamplingException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}
