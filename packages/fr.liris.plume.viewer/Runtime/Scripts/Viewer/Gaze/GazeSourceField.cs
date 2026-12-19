using System;
using System.Linq;
using PLUME.Sample.Unity;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// The field of a <see cref="GazeSource"/> parameter: the XR camera and the input actions of the gaze position and
    /// rotation, suggested from the record, each panel reading its own, then the frame of the gaze, told by the record
    /// when it can, else chosen by the user, nothing being chosen beforehand. Generating waits for that choice, or,
    /// without an eye tracker, for the head pose to be accepted as the gaze. Then whether the objects on the camera
    /// catch the gaze, off by default. The choice is the source's: every panel
    /// reading the same source shows it (see <see cref="GazeChoices"/>).
    /// </summary>
    internal class GazeSourceField : VisualElement
    {
        /// <summary>What the gaze poses are relative to, by <see cref="EyeGazeCoordinateSystem"/>.
        /// </summary>
        public static readonly string[] FrameNames = { "Tracking space (XR rig)", "World", "Camera" };

        private static readonly string[] FrameHints =
        {
            "Tracking space (XR rig): poses in the XR tracking space, e.g. OpenXR eye gaze.",
            "World: poses already in world coordinates.",
            "Camera: poses relative to the camera, e.g. SRanipal GetGazeRay."
        };

        // The XR camera the viewer suggested by default, that of the record it was set up for: other records do not
        // have it, the hint falling back to the main camera.
        private const string DefaultXRCameraId = "33b60d91957b471caf8b05fbcfd37d5d";

        private const string Placeholder = "Choose…";

        private readonly ObjectPickerField _camera = new("XR camera:")
        {
            RequiredComponents = AnalysisParameter.RecordedTypeNames(typeof(Camera)),
            Hint = ObjectHints.FirstOf(ObjectHints.Guids(DefaultXRCameraId), ObjectHints.Tagged("MainCamera"))
        };

        private readonly InputActionField _position = new("Position action:")
        {
            ValueType = InputAction.ValueOneofCase.Vector3, Hint = InputActionHints.BoundTo("<EyeGaze>/pose/position")
        };

        private readonly InputActionField _rotation = new("Rotation action:")
        {
            ValueType = InputAction.ValueOneofCase.Quaternion,
            Hint = InputActionHints.BoundTo("<EyeGaze>/pose/rotation")
        };

        private readonly VisualElement _recorded = new();
        private readonly Label _recordedFrame = new();
        private readonly DropdownField _frame = new("Gaze relative to:", FrameNames.ToList(), -1,
            name => Array.IndexOf(FrameNames, name) >= 0 ? name : Placeholder);
        private readonly HelpBox _warning = new("", HelpBoxMessageType.Warning);
        private readonly Toggle _useHeadPose = new("Use head pose as gaze:");

        private readonly Toggle _cameraObjectsSeen = new("Objects on the camera catch the gaze:")
        {
            tooltip = "Off by default: the gaze sees through the objects attached to the XR camera, which move with " +
                      "the eye, e.g. a vignette, a fade quad or a head-locked HUD."
        };

        private readonly EyeGazeExclusionsBox _exclusions = new();
        // The source shown, the user's choice for it and the time range whose gaze left out is shown.
        private (Record Record, (Guid Camera, string Position, string Rotation) Source,
            (EyeGazeCoordinateSystem? Frame, bool HeadPoseAccepted, bool CameraObjectsSeen) Choice, TimeRange Range)
            _shown;

        /// <param name="label">Its title, e.g. "Gaze".</param>
        public GazeSourceField(string label)
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/picker"));

            var header = new VisualElement();
            header.AddToClassList("module-section__header");
            var title = new Label(label);
            title.AddToClassList("module-section__title");
            var hint = new Label("Shared with every panel reading this gaze");
            hint.AddToClassList("module-section__hint");
            header.Add(title);
            header.Add(hint);

            // Read-only, as a field the record fills in.
            _recorded.AddToClassList(BaseField<string>.ussClassName);
            var recordedLabel = new Label("Gaze relative to:");
            recordedLabel.AddToClassList(BaseField<string>.labelUssClassName);
            _recorded.Add(recordedLabel);
            _recorded.Add(_recordedFrame);

            _frame.tooltip = string.Join("\n", FrameHints);
            Add(header);
            Add(_camera);
            Add(_position);
            Add(_rotation);
            Add(_recorded);
            Add(_frame);
            Add(_warning);
            Add(_useHeadPose);
            Add(_cameraObjectsSeen);
            Add(_exclusions);
            _frame.RegisterValueChangedCallback(_ => Choose());
            _useHeadPose.RegisterValueChangedCallback(_ => Choose());
            _cameraObjectsSeen.RegisterValueChangedCallback(_ => Choose());
            ShowState();
        }

        /// <summary>How a gaze was read, for a result's card, e.g. "World, chosen by the user"; null when it wasn't.
        /// </summary>
        public static string Describe(GazeReading reading)
        {
            var frame = FrameNames[(int)reading.Frame];
            return reading.State switch
            {
                GazeReadingState.FrameRecorded => $"{frame}, recorded ({reading.Reason})",
                GazeReadingState.FrameChosen => $"{frame}, chosen by the user",
                GazeReadingState.HeadPoseAccepted => $"{frame}, head pose used as gaze",
                _ => null
            };
        }

        /// <summary>The time range whose gaze left out it tells, e.g. the one analysed; the whole record by default.
        /// </summary>
        public Func<Record, TimeRange> RangeOf { get; set; } = record => record.FullRange;

        /// <summary>The gaze of the source last refreshed, read with the user's choice; null without a record.
        /// </summary>
        public GazeSource Gaze { get; private set; }

        private GazeReading Reading => Gaze?.Reading ?? default;

        /// <summary>The gaze of the record loaded, as the fields tell it, read with the user's choice for it; the one
        /// shown last while no record is loaded.</summary>
        public GazeSource Read()
        {
            var record = ReplayObjects.IsAvailable ? ReplayObjects.Record : null;
            _read = (record, _camera.value, _position.value, _rotation.value, GazeChoices.Version);
            if (record == null)
                return Gaze;

            Refresh(record, GuidList.Parse(_camera.value).FirstOrDefault(), _position.ActionName, _rotation.ActionName);
            return Gaze;
        }

        // What Read was last given: _read is compared every frame, Read itself allocates.
        private (Record Record, string Camera, string Position, string Rotation, int Choices) _read;

        /// <summary>Whether <see cref="Read"/> could read another gaze since last called: its fields, the record or a
        /// choice changed. Not the time range, which Read is called again for with the other fields.</summary>
        public bool Changed => (ReplayObjects.IsAvailable ? ReplayObjects.Record : null, _camera.value, _position.value,
            _rotation.value, GazeChoices.Version) != _read;

        /// <summary>Shows a gaze source set in the parameters, e.g. before a record is loaded.</summary>
        public void Show(GazeSource gaze)
        {
            if (gaze == null || gaze == Gaze)
                return;

            Gaze = gaze;
            _camera.SetValueWithoutNotify(GuidList.Format(new[] { gaze.Camera.Guid }));
            _position.SetValueWithoutNotify(gaze.Source.Position);
            _rotation.SetValueWithoutNotify(gaze.Source.Rotation);
        }

        /// <summary>
        /// Shows how the gaze of these bindings is read, once they or the user's choice for them change, a choice made
        /// in another panel included: whether the record tells its frame, decided over the whole record, and the gaze
        /// the time range leaves out.
        /// </summary>
        public void Refresh(Record record, Guid camera, string positionAction, string rotationAction)
        {
            var source = (camera, positionAction, rotationAction);
            var choice = record == null ? default : GazeChoices.Of(record, source);
            var range = record == null ? default : RangeOf(record);
            var shown = (Record: record, Source: source, Choice: choice, Range: range);
            if (shown.Equals(_shown))
                return;

            if ((record, source, choice) != (_shown.Record, _shown.Source, _shown.Choice))
                Gaze = record == null
                    ? null
                    : new GazeSource(record, camera, positionAction, rotationAction, choice.Frame,
                        choice.HeadPoseAccepted, choice.CameraObjectsSeen);
            _shown = shown;
            _frame.SetValueWithoutNotify(choice.Frame is { } frame ? FrameNames[(int)frame] : null);
            _useHeadPose.SetValueWithoutNotify(choice.HeadPoseAccepted);
            _cameraObjectsSeen.SetValueWithoutNotify(choice.CameraObjectsSeen);

            var reading = Reading;
            _warning.text = reading.State switch
            {
                GazeReadingState.HeadPoseNeeded or GazeReadingState.HeadPoseAccepted =>
                    "This record has no eye tracker: the only gaze is the head direction. Tick \"Use head pose as " +
                    "gaze\" only if head direction suits your analysis.",
                GazeReadingState.FrameNeeded or GazeReadingState.FrameChosen =>
                    $"The gaze frame can't be confirmed: {reading.Reason}. Choose the frame its eye tracker reports.",
                _ => ""
            };
            _recordedFrame.text = $"{FrameNames[(int)reading.Frame]} · recorded";
            _recordedFrame.tooltip = reading.Reason;
            _exclusions.Show(reading.IsRead ? Gaze.Tally(range) : null);
            ShowState();
        }

        // The user chose how to read the source shown: for every panel reading it.
        private void Choose()
        {
            if (_shown.Record == null)
                return;

            GazeChoices.Set(_shown.Record, _shown.Source,
                (_frame.index >= 0 ? (EyeGazeCoordinateSystem?)_frame.index : null, _useHeadPose.value,
                    _cameraObjectsSeen.value));
            Refresh(_shown.Record, _shown.Source.Camera, _shown.Source.Position, _shown.Source.Rotation);
        }

        private void ShowState()
        {
            var state = Reading.State;
            var frameShown = state is GazeReadingState.FrameNeeded or GazeReadingState.FrameChosen;
            var headPose = state is GazeReadingState.HeadPoseNeeded or GazeReadingState.HeadPoseAccepted;
            _recorded.style.display = state == GazeReadingState.FrameRecorded ? DisplayStyle.Flex : DisplayStyle.None;
            _frame.style.display = frameShown ? DisplayStyle.Flex : DisplayStyle.None;
            _frame.EnableInClassList("dropdown--placeholder", state == GazeReadingState.FrameNeeded);
            // The choice made, the warning has done its part.
            _warning.style.display =
                state == GazeReadingState.FrameNeeded || headPose ? DisplayStyle.Flex : DisplayStyle.None;
            _useHeadPose.style.display = headPose ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
