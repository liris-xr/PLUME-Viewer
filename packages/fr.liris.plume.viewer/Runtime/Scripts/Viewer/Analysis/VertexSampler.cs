using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>One sample at each vertex of a receiver's mesh, its values shown interpolated between the vertices.
    /// </summary>
    public sealed class VertexSampler : SurfaceSampler
    {
        internal const string Kernels = "Shaders/VertexSampler";

        private protected override string ShaderPath => Kernels;

        private static readonly int ValueBufferProperty = Shader.PropertyToID("vertex_value_buffer");

        /// <summary>The vertices of <paramref name="mesh"/>, which need not be readable.</summary>
        internal static VertexSampler Of(Mesh mesh) =>
            (VertexSampler)new VertexSampler().Instantiate(mesh, Vector3.one);

        private protected override void Initialize(Mesh mesh, Vector3 worldScale)
        {
            var readableMesh = MakeReadableMeshCopy(mesh, out _);
            readableMesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            var vertexBuffer = readableMesh.GetVertexBuffer(0);
            SetSamples(Resources.Load<ComputeShader>(Kernels), readableMesh, vertexBuffer, vertexBuffer.count);
        }

        internal override void Project(GraphicsBuffer values, RendererGeometry geometry)
        {
            var (shader, kernel) = ProjectionKernel;
            BindVertices(geometry);
            shader.SetInt("n_vertices", SampleCount);
            shader.SetBuffer(kernel, ValueBufferProperty, values);
            shader.GetKernelThreadGroupSizes(kernel, out var threadGroupSizeX, out _, out _);
            shader.SplitDispatch(kernel, Mathf.CeilToInt(SampleCount / (float)threadGroupSizeX), 1);
        }

        // Vertices are indexed over the whole mesh, so every submesh reads the same values.
        internal override void SetValues(Material material, int subMesh, GraphicsBuffer values)
        {
            material.SetBuffer(ValueBufferProperty, values);
            material.EnableKeyword("_VERTICES");
        }

        internal override Vector3[] ReadPositions() => ReadVertexPositions();
    }
}
