using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// The viewer's menus, from the menu bar's to the lists of popup fields (see <see cref="PopupFieldMenus"/>): items
    /// with a check mark, an icon, a shortcut or a submenu, which runtime panels lack before Unity 6. Its width and
    /// how its items overflow it follow the <see cref="PopupMenuStyle"/> of the element it opens for. It closes when
    /// an item is chosen, on a click outside, or with Escape; the arrow keys, Enter and Space choose with the keyboard.
    /// </summary>
    public sealed class PopupMenu
    {
        private const string StyleSheetPath = "UI/Styles/popup_menu";
        private const string HighlightedClass = "popup-menu__item--highlighted";

        // Kept between a menu and the panel's edges.
        private const float EdgeMargin = 4;

        private sealed class Item
        {
            public string Text;
            public bool Checked;
            public bool Enabled;
            public Action Action;
            public string Shortcut;
            public VisualElement Icon;
            public string Tooltip;
            public PopupMenu Submenu;
        }

        // A null item is a separator.
        private readonly List<Item> _items = new();

        // While open: the rows of the items, null for separators, and where the menu opens from.
        private readonly List<VisualElement> _rows = new();
        private VisualElement _overlay;
        private VisualElement _menu;
        private ScrollView _scroll;
        private PopupMenu _parent;
        private PopupMenu _openSubmenu;
        private Rect _anchor;
        private PopupMenuStyle _style;
        private int _highlighted;

        /// <summary>Called with -1 for Left, 1 for Right, when the key has no submenu to close or open: a menu bar opens
        /// its previous or next menu.</summary>
        internal Action<int> SteppedAside;

        // The size the menu takes without constraints, measured once laid out.
        private Vector2? _naturalSize;
        private float _naturalContentWidth;

        /// <param name="shortcut">Keys of the item's shortcut shown on its right, e.g. "Ctrl+O", or null.</param>
        /// <param name="icon">Shown before the text, e.g. a color map's gradient, or null.</param>
        public void AddItem(string text, bool isChecked, Action action, bool enabled = true, string shortcut = null,
            VisualElement icon = null, string tooltip = null)
        {
            _items.Add(new Item
            {
                Text = text, Checked = isChecked, Enabled = enabled, Action = action, Shortcut = shortcut, Icon = icon,
                Tooltip = tooltip
            });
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

        /// <summary>Opens the menu at a point, e.g. a context menu at the pointer.</summary>
        /// <param name="element">The element the menu is for, whose <see cref="PopupMenuStyle"/> it takes.</param>
        /// <param name="position">Top left corner of the menu, in panel space.</param>
        /// <returns>The overlay taking the clicks outside of the menus, removed once the menu closes.</returns>
        public VisualElement Show(VisualElement element, Vector2 position)
        {
            return ShowOverlay(element, new Rect(position, Vector2.zero));
        }

        /// <summary>Opens the menu under an element, at least as wide, scrolled to its checked item.</summary>
        /// <param name="anchor">The element the menu is for, e.g. a field's input, whose
        /// <see cref="PopupMenuStyle"/> it takes.</param>
        /// <returns>The overlay taking the clicks outside of the menus, removed once the menu closes.</returns>
        public VisualElement DropDown(VisualElement anchor)
        {
            return ShowOverlay(anchor, anchor.worldBound);
        }

        private VisualElement ShowOverlay(VisualElement element, Rect anchor)
        {
            var overlay = new VisualElement { focusable = true };
            overlay.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            overlay.AddToClassList("popup-menu__overlay");
            overlay.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == overlay)
                    overlay.RemoveFromHierarchy();
            });
            // Modal: the keys pressed while it is open are the menu's, not the panel's shortcuts.
            overlay.RegisterCallback<KeyDownEvent>(evt =>
            {
                Deepest().OnKeyDown(evt.keyCode);
                evt.StopPropagation();
            });
            element.panel.visualTree.Add(overlay);

            Open(overlay, anchor, null, PopupMenuStyle.Of(element));
            // Once the click opening it, if any, focused what it clicked.
            overlay.schedule.Execute(overlay.Focus);
            return overlay;
        }

        private void Open(VisualElement overlay, Rect anchor, PopupMenu parent, PopupMenuStyle style)
        {
            _overlay = overlay;
            _anchor = anchor;
            _parent = parent;
            _style = style;
            _highlighted = -1;
            _naturalSize = null;
            _rows.Clear();

            _menu = new VisualElement();
            _menu.AddToClassList("popup-menu");
            _menu.AddToClassList($"popup-menu--{style.Overflow.ToString().ToLowerInvariant()}");
            _scroll = new ScrollView(ScrollViewMode.Vertical);
            _scroll.AddToClassList("popup-menu__scroll");
            _menu.Add(_scroll);

            for (var index = 0; index < _items.Count; index++)
            {
                var row = _items[index] != null ? MakeRow(_items[index], index) : MakeSeparator();
                _rows.Add(_items[index] != null ? row : null);
                _scroll.Add(row);
            }

            // Hidden until sized: laid out first without constraints, to measure the items.
            _menu.style.visibility = Visibility.Hidden;
            _menu.RegisterCallback<GeometryChangedEvent>(_ => Fit());
            // Also when a scroller shows or hides, which leaves the menu's size as it is.
            _scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(_ => Fit());
            overlay.Add(_menu);
        }

        private static VisualElement MakeSeparator()
        {
            var separator = new VisualElement();
            separator.AddToClassList("popup-menu__separator");
            return separator;
        }

        private VisualElement MakeRow(Item item, int index)
        {
            var row = new VisualElement();
            row.AddToClassList("popup-menu__item");
            row.SetEnabled(item.Enabled);

            var check = new VisualElement();
            check.AddToClassList("popup-menu__check");
            check.EnableInClassList("popup-menu__check--checked", item.Checked);
            row.Add(check);

            if (item.Icon != null)
            {
                item.Icon.AddToClassList("popup-menu__icon");
                row.Add(item.Icon);
            }

            var text = new Label(item.Text) { tooltip = item.Tooltip, parseEscapeSequences = false };
            text.AddToClassList("popup-menu__text");
            row.Add(text);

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

            // On move rather than enter, which only real input sends.
            row.RegisterCallback<PointerMoveEvent>(_ => Highlight(index, true));
            row.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == (int)MouseButton.LeftMouse && item.Submenu == null)
                    Choose(index);
            });
            return row;
        }

        // Sizes and places the menu once laid out, then again until it no longer changes, and shows it.
        private void Fit()
        {
            if (_naturalSize == null)
            {
                _naturalSize = _menu.layout.size;
                _naturalContentWidth = _scroll.layout.width;
            }

            var natural = _naturalSize.Value;
            var panel = _overlay.layout.size;
            var available = panel - 2 * EdgeMargin * Vector2.one;
            var naturalWidth = natural.x + ShownWidth(_scroll.verticalScroller);
            var width = Mathf.Min(Mathf.Max(Mathf.Min(naturalWidth, _style.MaxWidth),
                _parent == null ? _anchor.width : 0), available.x);
            var scrollsSideways = _style.Overflow == PopupMenuOverflow.Scrollbar && naturalWidth > width + 0.5f;
            var height = Mathf.Min(natural.y + (scrollsSideways ? ShownHeight(_scroll.horizontalScroller) : 0),
                available.y);

            _scroll.mode = scrollsSideways ? ScrollViewMode.VerticalAndHorizontal : ScrollViewMode.Vertical;
            _scroll.contentContainer.style.minWidth = scrollsSideways ? _naturalContentWidth : StyleKeyword.Null;

            float x, y;
            if (_parent != null)
            {
                // Beside the row of the submenu, on the left without room on the right; its first item level with it.
                x = _anchor.xMax + width <= panel.x - EdgeMargin ? _anchor.xMax : _parent._menu.worldBound.xMin - width;
                y = _anchor.yMin - _scroll.worldBound.yMin + _menu.worldBound.yMin;
            }
            else
            {
                // Above the anchor without room under it but room above.
                x = _anchor.xMin;
                y = _anchor.yMax + height > panel.y - EdgeMargin && _anchor.yMin - height >= EdgeMargin
                    ? _anchor.yMin - height
                    : _anchor.yMax;
            }

            _menu.style.width = width;
            _menu.style.height = height;
            _menu.style.left = Mathf.Clamp(x, EdgeMargin, Mathf.Max(EdgeMargin, panel.x - EdgeMargin - width));
            _menu.style.top = Mathf.Clamp(y, EdgeMargin, Mathf.Max(EdgeMargin, panel.y - EdgeMargin - height));

            if (Mathf.Abs(_menu.layout.width - width) > 0.5f || Mathf.Abs(_menu.layout.height - height) > 0.5f ||
                _menu.resolvedStyle.visibility == Visibility.Visible)
                return;

            _menu.style.visibility = StyleKeyword.Null;
            ShowTruncatedTexts();
            if (_parent == null && _items.FindIndex(item => item is { Checked: true }) is var index and >= 0)
                ScrollTo(index);
        }

        // Vertically only: rows wider than the menu would scroll to their end.
        private void ScrollTo(int index)
        {
            var x = _scroll.scrollOffset.x;
            _scroll.ScrollTo(_rows[index]);
            _scroll.scrollOffset = new Vector2(x, _scroll.scrollOffset.y);
        }

        private static float ShownWidth(VisualElement scroller) =>
            scroller.resolvedStyle.display == DisplayStyle.Flex ? scroller.layout.width : 0;

        private static float ShownHeight(VisualElement scroller) =>
            scroller.resolvedStyle.display == DisplayStyle.Flex ? scroller.layout.height : 0;

        // The full text of the items cut with an ellipsis in their tooltip.
        private void ShowTruncatedTexts()
        {
            if (_style.Overflow != PopupMenuOverflow.Ellipsis)
                return;

            for (var index = 0; index < _items.Count; index++)
            {
                if (_rows[index]?.Q<Label>(className: "popup-menu__text") is not { } text || _items[index].Tooltip != null)
                    continue;

                var textWidth = text.MeasureTextSize(text.text, 0, VisualElement.MeasureMode.Undefined, 0,
                    VisualElement.MeasureMode.Undefined).x;
                text.tooltip = textWidth > text.layout.width + 0.5f ? text.text : null;
            }
        }

        // The open submenu whose items the keyboard moves among, this menu without one.
        private PopupMenu Deepest()
        {
            var menu = this;
            while (menu._openSubmenu is { _highlighted: >= 0 } submenu)
                menu = submenu;
            return menu;
        }

        private void OnKeyDown(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.Escape:
                    _overlay.RemoveFromHierarchy();
                    break;
                case KeyCode.UpArrow:
                    Move(-1);
                    break;
                case KeyCode.DownArrow:
                    Move(1);
                    break;
                case KeyCode.RightArrow when _highlighted >= 0 && _items[_highlighted].Submenu != null:
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                case KeyCode.Space:
                    if (_highlighted >= 0)
                        Choose(_highlighted);
                    break;
                case KeyCode.RightArrow:
                    Root().SteppedAside?.Invoke(1);
                    break;
                case KeyCode.LeftArrow when _parent != null:
                    _parent.CloseSubmenu();
                    break;
                case KeyCode.LeftArrow:
                    SteppedAside?.Invoke(-1);
                    break;
            }
        }

        private PopupMenu Root()
        {
            var menu = this;
            while (menu._parent != null)
                menu = menu._parent;
            return menu;
        }

        /// <summary>Highlights the first item that can be chosen, as when the menu is opened with the keyboard.
        /// </summary>
        internal void HighlightFirst()
        {
            Move(1);
        }

        // To the next item that can be chosen, from the checked one if none is highlighted yet.
        private void Move(int direction)
        {
            var index = _highlighted;
            if (index < 0)
            {
                var checkedIndex = _items.FindIndex(item => item is { Checked: true, Enabled: true });
                if (checkedIndex >= 0)
                {
                    Highlight(checkedIndex, false);
                    return;
                }

                index = direction > 0 ? -1 : _items.Count;
            }

            for (var step = 0; step < _items.Count; step++)
            {
                index = ((index + direction) % _items.Count + _items.Count) % _items.Count;
                if (_items[index] is not { Enabled: true })
                    continue;

                Highlight(index, false);
                ScrollTo(index);
                return;
            }
        }

        // Highlights an item, closing the submenu of another and opening its own if asked.
        private void Highlight(int index, bool openSubmenu)
        {
            if (index == _highlighted)
                return;

            if (_highlighted >= 0)
                _rows[_highlighted].RemoveFromClassList(HighlightedClass);
            _highlighted = index;
            _rows[index].AddToClassList(HighlightedClass);

            CloseSubmenu();
            if (openSubmenu)
                OpenSubmenu();
        }

        private void Choose(int index)
        {
            var item = _items[index];
            if (!item.Enabled)
                return;

            if (item.Submenu != null)
            {
                Highlight(index, false);
                if (_openSubmenu == null)
                    OpenSubmenu();
                _openSubmenu?.Move(1);
                return;
            }

            if (item.Action == null)
                return;

            _overlay.RemoveFromHierarchy();
            item.Action();
        }

        private void OpenSubmenu()
        {
            if (_items[_highlighted] is not { Enabled: true, Submenu: { } submenu })
                return;

            _openSubmenu = submenu;
            submenu.Open(_overlay, _rows[_highlighted].worldBound, this, _style);
        }

        private void CloseSubmenu()
        {
            if (_openSubmenu == null)
                return;

            _openSubmenu.CloseSubmenu();
            _openSubmenu._menu.RemoveFromHierarchy();
            _openSubmenu = null;
        }
    }
}
