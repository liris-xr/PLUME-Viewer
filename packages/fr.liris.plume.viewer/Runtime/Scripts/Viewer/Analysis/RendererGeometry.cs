using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// The vertices of a receiver's renderer as Unity draws them, with the matrix placing them in the world, both taken
    /// from the same native source so that they cannot disagree: a mesh renderer's mesh and matrix, a skinned mesh
    /// renderer's pose skinned on the GPU by its last draw and the space Unity skins it in. Values live on the vertices,
    /// so only a renderer whose vertices stay the same from one frame to the next can be a receiver (see
    /// <see cref="Unsupported"/>).
    /// </summary>
    internal readonly struct RendererGeometry : IDisposable
    {
        /// <summary>Whether Unity had the geometry: not for the default value.</summary>
        public bool IsValid => Vertices != null;

        /// <summary>The vertices, which compute shaders can read raw, as many as the mesh's.</summary>
        public readonly GraphicsBuffer Vertices;

        /// <summary>Where a vertex of <see cref="Vertices"/> holds its position, three floats.</summary>
        public readonly int PositionOffset;

        /// <summary>Where a vertex of <see cref="Vertices"/> holds its normal, three floats, or -1 when it holds none
        /// as three floats.</summary>
        public readonly int NormalOffset;

        /// <summary>The matrix placing <see cref="Vertices"/> in the world.</summary>
        public readonly Matrix4x4 LocalToWorld;

        // Whether disposing it releases its vertices: not those of the copies.
        private readonly bool _owned;

        private RendererGeometry(GraphicsBuffer vertices, Mesh mesh, Matrix4x4 localToWorld, bool owned = true)
        {
            Vertices = vertices;
            _owned = owned;
            PositionOffset = mesh.GetVertexAttributeOffset(VertexAttribute.Position);
            NormalOffset = mesh.HasVertexAttribute(VertexAttribute.Normal) &&
                           mesh.GetVertexAttributeStream(VertexAttribute.Normal) ==
                           mesh.GetVertexAttributeStream(VertexAttribute.Position) &&
                           mesh.GetVertexAttributeFormat(VertexAttribute.Normal) == VertexAttributeFormat.Float32
                ? mesh.GetVertexAttributeOffset(VertexAttribute.Normal)
                : -1;
            LocalToWorld = localToWorld;
        }

        /// <summary>The mesh of a renderer, its vertices at rest, or null for a renderer without one.</summary>
        public static Mesh MeshOf(Renderer r) => r switch
        {
            SkinnedMeshRenderer skinned => skinned.sharedMesh,
            MeshRenderer when r.TryGetComponent<MeshFilter>(out var filter) => filter.sharedMesh,
            _ => null
        };

        /// <summary>Why the renderer cannot be a receiver, for the user, or null when it can.</summary>
        public static string Unsupported(Renderer r)
        {
            switch (r)
            {
                case LineRenderer or TrailRenderer or ParticleSystemRenderer or BillboardRenderer:
                    return $"its {r.GetType().Name} is rebuilt at every frame, so values cannot stay on it";
                case not (MeshRenderer or SkinnedMeshRenderer):
                    return $"its {r.GetType().Name} has no mesh for values to stay on";
            }

            var mesh = MeshOf(r);
            if (mesh == null)
                return "it has no mesh, which the record's asset bundle lacks";
            if (!mesh.HasVertexAttribute(VertexAttribute.Position) ||
                mesh.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32)
                return "its mesh has no positions in 32-bit floats, which the projection reads";
            return null;
        }

        /// <summary>
        /// Makes Unity draw a skinned renderer in the pose of the frame replayed, skinning it at each of its draws
        /// rather than once per frame rendered, into vertices compute shaders can read (see <see cref="Of"/>). Once,
        /// before it is drawn.
        /// </summary>
        public static void Prepare(Renderer r)
        {
            if (r is not SkinnedMeshRenderer skinned)
                return;

            skinned.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            skinned.forceMatrixRecalculationPerRender = true;
        }

        /// <summary>
        /// The geometry of a renderer that can be a receiver, as Unity last drew it, to dispose: a skinned one in the
        /// pose its last draw skinned (see <see cref="Prepare"/>). Not <see cref="IsValid"/> when Unity has none, e.g.
        /// a skinned renderer not drawn yet. A value, not an object: made for every receiver of every frame.
        /// </summary>
        /// <param name="copies">Where the vertices of a mesh that is not readable are copied, once.</param>
        public static RendererGeometry Of(Renderer r, Copies copies)
        {
            var mesh = MeshOf(r);

            if (r is SkinnedMeshRenderer skinned)
            {
                // The skinned attributes of the mesh's stream, its position among them.
                var pose = skinned.GetVertexBuffer();
                return pose == null ? default : new RendererGeometry(pose, mesh, SkinnedSpace(skinned, mesh));
            }

            var stream = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            return IsCopied(mesh)
                ? new RendererGeometry(copies.Of(mesh, stream), mesh, r.localToWorldMatrix, false)
                : new RendererGeometry(RawVertices(mesh, stream), mesh, r.localToWorldMatrix);
        }

        /// <summary>
        /// A vertex stream of a mesh, which compute shaders can read raw, to release: the mesh's own, or a copy of a
        /// mesh that is not readable. Such a mesh has no data to rebuild its buffers from for compute shaders: they
        /// would come back empty, and the mesh vanish from the replay.
        /// </summary>
        public static GraphicsBuffer RawVertices(Mesh mesh, int stream)
        {
            if (!IsCopied(mesh))
            {
                if ((mesh.vertexBufferTarget & GraphicsBuffer.Target.Raw) == 0)
                    mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                return mesh.GetVertexBuffer(stream);
            }

            // Read back from the GPU, the only copy of the data.
            using var source = mesh.GetVertexBuffer(stream);
            var data = new byte[source.count * source.stride];
            source.GetData(data);
            var copy = new GraphicsBuffer(GraphicsBuffer.Target.Raw, source.count, source.stride);
            copy.SetData(data);
            return copy;
        }

        private static bool IsCopied(Mesh mesh) =>
            !mesh.isReadable && (mesh.vertexBufferTarget & GraphicsBuffer.Target.Raw) == 0;

        // The space Unity skins the vertices in, and draws them with (unity_ObjectToWorld): a mesh skinned by bones
        // relative to its root bone, or its own transform without one, the skinning applying their scale; else its
        // transform's.
        private static Matrix4x4 SkinnedSpace(SkinnedMeshRenderer skinned, Mesh mesh)
        {
            if (!mesh.HasVertexAttribute(VertexAttribute.BlendIndices))
                return skinned.localToWorldMatrix;

            var root = skinned.rootBone != null ? skinned.rootBone : skinned.transform;
            return Matrix4x4.TRS(root.position, root.rotation, Vector3.one);
        }

        public void Dispose()
        {
            if (_owned)
                Vertices?.Release();
        }

        /// <summary>The vertices of meshes that are not readable, each copied once (see <see cref="RawVertices"/>),
        /// all released together, e.g. once a generation ends: read back from the GPU, a copy is slow to make.
        /// </summary>
        internal sealed class Copies : IDisposable
        {
            private readonly Dictionary<(Mesh Mesh, int Stream), GraphicsBuffer> _byStream = new();

            public GraphicsBuffer Of(Mesh mesh, int stream)
            {
                if (!_byStream.TryGetValue((mesh, stream), out var copy))
                    _byStream.Add((mesh, stream), copy = RawVertices(mesh, stream));
                return copy;
            }

            public void Dispose()
            {
                foreach (var copy in _byStream.Values)
                    copy.Release();
                _byStream.Clear();
            }
        }
    }
}
