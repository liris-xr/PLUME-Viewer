using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.GazeFixations;
using UnityEngine;
using Random = System.Random;

namespace PLUME.Tests
{
    // The dispersion of the fixations found, what they are anchored to and what they count as hit, on synthetic gaze at
    // 120 Hz whose ground truth is known; the static eye 1.6 m up, looking along +Z.
    public class GazeFixationDetectorTests
    {
        private const double Rate = 120;
        private static readonly Vector3 Eye = new(0, 1.6f, 0);

        private static IEnumerable<double> Times(double from, double to)
        {
            for (var i = 0; from + i / Rate < to - 1e-9; i++)
                yield return from + i / Rate;
        }

        // The gaze turned so many degrees right and up from ahead, hitting static geometry the record does not
        // identify, a wall facing the eye 2 m away.
        private static (GazeSample, PickHit?, RecordedObject<GameObject>) AtTheWall(double time, float yaw,
            float pitch = 0)
        {
            var direction = Quaternion.Euler(-pitch, yaw, 0) * Vector3.forward;
            var distance = 2 / direction.z;
            return (new GazeSample(time, new Pose(Eye, Quaternion.LookRotation(direction))),
                new PickHit(default, null, Eye + direction * distance, Vector3.back, distance), default);
        }

        private static (IReadOnlyList<GazeFixation> Fixations, IReadOnlyList<SmoothPursuit> Pursuits) Detect(
            IEnumerable<(GazeSample Sample, PickHit? Hit, RecordedObject<GameObject> Unit)> samples,
            Func<double, RecordedObject<GameObject>, Pose?> poseAt, FixationParameters parameters = null)
        {
            var detector = new GazeFixationDetector(parameters);
            foreach (var (sample, hit, unit) in samples)
                detector.Add(sample, Quaternion.identity, hit, obj => poseAt(sample.Time, obj), null, unit);
            return (detector.Finish(), detector.Pursuits);
        }

        private static Pose? Nothing(double time, RecordedObject<GameObject> obj) => null;

        // No outlier, for a fixation's samples to be those from its start to its end.
        private static readonly FixationParameters NoOutlier = new() { MaxOutliers = 0 };

        // The largest angle between the gazes of a fixation's samples and their mean, the eye and the wall static.
        private static float Spread(GazeFixation fixation,
            IEnumerable<(GazeSample Sample, PickHit?, RecordedObject<GameObject>)> samples)
        {
            var gazes = samples.Where(entry => entry.Sample.Time >= fixation.Start && entry.Sample.Time <= fixation.End)
                .Select(entry => entry.Sample.Pose.forward).ToList();
            var mean = gazes.Aggregate(Vector3.zero, (sum, gaze) => sum + gaze).normalized;
            return gazes.Max(gaze => Vector3.Angle(gaze, mean));
        }

        [Test]
        public void TheDispersionReported_IsTheOneTested_WithinTheThreshold_TheMeanMovingAsTheWindowGrows()
        {
            // Each sample 0.95° past the mean of those before: each within 1° of the mean when it comes, which a test
            // against the mean so far takes in, the window walking away from its first samples, by 6° in 3 s.
            var yaws = new List<float> { 0 };
            while (yaws.Count < 360)
                yaws.Add(yaws.Average() + 0.95f);
            var samples = Times(0, 3).Select((t, i) => AtTheWall(t, yaws[i])).ToList();

            var (fixations, _) = Detect(samples, Nothing, NoOutlier);

            Assert.That(fixations, Is.Not.Empty);
            foreach (var fixation in fixations)
            {
                Assert.That(fixation.Dispersion, Is.LessThanOrEqualTo(1));
                Assert.That(fixation.Dispersion, Is.EqualTo(Spread(fixation, samples)).Within(0.01f));
            }
        }

        [Test]
        public void TheDispersionReported_IsThatOfItsSamplesAroundTheirMean_ForNoisyGaze()
        {
            // 0.35° of noise, drifting at 1.5°/s, for 2 s: fixations of a few hundred ms, cut where their samples
            // would spread past 1°.
            var random = new Random(3);
            double Noise() => (random.NextDouble() - 0.5) * 0.7;
            var samples = Times(0, 2).Select(t =>
                AtTheWall(t, (float)(1.5 * t + Noise()), (float)Noise())).ToList();

            var (fixations, _) = Detect(samples, Nothing, NoOutlier);

            Assert.That(fixations.Sum(fixation => fixation.Duration), Is.GreaterThan(1));
            foreach (var fixation in fixations)
            {
                Assert.That(fixation.Dispersion, Is.LessThanOrEqualTo(1));
                Assert.That(fixation.Dispersion, Is.EqualTo(Spread(fixation, samples)).Within(0.01f));
            }
        }

        [Test]
        public void TwoWindowsWhoseMeansAreClose_DoNotMerge_WhenTheirSamplesSpreadPastTheDispersionTogether()
        {
            // 330 ms around 0°, one sample at -0.8°; two samples at 1.2° end it; 320 ms at 0.5°. Their means are
            // 0.56° apart, within the 1° to merge, but merged, the sample at -0.8° is 1.06° from the mean of all.
            var samples = Times(0, 0.66).Select((t, i) =>
                AtTheWall(t, i == 0 ? -0.8f : i < 40 ? 0 : i < 42 ? 1.2f : 0.5f)).ToList();

            var (fixations, _) = Detect(samples, Nothing);

            Assert.That(fixations, Has.Count.EqualTo(2));
            Assert.That(fixations[0].End, Is.LessThan(fixations[1].Start));
            Assert.That(fixations.Select(fixation => fixation.Dispersion), Has.All.LessThanOrEqualTo(1));
        }

        [Test]
        public void AGazeMovingSteadily_LessThanTheTrackersAccuracy_IsAFixation_NoPursuit()
        {
            // 4°/s for 200 ms, 0.8° in all: as fast as a pursuit, but no farther than a fixation drifts.
            var samples = Times(0, 0.2).Select(t => AtTheWall(t, (float)(4 * t))).ToList();

            var (fixations, pursuits) = Detect(samples, Nothing);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations, Has.Count.EqualTo(1));
        }

        [Test]
        public void SamplesRepeatingTheGazeBefore_HoldTheFixationOn_CountingForNothingElse()
        {
            // 300 ms: an eye exactly still, each update repeating the first one's gaze; then 300 ms at 3° left, each
            // update reported again 3 ms later, as the input system does at a frame's start.
            var still = Times(0, 0.3).Select((t, i) => AtTheWall(t, 0))
                .Select((entry, i) => (new GazeSample(entry.Item1.Time, entry.Item1.Pose, i > 0), entry.Item2,
                    entry.Item3));
            var reported = Times(0.31, 0.61).SelectMany(t => new[] { AtTheWall(t, -3), AtTheWall(t + 0.003, -3) })
                .Select((entry, i) => (new GazeSample(entry.Item1.Time, entry.Item1.Pose, i % 2 == 1), entry.Item2,
                    entry.Item3));

            var (fixations, _) = Detect(still.Concat(reported).ToList(), Nothing);

            Assert.That(fixations, Has.Count.EqualTo(2));
            Assert.That(fixations[0].Duration, Is.EqualTo(0.3 - 1 / Rate).Within(1e-9));
            Assert.That(fixations[0].SampleCount, Is.EqualTo(1));
            Assert.That(fixations[1].End, Is.EqualTo(0.61 - 1 / Rate + 0.003).Within(1e-6));
            Assert.That(fixations[1].SampleCount, Is.EqualTo(Times(0.31, 0.61).Count()));
        }

        private static readonly RecordedObject<GameObject> Carried = new(Guid.NewGuid());

        [Test]
        public void AnObjectCarriedAlongTheLineOfSight_UnderAStillGaze_IsAFixationInTheWorld()
        {
            // The eye holds a spot 2 m away, through 0.2° of tremor, while a box is carried towards it along the line
            // of sight, from 0.4 to 0.9 m, its centre 3 cm beside the line to 3 cm on its other side: the gaze slides
            // 6 cm over the box's face, 4 to 9° from where it first hit it as seen from the eye.
            var random = new Random(7);
            var toSpot = (new Vector3(0.4f, 1.2f, 2) - Eye).normalized;
            var beside = Vector3.Cross(toSpot, Vector3.up).normalized;
            Pose? BoxAt(double time, RecordedObject<GameObject> obj)
            {
                var along = (float)(time / 0.45);
                return obj == Carried
                    ? new Pose(Eye + toSpot * (0.45f + 0.5f * along) + beside * (0.03f - 0.06f * along),
                        Quaternion.LookRotation(toSpot))
                    : null;
            }

            var samples = Times(0, 0.45).Select(t =>
            {
                var gaze = (Quaternion.Euler((float)(random.NextDouble() - 0.5) * 0.4f,
                    (float)(random.NextDouble() - 0.5) * 0.4f, 0) * toSpot).normalized;
                // Its front face, 5 cm before its centre, facing the eye.
                var face = BoxAt(t, Carried).Value.position - toSpot * 0.05f;
                var distance = Vector3.Dot(face - Eye, toSpot) / Vector3.Dot(gaze, toSpot);
                return (new GazeSample(t, new Pose(Eye, Quaternion.LookRotation(gaze))),
                    (PickHit?)new PickHit(Carried, null, Eye + gaze * distance, -toSpot, distance),
                    default(RecordedObject<GameObject>));
            }).ToList();

            var (fixations, pursuits) = Detect(samples, BoxAt);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations, Has.Count.EqualTo(1));
            var fixation = fixations[0];
            Assert.That(fixation.Target, Is.EqualTo(FixationTarget.World));
            Assert.That(fixation.Duration, Is.EqualTo(0.45).Within(2 / Rate));
            Assert.That(fixation.Dispersion, Is.LessThan(0.4f));
            // Static, on the line of sight.
            var spot = fixation.PlaceIn(null)!.Value.Spot;
            Assert.That(Vector3.Angle(spot - Eye, toSpot), Is.LessThan(0.2f));
            Assert.That(fixation.WorldCentroid, Is.EqualTo(spot));
        }

        private static readonly RecordedObject<GameObject> Controller = new(Guid.NewGuid());
        private static readonly RecordedObject<GameObject>[] Parts =
            { new(Guid.NewGuid()), new(Guid.NewGuid()), new(Guid.NewGuid()) };

        [TestCase(true)]
        [TestCase(false)]
        public void AFixationOnAnObjectOfSeveralParts_GoesToIt_NotToTheBackgroundAroundThem(bool partsOfOne)
        {
            // A controller's three parts 0.5 m ahead, the gaze holding a spot on them: 9 samples in 20 miss them for
            // the sky, the others split between the parts, 4, 4 and 3.
            var pose = new Pose(Eye + new Vector3(0, -0.2f, 0.5f), Quaternion.identity);
            Pose? Static(double time, RecordedObject<GameObject> obj) => Parts.Contains(obj) ? pose : null;
            var random = new Random(9);
            var samples = Times(0, 0.5).Select((t, i) =>
            {
                var gaze = (Quaternion.Euler((float)(random.NextDouble() - 0.5) * 0.4f,
                    (float)(random.NextDouble() - 0.5) * 0.4f, 0) * (pose.position - Eye)).normalized;
                var sample = new GazeSample(t, new Pose(Eye, Quaternion.LookRotation(gaze)));
                if (i % 20 < 9)
                    return (sample, (PickHit?)null, default(RecordedObject<GameObject>));
                var part = Parts[i % 20 % 3];
                var distance = Vector3.Distance(Eye, pose.position);
                return (sample, new PickHit(part, null, Eye + gaze * distance, -gaze, distance),
                    partsOfOne ? Controller : default);
            }).ToList();

            var (fixations, _) = Detect(samples, Static);

            Assert.That(fixations, Has.Count.EqualTo(1));
            if (partsOfOne)
            {
                Assert.That(fixations[0].Target, Is.EqualTo(FixationTarget.Object));
                Assert.That(Parts, Does.Contain(fixations[0].Object));
            }
            else
                Assert.That(fixations[0].Target, Is.EqualTo(FixationTarget.Sky));
        }
    }
}
