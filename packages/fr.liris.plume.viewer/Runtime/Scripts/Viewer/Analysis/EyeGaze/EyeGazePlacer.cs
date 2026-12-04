using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public enum EyeGazeFrameProvenance
    {
        /// <summary>The record guarantees the frame: OpenXR eye gaze in the XR tracking space.</summary>
        Recorded,

        /// <summary>The record does not tell the frame: the user chose it.</summary>
        ChosenByUser,

        /// <summary>No eye tracker: the head pose, read as the gaze at the user's request.</summary>
        HeadPose
    }

    /// <summary>The frame the gaze of a result was read in, and the gaze left out.</summary>
    public sealed class EyeGazeFrameReport
    {
        public readonly EyeGazeCoordinateSystem Frame;
        public readonly EyeGazeFrameProvenance Provenance;

        /// <summary>How much gaze was used, and why the rest was left out.</summary>
        public readonly EyeGazeSourceTally Tally;

        public EyeGazeFrameReport(EyeGazeCoordinateSystem frame, EyeGazeFrameProvenance provenance,
            EyeGazeSourceTally tally)
        {
            Frame = frame;
            Provenance = provenance;
            Tally = tally;
        }

        public override string ToString()
        {
            var frame = EyeGazeFrameField.FrameNames[(int)Frame];
            var provenance = Provenance switch
            {
                EyeGazeFrameProvenance.Recorded => "recorded (OpenXR eye gaze)",
                EyeGazeFrameProvenance.ChosenByUser => "chosen by the user",
                _ => "head pose used as gaze"
            };
            return $"{frame}, {provenance}";
        }
    }

    /// <summary>Counts gaze samples by source over time, and tells which are left out and why.</summary>
    public sealed class EyeGazeSourceTally
    {
        private const string HeadPoseReason = "gaze is the head pose, no eye tracker";

        public int Total { get; private set; }
        public int Used { get; private set; }
        public int Guaranteed { get; private set; }
        public int HeadPose { get; private set; }
        public int NoMetadata { get; private set; }

        private readonly Dictionary<(string ShortReason, string Reason), int> _excluded = new();

        // Spans of consecutive samples left out for the same reason.
        private readonly List<(ulong Start, ulong End, string Reason)> _runs = new();
        private string _lastReason;

        /// <summary>The reason most samples are left out for, or null when none is.</summary>
        public string MainReason =>
            _excluded.OrderByDescending(e => e.Value).Select(e => e.Key.Reason).FirstOrDefault();

        /// <param name="useHeadPose">Whether head pose samples are used as the gaze rather than left out.</param>
        public void Add(ulong time, EyeGazeSource source, bool useHeadPose)
        {
            Total++;
            if (source.Verdict == EyeGazeSourceVerdict.Guaranteed) Guaranteed++;
            if (source.Verdict == EyeGazeSourceVerdict.HeadPose) HeadPose++;
            if (source.Verdict == EyeGazeSourceVerdict.NoMetadata) NoMetadata++;

            var (shortReason, reason) = source.Verdict switch
            {
                EyeGazeSourceVerdict.Guaranteed => (null, null),
                EyeGazeSourceVerdict.HeadPose => useHeadPose ? (null, null) : ("head pose", HeadPoseReason),
                EyeGazeSourceVerdict.NoMetadata =>
                    ("no metadata", "the record does not tell where the gaze comes from"),
                _ => (source.ShortReason, source.Reason)
            };

            if (reason == null)
            {
                Used++;
                _lastReason = null;
                return;
            }

            var key = (shortReason, reason);
            _excluded[key] = _excluded.TryGetValue(key, out var count) ? count + 1 : 1;

            if (reason == _lastReason)
                _runs[^1] = (_runs[^1].Start, time, reason);
            else
                _runs.Add((time, time, reason));
            _lastReason = reason;
        }

        /// <summary>
        /// How much gaze is used and the main reasons the rest is left out, in a line, e.g. "75% used · 20% not tracked
        /// · 4% head pose · 1% other"; null when none is left out.
        /// </summary>
        public string Summarize()
        {
            if (_excluded.Count == 0)
                return null;

            var shares = _excluded.GroupBy(e => e.Key.ShortReason, e => e.Value)
                .Select(g => (ShortReason: g.Key, Count: g.Sum())).OrderByDescending(e => e.Count).ToList();
            var parts = shares.Take(2).Select(e => $"{Percent(e.Count)} {e.ShortReason}")
                .Prepend($"{Percent(Used)} used");
            if (shares.Count > 2)
                parts = parts.Append($"{Percent(shares.Skip(2).Sum(e => e.Count))} other");
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// How much gaze is left out for each reason, then the longest spans left out, e.g. "12% excluded: eye tracker
        /// not tracked" and "31.2 s to 45.0 s: gaze is the head pose, no eye tracker"; none when none is.
        /// </summary>
        public IEnumerable<string> DescribeExclusionsByLine() =>
            _excluded.OrderByDescending(e => e.Value).Select(e => $"{Percent(e.Value)} excluded: {e.Key.Reason}")
                .Concat(_runs.Where(r => r.End - r.Start >= 1_000_000_000UL).Take(3)
                    .Select(r => FormattableString.Invariant(
                        $"{r.Start / 1e9:0.0} s to {r.End / 1e9:0.0} s: {r.Reason}")));

        /// <summary><see cref="DescribeExclusionsByLine"/> in one sentence, or null when no gaze is left out.</summary>
        public string DescribeExclusions() =>
            _excluded.Count == 0 ? null : string.Join("; ", DescribeExclusionsByLine());

        // e.g. "12%", or "<1%" for a share under one percent but not none.
        private string Percent(int count) =>
            count > 0 && 100.0 * count / Total < 1 ? "<1%" : $"{(int)Math.Round(100.0 * count / Total)}%";

        /// <summary>
        /// The sources of the gaze of the actions over the time range, counted as the gaze analyses count them: the
        /// gaze held at each frame, which a heatmap projects once per frame.
        /// </summary>
        public static EyeGazeSourceTally Over(Record record, Guid camera, string positionAction,
            string rotationAction, ulong startTime, ulong endTime)
        {
            var positions = EyeGazeSamples.Of(record.InputActions, positionAction, InputAction.ValueOneofCase.Vector3);
            var rotations = EyeGazeSamples.Of(record.InputActions,
                rotationAction, InputAction.ValueOneofCase.Quaternion);
            return Over(new EyeGazePlacer(record, camera, null, false),
                record.Frames.GetInTimeRange(startTime, endTime).Select(frame => frame.Timestamp), positions, rotations);
        }

        /// <summary>The tally of <paramref name="placer"/> over the gaze held at each of these frames.</summary>
        public static EyeGazeSourceTally Over(EyeGazePlacer placer, IEnumerable<ulong> frameTimes,
            IReadOnlySamplesSortedList<RawSample<InputAction>> positions,
            IReadOnlySamplesSortedList<RawSample<InputAction>> rotations)
        {
            foreach (var time in frameTimes)
            {
                if (EyeGazeSamples.At(positions, time) is { } position &&
                    EyeGazeSamples.At(rotations, time) is { } rotation)
                    placer.Admits(position, rotation);
            }

            return placer.Tally;
        }

        internal static EyeGazeSource Resolve(EyeGazeSourceResolver resolver, RawSample<InputAction> position,
            RawSample<InputAction> rotation, Guid camera) =>
            EyeGazeSource.Combine(resolver.Resolve(position.Payload.Name, position.Timestamp, camera),
                resolver.Resolve(rotation.Payload.Name, rotation.Timestamp, camera));
    }

    /// <summary>
    /// Places gaze samples in the world: in the XR tracking space when the record guarantees it, leaving the rest out,
    /// or in the frame the user chose when the record cannot tell.
    /// </summary>
    public sealed class EyeGazePlacer
    {
        public readonly EyeGazeSourceTally Tally = new();

        private readonly EyeGazeSourceResolver _resolver;
        private readonly ulong _firstFrameTime;
        private readonly Guid _camera;
        private readonly EyeGazeCoordinateSystem? _chosenFrame;
        private readonly bool _useHeadPose;

        /// <param name="chosenFrame">The frame the user chose, null to read the one the record guarantees.</param>
        /// <param name="useHeadPose">Whether to read the head pose, when there is no eye tracker, as the gaze.</param>
        public EyeGazePlacer(Record record, Guid camera, EyeGazeCoordinateSystem? chosenFrame, bool useHeadPose)
            : this(EyeGazeSourceResolver.For(record), record.Frames.Count > 0 ? record.Frames[0].Timestamp : 0, camera,
                chosenFrame, useHeadPose)
        {
        }

        /// <param name="firstFrameTime">Time of the record's first frame, before which no gaze is placed.</param>
        public EyeGazePlacer(EyeGazeSourceResolver resolver, ulong firstFrameTime, Guid camera,
            EyeGazeCoordinateSystem? chosenFrame, bool useHeadPose)
        {
            _resolver = resolver;
            _firstFrameTime = firstFrameTime;
            _camera = camera;
            _chosenFrame = chosenFrame;
            _useHeadPose = useHeadPose;
        }

        public EyeGazeFrameReport Report => new(_chosenFrame ?? EyeGazeCoordinateSystem.TrackingSpace,
            _chosenFrame != null ? EyeGazeFrameProvenance.ChosenByUser
            : _useHeadPose ? EyeGazeFrameProvenance.HeadPose : EyeGazeFrameProvenance.Recorded, Tally);

        /// <summary>
        /// Judges the gaze of a frame and counts it: whether it is placed. Read in the record's frame, gaze sampled
        /// before the first recorded frame is outside the analysable timeline, there being no scene to place it in:
        /// neither placed nor counted.
        /// </summary>
        public bool Admits(RawSample<InputAction> position, RawSample<InputAction> rotation)
        {
            if (_chosenFrame != null)
            {
                Tally.Add(position.Timestamp, new EyeGazeSource(EyeGazeSourceVerdict.Guaranteed), false);
                return true;
            }

            if (position.Timestamp < _firstFrameTime || rotation.Timestamp < _firstFrameTime)
                return false;

            var source = EyeGazeSourceTally.Resolve(_resolver, position, rotation, _camera);
            Tally.Add(position.Timestamp, source, _useHeadPose);
            return source.Verdict == EyeGazeSourceVerdict.Guaranteed ||
                   _useHeadPose && source.Verdict == EyeGazeSourceVerdict.HeadPose;
        }

        /// <summary>The world pose of the gaze of admitted samples, at the eye looking along +Z.</summary>
        public Pose Place(RawSample<InputAction> position, RawSample<InputAction> rotation, Transform xrCamera)
        {
            var p = position.Payload.Vector3.ToEngineType();
            var q = rotation.Payload.Quaternion.ToEngineType();

            if (_chosenFrame is { } frame)
                return EyeGazePose.ToWorld(p, q, frame, xrCamera);

            // The pose of the anchor at the end of the frame, when PLUME captures it.
            var anchor = xrCamera.parent;
            return EyeGazePose.FromTrackingSpace(p, q, anchor == null ? Matrix4x4.identity : anchor.localToWorldMatrix);
        }
    }
}
