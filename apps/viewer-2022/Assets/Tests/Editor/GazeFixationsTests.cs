using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.GazeFixations;
using PLUME.Viewer.Player;
using UnityEngine;
using Random = System.Random;

namespace PLUME.Tests
{
    // The object-anchored fixations of synthetic gaze at 120 Hz, whose ground truth is known: what each sample looks at,
    // where the objects are.
    public class GazeFixationsTests
    {
        private const double Rate = 120;

        private static readonly RecordedObject<GameObject> CubeA = new(Guid.NewGuid());
        private static readonly RecordedObject<GameObject> CubeB = new(Guid.NewGuid());
        private static readonly Pose PoseA = new(new Vector3(0.3f, 1.5f, 2), Quaternion.Euler(0, 30, 0));
        private static readonly Pose PoseB = new(new Vector3(-0.3f, 1.5f, 2), Quaternion.identity);
        private static readonly Vector3 SpotA = new(0.05f, 0.1f, -0.25f);
        private static readonly Vector3 SpotB = new(0, -0.1f, -0.25f);
        private static readonly Vector3 Eye = new(0, 1.6f, 0);

        // A static scene: cube A and cube B where they are.
        private static Pose? Static(double time, RecordedObject<GameObject> obj) =>
            obj == CubeA ? PoseA : obj == CubeB ? PoseB : null;

        private static Vector3 Place(Pose pose, Vector3 local) => pose.position + pose.rotation * local;

        // The sample times in [from, to), at the eye tracker's rate.
        private static IEnumerable<double> Times(double from, double to)
        {
            for (var i = 0; from + i / Rate < to - 1e-9; i++)
                yield return from + i / Rate;
        }

        // The gaze from the eye at that time, looking at a point of an object, hit there, on that point of its surface.
        private static (GazeSample, PickHit?) Looking(double time, Vector3 eye, RecordedObject<GameObject> obj,
            Vector3 point, SurfacePoint? surface = null) =>
            (new GazeSample(time, new Pose(eye, Quaternion.LookRotation(point - eye))),
                new PickHit(obj, null, point, eye - point, Vector3.Distance(eye, point), surface));

        // The gaze from the eye at that time, looking along a direction at nothing.
        private static (GazeSample, PickHit?) LookingAtTheSky(double time, Vector3 eye, Vector3 direction) =>
            (new GazeSample(time, new Pose(eye, Quaternion.LookRotation(direction))), null);

        // Fed where the objects are, and where the points of their surfaces are, unless locateAt is null.
        private static IReadOnlyList<GazeFixation> Detect(IEnumerable<(GazeSample Sample, PickHit? Hit)> samples,
            Func<double, RecordedObject<GameObject>, Pose?> poseAt,
            Func<double, SurfacePoint, (Vector3 Position, Vector3 Normal)?> locateAt = null)
        {
            var detector = new GazeFixationDetector();
            foreach (var (sample, hit) in samples)
                detector.Add(sample, hit, obj => poseAt(sample.Time, obj),
                    locateAt == null ? null : point => locateAt(sample.Time, point));
            return detector.Finish();
        }

        private static readonly SurfacePoint SurfaceOfA =
            new(new RecordedObject<Renderer>(Guid.NewGuid()), new MeshSample(3, new Vector3(0.2f, 0.3f, 0.5f)));

        [Test]
        public void FollowingASpotOfASurfaceDeformingUnderIt_IsOneFixation_WhichTheObjectsFrameWouldSplit()
        {
            // Cube A stays, its surface under the spot rising 0.15 m in 1 s as a skinned hand bends, about 4° from the
            // eye 2 m away: the gaze follows the point of the surface.
            Vector3 SurfaceAt(double time) => Place(PoseA, SpotA) + Vector3.up * 0.15f * (float)time;
            (Vector3, Vector3)? Located(double time, SurfacePoint point) =>
                point == SurfaceOfA ? (SurfaceAt(time), Vector3.back) : null;
            var samples = Times(0, 1).Select(t => Looking(t, Eye, CubeA, SurfaceAt(t), SurfaceOfA)).ToList();

            var fixations = Detect(samples, Static, Located);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Duration, Is.EqualTo(1).Within(1 / Rate + 1e-9));
            Assert.That(fixations[0].Surface, Is.EqualTo(SurfaceOfA));
            Assert.That(fixations[0].SurfaceOffset.magnitude, Is.LessThan(0.001f));
            Assert.That(fixations[0].Dispersion, Is.LessThan(0.05f));
            Assert.That(Vector3.Distance(fixations[0].WorldCentroid!.Value, SurfaceAt(0.5)), Is.LessThan(0.002f));
            // Placed where the object is, as when its surface cannot be located, the spot leaves the gaze.
            Assert.That(Detect(samples, Static), Has.Count.GreaterThan(1));
        }

        [Test]
        public void AFixationOnARigidObject_IsTheSame_LocatedOnItsSurface_OrNotFromSomeTimeOn()
        {
            // As in FollowingASpotOfAMovingObject_IsOneFixation, the gaze hitting A's surface, then a saccade to B.
            Pose? Moving(double time, RecordedObject<GameObject> obj) => obj == CubeA
                ? new Pose(PoseA.position + Vector3.right * (float)(time - 0.5), Quaternion.Euler(0, 90 * (float)time, 0))
                : Static(time, obj);
            var spot = SpotA + new Vector3(0.01f, -0.02f, 0);
            var samples = Times(0, 1)
                .Select(t => Looking(t, Eye, CubeA, Place(Moving(t, CubeA)!.Value, spot), SurfaceOfA))
                .Concat(Times(1.03, 1.4).Select(t => Looking(t, Eye, CubeB, Place(PoseB, SpotB))))
                .ToList();
            (Vector3, Vector3)? Located(double time, SurfacePoint point) =>
                (Place(Moving(time, CubeA)!.Value, spot), Vector3.back);
            // Its mesh changed at 0.5 s: the point no longer located.
            (Vector3, Vector3)? LocatedUntilHalf(double time, SurfacePoint point) =>
                time < 0.5 ? Located(time, point) : null;

            var expected = Detect(samples, Moving);
            foreach (var located in new[] { Detect(samples, Moving, Located), Detect(samples, Moving, LocatedUntilHalf) })
            {
                Assert.That(located, Has.Count.EqualTo(2));
                for (var i = 0; i < 2; i++)
                {
                    Assert.That(located[i].Object, Is.EqualTo(expected[i].Object));
                    Assert.That(located[i].Start, Is.EqualTo(expected[i].Start));
                    Assert.That(located[i].End, Is.EqualTo(expected[i].End));
                    Assert.That(Vector3.Distance(located[i].LocalCentroid, expected[i].LocalCentroid),
                        Is.LessThan(1e-4f));
                    Assert.That(Vector3.Distance(located[i].WorldCentroid!.Value, expected[i].WorldCentroid!.Value),
                        Is.LessThan(1e-4f));
                    Assert.That(located[i].Dispersion, Is.EqualTo(expected[i].Dispersion).Within(0.05f));
                }
            }

            Assert.That(Vector3.Distance(expected[0].LocalCentroid, spot), Is.LessThan(0.001f));
        }

        [Test]
        public void AStaticGaze_IsOneFixation_AtItsSpotInTheObjectsFrame()
        {
            var fixations = Detect(Times(0, 0.5).Select(t => Looking(t, Eye, CubeA, Place(PoseA, SpotA))), Static);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Target, Is.EqualTo(FixationTarget.Object));
            Assert.That(fixations[0].Object, Is.EqualTo(CubeA));
            Assert.That(fixations[0].Start, Is.EqualTo(0));
            Assert.That(fixations[0].Duration, Is.EqualTo(0.5).Within(1 / Rate + 1e-9));
            Assert.That(Vector3.Distance(fixations[0].LocalCentroid, SpotA), Is.LessThan(0.001f));
            Assert.That(Vector3.Distance(fixations[0].WorldCentroid!.Value, Place(PoseA, SpotA)), Is.LessThan(0.001f));
            Assert.That(fixations[0].Dispersion, Is.LessThan(0.05f), "acos is coarse near 0");
        }

        [Test]
        public void ASaccadeBetweenTwoObjects_EndsTheFirstFixation_AndStartsTheSecond()
        {
            var a = Place(PoseA, SpotA);
            var b = Place(PoseB, SpotB);
            // 500 ms on A, a 30 ms saccade over the gap between them, then 300 ms on B.
            var samples = Times(0, 0.5).Select(t => Looking(t, Eye, CubeA, a))
                .Concat(Times(0.5, 0.53).Select(t =>
                    LookingAtTheSky(t, Eye, Vector3.Lerp(a, b, (float)((t - 0.5) / 0.03)) - Eye + Vector3.up)))
                .Concat(Times(0.53, 0.83).Select(t => Looking(t, Eye, CubeB, b)));

            var fixations = Detect(samples, Static);

            Assert.That(fixations.Select(fixation => fixation.Object), Is.EqualTo(new[] { CubeA, CubeB }));
            Assert.That(fixations[0].Start, Is.EqualTo(0));
            Assert.That(fixations[0].End, Is.EqualTo(0.5).Within(1 / Rate + 1e-9));
            Assert.That(fixations[1].Start, Is.EqualTo(0.53).Within(1 / Rate + 1e-9));
            Assert.That(Vector3.Distance(fixations[1].LocalCentroid, SpotB), Is.LessThan(0.001f));
        }

        [Test]
        public void FollowingASpotOfAMovingObject_IsOneFixation()
        {
            // Cube A moves at 1 m/s and spins at 90°/s, 2 m from the eye: about 30°/s, a saccade to I-VT in the world.
            Pose? Moving(double time, RecordedObject<GameObject> obj) => obj == CubeA
                ? new Pose(PoseA.position + Vector3.right * (float)(time - 0.5), Quaternion.Euler(0, 90 * (float)time, 0))
                : null;

            var fixations = Detect(
                Times(0, 1).Select(t => Looking(t, Eye, CubeA, Place(Moving(t, CubeA)!.Value, SpotA))), Moving);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Object, Is.EqualTo(CubeA));
            Assert.That(fixations[0].Duration, Is.EqualTo(1).Within(1 / Rate + 1e-9));
            Assert.That(Vector3.Distance(fixations[0].LocalCentroid, SpotA), Is.LessThan(0.001f));
        }

        [Test]
        public void AHeadTurningWhileTheEyesHoldASpot_IsOneFixation()
        {
            // The head yaws at 60°/s and moves at 0.5 m/s, the eyes counter-rotating on the spot (VOR).
            var spot = Place(PoseA, SpotA);
            var samples = Times(0, 1).Select(t =>
            {
                var eye = Eye + Vector3.right * 0.5f * (float)t;
                var head = Quaternion.Euler(0, 60 * (float)t - 30, 0);
                var gaze = Quaternion.LookRotation(spot - eye);
                // The eye's rotation in the head, as the tracker reports it, placed back in the world.
                var inHead = Quaternion.Inverse(head) * gaze;
                return (new GazeSample(t, new Pose(eye, head * inHead)),
                    (PickHit?)new PickHit(CubeA, null, spot, eye - spot, Vector3.Distance(eye, spot)));
            });

            var fixations = Detect(samples, Static);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Duration, Is.EqualTo(1).Within(1 / Rate + 1e-9));
        }

        [TestCase(0.05, 1)]
        [TestCase(0.15, 2)]
        public void AGapInTheGaze_IsBridged_UpTo75Ms(double gap, int expected)
        {
            var spot = Place(PoseA, SpotA);
            var samples = Times(0, 0.3).Concat(Times(0.3 + gap, 0.6 + gap)).Select(t => Looking(t, Eye, CubeA, spot));

            Assert.That(Detect(samples, Static), Has.Count.EqualTo(expected));
        }

        [Test]
        public void TwoStraySamples_DoNotSplitAFixation()
        {
            var spot = Place(PoseA, SpotA);
            var times = Times(0, 0.6).ToList();
            // Two samples in a row 10° off, e.g. a tracking glitch.
            var samples = times.Select((t, i) => i is 30 or 31
                ? LookingAtTheSky(t, Eye, Quaternion.Euler(0, 10, 0) * (spot - Eye))
                : Looking(t, Eye, CubeA, spot));

            var fixations = Detect(samples, Static);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Duration, Is.EqualTo(times[^1]).Within(1e-9));
        }

        // The gaze around a spot of A, a yaw of so many degrees from it, from the eye.
        private static Vector3 Around(Vector3 spot, float degrees) =>
            Eye + Quaternion.AngleAxis(degrees, Vector3.up) * (spot - Eye);

        [Test]
        public void TrackerNoiseStrayingPastTheDispersion_DoesNotSplitAFixation()
        {
            // 0.4° left of the spot, two samples 1.1° from there, then 0.3° right of it: two windows in a row, one
            // sample apart, their spots 0.7° apart, which merge within 1° (Hooge et al. 2022).
            var spot = Place(PoseA, SpotA);
            var samples = Times(0, 0.6).Select((t, i) =>
                Looking(t, Eye, CubeA, Around(spot, i < 36 ? -0.4f : i < 38 ? 0.7f : 0.3f)));

            Assert.That(Detect(samples, Static), Has.Count.EqualTo(1));
        }

        [Test]
        public void AFixationWhoseFirstWindowIsOffTheSpot_MergesWithTheOneBefore_ByItsSpotAsAWhole()
        {
            // On the spot, two samples 3° off, 150 ms 1.2° off, e.g. after a corrective saccade, two samples 3° off,
            // then 0.4° off: the second fixation, of both windows, is 0.6° from the first, its first window 1.2°.
            var spot = Place(PoseA, SpotA);
            var samples = Times(0, 1).Select((t, i) => Looking(t, Eye, CubeA,
                Around(spot, i < 36 ? 0 : i < 38 ? 3 : i < 56 ? 1.2f : i < 58 ? 3 : 0.4f)));

            Assert.That(Detect(samples, Static), Has.Count.EqualTo(1));
        }

        [Test]
        public void ARefixation1Point5DegreesAway_IsAFixationOfItsOwn()
        {
            var spot = Place(PoseA, SpotA);
            var samples = Times(0, 0.6).Select((t, i) => Looking(t, Eye, CubeA, Around(spot, i < 36 ? -0.75f : 0.75f)));

            Assert.That(Detect(samples, Static), Has.Count.EqualTo(2));
        }

        [Test]
        public void AFixationAtAnEdge_GoesToTheObjectMostSamplesHit()
        {
            // A spot at A's silhouette, 0.3° of noise: 2 samples in 5 miss it for B, 3 m behind.
            var spot = Place(PoseA, SpotA);
            var random = new Random(1);
            var samples = Times(0, 0.5).Select((t, i) =>
            {
                var noise = Quaternion.Euler((float)(random.NextDouble() - 0.5) * 0.6f,
                    (float)(random.NextDouble() - 0.5) * 0.6f, 0);
                var direction = noise * (spot - Eye);
                var onA = i % 5 >= 2;
                var point = Eye + direction.normalized * (Vector3.Distance(Eye, spot) + (onA ? 0 : 3));
                return (new GazeSample(t, new Pose(Eye, Quaternion.LookRotation(direction))),
                    (PickHit?)new PickHit(onA ? CubeA : CubeB, null, point, -direction, Vector3.Distance(Eye, point)));
            });

            var fixations = Detect(samples, Static);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Object, Is.EqualTo(CubeA));
            Assert.That(fixations[0].SampleCount, Is.EqualTo(60));
        }

        [Test]
        public void AFixationShorterThan100Ms_IsDropped()
        {
            var a = Place(PoseA, SpotA);
            var samples = Times(0, 0.08).Select(t => Looking(t, Eye, CubeA, a))
                // Then sweeping the sky at 200°/s.
                .Concat(Times(0.08, 0.3)
                    .Select(t => LookingAtTheSky(t, Eye, Quaternion.Euler(0, 200 * (float)t, 0) * Vector3.forward)));

            Assert.That(Detect(samples, Static), Is.Empty);
        }
    
        // The segments of the lines drawn, from start to end.
        private static List<(Vector3 From, Vector3 To)> Segments(Annotations annotations)
        {
            var vertices = annotations.Strokes.LineVertices;
            return Enumerable.Range(0, vertices.Count / 4).Select(q => (vertices[4 * q], vertices[4 * q + 2])).ToList();
        }

        // What the scanpath of these fixations adds to a viewport at that time, the replay holding cube A; moved there
        // first, if given.
        private static Annotations ScanpathAt(IReadOnlyList<GazeFixation> fixations, double time,
            Pose? cubeA = null)
        {
            var scanpath = new Scanpath();
            scanpath.Bind(new ScanpathResult(null, fixations));
            var record = new Record(null);
            record.Ids.Declare(new GameObjectDeclaration
                { Id = 1, Guid = CubeA.ToString(), TransformGuid = Guid.NewGuid().ToString() });
            var replay = PlayerContext.CreatePlayerContext(record, null, false);
            try
            {
                var cube = replay.GetOrCreateGameObjectByIdentifier(new GameObjectIdentifier { Id = 1 });
                var pose = cubeA ?? PoseA;
                cube.transform.SetPositionAndRotation(pose.position, pose.rotation);
                scanpath.OnStart();
                scanpath.OnReplayUpdate(new Viewer.Frame(replay, (ulong)(time * 1e9), 10_000_000, true));
                var annotations = new Annotations();
                scanpath.Draw.Annotate(annotations);
                return annotations;
            }
            finally
            {
                scanpath.OnStop();
                PlayerContext.Destroy(replay);
            }
        }

        // A fixation on a static point, unidentified geometry facing -Z, or on the sky along a direction from the
        // origin.
        private static GazeFixation At(double start, Vector3 point, bool sky = false) => sky
            ? new GazeFixation(start, start + 0.2, FixationTarget.Sky, default, point.normalized, -point.normalized,
                null, Vector3.zero, float.PositiveInfinity, 0.5f, 24)
            : new GazeFixation(start, start + 0.2, FixationTarget.Unidentified, default, point, Vector3.back, point,
                Vector3.zero, point.magnitude, 0.5f, 24);

        [Test]
        public void AFixationOnAnObjectThatMovesLater_IsDrawnWhereTheObjectIsAtTheReplayedTime_ItsSaccadesToo()
        {
            // Spot A of cube A, then 6° away its spot B.
            var fixations = Detect(Times(0, 0.5).Select(t => Looking(t, Eye, CubeA, Place(PoseA, SpotA)))
                .Concat(Times(0.5, 1).Select(t => Looking(t, Eye, CubeA, Place(PoseA, SpotB)))), Static);
            Assert.That(fixations, Has.Count.EqualTo(2));

            foreach (var pose in new[]
                     {
                         PoseA,
                         // Later, the cube moved and turned.
                         new Pose(PoseA.position + new Vector3(2, 0.5f, -1), Quaternion.Euler(20, 150, 0))
                     })
            {
                using var annotations = ScanpathAt(fixations, 2, pose);
                Assert.That(Vector3.Distance(annotations.Labels.Single(label => label.Text == "1").Point,
                    Place(pose, SpotA)), Is.LessThan(0.001f));
                var (from, to) = Segments(annotations).Single();
                Assert.That(Vector3.Distance(from, Place(pose, SpotA)), Is.LessThan(0.001f), "saccade start");
                Assert.That(Vector3.Distance(to, Place(pose, SpotB)), Is.LessThan(0.001f), "saccade end");
                Assert.That(annotations.Strokes.DiscVertices, Has.Count.EqualTo(8), "a disc each");
            }
        }

        [Test]
        public void TheScanpath_DrawsNoSaccadeToOrFromTheSky()
        {
            var a = new Vector3(0, 0, 2);
            var sky = new Vector3(1, 0, 1);
            var b = new Vector3(0, 1, 2);
            var c = new Vector3(1, 1, 2);

            using var annotations = ScanpathAt(new[] { At(0, a), At(0.3, sky, true), At(0.6, b), At(0.9, c) }, 2);

            var spots = new[] { a, sky.normalized, b, c };
            var segments = Segments(annotations);
            Assert.That(segments.Where(segment => spots.Contains(segment.From) && spots.Contains(segment.To)),
                Is.EqualTo(new[] { (b, c) }));
            // The sky's spot is 1 m along the gaze: a dash on from it, away from the eye.
            Assert.That(segments.Any(segment => segment.From == sky.normalized &&
                                                Vector3.Distance(segment.To, sky.normalized * 1.1f) < 1e-5f));
        }

        [Test]
        public void TheScanpath_DrawsTheFixationsStarted_AndEndedWithinTheFade_NumberedAll()
        {
            var points = new[] { new Vector3(0, 0, 2), new Vector3(0, 1, 2), new Vector3(1, 1, 2),
                new Vector3(1, 0, 2) };
            // Ended 19.9 s, 3.1 s and 0 s before, and one not started yet.
            var fixations = new[] { At(0, points[0]), At(16.8, points[1]), At(19.9, points[2]), At(25, points[3]) };

            using var annotations = ScanpathAt(fixations, 20.1);

            Assert.That(annotations.Labels.Select(label => label.Text), Is.EqualTo(new[] { "2", "3" }));
            Assert.That(Segments(annotations), Is.EqualTo(new[] { (points[1], points[2]) }));
        }

        [Test]
        public void TheScanpathsTable_ListsTheFixationsInOrder_WithTheSaccadeToEach()
        {
            var a = new Vector3(0, 0, 2);
            var b = new Vector3(0, 2, 2);

            var table = ScanpathAnalysis.TableOf(new[] { At(0, a), At(0.3, b), At(0.6, b, true) });

            Assert.That(table.Rows.Select(row => row[0]), Is.EqualTo(new object[] { 1, 2, 3 }));
            Assert.That(table.Rows.Select(row => row[3]), Is.EqualTo(new object[] { null, null, null }),
                "Named by the detection only.");
            var amplitude = table.Columns.ToList().IndexOf("Saccade amplitude (°)");
            Assert.That(table.Rows[0][amplitude], Is.Null);
            Assert.That((float)table.Rows[1][amplitude], Is.EqualTo(45).Within(1e-3f));
            // Then along the same gaze, to the sky.
            Assert.That((float)table.Rows[2][amplitude], Is.EqualTo(0).Within(0.05f), "acos is coarse near 0");
            Assert.That(table.Rows[2][table.Columns.ToList().IndexOf("World X (m)")], Is.Null);
        }

        [Test]
        public void ThePerObjectTable_CountsEachObjectsFixations_TheTimeToTheFirst_AndTheRevisits()
        {
            GazeFixation On(RecordedObject<GameObject> obj, string name, double start) => new(start, start + 0.2,
                FixationTarget.Object, obj, Vector3.zero, Vector3.back, Vector3.zero, Vector3.zero, 2, 0.5f, 24)
            {
                Name = name
            };

            // A twice in a row, B, then A again: back on A once.
            var table = ObjectFixations.Table(new[] { On(CubeA, "A", 1), On(CubeA, "A", 1.3), On(CubeB, "B", 1.6),
                On(CubeA, "A", 1.9) }, 0.5);

            Assert.That(table.Columns, Is.EqualTo(new[]
            {
                "Object", "Object id", "Fixations", "Fixation time (s)", "Mean duration (s)",
                "Time to first fixation (s)", "Revisits"
            }));
            Assert.That(table.Rows.Select(row => (row[0], row[1], row[2], row[6])), Is.EqualTo(new[]
            {
                ((object)"A", (object)CubeA.ToString(), (object)3, (object)1),
                ("B", CubeB.ToString(), 1, 0)
            }));
            Assert.That((double)table.Rows[0][3], Is.EqualTo(0.6).Within(1e-9));
            Assert.That((double)table.Rows[1][5], Is.EqualTo(1.1).Within(1e-9));
        }

        [TestCase(0.25, 0.75f)]
        [TestCase(1, 1.5f)]
        // Within bounds: a long one does not cover the others, a short one stays visible.
        [TestCase(4, 2f)]
        [TestCase(0.05, 0.5f)]
        public void AFixationsDisc_HasItsDurationAsArea(double duration, float degrees)
        {
            var fixation = new GazeFixation(0, duration, FixationTarget.Unidentified, default, Vector3.forward * 4,
                Vector3.back, Vector3.forward * 4, Vector3.zero, 4, 0.5f, 24);

            Assert.That(Scanpath.RadiusOf(fixation), Is.EqualTo(4 * Mathf.Tan(degrees * Mathf.Deg2Rad)).Within(1e-5f));
        }
    }
}
