using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using InputDevice = PLUME.Sample.Unity.InputDevice;

namespace PLUME.Viewer
{
    /// <summary>
    /// Tells from the metadata the recorder writes whether the gaze of input actions is OpenXR eye gaze in the XR
    /// tracking space of the camera's rig, whose anchor is the camera's parent: decided once for the whole record (see
    /// <see cref="Read(string, string, Guid)"/>), from the controls the actions are bound to and the rig. Unity's
    /// OpenXR plugin locates the gaze and the HMD against the same base space at the same time, in every tracking
    /// origin mode, so the mode does not matter (e.g. "Floor" maps to the STAGE space at session start, but to
    /// LOCAL_FLOOR on an explicit switch). Then it tells the moments a sample is left out (see <see cref="LeftOut"/>):
    /// right after a switch of that base (a mode change or a recenter), one frame's gaze is still located in the old
    /// one, so the samples of the frame of a change, and of the next, are left out.
    /// </summary>
    internal sealed class EyeGazeSourceResolver
    {
        public const string HmdPositionPath = "<XRHMD>/centerEyePosition";
        public const string HmdRotationPath = "<XRHMD>/centerEyeRotation";

        private static readonly ConditionalWeakTable<Record, EyeGazeSourceResolver> Cache = new();

        private readonly IReadOnlyList<ulong> _frameTimes;
        private readonly Dictionary<uint, InputDevice> _devices = new();
        private readonly Dictionary<uint, List<(ulong Time, InputDeviceTrackingState State)>> _trackingStates = new();
        private readonly Dictionary<string, List<(ulong Time, InputActionControls Controls)>> _controls = new();
        private readonly Dictionary<string, List<ulong>> _controlsChanges = new();
        // The action recorded with each set of binding paths, to find the bound controls of a tracked pose driver
        // reading an action of the record (e.g. XRI's "XRI Head/Position").
        private readonly Dictionary<string, string> _actionsByBindings = new();
        private readonly List<ulong> _originChanges = new();
        private readonly List<(ulong Time, SessionStateUpdate State)> _sessionStates = new();
        private readonly Dictionary<Guid, List<(ulong Time, Guid Parent)>> _parents = new();
        private readonly Dictionary<uint, List<(ulong Time, RigComponent State)>> _rig = new();

        // The state of a tracked pose driver, legacy tracked pose driver or XR origin, accumulated over its updates.
        private sealed class RigComponent
        {
            public RigKind Kind;
            public Guid GameObject;
            public bool Alive;
            public bool Enabled;
            public TrackingType TrackingType;
            public IReadOnlyList<string> PositionPaths;
            public IReadOnlyList<string> RotationPaths;
            public bool RelativeTransform;
            public Guid Camera;
            public Guid CameraOffset;

            public RigComponent Copy() => (RigComponent)MemberwiseClone();
        }

        private enum RigKind
        {
            PoseDriver,
            LegacyPoseDriver,
            Origin
        }

        /// <param name="samples">The record's timestamped samples (devices, tracking states, bound controls, XR
        /// settings), a sample of each input action (for its binding paths) and its frame samples of the rig (tracked
        /// pose drivers, XR origins and reparented transforms), at the time of their frame.</param>
        /// <param name="frameTimes">The time of each frame, in order.</param>
        /// <param name="gameObjectOf">The GameObject of a component.</param>
        /// <param name="guidOf">The GUID of a GameObject.</param>
        public EyeGazeSourceResolver(IEnumerable<RawSample> samples, IReadOnlyList<ulong> frameTimes,
            Func<ComponentIdentifier, Guid> gameObjectOf, Func<GameObjectIdentifier, Guid> guidOf)
        {
            _frameTimes = frameTimes;
            XRSettingsUpdate lastSettings = null;
            var lastControls = new Dictionary<string, InputActionControls>();

            foreach (var sample in samples.OrderBy(s => s.Timestamp))
            {
                var time = sample.Timestamp;

                switch (sample.Payload)
                {
                    case InputDevice device:
                        _devices[device.Id] = device;
                        break;
                    case InputDeviceTrackingState state:
                        ListOf(_trackingStates, state.Device).Add((time, state));
                        break;
                    case InputAction action:
                        _actionsByBindings.TryAdd(string.Join("\n", action.BindingPaths), action.Name);
                        break;
                    case InputActionControls controls:
                        // Also written again at each keyframe: only a different binding is a change.
                        if (lastControls.TryGetValue(controls.Action, out var last) && !last.Equals(controls))
                            ListOf(_controlsChanges, controls.Action).Add(time);
                        lastControls[controls.Action] = controls;
                        ListOf(_controls, controls.Action).Add((time, controls));
                        break;
                    case XRSettingsUpdate settings:
                        if (lastSettings != null && (settings.TrackingOriginMode != lastSettings.TrackingOriginMode ||
                                                     settings.TrackingOriginUpdates !=
                                                     lastSettings.TrackingOriginUpdates))
                            _originChanges.Add(time);
                        lastSettings = settings;
                        break;
                    case SessionStateUpdate state:
                        _sessionStates.Add((time, state));
                        break;
                    case TransformUpdate { ParentTransform: { } parent } transform:
                        ListOf(_parents, gameObjectOf(transform.Component)).Add((time, gameObjectOf(parent)));
                        break;
                    case TrackedPoseDriverCreate create:
                        Update(create.Component, RigKind.PoseDriver, time, gameObjectOf, c => c.Alive = true);
                        break;
                    case TrackedPoseDriverDestroy destroy:
                        Update(destroy.Component, RigKind.PoseDriver, time, gameObjectOf, c => c.Alive = false);
                        break;
                    case TrackedPoseDriverUpdate update:
                        Update(update.Component, RigKind.PoseDriver, time, gameObjectOf, c =>
                        {
                            if (update.HasEnabled) c.Enabled = update.Enabled;
                            if (update.HasTrackingType) c.TrackingType = update.TrackingType;
                            if (update.PositionInput != null) c.PositionPaths = update.PositionInput.Paths;
                            if (update.RotationInput != null) c.RotationPaths = update.RotationInput.Paths;
                        });
                        break;
                    case LegacyTrackedPoseDriverCreate create:
                        Update(create.Component, RigKind.LegacyPoseDriver, time, gameObjectOf, c => c.Alive = true);
                        break;
                    case LegacyTrackedPoseDriverDestroy destroy:
                        Update(destroy.Component, RigKind.LegacyPoseDriver, time, gameObjectOf, c => c.Alive = false);
                        break;
                    case LegacyTrackedPoseDriverUpdate update:
                        Update(update.Component, RigKind.LegacyPoseDriver, time, gameObjectOf, c =>
                        {
                            if (update.HasEnabled) c.Enabled = update.Enabled;
                            if (update.HasUseRelativeTransform) c.RelativeTransform = update.UseRelativeTransform;
                        });
                        break;
                    case XROriginCreate create:
                        Update(create.Component, RigKind.Origin, time, gameObjectOf, c => c.Alive = true);
                        break;
                    case XROriginDestroy destroy:
                        Update(destroy.Component, RigKind.Origin, time, gameObjectOf, c => c.Alive = false);
                        break;
                    case XROriginUpdate update:
                        Update(update.Component, RigKind.Origin, time, gameObjectOf, c =>
                        {
                            if (update.HasEnabled) c.Enabled = update.Enabled;
                            if (update.Camera != null) c.Camera = gameObjectOf(update.Camera);
                            if (update.CameraFloorOffsetObject != null)
                                c.CameraOffset = guidOf(update.CameraFloorOffsetObject);
                        });
                        break;
                }
            }
        }

        /// <summary>The resolver of the record's gaze samples, built once per record.</summary>
        public static EyeGazeSourceResolver For(Record record)
        {
            return Cache.GetValue(record, r => new EyeGazeSourceResolver(
                r.OtherSamples.Concat(r.ObjectSamples)
                    .Concat(r.InputActions.GroupBy(s => s.Payload.Name).Select(action => action.First())),
                r.Frames.Select(f => f.Timestamp).ToList(),
                c => c == null || c.Id == 0 ? Guid.Empty : r.Ids.GetGuid(r.Ids.GetGameObject(c)),
                g => g == null || g.Id == 0 ? Guid.Empty : r.Ids.GetGuid(g)));
        }

        /// <summary>
        /// How the gaze of these actions is read over the whole record, before any choice of the user: in the tracking
        /// space of the camera's rig when both are OpenXR eye gaze, the head pose when both fall back to the headset,
        /// else in a frame the record doesn't tell. Judged from the eye tracker when each is ever bound to one, else
        /// from the controls it is first bound to, and the rig from then and the first frame on.
        /// </summary>
        /// <param name="camera">The XR camera's GameObject.</param>
        public GazeReading Read(string positionAction, string rotationAction, Guid camera)
        {
            var position = Read(positionAction, camera);
            var rotation = Read(rotationAction, camera);
            if (position.State == rotation.State || position.State == GazeReadingState.FrameNeeded)
                return position;
            return rotation.State == GazeReadingState.FrameNeeded
                ? rotation
                : Needed("the gaze position and rotation come from different devices");
        }

        private GazeReading Read(string action, Guid camera)
        {
            if (!_controls.TryGetValue(action, out var history))
                return Needed("the record doesn't say where the gaze comes from");

            // The controls bound to the eye tracker whenever the action ever is, as last written at their time: XRI's
            // composite falls back to the headset until the eye tracker is present, e.g. while the XR runtime starts.
            // Else the controls first bound.
            var first = history.FindIndex(entry =>
                InputBindings.SourceControls(Latest(history, entry.Time), out var fellBack).Count > 0 && !fellBack);
            if (first < 0)
                first = history.FindIndex(entry => InputBindings.SourceControls(entry.Controls, out _).Count > 0);
            if (first < 0)
                return Needed("the action has no bound control");

            var bound = history[first].Time;
            var source = InputBindings.SourceControls(Latest(history, bound), out var fallback);
            if (source.Count == 0)
                return Needed("the action has no bound control");

            // The kind of source first (eye tracker, or headset in its place), then the rig they share: the head pose
            // reaches the world through the same anchor as the gaze.
            foreach (var control in source)
            {
                // Looked up over the whole record: the controls can be bound a few ms before the device is recorded.
                if (!_devices.TryGetValue(control.Device, out var device))
                    return Needed("its device wasn't recorded");

                if (fallback)
                {
                    if (!InputBindings.IsBasedOn(device, "XRHMD"))
                        return Needed("it falls back to a device other than the headset");
                    continue;
                }

                if (!device.Native)
                    return Needed("its device is created by a script, not the XR runtime");
                if (!InputBindings.IsBasedOn(device, "EyeGaze"))
                    return Needed($"its device is not an eye tracker ({device.Layout})");
                if (control.Space != ControlSpace.Tracking)
                    return Needed("its control isn't in XR tracking space");
            }

            // The rig as replayed, from the first frame on.
            var time = Math.Max(bound, _frameTimes.Count > 0 ? _frameTimes[0] : 0);
            return CheckRig(camera, time) is { } reason ? Needed(reason)
                : fallback ? new GazeReading(GazeReadingState.HeadPoseNeeded, "no eye tracker: the gaze is the head pose")
                : new GazeReading(GazeReadingState.FrameRecorded, "OpenXR eye gaze in the rig's tracking space");
        }

        private static GazeReading Needed(string reason) => new(GazeReadingState.FrameNeeded, reason);

        /// <summary>
        /// Why the value of <paramref name="action"/> performed at <paramref name="time"/> is left out, its frame
        /// holding all the same (see <see cref="Read(string, string, Guid)"/>), or null when it is usable: the headset
        /// not worn or the application not focused in it (e.g. behind a system menu), no control bound then, the eye
        /// tracker not tracked or not bound, or the tracking origin or the bound controls changed in its frame or the
        /// one before.
        /// </summary>
        /// <param name="headPose">Whether the gaze read is the head pose, not an eye tracker's.</param>
        /// <returns>The reason in a few words, for summaries, e.g. "not tracked", then for the user.</returns>
        public (string ShortReason, string Reason)? LeftOut(string action, ulong time, bool headPose)
        {
            if (!_controls.TryGetValue(action, out var history))
                return null;

            // Records without the session state have none of these.
            var session = Latest(_sessionStates, time);
            if (session is { HasUserPresent: true, UserPresent: false })
                return ("headset off", "the headset was not worn");
            if (session is { HasXrFocused: true, XrFocused: false })
                return ("unfocused", "the application was not focused in the headset (e.g. a system menu)");

            var controls = Latest(history, time);
            if (controls == null)
                return ("controls not recorded", "its bound controls weren't recorded");

            var source = InputBindings.SourceControls(controls, out var fallback);
            if (source.Count == 0)
                return ("no control bound", "the action has no bound control");

            if (!headPose)
            {
                if (fallback)
                    return ("eye tracker not bound", "eye tracker not bound (head fallback)");
                foreach (var control in source)
                {
                    var tracking = _trackingStates.TryGetValue(control.Device, out var states)
                        ? Latest(states, time)
                        : null;
                    if (tracking is not { Position: true, Rotation: true })
                        return ("not tracked", "the eye tracker lost tracking");
                }
            }

            if (ChangesNear(_originChanges, time))
                return ("recenter", "the tracking origin was reset (recenter)");
            if (_controlsChanges.TryGetValue(action, out var changes) && ChangesNear(changes, time))
                return ("controls changed", "its bound controls changed");
            return null;
        }

        // Why the camera's rig is not a standard one, whose camera is posed by the HMD in the tracking space of its
        // parent; null when it is.
        private string CheckRig(Guid camera, ulong time)
        {
            var components = _rig.Values.Select(history => Latest(history, time))
                .Where(c => c is { Alive: true }).ToList();

            if (!components.Any(c => c.Kind == RigKind.PoseDriver && c.GameObject == camera && c.Enabled &&
                                     c.TrackingType == TrackingType.RotationAndPosition &&
                                     ReadsHmd(HmdPositionPath, c.PositionPaths, time) &&
                                     ReadsHmd(HmdRotationPath, c.RotationPaths, time)))
                return "the camera is not posed by a tracked pose driver reading the headset's position and rotation";

            if (components.Any(c => c.Kind == RigKind.LegacyPoseDriver && c.GameObject == camera && c.Enabled &&
                                    c.RelativeTransform))
                return "the camera's legacy tracked pose driver applies a relative transform";

            var parent = _parents.TryGetValue(camera, out var parents) ? Latest(parents, time) : Guid.Empty;
            if (components.Any(c => c.Kind == RigKind.Origin && c.Camera == camera && c.CameraOffset != Guid.Empty &&
                                    c.CameraOffset != parent))
                return "the camera is not directly under the XR origin's camera offset";

            return null;
        }

        // Whether a tracked pose driver's bindings read this control of the headset, by the controls they are bound to
        // when an action of the record has them.
        private bool ReadsHmd(string path, IReadOnlyList<string> bindings, ulong time)
        {
            if (bindings == null)
                return false;
            var controls = _actionsByBindings.TryGetValue(string.Join("\n", bindings), out var action) &&
                           _controls.TryGetValue(action, out var history)
                ? Latest(history, time)
                : null;
            return InputBindings.Reads(path, bindings, controls, _devices);
        }

        // Whether a change happened in the frame of the sample at this time, or the one before.
        private bool ChangesNear(List<ulong> changes, ulong time)
        {
            var frame = FrameOf(time);
            var from = frame >= 2 ? _frameTimes[frame - 2] : (ulong?)null;
            var to = frame < _frameTimes.Count ? _frameTimes[frame] : ulong.MaxValue;
            return changes.Any(change => (from == null || change > from) && change <= to);
        }

        // The frame holding what happened at this time: the first one ending at or after it.
        private int FrameOf(ulong time)
        {
            int low = 0, high = _frameTimes.Count;
            while (low < high)
            {
                var mid = (low + high) / 2;
                if (_frameTimes[mid] < time) low = mid + 1;
                else high = mid;
            }

            return low;
        }

        private void Update(ComponentIdentifier component, RigKind kind, ulong time,
            Func<ComponentIdentifier, Guid> gameObjectOf, Action<RigComponent> apply)
        {
            var history = ListOf(_rig, component.Id);
            var state = history.Count > 0
                ? history[^1].State.Copy()
                : new RigComponent { Kind = kind, GameObject = gameObjectOf(component), Alive = true, Enabled = true };
            apply(state);
            history.Add((time, state));
        }

        private static List<TV> ListOf<TK, TV>(Dictionary<TK, List<TV>> dictionary, TK key)
        {
            if (!dictionary.TryGetValue(key, out var list))
                dictionary[key] = list = new List<TV>();
            return list;
        }

        // The latest value at or before the time, or the default one.
        private static T Latest<T>(List<(ulong Time, T Value)> history, ulong time)
        {
            int low = 0, high = history.Count;
            while (low < high)
            {
                var mid = (low + high) / 2;
                if (history[mid].Time <= time) low = mid + 1;
                else high = mid;
            }

            return low > 0 ? history[low - 1].Value : default;
        }
    }
}
