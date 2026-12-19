using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Popup editing the filter of a list column, opened under its header: a text to search with, for columns of a few
    /// distinct values (e.g. scenes, component types), the values to keep; or a time span. Changes apply as they are
    /// made; a click elsewhere closes it.
    /// </summary>
    public sealed class ColumnFilterPopup : VisualElement
    {
        private readonly Action _clear;
        private readonly Action _changed;

        /// <param name="host">Element the popup is shown in, kept within it, and closing it when clicked elsewhere.
        /// </param>
        /// <param name="anchor">Header the popup opens under.</param>
        /// <param name="choices">Distinct values offered, or null to only search a text.</param>
        public static void ShowText(VisualElement host, VisualElement anchor, string title, ColumnFilter filter,
            IReadOnlyList<string> choices, Action changed)
        {
            var shownChoices = new List<string>();
            ListView choiceList = null;
            var search = new SearchFieldElement { Placeholder = "Contains…", value = filter.Text };

            void RefreshChoices()
            {
                if (choiceList == null)
                    return;

                shownChoices.Clear();
                shownChoices.AddRange(choices.Where(choice => filter.Chosen.Contains(choice) ||
                    choice.IndexOf(filter.Text, StringComparison.OrdinalIgnoreCase) >= 0));
                choiceList.RefreshItems();
            }

            var popup = new ColumnFilterPopup($"Filter {title}", changed, () =>
            {
                filter.Clear();
                search.SetValueWithoutNotify("");
                RefreshChoices();
            });

            search.RegisterValueChangedCallback(evt =>
            {
                filter.Text = evt.newValue;
                RefreshChoices();
                changed();
            });
            popup.Add(search);

            if (choices != null)
            {
                choiceList = new ListView(shownChoices, 18, () =>
                {
                    var toggle = new Toggle();
                    toggle.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.newValue)
                            filter.Chosen.Add((string)toggle.userData);
                        else
                            filter.Chosen.Remove((string)toggle.userData);

                        changed();
                    });
                    return toggle;
                }, (element, index) =>
                {
                    var toggle = (Toggle)element;
                    toggle.userData = shownChoices[index];
                    toggle.text = shownChoices[index].Length > 0 ? shownChoices[index] : "(none)";
                    toggle.Q<Label>(className: Toggle.textUssClassName).AsWritten();
                    toggle.SetValueWithoutNotify(filter.Chosen.Contains(shownChoices[index]));
                }) { selectionType = SelectionType.None };
                choiceList.AddToClassList("picker-window__filter-popup-choices");
                popup.Add(choiceList);
                RefreshChoices();
            }

            Open(host, anchor, popup);
            search.Focus();
        }

        /// <param name="duration">End of the record, in seconds, the span being chosen within it.</param>
        public static void ShowTimeSpan(VisualElement host, VisualElement anchor, TimeSpanFilter filter,
            double duration, Action changed)
        {
            var whole = new TimeRange(0, duration);
            var bounds = whole.ClampedTo(whole);
            var range = new TimeRangeField
                { value = new TimeRange(filter.Start ?? bounds.Start, filter.End ?? bounds.End).ClampedTo(bounds) };
            // A bound at the limit of the record leaves the span open on that side.
            range.RegisterValueChangedCallback(evt =>
            {
                filter.Start = evt.newValue.Start > bounds.Start ? evt.newValue.Start : null;
                filter.End = evt.newValue.End < bounds.End ? evt.newValue.End : null;
                changed();
            });

            var popup = new ColumnFilterPopup("Exists during", changed, () =>
            {
                filter.Clear();
                range.SetValueWithoutNotify(bounds);
            });
            popup.AddToClassList("picker-window__filter-popup--wide");
            popup.Add(range);
            Open(host, anchor, popup);
        }

        private ColumnFilterPopup(string heading, Action changed, Action clear)
        {
            _changed = changed;
            _clear = clear;
            AddToClassList("picker-window__filter-popup");

            var header = new VisualElement();
            header.AddToClassList("picker-window__filter-popup-header");
            header.Add(new Label(heading));
            header.Add(new Button(ClearFilter) { text = "Clear" });
            Add(header);

            RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is not (KeyCode.Escape or KeyCode.Return or KeyCode.KeypadEnter))
                    return;

                RemoveFromHierarchy();
                evt.StopPropagation();
            });
        }

        private static void Open(VisualElement host, VisualElement anchor, ColumnFilterPopup popup)
        {
            host.Add(popup);

            // Placed once laid out, the anchor's bounds and the popup's size being known only then. Kept inside the
            // host, e.g. under the last column.
            popup.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                var bounds = anchor.worldBound;
                var position = host.WorldToLocal(new Vector2(bounds.xMin, bounds.yMax));
                popup.style.left = Mathf.Max(0, Mathf.Min(position.x, host.layout.width - popup.layout.width));
                popup.style.top = position.y;
            });

            // A click elsewhere closes it, once.
            EventCallback<PointerDownEvent> closeOnClickOutside = null;
            closeOnClickOutside = evt =>
            {
                if (evt.target is VisualElement target && popup.Contains(target))
                    return;

                popup.RemoveFromHierarchy();
                host.UnregisterCallback(closeOnClickOutside, TrickleDown.TrickleDown);
            };
            host.RegisterCallback(closeOnClickOutside, TrickleDown.TrickleDown);
        }

        private void ClearFilter()
        {
            _clear();
            _changed();
        }
    }
}
