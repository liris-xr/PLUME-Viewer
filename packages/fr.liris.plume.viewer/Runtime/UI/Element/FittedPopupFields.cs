using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>An enum field as wide as its widest choice.</summary>
    public class FittedEnumField : EnumField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<FittedEnumField, UxmlTraits>
        {
        }

        public FittedEnumField()
        {
            RegisterCallback<AttachToPanelEvent>(_ => PopupFitting.FitInput(this, DisplayedChoices()));
        }

        // The names as the field displays them, e.g. "Top View" for TopView.
        private List<string> DisplayedChoices()
        {
            var current = value;
            if (current == null)
                return new List<string>();

            var choices = Enum.GetValues(current.GetType()).Cast<Enum>().Select(choice =>
            {
                SetValueWithoutNotify(choice);
                return text;
            }).ToList();
            SetValueWithoutNotify(current);
            return choices;
        }
    }

    /// <summary>A dropdown field as wide as its widest choice.</summary>
    public class FittedDropdownField : DropdownField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<FittedDropdownField, UxmlTraits>
        {
        }

        public override List<string> choices
        {
            get => base.choices;
            set
            {
                base.choices = value;
                PopupFitting.FitInput(this, value);
            }
        }
    }

    /// <summary>
    /// Sizes the input of a popup field to its widest choice, so that it keeps its width whatever the choice. Its menu
    /// is fitted by <see cref="DropdownMenuFitting"/>, as every popup field's.
    /// </summary>
    internal static class PopupFitting
    {
        // The choices each input is fitted to.
        private static readonly ConditionalWeakTable<VisualElement, IReadOnlyCollection<string>> Fitted = new();

        public static void FitInput(VisualElement field, IReadOnlyCollection<string> choices)
        {
            var input = field.Q(className: BaseField<string>.inputUssClassName);
            if (input == null || choices == null || choices.Count == 0)
                return;

            // Fitted again whenever laid out: the font, padding and arrow around the text are only known then, and
            // change with the styles of the panel, e.g. when a viewport is docked by dragging. Once fitted, the same
            // width changes nothing.
            if (!Fitted.TryGetValue(input, out _))
                input.RegisterCallback<GeometryChangedEvent>(_ => Fit(input));

            Fitted.AddOrUpdate(input, choices);
            Fit(input);
        }

        private static void Fit(VisualElement input)
        {
            var text = input.Q<TextElement>();
            if (!(input.layout.width > 0) || !Fitted.TryGetValue(input, out var choices))
                return;

            var widest = choices.Max(choice => text.MeasureTextSize(choice, 0, VisualElement.MeasureMode.Undefined, 0,
                VisualElement.MeasureMode.Undefined).x);
            input.style.minWidth = Mathf.Ceil(widest + input.layout.width - text.layout.width);
        }
    }
}
