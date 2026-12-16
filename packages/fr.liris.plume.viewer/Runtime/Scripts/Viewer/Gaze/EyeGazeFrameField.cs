using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Gaze
{
    /// <summary>
    /// The frame of the eye gaze of an analysis or a visualizer, as its <see cref="Gaze"/> decides it: told by the
    /// record when it guarantees it, else chosen by the user, nothing being chosen beforehand. Generating waits for
    /// that choice, or, without an eye tracker, for the head pose to be accepted as the gaze.
    /// </summary>
    public class EyeGazeFrameField : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<EyeGazeFrameField>
        {
        }

        /// <summary>What the gaze poses are relative to, by <see cref="EyeGazeCoordinateSystem"/>.
        /// </summary>
        public static readonly string[] FrameNames = { "XR rig", "World", "Head" };

        private static readonly string[] FrameHints =
        {
            "XR rig: poses in the XR tracking space, e.g. OpenXR eye gaze.",
            "World: poses already in world coordinates.",
            "Head: poses relative to the camera, e.g. SRanipal GetGazeRay."
        };

        private const string Placeholder = "Choose…";

        private readonly VisualElement _recorded = new();
        private readonly DropdownField _frame = new("Gaze relative to:", FrameNames.ToList(), -1,
            name => Array.IndexOf(FrameNames, name) >= 0 ? name : Placeholder);
        private readonly HelpBox _warning = new("", HelpBoxMessageType.Warning);
        private readonly Toggle _useHeadPose = new("Use head pose as gaze:");
        private readonly EyeGazeExclusionsBox _exclusions = new();
        private string _shownSource;
        private string _shownInputs;

        public EyeGazeFrameField()
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/picker"));

            // Read-only, as a field the record fills in.
            _recorded.AddToClassList(BaseField<string>.ussClassName);
            var recordedLabel = new Label("Gaze relative to:");
            recordedLabel.AddToClassList(BaseField<string>.labelUssClassName);
            _recorded.Add(recordedLabel);
            _recorded.Add(new Label("XR rig · recorded (OpenXR)")
                { tooltip = "OpenXR eye gaze is in the XR tracking space; the record guarantees its source." });

            _frame.tooltip = string.Join("\n", FrameHints);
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

        /// <summary>Raised when the user changes <see cref="ChoiceIndex"/> or <see cref="HeadPoseAccepted"/>.
        /// </summary>
        public event Action changed;

        /// <summary>The gaze of the bindings last refreshed, read with the user's choice; null without a record.
        /// </summary>
        public GazeOverTime Gaze { get; private set; }

        /// <summary>The frame the user chose, null when the record tells it.</summary>
        public EyeGazeCoordinateSystem? ChosenFrame => Gaze?.ChosenFrame;

        /// <summary>Whether the user accepts the head pose as the gaze, there being no eye tracker.</summary>
        public bool UseHeadPose => Gaze?.UseHeadPose ?? false;

        /// <summary>What to do before generating, for the user, or null when nothing.</summary>
        public string MissingInput => Gaze?.MissingChoice is { } choice ? $"{choice} to generate." : null;

        private EyeGazeFrameState State => Gaze?.FrameState ?? EyeGazeFrameState.NoGaze;

        private EyeGazeCoordinateSystem? FrameChoice =>
            _frame.index >= 0 ? (EyeGazeCoordinateSystem)_frame.index : null;

        /// <summary>
        /// Shows how the gaze of these bindings is read, once they change: whether the record tells its frame, decided
        /// over the whole record as in every panel, and the gaze the time range leaves out.
        /// </summary>
        public void Refresh(Record record, Guid camera, string positionAction, string rotationAction,
            ulong startTime, ulong endTime)
        {
            var source = $"{record?.GetHashCode()}|{camera}|{positionAction}|{rotationAction}";
            var inputs = $"{source}|{startTime}|{endTime}";
            if (inputs == _shownInputs)
                return;

            _shownInputs = inputs;
            // The whole record is judged again only when the source changes, not the time range.
            if (source != _shownSource)
            {
                _shownSource = source;
                Gaze = record == null
                    ? null
                    : new GazeOverTime(record, camera, positionAction, rotationAction, FrameChoice,
                        _useHeadPose.value);
            }

            var tally = Gaze?.RecordTally;
            _warning.text = State switch
            {
                EyeGazeFrameState.HeadPose => "This record has no eye tracker. The only gaze is the head direction. " +
                                              "Use it only if head direction suits your analysis.",
                EyeGazeFrameState.Choice => tally.NoMetadata > 0
                    ? "This record doesn't say which frame the gaze is in. Choose the frame its eye tracker reports."
                    : $"The gaze frame can't be confirmed: {tally.MainReason}. Choose the frame its eye tracker " +
                      "reports.",
                _ => ""
            };
            _exclusions.Show(State == EyeGazeFrameState.Recorded ? Gaze.Tally(startTime, endTime) : null);
            ShowState();
        }

        private void ShowState()
        {
            var unchosen = State == EyeGazeFrameState.Choice && _frame.index < 0;
            _recorded.style.display = State == EyeGazeFrameState.Recorded ? DisplayStyle.Flex : DisplayStyle.None;
            _frame.style.display = State == EyeGazeFrameState.Choice ? DisplayStyle.Flex : DisplayStyle.None;
            _frame.EnableInClassList("dropdown--placeholder", unchosen);
            // The choice made, the warning has done its part.
            _warning.style.display =
                unchosen || State == EyeGazeFrameState.HeadPose ? DisplayStyle.Flex : DisplayStyle.None;
            _useHeadPose.style.display = State == EyeGazeFrameState.HeadPose ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
