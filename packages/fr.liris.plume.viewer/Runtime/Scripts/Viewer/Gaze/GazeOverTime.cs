using System;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analysis;
using UnityEngine;
using Frame = PLUME.Viewer.Analysis.Frame;

namespace PLUME.Viewer.Gaze
{
    // cf. https://developer.tobii.com/xr/learn/technical-information/coordinate-systems/#eye-tracking-coordinate-system
    public enum EyeGazeCoordinateSystem
    {
        TrackingSpace,
        World,
        Camera
    }

    /// <summary>Whether the record tells the frame of a gaze source, over the whole record.</summary>
    public enum EyeGazeFrameState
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
    public readonly struct WorldGaze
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

    /// <summary>
    /// The eye gaze of a record over time, from one source: an XR camera and the input actions of its gaze position and
    /// rotation. It answers where the gaze is in the world at a time, or why there is none (see <see cref="At"/>), what
    /// it hits at a frame held (see <see cref="HitAt"/>), and how much of a time range has gaze used and why the rest
    /// is left out (see <see cref="Tally"/>). The gaze is read in the frame the record guarantees, else in the frame
    /// the user chose, decided over the whole record whatever the time range (see <see cref="FrameState"/>), so that
    /// the panels sharing a source agree. The samples, the
    /// <see cref="EyeGazeSourceResolver"/> judging them and their placement in the world stay behind it.
    /// </summary>
    public sealed class GazeOverTime
    {
        /// <summary>The far plane of <see cref="Lens"/>: no surface is seen further.</summary>
        public const float Far = 1000f;

        /// <summary>The resolution of what the gaze sees (see <see cref="SceneHits"/>): the eye gaze heatmap's depth
        /// resolution, for the same occlusion.</summary>
        public const int Resolution = 512;

        private readonly Record _record;
        private readonly EyeGazeSourceResolver _resolver;
        private readonly IReadOnlySamplesSortedList<RawSample<InputAction>> _positions;
        private readonly IReadOnlySamplesSortedList<RawSample<InputAction>> _rotations;

        // Counted once, shared with the same gaze read with another choice.
        private readonly Lazy<EyeGazeSourceTally> _recordTally;

        private EyeGazeCoordinateSystem? _frameChoice;
        private bool _headPoseAccepted;

        /// <param name="camera">The XR camera's record identifier.</param>
        /// <param name="positionAction">Name of the input action of the gaze position, e.g. "XRI Head/Eye Gaze
        /// Position".</param>
        /// <param name="rotationAction">Name of the input action of the gaze rotation.</param>
        /// <param name="frameChoice">The frame the user chose, read only when the record doesn't tell it.</param>
        /// <param name="headPoseAccepted">Whether the user accepts the head pose as the gaze, read only when there is
        /// no eye tracker.</param>
        public GazeOverTime(Record record, Guid camera, string positionAction, string rotationAction,
            EyeGazeCoordinateSystem? frameChoice = null, bool headPoseAccepted = false)
        {
            _record = record;
            Camera = camera;
            _resolver = EyeGazeSourceResolver.For(record);
            // From the whole record: a value holds until the next sample, which can be before a time range.
            _positions = SamplesOf(record.InputActions, positionAction, InputAction.ValueOneofCase.Vector3);
            _rotations = SamplesOf(record.InputActions, rotationAction, InputAction.ValueOneofCase.Quaternion);
            _frameChoice = frameChoice;
            _headPoseAccepted = headPoseAccepted;
            _recordTally = new Lazy<EyeGazeSourceTally>(() => TallyOf(0, record.Duration, null, false));
        }

        /// <summary>The XR camera's record identifier.</summary>
        public Guid Camera { get; }

        /// <summary>The gaze of the whole record as the record tells it, before any choice of the user: what
        /// <see cref="FrameState"/> is decided on.</summary>
        public EyeGazeSourceTally RecordTally => _recordTally.Value;

        /// <summary>Whether the record tells the frame of the gaze: some gaze guaranteed, only it is used.</summary>
        public EyeGazeFrameState FrameState =>
            RecordTally.WithGaze == 0 ? EyeGazeFrameState.NoGaze
            : RecordTally.Guaranteed > 0 ? EyeGazeFrameState.Recorded
            : RecordTally.HeadPose > 0 ? EyeGazeFrameState.HeadPose
            : EyeGazeFrameState.Choice;

        /// <summary>The frame the user chose, when the record doesn't tell it; null when it does.</summary>
        public EyeGazeCoordinateSystem? ChosenFrame =>
            _frameChoice != null && FrameState == EyeGazeFrameState.Choice ? _frameChoice : null;

        /// <summary>Whether the head pose is read as the gaze: there is no eye tracker and the user accepts it.
        /// </summary>
        public bool UseHeadPose => _headPoseAccepted && FrameState == EyeGazeFrameState.HeadPose;

        /// <summary>What the user must do for the gaze to be read, e.g. "Choose the gaze frame"; null when nothing.
        /// </summary>
        public string MissingChoice => FrameState switch
        {
            EyeGazeFrameState.Choice when _frameChoice == null => "Choose the gaze frame",
            EyeGazeFrameState.HeadPose when !_headPoseAccepted => "Tick \"Use head pose as gaze\"",
            _ => null
        };

        /// <summary>The same gaze, read with another choice of the user.</summary>
        public GazeOverTime WithChoice(EyeGazeCoordinateSystem? frameChoice, bool headPoseAccepted)
        {
            var gaze = (GazeOverTime)MemberwiseClone();
            gaze._frameChoice = frameChoice;
            gaze._headPoseAccepted = headPoseAccepted;
            return gaze;
        }

        /// <summary>The frustum the gaze sees through, twice the foveal angle wide, from its XR camera's near plane on,
        /// nothing nearer being drawn for the eye: the eye gaze heatmap's lens, and the visualizer's footprint.
        /// </summary>
        /// <param name="fovealAngle">Between the optical axis of the eye and the fovea boundary, in degrees.</param>
        /// <param name="near">The XR camera's near plane, in metres.</param>
        public static Matrix4x4 Lens(float fovealAngle, float near) =>
            Matrix4x4.Perspective(fovealAngle * 2, 1, near, Far);

        /// <summary>
        /// The gaze in the world at <paramref name="time"/>, or why there is none: no XR camera, no gaze sampled, or
        /// the gaze left out, e.g. not guaranteed, telling the user what to choose when that would show it.
        /// </summary>
        /// <param name="xrCamera">The XR camera at that time, null when the scene has none.</param>
        public WorldGaze At(ulong time, Transform xrCamera)
        {
            if (xrCamera == null)
                return new WorldGaze(null, "The XR camera isn't in the scene at this time.");

            var position = HeldAt(_positions, time);
            var rotation = HeldAt(_rotations, time);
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
        /// <see cref="RecordQueries.HeldFrames"/>), or why there is none.</summary>
        public WorldGaze At(Frame frame) =>
            At(frame.Timestamp, CameraAt(frame) is { } camera ? camera.transform : null);

        /// <summary>
        /// The surface the centre of the gaze hits at a frame its analysis replays (see
        /// <see cref="Frame.Raycast"/>), or null for none, or for a frame without a gaze (see
        /// <see cref="At(Frame)"/>): the first its XR camera draws, on the layers it draws, from its near plane on,
        /// nothing nearer being drawn for the eye, each LOD group at its finest level, through the objects hidden in
        /// the frame so far (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); its distance from the eye.
        /// </summary>
        public SceneHit? HitAt(Frame frame)
        {
            if (At(frame).Pose is not { } eye)
                return null;

            var camera = CameraAt(frame);
            var near = camera.nearClipPlane;
            var hit = frame.Raycast(new Ray(eye.position + eye.forward * near, eye.forward), camera.cullingMask);
            // Its distance from the eye, as the visualizer's.
            return hit is { } h ? new SceneHit(h.Object, h.Renderer, h.Point, h.Normal, near + h.Distance) : null;
        }

        /// <summary>The frustum the gaze sees through at a frame held (see <see cref="Lens"/>), from its XR camera's
        /// near plane then; null while the frame has no XR camera.</summary>
        /// <param name="fovealAngle">Between the optical axis of the eye and the fovea boundary, in degrees.</param>
        public Matrix4x4? LensAt(Frame frame, float fovealAngle) =>
            CameraAt(frame) is { } camera ? Lens(fovealAngle, camera.nearClipPlane) : null;

        // The XR camera at a frame held, null while the frame has none, or has it without its Camera.
        private UnityEngine.Camera CameraAt(Frame frame) =>
            frame.ObjectOf(Camera) is { } go && go.TryGetComponent<UnityEngine.Camera>(out var camera) ? camera : null;

        /// <summary>
        /// How much of <paramref name="timeRange"/> has gaze used, and why the rest is left out:
        /// the gaze at each frame holding it, judged as <see cref="At"/> judges it, for the time the frame is held
        /// (see <see cref="RecordQueries.HeldFrames"/>).
        /// </summary>
        public EyeGazeSourceTally Tally(TimeRange timeRange) =>
            TallyOf(timeRange.StartNanoseconds, timeRange.EndNanoseconds, ChosenFrame, UseHeadPose);

        /// <summary>The frame the gaze is read in, where it comes from, and the <see cref="Tally"/> over
        /// <paramref name="timeRange"/>: what a result tells of its gaze.</summary>
        public EyeGazeFrameReport Report(TimeRange timeRange) => new(
            ChosenFrame ?? EyeGazeCoordinateSystem.TrackingSpace,
            ChosenFrame != null ? EyeGazeFrameProvenance.ChosenByUser
            : UseHeadPose ? EyeGazeFrameProvenance.HeadPose
            : EyeGazeFrameProvenance.Recorded,
            Tally(timeRange));

        /// <summary>The samples of the action with values of this type, e.g. Vector3 for a gaze position.</summary>
        public static IReadOnlySamplesSortedList<RawSample<InputAction>> SamplesOf(
            IReadOnlySamplesSortedList<RawSample<InputAction>> inputActions, string action,
            InputAction.ValueOneofCase valueType) =>
            inputActions?.Where(s => s.Payload.Name == action && s.Payload.ValueCase == valueType);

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
                    Admits(HeldAt(_positions, times[i]), HeldAt(_rotations, times[i]), times[i], held[i], tally,
                        chosenFrame, useHeadPose);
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

            var source = EyeGazeSource.Combine(_resolver.Resolve(position.Payload.Name, position.Timestamp, Camera),
                _resolver.Resolve(rotation.Payload.Name, rotation.Timestamp, Camera));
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

        // The gaze sample in effect at a time: the last one before it, which holds until the next one since a value
        // action only reports changes (e.g. a constant gaze origin is recorded once). Null when there is none, or when
        // the action was canceled (e.g. tracking lost), whose value is a default one.
        private static RawSample<InputAction> HeldAt(IReadOnlySamplesSortedList<RawSample<InputAction>> samples,
            ulong time)
        {
            var idx = samples.FirstIndexBeforeTimestamp(time);
            if (idx < 0)
                return null;

            var sample = samples[idx];
            return sample.Payload.Phase == InputActionPhase.Canceled ? null : sample;
        }
    }
}
