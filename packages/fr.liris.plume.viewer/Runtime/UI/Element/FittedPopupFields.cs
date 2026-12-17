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
            RegisterCallback<AttachToPanelEvent>(_ =>
                PopupFitting.FitInput(this, PopupFieldMenus.Choices(this).Select(choice => choice.Text).ToList()));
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
    /// Sizes the input of a popup field to its widest choice, so that it keeps its width whatever the choice, up to the
    /// width of its menu (see <see cref="PopupMenuStyle"/>).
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

            // Its fitted width, not all the room it is measured in: growing, a field measured within a row at most as
            // wide as it (as when its text or state changes) takes that whole row as its size, and starves the others.
            input.style.flexGrow = 0;
            Fitted.AddOrUpdate(input, choices);
            Fit(input);
        }

        private static void Fit(VisualElement input)
        {
            var text = input.Q<TextElement>();
            if (!(input.layout.width > 0) || !Fitted.TryGetValue(input, out var choices))
                return;

            // Cut as its menu style says, beyond the width it is capped to.
            PopupFieldMenus.ApplyOverflow(text);

            var widest = choices.Max(choice => text.MeasureTextSize(choice, 0, VisualElement.MeasureMode.Undefined, 0,
                VisualElement.MeasureMode.Undefined).x);
            // No wider than its menu, beyond which the text is cut.
            var width = Mathf.Min(Mathf.Ceil(widest + Frame(input, text)), PopupMenuStyle.Of(input).MaxWidth);
            // Layouts snap to the pixel grid, which at a scaled panel's fractional scale is off by a pixel either
            // way with where the input lies: refitting to that would lay out again, endlessly.
            var current = input.resolvedStyle.minWidth.value;
            if (width > current || width < current - 2)
                input.style.minWidth = width;
        }

        // What the input adds around its text, from its styles: not the input's width less the text's, which counts
        // the room the fitting itself gave a shorter choice, and so grows with every fitting.
        private static float Frame(VisualElement input, TextElement text)
        {
            var frame = Horizontal(input.resolvedStyle) + Horizontal(text.resolvedStyle) + text.resolvedStyle.marginLeft +
                        text.resolvedStyle.marginRight;
            foreach (var child in input.Children())
            {
                if (child != text && child.resolvedStyle.display == DisplayStyle.Flex)
                    frame += child.layout.width + child.resolvedStyle.marginLeft + child.resolvedStyle.marginRight;
            }

            return frame;
        }

        private static float Horizontal(IResolvedStyle style) =>
            style.paddingLeft + style.paddingRight + style.borderLeftWidth + style.borderRightWidth;
    }
}
