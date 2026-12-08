using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// Row of menus, like the Unity editor's: a click opens a menu under its title, hovering another title while one is
    /// open switches to it.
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

        private void Open(Label title)
        {
            _openOverlay?.RemoveFromHierarchy();

            var menu = new PopupMenu();
            ((Action<PopupMenu>)title.userData)(menu);
            var overlay = _openOverlay = menu.DropDown(title);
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
