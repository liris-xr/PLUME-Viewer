using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element.Docking
{
    /// <summary>
    /// Shows a <see cref="DockTabs"/>: its tabs and the active panel. A tab dragged over it goes where
    /// <see cref="DockArea.DropAt"/> says, shown meanwhile by the area.
    /// </summary>
    internal sealed class DockTabsView : VisualElement, IDropTarget, IDropFeedback
    {
        public DockTabs Tabs { get; }

        public VisualElement TabBar { get; }

        public VisualElement Content { get; }

        private readonly DockArea _area;

        // What shows each panel in the group: its content, or the scroll view around it.
        private readonly Dictionary<DockPanel, VisualElement> _hosts = new();

        public DockTabsView(DockArea area, DockTabs tabs)
        {
            _area = area;
            Tabs = tabs;
            AddToClassList("dock-tabs");

            TabBar = new VisualElement();
            TabBar.AddToClassList("dock-tabs__tab-bar");
            Add(TabBar);

            foreach (var panel in tabs.Panels)
                TabBar.Add(new Tab(this, panel));

            TabBar.Add(new VisualElement { pickingMode = PickingMode.Ignore, style = { flexGrow = 1 } });

            var menuButton = new Button { tooltip = "Add, close or lock tabs" };
            menuButton.AddToClassList("dock-tabs__menu-button");
            menuButton.clicked += () => _area.ShowMenu(tabs.ActivePanel, tabs,
                new Vector2(menuButton.worldBound.xMin, menuButton.worldBound.yMax));
            TabBar.Add(menuButton);
            TabBar.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == (int)MouseButton.RightMouse)
                    _area.ShowMenu(tabs.ActivePanel, tabs, evt.position);
            });

            Content = new VisualElement();
            Content.AddToClassList("dock-tabs__content");
            Add(Content);

            foreach (var panel in tabs.Panels)
            {
                var host = panel.Content;

                if (area.IsScrollable(panel.Kind))
                {
                    // Vertical only: the content is as wide as the group, its long texts cut short.
                    var scroll = new ScrollView(ScrollViewMode.Vertical)
                        { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
                    scroll.AddToClassList("dock-tabs__scroll");
                    panel.Content.style.display = DisplayStyle.Flex;
                    scroll.Add(panel.Content);
                    host = scroll;
                }

                _hosts[panel] = host;
                Content.Add(host);
            }

            RegisterCallback<PointerEnterEvent>(_ => _area.Hover(tabs));

            // The group with the focus shows its active tab highlighted, like the focused editor window.
            RegisterCallback<FocusInEvent>(_ => AddToClassList("dock-tabs--focused"));
            RegisterCallback<FocusOutEvent>(_ => RemoveFromClassList("dock-tabs--focused"));
            ShowActive();
        }

        public IEnumerable<Rect> TabWorldBounds()
        {
            return TabBar.Children().OfType<Tab>().Select(tab => tab.worldBound);
        }

        public void ShowActive()
        {
            foreach (var panel in Tabs.Panels)
                _hosts[panel].style.display = panel == Tabs.ActivePanel ? DisplayStyle.Flex : DisplayStyle.None;

            foreach (var tab in TabBar.Children().OfType<Tab>())
                tab.EnableInClassList("dock-tabs__tab--selected", tab.Panel == Tabs.ActivePanel);
        }

        public bool CanAccept(object payload)
        {
            if (payload is not DockPanel panel)
                return false;

            _area.ShowPreview(_area.DropAt(this, panel, DragSource.PointerPosition));
            return true;
        }

        public void Accept(object payload)
        {
            var panel = (DockPanel)payload;
            _area.Drop(panel, _area.DropAt(this, panel, DragSource.PointerPosition));
        }

        public void DragExit()
        {
            _area.HidePreview();
        }

        // Selects its panel when clicked, or hovered by a drag so that it can be dropped in the panel; maximizes the
        // group when double-clicked. Dragged, it moves the panel.
        private sealed class Tab : Button, IDragHoverTarget
        {
            public DockPanel Panel { get; }

            // A double click is two quick, still clicks close to each other: not a click then a drag of the tab.
            private const float DoubleClickSeconds = 0.3f;
            private const float DoubleClickPixels = 4;

            private readonly DockTabsView _view;
            private Vector2 _pressPosition;
            private Vector2 _lastClickPosition;
            private float _lastClickTime = float.NegativeInfinity;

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

                var title = new Label(panel.Title) { pickingMode = PickingMode.Ignore }.AsWritten();
                Add(title);
                tooltip = panel.Tooltip;
                // Only while shown: the tabs are built again whenever the layout changes.
                void OnTitleChanged()
                {
                    title.text = panel.Title;
                    tooltip = panel.Tooltip;
                }
                RegisterCallback<AttachToPanelEvent>(_ => panel.titleChanged += OnTitleChanged);
                RegisterCallback<DetachFromPanelEvent>(_ => panel.titleChanged -= OnTitleChanged);

                RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button == (int)MouseButton.LeftMouse)
                        _pressPosition = evt.position;
                }, TrickleDown.TrickleDown);
                RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (evt.button == (int)MouseButton.LeftMouse)
                        OnLeftClickReleased(evt.position);
                }, TrickleDown.TrickleDown);

                RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (evt.button != (int)MouseButton.RightMouse)
                        return;

                    view._area.ShowMenu(panel, view.Tabs, evt.position);
                    evt.StopPropagation();
                });

                this.AddManipulator(new DragSource(() => panel, _ => panel.Title, StyleGhost));
            }

            private void OnLeftClickReleased(Vector2 position)
            {
                if (Vector2.Distance(position, _pressPosition) > DoubleClickPixels)
                    return;

                var now = Time.realtimeSinceStartup;

                if (now - _lastClickTime <= DoubleClickSeconds &&
                    Vector2.Distance(position, _lastClickPosition) <= DoubleClickPixels)
                {
                    _lastClickTime = float.NegativeInfinity;
                    _view._area.ToggleMaximize(_view.Tabs);
                    return;
                }

                _lastClickTime = now;
                _lastClickPosition = position;
            }

            public void DragEnter()
            {
                if (_view.Tabs.ActivePanel != Panel)
                    _view._area.Select(Panel);
            }

            // Like the tab itself, taken away from its bar.
            private static void StyleGhost(VisualElement ghost)
            {
                var border = new Color(0.1f, 0.1f, 0.1f);
                ghost.style.backgroundColor = new Color(0.22f, 0.22f, 0.22f, 0.95f);
                ghost.style.borderTopColor = new Color(58 / 255f, 121 / 255f, 187 / 255f);
                ghost.style.borderTopWidth = 2;
                ghost.style.borderLeftColor = ghost.style.borderRightColor = ghost.style.borderBottomColor = border;
                ghost.style.borderTopLeftRadius = ghost.style.borderTopRightRadius = 3;
                ghost.style.borderBottomLeftRadius = ghost.style.borderBottomRightRadius = 0;
                ghost.style.paddingLeft = ghost.style.paddingRight = 10;
                ghost.style.paddingTop = ghost.style.paddingBottom = 3;
                ghost.style.unityFontStyleAndWeight = FontStyle.Bold;
            }
        }
    }
}
