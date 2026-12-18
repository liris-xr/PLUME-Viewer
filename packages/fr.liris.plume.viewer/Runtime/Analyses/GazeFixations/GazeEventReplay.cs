using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>The adapter from a record to the <see cref="GazeFixationDetector"/>: replays a time range,
    /// picks what each gaze sample hits, measures the gaze's noise and feeds the detector.</summary>
    public static class GazeEventReplay
    {
        /// <summary>
        /// The gaze fixations and smooth pursuits of a time range of a record, replaying it twice: each gaze sample, at
        /// the eye tracker's rate, picks what its centre hits (see <see cref="GazeSource.Pick"/>), the first surface
        /// drawn along it, through the objects ignored, or an object in front of it within
        /// <see cref="FixationParameters.ObjectTolerance"/> (see <see cref="Frame.PickAsync"/>). Each in time order,
        /// named after its object as the hierarchy named it when first hit; with the noise of the gaze, measured on all
        /// its samples first (see <see cref="GazeNoise"/>), which the detection adapts to.
        /// <para>
        /// The parts of an object count as one for the object a fixation is on: the nearest of the object hit and its
        /// ancestors with a rigidbody, which moves as one body, e.g. an interactable and its visuals; else, in the XR
        /// rig, the tracked device it hangs from in the rig's tracking space, e.g. a controller with its thumbstick,
        /// buttons and base; else the object hit. A fixation on an object of several parts is then neither split
        /// between them nor lost to the background around them.
        /// </para>
        /// </summary>
        public static async Task<GazeEvents> DetectAsync(Record record, TimeRange range, GazeSource gaze,
            RecordedObject<GameObject>[] ignored, FixationParameters parameters)
        {
            parameters ??= new FixationParameters();
            // The first replay draws what each sample hits, read back once at its end: a GPU round trip per sample
            // would cost more than all the rest. The second feeds them to the detector, with the frames' poses.
            var picked = new List<(int Frame, IReadOnlyList<GazeSample> Samples, Quaternion Head,
                Task<PickHit?>[] Hits)>();
            var index = 0;
            await foreach (var frame in record.ReplayFramesAsync(range))
            {
                frame.Hide(ignored);
                var samples = gaze.SamplesIn(frame);
                if (samples.Count > 0)
                {
                    var hits = new Task<PickHit?>[samples.Count];
                    // A repeat's pick is not read.
                    for (var i = 0; i < hits.Length; i++)
                        hits[i] = samples[i].Repeats
                            ? Task.FromResult<PickHit?>(null)
                            : gaze.PickAsync(frame, samples[i].Pose, parameters.ObjectTolerance);
                    picked.Add((index, samples, frame.Find(gaze.Camera).transform.rotation, hits));
                }

                index++;
            }

            AsyncGPUReadback.WaitAllRequests();

            var noise = GazeNoise.Measure(picked.SelectMany(entry => entry.Samples.Where(sample => !sample.Repeats)
                .Select(sample => (sample.Time, Quaternion.Inverse(entry.Head) * sample.Pose.forward,
                    sample.Pose.forward))).ToList(), parameters);
            var detector = new GazeFixationDetector(parameters, noise);
            var names = new Dictionary<RecordedObject<GameObject>, string>();
            // shortcut: an object's unit is taken where it first is, an object reparented later, e.g. by a grab that
            // parents, keeps it; look it up per frame if a record needs it.
            var units = new Dictionary<RecordedObject<GameObject>, RecordedObject<GameObject>>();
            var next = 0;
            index = 0;
            await foreach (var frame in record.ReplayFramesAsync(range))
            {
                if (next == picked.Count || picked[next].Frame != index++)
                    continue;

                var (_, samples, head, hits) = picked[next++];
                // Made once a frame, not per sample.
                Func<RecordedObject<GameObject>, Pose?> poseOf = frame.PoseOf;
                Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = frame.Locate;
                for (var i = 0; i < hits.Length; i++)
                {
                    var hit = await hits[i];
                    var unit = default(RecordedObject<GameObject>);
                    if (hit is { Object: { IsEmpty: false } obj })
                    {
                        if (!names.ContainsKey(obj))
                            names[obj] = frame.Find(obj)?.name;
                        if (!units.TryGetValue(obj, out unit))
                            units[obj] = unit = UnitOf(frame, obj, gaze.Camera);
                    }

                    detector.Add(samples[i], head, hit, poseOf, locate, unit);
                }
            }

            var detected = detector.Finish();
            foreach (var gazeEvent in detected.InOrder)
                gazeEvent.Name = gazeEvent.Target switch
                {
                    FixationTarget.Sky => "(sky)",
                    FixationTarget.Unidentified => "(unidentified)",
                    FixationTarget.World => "(world)",
                    _ => names.TryGetValue(gazeEvent.Object, out var name) && name != null
                        ? name
                        : gazeEvent.Object.ToString()
                };
            return detected;
        }

        // The unit of an object hit (see DetectAsync); the object itself when that unit is not recorded.
        private static RecordedObject<GameObject> UnitOf(Frame frame, RecordedObject<GameObject> obj,
            RecordedObject<Camera> camera)
        {
            var hit = frame.Find(obj)?.transform;
            if (hit == null)
                return obj;
            var trackingSpace = frame.Find(camera)?.transform.parent;
            Transform unit = null;
#if PHYSICS_ENABLED
            for (var t = hit; unit == null && t != null; t = t.parent)
                if (t.TryGetComponent<Rigidbody>(out _))
                    unit = t;
#endif
            for (var t = hit; unit == null && trackingSpace != null && t.parent != null; t = t.parent)
                if (t.parent == trackingSpace)
                    unit = t;
            if (unit == null || unit == hit)
                return obj;
            foreach (var (recorded, go) in frame.Objects)
                if (go.transform == unit)
                    return recorded;
            return obj;
        }
    }
}
