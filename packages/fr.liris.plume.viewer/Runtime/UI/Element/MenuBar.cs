using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// Row of menus, like the Unity editor's: a click opens a menu under its title, hovering another title while one is
    /// open switches to it, as do Left and Right.
    /// </summary>
    public sealed class MenuBar : VisualElement
    {
        private const string StyleSheetPath = "UI/Styles/popup_menu";

        private VisualElement _openOverlay;

        public MenuBar()
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("menu-bar");
        }

        /// <param name="fill">Adds the menu's items, each time it opens: they show the current state.</param>
        public void AddMenu(string title, Action<PopupMenu> fill)
        {
            var label = new Label(title) { userData = fill };
            label.AddToClassList("menu-bar__menu");
            label.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == (int)MouseButton.LeftMouse)
                    Open(label);
            });
            Add(label);
        }

        /// <summary>Closes the menu open, if any.</summary>
        public void Close()
        {
            _openOverlay?.RemoveFromHierarchy();
        }

        // From the keyboard, its first item highlighted.
        private void Open(Label title, bool fromKeyboard = false)
        {
            _openOverlay?.RemoveFromHierarchy();

            var menu = new PopupMenu();
            ((Action<PopupMenu>)title.userData)(menu);
            // Left and Right open the previous and next menus, round the bar.
            menu.SteppedAside = direction =>
            {
                var titles = Children().OfType<Label>().ToList();
                var index = titles.IndexOf(title) + direction;
                Open(titles[(index % titles.Count + titles.Count) % titles.Count], true);
            };
            var overlay = _openOverlay = menu.DropDown(title);
            if (fromKeyboard)
                menu.HighlightFirst();
            title.AddToClassList("menu-bar__menu--open");

            overlay.RegisterCallback<DetachFromPanelEvent>(_ => title.RemoveFromClassList("menu-bar__menu--open"));

            // The overlay covers the bar: the pointer over another title, outside of the menus, opens its menu.
            overlay.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (evt.target == overlay && Children().OfType<Label>()
                        .FirstOrDefault(other => other.worldBound.Contains(evt.position)) is { } hovered &&
                    hovered != title)
                    Open(hovered);
            });
        }
    }
}
