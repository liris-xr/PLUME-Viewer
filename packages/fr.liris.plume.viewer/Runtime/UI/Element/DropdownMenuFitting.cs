using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// Fits the dropdown menus of every popup field of a panel, e.g. DropdownField and EnumField, to their items: Unity
    /// opens them as wide as the field, cut and scrolling sideways when an item is wider.
    /// </summary>
    public static class DropdownMenuFitting
    {
        /// <param name="panelRoot">The visual tree of the panel, which Unity adds the menus to.</param>
        public static void Install(VisualElement panelRoot)
        {
            // Opening a menu moves the focus into it.
            panelRoot.RegisterCallback<FocusInEvent>(OnFocusIn, TrickleDown.TrickleDown);
        }

        private static void OnFocusIn(FocusInEvent evt)
        {
            var menu = (evt.target as VisualElement)?.GetFirstAncestorOfType<ScrollView>();
            if (menu?.parent is not { } outer || !menu.ClassListContains(GenericDropdownMenu.containerInnerUssClassName))
                return;

            // The items are only measured once laid out at the field's width, too narrow: hidden until widened rather
            // than shown for a frame cut and scrolling sideways. Not vertical only, which would fit the content to
            // the viewport and hide the items' width.
            menu.horizontalScrollerVisibility = ScrollerVisibility.Hidden;

            // Whenever the menu is laid out, possibly already done to scroll to the selected item. Registered once
            // however often the focus moves within the menu, as the same method.
            outer.RegisterCallback<GeometryChangedEvent>(OnMenuLaidOut);
            if (outer.layout.width > 0)
                Widen(outer, menu);
        }

        private static void OnMenuLaidOut(GeometryChangedEvent evt)
        {
            var outer = (VisualElement)evt.currentTarget;
            Widen(outer, outer.Q<ScrollView>(className: GenericDropdownMenu.containerInnerUssClassName));
        }

        // Once wide enough, the same width changes nothing.
        private static void Widen(VisualElement outer, ScrollView menu)
        {
            var borders = outer.layout.width - menu.contentViewport.layout.width;
            var width = menu.contentContainer.layout.width + borders;
            outer.style.minWidth = width;
            outer.style.visibility = outer.layout.width + 0.5f >= width
                ? new StyleEnum<Visibility>(StyleKeyword.Null)
                : Visibility.Hidden;
        }
    }
}
