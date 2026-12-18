using System;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.GazeFixations;
using UnityEngine;

namespace PLUME.Tests
{
    // The one rule placing a spot the gaze landed on in a frame: on the sky, on an object, its surface or where it is.
    public class AnchoredSpotTests
    {
        private static readonly RecordedObject<GameObject> Box = new(Guid.NewGuid());

        private static readonly SurfacePoint OnTheBox =
            new(new RecordedObject<Renderer>(Guid.NewGuid()), new MeshSample(3, new Vector3(0.2f, 0.3f, 0.5f)));

        // The box moved 1 m right and turned a quarter turn about +Y.
        private static readonly Pose Moved = new(Vector3.right, Quaternion.Euler(0, 90, 0));

        private static Pose? BoxMoved(RecordedObject<GameObject> obj) => obj == Box ? Moved : null;

        private static Pose? Gone(RecordedObject<GameObject> obj) => null;

        private static (Vector3, Vector3)? LocatedAbove(SurfacePoint point) =>
            point == OnTheBox ? (Vector3.up, Vector3.forward) : null;

        private static void AssertNear(Vector3 actual, Vector3 expected) =>
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(1e-5f), $"{actual} is not {expected}");

        [Test]
        public void OnTheSky_IsItsDirection_TheSameFromAnyEye()
        {
            var sky = new AnchoredSpot(FixationTarget.Sky, default, Vector3.forward, Vector3.back);

            Assert.That(sky.PlaceIn(Gone), Is.EqualTo((Vector3.forward, Vector3.back)));
            Assert.That(sky.From(new Vector3(5, 1, -3), Gone, null), Is.EqualTo(Vector3.forward));
            Assert.That(sky.From(Vector3.zero), Is.EqualTo(Vector3.forward));
        }

        [Test]
        public void OnAnObject_FollowsItsSurface_WhereLocated_OffsetAlongTheObjectsAxes()
        {
            var spot = new AnchoredSpot(FixationTarget.Object, Box, new Vector3(0, 0, 2), Vector3.back, OnTheBox,
                Vector3.forward);

            var (position, normal) = spot.PlaceIn(BoxMoved, LocatedAbove)!.Value;

            // The offset along the box's +Z, turned to the world's +X.
            AssertNear(position, Vector3.up + Vector3.right);
            AssertNear(normal, Vector3.forward);
        }

        [Test]
        public void OnAnObject_WhereItsSurfaceCannotBeLocated_IsWhereTheObjectPlacesIt()
        {
            var spot = new AnchoredSpot(FixationTarget.Object, Box, new Vector3(0, 0, 2), Vector3.back, OnTheBox,
                Vector3.forward);

            var (position, normal) = spot.PlaceIn(BoxMoved, _ => null)!.Value;

            AssertNear(position, Vector3.right + 2 * Vector3.right);
            AssertNear(normal, Vector3.left);
            AssertNear(spot.PlaceIn(BoxMoved)!.Value.Position, 3 * Vector3.right);
        }

        [Test]
        public void OnAVanishedObject_IsNowhere_ThoughItsSurfaceCouldBeLocated()
        {
            var spot = new AnchoredSpot(FixationTarget.Object, Box, Vector3.zero, Vector3.back, OnTheBox);

            Assert.That(spot.PlaceIn(Gone, LocatedAbove), Is.Null);
            Assert.That(spot.From(Vector3.zero, Gone, LocatedAbove), Is.Null);
        }

        [Test]
        public void InTheWorld_OrOnUnidentifiedGeometry_StaysPut()
        {
            foreach (var target in new[] { FixationTarget.World, FixationTarget.Unidentified })
            {
                var spot = new AnchoredSpot(target, default, new Vector3(0, 0, 2), Vector3.back);

                Assert.That(spot.PlaceIn(Gone), Is.EqualTo((new Vector3(0, 0, 2), Vector3.back)));
                AssertNear(spot.From(new Vector3(0, 0, 1), Gone, null)!.Value, Vector3.forward);
            }
        }
    }
}
