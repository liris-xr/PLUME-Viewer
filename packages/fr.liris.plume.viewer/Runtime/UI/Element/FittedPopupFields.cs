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
    /// <summary>An enum field as wide as its widest choice, whose menu fits its choices.</summary>
    public class FittedEnumField : EnumField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<FittedEnumField, UxmlTraits>
        {
        }

        public FittedEnumField()
        {
            PopupFitting.WidenMenus(this);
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

    /// <summary>A dropdown field as wide as its widest choice, whose menu fits its choices.</summary>
    public class FittedDropdownField : DropdownField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<FittedDropdownField, UxmlTraits>
        {
        }

        public FittedDropdownField()
        {
            PopupFitting.WidenMenus(this);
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
    /// Sizes a popup field to its choices: its input to the widest, so that it keeps its width whatever the choice,
    /// and its opened menu, which Unity makes as wide as the input, to its items.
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

        // Opening the menu moves the focus into it.
        public static void WidenMenus(VisualElement field) => field.RegisterCallback<FocusOutEvent>(WidenOpenedMenu);

        private static void WidenOpenedMenu(FocusOutEvent evt)
        {
            if (evt.relatedTarget is not VisualElement focused)
                return;

            var menu = focused.GetFirstAncestorOfType<ScrollView>();
            if (menu?.parent is not { } outer || !menu.ClassListContains("unity-base-dropdown__container-inner"))
                return;

            // The items are only measured once laid out at the field's width, too narrow: hidden until widened rather
            // than shown for a frame cut and scrolling sideways. Not vertical only, which would fit the content to
            // the viewport and hide the items' width.
            menu.horizontalScrollerVisibility = ScrollerVisibility.Hidden;

            void Widen()
            {
                var borders = outer.layout.width - menu.contentViewport.layout.width;
                var width = menu.contentContainer.layout.width + borders;
                outer.style.minWidth = width;
                outer.style.visibility = outer.layout.width + 0.5f >= width
                    ? new StyleEnum<Visibility>(StyleKeyword.Null)
                    : Visibility.Hidden;
            }

            // Whenever the menu is laid out, possibly already done to scroll to the selected item. Once wide enough,
            // the same width changes nothing.
            outer.RegisterCallback<GeometryChangedEvent>(_ => Widen());
            if (outer.layout.width > 0)
                Widen();
        }
    }
}
