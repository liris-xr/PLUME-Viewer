using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using PLUME.Viewer.Pickers;
using InputDevice = PLUME.Sample.Unity.InputDevice;

namespace PLUME.Viewer
{
    internal enum EyeGazeSourceVerdict
    {
        /// <summary>An OpenXR eye gaze pose, in the XR tracking space of the camera's rig.</summary>
        Guaranteed,

        /// <summary>The head pose, read in place of the gaze when there is no eye tracker.</summary>
        HeadPose,

        /// <summary>Not known to be in the tracking space of the camera's rig, see the reason.</summary>
        NotGuaranteed,

        /// <summary>A record without the metadata telling where the gaze comes from (older recorders).</summary>
        NoMetadata
    }

    internal readonly struct EyeGazeSource
    {
        public readonly EyeGazeSourceVerdict Verdict;

        /// <summary>Why the source is not guaranteed, for the user; null otherwise.</summary>
        public readonly string Reason;

        /// <summary>The reason in a few words, for summaries, e.g. "not tracked"; null when there is none.</summary>
        public readonly string ShortReason;

        public EyeGazeSource(EyeGazeSourceVerdict verdict, string reason = null, string shortReason = null)
        {
            Verdict = verdict;
            Reason = reason;
            ShortReason = shortReason;
        }

        public static EyeGazeSource NotGuaranteed(string shortReason, string reason) =>
            new(EyeGazeSourceVerdict.NotGuaranteed, reason, shortReason);

        /// <summary>The source of a gaze whose position and rotation come from these sources.</summary>
        public static EyeGazeSource Combine(EyeGazeSource position, EyeGazeSource rotation)
        {
            if (position.Verdict == rotation.Verdict)
                return position;
            if (position.Verdict == EyeGazeSourceVerdict.NoMetadata || rotation.Verdict == EyeGazeSourceVerdict.NoMetadata)
                return new EyeGazeSource(EyeGazeSourceVerdict.NoMetadata);
            if (position.Verdict == EyeGazeSourceVerdict.NotGuaranteed)
                return position;
            return rotation.Verdict == EyeGazeSourceVerdict.NotGuaranteed
                ? rotation
                : NotGuaranteed("mixed devices", "the gaze position and rotation come from different devices");
        }
    }

    /// <summary>
    /// Tells from the metadata the recorder writes whether a gaze sample is an OpenXR eye gaze pose in the XR tracking
    /// space of the camera's rig, whose anchor is the camera's parent. Unity's OpenXR plugin locates the gaze and the
    /// HMD against the same base space at the same time, in every tracking origin mode, so the mode does not matter
    /// (e.g. "Floor" maps to the STAGE space at session start, but to LOCAL_FLOOR on an explicit switch). Right after
    /// a switch of that base (a mode change or a recenter), one frame's gaze is still located in the old one: the
    /// samples of the frame of a change, and of the next, are not guaranteed.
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

        /// <summary>Where the value of <paramref name="action"/> performed at <paramref name="time"/> comes from.</summary>
        /// <param name="camera">The XR camera's GameObject.</param>
        public EyeGazeSource Resolve(string action, ulong time, Guid camera)
        {
            if (!_controls.TryGetValue(action, out var controlsHistory))
                return new EyeGazeSource(EyeGazeSourceVerdict.NoMetadata);

            var controls = Latest(controlsHistory, time);
            if (controls == null)
                return EyeGazeSource.NotGuaranteed("controls not recorded", "its bound controls weren't recorded");

            var source = RecordInputActions.SourceControls(controls, out var fallback);
            if (source.Count == 0)
                return EyeGazeSource.NotGuaranteed("no control bound", "the action has no bound control");

            // The kind of source first (eye tracker, or headset in its place), then the conditions they share: the head
            // pose reaches the world through the same anchor as the gaze.
            foreach (var control in source)
            {
                // Looked up over the whole record: the controls can be bound a few ms before the device is recorded.
                if (!_devices.TryGetValue(control.Device, out var device))
                    return EyeGazeSource.NotGuaranteed("device not recorded", "its device wasn't recorded");

                if (fallback)
                {
                    if (!RecordInputActions.IsBasedOn(device, "XRHMD"))
                        return EyeGazeSource.NotGuaranteed("not the headset",
                            "it falls back to a device other than the headset");
                    continue;
                }

                if (!device.Native)
                    return EyeGazeSource.NotGuaranteed("script device",
                        "its device is created by a script, not the XR runtime");
                if (!RecordInputActions.IsBasedOn(device, "EyeGaze"))
                    return EyeGazeSource.NotGuaranteed("not an eye tracker",
                        $"its device is not an eye tracker ({device.Layout})");
                if (control.Space != ControlSpace.Tracking)
                    return EyeGazeSource.NotGuaranteed("not tracking space",
                        "its control isn't in XR tracking space");

                var tracking = _trackingStates.TryGetValue(device.Id, out var states) ? Latest(states, time) : null;
                if (tracking is not { Position: true, Rotation: true })
                    return EyeGazeSource.NotGuaranteed("not tracked", "the eye tracker lost tracking");
            }

            if (ChangesNear(_originChanges, time))
                return EyeGazeSource.NotGuaranteed("recenter", "the tracking origin was reset (recenter)");
            if (_controlsChanges.TryGetValue(action, out var changes) && ChangesNear(changes, time))
                return EyeGazeSource.NotGuaranteed("controls changed", "its bound controls changed");

            return CheckRig(camera, time) is { } reason ? EyeGazeSource.NotGuaranteed("non-standard rig", reason)
                : fallback ? new EyeGazeSource(EyeGazeSourceVerdict.HeadPose)
                : new EyeGazeSource(EyeGazeSourceVerdict.Guaranteed);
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
            return RecordInputActions.Reads(path, bindings, controls, _devices);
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
