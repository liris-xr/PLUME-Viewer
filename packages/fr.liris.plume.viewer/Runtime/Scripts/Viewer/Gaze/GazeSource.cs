using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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

    /// <summary>A gaze sample, placed in the world.</summary>
    public readonly struct GazeSample
    {
        public GazeSample(double time, Pose pose)
        {
            Time = time;
            Pose = pose;
        }

        /// <summary>When it was sampled, in seconds from the record's start.</summary>
        public double Time { get; }

        /// <summary>At the eye, looking along +Z.</summary>
        public Pose Pose { get; }
    }

    /// <summary>
    /// The eye gaze of a record, as a parameter: an XR camera and the input actions of its gaze position and rotation,
    /// read in the frame the record tells, else in the frame the user chose, decided once for the whole record (see
    /// <see cref="Reading"/>). A record may hold several, e.g. one per person. The viewer shows its field, suggests its
    /// camera and actions from the record, reads the user's choice for it in every panel (see
    /// <see cref="GazeChoices"/>), and waits for what it lacks before generating. It answers at the eye tracker's rate:
    /// the samples a frame holds (see <see cref="SamplesIn"/>) and what each looks at (see <see cref="Pick"/>); and the
    /// gaze at a frame's time (see <see cref="At"/>). Only whether a sample is usable varies over time: one that isn't,
    /// e.g. while the eye tracker lost tracking, is left out. A generation's result tells the frame its gaze was read
    /// in and the gaze it left out, and fails without any usable gaze (see <see cref="Served"/>).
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
        private readonly RecordedGaze _recorded;
        private readonly EyeGazeCoordinateSystem? _frameChoice;
        private readonly bool _headPoseAccepted;

        /// <param name="camera">The XR camera's record identifier.</param>
        /// <param name="positionAction">Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze
        /// Position".</param>
        /// <param name="rotationAction">Name of the input action of the gaze rotation.</param>
        /// <param name="frameChoice">The frame the user chose, read only when the record doesn't tell it.</param>
        /// <param name="headPoseAccepted">Whether the user accepts the head pose as the gaze, read only when there is
        /// no eye tracker.</param>
        internal GazeSource(Record record, Guid camera, string positionAction, string rotationAction,
            EyeGazeCoordinateSystem? frameChoice = null, bool headPoseAccepted = false)
        {
            _record = record;
            Camera = new RecordedObject<Camera>(camera);
            PositionAction = positionAction;
            RotationAction = rotationAction;
            _recorded = RecordedGaze.Of(record, camera, positionAction, rotationAction);
            _frameChoice = frameChoice;
            _headPoseAccepted = headPoseAccepted;
        }

        /// <summary>The XR camera the gaze is placed with, through its rig, and sees through: from its near plane
        /// on, on its layers.</summary>
        public RecordedObject<Camera> Camera { get; }

        /// <summary>Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze Position".</summary>
        internal string PositionAction { get; }

        /// <summary>Name of the input action of the gaze rotation.</summary>
        internal string RotationAction { get; }

        /// <summary>How the gaze is read over the whole record, as the record tells it, then the user's choice.
        /// </summary>
        internal GazeReading Reading => _recorded.Reading.Value.With(_frameChoice, _headPoseAccepted);

        /// <summary>
        /// How much gaze <see cref="At"/> and <see cref="SamplesIn"/> served a generation, and why they left the rest
        /// out, each frame or sample for the time it is held; null for a source serving none (see
        /// <see cref="Serving"/>).
        /// </summary>
        internal EyeGazeSourceTally Served { get; private set; }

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
            Camera.IsEmpty ? "Choose the XR camera to generate."
            : _recorded.MissingSamples.Value ??
              (MissingChoice(Reading) is { } choice ? $"{choice} to generate." : null);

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
            var camera = CameraAt(frame);
            var position = RecordInputActions.HeldAt(_recorded.Positions, frame.Timestamp);
            var rotation = RecordInputActions.HeldAt(_recorded.Rotations, frame.Timestamp);
            var reading = Reading;
            var leftOut = camera == null ? NoCamera : LeftOut(position, rotation, reading);
            Serve(frame.Timestamp, TimeRange.ToNanoseconds(frame.Duration), leftOut);
            return leftOut == null
                ? new GazeSample(frame.Time, Place(position, rotation, reading, camera.transform))
                : null;
        }

        /// <summary>
        /// The gaze samples a frame holds, at the eye tracker's rate: those sampled from its time (or the range's
        /// start) until the next frame's, placed in the world with its XR rig, those left out skipped (see
        /// <see cref="At"/>). Over a range, the samples of each frame replayed, in order.
        /// </summary>
        public IReadOnlyList<GazeSample> SamplesIn(Frame frame)
        {
            var samples = new List<GazeSample>();
            var camera = CameraAt(frame);
            var from = Math.Max(frame.Timestamp, frame.Generation?.TimeRange.StartNanoseconds ?? 0);
            var to = from + TimeRange.ToNanoseconds(frame.Duration);
            var reading = Reading;
            // Each time either part of the gaze changes, read just after it.
            var times = TimesIn(_recorded.Positions, from, to).Concat(TimesIn(_recorded.Rotations, from, to))
                .Distinct().OrderBy(time => time).ToList();
            for (var i = 0; i < times.Count; i++)
            {
                var position = RecordInputActions.HeldAt(_recorded.Positions, times[i] + 1);
                var rotation = RecordInputActions.HeldAt(_recorded.Rotations, times[i] + 1);
                var leftOut = camera == null ? NoCamera : LeftOut(position, rotation, reading);
                // Held until the next sample, or the frame's end.
                Serve(times[i], (i + 1 < times.Count ? times[i + 1] : to) - times[i], leftOut);
                if (leftOut == null)
                    samples.Add(new GazeSample(TimeRange.ToSeconds(times[i]),
                        Place(position, rotation, reading, camera.transform)));
            }

            return samples;
        }

        /// <summary>
        /// The surface the centre of a gaze hits in a frame (see <see cref="Frame.Pick"/>), or null for none, or
        /// without an XR camera: the first its XR camera draws, on the layers it draws, from its near plane on, nothing
        /// nearer being drawn for the eye, each LOD group at its finest level, through the objects hidden in the frame
        /// so far (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); its distance from the eye.
        /// </summary>
        /// <param name="eye">A gaze, e.g. the <see cref="GazeSample.Pose"/> of a sample the frame holds.</param>
        public PickHit? Pick(Frame frame, Pose eye)
        {
            var camera = CameraAt(frame);
            if (camera == null)
                return null;

            var near = camera.nearClipPlane;
            var hit = frame.Pick(new Ray(eye.position + eye.forward * near, eye.forward), camera.cullingMask);
            // Its distance from the eye, as the visualizer's.
            return hit is { } h ? new PickHit(h.Object, h.Renderer, h.Point, h.Normal, near + h.Distance) : null;
        }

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

            var position = RecordInputActions.HeldAt(_recorded.Positions, time);
            var rotation = RecordInputActions.HeldAt(_recorded.Rotations, time);
            if (position == null || rotation == null)
                return new WorldGaze(null, "No gaze sample at this time.");

            var reading = Reading;
            if (LeftOut(position, rotation, reading) is not { } leftOut)
                return new WorldGaze(Place(position, rotation, reading, xrCamera), null);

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
                    Count(tally, times[i], held[i], LeftOut(_recorded.MomentAt(times[i]), reading));
            }

            return tally;
        }

        /// <summary>Why the record has no gaze samples of these actions, for the user, or null if it has some.
        /// </summary>
        /// <param name="inputActions">The input action samples of the record.</param>
        internal static string MissingSamples(IReadOnlySamplesSortedList<RawSample<InputAction>> inputActions,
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
            return $"\"{action}\" records {string.Join("/", recorded)} values, and this needs {expectedValueCase}. " +
                   $"{swapped}{choose}";
        }

        // The times of the samples in [from, to).
        private static IEnumerable<ulong> TimesIn(IReadOnlySamplesSortedList<RawSample<InputAction>> samples,
            ulong from, ulong to) =>
            to > from ? samples.GetInTimeRange(from, to - 1).Select(sample => sample.Timestamp) : Enumerable.Empty<ulong>();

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

        // Why the gaze held, null while none is sampled yet, is left out, read as the reading tells, or null when it
        // is used.
        private (string ShortReason, string Reason)? LeftOut(RawSample<InputAction> position,
            RawSample<InputAction> rotation, GazeReading reading) =>
            LeftOut(_recorded.Moment(position, rotation), reading);

        // The frame decided for the whole record, only whether a sample is usable at its moment varies; a frame the
        // user chose reads every sample.
        private static (string ShortReason, string Reason)? LeftOut(RecordedGaze.SampleMoment moment,
            GazeReading reading) =>
            !moment.Sampled ? NoGaze
            : !reading.IsRead ? (reading.State == GazeReadingState.HeadPoseNeeded ? "head pose" : "frame unknown",
                reading.Reason)
            : reading.State == GazeReadingState.FrameChosen ? null
            : moment.LeftOut;

        // The world pose of an admitted gaze, at the eye looking along +Z. Samples are in Unity's convention, in
        // metres, as OpenXR eye gaze reports them: a bridge feeding another tracker must provide the same.
        private static Pose Place(RawSample<InputAction> position, RawSample<InputAction> rotation, GazeReading reading,
            Transform xrCamera)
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
            return new Pose(frame.MultiplyPoint3x4(position.Payload.Vector3.ToEngineType()),
                frame.rotation * rotation.Payload.Quaternion.ToEngineType());
        }

        /// <summary>
        /// The gaze of a source as its record tells it, judged once per source of a record, its XR camera and actions,
        /// and shared by every <see cref="GazeSource"/> reading it, whatever the user's choice and time range: its
        /// samples, its reading before any choice, what it lacks, and whether each sample is usable at its moment.
        /// </summary>
        private sealed class RecordedGaze
        {
            private static readonly ConditionalWeakTable<Record,
                Dictionary<(Guid Camera, string Position, string Rotation), RecordedGaze>> PerRecord = new();

            private readonly Record _record;
            private readonly EyeGazeSourceResolver _resolver;
            private readonly Lazy<SampleMoment[]> _moments;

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

            private RecordedGaze(Record record, Guid camera, string positionAction, string rotationAction)
            {
                _record = record;
                _resolver = EyeGazeSourceResolver.For(record);
                // From the whole record: a value holds until the next sample, which can be before a time range.
                Positions = RecordInputActions.SamplesOf(record, positionAction, InputAction.ValueOneofCase.Vector3);
                Rotations = RecordInputActions.SamplesOf(record, rotationAction, InputAction.ValueOneofCase.Quaternion);
                Reading = new Lazy<GazeReading>(() =>
                    record.Frames.Count == 0 || Positions.Count == 0 || Rotations.Count == 0
                        ? new GazeReading(GazeReadingState.NoGaze, null)
                        : _resolver.Read(positionAction, rotationAction, camera));
                MissingSamples = new Lazy<string>(() =>
                    GazeSource.MissingSamples(record.InputActions, positionAction, rotationAction));
                _moments = new Lazy<SampleMoment[]>(() => Enumerable.Range(0, record.Frames.Count)
                    .Select(i => MomentAtTime(record.Frames[i].Timestamp)).ToArray());
            }

            public IReadOnlySamplesSortedList<RawSample<InputAction>> Positions { get; }
            public IReadOnlySamplesSortedList<RawSample<InputAction>> Rotations { get; }

            /// <summary>How the record tells the gaze is read, before any choice of the user.</summary>
            public Lazy<GazeReading> Reading { get; }

            /// <summary>See <see cref="GazeSource.MissingSamples"/>.</summary>
            public Lazy<string> MissingSamples { get; }

            public static RecordedGaze Of(Record record, Guid camera, string positionAction, string rotationAction)
            {
                var perSource = PerRecord.GetValue(record, _ => new());
                lock (perSource)
                {
                    var source = (camera, positionAction, rotationAction);
                    if (!perSource.TryGetValue(source, out var recorded))
                        perSource[source] = recorded = new RecordedGaze(record, camera, positionAction, rotationAction);
                    return recorded;
                }
            }

            /// <summary>The moment of the gaze held at a frame of the record, by its timestamp, judged once.</summary>
            public SampleMoment MomentAt(ulong frameTime)
            {
                int low = 0, high = _record.Frames.Count;
                while (low < high)
                {
                    var mid = (low + high) / 2;
                    if (_record.Frames[mid].Timestamp < frameTime) low = mid + 1;
                    else high = mid;
                }

                return _moments.Value[low];
            }

            /// <summary>
            /// The moment of a gaze held, null while none is sampled yet: read in the record's frame, gaze sampled
            /// before the first recorded frame is outside the analysable timeline, there being no scene to place it
            /// in; then the moments the record tells the gaze is unusable at (see
            /// <see cref="EyeGazeSourceResolver.LeftOut"/>).
            /// </summary>
            public SampleMoment Moment(RawSample<InputAction> position, RawSample<InputAction> rotation)
            {
                if (position == null || rotation == null)
                    return new SampleMoment(false, null);

                var firstFrameTime = _record.Frames.Count > 0 ? _record.Frames[0].Timestamp : 0;
                if (position.Timestamp < firstFrameTime || rotation.Timestamp < firstFrameTime)
                    return new SampleMoment(true,
                        ("before first frame", "gaze sampled before the record's first frame"));

                var headPose = Reading.Value.State == GazeReadingState.HeadPoseNeeded;
                return new SampleMoment(true,
                    _resolver.LeftOut(position.Payload.Name, position.Timestamp, headPose) ??
                    _resolver.LeftOut(rotation.Payload.Name, rotation.Timestamp, headPose));
            }

            private SampleMoment MomentAtTime(ulong time) =>
                Moment(RecordInputActions.HeldAt(Positions, time), RecordInputActions.HeldAt(Rotations, time));
        }
    }
}
