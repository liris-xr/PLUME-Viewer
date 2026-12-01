using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    public static class PopupFieldExtensions
    {
        // Around a menu item's text: the item's padding and checkmark (.unity-base-dropdown__item in dark_theme.uss),
        // the label's padding, and the menu's two borders on each side. Narrower, the menu scrolls sideways.
        private const float MenuItemChrome = 18 + 18 + 3 + 4;

        /// <summary>
        /// Widens a popup field's input to its widest choice. Unity sizes the opened menu to the input, so a narrower
        /// input cuts the choices, and the selected one.
        /// </summary>
        public static void FitInputToChoices(this VisualElement field, IReadOnlyCollection<string> choices)
        {
            var input = field.Q(className: BaseField<string>.inputUssClassName);
            var text = input.Q<TextElement>();

            // The padding, border and arrow around the text are only known once laid out.
            if (!(input.layout.width > 0))
            {
                void OnLaidOut(GeometryChangedEvent _)
                {
                    input.UnregisterCallback<GeometryChangedEvent>(OnLaidOut);
                    field.FitInputToChoices(choices);
                }

                input.RegisterCallback<GeometryChangedEvent>(OnLaidOut);
                return;
            }

            var widest = choices.Max(choice => text.MeasureTextSize(choice, 0, VisualElement.MeasureMode.Undefined, 0,
                VisualElement.MeasureMode.Undefined).x);
            var inputChrome = input.layout.width - text.layout.width;
            input.style.minWidth = Mathf.Ceil(widest + Mathf.Max(inputChrome, MenuItemChrome));
        }

        public static void FitInputToChoices(this EnumField field)
        {
            // The names as the field displays them, e.g. "Top View" for TopView.
            var value = field.value;
            var choices = Enum.GetValues(value.GetType()).Cast<Enum>().Select(choice =>
            {
                field.SetValueWithoutNotify(choice);
                return field.text;
            }).ToList();
            field.SetValueWithoutNotify(value);
            field.FitInputToChoices(choices);
        }
    }
}
