using System;
using System.Collections.Generic;
using PLUME.Sample.Unity;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays the meshes created at runtime, which mesh filters and skinned mesh renderers resolve like assets.
    /// </summary>
    public class MeshPlayerModule : PlayerModule
    {
        private readonly HashSet<Mesh> _created = new();

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case MeshCreate meshCreate:
                {
                    if (ctx.HasRuntimeAsset(meshCreate.Mesh))
                        break;

                    var source = meshCreate.Source == null
                        ? null
                        : ctx.GetOrDefaultAssetByIdentifier<Mesh>(meshCreate.Source);
                    var mesh = source == null ? new Mesh() : Instantiate(source);
                    _created.Add(mesh);
                    ctx.AddRuntimeAsset(meshCreate.Mesh, mesh);
                    break;
                }
                case MeshDestroy meshDestroy:
                {
                    var mesh = ctx.GetOrDefaultAssetByIdentifier<Mesh>(meshDestroy.Mesh);
                    ctx.RemoveRuntimeAsset(meshDestroy.Mesh);

                    if (mesh != null && _created.Remove(mesh))
                        CoreUtils.Destroy(mesh);
                    break;
                }
                case MeshUpdate meshUpdate:
                {
                    var mesh = ctx.GetOrDefaultAssetByIdentifier<Mesh>(meshUpdate.Mesh);

                    // A bundle mesh is shared with the other replays, and the record never changes one.
                    if (mesh != null && _created.Contains(mesh))
                        ApplyUpdate(mesh, meshUpdate);
                    break;
                }
            }
        }

        public override void ResetReplay()
        {
            foreach (var mesh in _created)
                CoreUtils.Destroy(mesh);
            _created.Clear();
        }

        /// <summary>
        /// Applies the data of a mesh: the whole data, or only what changed since the previous update, the rest of the
        /// mesh staying as it is (the recorder only leaves out data of the same layout).
        /// </summary>
        internal static void ApplyUpdate(Mesh mesh, MeshUpdate update)
        {
            var whole = update.UnchangedFields.Count == 0;
            bool Changed(int field) => whole || !update.UnchangedFields.Contains(field);

            if (whole)
            {
                var vertexCount = update.Vertices.Count / 3;
                mesh.Clear();
                mesh.indexFormat = vertexCount > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            }

            if (Changed(MeshUpdate.VerticesFieldNumber))
                mesh.SetVertices(ToVectors3(update.Vertices));
            if (Changed(MeshUpdate.NormalsFieldNumber) && update.Normals.Count > 0)
                mesh.SetNormals(ToVectors3(update.Normals));
            if (Changed(MeshUpdate.TangentsFieldNumber) && update.Tangents.Count > 0)
                mesh.SetTangents(ToVectors4(update.Tangents, 4));
            if (Changed(MeshUpdate.ColorsFieldNumber) && update.Colors.Count > 0)
            {
                var colors = new Color[update.Colors.Count / 4];
                for (var i = 0; i < colors.Length; i++)
                    colors[i] = new Color(update.Colors[4 * i], update.Colors[4 * i + 1], update.Colors[4 * i + 2],
                        update.Colors[4 * i + 3]);
                mesh.SetColors(colors);
            }

            if (Changed(MeshUpdate.UvsFieldNumber))
            {
                foreach (var uv in update.Uvs)
                {
                    // The dimension of the given vectors is the one the mesh stores.
                    switch (uv.Dimension)
                    {
                        case 2:
                            mesh.SetUVs(uv.Channel, Array.ConvertAll(ToVectors4(uv.Values, 2), v => (Vector2)v));
                            break;
                        case 3:
                            mesh.SetUVs(uv.Channel, Array.ConvertAll(ToVectors4(uv.Values, 3), v => (Vector3)v));
                            break;
                        case 4:
                            mesh.SetUVs(uv.Channel, ToVectors4(uv.Values, 4));
                            break;
                    }
                }
            }

            if (Changed(MeshUpdate.SubMeshesFieldNumber))
            {
                mesh.subMeshCount = update.SubMeshes.Count;
                for (var i = 0; i < update.SubMeshes.Count; i++)
                {
                    var subMesh = update.SubMeshes[i];
                    var indices = new int[subMesh.Indices.Count];
                    for (var j = 0; j < indices.Length; j++)
                        indices[j] = (int)subMesh.Indices[j];
                    mesh.SetIndices(indices, (MeshTopology)subMesh.Topology, i, false);
                }
            }

            if (Changed(MeshUpdate.BonesPerVertexFieldNumber) && update.BonesPerVertex.Count > 0)
            {
                var bonesPerVertex = new byte[update.BonesPerVertex.Count];
                for (var i = 0; i < bonesPerVertex.Length; i++)
                    bonesPerVertex[i] = (byte)update.BonesPerVertex[i];

                var weights = new BoneWeight1[update.BoneWeights.Count];
                for (var i = 0; i < weights.Length; i++)
                    weights[i] = new BoneWeight1 { boneIndex = (int)update.BoneIndices[i], weight = update.BoneWeights[i] };

                using var nativeBonesPerVertex = new NativeArray<byte>(bonesPerVertex, Allocator.Temp);
                using var nativeWeights = new NativeArray<BoneWeight1>(weights, Allocator.Temp);
                mesh.SetBoneWeights(nativeBonesPerVertex, nativeWeights);
            }

            if (Changed(MeshUpdate.BindPosesFieldNumber))
            {
                var bindPoses = new Matrix4x4[update.BindPoses.Count / 16];
                for (var i = 0; i < bindPoses.Length; i++)
                {
                    for (var j = 0; j < 16; j++)
                        bindPoses[i][j] = update.BindPoses[16 * i + j];
                }

                mesh.bindposes = bindPoses;
            }

            if (Changed(MeshUpdate.BlendShapesFieldNumber))
            {
                var vertexCount = mesh.vertexCount;
                mesh.ClearBlendShapes();
                foreach (var shape in update.BlendShapes)
                {
                    foreach (var frame in shape.Frames)
                    {
                        mesh.AddBlendShapeFrame(shape.Name, frame.Weight,
                            ToDeltas(frame.Indices, frame.DeltaVertices, vertexCount) ?? new Vector3[vertexCount],
                            ToDeltas(frame.Indices, frame.DeltaNormals, vertexCount),
                            ToDeltas(frame.Indices, frame.DeltaTangents, vertexCount));
                    }
                }
            }

            if (!Changed(MeshUpdate.BoundsFieldNumber))
                return;
            if (update.Bounds != null)
                mesh.bounds = update.Bounds.ToEngineType();
            else
                mesh.RecalculateBounds();
        }

        // The deltas of every vertex, from those of the vertices moved: null if none.
        private static Vector3[] ToDeltas(IList<uint> indices, IList<float> values, int vertexCount)
        {
            if (values.Count == 0)
                return null;

            var deltas = new Vector3[vertexCount];
            for (var i = 0; i < indices.Count; i++)
                deltas[indices[i]] = new Vector3(values[3 * i], values[3 * i + 1], values[3 * i + 2]);
            return deltas;
        }

        private static Vector3[] ToVectors3(IList<float> values)
        {
            var vectors = new Vector3[values.Count / 3];
            for (var i = 0; i < vectors.Length; i++)
                vectors[i] = new Vector3(values[3 * i], values[3 * i + 1], values[3 * i + 2]);
            return vectors;
        }

        private static Vector4[] ToVectors4(IList<float> values, int dimension)
        {
            var vectors = new Vector4[values.Count / dimension];
            for (var i = 0; i < vectors.Length; i++)
            {
                var vector = Vector4.zero;
                for (var component = 0; component < dimension; component++)
                    vector[component] = values[dimension * i + component];
                vectors[i] = vector;
            }

            return vectors;
        }
    }
}
