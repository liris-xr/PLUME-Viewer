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
                Content.Add(panel.Content);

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
                panel.Content.style.display = panel == Tabs.ActivePanel ? DisplayStyle.Flex : DisplayStyle.None;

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

                RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button == (int)MouseButton.LeftMouse && evt.clickCount == 2)
                        view._area.ToggleMaximize(view.Tabs);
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
