using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// Context menu with nested submenus, like the editor's, which runtime panels lack: GenericDropdownMenu has no
    /// submenus before Unity 6. It closes when an item is chosen, on a click outside, or with Escape.
    /// </summary>
    public sealed class PopupMenu
    {
        private const string StyleSheetPath = "UI/Styles/popup_menu";

        private sealed class Item
        {
            public string Text;
            public bool Checked;
            public bool Enabled;
            public Action Action;
            public string Shortcut;
            public PopupMenu Submenu;
        }

        // A null item is a separator.
        private readonly List<Item> _items = new();

        /// <param name="shortcut">Keys of the item's shortcut shown on its right, e.g. "Ctrl+O", or null.</param>
        public void AddItem(string text, bool isChecked, Action action, bool enabled = true, string shortcut = null)
        {
            _items.Add(new Item
                { Text = text, Checked = isChecked, Enabled = enabled, Action = action, Shortcut = shortcut });
        }

        /// <returns>The submenu, to add items to.</returns>
        public PopupMenu AddSubmenu(string text)
        {
            var submenu = new PopupMenu();
            _items.Add(new Item { Text = text, Enabled = true, Submenu = submenu });
            return submenu;
        }

        public void AddSeparator()
        {
            _items.Add(null);
        }

        /// <param name="element">Any element of the panel to show the menu in.</param>
        /// <param name="position">Top left corner of the menu, in panel space.</param>
        /// <returns>The overlay taking the clicks outside of the menus, removed once the menu closes.</returns>
        public VisualElement Show(VisualElement element, Vector2 position)
        {
            var root = element.panel.visualTree;

            // Takes the clicks outside of the menus, which close them.
            var overlay = new VisualElement { focusable = true };
            overlay.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            overlay.AddToClassList("popup-menu__overlay");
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
            root.Add(overlay);

            Open(overlay, position, null);
            overlay.Focus();
            return overlay;
        }

        private VisualElement Open(VisualElement overlay, Vector2 position, VisualElement parentMenu)
        {
            var menu = new VisualElement();
            menu.AddToClassList("popup-menu");
            VisualElement openSubmenu = null;
            Item openItem = null;

            foreach (var item in _items)
            {
                if (item == null)
                {
                    var separator = new VisualElement();
                    separator.AddToClassList("popup-menu__separator");
                    menu.Add(separator);
                    continue;
                }

                var row = new VisualElement();
                row.AddToClassList("popup-menu__item");
                row.SetEnabled(item.Enabled);

                var check = new VisualElement();
                check.AddToClassList("popup-menu__check");
                check.EnableInClassList("popup-menu__check--checked", item.Checked);
                row.Add(check);
                row.Add(new Label(item.Text));

                if (item.Shortcut != null)
                {
                    var shortcut = new Label(item.Shortcut);
                    shortcut.AddToClassList("popup-menu__shortcut");
                    row.Add(shortcut);
                }

                if (item.Submenu != null)
                {
                    var arrow = new VisualElement();
                    arrow.AddToClassList("popup-menu__arrow");
                    row.Add(arrow);
                }

                // On move rather than enter, which only real input sends: the hovered row opens its submenu, if any,
                // and closes the one of another row.
                row.RegisterCallback<PointerMoveEvent>(_ =>
                {
                    if (openItem == item)
                        return;

                    openSubmenu?.RemoveFromHierarchy();
                    openSubmenu = null;
                    openItem = item;

                    if (item.Submenu != null && item.Enabled)
                        openSubmenu = item.Submenu.Open(overlay,
                            new Vector2(row.worldBound.xMax, row.worldBound.yMin - 4), menu);
                });

                row.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (!item.Enabled || item.Action == null || evt.button != (int)MouseButton.LeftMouse)
                        return;

                    overlay.RemoveFromHierarchy();
                    item.Action();
                });

                menu.Add(row);
            }

            overlay.Add(menu);
            menu.style.left = position.x;
            menu.style.top = position.y;

            // Kept inside the panel once its size is known; a submenu without room on the right opens on the left.
            menu.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                var bounds = overlay.layout;
                var size = menu.layout.size;
                var x = position.x;

                if (x + size.x > bounds.width)
                    x = parentMenu != null ? parentMenu.worldBound.xMin - size.x : bounds.width - size.x;

                menu.style.left = Mathf.Max(0, x);
                menu.style.top = Mathf.Clamp(position.y, 0, Mathf.Max(0, bounds.height - size.y));
            });

            return menu;
        }
    }
}
