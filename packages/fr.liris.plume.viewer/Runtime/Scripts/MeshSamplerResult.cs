using System;
using PLUME.Viewer.Analysis;
using UnityEngine;

namespace PLUME
{
    /// <summary>Values at points sampled uniformly over the triangles of a receiver's mesh.</summary>
    public class MeshSamplerResult : MeshHeatmapValues
    {
        public readonly uint NTriangles;
        public readonly uint NSamples;
        public readonly uint NSamplesMaxPerTriangle;

        public readonly ComputeBuffer TrianglesResolutionBuffer;
        public readonly ComputeBuffer TrianglesSamplesIndexOffsetBuffer;

        public readonly GraphicsBuffer IndexBuffer;
        public readonly int IndexBufferStride;

        public readonly ComputeBuffer SampleValuesBuffer;

        /// <summary>
        /// For each submesh of the sampled mesh, index of its first triangle in the sampled triangles, or -1 when the
        /// submesh is not made of triangles and was not sampled.
        /// </summary>
        public readonly int[] SubMeshFirstTriangle;

        public MeshSamplerResult(uint nTriangles, uint nVertices, uint nSamples, uint nSamplesMaxPerTriangle,
            GraphicsBuffer indexBuffer, int indexBufferStride, GraphicsBuffer vertexBuffer, int vertexBufferStride,
            int vertexBufferPositionOffset, ComputeBuffer sampleValuesBuffer, ComputeBuffer trianglesResolutionBuffer,
            ComputeBuffer trianglesSamplesIndexOffsetBuffer, int[] subMeshFirstTriangle, Mesh sampledMesh)
            : base(nVertices, vertexBuffer, vertexBufferStride, vertexBufferPositionOffset, sampledMesh)
        {
            NTriangles = nTriangles;
            NSamples = nSamples;
            NSamplesMaxPerTriangle = nSamplesMaxPerTriangle;
            IndexBuffer = indexBuffer;
            IndexBufferStride = indexBufferStride;
            SampleValuesBuffer = sampleValuesBuffer;
            TrianglesResolutionBuffer = trianglesResolutionBuffer;
            TrianglesSamplesIndexOffsetBuffer = trianglesSamplesIndexOffsetBuffer;
            SubMeshFirstTriangle = subMeshFirstTriangle;
        }

        /// <summary>
        /// Reads the index buffer back to the CPU. Meshes with more than 65535 vertices use 32-bit indices, so the
        /// buffer must be read at its own index size.
        /// </summary>
        public uint[] ReadIndices()
        {
            var indices = new uint[IndexBuffer.count];

            if (IndexBufferStride == 2)
            {
                var shortIndices = new ushort[IndexBuffer.count];
                IndexBuffer.GetData(shortIndices);
                for (var i = 0; i < shortIndices.Length; ++i)
                    indices[i] = shortIndices[i];
            }
            else
            {
                IndexBuffer.GetData(indices);
            }

            return indices;
        }

        public override void Project(ComputeShader shader, int kernel)
        {
            shader.SetInt("n_triangles", (int)NTriangles);
            shader.SetBuffer(kernel, "index_buffer", IndexBuffer);
            shader.SetInt("index_buffer_stride", IndexBufferStride);
            shader.SetBuffer(kernel, "triangles_resolution_buffer", TrianglesResolutionBuffer);
            shader.SetBuffer(kernel, "triangles_samples_index_offset_buffer", TrianglesSamplesIndexOffsetBuffer);
            shader.SetBuffer(kernel, "samples_value_buffer", SampleValuesBuffer);

            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out var threadGroupSizeY, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(NTriangles / (float)threadGroupSizeX),
                Mathf.CeilToInt(NSamplesMaxPerTriangle / (float)threadGroupSizeY));
        }

        public override MaterialPropertyBlock[] CreatePropertyBlocks(Mesh mesh, MeshHeatmapResult result)
        {
            var trianglesResolutionBuffer = Shader.PropertyToID("triangles_resolution_buffer");
            var trianglesSamplesIndexOffsetBuffer = Shader.PropertyToID("triangles_samples_index_offset_buffer");
            var samplesValueBuffer = Shader.PropertyToID("samples_value_buffer");
            var samplesMinValue = Shader.PropertyToID("samples_min_value");
            var samplesMaxValue = Shader.PropertyToID("samples_max_value");
            var triangleOffset = Shader.PropertyToID("triangle_offset");

            var nSubMeshes = Mathf.Max(1, mesh.subMeshCount);
            var propertyBlocks = new MaterialPropertyBlock[nSubMeshes];

            for (var subMeshIdx = 0; subMeshIdx < nSubMeshes; ++subMeshIdx)
            {
                // Index of the submesh's first triangle in the sampled triangles. Submeshes that are not made of
                // triangles were not sampled and get no block.
                var firstTriangle = subMeshIdx < SubMeshFirstTriangle.Length ? SubMeshFirstTriangle[subMeshIdx] : 0;
                if (firstTriangle < 0)
                    continue;

                var propertyBlock = new MaterialPropertyBlock();
                propertyBlock.SetBuffer(samplesMinValue, result.MinValueBuffer);
                propertyBlock.SetBuffer(samplesMaxValue, result.MaxValueBuffer);
                propertyBlock.SetBuffer(trianglesResolutionBuffer, TrianglesResolutionBuffer);
                propertyBlock.SetBuffer(trianglesSamplesIndexOffsetBuffer, TrianglesSamplesIndexOffsetBuffer);
                propertyBlock.SetBuffer(samplesValueBuffer, SampleValuesBuffer);
                propertyBlock.SetInteger(triangleOffset, firstTriangle);
                propertyBlocks[subMeshIdx] = propertyBlock;
            }

            return propertyBlocks;
        }

        public override (Vector3 Position, float Value)[] ReadPoints()
        {
            var values = new float[NSamples];
            SampleValuesBuffer.GetData(values);
            var vertices = ReadVertexPositions();
            var indices = ReadIndices();

            var trianglesResolution = new uint[NTriangles];
            TrianglesResolutionBuffer.GetData(trianglesResolution);
            var trianglesSamplesIndexOffset = new uint[NTriangles];
            TrianglesSamplesIndexOffsetBuffer.GetData(trianglesSamplesIndexOffset);

            var points = new (Vector3 Position, float Value)[NSamples];
            var pointIdx = 0;

            for (var triangleIdx = 0; triangleIdx < NTriangles; ++triangleIdx)
            {
                var triangleResolution = trianglesResolution[triangleIdx];
                var v0 = vertices[indices[triangleIdx * 3]];
                var v1 = vertices[indices[triangleIdx * 3 + 1]];
                var v2 = vertices[indices[triangleIdx * 3 + 2]];

                // nth triangle formula
                var nSamples = (triangleResolution + 1) * (triangleResolution + 2) / 2u;

                for (var sampleIdx = 0u; sampleIdx < nSamples; sampleIdx++)
                {
                    var weights = SampleIndexToBarycentricWeights(sampleIdx, triangleResolution);
                    points[pointIdx++] = (v0 * weights.x + v1 * weights.y + v2 * weights.z,
                        values[trianglesSamplesIndexOffset[triangleIdx] + sampleIdx]);
                }
            }

            return points;
        }

        private static Vector3 SampleIndexToBarycentricWeights(uint sampleIdx, uint triangleResolution)
        {
            var row = (uint)Math.Ceiling((-3 + Math.Sqrt(8.0 * sampleIdx + 9.0)) / 2.0);
            var col = sampleIdx - row * (row + 1) / 2u;

            var wi = col / (float)triangleResolution;
            var wj = 1 - row / (float)triangleResolution;
            var wk = 1 - (wi + wj);

            return new Vector3(wi, wj, wk);
        }

        public override void Dispose()
        {
            SampleValuesBuffer?.Dispose();
            TrianglesResolutionBuffer?.Dispose();
            TrianglesSamplesIndexOffsetBuffer?.Dispose();
            IndexBuffer?.Dispose();
            base.Dispose();
        }
    }
}
