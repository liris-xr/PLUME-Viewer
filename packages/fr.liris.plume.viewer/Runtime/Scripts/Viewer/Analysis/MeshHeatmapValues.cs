using System;
using System.Linq;
using System.Runtime.InteropServices;
using JetBrains.Annotations;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>The points of the receivers' meshes a heatmap holds its values at.</summary>
    public enum HeatmapSamplePoints
    {
        /// <summary>Evenly spaced over every triangle: the same resolution everywhere, independent of the mesh.
        /// </summary>
        [InspectorName("Uniform over surfaces")] UniformOverSurfaces,

        /// <summary>The mesh's own vertices: lighter, but only as fine as the mesh.</summary>
        [InspectorName("Mesh vertices")] MeshVertices
    }

    /// <summary>
    /// The values a mesh heatmap accumulates on the mesh of one receiver, at its sample points (see
    /// <see cref="HeatmapSamplePoints"/>), which decide how they are projected, shown and exported.
    /// </summary>
    public abstract class MeshHeatmapValues : IDisposable
    {
        [CanBeNull] public string Name;

        public readonly uint NVertices;

        /// <summary>The rest pose of the mesh, projected unless a skinned pose is bound in its place.</summary>
        public readonly GraphicsBuffer VertexBuffer;

        public readonly int VertexBufferStride;
        public readonly int VertexBufferPositionOffset;

        // Readable copy the buffers belong to: it must outlive them.
        private readonly Mesh _readableMesh;

        protected MeshHeatmapValues(uint nVertices, GraphicsBuffer vertexBuffer, int vertexBufferStride,
            int vertexBufferPositionOffset, Mesh readableMesh)
        {
            NVertices = nVertices;
            VertexBuffer = vertexBuffer;
            VertexBufferStride = vertexBufferStride;
            VertexBufferPositionOffset = vertexBufferPositionOffset;
            _readableMesh = readableMesh;
        }

        /// <summary>
        /// Runs the projection kernel of the sample points over them, the mesh's vertices and transform being bound.
        /// </summary>
        public abstract void Project(ComputeShader shader, int kernel);

        /// <summary>
        /// Blocks drawing the values with the material of the sample points, one per submesh of
        /// <paramref name="mesh"/>, null for a submesh without values.
        /// </summary>
        public abstract MaterialPropertyBlock[] CreatePropertyBlocks(Mesh mesh, MeshHeatmapResult result);

        /// <summary>Reads the values back with their positions in the mesh's space, for exports.</summary>
        public abstract (Vector3 Position, float Value)[] ReadPoints();

        protected Vector3[] ReadVertexPositions()
        {
            var vertices = new byte[VertexBuffer.count * VertexBuffer.stride];
            VertexBuffer.GetData(vertices);

            var positions = new Vector3[VertexBuffer.count];
            for (var i = 0; i < positions.Length; ++i)
            {
                var offset = i * VertexBuffer.stride + VertexBufferPositionOffset;
                positions[i] = new Vector3(BitConverter.ToSingle(vertices, offset),
                    BitConverter.ToSingle(vertices, offset + 4), BitConverter.ToSingle(vertices, offset + 8));
            }

            return positions;
        }

        public virtual void Dispose()
        {
            VertexBuffer?.Dispose();

            if (_readableMesh != null)
                Object.Destroy(_readableMesh);
        }
    }

    /// <summary>Values at the vertices of a receiver's mesh.</summary>
    public sealed class MeshVertexValues : MeshHeatmapValues
    {
        /// <summary>
        /// The value of each vertex, as the bits of a float in a uint for the projection's atomic compare-and-swap.
        /// </summary>
        public readonly ComputeBuffer ValuesBuffer;

        private MeshVertexValues(uint nVertices, GraphicsBuffer vertexBuffer, int vertexBufferPositionOffset,
            Mesh readableMesh) : base(nVertices, vertexBuffer, vertexBuffer.stride, vertexBufferPositionOffset,
            readableMesh)
        {
            ValuesBuffer = new ComputeBuffer((int)nVertices, Marshal.SizeOf(typeof(uint)));
            ValuesBuffer.SetData(new uint[nVertices]);
        }

        /// <summary>Zero values at the vertices of <paramref name="mesh"/>, which need not be readable.</summary>
        public static MeshVertexValues Of(Mesh mesh)
        {
            var readableMesh = MeshSampler.MakeReadableMeshCopy(mesh);
            readableMesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            var vertexBuffer = readableMesh.GetVertexBuffer(0);
            return new MeshVertexValues((uint)vertexBuffer.count, vertexBuffer,
                readableMesh.GetVertexAttributeOffset(VertexAttribute.Position), readableMesh);
        }

        public override void Project(ComputeShader shader, int kernel)
        {
            shader.SetInt("n_vertices", (int)NVertices);
            shader.SetBuffer(kernel, "vertex_value_buffer", ValuesBuffer);
            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out _, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(NVertices / (float)threadGroupSizeX), 1);
        }

        // Vertices are indexed over the whole mesh, so every submesh reads the same values.
        public override MaterialPropertyBlock[] CreatePropertyBlocks(Mesh mesh, MeshHeatmapResult result)
        {
            var block = new MaterialPropertyBlock();
            block.SetBuffer(Shader.PropertyToID("vertex_value_buffer"), ValuesBuffer);
            block.SetBuffer(Shader.PropertyToID("samples_max_value"), result.MaxValueBuffer);
            return Enumerable.Repeat(block, Mathf.Max(1, mesh.subMeshCount)).ToArray();
        }

        public override (Vector3 Position, float Value)[] ReadPoints()
        {
            var values = new float[NVertices];
            ValuesBuffer.GetData(values);
            return ReadVertexPositions().Select((position, i) => (position, values[i])).ToArray();
        }

        public override void Dispose()
        {
            ValuesBuffer.Dispose();
            base.Dispose();
        }
    }
}
