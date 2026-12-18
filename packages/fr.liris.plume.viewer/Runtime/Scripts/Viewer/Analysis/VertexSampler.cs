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
        private static readonly int SamplesValueProperty = Shader.PropertyToID("samples_value_buffer");

        /// <summary>The vertices of <paramref name="mesh"/>, which need not be readable.</summary>
        internal static VertexSampler Of(Mesh mesh) =>
            (VertexSampler)new VertexSampler().Instantiate(mesh, Vector3.one);

        private protected override void Initialize(Mesh mesh, Vector3 worldScale)
        {
            var readableMesh = MakeReadableMeshCopy(mesh, out var subMeshFirstTriangle);
            readableMesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            readableMesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
            var vertexBuffer = readableMesh.GetVertexBuffer(0);
            SetSamples(Resources.Load<ComputeShader>(Kernels), readableMesh, vertexBuffer,
                readableMesh.GetIndexBuffer(), subMeshFirstTriangle, vertexBuffer.count);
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

        // Patches of resolution 1 would hold the vertex values only, for more memory and a slower display than
        // drawing them at the vertices, which interpolates them exactly as well.
        private protected override int[] PatchResolutions(Vector3[] vertices, int[] triangles) => null;

        private protected override string BakeKernel => null;

        private protected override string VertexBakeKernel => "copy_vertices";

        private protected override void BindBakeSource(ComputeShader shader, int kernel, GraphicsBuffer values) =>
            shader.SetBuffer(kernel, SamplesValueProperty, values);

        internal override Vector3[] ReadPositions() => ReadVertexPositions();
    }
}
