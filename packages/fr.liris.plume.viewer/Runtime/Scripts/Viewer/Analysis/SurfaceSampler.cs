using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Viewer
{
    /// <summary>
    /// Where a <see cref="SpatialValues"/> keeps its values: one per object (see <see cref="ObjectSampler"/>), or one
    /// per sample of the receivers' meshes (see <see cref="SurfaceSampler"/>). Both kinds take the same operations.
    /// </summary>
    public abstract class Sampler
    {
        private protected Sampler()
        {
        }

        /// <summary>New values, none added yet, kept as this sampler places them.</summary>
        /// <exception cref="AddonException">This GPU cannot add values at these sample points.</exception>
        internal abstract ValueStore CreateStore();
    }

    /// <summary>
    /// Where a <see cref="SpatialValues"/> keeps its values on the receivers' meshes, e.g.
    /// <c>new TriangleGridSampler { Density = 1000 }</c>: its public fields are its parameters. The instance given is a
    /// template, cloned for each receiver's mesh the first time values reach it; the sets made with the same instance
    /// (or Poisson disk samplers of the same spacing) share each receiver's samples, and only they combine (see
    /// <see cref="SpatialValues.Add(SpatialValues)"/>). A clone holds one receiver's samples and the kernel adding to
    /// them, bakes values at them for display (see <see cref="Bake"/>) and exports them. It holds no values: each set
    /// keeps its own, one per sample (see <see cref="MeshHeatmapValues"/>). Its kernels find the samples with
    /// <c>SurfaceSamples.cginc</c>.
    /// </summary>
    public abstract class SurfaceSampler : Sampler, IDisposable
    {
        private const string ProjectionKernelName = "project";

        // The receiver's vertices and their matrix, as SurfaceSamples.cginc and MeshData.cginc declare them.
        private static readonly int VertexBufferProperty = Shader.PropertyToID("vertex_buffer");
        private static readonly int VertexBufferStrideProperty = Shader.PropertyToID("vertex_buffer_stride");
        private static readonly int PositionOffsetProperty = Shader.PropertyToID("vertex_buffer_position_offset");
        private static readonly int NormalOffsetProperty = Shader.PropertyToID("vertex_buffer_normal_offset");
        private static readonly int ModelMatrixProperty = Shader.PropertyToID("model_mtx");
        private static readonly int ModelInverseProperty = Shader.PropertyToID("model_inverse_mtx");
        private static readonly int IndexBufferProperty = Shader.PropertyToID("index_buffer");
        private static readonly int IndexBufferStrideProperty = Shader.PropertyToID("index_buffer_stride");
        private static readonly int VertexValuesProperty = Shader.PropertyToID("vertex_values");
        private static readonly int VertexCountProperty = Shader.PropertyToID("n_vertices");
        private static readonly int VertexValueBufferProperty = Shader.PropertyToID("vertex_value_buffer");
        private static readonly int TriangleOffsetProperty = Shader.PropertyToID("triangle_offset");

        /// <summary>The rest pose of the mesh, where the samples are made and exported from.</summary>
        private protected GraphicsBuffer VertexBuffer;

        private protected int VertexPositionOffset;

        /// <summary>The triangles of the rest pose, every triangle submesh's in one list, read raw.</summary>
        private protected GraphicsBuffer IndexBuffer;

        /// <summary>Where a vertex holds its normal in <see cref="VertexBuffer"/>, -1 when not as three floats.
        /// </summary>
        private protected int VertexNormalOffset;

        // For each submesh of the sampled mesh, the index of its first triangle in IndexBuffer, or -1 when it is not
        // made of triangles and was not sampled.
        private int[] _subMeshFirstTriangle;

        // How values at the samples are shown, made the first time they are (see Layout).
        private MeshColorLayout _layout;
        private bool _hasLayout;

        // Readable copy the buffers belong to: it must outlive them.
        private Mesh _readableMesh;

        // On a template, its clones by receiver key (see SampleFor); on a clone, where it is kept and its key, and how
        // many sets use its samples, freed after the last.
        private Dictionary<int, SurfaceSampler> _clones = new();
        private Dictionary<int, SurfaceSampler> _samplings;
        private int _key;
        private int _users = 1;

        private protected SurfaceSampler()
        {
        }

        /// <summary>How many samples, and so values, the mesh has.</summary>
        internal int SampleCount { get; private protected set; }

        /// <summary>How many vertices the mesh has, as the geometry projected on must.</summary>
        internal int VertexCount => VertexBuffer.count;

        /// <summary>
        /// The kernel adding a projection or a region to the samples (see <see cref="Project"/>), for
        /// <see cref="HeatmapProjection"/> to bind them and the receiver to, as <c>SurfaceSamples.cginc</c> declares
        /// them.
        /// </summary>
        internal (ComputeShader Shader, int Kernel) ProjectionKernel { get; private set; }

        /// <summary>The compute shader of the sampler's kernels, in Resources.</summary>
        private protected abstract string ShaderPath { get; }

        internal override ValueStore CreateStore()
        {
            var shader = Resources.Load<ComputeShader>(ShaderPath);
            if (!SystemInfo.supportsComputeShaders || shader == null || !shader.HasKernel(ProjectionKernelName) ||
                !shader.IsSupported(shader.FindKernel(ProjectionKernelName)))
                throw new AddonException(
                    "This GPU can't run the heatmap projection (compute shader missing or unsupported).");
            return new SampleValues(this);
        }

        /// <summary>
        /// On a template, the samples of each receiver it shares, by receiver key (see <see cref="SampleFor"/>): its
        /// own, or those of every template of the same parameters while a set uses them. Only the sets sharing them
        /// combine (see <see cref="SharesSamples"/>).
        /// </summary>
        private protected virtual Dictionary<int, SurfaceSampler> Samplings => _clones;

        /// <summary>Whether the sets of this template and of <paramref name="other"/> keep their values at the same
        /// samples, and so combine point by point.</summary>
        internal bool SharesSamples(SurfaceSampler other) => Samplings == other.Samplings;

        /// <summary>
        /// The samples of a receiver's mesh, by the key of the receiver and its mesh: those an earlier set of this
        /// template, or of one sharing its samples, made, else a new clone sampling it; the set disposes them once done.
        /// </summary>
        /// <param name="worldScale">The lossy scale of the receiver in the world, e.g. where a density is kept.</param>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled. Nothing is left allocated.</exception>
        internal SurfaceSampler SampleFor(int key, Mesh mesh, Vector3 worldScale) =>
            SampleAll(new[] { (key, mesh, worldScale) })[0];

        /// <summary>
        /// The samples of several receivers' meshes, as <see cref="SampleFor"/> gives each, those not sampled yet
        /// sampled together (see <see cref="InitializeAll"/>).
        /// </summary>
        /// <param name="receivers">Each receiver's key, distinct, its mesh and its lossy scale in the world.</param>
        /// <exception cref="MeshSamplingException">A mesh cannot be sampled. Nothing is left allocated or retained.
        /// </exception>
        internal SurfaceSampler[] SampleAll(IReadOnlyList<(int Key, Mesh Mesh, Vector3 WorldScale)> receivers)
        {
            var samplings = Samplings;
            var clones = new SurfaceSampler[receivers.Count];
            var fresh = new List<int>();
            for (var i = 0; i < receivers.Count; i++)
            {
                if (samplings.TryGetValue(receivers[i].Key, out var clone))
                {
                    clones[i] = clone.Retain();
                    continue;
                }

                clones[i] = (SurfaceSampler)MemberwiseClone();
                clones[i]._clones = null;
                clones[i]._users = 1;
                fresh.Add(i);
            }

            try
            {
                if (fresh.Count > 0)
                    clones[fresh[0]].InitializeAll(fresh.Select(i => clones[i]).ToList(),
                        fresh.Select(i => receivers[i].Mesh).ToList(),
                        fresh.Select(i => receivers[i].WorldScale).ToList());
            }
            catch
            {
                for (var i = 0; i < clones.Length; i++)
                {
                    if (!fresh.Contains(i))
                        clones[i].Dispose();
                }

                throw;
            }

            foreach (var i in fresh)
            {
                clones[i]._samplings = samplings;
                clones[i]._key = receivers[i].Key;
                samplings.Add(receivers[i].Key, clones[i]);
            }

            return clones;
        }

        /// <summary>The same samples, for one more set; it disposes them once done.</summary>
        internal SurfaceSampler Retain()
        {
            _users++;
            return this;
        }

        /// <summary>A clone of this template holding the samples of <paramref name="mesh"/>, its only user the
        /// caller.</summary>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled. Nothing is left allocated.</exception>
        private protected SurfaceSampler Instantiate(Mesh mesh, Vector3 worldScale)
        {
            var clone = (SurfaceSampler)MemberwiseClone();
            clone._clones = null;
            clone._users = 1;
            clone.Initialize(mesh, worldScale);
            return clone;
        }

        /// <summary>Samples <paramref name="mesh"/> on a clone, ending with <see cref="SetSamples"/>.</summary>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled. Nothing is left allocated.</exception>
        private protected abstract void Initialize(Mesh mesh, Vector3 worldScale);

        /// <summary>Samples several meshes, each on its clone, one after the other unless a sampler does better.
        /// </summary>
        /// <exception cref="MeshSamplingException">A mesh cannot be sampled. Nothing is left allocated.</exception>
        private protected virtual void InitializeAll(IReadOnlyList<SurfaceSampler> clones, IReadOnlyList<Mesh> meshes,
            IReadOnlyList<Vector3> worldScales)
        {
            for (var i = 0; i < clones.Count; i++)
            {
                try
                {
                    clones[i].Initialize(meshes[i], worldScales[i]);
                }
                catch
                {
                    for (var made = 0; made < i; made++)
                        clones[made].Free();
                    throw;
                }
            }
        }

        /// <param name="shader">The sampler's kernels, among which "project" adds a projection or a region.</param>
        /// <param name="readableMesh">The copy of <see cref="MakeReadableMeshCopy"/>, which the sampler then owns.
        /// </param>
        /// <param name="indexBuffer">Its index buffer, read raw.</param>
        private protected void SetSamples(ComputeShader shader, Mesh readableMesh, GraphicsBuffer vertexBuffer,
            GraphicsBuffer indexBuffer, int[] subMeshFirstTriangle, int sampleCount)
        {
            ProjectionKernel = (shader, shader.FindKernel(ProjectionKernelName));
            _readableMesh = readableMesh;
            VertexBuffer = vertexBuffer;
            IndexBuffer = indexBuffer;
            _subMeshFirstTriangle = subMeshFirstTriangle;
            VertexPositionOffset = readableMesh.GetVertexAttributeOffset(VertexAttribute.Position);
            VertexNormalOffset = readableMesh.HasVertexAttribute(VertexAttribute.Normal) &&
                                 readableMesh.GetVertexAttributeStream(VertexAttribute.Normal) == 0 &&
                                 readableMesh.GetVertexAttributeFormat(VertexAttribute.Normal) ==
                                 VertexAttributeFormat.Float32
                ? readableMesh.GetVertexAttributeOffset(VertexAttribute.Normal)
                : -1;
            SampleCount = sampleCount;
        }

        /// <summary>New values at the samples, all 0, a float each.</summary>
        internal GraphicsBuffer NewValues()
        {
            var values = new GraphicsBuffer(GraphicsBuffer.Target.Structured, SampleCount, sizeof(float));
            SampleValues.Clear(values);
            return values;
        }

        /// <summary>
        /// Adds to <paramref name="values"/> what the projection or region bound to <see cref="ProjectionKernel"/>
        /// gives the samples.
        /// </summary>
        /// <param name="geometry">The receiver's vertices as Unity draws them, as many as the mesh's.</param>
        internal abstract void Project(GraphicsBuffer values, RendererGeometry geometry);

        /// <summary>
        /// How values at the samples are shown: their patches in a texture (see <see cref="MeshColorLayout"/>), or null
        /// to show them at the vertices: samples at the vertices, or a mesh whose triangles are finer than its samples.
        /// Made the first time values are baked, from the rest pose.
        /// </summary>
        /// <exception cref="MeshSamplingException">The patches do not fit in a texture.</exception>
        internal MeshColorLayout Layout
        {
            get
            {
                if (_hasLayout)
                    return _layout;

                var vertices = _readableMesh.vertices;
                var triangles = _readableMesh.triangles;
                var resolutions = PatchResolutions(vertices, triangles);
                _layout = resolutions == null
                    ? null
                    : new MeshColorLayout(vertices, triangles, resolutions, _readableMesh.name);
                _hasLayout = true;
                return _layout;
            }
        }

        /// <summary>
        /// The finest resolution of each triangle's patch (see <c>MeshColors.cginc</c>), a power of two; null to show
        /// the values at the vertices.
        /// </summary>
        /// <param name="vertices">The rest pose.</param>
        private protected abstract int[] PatchResolutions(Vector3[] vertices, int[] triangles);

        /// <summary>The suffix of the kernels of <c>MeshColorBake.compute</c> reading the samples into patches, e.g.
        /// "grid" for <c>bake_grid</c>.</summary>
        private protected abstract string BakeSource { get; }

        /// <summary>The kernel of <c>MeshColorBake.compute</c> baking the values at the vertices, without patches.
        /// </summary>
        private protected virtual string VertexBakeKernel => "gather_vertices";

        /// <summary>Binds what the kernels of <see cref="BakeSource"/>, or <see cref="VertexBakeKernel"/> at the
        /// vertices, read of the samples and their values.</summary>
        private protected abstract void BindBakeSource(ComputeShader shader, int kernel, GraphicsBuffer values);

        /// <summary>
        /// Bakes <paramref name="values"/> into <paramref name="baked"/> for display, making its texture or vertex
        /// values the first time: on the GPU, without waiting. They are the display's only: exports and statistics
        /// read the values.
        /// </summary>
        /// <exception cref="MeshSamplingException">The patches do not fit in a texture.</exception>
        internal void Bake(GraphicsBuffer values, BakedValues baked)
        {
            var layout = Layout;
            if (layout != null)
            {
                layout.Bake(this, BakeSource, values, baked);
                return;
            }

            var shader = MeshColorLayout.BakeShader;
            var kernel = shader.FindKernel(VertexBakeKernel);
            BindBake(shader, kernel, values);
            baked.VertexValues ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, VertexCount, sizeof(float));
            shader.SetBuffer(kernel, VertexValuesProperty, baked.VertexValues);
            shader.SetInt(VertexCountProperty, VertexCount);
            shader.SplitDispatch(kernel, (VertexCount + 63) / 64, 1);
        }

        /// <summary>Binds the rest pose and the samples and their values to a kernel of <c>MeshColorBake.compute</c>.
        /// </summary>
        internal void BindBake(ComputeShader shader, int kernel, GraphicsBuffer values)
        {
            shader.SetBuffer(kernel, VertexBufferProperty, VertexBuffer);
            shader.SetInt(VertexBufferStrideProperty, VertexBuffer.stride);
            shader.SetInt(PositionOffsetProperty, VertexPositionOffset);
            shader.SetInt(NormalOffsetProperty, VertexNormalOffset);
            shader.SetBuffer(kernel, IndexBufferProperty, IndexBuffer);
            shader.SetInt(IndexBufferStrideProperty, IndexBuffer.stride);
            BindBakeSource(shader, kernel, values);
        }

        /// <summary>
        /// Gives <paramref name="material"/>, of <c>Hidden/PLUME/MeshHeatmap</c>, what draws the values of a submesh
        /// baked in <paramref name="baked"/>; false when the submesh has none, not being made of triangles.
        /// </summary>
        internal bool SetDisplay(Material material, int subMesh, BakedValues baked)
        {
            // Materials beyond the submesh count draw the last submesh again, as Unity does.
            var firstTriangle = _subMeshFirstTriangle.Length > 0
                ? _subMeshFirstTriangle[Mathf.Min(subMesh, _subMeshFirstTriangle.Length - 1)]
                : 0;
            if (firstTriangle < 0)
                return false;

            if (baked.VertexValues != null)
            {
                material.SetBuffer(VertexValueBufferProperty, baked.VertexValues);
                material.EnableKeyword("_VERTICES");
                return true;
            }

            // SV_PrimitiveID restarts at 0 for every submesh drawn.
            material.SetInteger(TriangleOffsetProperty, firstTriangle);
            material.SetBuffer(VertexBufferProperty, VertexBuffer);
            material.SetInteger(VertexBufferStrideProperty, VertexBuffer.stride);
            material.SetInteger(PositionOffsetProperty, VertexPositionOffset);
            Layout.Bind(material, baked);
            material.EnableKeyword("_MESH_COLORS");
            return true;
        }

        /// <summary>The position of each sample in the mesh's space, in the order of its values, for exports.</summary>
        internal abstract Vector3[] ReadPositions();

        /// <summary>Binds a receiver's vertices and the matrix placing them to a kernel, as <c>MeshData.cginc</c> and
        /// <c>SurfaceSamples.cginc</c> declare them.</summary>
        internal static void BindVertices(ComputeShader shader, int kernel, RendererGeometry geometry)
        {
            shader.SetBuffer(kernel, VertexBufferProperty, geometry.Vertices);
            shader.SetInt(VertexBufferStrideProperty, geometry.Vertices.stride);
            shader.SetInt(PositionOffsetProperty, geometry.PositionOffset);
            shader.SetInt(NormalOffsetProperty, geometry.NormalOffset);
            shader.SetMatrix(ModelMatrixProperty, geometry.LocalToWorld);
            shader.SetMatrix(ModelInverseProperty, geometry.LocalToWorld.inverse);
        }

        private protected void BindVertices(RendererGeometry geometry) =>
            BindVertices(ProjectionKernel.Shader, ProjectionKernel.Kernel, geometry);

        private protected Vector3[] ReadVertexPositions()
        {
            var vertices = new byte[VertexBuffer.count * VertexBuffer.stride];
            VertexBuffer.GetData(vertices);

            var positions = new Vector3[VertexBuffer.count];
            for (var i = 0; i < positions.Length; ++i)
            {
                var offset = i * VertexBuffer.stride + VertexPositionOffset;
                positions[i] = new Vector3(BitConverter.ToSingle(vertices, offset),
                    BitConverter.ToSingle(vertices, offset + 4), BitConverter.ToSingle(vertices, offset + 8));
            }

            return positions;
        }

        /// <summary>
        /// Copies <paramref name="nonReadableMesh"/> through its GPU buffers, so that meshes loaded from asset bundles
        /// (not readable) can be sampled.
        /// <para>
        /// The copy has a single submesh holding the triangles of every triangle submesh of the source, in order, with
        /// each submesh's baseVertex folded into its indices: the sampler and the projection read the index buffer as
        /// one triangle list. Submeshes of another topology (lines, points, quads) are dropped.
        /// </para>
        /// </summary>
        /// <param name="subMeshFirstTriangle">For each submesh of the source, the index of its first triangle in the
        /// copy, or -1 when the submesh was dropped.</param>
        private protected static Mesh MakeReadableMeshCopy(Mesh nonReadableMesh, out int[] subMeshFirstTriangle)
        {
            var copy = MakeReadableMeshCopies(new[] { nonReadableMesh }, out var subMeshFirstTriangles)[0];
            subMeshFirstTriangle = subMeshFirstTriangles[0];
            return copy;
        }

        /// <summary>The copies of <see cref="MakeReadableMeshCopy"/> of several meshes, their buffers read back from
        /// the GPU together: one wait for all.</summary>
        private protected static Mesh[] MakeReadableMeshCopies(IReadOnlyList<Mesh> meshes,
            out int[][] subMeshFirstTriangles)
        {
            // We were forced to do this because the Stanford Bunny model would disappear when changing the graphics buffer targets.
            // This is probably due to the fact that they are not readable when loading from the asset bundle.
            // TODO: find a way to make all mesh readable in the asset bundle
            var buffers = new List<GraphicsBuffer>();
            var vertexReads = new AsyncGPUReadbackRequest[meshes.Count];
            var indexReads = new AsyncGPUReadbackRequest?[meshes.Count];
            var indexStrides = new int[meshes.Count];
            try
            {
                for (var m = 0; m < meshes.Count; m++)
                {
                    var vertices = meshes[m].GetVertexBuffer(0);
                    buffers.Add(vertices);
                    vertexReads[m] = AsyncGPUReadback.Request(vertices);
                    var indices = meshes[m].GetIndexBuffer();
                    if (indices == null)
                        continue;
                    buffers.Add(indices);
                    indexStrides[m] = indices.stride;
                    indexReads[m] = AsyncGPUReadback.Request(indices);
                }

                AsyncGPUReadback.WaitAllRequests();
            }
            finally
            {
                foreach (var buffer in buffers)
                    buffer.Release();
            }

            var copies = new Mesh[meshes.Count];
            var firstTriangles = subMeshFirstTriangles = new int[meshes.Count][];
            try
            {
                Copy();
            }
            catch
            {
                foreach (var copy in copies)
                {
                    if (copy != null)
                        Object.Destroy(copy);
                }

                throw;
            }

            return copies;

            void Copy()
            {
                for (var m = 0; m < meshes.Count; m++)
                {
                    var nonReadableMesh = meshes[m];
                    if (vertexReads[m].hasError || indexReads[m] is { hasError: true })
                        throw new InvalidOperationException(
                            $"the buffers of mesh '{nonReadableMesh.name}' could not be read back");

                    var meshCopy = copies[m] = new Mesh();
                    var data = vertexReads[m].GetData<byte>();
                    meshCopy.SetVertexBufferParams(nonReadableMesh.vertexCount, nonReadableMesh.GetVertexAttributes());
                    meshCopy.SetVertexBufferData(data, 0, 0, data.Length);

                    // Handle triangles
                    var sourceIndices = indexReads[m] is not { } read ? Array.Empty<uint>()
                        : indexStrides[m] == 2 ? read.GetData<ushort>().Select(index => (uint)index).ToArray()
                        : read.GetData<uint>().ToArray();
                    var subMeshCount = nonReadableMesh.subMeshCount;
                    var indices = new List<uint>(sourceIndices.Length);
                    var subMeshFirstTriangle = firstTriangles[m] = new int[subMeshCount];

                    for (var i = 0; i < subMeshCount; i++)
                    {
                        var subMesh = nonReadableMesh.GetSubMesh(i);

                        if (subMesh.topology != MeshTopology.Triangles)
                        {
                            subMeshFirstTriangle[i] = -1;
                            continue;
                        }

                        subMeshFirstTriangle[i] = indices.Count / 3;
                        var indexCount = subMesh.indexCount - subMesh.indexCount % 3;

                        for (var j = 0; j < indexCount; j++)
                            indices.Add((uint)(sourceIndices[subMesh.indexStart + j] + subMesh.baseVertex));
                    }

                    if (nonReadableMesh.vertexCount > ushort.MaxValue)
                    {
                        meshCopy.SetIndexBufferParams(indices.Count, IndexFormat.UInt32);
                        meshCopy.SetIndexBufferData(indices, 0, 0, indices.Count);
                    }
                    else
                    {
                        meshCopy.SetIndexBufferParams(indices.Count, IndexFormat.UInt16);
                        meshCopy.SetIndexBufferData(indices.Select(index => (ushort)index).ToArray(), 0, 0,
                            indices.Count);
                    }

                    meshCopy.subMeshCount = 1;
                    meshCopy.SetSubMesh(0, new SubMeshDescriptor(0, indices.Count),
                        MeshUpdateFlags.DontRecalculateBounds);

                    // Recalculate normals and bounds
                    meshCopy.RecalculateNormals();
                    meshCopy.RecalculateBounds();
                }
            }
        }

        /// <summary>
        /// Reads an index buffer back to the CPU. Meshes with more than 65535 vertices use 32-bit indices, so the
        /// buffer must be read at its own index size.
        /// </summary>
        private protected static uint[] ReadIndices(GraphicsBuffer indexBuffer)
        {
            var indices = new uint[indexBuffer.count];

            if (indexBuffer.stride == 2)
            {
                var shortIndices = new ushort[indexBuffer.count];
                indexBuffer.GetData(shortIndices);
                for (var i = 0; i < shortIndices.Length; ++i)
                    indices[i] = shortIndices[i];
            }
            else
            {
                indexBuffer.GetData(indices);
            }

            return indices;
        }

        /// <summary>Ends a set's use of the samples, freed once no set uses them; nothing on a template.</summary>
        public void Dispose()
        {
            if (--_users > 0 || _clones != null)
                return;

            _samplings?.Remove(_key);
            Free();
        }

        private protected virtual void Free()
        {
            _layout?.Dispose();
            VertexBuffer?.Dispose();
            IndexBuffer?.Dispose();

            if (_readableMesh != null)
                Object.Destroy(_readableMesh);
        }
    }
}
