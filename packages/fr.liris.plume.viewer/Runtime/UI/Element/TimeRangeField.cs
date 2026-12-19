using System;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>
    /// A <see cref="TimeRange"/>: its start and end as two editable times, and a slider between its value's bounds,
    /// hidden for a value without bounds. Edits keep the value within its bounds, and its end after its start.
    /// </summary>
    public class TimeRangeField : VisualElement, INotifyValueChanged<TimeRange>
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<TimeRangeField>
        {
        }

        private static readonly StyleSheet StyleSheet;

        private readonly MinMaxSlider _slider;
        private readonly TimeFieldElement _startTimeField;
        private readonly TimeFieldElement _endTimeField;

        private TimeRange _value;

        static TimeRangeField()
        {
            StyleSheet = Resources.Load<StyleSheet>("UI/Styles/time_range");
        }

        public TimeRangeField()
        {
            styleSheets.Add(StyleSheet);

            var mainContainer = new VisualElement { name = "container" };
            var timeFields = new VisualElement { name = "time-fields" };

            _startTimeField = new TimeFieldElement { name = "time-fields__start" };
            _endTimeField = new TimeFieldElement { name = "time-fields__end" };
            var toLabel = new Label("to");
            toLabel.AddToClassList(".unity-base-field__label");

            timeFields.Add(_startTimeField);
            timeFields.Add(toLabel);
            timeFields.Add(_endTimeField);

            _slider = new MinMaxSlider("") { name = "time-slider" };

            mainContainer.Add(timeFields);
            mainContainer.Add(_slider);

            Add(mainContainer);

            _startTimeField.timeChanged += evt =>
                Edit(Math.Min(TimeRange.ToSeconds(evt.newValue), _value.End), _value.End);
            _endTimeField.timeChanged += evt =>
                Edit(_value.Start, Math.Max(TimeRange.ToSeconds(evt.newValue), _value.Start));
            _slider.RegisterValueChangedCallback(evt => Edit(evt.newValue.x, Math.Max(evt.newValue.x, evt.newValue.y)));
            SetValueWithoutNotify(_value);
        }

        public TimeRange value
        {
            get => _value;
            set
            {
                if (value.Equals(_value))
                    return;

                var previous = _value;
                SetValueWithoutNotify(value);
                using var evt = ChangeEvent<TimeRange>.GetPooled(previous, _value);
                evt.target = this;
                SendEvent(evt);
            }
        }

        public void SetValueWithoutNotify(TimeRange newValue)
        {
            _value = newValue;
            _slider.style.display = newValue.Bounds.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            if (newValue.Bounds is { } bounds)
            {
                // A limit past the other one is refused: the one moving away from the other is set first.
                if (bounds.Start > _slider.highLimit)
                {
                    _slider.highLimit = (float)bounds.End;
                    _slider.lowLimit = (float)bounds.Start;
                }
                else
                {
                    _slider.lowLimit = (float)bounds.Start;
                    _slider.highLimit = (float)bounds.End;
                }
            }

            _slider.SetValueWithoutNotify(new Vector2((float)newValue.Start, (float)newValue.End));
            _startTimeField.SetTimeWithoutNotify(newValue.StartNanoseconds);
            _endTimeField.SetTimeWithoutNotify(newValue.EndNanoseconds);
        }

        // A range edited, kept within the value's bounds, then shown over what was typed.
        private void Edit(double start, double end)
        {
            var edited = new TimeRange(start, end);
            value = _value.Bounds is { } bounds ? edited.ClampedTo(bounds) : edited;
            SetValueWithoutNotify(_value);
        }
    }
}
