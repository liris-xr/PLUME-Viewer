using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using PLUME.Sample.Unity;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Viewer
{
    // cf. https://developer.tobii.com/xr/learn/technical-information/coordinate-systems/#eye-tracking-coordinate-system
    public enum EyeGazeCoordinateSystem
    {
        TrackingSpace,
        World,
        Camera
    }

    /// <summary>The gaze in the world at a time, or why there is none.</summary>
    internal readonly struct WorldGaze
    {
        internal WorldGaze(Pose? pose, string reason)
        {
            Pose = pose;
            Reason = reason;
        }

        /// <summary>At the eye, looking along +Z; null when there is none.</summary>
        public Pose? Pose { get; }

        /// <summary>Why there is none, for the user, e.g. "No gaze sample at this time."; null when there is one.
        /// </summary>
        public string Reason { get; }
    }

    /// <summary>A gaze sample, a new measure, placed in the world.</summary>
    public readonly struct GazeSample
    {
        /// <param name="heldUntil">See <see cref="HeldUntil"/>; its time when null.</param>
        public GazeSample(double time, Pose pose, double? heldUntil = null)
        {
            Time = time;
            Pose = pose;
            HeldUntil = heldUntil ?? time;
        }

        /// <summary>When it was sampled, in seconds from the record's start: when its device was updated, which a
        /// sample can report after (see <see cref="InputAction.DeviceUpdateAge"/>).</summary>
        public double Time { get; }

        /// <summary>At the eye, looking along +Z.</summary>
        public Pose Pose { get; }

        /// <summary>
        /// Until when it is the gaze, in seconds from the record's start, in a record without its devices' update
        /// times (see <see cref="InputAction.DeviceUpdateAge"/>): the last of the samples in a row after it reporting
        /// its values again, e.g. a composite reading the eye gaze again as the head moves, or an eye tracker holding
        /// its output, which such a record cannot tell apart: no new measure for sure, but the gaze still held then.
        /// Its own time when none does, or in a record with update times: there, a sample reporting its devices'
        /// update again is no new measure, and tells nothing of when the eye was.
        /// </summary>
        public double HeldUntil { get; }
    }

    /// <summary>
    /// The eye gaze of a record, as a parameter: an XR camera and the input actions of its gaze position and rotation,
    /// read in the frame the record tells, else in the frame the user chose, decided once for the whole record (see
    /// <see cref="Reading"/>). A record may hold several, e.g. one per person. The viewer shows its field, suggests its
    /// camera and actions from the record, reads the user's choice for it in every panel (see
    /// <see cref="GazeChoices"/>), and waits for what it lacks before generating. It answers at the eye tracker's rate:
    /// the new measures a frame holds (see <see cref="SamplesIn"/>) and what each looks at (see <see cref="Pick"/>);
    /// and the gaze at a frame's time (see <see cref="At"/>). Only whether a sample is usable varies over time: one that
    /// isn't, e.g. while the eye tracker lost tracking, is left out. A generation's result tells the frame its gaze was
    /// read in and the gaze it left out, and fails without any usable gaze (see <see cref="Served"/>).
    /// </summary>
    public sealed class GazeSource
    {
        /// <summary>The far plane of what the gaze sees, in metres: no surface is seen further.</summary>
        public const float Far = 1000f;

        /// <summary>The resolution of what the gaze sees (see <see cref="VisibilityBuffer"/>): the eye gaze heatmap's
        /// depth resolution, for the same occlusion.</summary>
        internal const int Resolution = 512;

        private static readonly (string ShortReason, string Reason) NoGaze = ("no gaze", "no gaze sampled yet");

        private static readonly (string ShortReason, string Reason) NoCamera =
            ("no XR camera", "the XR camera isn't in the scene");

        private readonly Record _record;
        private readonly InputActionGaze _actions;
        private readonly EyeGazeCoordinateSystem? _frameChoice;
        private readonly bool _headPoseAccepted;

        /// <param name="camera">The XR camera's record identifier.</param>
        /// <param name="positionAction">Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze
        /// Position".</param>
        /// <param name="rotationAction">Name of the input action of the gaze rotation.</param>
        /// <param name="frameChoice">The frame the user chose, read only when the record doesn't tell it.</param>
        /// <param name="headPoseAccepted">Whether the user accepts the head pose as the gaze, read only when there is
        /// no eye tracker.</param>
        /// <param name="cameraObjectsSeen">Whether the objects on the XR camera catch the gaze (see
        /// <see cref="CameraObjectsSeen"/>).</param>
        internal GazeSource(Record record, Guid camera, string positionAction, string rotationAction,
            EyeGazeCoordinateSystem? frameChoice = null, bool headPoseAccepted = false, bool cameraObjectsSeen = false)
        {
            _record = record;
            Camera = new RecordedObject<Camera>(camera);
            Source = (camera, positionAction, rotationAction);
            _actions = InputActionGaze.Of(record, Source);
            _frameChoice = frameChoice;
            _headPoseAccepted = headPoseAccepted;
            CameraObjectsSeen = cameraObjectsSeen;
        }

        /// <summary>The XR camera the gaze is placed with, through its rig, and sees through: from its near plane
        /// on, on its layers, not the objects on it unless <see cref="CameraObjectsSeen"/>.</summary>
        public RecordedObject<Camera> Camera { get; }

        /// <summary>
        /// Whether the objects on the XR camera, its children at a frame, catch the gaze, as the user chose; false by
        /// default: they move with the eye, so it can't look at them, e.g. a vignette, a fade quad or a head-locked
        /// HUD. Left out, they neither catch nor block it: the gaze sees through them in the frames it is read in (see
        /// <see cref="Frame.Hide{T}(RecordedObject{T})"/>).
        /// </summary>
        internal bool CameraObjectsSeen { get; }

        /// <summary>What it reads in its record, which tells it from the other gaze sources there: its XR camera's
        /// record identifier, and the names of its gaze position and rotation actions.</summary>
        internal (Guid Camera, string Position, string Rotation) Source { get; }

        /// <summary>How the gaze is read over the whole record, as the record tells it, then the user's choice.
        /// </summary>
        internal GazeReading Reading => _actions.Reading.With(_frameChoice, _headPoseAccepted);

        /// <summary>
        /// How much gaze <see cref="At"/> and the samples read (see <see cref="ServeSamplesIn"/>) served a generation,
        /// and why they left the rest out, each frame or sample for the time it is held; null for a source serving none
        /// (see <see cref="Serving"/>).
        /// </summary>
        internal EyeGazeSourceTally Served { get; private set; }

        /// <summary>The rows naming it on a result's card: its XR camera and actions.</summary>
        internal IEnumerable<ResultParameter> Rows => new[]
        {
            new ResultParameter("XR camera", new[] { Camera.Guid }),
            new ResultParameter("Position action", Source.Position),
            new ResultParameter("Rotation action", Source.Rotation)
        };

        // What the user must do for the gaze to be read, e.g. "Choose the gaze frame"; null when nothing.
        private static string MissingChoice(GazeReading reading) => reading.State switch
        {
            GazeReadingState.FrameNeeded => "Choose the gaze frame",
            GazeReadingState.HeadPoseNeeded => "Tick \"Use head pose as gaze\"",
            _ => null
        };

        /// <summary>What generating waits for, for the user, e.g. "Choose the gaze frame to generate."; null when
        /// nothing.</summary>
        internal string Missing =>
            MissingBesidesChoice ?? (MissingChoice(Reading) is { } choice ? $"{choice} to generate." : null);

        /// <summary><see cref="Missing"/> but the user's choice of how to read the gaze, which its field tells next to
        /// the choice, e.g. "Choose the XR camera to generate."; null when nothing else.</summary>
        internal string MissingBesidesChoice =>
            Camera.IsEmpty ? "Choose the XR camera to generate." : _actions.MissingSamples;

        /// <summary>The same source for a generation, telling what it serves it (see <see cref="Served"/>).</summary>
        internal GazeSource Serving()
        {
            var gaze = (GazeSource)MemberwiseClone();
            gaze.Served = new EyeGazeSourceTally();
            return gaze;
        }

        /// <summary>Why a generation of <paramref name="timeRange"/> was served no usable gaze, for the user, or null
        /// when it was served some.</summary>
        internal string Unusable(TimeRange timeRange) => Served is { Used: 0, Total: > 0 } served
            ? $"No usable gaze {RecordQueries.Between(timeRange)}. Most of it is excluded because " +
              $"{served.MainReason}.\n" + string.Join("\n", served.DescribeExclusionsByLine())
            : null;

        /// <summary>The gaze at a frame's time, with its XR camera then; null without one: none sampled yet, tracking
        /// lost, left out, or no XR camera in the frame.</summary>
        public GazeSample? At(Frame frame)
        {
            var camera = SeeingCameraAt(frame);
            var held = _actions.HeldAt(frame.Timestamp);
            var reading = Reading;
            var leftOut = camera == null ? NoCamera : LeftOut(_actions.Moment(held), reading);
            Serve(frame.Timestamp, TimeRange.ToNanoseconds(frame.Duration), leftOut);
            return leftOut == null ? new GazeSample(frame.Time, Place(held.Pose, reading, camera.transform)) : null;
        }

        /// <summary>
        /// The new measures of the gaze a frame holds, at the eye tracker's rate: those sampled from its time (or the
        /// range's start) until the next frame's, each held until reported again no more (see
        /// <see cref="GazeSample.HeldUntil"/>), within the range, placed in the world with its XR rig, those left out
        /// skipped (see <see cref="At"/>). Over a range, the samples of each frame replayed, in order. Its time is when
        /// its devices were updated, its pose the gaze then placed with the XR rig of the frame it is reported in:
        /// the rig's tracking space held over the frame, which a teleport moves at a frame's end (see
        /// <see cref="Place"/>).
        /// </summary>
        public IReadOnlyList<GazeSample> SamplesIn(Frame frame)
        {
            var samples = new List<GazeSample>();
            var camera = SeeingCameraAt(frame);
            if (camera == null)
                return samples;

            var (from, to) = SpanOf(frame);
            var end = frame.Generation?.TimeRange.EndNanoseconds ?? to;
            var reading = Reading;
            bool Usable(ulong time) => LeftOut(_actions.Moment(_actions.HeldAt(time + 1)), reading) == null;
            foreach (var time in _actions.SampleTimesIn(from, to))
            {
                if (_actions.ReportsAgain(time) || !Usable(time))
                    continue;

                var until = time;
                for (var next = _actions.DeviceTimed ? null : _actions.TimeAfter(until);
                     next < end && _actions.ReportsAgain(next.Value) && Usable(next.Value);
                     next = _actions.TimeAfter(until))
                    until = next.Value;
                // Read just after it is sampled.
                var held = _actions.HeldAt(time + 1);
                samples.Add(new GazeSample(TimeRange.ToSeconds(held.DeviceTime),
                    Place(held.Pose, reading, camera.transform), until > time ? TimeRange.ToSeconds(until) : null));
            }

            return samples;
        }

        /// <summary>
        /// Tells a generation reading the samples a frame holds (see <see cref="SamplesIn"/>) what they serve it, for
        /// its result to tell the gaze it left out and to fail without any usable gaze (see <see cref="Served"/>):
        /// sample by sample, each held until the next or the frame's end; before the first, the gaze held from before,
        /// or none sampled yet, as by <see cref="At"/>, for the report to tell the whole time range. Once per frame
        /// read; nothing for a source serving no generation.
        /// </summary>
        public void ServeSamplesIn(Frame frame)
        {
            if (Served == null)
                return;

            var camera = CameraAt(frame);
            var (from, to) = SpanOf(frame);
            var reading = Reading;
            var times = _actions.SampleTimesIn(from, to);
            var first = times.Count > 0 ? times[0] : to;
            if (first > from)
                Count(Served, from, first - from,
                    camera == null ? NoCamera : LeftOut(_actions.Moment(_actions.HeldAt(from)), reading));
            for (var i = 0; i < times.Count; i++)
                Count(Served, times[i], (i + 1 < times.Count ? times[i + 1] : to) - times[i],
                    camera == null ? NoCamera : LeftOut(_actions.Moment(_actions.HeldAt(times[i] + 1)), reading));
        }

        // The span of the record a frame holds, in nanoseconds: from its time, or the range's start, to the next's.
        private static (ulong From, ulong To) SpanOf(Frame frame)
        {
            var from = Math.Max(frame.Timestamp, frame.Generation?.TimeRange.StartNanoseconds ?? 0);
            return (from, from + TimeRange.ToNanoseconds(frame.Duration));
        }

        /// <summary>
        /// The surface the centre of a gaze hits in a frame (see <see cref="Frame.Pick"/>), or null for none, or
        /// without an XR camera: the first its XR camera draws, on the layers it draws, from its near plane on, nothing
        /// nearer being drawn for the eye, each LOD group at its finest level, through the objects hidden in the frame
        /// so far (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>) and the objects on the XR camera (see
        /// <see cref="CameraObjectsSeen"/>); its distance from the eye.
        /// </summary>
        /// <param name="eye">A gaze, e.g. the <see cref="GazeSample.Pose"/> of a sample the frame holds.</param>
        public PickHit? Pick(Frame frame, Pose eye)
        {
            var camera = SeeingCameraAt(frame);
            if (camera == null)
                return null;

            var near = camera.nearClipPlane;
            return FromEye(frame.Pick(new Ray(eye.position + eye.forward * near, eye.forward), camera.cullingMask),
                near);
        }

        /// <summary>What <see cref="Pick"/> finds, without waiting for the GPU (see <see cref="Frame.PickAsync"/>).
        /// </summary>
        /// <param name="tolerance">In degrees: an object in front within that angle of the gaze is hit instead (see
        /// <see cref="Frame.PickAsync"/>); none by default.</param>
        public Task<PickHit?> PickAsync(Frame frame, Pose eye, float tolerance = 0)
        {
            var camera = SeeingCameraAt(frame);
            if (camera == null)
                return Task.FromResult<PickHit?>(null);

            var near = camera.nearClipPlane;
            // As the pick completes, not on the next frame as an await would.
            return frame.PickAsync(new Ray(eye.position + eye.forward * near, eye.forward), camera.cullingMask,
                    tolerance)
                .ContinueWith(picked => FromEye(picked.Result, near), TaskContinuationOptions.ExecuteSynchronously);
        }

        // Its distance from the eye, as the visualizer's.
        private static PickHit? FromEye(PickHit? hit, float near) =>
            hit is { } h
                ? new PickHit(h.Object, h.Renderer, h.Point, h.Normal, near + h.Distance, h.SurfacePoint)
                : null;

        /// <summary>The frustum the gaze sees through, twice the foveal angle wide, from its XR camera's near plane on,
        /// nothing nearer being drawn for the eye: the eye gaze heatmap's lens, and the visualizer's footprint.
        /// </summary>
        /// <param name="fovealAngle">Between the optical axis of the eye and the fovea boundary, in degrees.</param>
        /// <param name="near">The XR camera's near plane, in metres.</param>
        internal static Matrix4x4 Lens(float fovealAngle, float near) =>
            Matrix4x4.Perspective(fovealAngle * 2, 1, near, Far);

        /// <summary>
        /// The gaze in the world at <paramref name="time"/>, or why there is none: no XR camera, no gaze sampled, or
        /// the gaze left out, e.g. its frame not read, telling the user what to choose when that would show it.
        /// </summary>
        /// <param name="xrCamera">The XR camera at that time, null when the scene has none.</param>
        internal WorldGaze At(ulong time, Transform xrCamera)
        {
            if (xrCamera == null)
                return new WorldGaze(null, "The XR camera isn't in the scene at this time.");

            var held = _actions.HeldAt(time);
            var moment = _actions.Moment(held);
            if (!moment.Sampled)
                return new WorldGaze(null, "No gaze sample at this time.");

            var reading = Reading;
            if (LeftOut(moment, reading) is not { } leftOut)
                return new WorldGaze(Place(held.Pose, reading, xrCamera), null);

            var fix = MissingChoice(reading) is { } choice ? $" {choice} to show it." : "";
            return new WorldGaze(null, $"Gaze hidden at this time: {leftOut.Reason}.{fix}");
        }

        /// <summary>The gaze in the world at a frame held, with its XR camera then (see
        /// <see cref="HeldFrames"/>), or why there is none.</summary>
        internal WorldGaze WorldGazeAt(Frame frame) =>
            At(frame.Timestamp, CameraAt(frame) is { } camera ? camera.transform : null);

        // The XR camera at a frame held, null while the frame has none, or has it without its Camera.
        private UnityEngine.Camera CameraAt(Frame frame) =>
            frame.ObjectOf(Camera) is { } go && go.TryGetComponent<UnityEngine.Camera>(out var camera) ? camera : null;

        // The XR camera at a frame the gaze is read in, its objects hidden in the frame unless they catch the gaze.
        private UnityEngine.Camera SeeingCameraAt(Frame frame)
        {
            var camera = CameraAt(frame);
            if (camera != null && !CameraObjectsSeen)
                frame.Hide(Camera);
            return camera;
        }

        /// <summary>
        /// How much of <paramref name="timeRange"/> has gaze used, and why the rest is left out: the gaze at each frame
        /// holding it, judged as <see cref="At(ulong, Transform)"/> judges it, for the time the frame is held (see
        /// <see cref="HeldFrames"/>). From the moments judged once for the whole record, whatever the range.
        /// </summary>
        internal EyeGazeSourceTally Tally(TimeRange timeRange)
        {
            var tally = new EyeGazeSourceTally();
            var reading = Reading;
            var times = HeldFrames.Timestamps(_record, timeRange.StartNanoseconds, timeRange.EndNanoseconds);
            var held = HeldFrames.Weights(times, timeRange.StartNanoseconds, timeRange.EndNanoseconds);
            for (var i = 0; i < times.Count; i++)
            {
                // As the analyses see them: frames held no time are not called back.
                if (held[i] > 0)
                    Count(tally, times[i], held[i], LeftOut(_actions.MomentAtFrame(times[i]), reading));
            }

            return tally;
        }

        // Counts gaze served for a generation, used or left out.
        private void Serve(ulong time, ulong held, (string ShortReason, string Reason)? leftOut)
        {
            if (Served != null)
                Count(Served, time, held, leftOut);
        }

        private static void Count(EyeGazeSourceTally tally, ulong time, ulong held,
            (string ShortReason, string Reason)? leftOut)
        {
            if (leftOut is { } why)
                tally.LeaveOut(time, held, why.ShortReason, why.Reason);
            else
                tally.Use(held);
        }

        // Why the gaze held at a moment is left out, read as the reading tells, or null when it is used: the frame
        // decided for the whole record, only whether a sample is usable at its moment varies; a frame the user chose
        // reads every sample.
        private static (string ShortReason, string Reason)? LeftOut(InputActionGaze.SampleMoment moment,
            GazeReading reading) =>
            !moment.Sampled ? NoGaze
            : !reading.IsRead ? (reading.State == GazeReadingState.HeadPoseNeeded ? "head pose" : "frame unknown",
                reading.Reason)
            : reading.State == GazeReadingState.FrameChosen ? null
            : moment.LeftOut;

        // The world pose of a gaze read in its frame, at the eye looking along +Z.
        private static Pose Place(Pose gaze, GazeReading reading, Transform xrCamera)
        {
            // Scale included, so that a gaze relative to the head lands where the same gaze in the tracking space does.
            var frame = reading.Frame switch
            {
                EyeGazeCoordinateSystem.World => Matrix4x4.identity,
                EyeGazeCoordinateSystem.Camera => xrCamera.localToWorldMatrix,
                // The XR tracking space, recorded, chosen or the head pose alike: that of the rig's anchor, the
                // camera's parent (the world without one), as PLUME captures it at the end of the frame.
                _ => xrCamera.parent == null ? Matrix4x4.identity : xrCamera.parent.localToWorldMatrix
            };
            return new Pose(frame.MultiplyPoint3x4(gaze.position), frame.rotation * gaze.rotation);
        }

        /// <summary>
        /// Reading the gaze of a source from its XR input actions, a position and a rotation, judged once per source of
        /// a record and shared by every <see cref="GazeSource"/> reading it, whatever the user's choice and time range:
        /// its samples, at the eye tracker's rate; its reading before any choice (see
        /// <see cref="EyeGazeSourceResolver"/>); the samples it lacks; and whether each sample is usable at its moment.
        /// </summary>
        private sealed class InputActionGaze
        {
            private static readonly ConditionalWeakTable<Record,
                Dictionary<(Guid Camera, string Position, string Rotation), InputActionGaze>> PerRecord = new();

            private readonly Record _record;
            private readonly EyeGazeSourceResolver _resolver;
            private readonly IReadOnlySamplesSortedList<RawSample<InputAction>> _positions;
            private readonly IReadOnlySamplesSortedList<RawSample<InputAction>> _rotations;
            private readonly Lazy<GazeReading> _reading;
            private readonly Lazy<string> _missingSamples;
            private readonly Lazy<SampleMoment[]> _frameMoments;
            private readonly Lazy<bool> _deviceTimed;

            /// <summary>The position and rotation samples held at a time, null while none is sampled.</summary>
            public readonly struct Held
            {
                public Held(RawSample<InputAction> position, RawSample<InputAction> rotation)
                {
                    Position = position;
                    Rotation = rotation;
                }

                public RawSample<InputAction> Position { get; }
                public RawSample<InputAction> Rotation { get; }

                /// <summary>The gaze in its frame, at the eye looking along +Z. Samples are in Unity's convention, in
                /// metres, as OpenXR eye gaze reports them: a bridge feeding another tracker must provide the same.
                /// </summary>
                public Pose Pose => new(Position.Payload.Vector3.ToEngineType(),
                    Rotation.Payload.Quaternion.ToEngineType());

                /// <summary>When the devices were last updated that the gaze is read from, on the record clock: its
                /// latest sample's timestamp in a record without device update times.</summary>
                public ulong DeviceTime => Math.Max(DeviceTimeOf(Position), DeviceTimeOf(Rotation));

                private static ulong DeviceTimeOf(RawSample<InputAction> sample) =>
                    sample.Timestamp - sample.Payload.DeviceUpdateAge;
            }

            /// <summary>Whether a gaze is sampled at a moment, and if so why it is left out there though its frame
            /// holds, null when it is usable.</summary>
            public readonly struct SampleMoment
            {
                public SampleMoment(bool sampled, (string ShortReason, string Reason)? leftOut)
                {
                    Sampled = sampled;
                    LeftOut = leftOut;
                }

                public bool Sampled { get; }
                public (string ShortReason, string Reason)? LeftOut { get; }
            }

            private InputActionGaze(Record record, (Guid Camera, string Position, string Rotation) source)
            {
                _record = record;
                _resolver = EyeGazeSourceResolver.For(record);
                // From the whole record: a value holds until the next sample, which can be before a time range.
                _positions = RecordInputActions.SamplesOf(record, source.Position, InputAction.ValueOneofCase.Vector3);
                _rotations =
                    RecordInputActions.SamplesOf(record, source.Rotation, InputAction.ValueOneofCase.Quaternion);
                _reading = new Lazy<GazeReading>(() =>
                    record.Frames.Count == 0 || _positions.Count == 0 || _rotations.Count == 0
                        ? new GazeReading(GazeReadingState.NoGaze, null)
                        : _resolver.Read(source.Position, source.Rotation, source.Camera));
                _missingSamples = new Lazy<string>(() =>
                    DescribeMissingSamples(record.InputActions, source.Position, source.Rotation));
                // A sample tells its device's update time only when it reports an earlier update: a record telling
                // none has no update times, or no samples to leave out.
                _deviceTimed = new Lazy<bool>(() =>
                    _positions.Concat(_rotations).Any(sample => sample.Payload.DeviceUpdateAge > 0));
                _frameMoments = new Lazy<SampleMoment[]>(() => Enumerable.Range(0, record.Frames.Count)
                    .Select(i => Moment(HeldAt(record.Frames[i].Timestamp))).ToArray());
            }

            /// <summary>How the record tells the gaze is read, before any choice of the user.</summary>
            public GazeReading Reading => _reading.Value;

            /// <summary>Why the record has no gaze samples of these actions, for the user, or null if it has some.
            /// </summary>
            public string MissingSamples => _missingSamples.Value;

            public static InputActionGaze Of(Record record, (Guid Camera, string Position, string Rotation) source)
            {
                var perSource = PerRecord.GetValue(record, _ => new());
                lock (perSource)
                {
                    if (!perSource.TryGetValue(source, out var gaze))
                        perSource[source] = gaze = new InputActionGaze(record, source);
                    return gaze;
                }
            }

            /// <summary>The samples held at a time: the last one of each action before it, none once canceled (see
            /// <see cref="RecordInputActions.HeldAt"/>).</summary>
            public Held HeldAt(ulong time) =>
                new(RecordInputActions.HeldAt(_positions, time), RecordInputActions.HeldAt(_rotations, time));

            /// <summary>The times either part of the gaze is sampled in [from, to), in order: the eye tracker's rate.
            /// </summary>
            public List<ulong> SampleTimesIn(ulong from, ulong to)
            {
                var times = new List<ulong>();
                if (to <= from)
                    return times;

                // Read twice a frame: merged in one pass, not through LINQ.
                var (positions, rotations) = (_positions.GetInTimeRange(from, to - 1),
                    _rotations.GetInTimeRange(from, to - 1));
                for (int p = 0, r = 0; p < positions.Count || r < rotations.Count;)
                {
                    var time = r == rotations.Count ||
                               p < positions.Count && positions[p].Timestamp <= rotations[r].Timestamp
                        ? positions[p].Timestamp
                        : rotations[r].Timestamp;
                    times.Add(time);
                    while (p < positions.Count && positions[p].Timestamp == time)
                        p++;
                    while (r < rotations.Count && rotations[r].Timestamp == time)
                        r++;
                }

                return times;
            }

            /// <summary>Whether the record tells its devices' update times (see <see cref="GazeSample.HeldUntil"/>).
            /// </summary>
            public bool DeviceTimed => _deviceTimed.Value;

            /// <summary>The first time after another either part of the gaze is sampled, null for none.</summary>
            public ulong? TimeAfter(ulong time) =>
                (_positions.TimeAfter(time), _rotations.TimeAfter(time)) switch
                {
                    ({ } position, { } rotation) => Math.Min(position, rotation),
                    var (position, rotation) => position ?? rotation
                };

            /// <summary>
            /// Whether the gaze sampled at a time is no new measure but the one held just before reported again (see
            /// <see cref="GazeSample.HeldUntil"/>): its devices' update the same, or, in a record without update times,
            /// its values.
            /// </summary>
            public bool ReportsAgain(ulong time)
            {
                var (before, after) = (HeldAt(time), HeldAt(time + 1));
                if (!Complete(before) || !Complete(after))
                    return false;
                return _deviceTimed.Value
                    ? before.DeviceTime == after.DeviceTime
                    : before.Position.Payload.Vector3.Equals(after.Position.Payload.Vector3) &&
                      before.Rotation.Payload.Quaternion.Equals(after.Rotation.Payload.Quaternion);
            }

            private static bool Complete(Held held) => held.Position != null && held.Rotation != null;

            /// <summary>The moment of the gaze held at a frame of the record, by its timestamp, judged once.</summary>
            public SampleMoment MomentAtFrame(ulong frameTime)
            {
                int low = 0, high = _record.Frames.Count;
                while (low < high)
                {
                    var mid = (low + high) / 2;
                    if (_record.Frames[mid].Timestamp < frameTime) low = mid + 1;
                    else high = mid;
                }

                return _frameMoments.Value[low];
            }

            /// <summary>
            /// The moment of a gaze held: whether it is sampled; read in the record's frame, gaze sampled before the
            /// first recorded frame is outside the analysable timeline, there being no scene to place it in; then the
            /// moments the record tells the gaze is unusable at (see <see cref="EyeGazeSourceResolver.LeftOut"/>).
            /// </summary>
            public SampleMoment Moment(Held held)
            {
                var (position, rotation) = (held.Position, held.Rotation);
                if (position == null || rotation == null)
                    return new SampleMoment(false, null);

                var firstFrameTime = _record.Frames.Count > 0 ? _record.Frames[0].Timestamp : 0;
                if (position.Timestamp < firstFrameTime || rotation.Timestamp < firstFrameTime)
                    return new SampleMoment(true,
                        ("before first frame", "gaze sampled before the record's first frame"));

                var headPose = Reading.State == GazeReadingState.HeadPoseNeeded;
                return new SampleMoment(true,
                    _resolver.LeftOut(position.Payload.Name, position.Timestamp, headPose) ??
                    _resolver.LeftOut(rotation.Payload.Name, rotation.Timestamp, headPose));
            }

            // Why the record has no gaze samples of these actions, for the user, or null if it has some.
            private static string DescribeMissingSamples(
                IReadOnlySamplesSortedList<RawSample<InputAction>> inputActions,
                string positionAction, string rotationAction)
            {
                if (RecordInputActions.SamplesOf(inputActions, positionAction, InputAction.ValueOneofCase.Vector3)
                        .Count == 0)
                    return "No gaze position samples for this action. " +
                           DescribeActionMismatch(inputActions, positionAction, InputAction.ValueOneofCase.Vector3);

                if (RecordInputActions.SamplesOf(inputActions, rotationAction, InputAction.ValueOneofCase.Quaternion)
                        .Count == 0)
                    return "No gaze rotation samples for this action. " +
                           DescribeActionMismatch(inputActions, rotationAction, InputAction.ValueOneofCase.Quaternion);

                return null;
            }

            // Explains why a gaze action yielded no usable sample, listing the recorded actions of the expected type.
            private static string DescribeActionMismatch(IEnumerable<RawSample<InputAction>> inputActionSamples,
                string action, InputAction.ValueOneofCase expectedValueCase)
            {
                var samples = inputActionSamples.ToList();
                var candidates = samples.Where(s => s.Payload.ValueCase == expectedValueCase)
                    .Select(s => s.Payload.Name).Distinct().OrderBy(name => name).ToList();
                var choose = candidates.Count == 0
                    ? $"The record has no {expectedValueCase} actions."
                    : $"{expectedValueCase} actions in this record: {string.Join(", ", candidates)}.";

                if (string.IsNullOrWhiteSpace(action))
                    return "Choose an action. " + choose;

                var recorded = samples.Where(s => s.Payload.Name == action).Select(s => s.Payload.ValueCase)
                    .Where(c => c != InputAction.ValueOneofCase.None).Distinct().ToList();

                if (recorded.Count == 0)
                    return $"\"{action}\" isn't in this record. {choose}";

                // A position action holds a Vector3, a rotation one a Quaternion: the other one's type hints at a swap.
                var otherFieldCase = expectedValueCase == InputAction.ValueOneofCase.Vector3
                    ? InputAction.ValueOneofCase.Quaternion
                    : InputAction.ValueOneofCase.Vector3;
                var swapped = recorded.Contains(otherFieldCase) ? "Are position and rotation swapped? " : "";
                return $"\"{action}\" records {string.Join("/", recorded)} values, and this needs " +
                       $"{expectedValueCase}. {swapped}{choose}";
            }
        }
    }
}
