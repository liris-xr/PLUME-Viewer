using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// Opens the choices of every dropdown and enum field of a panel in a <see cref="PopupMenu"/>, as the viewer's
    /// other menus, instead of Unity's dropdown; and shows the text of a closed field cut in its tooltip. Both follow
    /// the field's <see cref="PopupMenuStyle"/>.
    /// </summary>
    public static class PopupFieldMenus
    {
        private static readonly string[] TextClasses =
            { BasePopupField<string, string>.textUssClassName, EnumField.textUssClassName };

        /// <param name="panelRoot">The visual tree of the panel.</param>
        public static void Install(VisualElement panelRoot)
        {
            // Before the fields, which would open Unity's dropdown.
            panelRoot.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            panelRoot.RegisterCallback<MouseDownEvent>(OnMouseDown, TrickleDown.TrickleDown);
            panelRoot.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            panelRoot.RegisterCallback<NavigationSubmitEvent>(OnSubmit, TrickleDown.TrickleDown);
            panelRoot.RegisterCallback<PointerOverEvent>(OnPointerOver, TrickleDown.TrickleDown);
        }

        /// <summary>The values of an enum field, with their names as it shows them, e.g. "Top View" for TopView.
        /// </summary>
        public static List<(Enum Value, string Text)> Choices(EnumField field)
        {
            var current = field.value;
            if (current == null)
                return new List<(Enum, string)>();

            var choices = Enum.GetValues(current.GetType()).Cast<Enum>().Select(choice =>
            {
                field.SetValueWithoutNotify(choice);
                return (choice, field.text);
            }).ToList();
            field.SetValueWithoutNotify(current);
            return choices;
        }

        private static void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button == (int)MouseButton.LeftMouse && FieldInput(evt.target, evt.position) != null &&
                Open(Field(evt.target)))
                Intercept(evt);
        }

        // Its compatibility event, which Unity 2022's fields open their dropdown on.
        private static void OnMouseDown(MouseDownEvent evt)
        {
            if (evt.button == (int)MouseButton.LeftMouse && FieldInput(evt.target, evt.mousePosition) != null)
                Intercept(evt);
        }

        private static void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Space && Open(Field(evt.target)))
                Intercept(evt);
        }

        private static void OnSubmit(NavigationSubmitEvent evt)
        {
            if (Open(Field(evt.target)))
                Intercept(evt);
        }

        private static void Intercept(EventBase evt)
        {
            evt.StopImmediatePropagation();
#if !UNITY_2023_2_OR_NEWER
            // Before Unity 2023.2, the fields' default actions run even once the event is stopped.
            evt.PreventDefault();
#endif
        }

        // The input of the enabled field under the pointer, if any.
        private static VisualElement FieldInput(IEventHandler target, Vector2 position)
        {
            var input = Field(target)?.Q(className: BaseField<string>.inputUssClassName);
            return input != null && input.enabledInHierarchy && input.worldBound.Contains(position) ? input : null;
        }

        private static VisualElement Field(IEventHandler target)
        {
            for (var element = target as VisualElement; element != null; element = element.parent)
            {
                if (element is PopupField<string> or EnumField)
                    return element;
            }

            return null;
        }

        private static bool Open(VisualElement field)
        {
            if (field is not { enabledInHierarchy: true })
                return false;

            var menu = new PopupMenu();
            switch (field)
            {
                case PopupField<string> dropdown:
                    for (var index = 0; index < dropdown.choices.Count; index++)
                    {
                        var choice = index;
                        var text = dropdown.choices[index];
                        menu.AddItem(dropdown.formatListItemCallback?.Invoke(text) ?? text, index == dropdown.index,
                            () => dropdown.index = choice);
                    }

                    break;
                case EnumField enumField:
                    foreach (var (value, text) in Choices(enumField))
                        menu.AddItem(text, Equals(value, enumField.value), () => enumField.value = value);
                    break;
            }

            var overlay = menu.DropDown(field.Q(className: BaseField<string>.inputUssClassName));
            overlay.RegisterCallback<DetachFromPanelEvent>(_ => field.Focus());
            return true;
        }

        // The full text of a closed field cut, in the tooltip of what the pointer is over.
        private static void OnPointerOver(PointerOverEvent evt)
        {
            if (evt.target is not VisualElement target || FindText(target) is not { } text)
                return;

            var overflow = ApplyOverflow(text);
            var width = text.MeasureTextSize(text.text, 0, VisualElement.MeasureMode.Undefined, 0,
                VisualElement.MeasureMode.Undefined).x;
            target.tooltip = overflow != PopupMenuOverflow.Hidden && width > text.layout.width + 0.5f ? text.text : null;
        }

        /// <summary>Cuts the text of a closed field as its <see cref="PopupMenuStyle"/> says.</summary>
        internal static PopupMenuOverflow ApplyOverflow(TextElement text)
        {
            var overflow = PopupMenuStyle.Of(text).Overflow;
            text.style.textOverflow = overflow == PopupMenuOverflow.Hidden ? TextOverflow.Clip : TextOverflow.Ellipsis;
            return overflow;
        }

        // The text of the popup field's input the element is in, if any.
        private static TextElement FindText(VisualElement element)
        {
            for (; element != null; element = element.parent)
            {
                if (element.ClassListContains(BaseField<string>.inputUssClassName))
                    return TextClasses.Select(className => element.Q<TextElement>(className: className))
                        .FirstOrDefault(text => text != null);
            }

            return null;
        }
    }
}
