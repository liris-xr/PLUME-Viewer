using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>
    /// A time, typed to change it: [h:]mm:ss.fff, with as few parts as wanted (e.g. 1:05.2 or 29). A time that cannot
    /// be read stays for correcting, framed in red, until Escape or leaving the field puts back the previous one.
    /// </summary>
    public class TimeFieldElement : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<TimeFieldElement, UxmlTraits>
        {
        }

        private const string InvalidClassName = "time-field--invalid";

        private readonly TextField _timeTextField;
        private ulong _time;
        private bool _showHours = true;

        public EventCallback<ChangeEvent<ulong>> timeChanged;

        /// <summary>Hours are shown only for a record of an hour or more.</summary>
        public ulong Duration
        {
            set
            {
                _showHours = value >= 3_600_000_000_000;
                _formatted = false;
                SetTimeWithoutNotify(_time);
            }
        }

        public TimeFieldElement()
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/time_field"));

            _timeTextField = new TextField();
            _timeTextField.isDelayed = true;
            _timeTextField.RegisterValueChangedCallback(OnTimeValueChanged);
            _timeTextField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Escape)
                    return;

                Revert();
                _timeTextField.Blur();
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            // Left with a time that cannot be read: back to the time shown.
            _timeTextField.RegisterCallback<FocusOutEvent>(_ => schedule.Execute(() =>
            {
                if (!IsFocused() && ClassListContains(InvalidClassName))
                    Revert();
            }));
            Add(_timeTextField);
            AddToClassList("time-field");
        }

        public ulong GetTime()
        {
            return _time;
        }

        public void SetTimeWithoutNotify(ulong time)
        {
            // Set every frame: formatted again only once the millisecond shown changes.
            if (_formatted && time / 1_000_000 == _time / 1_000_000)
            {
                _time = time;
                return;
            }

            _timeTextField.SetValueWithoutNotify(Format(time, _showHours));
            _time = time;
            _formatted = true;
        }

        private bool _formatted;

        public bool IsFocused()
        {
            return focusController?.focusedElement == _timeTextField;
        }

        /// <summary>Focuses the field with its text selected, to type a time over it.</summary>
        public void FocusAndSelectAll()
        {
            _timeTextField.Focus();
            _timeTextField.SelectAll();
        }

        /// <summary>Writes a time as [h:]mm:ss.fff.</summary>
        public static string Format(ulong nanoseconds, bool showHours)
        {
            var time = TimeSpan.FromTicks((long)(nanoseconds / 100));
            return showHours
                ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}"
                : $"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
        }

        /// <summary>Reads [[h:]m:]s[.fff], e.g. 1:05.2 or 00:01:05.200, in nanoseconds.</summary>
        public static bool TryParse(string text, out ulong nanoseconds)
        {
            nanoseconds = 0;
            var parts = text.Trim().Split(':');

            if (parts.Length > 3 ||
                !double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                    out var seconds) || parts.Length > 1 && seconds >= 60)
                return false;

            var multiplier = 60L;

            for (var i = parts.Length - 2; i >= 0; i--, multiplier *= 60)
            {
                // Minutes after hours are below 60; the first part can be any number.
                if (!uint.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    i > 0 && value >= 60)
                    return false;

                seconds += value * multiplier;
            }

            nanoseconds = (ulong)Math.Round(seconds * 1_000_000_000);
            return true;
        }

        private void Revert()
        {
            RemoveFromClassList(InvalidClassName);
            SetTimeWithoutNotify(_time);
        }

        private void OnTimeValueChanged(ChangeEvent<string> evt)
        {
            if (!TryParse(evt.newValue, out var newTime))
            {
                AddToClassList(InvalidClassName);
                return;
            }

            RemoveFromClassList(InvalidClassName);
            var timeChangedEvt = ChangeEvent<ulong>.GetPooled(_time, newTime);
            timeChanged?.Invoke(timeChangedEvt);

            if (!timeChangedEvt.isDefaultPrevented)
                _time = newTime;

            SetTimeWithoutNotify(_time);
            _timeTextField.Blur();
        }
    }
}
