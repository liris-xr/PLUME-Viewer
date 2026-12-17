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
    /// rotation, suggested from the record, then the frame of the gaze, told by the record when it guarantees it, else
    /// chosen by the user, nothing being chosen beforehand. Generating waits for that choice, or, without an eye
    /// tracker, for the head pose to be accepted as the gaze. One source per record: editing it in one panel edits it
    /// in every panel (see <see cref="EyeGazeSourceSettings"/>).
    /// </summary>
    internal class GazeSourceField : VisualElement
    {
        /// <summary>What the gaze poses are relative to, by <see cref="EyeGazeCoordinateSystem"/>.
        /// </summary>
        public static readonly string[] FrameNames = { "XR rig", "World", "Head" };

        private static readonly string[] FrameHints =
        {
            "XR rig: poses in the XR tracking space, e.g. OpenXR eye gaze.",
            "World: poses already in world coordinates.",
            "Head: poses relative to the camera, e.g. SRanipal GetGazeRay."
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
        private readonly EyeGazeExclusionsBox _exclusions = new();
        private Record _boundRecord;
        private string _shownSource;
        private string _shownInputs;

        /// <param name="label">Its title, e.g. "Gaze".</param>
        public GazeSourceField(string label)
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/picker"));

            var header = new VisualElement();
            header.AddToClassList("module-section__header");
            var title = new Label(label);
            title.AddToClassList("module-section__title");
            var hint = new Label("Shared with every gaze panel");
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
            Add(_exclusions);
            _frame.RegisterValueChangedCallback(_ =>
            {
                Gaze = Gaze?.WithChoice(FrameChoice, _useHeadPose.value);
                ShowState();
                changed?.Invoke();
            });
            _useHeadPose.RegisterValueChangedCallback(_ =>
            {
                Gaze = Gaze?.WithChoice(FrameChoice, _useHeadPose.value);
                changed?.Invoke();
            });
            ShowState();
        }

        /// <summary>Index of the frame chosen in the list, whether or not the list shows, -1 for none.</summary>
        public int ChoiceIndex
        {
            get => _frame.index;
            set => _frame.index = value;
        }

        /// <summary>Whether "use head pose as gaze" is checked, whether or not it shows.</summary>
        public bool HeadPoseAccepted
        {
            get => _useHeadPose.value;
            set => _useHeadPose.value = value;
        }

        /// <summary>The time range whose gaze left out it tells, e.g. the one analysed; the whole record by default.
        /// </summary>
        public Func<Record, TimeRange> RangeOf { get; set; } = record => record.FullRange;

        /// <summary>The fields of the gaze's foveal angle and spread in its panel, shared as the source; null for
        /// none.</summary>
        public (FloatField FovealAngle, FloatField Spread) Footprint { get; set; }

        /// <summary>Raised when the user changes <see cref="ChoiceIndex"/> or <see cref="HeadPoseAccepted"/>.
        /// </summary>
        public event Action changed;

        /// <summary>The gaze of the source last refreshed, read with the user's choice; null without a record.
        /// </summary>
        public GazeSource Gaze { get; private set; }

        private GazeReading Reading => Gaze?.Reading ?? default;

        private EyeGazeCoordinateSystem? FrameChoice =>
            _frame.index >= 0 ? (EyeGazeCoordinateSystem)_frame.index : null;

        /// <summary>The gaze of the record loaded, as the fields tell it, once bound to the record's shared source;
        /// the one shown last while no record is loaded.</summary>
        public GazeSource Read()
        {
            var record = ReplayObjects.IsAvailable ? ReplayObjects.Record : null;
            if (record == null)
                return Gaze;

            if (record != _boundRecord)
            {
                _boundRecord = record;
                EyeGazeSourceSettings.For(record).Bind(_camera, _position, _rotation, this, Footprint.FovealAngle,
                    Footprint.Spread);
            }

            Refresh(record, GuidList.Parse(_camera.value).FirstOrDefault(), _position.ActionName, _rotation.ActionName);
            return Gaze;
        }

        /// <summary>Shows a gaze source set in the parameters, e.g. before a record is loaded.</summary>
        public void Show(GazeSource gaze)
        {
            if (gaze == null || gaze == Gaze)
                return;

            Gaze = gaze;
            _camera.SetValueWithoutNotify(GuidList.Format(new[] { gaze.Camera.Guid }));
            _position.SetValueWithoutNotify(gaze.PositionAction);
            _rotation.SetValueWithoutNotify(gaze.RotationAction);
        }

        /// <summary>
        /// Shows how the gaze of these bindings is read, once they change: whether the record tells its frame, decided
        /// over the whole record as in every panel, and the gaze the time range leaves out.
        /// </summary>
        public void Refresh(Record record, Guid camera, string positionAction, string rotationAction)
        {
            var timeRange = record == null ? default : RangeOf(record);
            var source = $"{record?.GetHashCode()}|{camera}|{positionAction}|{rotationAction}";
            var inputs = $"{source}|{timeRange.Start}|{timeRange.End}";
            if (inputs == _shownInputs)
                return;

            _shownInputs = inputs;
            // The whole record is judged again only when the source changes, not the time range.
            if (source != _shownSource)
            {
                _shownSource = source;
                Gaze = record == null
                    ? null
                    : new GazeSource(record, camera, positionAction, rotationAction, FrameChoice, _useHeadPose.value);
            }

            var reading = Reading;
            _warning.text = reading.State switch
            {
                GazeReadingState.HeadPoseNeeded or GazeReadingState.HeadPoseAccepted =>
                    "This record has no eye tracker. The only gaze is the head direction. Use it only if head " +
                    "direction suits your analysis.",
                GazeReadingState.FrameNeeded or GazeReadingState.FrameChosen =>
                    $"The gaze frame can't be confirmed: {reading.Reason}. Choose the frame its eye tracker reports.",
                _ => ""
            };
            _recordedFrame.text = $"{FrameNames[(int)reading.Frame]} · recorded";
            _recordedFrame.tooltip = reading.Reason;
            _exclusions.Show(reading.IsRead ? Gaze.Tally(timeRange) : null);
            ShowState();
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
