using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A result's name atop its card, followed by its short id, dimmed. Double-click or F2 edits it in place: Enter or
    /// leaving the field commits, Escape reverts.
    /// </summary>
    public sealed class ResultNameField : VisualElement
    {
        private readonly Label _name;
        private readonly TextField _edit = new();
        private readonly Action<string> _renamed;
        private bool _editing;

        /// <param name="renamed">Called with the name typed, once it changed; empty to restore the default name.
        /// </param>
        public ResultNameField(string name, string shortId, Action<string> renamed)
        {
            _renamed = renamed;
            AddToClassList("result-name");

            _name = new Label(name) { focusable = true, tooltip = $"{name}\nDouble-click or F2 to rename" };
            _name.AddToClassList("result-name__text");
            _name.RegisterCallback<PointerDownEvent>(evt =>
            {
                // Once the click is handled: it then focuses what it is over, the name now hidden being skipped for an
                // ancestor, which would end the edit at once.
                if (evt.clickCount == 2)
                    schedule.Execute(BeginEdit);
            });
            _name.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.F2)
                    BeginEdit();
            });

            _edit.AddToClassList("result-name__edit");
            _edit.style.display = DisplayStyle.None;
            _edit.RegisterCallback<KeyDownEvent>(OnEditKeyDown, TrickleDown.TrickleDown);
            _edit.RegisterCallback<FocusOutEvent>(evt =>
            {
                // Not into the field's own text input.
                if (evt.relatedTarget is not VisualElement to || !_edit.Contains(to))
                    EndEdit(true, false);
            });

            var id = new Label(shortId);
            id.AddToClassList("result-name__id");

            Add(_name);
            Add(_edit);
            Add(id);
        }

        private void BeginEdit()
        {
            _editing = true;
            _edit.SetValueWithoutNotify(_name.text);
            _name.style.display = DisplayStyle.None;
            _edit.style.display = DisplayStyle.Flex;
            _edit.Focus();
            _edit.SelectAll();
        }

        private void OnEditKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                EndEdit(true, true);
            else if (evt.keyCode == KeyCode.Escape)
                EndEdit(false, true);
            else
                return;

            evt.StopPropagation();
        }

        // Back on the name from the keyboard, rather than where the user clicked.
        private void EndEdit(bool commit, bool focusName)
        {
            if (!_editing)
                return;

            _editing = false;
            _edit.style.display = DisplayStyle.None;
            _name.style.display = DisplayStyle.Flex;
            if (focusName)
                _name.Focus();
            if (commit && _edit.value != _name.text)
                _renamed(_edit.value);
        }
    }
}
