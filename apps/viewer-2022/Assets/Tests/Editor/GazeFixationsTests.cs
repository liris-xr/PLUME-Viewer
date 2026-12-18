using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.GazeFixations;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Random = System.Random;

namespace PLUME.Tests
{
    // The fixations and smooth pursuits of synthetic gaze, at 120 Hz unless told, whose ground truth is known: what
    // each sample looks at, where the objects are.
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
        private static IEnumerable<double> Times(double from, double to, double rate = Rate)
        {
            for (var i = 0; from + i / rate < to - 1e-9; i++)
                yield return from + i / rate;
        }

        // The gaze from the eye at that time, looking at a point of an object, hit there, on that point of its surface.
        private static (GazeSample, PickHit?) Looking(double time, Vector3 eye, RecordedObject<GameObject> obj,
            Vector3 point, SurfacePoint? surface = null) =>
            (new GazeSample(time, new Pose(eye, Quaternion.LookRotation(point - eye))),
                new PickHit(obj, null, point, eye - point, Vector3.Distance(eye, point), surface));

        // The gaze from the eye at that time, looking along a direction at nothing.
        private static (GazeSample, PickHit?) LookingAtTheSky(double time, Vector3 eye, Vector3 direction) =>
            (new GazeSample(time, new Pose(eye, Quaternion.LookRotation(direction))), null);

        // Fed where the objects are, and where the points of their surfaces are, unless locateAt is null; the head
        // still unless headAt tells; the noise of the gaze measured on its samples first, as DetectAsync does.
        private static (IReadOnlyList<GazeFixation> Fixations, IReadOnlyList<SmoothPursuit> Pursuits) DetectAll(
            IEnumerable<(GazeSample Sample, PickHit? Hit)> samples,
            Func<double, RecordedObject<GameObject>, Pose?> poseAt,
            Func<double, SurfacePoint, (Vector3 Position, Vector3 Normal)?> locateAt = null,
            Func<double, Quaternion> headAt = null)
        {
            var all = samples.ToList();
            Quaternion HeadAt(double time) => headAt?.Invoke(time) ?? Quaternion.identity;
            var detector = new GazeFixationDetector(null, GazeFixationDetector.MeasureNoise(all
                .Where(entry => !entry.Sample.Repeats).Select(entry => (entry.Sample.Time,
                    Quaternion.Inverse(HeadAt(entry.Sample.Time)) * entry.Sample.Pose.forward,
                    entry.Sample.Pose.forward)).ToList()));
            foreach (var (sample, hit) in all)
                detector.Add(sample, headAt?.Invoke(sample.Time) ?? Quaternion.identity, hit,
                    obj => poseAt(sample.Time, obj), locateAt == null ? null : point => locateAt(sample.Time, point));
            return (detector.Finish(), detector.Pursuits);
        }

        private static IReadOnlyList<GazeFixation> Detect(IEnumerable<(GazeSample Sample, PickHit? Hit)> samples,
            Func<double, RecordedObject<GameObject>, Pose?> poseAt,
            Func<double, SurfacePoint, (Vector3 Position, Vector3 Normal)?> locateAt = null,
            Func<double, Quaternion> headAt = null) => DetectAll(samples, poseAt, locateAt, headAt).Fixations;

        private static readonly SurfacePoint SurfaceOfA =
            new(new RecordedObject<Renderer>(Guid.NewGuid()), new MeshSample(3, new Vector3(0.2f, 0.3f, 0.5f)));

        [Test]
        public void FollowingASpotOfASurfaceDeformingUnderIt_IsOnePursuitOfIt_WhichTheObjectsFrameWouldSplit()
        {
            // Cube A stays, its surface under the spot rising 0.15 m in 1 s as a skinned hand bends, about 4° from the
            // eye 2 m away: the gaze follows the point of the surface, moving in the world.
            Vector3 SurfaceAt(double time) => Place(PoseA, SpotA) + Vector3.up * 0.15f * (float)time;
            (Vector3, Vector3)? Located(double time, SurfacePoint point) =>
                point == SurfaceOfA ? (SurfaceAt(time), Vector3.back) : null;
            var samples = Times(0, 1).Select(t => Looking(t, Eye, CubeA, SurfaceAt(t), SurfaceOfA)).ToList();

            var (fixations, pursuits) = DetectAll(samples, Static, Located);

            Assert.That(fixations, Is.Empty);
            Assert.That(pursuits, Has.Count.EqualTo(1));
            Assert.That(pursuits[0].Object, Is.EqualTo(CubeA));
            Assert.That(pursuits[0].Duration, Is.EqualTo(1).Within(1 / Rate + 1e-9));
            // Along the point of the surface, in the world.
            Assert.That(Vector3.Distance(Placed(pursuits[0].Path[0]), SurfaceAt(0)), Is.LessThan(0.002f));
            Assert.That(Vector3.Distance(Placed(pursuits[0].Path[^1]), SurfaceAt(pursuits[0].End)),
                Is.LessThan(0.002f));
            // Placed where the object is, as when its surface cannot be located, the spot leaves the gaze: it moves
            // over the object.
            Assert.That(Detect(samples, Static), Has.None.Matches<GazeFixation>(fixation => fixation.Duration > 0.5));
        }

        [Test]
        public void AFixationOnARigidObject_IsTheSame_LocatedOnItsSurface_OrNotFromSomeTimeOn()
        {
            // As in FollowingASpotOfAMovingObject_IsASmoothPursuitOfIt, the gaze hitting A's surface, then a saccade
            // to B.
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

            var (expected, expectedPursuits) = DetectAll(samples, Moving);
            foreach (var (located, pursuits) in new[]
                     {
                         DetectAll(samples, Moving, Located), DetectAll(samples, Moving, LocatedUntilHalf)
                     })
            {
                Assert.That(pursuits, Has.Count.EqualTo(1));
                Assert.That(pursuits[0].Object, Is.EqualTo(CubeA));
                Assert.That(pursuits[0].Start, Is.EqualTo(expectedPursuits[0].Start));
                Assert.That(pursuits[0].End, Is.EqualTo(expectedPursuits[0].End));
                Assert.That(Vector3.Distance(Placed(pursuits[0].Path[^1]),
                    Placed(expectedPursuits[0].Path[^1])), Is.LessThan(1e-4f));
                Assert.That(located, Has.Count.EqualTo(1));
                for (var i = 0; i < 1; i++)
                {
                    Assert.That(located[i].Object, Is.EqualTo(expected[i].Object));
                    Assert.That(located[i].Start, Is.EqualTo(expected[i].Start));
                    Assert.That(located[i].End, Is.EqualTo(expected[i].End));
                    Assert.That(Vector3.Distance(located[i].Spot.Local, expected[i].Spot.Local),
                        Is.LessThan(1e-4f));
                    Assert.That(Vector3.Distance(located[i].WorldCentroid!.Value, expected[i].WorldCentroid!.Value),
                        Is.LessThan(1e-4f));
                    Assert.That(located[i].Dispersion, Is.EqualTo(expected[i].Dispersion).Within(0.05f));
                }
            }

            Assert.That(Vector3.Distance(Placed(expectedPursuits[0].Path[0]),
                Place(Moving(0, CubeA)!.Value, spot)), Is.LessThan(0.001f));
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
            Assert.That(Vector3.Distance(fixations[0].Spot.Local, SpotA), Is.LessThan(0.001f));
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
            Assert.That(Vector3.Distance(fixations[1].Spot.Local, SpotB), Is.LessThan(0.001f));
        }

        [Test]
        public void FollowingASpotOfAMovingObject_IsASmoothPursuitOfIt()
        {
            // Cube A moves at 1 m/s and spins at 90°/s, 2 m from the eye: about 30°/s, a saccade to I-VT in the
            // world, held by the window on A, a pursuit as the spot moves in the world.
            Pose? Moving(double time, RecordedObject<GameObject> obj) => obj == CubeA
                ? new Pose(PoseA.position + Vector3.right * (float)(time - 0.5), Quaternion.Euler(0, 90 * (float)time, 0))
                : null;

            var (fixations, pursuits) = DetectAll(
                Times(0, 1).Select(t => Looking(t, Eye, CubeA, Place(Moving(t, CubeA)!.Value, SpotA))), Moving);

            Assert.That(fixations, Is.Empty);
            Assert.That(pursuits, Has.Count.EqualTo(1));
            Assert.That(pursuits[0].Target, Is.EqualTo(FixationTarget.Object));
            Assert.That(pursuits[0].Object, Is.EqualTo(CubeA));
            Assert.That(pursuits[0].Duration, Is.EqualTo(1).Within(1 / Rate + 1e-9));
            var start = Place(Moving(0, CubeA)!.Value, SpotA);
            Assert.That(Vector3.Distance(Placed(pursuits[0].Path[0]), start), Is.LessThan(0.001f));
        }

        [Test]
        public void AHeadTurningWhileTheEyesHoldASpot_IsOneFixation()
        {
            // The head yaws at 60°/s and moves at 0.5 m/s, the eyes counter-rotating on the spot (VOR).
            Quaternion HeadAt(double t) => Quaternion.Euler(0, 60 * (float)t - 30, 0);
            var spot = Place(PoseA, SpotA);
            var samples = Times(0, 1).Select(t =>
            {
                var eye = Eye + Vector3.right * 0.5f * (float)t;
                var head = HeadAt(t);
                var gaze = Quaternion.LookRotation(spot - eye);
                // The eye's rotation in the head, as the tracker reports it, placed back in the world.
                var inHead = Quaternion.Inverse(head) * gaze;
                return (new GazeSample(t, new Pose(eye, head * inHead)),
                    (PickHit?)new PickHit(CubeA, null, spot, eye - spot, Vector3.Distance(eye, spot)));
            });

            var (fixations, pursuits) = DetectAll(samples, Static, headAt: HeadAt);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Duration, Is.EqualTo(1).Within(1 / Rate + 1e-9));
            Assert.That(pursuits, Is.Empty);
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

        // What the scanpath of these fixations and pursuits adds to a viewport at that time, the replay holding cube A;
        // moved there first, if given; its fixations grouped unless told, its trail the recent, fading, unless told.
        private static Annotations ScanpathAt(IReadOnlyList<GazeFixation> fixations, double time,
            Pose? cubeA = null, IReadOnlyList<SmoothPursuit> pursuits = null, bool grouped = true,
            ScanpathTrail trail = ScanpathTrail.Recent, bool fade = true)
        {
            var scanpath = new Scanpath();
            scanpath.Bind(new ScanpathResult(null, fixations, pursuits));
            scanpath.Parameters.GroupFixations = grouped;
            scanpath.Parameters.Trail = trail;
            scanpath.Parameters.Fade = fade;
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

        // Where a pursuit's point is, off any object.
        private static Vector3 Placed(PursuitPoint point) => point.Spot.PlaceIn(_ => null)!.Value.Position;

        // A fixation on a static point, unidentified geometry facing -Z, or on the sky along a direction from the
        // origin.
        private static GazeFixation At(double start, Vector3 point, bool sky = false) => sky
            ? new GazeFixation(start, start + 0.2,
                new AnchoredSpot(FixationTarget.Sky, default, point.normalized, -point.normalized), null,
                Vector3.zero, float.PositiveInfinity, 0.5f, 24)
            : new GazeFixation(start, start + 0.2,
                new AnchoredSpot(FixationTarget.Unidentified, default, point, Vector3.back), point, Vector3.zero,
                point.magnitude, 0.5f, 24);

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

        [TestCase(ScanpathTrail.UpToNow, new[] { "1", "2", "3" })]
        [TestCase(ScanpathTrail.Whole, new[] { "1", "2", "3", "4" })]
        public void TheScanpathsTrail_DrawsUpToNow_OrTheWholeRecord(ScanpathTrail trail, string[] numbers)
        {
            var points = new[] { new Vector3(0, 0, 2), new Vector3(0, 1, 2), new Vector3(1, 1, 2),
                new Vector3(1, 0, 2) };
            var fixations = new[] { At(0, points[0]), At(16.8, points[1]), At(19.9, points[2]), At(25, points[3]) };

            // Unfaded, every one drawn keeps its number.
            using var annotations = ScanpathAt(fixations, 20.1, trail: trail, fade: false);

            Assert.That(annotations.Labels.Select(label => label.Text), Is.EqualTo(numbers));
        }

        [Test]
        public void TheScanpath_FadesItsTrailUpToNow_TheOldestLosingItsNumber()
        {
            var points = new[] { new Vector3(0, 0, 2), new Vector3(0, 1, 2), new Vector3(1, 1, 2) };
            // Ended 19.9 s, 3.1 s and 0 s before: the first faded over the 20.1 s since the start.
            var fixations = new[] { At(0, points[0]), At(16.8, points[1]), At(19.9, points[2]) };

            using var annotations = ScanpathAt(fixations, 20.1, trail: ScanpathTrail.UpToNow);

            Assert.That(annotations.Labels.Select(label => label.Text), Is.EqualTo(new[] { "2", "3" }));
            Assert.That(Segments(annotations), Has.Count.EqualTo(2), "faded, the first is still drawn");
        }

        [Test]
        public void TheScanpathsTable_ListsTheFixationsInOrder_WithTheSaccadeToEach()
        {
            var a = new Vector3(0, 0, 2);
            var b = new Vector3(0, 2, 2);

            var table = ScanpathAnalysis.TableOf(new[] { At(0, a), At(0.3, b), At(0.6, b, true) });

            Assert.That(table.Rows.Select(row => row[0]), Is.EqualTo(new object[] { 1, 2, 3 }));
            Assert.That(table.Rows.Select(row => row[1]),
                Is.EqualTo(new object[] { "Fixation", "Fixation", "Fixation" }));
            Assert.That(table.Rows.Select(row => row[4]), Is.EqualTo(new object[] { null, null, null }),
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
                new AnchoredSpot(FixationTarget.Object, obj, Vector3.zero, Vector3.back), Vector3.zero, Vector3.zero,
                2, 0.5f, 24)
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
            var fixation = new GazeFixation(0, duration,
                new AnchoredSpot(FixationTarget.Unidentified, default, Vector3.forward * 4, Vector3.back),
                Vector3.forward * 4, Vector3.zero, 4, 0.5f, 24);

            Assert.That(Scanpath.RadiusOf(fixation), Is.EqualTo(4 * Mathf.Tan(degrees * Mathf.Deg2Rad)).Within(1e-5f));
        }

        // A fixation of cube A on a spot of its frame, seen from 2 m.
        private static GazeFixation OnA(double start, Vector3 spot, double duration = 0.2) => new(start,
            start + duration, new AnchoredSpot(FixationTarget.Object, CubeA, spot, Vector3.back), Place(PoseA, spot),
            Eye, 2, 0.5f, 24);

        private static IReadOnlyList<(GazeFixation, SmoothPursuit)> Events(params GazeFixation[] fixations) =>
            ScanpathAnalysis.InOrder(fixations, Array.Empty<SmoothPursuit>());

        [Test]
        public void FixationsGroup_WithinTheRadiusOfTheirGroupsFirst_OnTheSameObject_InOrderOrNot()
        {
            // 1° at 2 m is 3.5 cm.
            var fixations = new[]
            {
                OnA(0, Vector3.zero), OnA(0.3, new Vector3(0.02f, 0, 0)),
                // Elsewhere, then back.
                OnA(0.6, new Vector3(0.3f, 0, 0)), OnA(0.9, new Vector3(0, 0.02f, 0)),
                // 5 cm from the first, 1 cm from the next: their own group, not chained to the first.
                OnA(1.2, new Vector3(0.05f, 0, 0)), OnA(1.5, new Vector3(0.06f, 0, 0)),
                // The first's spot, on cube B.
                new GazeFixation(1.8, 2, new AnchoredSpot(FixationTarget.Object, CubeB, Vector3.zero, Vector3.back),
                    Vector3.zero, Eye, 2, 0.5f, 24),
                At(2.1, Vector3.forward, true), At(2.4, Vector3.forward, true)
            };

            Assert.That(Scanpath.GroupsOf(Events(fixations), 1), Is.EqualTo(new[] { 0, 0, 2, 0, 4, 4, 6, 7, 8 }));
            Assert.That(Scanpath.GroupsOf(Events(fixations), 0.5f), Is.EqualTo(new[] { 0, 1, 2, 3, 4, 4, 6, 7, 8 }));
        }

        [TestCase(new[] { 5 }, "5")]
        [TestCase(new[] { 1, 3 }, "1, 3")]
        [TestCase(new[] { 30, 31, 32, 33, 34, 35, 36, 37 }, "30–37")]
        [TestCase(new[] { 12, 30, 31, 32, 33 }, "12, 30–33")]
        [TestCase(new[] { 1, 2, 4, 6, 7, 8 }, "1–2, 4, 6–8")]
        public void AGroupsLabel_ListsItsNumbers_RunsAsRanges(int[] numbers, string label) =>
            Assert.That(Scanpath.RangeList(numbers), Is.EqualTo(label));

        [Test]
        public void AGroup_IsOneDisc_AtItsSpotsMeanByDuration_FollowingItsObject_NumberedWithAllOfItsFixations()
        {
            var a = new Vector3(0, 0, -0.25f);
            var a2 = new Vector3(0.02f, 0, -0.25f);
            var b = new Vector3(0, 0.3f, -0.25f);
            // Three times as long on a2.
            var fixations = new[] { OnA(0, a), OnA(0.3, b), OnA(0.6, a2, 0.6) };
            var moved = new Pose(PoseA.position + new Vector3(1, 0.5f, -1), Quaternion.Euler(20, 150, 0));
            var mean = Place(moved, (a + 3 * a2) / 4);

            using var annotations = ScanpathAt(fixations, 2, moved);

            Assert.That(annotations.Labels.Select(label => label.Text), Is.EqualTo(new[] { "2", "1, 3" }));
            var group = annotations.Labels[1];
            Assert.That(Vector3.Distance(group.Point, mean), Is.LessThan(1e-4f));
            Assert.That(group.Details, Does.StartWith("2 fixations, ").And.Contains("\n#1 at ").And.Contains("\n#3 at "));
            Assert.That(annotations.Labels[0].Details, Is.Null, "A fixation alone has nothing more to tell.");
            Assert.That(annotations.Strokes.DiscVertices, Has.Count.EqualTo(8), "a disc each");
            // To b and back.
            var segments = Segments(annotations);
            Assert.That(segments, Has.Count.EqualTo(2));
            Assert.That(Vector3.Distance(segments[0].From, mean) + Vector3.Distance(segments[0].To, Place(moved, b)) +
                        Vector3.Distance(segments[1].From, Place(moved, b)) + Vector3.Distance(segments[1].To, mean),
                Is.LessThan(1e-4f));
        }

        [Test]
        public void Ungrouped_EachFixationIsDrawn_AsBefore()
        {
            var a = new Vector3(0, 0, 2);
            var a2 = new Vector3(0.01f, 0, 2);
            var b = new Vector3(0, 1, 2);

            using var annotations = ScanpathAt(new[] { At(0, a), At(0.3, b), At(0.6, a2) }, 2, grouped: false);

            Assert.That(annotations.Labels.Select(label => (label.Text, label.Point, label.Details)),
                Is.EqualTo(new[] { ("1", a, (string)null), ("2", b, null), ("3", a2, null) }));
            Assert.That(Segments(annotations), Is.EqualTo(new[] { (a, b), (b, a2) }));
            Assert.That(annotations.Strokes.DiscVertices, Has.Count.EqualTo(12), "a disc each");
        }

        [Test]
        public void AGroup_ShowsItsFixationsShown_AsTheReplayGoesOn()
        {
            var a = new Vector3(0, 0, 2);
            var a2 = new Vector3(0.01f, 0, 2);
            var b = new Vector3(0, 1, 2);
            var fixations = new[] { At(0, a), At(3, b), At(4, a2), At(4.3, a) };

            string[] LabelsAt(double time)
            {
                using var annotations = ScanpathAt(fixations, time);
                return annotations.Labels.Select(label => label.Text).ToArray();
            }

            Assert.That(LabelsAt(0.1), Is.EqualTo(new[] { "1" }));
            Assert.That(LabelsAt(4.1), Is.EqualTo(new[] { "2", "1, 3" }));
            Assert.That(LabelsAt(4.4), Is.EqualTo(new[] { "2", "1, 3–4" }));
            // The first faded out: its group goes on without it.
            Assert.That(LabelsAt(5.3), Is.EqualTo(new[] { "2", "3–4" }));
        }

        [Test]
        public void TheScanpath_AllocatesNothingPerUpdate_With300FixationsShown()
        {
            // Clusters of five on cube A, and of five on unidentified geometry, in turns.
            var fixations = Enumerable.Range(0, 300).Select(i => i % 2 == 0
                ? OnA(i * 0.02, new Vector3(i / 10 * 0.1f, 0.005f * (i % 5), -0.25f), 0.015)
                : At(i * 0.02, new Vector3(i / 10 * 0.1f, 1, 2))).ToArray();
            var scanpath = new Scanpath();
            scanpath.Bind(new ScanpathResult(null, fixations));
            scanpath.Parameters.TrailLength = 10;
            var record = new Record(null);
            record.Ids.Declare(new GameObjectDeclaration
                { Id = 1, Guid = CubeA.ToString(), TransformGuid = Guid.NewGuid().ToString() });
            var replay = PlayerContext.CreatePlayerContext(record, null, false);
            try
            {
                var cube = replay.GetOrCreateGameObjectByIdentifier(new GameObjectIdentifier { Id = 1 });
                cube.transform.SetPositionAndRotation(PoseA.position, PoseA.rotation);
                scanpath.OnStart();
                // All shown, fading: none starts nor ends.
                const int frames = 100;
                var replayed = Enumerable.Range(0, frames + 1)
                    .Select(frame => new Viewer.Frame(replay, (ulong)((6.5 + frame * 0.011) * 1e9), 10_000_000, true))
                    .ToArray();

                // The first makes the groups, their labels and the drawing's arrays, the second its pool of them.
                scanpath.OnReplayUpdate(replayed[0]);
                scanpath.Draw.Clear();
                scanpath.OnReplayUpdate(replayed[0]);
                var watch = new Stopwatch();

                void Play()
                {
                    watch.Start();
                    for (var frame = 1; frame <= frames; frame++)
                    {
                        scanpath.Draw.Clear();
                        scanpath.OnReplayUpdate(replayed[frame]);
                    }

                    watch.Stop();
                }

                // Unity's profiler counts it: GC.GetAllocatedBytesForCurrentThread is always 0 on its Mono.
                Assert.That(Play, Is.Not.AllocatingGCMemory());
                TestContext.Out.WriteLine(
                    $"Scanpath of 300 fixations: {watch.Elapsed.TotalMilliseconds / frames:F3} ms an update");
            }
            finally
            {
                scanpath.OnStop();
                PlayerContext.Destroy(replay);
            }
        }

        // A gaze direction turned by Gaussian noise of a standard deviation in degrees about two axes.
        private static Vector3 Noisy(Random random, Vector3 direction, double sigma)
        {
            double Gaussian() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) *
                                 Math.Cos(2 * Math.PI * random.NextDouble());
            return Quaternion.Euler((float)(Gaussian() * sigma), (float)(Gaussian() * sigma), 0) * direction;
        }

        // The gaze from the eye at that time along a noisy direction towards a spot of an object, hit where it passes
        // at the spot's distance.
        private static (GazeSample, PickHit?) LookingAround(double time, RecordedObject<GameObject> obj, Vector3 spot,
            Random random, double sigma)
        {
            var direction = Noisy(random, spot - Eye, sigma);
            var point = Eye + direction.normalized * Vector3.Distance(Eye, spot);
            return (new GazeSample(time, new Pose(Eye, Quaternion.LookRotation(direction))),
                new PickHit(obj, null, point, -direction, Vector3.Distance(Eye, point)));
        }

        // The gaze from the eye along a noisy direction, hitting static geometry the record does not identify, a wall
        // facing the eye 2 m away.
        private static (GazeSample, PickHit?) LookingAtTheWall(double time, Vector3 direction, Random random,
            double sigma)
        {
            var noisy = Noisy(random, direction, sigma).normalized;
            var distance = 2 / noisy.z;
            return (new GazeSample(time, new Pose(Eye, Quaternion.LookRotation(noisy))),
                new PickHit(default, null, Eye + noisy * distance, Vector3.back, distance));
        }

        // A saccade's samples from one spot to another in [start, end), through the sky, its first already a sample's
        // step from the spot.
        private static IEnumerable<(GazeSample, PickHit?)> Saccade(Vector3 from, Vector3 to, double start, double end,
            double rate) => Times(start, end, rate).Select(t => LookingAtTheSky(t, Eye,
            Vector3.Slerp(from - Eye, to - Eye, (float)((t - start + 1 / rate) / (end - start + 1 / rate)))));

        [TestCase(90)]
        [TestCase(120)]
        [TestCase(200)]
        public void FixationsBetweenSaccades_AreFound_ToTheSample(double rate)
        {
            // 0.2° of noise: 400 ms on A, a 10° saccade in 40 ms, 300 ms on B, a 5° one in 30 ms, 350 ms on A again.
            var random = new Random(3);
            var a = Place(PoseA, SpotA);
            var b = Eye + Quaternion.Euler(0, -10, 0) * (a - Eye);
            var c = Eye + Quaternion.Euler(-5, 0, 0) * (b - Eye);
            var spans = new[] { (0.0, 0.4, CubeA, a), (0.44, 0.74, CubeB, b), (0.77, 1.12, CubeA, c) };
            var samples = new List<(GazeSample, PickHit?)>();
            for (var i = 0; i < spans.Length; i++)
            {
                var (start, end, obj, spot) = spans[i];
                if (i > 0)
                    samples.AddRange(Saccade(spans[i - 1].Item4, spot, spans[i - 1].Item2, start, rate));
                samples.AddRange(Times(start, end, rate).Select(t => LookingAround(t, obj, spot, random, 0.2)));
            }

            var (fixations, pursuits) = DetectAll(samples, Static);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations.Select(fixation => fixation.Object), Is.EqualTo(new[] { CubeA, CubeB, CubeA }));
            for (var i = 0; i < spans.Length; i++)
            {
                var times = Times(spans[i].Item1, spans[i].Item2, rate).ToList();
                Assert.That(fixations[i].Start, Is.EqualTo(times[0]).Within(1 / rate + 1e-9), $"start of {i}");
                Assert.That(fixations[i].End, Is.EqualTo(times[^1]).Within(1 / rate + 1e-9), $"end of {i}");
            }
        }

        [Test]
        public void OnAStaticScene_TheFixations_AreThoseOfTheDispersionThresholdAlone()
        {
            // Those found by the object-anchored I-DT detector before saccades and pursuits were told apart: start,
            // end, object.
            var expected = new[]
            {
                (0, 0.44166666666666721, CubeA), (0.49166666666666736, 0.70833333333333326, CubeA),
                (0.77499999999999969, 0.89999999999999925, CubeB), (0.98333333333333228, 1.1999999999999982, CubeA),
                (1.2416666666666647, 1.4833333333333305, CubeA), (1.6916666666666631, 1.9249999999999956, CubeA),
                (1.9666666666666621, 2.2416666666666614, CubeA), (2.6333333333333266, 3.1333333333333249, CubeA),
                (3.1666666666666581, 3.4749999999999903, CubeA), (3.5333333333333234, 3.8833333333333222, CubeB),
                (3.9499999999999886, 4.29166666666667, CubeA), (4.3000000000000034, 4.6250000000000195, CubeA),
                (4.6333333333333533, 5.1000000000000432, CubeB), (5.1500000000000457, 5.4500000000000606, CubeA)
            };

            var (fixations, pursuits) = DetectAll(StaticScene(), Static);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations.Select(fixation => fixation.Object),
                Is.EqualTo(expected.Select(entry => entry.Item3)));
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.That(fixations[i].Start, Is.EqualTo(expected[i].Item1).Within(1 / Rate + 1e-9), $"start of {i}");
                Assert.That(fixations[i].End, Is.EqualTo(expected[i].Item2).Within(1 / Rate + 1e-9), $"end of {i}");
            }
        }

        // 16 fixations of 80 to 600 ms on spots of A and B, 0.2° of noise, main-sequence saccades through the sky
        // between them, a 150 ms blink in the 9th, at 120 Hz.
        private static List<(GazeSample Sample, PickHit? Hit)> StaticScene()
        {
            var random = new Random(7);
            var samples = new List<(GazeSample, PickHit?)>();
            var time = 0.0;
            const double step = 1 / Rate;
            Vector3? last = null;
            for (var f = 0; f < 16; f++)
            {
                var obj = f % 3 == 2 ? CubeB : CubeA;
                var spot = Place(obj == CubeA ? PoseA : PoseB, new Vector3((float)(random.NextDouble() - 0.5) * 0.5f,
                    (float)(random.NextDouble() - 0.5) * 0.5f, -0.25f));
                if (last is { } from)
                {
                    var amplitude = Vector3.Angle(from - Eye, spot - Eye);
                    var duration = 0.021 + 0.0022 * amplitude;
                    for (var end = time + duration; time < end; time += step)
                        samples.Add((new GazeSample(time, new Pose(Eye, Quaternion.LookRotation(
                            Vector3.Slerp(from - Eye, spot - Eye, (float)(1 - (end - time) / duration))))), null));
                }

                var fixation = f == 5 ? 0.08 : 0.12 + random.NextDouble() * 0.48;
                for (var end = time + fixation; time < end; time += step)
                {
                    if (f == 8 && time > end - fixation / 2 - 0.075 && time < end - fixation / 2 + 0.075)
                        continue;
                    var direction = Noisy(random, spot - Eye, 0.2);
                    var point = Eye + direction.normalized * Vector3.Distance(Eye, spot);
                    samples.Add((new GazeSample(time, new Pose(Eye, Quaternion.LookRotation(direction))),
                        new PickHit(obj, null, point, -direction, Vector3.Distance(Eye, point))));
                }

                last = spot;
            }

            return samples;
        }

        // The gaze following a target sliding over the wall at a speed, in degrees per second, from 30° left of ahead,
        // from a time for a duration, with 0.2° of noise unless told.
        private static IEnumerable<(GazeSample, PickHit?)> Pursuing(double speed, double start, double duration,
            double rate, Random random, double sigma = 0.2) => Times(start, start + duration, rate).Select(t =>
            LookingAtTheWall(t, Quaternion.Euler(0, (float)(-30 + speed * (t - start)), 0) * Vector3.forward, random,
                sigma));

        [TestCase(90, 10)]
        [TestCase(120, 15)]
        [TestCase(200, 25)]
        [TestCase(120, 25)]
        public void FollowingATargetMovingOverStaticGeometry_IsOneSmoothPursuit(double rate, double speed)
        {
            // Slow enough, the gaze stays within the dispersion for longer than a fixation: still no fixation.
            var (fixations, pursuits) = DetectAll(Pursuing(speed, 0, 1, rate, new Random(5)), Static);

            Assert.That(fixations, Is.Empty);
            Assert.That(pursuits, Has.Count.EqualTo(1));
            var pursuit = pursuits[0];
            Assert.That(pursuit.Target, Is.EqualTo(FixationTarget.Unidentified));
            Assert.That(pursuit.Start, Is.EqualTo(0).Within(0.05));
            Assert.That(pursuit.End, Is.EqualTo(1).Within(0.05));
            Assert.That(pursuit.MeanVelocity, Is.EqualTo(speed).Within(speed * 0.1));
            Assert.That(pursuit.AngularLength, Is.EqualTo(speed * pursuit.Duration).Within(speed * 0.1));
            // Its path over the wall, from its first sample to its last, its points at least 1° apart.
            Assert.That(pursuit.Path[0].Time, Is.EqualTo(pursuit.Start));
            Assert.That(pursuit.Path[^1].Time, Is.EqualTo(pursuit.End));
            Assert.That(pursuit.Path.Count, Is.InRange(speed * 0.5, speed * 1.5 + 2));
            Assert.That(pursuit.Path.All(point => Mathf.Abs(Placed(point).z - 2) < 1e-3f));
        }

        [TestCase(90)]
        [TestCase(120)]
        [TestCase(200)]
        public void ANoisyStaticFixation_IsOneFixation_NoPursuit(double rate)
        {
            // 0.3° of noise, about the precision of VR eye trackers, for 2 s.
            var random = new Random(11);
            var spot = Place(PoseA, SpotA);

            var (fixations, pursuits) =
                DetectAll(Times(0, 2, rate).Select(t => LookingAround(t, CubeA, spot, random, 0.3)), Static);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Duration, Is.EqualTo(2).Within(2 / rate + 1e-9));
        }

        [Test]
        public void AFixationDriftingSlowly_TooNoisyForAPursuit_StaysAFixation()
        {
            // 2.5°/s over the wall for 1.6 s with 0.35° of noise: each of the fixations moving as a whole, but not
            // beyond the noise over a pursuit's 200 ms lines.
            var random = new Random(23);

            var (fixations, pursuits) = DetectAll(Pursuing(2.5, 0, 1.6, Rate, random, 0.35), Static);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations.Sum(fixation => fixation.Duration), Is.GreaterThan(1.4));
        }

        [Test]
        public void AFixation_ThenAPursuit_ThenAFixation_AreTold_TheSaccadesBetweenThemLeftOut()
        {
            var random = new Random(13);
            // 300 ms ahead-left on the wall, a 10° saccade, a 15°/s pursuit for 600 ms, a 10° saccade, 300 ms still.
            var left = Quaternion.Euler(0, -40, 0) * Vector3.forward;
            var start = Quaternion.Euler(0, -30, 0) * Vector3.forward;
            var end = Quaternion.Euler(0, -21, 0) * Vector3.forward;
            var right = Quaternion.Euler(0, -11, 0) * Vector3.forward;
            var samples = Times(0, 0.3).Select(t => LookingAtTheWall(t, left, random, 0.2))
                .Concat(Saccade(Eye + left, Eye + start, 0.3, 0.34, Rate))
                .Concat(Pursuing(15, 0.34, 0.6, Rate, random))
                .Concat(Saccade(Eye + end, Eye + right, 0.94, 0.98, Rate))
                .Concat(Times(0.98, 1.28).Select(t => LookingAtTheWall(t, right, random, 0.2)));

            var (fixations, pursuits) = DetectAll(samples, Static);

            Assert.That(fixations, Has.Count.EqualTo(2));
            Assert.That(pursuits, Has.Count.EqualTo(1));
            Assert.That(fixations[0].End, Is.LessThan(pursuits[0].Start));
            Assert.That(pursuits[0].Start, Is.EqualTo(0.34).Within(0.05));
            Assert.That(pursuits[0].End, Is.EqualTo(0.94).Within(0.05));
            Assert.That(pursuits[0].End, Is.LessThan(fixations[1].Start));
            Assert.That(pursuits[0].MeanVelocity, Is.EqualTo(15).Within(1.5));

            // In the scanpath's table, in time order, the saccades between them.
            var table = ScanpathAnalysis.TableOf(fixations, pursuits);
            Assert.That(table.Rows.Select(row => row[1]),
                Is.EqualTo(new[] { "Fixation", "Smooth pursuit", "Fixation" }));
            var amplitude = table.Columns.ToList().IndexOf("Saccade amplitude (°)");
            Assert.That((float)table.Rows[1][amplitude], Is.EqualTo(10).Within(1));
            Assert.That((float)table.Rows[2][amplitude], Is.EqualTo(10).Within(1));
            Assert.That((float)table.Rows[1][table.Columns.ToList().IndexOf("Mean velocity (°/s)")],
                Is.EqualTo(15).Within(1.5));
        }

        [TestCase(0.05, 1)]
        [TestCase(0.15, 2)]
        public void AGapInAPursuit_IsBridged_UpTo75Ms(double gap, int expected)
        {
            var random = new Random(17);
            var samples = Pursuing(15, 0, 1, Rate, random).Where(entry =>
                entry.Item1.Time < 0.5 || entry.Item1.Time >= 0.5 + gap);

            Assert.That(DetectAll(samples, Static).Pursuits, Has.Count.EqualTo(expected));
        }

        [Test]
        public void TheScanpath_DrawsAPursuitAsALineAlongItsPath_ThenTheSaccadeToTheNextFixation()
        {
            var random = new Random(19);
            var right = Quaternion.Euler(0, -11, 0) * Vector3.forward;
            var (fixations, pursuits) = DetectAll(Pursuing(15, 0, 0.6, Rate, random)
                .Concat(Saccade(Eye + Quaternion.Euler(0, -21, 0) * Vector3.forward, Eye + right, 0.6, 0.64, Rate))
                .Concat(Times(0.64, 0.94).Select(t => LookingAtTheWall(t, right, random, 0.2))), Static);
            Assert.That((fixations.Count, pursuits.Count), Is.EqualTo((1, 1)));

            using var annotations = ScanpathAt(fixations, 2, pursuits: pursuits);

            var path = pursuits[0].Path.Select(Placed).ToList();
            var segments = Segments(annotations);
            // Its path, then the saccade from its end to the fixation's spot.
            Assert.That(segments.Take(path.Count - 1),
                Is.EqualTo(path.Zip(path.Skip(1), (from, to) => (from, to))));
            Assert.That(segments[path.Count - 1].From, Is.EqualTo(path[^1]));
            Assert.That(Vector3.Distance(segments[path.Count - 1].To, fixations[0].WorldCentroid!.Value),
                Is.LessThan(1e-4f));
            Assert.That(annotations.Labels.Select(label => label.Text), Is.EqualTo(new[] { "1", "2" }));
        }
    }
}
