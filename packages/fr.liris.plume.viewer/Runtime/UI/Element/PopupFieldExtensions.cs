using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    public static class PopupFieldExtensions
    {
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
            input.style.minWidth = Mathf.Ceil(widest + input.layout.width - text.layout.width);
        }

        public static void FitInputToChoices(this EnumField field) =>
            field.FitInputToChoices(Enum.GetNames(field.value.GetType()));
    }
}
