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

        /// <summary>Why gaze was left out, with how much, or null when none was.</summary>
        public readonly string Excluded;

        public EyeGazeFrameReport(EyeGazeCoordinateSystem frame, EyeGazeFrameProvenance provenance, string excluded)
        {
            Frame = frame;
            Provenance = provenance;
            Excluded = excluded;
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
            return Excluded == null ? $"{frame}, {provenance}" : $"{frame}, {provenance}; {Excluded}";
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

        private readonly Dictionary<string, int> _excluded = new();

        // Spans of consecutive samples left out for the same reason.
        private readonly List<(ulong Start, ulong End, string Reason)> _runs = new();
        private string _lastReason;

        /// <summary>The reason most samples are left out for, or null when none is.</summary>
        public string MainReason => _excluded.OrderByDescending(e => e.Value).Select(e => e.Key).FirstOrDefault();

        /// <param name="useHeadPose">Whether head pose samples are used as the gaze rather than left out.</param>
        public void Add(ulong time, EyeGazeSource source, bool useHeadPose)
        {
            Total++;
            if (source.Verdict == EyeGazeSourceVerdict.Guaranteed) Guaranteed++;
            if (source.Verdict == EyeGazeSourceVerdict.HeadPose) HeadPose++;
            if (source.Verdict == EyeGazeSourceVerdict.NoMetadata) NoMetadata++;

            var reason = source.Verdict switch
            {
                EyeGazeSourceVerdict.Guaranteed => null,
                EyeGazeSourceVerdict.HeadPose => useHeadPose ? null : HeadPoseReason,
                EyeGazeSourceVerdict.NoMetadata => "the record does not tell where the gaze comes from",
                _ => source.Reason
            };

            if (reason == null)
            {
                Used++;
                _lastReason = null;
                return;
            }

            _excluded[reason] = _excluded.TryGetValue(reason, out var count) ? count + 1 : 1;

            if (reason == _lastReason)
                _runs[^1] = (_runs[^1].Start, time, reason);
            else
                _runs.Add((time, time, reason));
            _lastReason = reason;
        }

        /// <summary>How much gaze is left out and why, e.g. "12% excluded: eye tracker not tracked; from 31.2 s to
        /// 45.0 s: gaze is the head pose, no eye tracker"; null when none is.</summary>
        public string DescribeExclusions()
        {
            if (_excluded.Count == 0)
                return null;

            var parts = _excluded.OrderByDescending(e => e.Value)
                .Select(e => $"{Math.Max(1, (int)Math.Round(100.0 * e.Value / Total))}% excluded: {e.Key}")
                .Concat(_runs.Where(r => r.End - r.Start >= 1_000_000_000UL).Take(3)
                    .Select(r => FormattableString.Invariant($"from {r.Start / 1e9:0.0} s to {r.End / 1e9:0.0} s: {r.Reason}")));
            return string.Join("; ", parts);
        }

        /// <summary>The sources of the gaze samples of the bindings in the time range.</summary>
        public static EyeGazeSourceTally Over(Record record, Guid camera, string positionBindingPath,
            string rotationBindingPath, ulong startTime, ulong endTime)
        {
            var resolver = EyeGazeSourceResolver.For(record);
            var positions = record.InputActions.Where(s => s.Payload.BindingPaths.Contains(positionBindingPath) &&
                                                           s.Payload.ValueCase == InputAction.ValueOneofCase.Vector3);
            var rotations = record.InputActions.Where(s => s.Payload.BindingPaths.Contains(rotationBindingPath) &&
                                                           s.Payload.ValueCase == InputAction.ValueOneofCase.Quaternion);
            var tally = new EyeGazeSourceTally();

            foreach (var position in positions.GetInTimeRange(startTime, endTime))
            {
                if (EyeGazeSamples.At(positions, position.Timestamp) is not { } held ||
                    EyeGazeSamples.At(rotations, position.Timestamp) is not { } rotation)
                    continue;

                tally.Add(held.Timestamp, Resolve(resolver, held, rotation, camera), false);
            }

            return tally;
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
        private readonly Guid _camera;
        private readonly EyeGazeCoordinateSystem? _chosenFrame;
        private readonly bool _useHeadPose;

        /// <param name="chosenFrame">The frame the user chose, null to read the one the record guarantees.</param>
        /// <param name="useHeadPose">Whether to read the head pose, when there is no eye tracker, as the gaze.</param>
        public EyeGazePlacer(Record record, Guid camera, EyeGazeCoordinateSystem? chosenFrame, bool useHeadPose)
        {
            _resolver = EyeGazeSourceResolver.For(record);
            _camera = camera;
            _chosenFrame = chosenFrame;
            _useHeadPose = useHeadPose;
        }

        public EyeGazeFrameReport Report => new(_chosenFrame ?? EyeGazeCoordinateSystem.TrackingSpace,
            _chosenFrame != null ? EyeGazeFrameProvenance.ChosenByUser
            : _useHeadPose ? EyeGazeFrameProvenance.HeadPose : EyeGazeFrameProvenance.Recorded,
            Tally.DescribeExclusions());

        /// <summary>The world pose of the gaze of these samples, at the eye looking along +Z; null when left out.
        /// </summary>
        public Pose? Place(RawSample<InputAction> position, RawSample<InputAction> rotation, Transform xrCamera)
        {
            var p = position.Payload.Vector3.ToEngineType();
            var q = rotation.Payload.Quaternion.ToEngineType();

            if (_chosenFrame is { } frame)
            {
                Tally.Add(position.Timestamp, new EyeGazeSource(EyeGazeSourceVerdict.Guaranteed), false);
                return EyeGazePose.ToWorld(p, q, frame, xrCamera);
            }

            var source = EyeGazeSourceTally.Resolve(_resolver, position, rotation, _camera);
            Tally.Add(position.Timestamp, source, _useHeadPose);

            if (source.Verdict != EyeGazeSourceVerdict.Guaranteed &&
                !(_useHeadPose && source.Verdict == EyeGazeSourceVerdict.HeadPose))
                return null;

            // The pose of the anchor at the end of the frame, when PLUME captures it.
            var anchor = xrCamera.parent;
            return EyeGazePose.FromTrackingSpace(p, q, anchor == null ? Matrix4x4.identity : anchor.localToWorldMatrix);
        }
    }
}
