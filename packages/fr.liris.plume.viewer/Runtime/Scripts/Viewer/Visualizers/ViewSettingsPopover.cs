using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The settings of a viewport's view, in a popover under its settings button (see
    /// <see cref="ViewportSlots.Settings"/>). Changes apply as they are made; a click elsewhere or Escape closes it.
    /// </summary>
    public static class ViewSettingsPopover
    {
        private const string StyleSheetPath = "UI/Styles/preview";
        private const float AnchorGap = 2;

        /// <summary>Shows <paramref name="content"/>, e.g. a view's display settings, under a title.</summary>
        /// <param name="anchor">The button the popover opens under.</param>
        /// <returns>The popover, closed by removing it, e.g. once its content is no longer the view's.</returns>
        public static VisualElement Show(VisualElement anchor, string title, VisualElement content)
        {
            var root = anchor.panel.visualTree;

            // Takes the clicks outside of the popover, which close it. The fields' own menus open above it.
            var overlay = new VisualElement { focusable = true };
            overlay.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            overlay.AddToClassList("view-settings__overlay");
            overlay.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == overlay)
                    overlay.RemoveFromHierarchy();
            });
            overlay.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                    overlay.RemoveFromHierarchy();
            });

            var popover = new VisualElement();
            popover.AddToClassList("view-settings");
            var titleLabel = new Label(title);
            titleLabel.AddToClassList("view-settings__title");
            popover.Add(titleLabel);
            popover.Add(content);
            overlay.Add(popover);
            root.Add(overlay);

            // Placed once laid out, the popover's size being known only then; kept inside the window.
            popover.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                var bounds = root.WorldToLocal(anchor.worldBound);
                popover.style.left = Mathf.Max(0, Mathf.Min(bounds.xMin, root.layout.width - popover.layout.width));
                popover.style.top = bounds.yMax + AnchorGap;
            });
            overlay.Focus();
            return overlay;
        }
    }
}
