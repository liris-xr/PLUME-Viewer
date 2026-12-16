using System;
using System.Collections.Generic;
using System.Linq;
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

    /// <summary>Whether the record tells the frame of a gaze source, over the whole record.</summary>
    internal enum EyeGazeFrameState
    {
        /// <summary>No gaze is sampled.</summary>
        NoGaze,

        /// <summary>Some gaze is OpenXR eye gaze, in the XR tracking space: only that gaze is used.</summary>
        Recorded,

        /// <summary>No eye tracker: the only gaze is the head pose, used if the user accepts it.</summary>
        HeadPose,

        /// <summary>The record doesn't tell the frame: the user chooses it.</summary>
        Choice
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

    /// <summary>Gaze samples in a row that hold still (see <see cref="GazeSource.Fixations"/>).</summary>
    public readonly struct Fixation
    {
        public Fixation(double start, double end, Pose pose, int firstSample, int sampleCount)
        {
            Start = start;
            End = end;
            Pose = pose;
            FirstSample = firstSample;
            SampleCount = sampleCount;
        }

        /// <summary>Its first sample's time, in seconds from the record's start.</summary>
        public double Start { get; }

        /// <summary>Its last sample's time, in seconds from the record's start.</summary>
        public double End { get; }

        /// <summary>In seconds.</summary>
        public double Duration => End - Start;

        /// <summary>Its mean gaze: at the mean eye position, looking along the mean direction (+Z).</summary>
        public Pose Pose { get; }

        /// <summary>The index of its first sample among the samples it was found in.</summary>
        public int FirstSample { get; }

        public int SampleCount { get; }
    }

    /// <summary>
    /// The eye gaze of a record, as a parameter: an XR camera and the input actions of its gaze position and rotation,
    /// read in the frame the record guarantees, else in the frame the user chose, decided over the whole record. The
    /// viewer shows its field, suggests its camera and actions from the record, shares it with every gaze panel of the
    /// record, and waits for what it lacks before generating. It answers at the eye tracker's rate: the samples a
    /// frame holds (see <see cref="SamplesIn"/>), the fixations among them (see <see cref="Fixations"/>) and what
    /// each looks at (see <see cref="Pick"/>); and the gaze at a frame's time (see <see cref="At"/>). Gaze the record
    /// doesn't guarantee, e.g. while the eye tracker lost tracking, is left out (see <see cref="Report"/>).
    /// </summary>
    public sealed class GazeSource
    {
        /// <summary>The far plane of what the gaze sees, in metres: no surface is seen further.</summary>
        public const float Far = 1000f;

        /// <summary>The resolution of what the gaze sees (see <see cref="VisibilityBuffer"/>): the eye gaze heatmap's
        /// depth resolution, for the same occlusion.</summary>
        internal const int Resolution = 512;

        // Samples further apart end a fixation, the gaze lost in between: Tobii's I-VT "max gap length".
        private const double MaxFixationGap = 0.075;

        private readonly Record _record;
        private readonly EyeGazeSourceResolver _resolver;
        private readonly IReadOnlySamplesSortedList<RawSample<InputAction>> _positions;
        private readonly IReadOnlySamplesSortedList<RawSample<InputAction>> _rotations;

        // Counted once, shared with the same gaze read with another choice.
        private readonly Lazy<EyeGazeSourceTally> _recordTally;
        private readonly Lazy<string> _missingSamples;

        private EyeGazeCoordinateSystem? _frameChoice;
        private bool _headPoseAccepted;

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
            _resolver = EyeGazeSourceResolver.For(record);
            // From the whole record: a value holds until the next sample, which can be before a time range.
            _positions = RecordInputActions.SamplesOf(record, positionAction, InputAction.ValueOneofCase.Vector3);
            _rotations = RecordInputActions.SamplesOf(record, rotationAction, InputAction.ValueOneofCase.Quaternion);
            _frameChoice = frameChoice;
            _headPoseAccepted = headPoseAccepted;
            _recordTally = new Lazy<EyeGazeSourceTally>(() => TallyOf(0, record.Duration, null, false));
            _missingSamples = new Lazy<string>(() =>
                MissingSamples(record.InputActions, positionAction, rotationAction));
        }

        /// <summary>The XR camera the gaze is placed with, through its rig, and sees through: from its near plane
        /// on, on its layers.</summary>
        public RecordedObject<Camera> Camera { get; }

        /// <summary>Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze Position".</summary>
        internal string PositionAction { get; }

        /// <summary>Name of the input action of the gaze rotation.</summary>
        internal string RotationAction { get; }

        /// <summary>The gaze of the whole record as the record tells it, before any choice of the user: what
        /// <see cref="FrameState"/> is decided on.</summary>
        internal EyeGazeSourceTally RecordTally => _recordTally.Value;

        /// <summary>Whether the record tells the frame of the gaze: some gaze guaranteed, only it is used.</summary>
        internal EyeGazeFrameState FrameState =>
            RecordTally.WithGaze == 0 ? EyeGazeFrameState.NoGaze
            : RecordTally.Guaranteed > 0 ? EyeGazeFrameState.Recorded
            : RecordTally.HeadPose > 0 ? EyeGazeFrameState.HeadPose
            : EyeGazeFrameState.Choice;

        /// <summary>The frame the user chose, when the record doesn't tell it; null when it does.</summary>
        internal EyeGazeCoordinateSystem? ChosenFrame =>
            _frameChoice != null && FrameState == EyeGazeFrameState.Choice ? _frameChoice : null;

        /// <summary>Whether the head pose is read as the gaze: there is no eye tracker and the user accepts it.
        /// </summary>
        internal bool UseHeadPose => _headPoseAccepted && FrameState == EyeGazeFrameState.HeadPose;

        /// <summary>What the user must do for the gaze to be read, e.g. "Choose the gaze frame"; null when nothing.
        /// </summary>
        internal string MissingChoice => FrameState switch
        {
            EyeGazeFrameState.Choice when _frameChoice == null => "Choose the gaze frame",
            EyeGazeFrameState.HeadPose when !_headPoseAccepted => "Tick \"Use head pose as gaze\"",
            _ => null
        };

        /// <summary>What generating waits for, for the user, e.g. "Choose the gaze frame to generate."; null when
        /// nothing.</summary>
        internal string Missing =>
            Camera.IsEmpty ? "Choose the XR camera to generate."
            : _missingSamples.Value ?? (MissingChoice is { } choice ? $"{choice} to generate." : null);

        /// <summary>The same gaze, read with another choice of the user.</summary>
        internal GazeSource WithChoice(EyeGazeCoordinateSystem? frameChoice, bool headPoseAccepted)
        {
            var gaze = (GazeSource)MemberwiseClone();
            gaze._frameChoice = frameChoice;
            gaze._headPoseAccepted = headPoseAccepted;
            return gaze;
        }

        /// <summary>The gaze at a frame's time, with its XR camera then; null without one: none sampled yet, tracking
        /// lost, left out, or no XR camera in the frame.</summary>
        public GazeSample? At(Frame frame) =>
            WorldGazeAt(frame).Pose is { } pose ? new GazeSample(frame.Time, pose) : null;

        /// <summary>
        /// The gaze samples a frame holds, at the eye tracker's rate: those sampled from its time (or the range's
        /// start) until the next frame's, placed in the world with its XR rig, those left out skipped (see
        /// <see cref="At"/>). Over a range, the samples of each frame replayed, in order.
        /// </summary>
        public IReadOnlyList<GazeSample> SamplesIn(Frame frame)
        {
            var samples = new List<GazeSample>();
            var camera = CameraAt(frame);
            if (camera == null)
                return samples;

            var from = Math.Max(frame.Timestamp, frame.Generation?.TimeRange.StartNanoseconds ?? 0);
            var to = from + TimeRange.ToNanoseconds(frame.Duration);
            var judged = new EyeGazeSourceTally();
            // Each time either part of the gaze changes, read just after it.
            foreach (var time in TimesIn(_positions, from, to).Concat(TimesIn(_rotations, from, to)).Distinct()
                         .OrderBy(time => time))
            {
                var position = RecordInputActions.HeldAt(_positions, time + 1);
                var rotation = RecordInputActions.HeldAt(_rotations, time + 1);
                if (Admits(position, rotation, time, 1, judged, ChosenFrame, UseHeadPose))
                    samples.Add(new GazeSample(TimeRange.ToSeconds(time),
                        Place(position, rotation, camera.transform)));
            }

            return samples;
        }

        /// <summary>
        /// The surface the centre of a gaze hits in a frame (see <see cref="Frame.Pick"/>), or null for none, or
        /// without an XR camera: the first its XR camera draws, on the layers it draws, from its near plane on, nothing
        /// nearer being drawn for the eye, each LOD group at its finest level, through the objects hidden in the frame
        /// so far (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); its distance from the eye.
        /// </summary>
        /// <param name="eye">A gaze, e.g. the <see cref="GazeSample.Pose"/> of a sample the frame holds, or the
        /// <see cref="Fixation.Pose"/> of a fixation.</param>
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

        /// <summary>
        /// The fixations among gaze samples in time order, by velocity threshold (I-VT, Salvucci and Goldberg 2000):
        /// samples in a row whose gaze turns slower than <paramref name="maxSpeed"/>, with no gap over 75 ms between
        /// them, lasting at least <paramref name="minDuration"/>. Turns are measured in the world: a turn of the rig
        /// counts as eye movement. What a fixation looks at is what its samples hit (see <see cref="Pick"/>).
        /// </summary>
        /// <param name="samples">E.g. those of each frame replayed (see <see cref="SamplesIn"/>).</param>
        /// <param name="maxSpeed">In degrees per second; 30 by default, as Tobii's I-VT filter.</param>
        /// <param name="minDuration">In seconds; 0.1 by default.</param>
        public static IReadOnlyList<Fixation> Fixations(IReadOnlyList<GazeSample> samples, float maxSpeed = 30,
            double minDuration = 0.1)
        {
            var fixations = new List<Fixation>();
            var first = 0;
            for (var i = 1; i <= samples.Count; i++)
            {
                // A fixation goes on until a saccade, a gap or the last sample.
                if (i < samples.Count)
                {
                    var elapsed = samples[i].Time - samples[i - 1].Time;
                    var turn = Vector3.Angle(samples[i - 1].Pose.forward, samples[i].Pose.forward);
                    if (elapsed <= MaxFixationGap && turn <= maxSpeed * elapsed)
                        continue;
                }

                if (samples[i - 1].Time - samples[first].Time >= minDuration)
                {
                    var held = Enumerable.Range(first, i - first).Select(index => samples[index].Pose).ToList();
                    var position = held.Aggregate(Vector3.zero, (sum, pose) => sum + pose.position) / held.Count;
                    var forward = held.Aggregate(Vector3.zero, (sum, pose) => sum + pose.forward);
                    fixations.Add(new Fixation(samples[first].Time, samples[i - 1].Time,
                        new Pose(position, Quaternion.LookRotation(forward, held[0].up)), first, i - first));
                }

                first = i;
            }

            return fixations;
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
        /// the gaze left out, e.g. not guaranteed, telling the user what to choose when that would show it.
        /// </summary>
        /// <param name="xrCamera">The XR camera at that time, null when the scene has none.</param>
        internal WorldGaze At(ulong time, Transform xrCamera)
        {
            if (xrCamera == null)
                return new WorldGaze(null, "The XR camera isn't in the scene at this time.");

            var position = RecordInputActions.HeldAt(_positions, time);
            var rotation = RecordInputActions.HeldAt(_rotations, time);
            if (position == null || rotation == null)
                return new WorldGaze(null, "No gaze sample at this time.");

            // Held 1 ns, to read its source back.
            var judged = new EyeGazeSourceTally();
            if (Admits(position, rotation, time, 1, judged, ChosenFrame, UseHeadPose))
                return new WorldGaze(Place(position, rotation, xrCamera), null);

            // A chosen frame would show any gaze; accepting the head pose, only the head pose.
            var fix = MissingChoice is { } choice && (FrameState == EyeGazeFrameState.Choice || judged.HeadPose > 0)
                ? $" {choice} to show it."
                : "";
            return new WorldGaze(null, $"Gaze hidden at this time: {judged.MainReason}.{fix}");
        }

        /// <summary>The gaze in the world at a frame held, with its XR camera then (see
        /// <see cref="HeldFrames"/>), or why there is none.</summary>
        internal WorldGaze WorldGazeAt(Frame frame) =>
            At(frame.Timestamp, CameraAt(frame) is { } camera ? camera.transform : null);

        // The XR camera at a frame held, null while the frame has none, or has it without its Camera.
        private UnityEngine.Camera CameraAt(Frame frame) =>
            frame.ObjectOf(Camera) is { } go && go.TryGetComponent<UnityEngine.Camera>(out var camera) ? camera : null;

        /// <summary>
        /// How much of <paramref name="timeRange"/> has gaze used, and why the rest is left out:
        /// the gaze at each frame holding it, judged as <see cref="At(ulong, Transform)"/> judges it, for the time the
        /// frame is held (see <see cref="HeldFrames"/>).
        /// </summary>
        internal EyeGazeSourceTally Tally(TimeRange timeRange) =>
            TallyOf(timeRange.StartNanoseconds, timeRange.EndNanoseconds, ChosenFrame, UseHeadPose);

        /// <summary>The frame the gaze is read in, where it comes from, how much of <paramref name="timeRange"/> has
        /// gaze used and why the rest is left out: what a result tells of its gaze.</summary>
        public EyeGazeFrameReport Report(TimeRange timeRange) => new(
            ChosenFrame ?? EyeGazeCoordinateSystem.TrackingSpace,
            ChosenFrame != null ? EyeGazeFrameProvenance.ChosenByUser
            : UseHeadPose ? EyeGazeFrameProvenance.HeadPose
            : EyeGazeFrameProvenance.Recorded,
            Tally(timeRange));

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

        private EyeGazeSourceTally TallyOf(ulong start, ulong end, EyeGazeCoordinateSystem? chosenFrame,
            bool useHeadPose)
        {
            var tally = new EyeGazeSourceTally();
            var times = HeldFrames.Timestamps(_record, start, end);
            var held = HeldFrames.Weights(times, start, end);
            for (var i = 0; i < times.Count; i++)
            {
                // As the analyses see them: frames held no time are not called back.
                if (held[i] > 0)
                    Admits(RecordInputActions.HeldAt(_positions, times[i]),
                        RecordInputActions.HeldAt(_rotations, times[i]), times[i], held[i], tally, chosenFrame,
                        useHeadPose);
            }

            return tally;
        }

        // Judges the gaze held at a frame, null while none is sampled yet, and counts it in the tally for the time the
        // frame is held: whether it is placed. Read in the record's frame, gaze sampled before the first recorded frame
        // is outside the analysable timeline, there being no scene to place it in: not placed either.
        private bool Admits(RawSample<InputAction> position, RawSample<InputAction> rotation, ulong time, ulong held,
            EyeGazeSourceTally tally, EyeGazeCoordinateSystem? chosenFrame, bool useHeadPose)
        {
            if (position == null || rotation == null)
            {
                tally.Exclude(time, held, "no gaze", "no gaze sampled yet");
                return false;
            }

            if (chosenFrame != null)
            {
                tally.Add(time, held, new EyeGazeSource(EyeGazeSourceVerdict.Guaranteed), false);
                return true;
            }

            var firstFrameTime = _record.Frames.Count > 0 ? _record.Frames[0].Timestamp : 0;
            if (position.Timestamp < firstFrameTime || rotation.Timestamp < firstFrameTime)
            {
                tally.Exclude(time, held, "before first frame", "gaze sampled before the record's first frame");
                return false;
            }

            var source = EyeGazeSource.Combine(
                _resolver.Resolve(position.Payload.Name, position.Timestamp, Camera.Guid),
                _resolver.Resolve(rotation.Payload.Name, rotation.Timestamp, Camera.Guid));
            tally.Add(time, held, source, useHeadPose);
            return source.Verdict == EyeGazeSourceVerdict.Guaranteed ||
                   useHeadPose && source.Verdict == EyeGazeSourceVerdict.HeadPose;
        }

        // The world pose of an admitted gaze, at the eye looking along +Z. Samples are in Unity's convention, in
        // metres, as OpenXR eye gaze reports them: a bridge feeding another tracker must provide the same.
        private Pose Place(RawSample<InputAction> position, RawSample<InputAction> rotation, Transform xrCamera)
        {
            // Scale included, so that a gaze relative to the head lands where the same gaze in the tracking space does.
            var frame = ChosenFrame switch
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
    }
}
