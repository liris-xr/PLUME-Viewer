using System;
using PLUME.UI.Element;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// The input of a picker field of record data, like an object field: the value, a button clearing it and the
    /// target opening the picker window, as does a click on the box.
    /// </summary>
    public sealed class PickerBox : VisualElement
    {
        private readonly Label _text;
        private readonly Button _clearButton;
        private readonly bool _clearable;

        /// <param name="clear">Clears the value, or null for a value that can't be cleared.</param>
        public PickerBox(Action browse, Action clear)
        {
            _clearable = clear != null;
            AddToClassList("picker-field__box");
            RegisterCallback<ClickEvent>(_ => browse());

            _text = new Label { pickingMode = PickingMode.Ignore }.AsWritten();
            Add(_text);

            _clearButton = new Button(clear) { text = "×", tooltip = "Clear" };
            _clearButton.AddToClassList("picker-field__remove");
            // Not a click on the box, which would open the window.
            _clearButton.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            Add(_clearButton);

            var browseButton = new VisualElement { pickingMode = PickingMode.Ignore };
            browseButton.AddToClassList("picker-field__browse");
            Add(browseButton);
        }

        /// <param name="isEmpty">Whether the text stands for no value, e.g. "None", shown dimmed and not cleared.
        /// </param>
        public void Show(string text, bool isEmpty, string details = null)
        {
            _text.text = text;
            _text.EnableInClassList("picker-field__empty", isEmpty);
            _text.EnableInClassList("picker-field__value", !isEmpty);
            _clearButton.style.display = isEmpty || !_clearable ? DisplayStyle.None : DisplayStyle.Flex;
            tooltip = details ?? text;
        }
    }
}
