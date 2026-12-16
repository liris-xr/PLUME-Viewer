using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The vertices of a receiver's renderer as Unity draws them, with the matrix placing them in the world, both taken
    /// from the same native source so that they cannot disagree: a mesh renderer's mesh and matrix, a skinned mesh
    /// renderer's pose skinned on the GPU by its last draw and the space Unity skins it in. Values live on the vertices,
    /// so only a renderer whose vertices stay the same from one frame to the next can be a receiver (see
    /// <see cref="Unsupported"/>).
    /// </summary>
    internal sealed class RendererGeometry : IDisposable
    {
        /// <summary>The vertices, which compute shaders can read raw, as many as the mesh's.</summary>
        public readonly GraphicsBuffer Vertices;

        /// <summary>Where a vertex of <see cref="Vertices"/> holds its position, three floats.</summary>
        public readonly int PositionOffset;

        /// <summary>Where a vertex of <see cref="Vertices"/> holds its normal, three floats, or -1 when it holds none
        /// as three floats.</summary>
        public readonly int NormalOffset;

        /// <summary>The matrix placing <see cref="Vertices"/> in the world.</summary>
        public readonly Matrix4x4 LocalToWorld;

        private RendererGeometry(GraphicsBuffer vertices, Mesh mesh, Matrix4x4 localToWorld)
        {
            Vertices = vertices;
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
        /// pose its last draw skinned (see <see cref="Prepare"/>). Null when Unity has none, e.g. a skinned renderer
        /// not drawn yet.
        /// </summary>
        public static RendererGeometry Of(Renderer r)
        {
            var mesh = MeshOf(r);

            if (r is SkinnedMeshRenderer skinned)
            {
                // The skinned attributes of the mesh's stream, its position among them.
                var pose = skinned.GetVertexBuffer();
                return pose == null ? null : new RendererGeometry(pose, mesh, SkinnedSpace(skinned, mesh));
            }

            // Kept with the mesh's data once set, also by a mesh that is not readable.
            if ((mesh.vertexBufferTarget & GraphicsBuffer.Target.Raw) == 0)
                mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            return new RendererGeometry(mesh.GetVertexBuffer(mesh.GetVertexAttributeStream(VertexAttribute.Position)),
                mesh, r.localToWorldMatrix);
        }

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

        public void Dispose() => Vertices.Release();
    }
}
