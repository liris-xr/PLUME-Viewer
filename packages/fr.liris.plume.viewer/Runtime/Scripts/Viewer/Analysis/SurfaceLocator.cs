using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// Where points of renderers' surfaces are in the frame replayed (see <see cref="Frame.Locate"/>), all placed on the
    /// CPU: a mesh renderer's where a pick hit it in its mesh (see <see cref="Pin"/>), else from the corners of its
    /// triangle, read once from its mesh; a skinned one's from the corners of its triangle as Unity skins it in the
    /// frame's pose, baked once per frame. The corners a frame reads from the GPU are read together: those of the points
    /// the frame before located come with the first, by one dispatch per renderer and one readback.
    /// </summary>
    internal static class SurfaceLocator
    {
        private const string Kernels = "Shaders/SurfaceLocator";

        private static readonly int IndicesProperty = Shader.PropertyToID("indices");
        private static readonly int IndexSizeProperty = Shader.PropertyToID("index_size");
        private static readonly int VerticesProperty = Shader.PropertyToID("vertices");
        private static readonly int VertexStrideProperty = Shader.PropertyToID("vertex_stride");
        private static readonly int PositionOffsetProperty = Shader.PropertyToID("position_offset");
        private static readonly int FirstProperty = Shader.PropertyToID("first");
        private static readonly int CountProperty = Shader.PropertyToID("count");
        private static readonly int TrianglesProperty = Shader.PropertyToID("triangles");
        private static readonly int CornersProperty = Shader.PropertyToID("corners");

        private static readonly ConditionalWeakTable<PlayerContext, Located> States = new();

        // The corners of the triangles of the meshes of mesh renderers read so far, in the mesh, where they stay.
        private static readonly ConditionalWeakTable<Mesh, Dictionary<int, (Vector3, Vector3, Vector3)>> RigidCorners =
            new();

        // The points of the meshes of mesh renderers picked so far, in the mesh, with the normal of their face there.
        private static readonly ConditionalWeakTable<Mesh, Dictionary<MeshSample, (Vector3, Vector3)>> Pinned = new();

        // The indices of the meshes of skinned renderers baked so far, as one list over their submeshes.
        private static readonly ConditionalWeakTable<Mesh, int[]> SkinnedIndices = new();

        // Baked into, on the main thread.
        private static Mesh _baked;

        /// <summary>Where a point is in the frame, e.g. where a pick hit it, without the GPU.</summary>
        public static void Seed(Frame frame, SurfacePoint point, Vector3 position, Vector3 normal) =>
            StateOf(frame).Points[point] = (position, normal);

        /// <summary>
        /// Locates a point of a mesh renderer's mesh where a pick hit it, the renderer then placed so, in any frame
        /// after: without reading its triangle from the GPU.
        /// </summary>
        public static void Pin(Mesh mesh, MeshSample sample, Vector3 position, Vector3 normal, Matrix4x4 localToWorld) =>
            Pinned.GetOrCreateValue(mesh)[sample] = (localToWorld.inverse.MultiplyPoint3x4(position),
                localToWorld.transpose.MultiplyVector(normal));

        /// <summary>See <see cref="Frame.Locate"/>.</summary>
        public static (Vector3 Position, Vector3 Normal)? Locate(Frame frame, SurfacePoint point)
        {
            var state = StateOf(frame);
            state.Requested.Add(point);
            if (state.Points.TryGetValue(point, out var located))
                return located;

            var batch = new List<SurfacePoint> { point };
            batch.AddRange(state.Previous.Where(previous => previous != point && !state.Points.ContainsKey(previous)));
            LocateAll(frame, batch, state.Points);
            return state.Points[point];
        }

        // The state of the frame's replay, reset for a new frame.
        private static Located StateOf(Frame frame)
        {
            var state = States.GetOrCreateValue(frame.Context);
            if (state.Frame == frame)
                return state;

            state.Frame = frame;
            (state.Previous, state.Requested) = (state.Requested, state.Previous);
            state.Requested.Clear();
            state.Points.Clear();
            state.Baked.Clear();
            return state;
        }

        private static void LocateAll(Frame frame, List<SurfacePoint> points,
            Dictionary<SurfacePoint, (Vector3, Vector3)?> results)
        {
            var pending = new List<(SurfacePoint Point, Renderer Renderer, Mesh Mesh)>();
            var state = StateOf(frame);
            foreach (var point in points)
            {
                var r = frame.Find(point.Renderer);
                var mesh = r != null && RendererGeometry.Unsupported(r) == null ? RendererGeometry.MeshOf(r) : null;
                // Or a triangle its mesh no longer has, e.g. once the record changed it.
                if (mesh == null || point.Sample.TriangleIndex >= TriangleCount(mesh))
                    results[point] = null;
                else if (r is SkinnedMeshRenderer skinned)
                    results[point] = Place(SkinnedCorners(state, skinned, mesh, point.Sample.TriangleIndex),
                        Matrix4x4.TRS(skinned.transform.position, skinned.transform.rotation, Vector3.one),
                        point.Sample);
                else if (Pinned.TryGetValue(mesh, out var pinned) && pinned.TryGetValue(point.Sample, out var local))
                    results[point] = (r.localToWorldMatrix.MultiplyPoint3x4(local.Item1),
                        r.localToWorldMatrix.inverse.transpose.MultiplyVector(local.Item2).normalized);
                else if (RigidCorners.GetOrCreateValue(mesh).TryGetValue(point.Sample.TriangleIndex, out var corners))
                    results[point] = Place(corners, r.localToWorldMatrix, point.Sample);
                else
                    pending.Add((point, r, mesh));
            }

            if (pending.Count == 0)
                return;

            // A dispatch per renderer, over its points, next to each other.
            pending.Sort((a, b) => a.Renderer.GetInstanceID().CompareTo(b.Renderer.GetInstanceID()));

            var shader = Resources.Load<ComputeShader>(Kernels);
            var kernel = shader.FindKernel("locate");
            shader.GetKernelThreadGroupSizes(kernel, out var groupSize, out _, out _);
            var matrices = new Matrix4x4?[pending.Count];
            using var triangles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pending.Count, sizeof(uint));
            using var cornersBuffer =
                new GraphicsBuffer(GraphicsBuffer.Target.Structured, pending.Count * 3, 3 * sizeof(float));
            triangles.SetData(pending.Select(entry => (uint)entry.Point.Sample.TriangleIndex).ToArray());
            shader.SetBuffer(kernel, TrianglesProperty, triangles);
            shader.SetBuffer(kernel, CornersProperty, cornersBuffer);
            using var copies = new RendererGeometry.Copies();
            for (var first = 0; first < pending.Count;)
            {
                var (_, r, mesh) = pending[first];
                var count = 1;
                while (first + count < pending.Count && pending[first + count].Renderer == r)
                    count++;

                // Null for a skinned renderer Unity has never skinned.
                using var geometry = RendererGeometry.Of(r, copies);
                if (geometry.IsValid)
                {
                    // shortcut: ignores the submeshes' base vertex, 0 as Unity's mesh importers make them.
                    using var indices = RawIndices(mesh);
                    shader.SetBuffer(kernel, IndicesProperty, indices);
                    shader.SetInt(IndexSizeProperty, mesh.indexFormat == IndexFormat.UInt16 ? 2 : 4);
                    shader.SetBuffer(kernel, VerticesProperty, geometry.Vertices);
                    shader.SetInt(VertexStrideProperty, geometry.Vertices.stride);
                    shader.SetInt(PositionOffsetProperty, geometry.PositionOffset);
                    shader.SetInt(FirstProperty, first);
                    shader.SetInt(CountProperty, count);
                    shader.Dispatch(kernel, Mathf.CeilToInt(count / (float)groupSize), 1, 1);
                    for (var i = first; i < first + count; i++)
                        matrices[i] = geometry.LocalToWorld;
                }

                first += count;
            }

            var read = new Vector3[pending.Count * 3];
            cornersBuffer.GetData(read);
            for (var i = 0; i < pending.Count; i++)
            {
                var (point, r, mesh) = pending[i];
                if (matrices[i] is not { } matrix)
                {
                    results[point] = null;
                    continue;
                }

                var corners = (read[i * 3], read[i * 3 + 1], read[i * 3 + 2]);
                RigidCorners.GetOrCreateValue(mesh)[point.Sample.TriangleIndex] = corners;
                results[point] = Place(corners, matrix, point.Sample);
            }
        }

        /// <summary>
        /// The indices of a mesh, which compute shaders can read raw, to release: the mesh's own, or a copy of a mesh
        /// that is not readable, whose buffers would come back empty if rebuilt for compute shaders (see
        /// <see cref="RendererGeometry.RawVertices"/>).
        /// </summary>
        internal static GraphicsBuffer RawIndices(Mesh mesh)
        {
            if (mesh.isReadable || (mesh.indexBufferTarget & GraphicsBuffer.Target.Raw) != 0)
            {
                if ((mesh.indexBufferTarget & GraphicsBuffer.Target.Raw) == 0)
                    mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                return mesh.GetIndexBuffer();
            }

            // Read back from the GPU, in words of 4 bytes, as a raw buffer holds them.
            using var source = mesh.GetIndexBuffer();
            var data = new byte[source.count * source.stride];
            source.GetData(data);
            Array.Resize(ref data, (data.Length + 3) / 4 * 4);
            var copy = new GraphicsBuffer(GraphicsBuffer.Target.Raw, data.Length / 4, 4);
            copy.SetData(data);
            return copy;
        }

        // The corners of a triangle of a skinned renderer in the frame's pose, without its transform's scale: baked by
        // Unity on the CPU, its bones and blend shapes as the frame has them, once per frame.
        // shortcut: ignores the submeshes' base vertex, 0 as Unity's mesh importers make them.
        private static (Vector3, Vector3, Vector3) SkinnedCorners(Located state, SkinnedMeshRenderer r, Mesh mesh,
            int triangle)
        {
            if (!state.Baked.TryGetValue(r, out var vertices))
            {
                if (_baked == null)
                    _baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                r.BakeMesh(_baked);
                if (!state.Vertices.TryGetValue(r, out vertices))
                    state.Vertices[r] = vertices = new List<Vector3>();
                _baked.GetVertices(vertices);
                state.Baked[r] = vertices;
                if (!SkinnedIndices.TryGetValue(mesh, out _))
                    SkinnedIndices.Add(mesh, IndicesOf(_baked));
            }

            SkinnedIndices.TryGetValue(mesh, out var indices);
            return (vertices[indices[triangle * 3]], vertices[indices[triangle * 3 + 1]],
                vertices[indices[triangle * 3 + 2]]);
        }

        // The indices of a readable mesh, each submesh's where it starts in its index buffer.
        private static int[] IndicesOf(Mesh mesh)
        {
            var last = mesh.subMeshCount - 1;
            var indices = new int[last < 0 ? 0 : mesh.GetIndexStart(last) + mesh.GetIndexCount(last)];
            for (var subMesh = 0; subMesh <= last; subMesh++)
                Array.Copy(mesh.GetIndices(subMesh), 0, indices, mesh.GetIndexStart(subMesh),
                    mesh.GetIndexCount(subMesh));
            return indices;
        }

        private static int TriangleCount(Mesh mesh)
        {
            var last = mesh.subMeshCount - 1;
            return last < 0 ? 0 : (int)((mesh.GetIndexStart(last) + mesh.GetIndexCount(last)) / 3);
        }

        // The point of the triangle, and its normal towards its front, which Unity draws clockwise, in the world.
        private static (Vector3, Vector3) Place((Vector3, Vector3, Vector3) corners, Matrix4x4 localToWorld,
            MeshSample sample)
        {
            var p0 = localToWorld.MultiplyPoint3x4(corners.Item1);
            var p1 = localToWorld.MultiplyPoint3x4(corners.Item2);
            var p2 = localToWorld.MultiplyPoint3x4(corners.Item3);
            var b = sample.BarycentricCoordinate;
            var normal = Vector3.Cross(p1 - p0, p2 - p0).normalized;
            // A mirroring matrix turns the front the other way, as Unity draws it.
            return (b.x * p0 + b.y * p1 + b.z * p2, localToWorld.determinant < 0 ? -normal : normal);
        }

        private sealed class Located
        {
            public Frame Frame;

            // Located in this frame, or seeded.
            public readonly Dictionary<SurfacePoint, (Vector3, Vector3)?> Points = new();

            // Asked for in this frame, and in the frame before.
            public HashSet<SurfacePoint> Requested = new();
            public HashSet<SurfacePoint> Previous = new();

            // The vertices of the skinned renderers baked in this frame, in lists kept from frame to frame.
            public readonly Dictionary<SkinnedMeshRenderer, List<Vector3>> Baked = new();
            public readonly Dictionary<SkinnedMeshRenderer, List<Vector3>> Vertices = new();
        }
    }
}
