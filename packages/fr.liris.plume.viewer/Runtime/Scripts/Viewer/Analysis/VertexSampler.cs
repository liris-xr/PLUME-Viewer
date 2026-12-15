using System.Runtime.InteropServices;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>One sample at each vertex of a receiver's mesh, its values shown interpolated between the vertices.
    /// </summary>
    public sealed class VertexSampler : SurfaceSampler
    {
        internal const string ShaderPath = "Shaders/VertexSampler";

        private static readonly int ValueBufferProperty = Shader.PropertyToID("vertex_value_buffer");

        private VertexSampler(ComputeShader shader, Mesh readableMesh, GraphicsBuffer vertexBuffer)
            : base(shader, readableMesh, vertexBuffer, vertexBuffer.count)
        {
        }

        /// <summary>The vertices of <paramref name="mesh"/>, which need not be readable.</summary>
        public static VertexSampler Of(Mesh mesh)
        {
            var readableMesh = MakeReadableMeshCopy(mesh, out _);
            readableMesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            return new VertexSampler(Resources.Load<ComputeShader>(ShaderPath), readableMesh,
                readableMesh.GetVertexBuffer(0));
        }

        // The bits of a float in a uint, for the projection's atomic compare-and-swap.
        internal override ComputeBuffer NewValues()
        {
            var values = new ComputeBuffer(SampleCount, Marshal.SizeOf(typeof(uint)));
            values.SetData(new uint[SampleCount]);
            return values;
        }

        internal override void Project(ComputeBuffer values, GraphicsBuffer pose, int posePositionOffset)
        {
            var (shader, kernel) = ProjectionKernel;
            BindVertices(pose, posePositionOffset);
            shader.SetInt("n_vertices", SampleCount);
            shader.SetBuffer(kernel, "vertex_value_buffer", values);
            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out _, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(SampleCount / (float)threadGroupSizeX), 1);
        }

        // Vertices are indexed over the whole mesh, so every submesh reads the same values.
        internal override void SetValues(Material material, int subMesh, ComputeBuffer values)
        {
            material.SetBuffer(ValueBufferProperty, values);
            material.EnableKeyword("_VERTICES");
        }

        internal override Vector3[] ReadPositions() => ReadVertexPositions();
    }
}
