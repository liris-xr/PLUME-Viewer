using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element.Docking
{
    /// <summary>
    /// Shows a <see cref="DockTabs"/>: its tabs, the active panel, and where a tab dragged over it goes.
    /// </summary>
    internal sealed class DockTabsView : VisualElement, IDropTarget
    {
        // Part of the width or height near an edge where a dropped tab splits the group.
        private const float EdgeRatio = 0.3f;

        public DockTabs Tabs { get; }

        private readonly DockArea _area;
        private readonly VisualElement _tabBar;
        private readonly VisualElement _content;
        private readonly VisualElement _dropZone;

        public DockTabsView(DockArea area, DockTabs tabs)
        {
            _area = area;
            Tabs = tabs;
            AddToClassList("dock-tabs");

            _tabBar = new VisualElement();
            _tabBar.AddToClassList("dock-tabs__tab-bar");
            Add(_tabBar);

            foreach (var panel in tabs.Panels)
                _tabBar.Add(new Tab(this, panel));

            _tabBar.Add(new VisualElement { pickingMode = PickingMode.Ignore, style = { flexGrow = 1 } });

            var menuButton = new Button { tooltip = "Add, close or lock tabs" };
            menuButton.AddToClassList("dock-tabs__menu-button");
            menuButton.clicked += () =>
                _area.ShowMenu(tabs.ActivePanel, tabs, new Vector2(menuButton.worldBound.xMin, menuButton.worldBound.yMax));
            _tabBar.Add(menuButton);
            _tabBar.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == (int)MouseButton.RightMouse)
                    _area.ShowMenu(tabs.ActivePanel, tabs, evt.position);
            });

            _content = new VisualElement();
            _content.AddToClassList("dock-tabs__content");
            Add(_content);

            foreach (var panel in tabs.Panels)
                _content.Add(panel.Content);

            _dropZone = new VisualElement { pickingMode = PickingMode.Ignore };
            _dropZone.AddToClassList("dock-tabs__drop-zone");
            Add(_dropZone);

            RegisterCallback<PointerEnterEvent>(_ => _area.Hover(tabs));
            ShowActive();
        }

        public void ShowActive()
        {
            foreach (var panel in Tabs.Panels)
                panel.Content.style.display = panel == Tabs.ActivePanel ? DisplayStyle.Flex : DisplayStyle.None;

            foreach (var child in _tabBar.Children())
            {
                if (child is Tab tab)
                    tab.EnableInClassList("dock-tabs__tab--selected", tab.Panel == Tabs.ActivePanel);
            }
        }

        public bool CanAccept(object payload)
        {
            if (payload is not DockPanel panel)
                return false;

            var (zone, index) = ZoneAt(this.WorldToLocal(DragSource.PointerPosition));

            // A group split by its only tab would be left empty.
            if (zone != DockZone.Center && panel.Tabs == Tabs && Tabs.Panels.Count == 1)
                return false;

            ShowDropZone(zone, index);
            return true;
        }

        public void Accept(object payload)
        {
            var (zone, index) = ZoneAt(this.WorldToLocal(DragSource.PointerPosition));
            _area.Move((DockPanel)payload, Tabs, zone, index);
        }

        // Over the tab bar, the tab goes among the tabs, before the first one whose middle is right of the pointer.
        // Over the content, near an edge it splits the group, elsewhere it goes last among the tabs.
        private (DockZone zone, int index) ZoneAt(Vector2 local)
        {
            if (local.y < _content.layout.y)
            {
                var index = 0;

                foreach (var child in _tabBar.Children())
                {
                    if (child is Tab && child.layout.center.x < local.x)
                        index++;
                }

                return (DockZone.Center, index);
            }

            var rect = _content.layout;
            var x = (local.x - rect.x) / rect.width;
            var y = (local.y - rect.y) / rect.height;
            var nearest = Mathf.Min(Mathf.Min(x, 1 - x), Mathf.Min(y, 1 - y));

            if (nearest > EdgeRatio)
                return (DockZone.Center, Tabs.Panels.Count);
            if (nearest == x)
                return (DockZone.Left, 0);
            if (nearest == 1 - x)
                return (DockZone.Right, 0);
            return nearest == y ? (DockZone.Top, 0) : (DockZone.Bottom, 0);
        }

        private void ShowDropZone(DockZone zone, int index)
        {
            var rect = _content.layout;

            if (zone == DockZone.Center && index < Tabs.Panels.Count && _tabBar.childCount > 0)
            {
                // A line where the tab goes among the tabs.
                var x = index < _tabBar.childCount && _tabBar[index] is Tab tab ? tab.layout.xMin : 0;
                rect = new Rect(x - 1, 0, 3, _tabBar.layout.height);
            }
            else
            {
                rect = zone switch
                {
                    DockZone.Left => new Rect(rect.x, rect.y, rect.width / 2, rect.height),
                    DockZone.Right => new Rect(rect.center.x, rect.y, rect.width / 2, rect.height),
                    DockZone.Top => new Rect(rect.x, rect.y, rect.width, rect.height / 2),
                    DockZone.Bottom => new Rect(rect.x, rect.center.y, rect.width, rect.height / 2),
                    _ => rect
                };
            }

            _dropZone.style.left = rect.x;
            _dropZone.style.top = rect.y;
            _dropZone.style.width = rect.width;
            _dropZone.style.height = rect.height;
        }

        // Selects its panel when clicked, or hovered by a drag so that it can be dropped in the panel. Dragged, it
        // moves the panel.
        private sealed class Tab : Button, IDragHoverTarget
        {
            public DockPanel Panel { get; }

            private readonly DockTabsView _view;

            public Tab(DockTabsView view, DockPanel panel)
            {
                _view = view;
                Panel = panel;
                AddToClassList("dock-tabs__tab");
                clicked += DragEnter;

                if (panel.Icon != null)
                {
                    var icon = new VisualElement { pickingMode = PickingMode.Ignore };
                    icon.AddToClassList("dock-tabs__tab-icon");
                    icon.style.backgroundImage = Resources.Load<Texture2D>(panel.Icon);
                    Add(icon);
                }

                Add(new Label(panel.Title) { pickingMode = PickingMode.Ignore });

                if (panel.Lockable)
                    Add(MakeLockToggle(panel));

                RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (evt.button != (int)MouseButton.RightMouse)
                        return;

                    view._area.ShowMenu(panel, view.Tabs, evt.position);
                    evt.StopPropagation();
                });

                this.AddManipulator(new DragSource(() => panel, _ => panel.Title));
            }

            public void DragEnter()
            {
                if (_view.Tabs.ActivePanel != Panel)
                    _view._area.Select(Panel);
            }

            private static VisualElement MakeLockToggle(DockPanel panel)
            {
                var toggle = new Button { tooltip = "Lock: keep showing the object inspected" };
                toggle.AddToClassList("dock-tabs__lock");
                toggle.EnableInClassList("dock-tabs__lock--locked", panel.Locked);
                toggle.clicked += () =>
                {
                    panel.Locked = !panel.Locked;
                    toggle.EnableInClassList("dock-tabs__lock--locked", panel.Locked);
                };

                // The click locks, without selecting the tab first.
                toggle.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
                return toggle;
            }
        }
    }
}
