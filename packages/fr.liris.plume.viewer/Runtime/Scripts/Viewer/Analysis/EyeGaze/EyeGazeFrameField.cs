using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The frame of the eye gaze of an analysis: told by the record when it guarantees it, else chosen by the user,
    /// nothing being chosen beforehand. Generating waits for that choice, or, without an eye tracker, for the head pose
    /// to be accepted as the gaze.
    /// </summary>
    public class EyeGazeFrameField : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<EyeGazeFrameField>
        {
        }

        /// <summary>The names of the frames, by <see cref="EyeGazeCoordinateSystem"/>, with what they are relative to.
        /// </summary>
        public static readonly string[] FrameNames =
        {
            "XR tracking space (relative to the XR rig)", "World space", "Head space (relative to the camera)"
        };

        // Shown once chosen, the panels being narrow; the list keeps the explanations.
        private static readonly string[] ShortFrameNames = { "XR tracking space", "World space", "Head space" };

        private static string ShortFrameName(string name) =>
            Array.IndexOf(FrameNames, name) is var index and >= 0 ? ShortFrameNames[index] : "";

        private static readonly Color WarningColor = new(1f, 0.76f, 0.3f);

        private readonly Label _info = new();
        private readonly DropdownField _frame = new("Gaze frame:", FrameNames.ToList(), -1, ShortFrameName);
        private readonly Toggle _useHeadPose = new("Use head pose as gaze:");
        private State _state;
        private string _shownInputs;

        private enum State
        {
            NoGaze,
            Recorded,
            HeadPose,
            Choice
        }

        public EyeGazeFrameField()
        {
            _info.style.whiteSpace = WhiteSpace.Normal;
            _frame.tooltip = string.Join("\n", FrameNames);
            Add(_info);
            Add(_frame);
            Add(_useHeadPose);
            _frame.RegisterValueChangedCallback(_ => changed?.Invoke());
            _useHeadPose.RegisterValueChangedCallback(_ => changed?.Invoke());
            Show(null);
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

        /// <summary>The frame the user chose, null when the record tells it.</summary>
        public EyeGazeCoordinateSystem? ChosenFrame =>
            _state == State.Choice && _frame.index >= 0 ? (EyeGazeCoordinateSystem)_frame.index : null;

        /// <summary>Whether the user accepts the head pose as the gaze, there being no eye tracker.</summary>
        public bool UseHeadPose => _state == State.HeadPose && _useHeadPose.value;

        public bool ReadyToGenerate => _state switch
        {
            State.Choice => _frame.index >= 0,
            State.HeadPose => _useHeadPose.value,
            _ => true
        };

        /// <summary>Shows how the gaze of these bindings is read over the time range, once they change.</summary>
        public void Refresh(Record record, Guid camera, string positionAction, string rotationAction,
            ulong startTime, ulong endTime)
        {
            var inputs = $"{record?.GetHashCode()}|{camera}|{positionAction}|{rotationAction}|{startTime}|" +
                         $"{endTime}";
            if (inputs == _shownInputs)
                return;

            _shownInputs = inputs;
            Show(record == null
                ? null
                : EyeGazeSourceTally.Over(record, camera, positionAction, rotationAction, startTime,
                    endTime));
        }

        private void Show(EyeGazeSourceTally tally)
        {
            // Some gaze guaranteed: only it is used.
            _state = tally == null || tally.Total == 0 ? State.NoGaze
                : tally.Guaranteed > 0 ? State.Recorded
                : tally.HeadPose > 0 ? State.HeadPose
                : State.Choice;

            var exclusions = tally?.DescribeExclusions();
            _info.text = _state switch
            {
                State.Recorded => "Gaze frame: XR tracking space (OpenXR eye gaze, recorded)" +
                                  (exclusions == null ? "" : $". {exclusions}"),
                State.HeadPose => "No eye tracker: the gaze is the head pose. Generate with it only if that suits " +
                                  "the analysis.",
                State.Choice => tally.NoMetadata > 0
                    ? "The record does not tell the gaze's frame: choose it."
                    : $"The gaze's frame is not guaranteed ({tally.MainReason}): choose it.",
                _ => ""
            };
            _info.style.color = _state == State.Recorded && exclusions == null
                ? new StyleColor(StyleKeyword.Null)
                : WarningColor;

            _info.style.display = _state == State.NoGaze ? DisplayStyle.None : DisplayStyle.Flex;
            _frame.style.display = _state == State.Choice ? DisplayStyle.Flex : DisplayStyle.None;
            _useHeadPose.style.display = _state == State.HeadPose ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
