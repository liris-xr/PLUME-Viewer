using System.Globalization;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>How the items of a <see cref="PopupMenu"/> wider than it are shown.</summary>
    public enum PopupMenuOverflow
    {
        /// <summary>Whole, the menu scrolling sideways.</summary>
        Scrollbar,

        /// <summary>Cut with an ellipsis, their full text in their tooltip.</summary>
        Ellipsis,

        /// <summary>Cut.</summary>
        Hidden
    }

    /// <summary>
    /// The width and overflow of the menus opened for an element, and of the text of a closed popup field, set in USS
    /// on the element or one of its ancestors:
    /// <code>
    /// --plume-menu-max-width: 360px;   /* or none */
    /// --plume-menu-overflow: scrollbar; /* or ellipsis, hidden */
    /// </code>
    /// The text of a closed field follows the overflow once laid out for <see cref="FittedEnumField"/> and
    /// <see cref="FittedDropdownField"/>, but only once hovered for other fields: UI Toolkit tells a panel of no element
    /// added to it. With <c>hidden</c>, also set <c>text-overflow: clip</c> on their
    /// <c>.unity-base-popup-field__text</c> and <c>.unity-enum-field__text</c>.
    /// </summary>
    public readonly struct PopupMenuStyle
    {
        public const float DefaultMaxWidth = 360;

        private static readonly CustomStyleProperty<string> MaxWidthProperty = new("--plume-menu-max-width");
        private static readonly CustomStyleProperty<string> OverflowProperty = new("--plume-menu-overflow");

        /// <summary>In pixels, infinite for none.</summary>
        public readonly float MaxWidth;

        public readonly PopupMenuOverflow Overflow;

        private PopupMenuStyle(float maxWidth, PopupMenuOverflow overflow)
        {
            MaxWidth = maxWidth;
            Overflow = overflow;
        }

        /// <summary>The style set on <paramref name="element"/> or its closest ancestor setting it, the default
        /// otherwise: at most <see cref="DefaultMaxWidth"/> wide, scrolling sideways.</summary>
        public static PopupMenuStyle Of(VisualElement element)
        {
            string maxWidth = null;
            string overflow = null;

            for (var ancestor = element; ancestor != null && (maxWidth == null || overflow == null);
                 ancestor = ancestor.parent)
            {
                if (maxWidth == null && ancestor.customStyle.TryGetValue(MaxWidthProperty, out var width))
                    maxWidth = width;
                if (overflow == null && ancestor.customStyle.TryGetValue(OverflowProperty, out var mode))
                    overflow = mode;
            }

            return new PopupMenuStyle(Pixels(maxWidth), overflow switch
            {
                "ellipsis" => PopupMenuOverflow.Ellipsis,
                "hidden" => PopupMenuOverflow.Hidden,
                _ => PopupMenuOverflow.Scrollbar
            });
        }

        // A width read as a string, e.g. "360px" or "none": Unity reads no length of a custom property.
        internal static float Pixels(string width)
        {
            if (width == "none")
                return float.PositiveInfinity;

            return float.TryParse(width?.Replace("px", ""), NumberStyles.Float, CultureInfo.InvariantCulture,
                out var pixels)
                ? pixels
                : DefaultMaxWidth;
        }
    }
}
