using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;

namespace PLUME.Tests
{
    public class MeshPlayerModuleTests
    {
        // A triangle skinned to two bones, with a blend shape frame moving its second vertex.
        private static MeshUpdate SkinnedTriangle()
        {
            var update = new MeshUpdate
            {
                Vertices = { 0, 0, 0, 0, 1, 0, 1, 0, 0 },
                SubMeshes = { new MeshUpdate.Types.SubMesh { Topology = (int)MeshTopology.Triangles, Indices = { 0, 1, 2 } } },
                BonesPerVertex = { 1, 2, 1 },
                BoneIndices = { 0, 0, 1, 1 },
                BoneWeights = { 1, 0.75f, 0.25f, 1 },
                BlendShapes =
                {
                    new MeshUpdate.Types.BlendShape
                    {
                        Name = "Raise",
                        Frames =
                        {
                            new MeshUpdate.Types.BlendShape.Types.Frame
                                { Weight = 100, Indices = { 1 }, DeltaVertices = { 0, 0.5f, 0 } }
                        }
                    }
                }
            };

            foreach (var bindPose in new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up) })
            {
                for (var i = 0; i < 16; i++)
                    update.BindPoses.Add(bindPose[i]);
            }

            return update;
        }

        [Test]
        public void ApplyUpdate_RestoresSkinningAndBlendShapes()
        {
            var mesh = new Mesh();
            try
            {
                MeshPlayerModule.ApplyUpdate(mesh, SkinnedTriangle());

                CollectionAssert.AreEqual(new byte[] { 1, 2, 1 }, mesh.GetBonesPerVertex().ToArray());
                var weights = mesh.GetAllBoneWeights();
                Assert.AreEqual(4, weights.Length);
                Assert.AreEqual(1, weights[2].boneIndex);
                Assert.AreEqual(0.25f, weights[2].weight);

                CollectionAssert.AreEqual(new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up) },
                    mesh.bindposes);

                Assert.AreEqual(1, mesh.blendShapeCount);
                Assert.AreEqual("Raise", mesh.GetBlendShapeName(0));
                Assert.AreEqual(100, mesh.GetBlendShapeFrameWeight(0, 0));
                var deltas = new Vector3[3];
                mesh.GetBlendShapeFrameVertices(0, 0, deltas, null, null);
                CollectionAssert.AreEqual(new[] { Vector3.zero, new Vector3(0, 0.5f, 0), Vector3.zero }, deltas);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        // The update replaces the whole mesh: blend shapes are not added again.
        [Test]
        public void ApplyUpdate_Twice_KeepsOneBlendShape()
        {
            var mesh = new Mesh();
            try
            {
                MeshPlayerModule.ApplyUpdate(mesh, SkinnedTriangle());
                MeshPlayerModule.ApplyUpdate(mesh, SkinnedTriangle());

                Assert.AreEqual(1, mesh.blendShapeCount);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        // A partial update holds only what changed: the rest of the mesh stays.
        [Test]
        public void ApplyUpdate_Partial_KeepsTheUnchangedData()
        {
            var mesh = new Mesh();
            try
            {
                var whole = SkinnedTriangle();
                whole.Normals.Add(new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 });
                MeshPlayerModule.ApplyUpdate(mesh, whole);

                var changes = new MeshUpdate { Vertices = { 0, 0, 0, 0, 2, 0, 1, 0, 0 } };
                changes.UnchangedFields.Add(new[]
                {
                    MeshUpdate.NormalsFieldNumber, MeshUpdate.TangentsFieldNumber, MeshUpdate.ColorsFieldNumber,
                    MeshUpdate.UvsFieldNumber, MeshUpdate.SubMeshesFieldNumber, MeshUpdate.BoundsFieldNumber,
                    MeshUpdate.BonesPerVertexFieldNumber, MeshUpdate.BoneIndicesFieldNumber,
                    MeshUpdate.BoneWeightsFieldNumber, MeshUpdate.BindPosesFieldNumber, MeshUpdate.BlendShapesFieldNumber
                });
                MeshPlayerModule.ApplyUpdate(mesh, changes);

                Assert.AreEqual(new Vector3(0, 2, 0), mesh.vertices[1]);
                Assert.AreEqual(Vector3.forward, mesh.normals[1]);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.triangles);
                Assert.AreEqual(1, mesh.blendShapeCount);
                Assert.AreEqual(2, mesh.bindposes.Length);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
