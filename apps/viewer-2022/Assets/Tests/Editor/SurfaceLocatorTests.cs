using System;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.GazeFixations;
using PLUME.Viewer.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Points of a skinned surface located in the pose of each frame, as gaze fixations on a hand follow them.
    public class SurfaceLocatorTests
    {
        private static readonly Guid Hand = Guid.NewGuid();

        [Test]
        public void ASkinnedSurfacePoint_IsLocatedInThePoseOfEachFrame([Values(1f, 2f)] float scale)
        {
            // A plane of 1 m by 1 m facing up at (1, 2, 3), its edge along +x skinned to a second bone, the tip.
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f),
                    new Vector3(0.5f, 0, -0.5f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
                boneWeights = new[]
                {
                    new BoneWeight { weight0 = 1 }, new BoneWeight { weight0 = 1 },
                    new BoneWeight { boneIndex0 = 1, weight0 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 1 }
                },
                bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity }
            };
            var record = new Record(null);
            record.Ids.Declare(new GameObjectDeclaration
                { Id = 1, Guid = Hand.ToString(), TransformGuid = Guid.NewGuid().ToString() });
            var replay = PlayerContext.CreatePlayerContext(record, null, false);
            try
            {
                var hand = replay.GetOrCreateGameObjectByIdentifier(new GameObjectIdentifier { Id = 1 });
                hand.transform.position = new Vector3(1, 2, 3);
                hand.transform.localScale = scale * Vector3.one;
                var root = new GameObject("Root").transform;
                root.SetParent(hand.transform, false);
                var tip = new GameObject("Tip").transform;
                tip.SetParent(hand.transform, false);
                var skinned = hand.AddComponent<SkinnedMeshRenderer>();
                skinned.bones = new[] { root, tip };
                skinned.rootBone = root;
                skinned.sharedMesh = mesh;
                // In the first triangle, of the vertices 0, 1 and 2.
                var point = new SurfacePoint(new RecordedObject<Renderer>(Hand),
                    new MeshSample(0, new Vector3(0.25f, 0.5f, 0.25f)));
                GazeFixation fixation = null;

                (Vector3 Position, Vector3 Normal, Vector3? Spot) LocatedWithTipAt(Vector3 tipPosition)
                {
                    tip.localPosition = tipPosition;
                    var frame = new Viewer.Frame(replay, 0, 1, true);
                    var located = frame.Locate(point)!.Value;
                    return (located.Position, located.Normal, fixation?.Spot.PlaceIn(frame)?.Position);
                }

                var flat = LocatedWithTipAt(Vector3.zero);
                // Fixated for 0.25 s while flat, from 2 m above.
                var origin = hand.transform.position;
                var detector = new GazeFixationDetector();
                var eye = origin + 2 * Vector3.up;
                for (var i = 0; i < 30; i++)
                    detector.Add(new GazeSample(i / 120.0, new Pose(eye, Quaternion.LookRotation(flat.Position - eye))),
                        Quaternion.identity, new PickHit(new RecordedObject<GameObject>(Hand), skinned, flat.Position, Vector3.up, 2, point),
                        _ => new Pose(origin, Quaternion.identity), _ => (flat.Position, flat.Normal));
                fixation = detector.Finish().Fixations.Single();
                // The tip raised by 0.5 m, and vertex 2 with it.
                var bent = LocatedWithTipAt(new Vector3(0, 0.5f, 0));

                Assert.That(Vector3.Distance(flat.Position, origin + scale * new Vector3(-0.25f, 0, 0.25f)),
                    Is.LessThan(1e-3));
                Assert.That(Vector3.Distance(flat.Normal, Vector3.up), Is.LessThan(1e-3));
                Vector3 v0 = mesh.vertices[0], v1 = mesh.vertices[1], v2 = mesh.vertices[2] + new Vector3(0, 0.5f, 0);
                Assert.That(Vector3.Distance(bent.Position, origin + scale * (0.25f * v0 + 0.5f * v1 + 0.25f * v2)),
                    Is.LessThan(1e-3));
                Assert.That(Vector3.Distance(bent.Normal, Vector3.Cross(v1 - v0, v2 - v0).normalized),
                    Is.LessThan(1e-3));
                // The fixation's spot, on the surface as it bent.
                Assert.That(Vector3.Distance(bent.Spot!.Value, bent.Position), Is.LessThan(1e-3));
            }
            finally
            {
                PlayerContext.Destroy(replay);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
