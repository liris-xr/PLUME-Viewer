using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Popup editing a <see cref="ColumnFilter"/> under its column header: a text to search and, for columns of a few
    /// distinct values (e.g. scenes, component types), the values to keep. Changes apply as they are made.
    /// </summary>
    public sealed class ColumnFilterPopup : VisualElement
    {
        private readonly ColumnFilter _filter;
        private readonly Action _changed;
        private readonly IReadOnlyList<string> _choices;
        private readonly List<string> _shownChoices = new();
        private readonly ListView _choiceList;

        /// <param name="host">Element the popup is shown over, closing it when clicked elsewhere.</param>
        /// <param name="anchor">World bounds of the header the popup opens under.</param>
        /// <param name="choices">Distinct values offered, or null to only search a text.</param>
        public static void Show(VisualElement host, Rect anchor, string title, ColumnFilter filter,
            IReadOnlyList<string> choices, Action changed)
        {
            var popup = new ColumnFilterPopup(title, filter, choices, changed);
            var position = host.WorldToLocal(new Vector2(anchor.xMin, anchor.yMax));
            popup.style.left = position.x;
            popup.style.top = position.y;
            host.Add(popup);
            popup.Q<TextField>().Focus();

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

        private ColumnFilterPopup(string title, ColumnFilter filter, IReadOnlyList<string> choices, Action changed)
        {
            _filter = filter;
            _changed = changed;
            _choices = choices;
            AddToClassList("object-picker__filter-popup");

            var header = new VisualElement();
            header.AddToClassList("object-picker__filter-popup-header");
            header.Add(new Label($"Filter {title}"));
            header.Add(new Button(Clear) { text = "Clear" });
            Add(header);

            var search = new SearchFieldElement { Placeholder = "Contains…", value = filter.Text };
            search.RegisterValueChangedCallback(evt =>
            {
                _filter.Text = evt.newValue;
                RefreshChoices();
                _changed();
            });
            search.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is KeyCode.Escape or KeyCode.Return or KeyCode.KeypadEnter)
                {
                    RemoveFromHierarchy();
                    evt.StopPropagation();
                }
            });
            Add(search);

            if (choices == null)
                return;

            _choiceList = new ListView(_shownChoices, 18, MakeChoice, BindChoice) { selectionType = SelectionType.None };
            _choiceList.AddToClassList("object-picker__filter-popup-choices");
            Add(_choiceList);
            RefreshChoices();
        }

        private VisualElement MakeChoice()
        {
            var toggle = new Toggle();
            toggle.RegisterValueChangedCallback(evt =>
            {
                var value = (string)toggle.userData;

                if (evt.newValue)
                    _filter.Chosen.Add(value);
                else
                    _filter.Chosen.Remove(value);

                _changed();
            });
            return toggle;
        }

        private void BindChoice(VisualElement element, int index)
        {
            var toggle = (Toggle)element;
            toggle.userData = _shownChoices[index];
            toggle.text = _shownChoices[index].Length > 0 ? _shownChoices[index] : "(none)";
            toggle.SetValueWithoutNotify(_filter.Chosen.Contains(_shownChoices[index]));
        }

        private void RefreshChoices()
        {
            if (_choiceList == null)
                return;

            _shownChoices.Clear();
            _shownChoices.AddRange(_choices.Where(choice =>
                choice.IndexOf(_filter.Text, StringComparison.OrdinalIgnoreCase) >= 0 || _filter.Chosen.Contains(choice)));
            _choiceList.RefreshItems();
        }

        private void Clear()
        {
            _filter.Clear();
            this.Q<TextField>().SetValueWithoutNotify("");
            RefreshChoices();
            _changed();
        }
    }
}
