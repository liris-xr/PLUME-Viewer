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
            var detected = detector.Finish();
            return (detected.Fixations, detected.Pursuits);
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
        public void MeasuresHeldOn_HoldTheFixationOn_CountingForNothingElse()
        {
            // 300 ms: an eye exactly still, its first measure held on, each update repeating its gaze; then 300 ms at
            // 3° left, each measure reported again 3 ms later, as the input system does at a frame's start.
            var (first, firstHit, firstUnit) = AtTheWall(0, 0);
            var still = new[]
            {
                (new GazeSample(first.Time, first.Pose, Times(0, 0.3).Last()), firstHit, firstUnit)
            };
            var reported = Times(0.31, 0.61).Select(t => AtTheWall(t, -3))
                .Select(entry => (new GazeSample(entry.Item1.Time, entry.Item1.Pose, entry.Item1.Time + 0.003),
                    entry.Item2, entry.Item3));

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
            var spot = fixation.Spot.PlaceIn(_ => null)!.Value.Position;
            Assert.That(Vector3.Angle(spot - Eye, toSpot), Is.LessThan(0.2f));
            Assert.That(fixation.WorldCentroid, Is.EqualTo(spot));
        }

        // Gaussian noise of eye trackers that filter their gaze, as most do: each axis a first-order autoregressive
        // process, of a standard deviation in degrees, correlated over a time in seconds; at the rate, 2 s per seed.
        private static List<Vector2> Coloured(int count, double sigma, double correlation, int seed)
        {
            var random = new Random(seed);
            double Gaussian() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) *
                                 Math.Cos(2 * Math.PI * random.NextDouble());
            var keep = Math.Exp(-1 / Rate / correlation);
            var noise = new Vector2((float)(sigma * Gaussian()), (float)(sigma * Gaussian()));
            var samples = new List<Vector2>();
            for (var i = 0; i < count; i++)
            {
                noise = noise * (float)keep + new Vector2((float)Gaussian(), (float)Gaussian()) *
                    (float)(sigma * Math.Sqrt(1 - keep * keep));
                samples.Add(noise);
            }

            return samples;
        }

        // The driver of the reference take's: 0.25° of noise in all (0.18° along each axis), correlated over 130 ms, a
        // ratio of RMS sample-to-sample to standard deviation of 0.4, as filtered VR eye trackers have.
        private static List<Vector2> TrackerNoise(int count, int seed = 1) => Coloured(count, 0.18, 0.13, seed);

        // The noise measured on the samples first, as DetectAsync does, the head still.
        private static (IReadOnlyList<GazeFixation> Fixations, IReadOnlyList<SmoothPursuit> Pursuits, GazeNoise Noise)
            DetectMeasured(IReadOnlyList<(GazeSample Sample, PickHit? Hit, RecordedObject<GameObject> Unit)> samples,
                FixationParameters parameters = null)
        {
            var noise = GazeNoise.Measure(samples
                .Select(entry => (entry.Sample.Time, entry.Sample.Pose.forward, entry.Sample.Pose.forward)).ToList(),
                parameters);
            var detector = new GazeFixationDetector(parameters, noise);
            foreach (var (sample, hit, unit) in samples)
                detector.Add(sample, Quaternion.identity, hit, _ => null, null, unit);
            var detected = detector.Finish();
            return (detected.Fixations, detected.Pursuits, noise);
        }

        // Spots looked at in turn on the wall, each for a duration from its yaw and pitch, moving at a speed in degrees
        // per second along the yaw, as in a smooth pursuit, unless 0, with a main-sequence saccade between them (21 ms
        // + 2.2 ms per degree, a smoothstep's profile) and the tracker's noise; a glissade after each saccade when
        // told, overshooting by 5% of its amplitude, settling over 40 ms; each spot's time added to holds unless null.
        private static List<(GazeSample, PickHit?, RecordedObject<GameObject>)> Scanpath(
            IReadOnlyList<(double Duration, float Yaw, float Pitch, float Speed)> spots, bool glissades = false,
            List<(double Start, double End)> holds = null)
        {
            var plan = new List<(double Time, Vector2 Gaze)>();
            var time = 0.0;
            var from = Vector2.zero;
            foreach (var (duration, yaw, pitch, speed) in spots)
            {
                var spot = new Vector2(yaw, pitch);
                if (plan.Count > 0)
                {
                    var saccade = 0.021 + 0.0022 * (spot - from).magnitude;
                    for (var start = time; time < start + saccade; time += 1 / Rate)
                        plan.Add((time,
                            Vector2.Lerp(from, spot, Mathf.SmoothStep(0, 1, (float)((time - start) / saccade)))));
                    for (var start = time; glissades && time < start + 0.04; time += 1 / Rate)
                    {
                        var settling = (float)((time - start) / 0.04);
                        plan.Add((time,
                            spot + (spot - from) * (0.05f * Mathf.Cos(settling * Mathf.PI) * (1 - settling))));
                    }
                }

                var held = time;
                for (var start = time; time < start + duration; time += 1 / Rate)
                    plan.Add((time, spot + new Vector2((float)(speed * (time - start)), 0)));
                holds?.Add((held, time));
                from = plan[^1].Gaze;
            }

            var noise = TrackerNoise(plan.Count);
            return plan.Select((entry, i) =>
                AtTheWall(entry.Time, entry.Gaze.x + noise[i].x, entry.Gaze.y + noise[i].y)).ToList();
        }

        [Test]
        public void ColouredNoiseOnAStillGaze_IsNoSmoothPursuit_AsMeasured()
        {
            // 10 s on one spot: a line fitted to coloured noise over 100–300 ms slopes beyond 3 standard errors of
            // white noise about half the time.
            var samples = TrackerNoise((int)(10 * Rate)).Select((noise, i) => AtTheWall(i / Rate, noise.x, noise.y))
                .ToList();

            var (fixations, pursuits, noise) = DetectMeasured(samples);

            Assert.That(noise.Precision, Is.EqualTo(0.25f).Within(0.05f), "its standard deviation");
            Assert.That(noise.SampleToSample, Is.LessThan(0.5f * noise.Precision), "coloured");
            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations.Sum(fixation => fixation.Duration), Is.GreaterThan(9.8));
        }

        [TestCase(5)]
        [TestCase(10)]
        [TestCase(20)]
        public void ASmoothPursuit_InColouredNoise_IsFound(float speed)
        {
            // 4 s ahead, a 10° saccade, a pursuit for 1 s, a 10° saccade, 4 s still: the noise measured on all of it.
            var samples = Scanpath(new[] { (4.0, 0f, 0f, 0f), (1.0, -10f, 0f, speed), (4.0, speed, 0f, 0f) });

            var (fixations, pursuits, _) = DetectMeasured(samples);

            Assert.That(fixations, Has.Count.EqualTo(2));
            Assert.That(pursuits, Has.Count.EqualTo(1));
            Assert.That(pursuits[0].MeanVelocity, Is.EqualTo(speed).Within(speed * 0.2));
            Assert.That(pursuits[0].Duration, Is.GreaterThan(0.6));
        }

        [Test]
        public void SaccadesOf1Point5To2Point5Degrees_EndTheirFixations_NoSmoothPursuit()
        {
            // 12 spots 1.5, 2 or 2.5° apart, 300 ms each, as a reader's steps or refixations: their saccades slower
            // than 70°/s, faster than the recording's noise lets a saccade be.
            var yaw = 0f;
            var spots = Enumerable.Range(0, 12).Select(i =>
                (0.3, yaw += new[] { 1.5f, 2, 2.5f }[i % 3] * (i % 2 == 0 ? 1 : -1), 0f, 0f)).ToList();

            var holds = new List<(double, double)>();
            var (fixations, pursuits, noise) = DetectMeasured(Scanpath(spots, holds: holds));

            Assert.That(noise.SaccadeVelocity, Is.LessThan(45), "the threshold, adapted");
            Assert.That(pursuits, Is.Empty);
            EachOnOneSpot(fixations, holds);
        }

        // Each fixation on a single spot, each spot with a fixation: none across a saccade.
        private static void EachOnOneSpot(IReadOnlyList<GazeFixation> fixations, List<(double Start, double End)> holds)
        {
            static double Overlap(GazeFixation fixation, (double Start, double End) hold) =>
                Math.Min(fixation.End, hold.End) - Math.Max(fixation.Start, hold.Start);
            foreach (var fixation in fixations)
                Assert.That(holds.Count(hold => Overlap(fixation, hold) > 0.03), Is.EqualTo(1),
                    $"the fixation at {fixation.Start:0.000} s");
            foreach (var hold in holds)
                Assert.That(fixations.Any(fixation => Overlap(fixation, hold) > 0.03),
                    $"the spot at {hold.Start:0.000} s");
        }

        [Test]
        public void SaccadesLandingsAndGlissades_AreNoSmoothPursuit()
        {
            // 30 fixations of 150–400 ms, saccades of 3 to 12° between them, each overshooting then settling.
            var random = new Random(4);
            var at = Vector2.zero;
            var spots = new List<(double, float, float, float)>();
            for (var i = 0; i < 30; i++)
            {
                var direction = (float)(random.NextDouble() * 2 * Math.PI);
                var step = new Vector2(Mathf.Cos(direction), Mathf.Sin(direction)) *
                           (float)(3 + random.NextDouble() * 9);
                at = (at + step).magnitude < 15 ? at + step : at - step;
                spots.Add((0.15 + random.NextDouble() * 0.25, at.x, at.y, 0));
            }

            var holds = new List<(double, double)>();
            var (fixations, pursuits, _) = DetectMeasured(Scanpath(spots, true, holds));

            Assert.That(pursuits, Is.Empty);
            EachOnOneSpot(fixations, holds);
        }

        [Test]
        public void TheSaccadeThresholds_AdaptToTheNoise_ClampedBetween30And70()
        {
            var clean = TrackerNoise((int)(10 * Rate)).Select((noise, i) => AtTheWall(i / Rate, noise.x, noise.y));
            // Noisier, 0.64° in all, and less filtered, correlated over 50 ms: its speed's noise over 70°/s.
            var noisy = Coloured((int)(10 * Rate), 0.45, 0.05, 2)
                .Select((noise, i) => AtTheWall(i / Rate, noise.x, noise.y)).ToList();

            var cleanNoise = GazeNoise.Measure(clean
                .Select(entry => (entry.Item1.Time, entry.Item1.Pose.forward, entry.Item1.Pose.forward)).ToList());
            var (fixations, _, noisyNoise) = DetectMeasured(noisy);

            Assert.That(cleanNoise.SaccadeVelocity, Is.EqualTo(GazeNoise.MinSaccadeVelocity));
            Assert.That(cleanNoise.SaccadeOnsetVelocity, Is.InRange(15, 30));
            Assert.That(noisyNoise.SaccadeVelocity, Is.EqualTo(70));
            // Its dispersion limit 3 times its precision: its fixations held within it, which 1° would split.
            Assert.That(noisyNoise.Precision, Is.EqualTo(0.64f).Within(0.1f));
            Assert.That(noisyNoise.DispersionLimit(1), Is.EqualTo(3 * noisyNoise.Precision));
            Assert.That(fixations.Select(fixation => fixation.Dispersion),
                Has.All.LessThanOrEqualTo(noisyNoise.DispersionLimit(1)));
            Assert.That(fixations.Count * 5, Is.LessThan(Detect(noisy, Nothing).Fixations.Count), "split at 1°");
        }

        [Test]
        public void AMicrosaccadeOfHalfADegree_InsideAFixation_DoesNotSplitIt()
        {
            // 400 ms on a spot, a 0.5° microsaccade, 400 ms on, in the tracker's noise (Engbert and Kliegl 2003: part
            // of the fixation).
            var holds = new List<(double, double)>();
            var samples = Scanpath(new[] { (0.4, 0f, 0f, 0f), (0.4, 0.5f, 0f, 0f) }, holds: holds);

            var (fixations, pursuits, _) = DetectMeasured(samples);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Duration, Is.GreaterThan(0.75));
        }

        private static readonly RecordedObject<GameObject> Held = new(Guid.NewGuid());

        // The eye holding a spot on the face of a box towards it, through the tracker's noise, the box where a function
        // of time puts it.
        private static List<(GazeSample, PickHit?, RecordedObject<GameObject>)> Following(double duration,
            Func<double, Vector3> boxAt)
        {
            var times = Times(0, duration).ToList();
            var noise = TrackerNoise(times.Count, 5);
            return times.Select((t, i) =>
            {
                var toSpot = (boxAt(t) - Eye).normalized;
                var gaze = Quaternion.Euler(-noise[i].y, noise[i].x, 0) * toSpot;
                var distance = Vector3.Dot(boxAt(t) - Eye, Vector3.forward) / Vector3.Dot(gaze, Vector3.forward);
                return (new GazeSample(t, new Pose(Eye, Quaternion.LookRotation(gaze))),
                    (PickHit?)new PickHit(Held, null, Eye + gaze * distance, Vector3.back, distance),
                    default(RecordedObject<GameObject>));
            }).ToList();
        }

        [Test]
        public void AMovingObjectFollowedByTheGaze_IsASmoothPursuitOfIt_BetweenFixationsOnIt()
        {
            // A box 1 m ahead, still for 400 ms, carried 15° right at 25°/s, still for 400 ms: the gaze held on it.
            static Vector3 BoxAt(double t)
            {
                var yaw = (float)(25 * Math.Clamp(t - 0.4, 0, 0.6));
                return Eye + Quaternion.Euler(0, yaw, 0) * Vector3.forward;
            }

            var samples = Following(1.4, BoxAt);

            var (fixations, pursuits) = Detect(samples,
                (t, obj) => obj == Held ? new Pose(BoxAt(t), Quaternion.identity) : null);

            Assert.That(pursuits, Has.Count.EqualTo(1));
            var pursuit = pursuits[0];
            Assert.That(pursuit.Target, Is.EqualTo(FixationTarget.Object));
            Assert.That(pursuit.Object, Is.EqualTo(Held));
            Assert.That(pursuit.Start, Is.EqualTo(0.4).Within(0.03));
            Assert.That(pursuit.End, Is.EqualTo(1.0).Within(0.03));
            Assert.That(pursuit.MeanVelocity, Is.EqualTo(25).Within(2.5));
            // Drawn along where the box went, in the world.
            var path = pursuit.Path.Select(point => point.Spot.PlaceIn(_ => null)!.Value.Position).ToList();
            Assert.That(Vector3.Angle(path[0] - Eye, BoxAt(0) - Eye), Is.LessThan(1));
            Assert.That(Vector3.Angle(path[^1] - Eye, BoxAt(1.4) - Eye), Is.LessThan(1));
            Assert.That(fixations, Has.Count.EqualTo(2));
            Assert.That(fixations.Select(fixation => fixation.Object), Has.All.EqualTo(Held));
            Assert.That(fixations[0].End, Is.LessThan(pursuit.Start));
            Assert.That(fixations[1].Start, Is.GreaterThan(pursuit.End));
        }

        [Test]
        public void AnObjectHeldInATremblingHand_UnderTheGaze_IsOneFixationOnIt()
        {
            // A box held 0.5 m ahead for 1 s, its hand trembling 2 mm at 9 Hz, up to 14°/s, and drifting 5 mm/s.
            static Vector3 BoxAt(double t)
            {
                var tremor = 0.002f * Mathf.Sin((float)(2 * Math.PI * 9 * t));
                return Eye + new Vector3(tremor + 0.005f * (float)t, tremor, 0.5f);
            }

            var samples = Following(1, BoxAt);

            var (fixations, pursuits) = Detect(samples,
                (t, obj) => obj == Held ? new Pose(BoxAt(t), Quaternion.identity) : null);

            Assert.That(pursuits, Is.Empty);
            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].Target, Is.EqualTo(FixationTarget.Object));
            Assert.That(fixations[0].Duration, Is.GreaterThan(0.95));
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

        [Test]
        public void AMeasureHeldOn_LastsUntilReportedNoMore_BridgingWhatWouldBeAGap()
        {
            // On one spot, the eye tracker's measures stopping for 0.1 s, more than the largest gap, while the last is
            // reported again unchanged; the last measure held on 50 ms too.
            var samples = Times(0, 0.7).Where(t => t < 0.3 || t >= 0.4).Select(t => AtTheWall(t, 0)).ToList();
            var beforeTheGap = samples.FindLastIndex(entry => entry.Item1.Time < 0.3);
            var (last, hit, unit) = samples[beforeTheGap];
            var held = samples.ToList();
            held[beforeTheGap] = (new GazeSample(last.Time, last.Pose, 0.4 - 1 / Rate), hit, unit);
            var (end, endHit, endUnit) = held[^1];
            held[^1] = (new GazeSample(end.Time, end.Pose, end.Time + 0.05), endHit, endUnit);

            var (fixations, _) = Detect(held, Nothing);

            Assert.That(fixations, Has.Count.EqualTo(1));
            Assert.That(fixations[0].End, Is.EqualTo(end.Time + 0.05));
            Assert.That(Detect(samples, Nothing).Fixations, Has.Count.EqualTo(2), "a gap without the hold");
        }

        [Test]
        public void ASpreadsDispersion_IsItsFarthestGazeFromTheirMean_ThroughItsHull()
        {
            var random = new Random(3);
            var spread = new GazeSpread();
            var gazes = new List<Vector2>();
            for (var i = 0; i < 200; i++)
            {
                var gaze = new Vector2((float)random.NextDouble(), (float)random.NextDouble());
                var mean = (gazes.Aggregate(Vector2.zero, (sum, g) => sum + g) + gaze) / (gazes.Count + 1);
                var expected = gazes.Append(gaze).Max(g => (g - mean).magnitude);

                Assert.That(spread.With(gaze), Is.EqualTo(expected).Within(1e-5f));
                spread.Add(gaze);
                gazes.Add(gaze);
                Assert.That(spread.Dispersion, Is.EqualTo(expected).Within(1e-5f));
            }
        }

        [Test]
        public void TheEyesSpeed_LessItsMedianAround_IsNoneForASteadyTurn_AndAJumpForASaccade()
        {
            // The eye turning 20°/s for 0.5 s, then 300°/s for 30 ms, then still, at the rate.
            var times = Times(0, 1).ToList();
            float Yaw(double t) => t < 0.5 ? 20 * (float)t : t < 0.53 ? 10 + 300 * (float)(t - 0.5) : 19;
            var samples = times.Select(t => new Moment
                { Time = t, EyeInHead = Quaternion.Euler(0, Yaw(t), 0) * Vector3.forward }).ToArray();
            var sorted = Array.Empty<float>();
            float SpeedAt(double time) => EyeVelocity.Speed(samples, 0, samples.Length,
                times.FindIndex(t => t >= time), 0.015 + 1e-6, 0.075, ref sorted);

            Assert.That(EyeVelocity.Velocity(samples, 0, samples.Length, 30, 0.015 + 1e-6, 0.075).magnitude,
                Is.EqualTo(20).Within(0.5f));
            Assert.That(SpeedAt(0.25), Is.LessThan(1));
            Assert.That(SpeedAt(0.515), Is.GreaterThan(150));
        }
    }
}
