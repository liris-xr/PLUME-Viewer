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

    /// <summary>
    /// A dropdown field as wide as its widest choice, so that it keeps its width whatever the choice, as in a form; or,
    /// with <see cref="FitsSelection"/>, as wide as the choice selected, as in a toolbar. Sized further with the
    /// standard styles: width, min-width and max-width on the field, or on its input
    /// (<c>.unity-base-field__input</c>), which the fitting keeps within.
    /// </summary>
    public class FittedDropdownField : DropdownField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<FittedDropdownField, UxmlTraits>
        {
        }

        public new class UxmlTraits : DropdownField.UxmlTraits
        {
            private readonly UxmlBoolAttributeDescription _fitsSelection = new() { name = "fits-selection" };

            public override void Init(VisualElement element, IUxmlAttributes bag, CreationContext context)
            {
                base.Init(element, bag, context);
                ((FittedDropdownField)element).FitsSelection = _fitsSelection.GetValueFromBag(bag, context);
            }
        }

        private bool _fitsSelection;

        /// <summary>As wide as the choice selected rather than as the widest choice.</summary>
        public bool FitsSelection
        {
            get => _fitsSelection;
            set
            {
                _fitsSelection = value;
                PopupFitting.FitInput(this, choices, value);
            }
        }

        public override List<string> choices
        {
            get => base.choices;
            set
            {
                base.choices = value;
                PopupFitting.FitInput(this, value, _fitsSelection);
            }
        }
    }

    /// <summary>
    /// Sizes the input of a popup field to its widest choice, so that it keeps its width whatever the choice, or to the
    /// choice selected; either up to the width of its menu (see <see cref="PopupMenuStyle"/>).
    /// </summary>
    internal static class PopupFitting
    {
        private sealed class Fitting
        {
            public IReadOnlyCollection<string> Choices;
            public bool FitsSelection;

            // The input's min and max widths from the style sheets, read before the fitting writes its own over them.
            public bool SheetRead;
            public float SheetMinWidth;
            public float SheetMaxWidth = float.PositiveInfinity;
        }

        // How each input is fitted.
        private static readonly ConditionalWeakTable<VisualElement, Fitting> Fitted = new();

        public static void FitInput(VisualElement field, IReadOnlyCollection<string> choices, bool fitsSelection = false)
        {
            var input = field.Q(className: BaseField<string>.inputUssClassName);
            if (input == null || choices == null || choices.Count == 0)
                return;

            // Fitted again whenever laid out: the font, padding and arrow around the text are only known then, and
            // change with the styles of the panel, e.g. when a viewport is docked by dragging. Once fitted, the same
            // width changes nothing.
            if (!Fitted.TryGetValue(input, out var fitting))
            {
                input.RegisterCallback<GeometryChangedEvent>(_ => Fit(input));
                Fitted.Add(input, fitting = new Fitting());
            }

            fitting.Choices = choices;
            fitting.FitsSelection = fitsSelection;
            Fit(input);
        }

        private static void Fit(VisualElement input)
        {
            var text = input.Q<TextElement>();
            if (!(input.layout.width > 0) || !Fitted.TryGetValue(input, out var fitting))
                return;

            // Cut as its menu style says, beyond the width it is capped to.
            PopupFieldMenus.ApplyOverflow(text);

            if (!fitting.SheetRead)
            {
                var sheet = input.resolvedStyle;
                fitting.SheetMinWidth = sheet.minWidth.keyword == StyleKeyword.Undefined ? sheet.minWidth.value : 0;
                fitting.SheetMaxWidth = sheet.maxWidth.keyword == StyleKeyword.Undefined
                    ? sheet.maxWidth.value
                    : float.PositiveInfinity;
                fitting.SheetRead = true;
            }

            // No wider than its menu, beyond which the text is cut, nor than its style sheets allow.
            var maxWidth = Mathf.Min(PopupMenuStyle.Of(input).MaxWidth, fitting.SheetMaxWidth);

            // As wide as its text: the choice selected.
            if (fitting.FitsSelection)
            {
                input.style.minWidth = fitting.SheetMinWidth;
                input.style.maxWidth = maxWidth;
                return;
            }

            var widest = fitting.Choices.Max(choice => text.MeasureTextSize(choice, 0,
                VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x);
            var width = Mathf.Clamp(Mathf.Ceil(widest + Frame(input, text)), fitting.SheetMinWidth, maxWidth);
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
