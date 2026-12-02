using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element.Docking
{
    /// <summary>Where a dragged tab goes in a group: among its tabs, or beside it, splitting it.</summary>
    public enum DockZone
    {
        Center,
        Left,
        Right,
        Top,
        Bottom
    }

    /// <summary>
    /// Panels laid out in groups of tabs and splits, like the windows of the Unity editor: tabs are dragged to
    /// another group or beside one, panels are added and closed from the tabs' menu (right click), a group is
    /// maximized with Shift+Space, and the layout is saved between sessions.
    /// </summary>
    public class DockArea : VisualElement
    {
        private const string StyleSheetPath = "UI/Styles/dock";

        public DockNode Root { get; private set; }

        private IDockPanelFactory _factory;
        private Func<IDockPanelFactory, DockNode> _defaultLayout;
        private string _prefsKey;
        private DockTabs _maximized;
        private DockTabs _hovered;
        private IVisualElementScheduledItem _save;

        public DockArea()
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("dock-area");
            RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        /// <summary>Lays out the panels as saved, or as <paramref name="defaultLayout"/> without a valid save.</summary>
        /// <param name="prefsKey">PlayerPrefs key under which the layout is saved.</param>
        public void Initialize(IDockPanelFactory factory, Func<IDockPanelFactory, DockNode> defaultLayout,
            string prefsKey)
        {
            _factory = factory;
            _defaultLayout = defaultLayout;
            _prefsKey = prefsKey;

            DockNode saved = null;

            try
            {
                saved = DockLayoutSerializer.Read(PlayerPrefs.GetString(prefsKey, ""), factory);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Ignoring the saved layout, which cannot be read: {e.Message}");
            }

            Root = saved ?? defaultLayout(factory);
            Rebuild();
        }

        public IEnumerable<DockPanel> Panels => AllTabs(Root).SelectMany(tabs => tabs.Panels);

        public void ResetLayout()
        {
            foreach (var panel in Panels.ToList())
                _factory.Release(panel);

            _maximized = null;
            Root = _defaultLayout(_factory);
            Changed();
        }

        public void AddPanel(string kind, DockTabs tabs)
        {
            if (!CanAdd(kind) || _factory.Create(kind, null) is not { } panel)
                return;

            tabs.Add(panel, tabs.Panels.Count);
            Changed();
        }

        public void Close(DockPanel panel)
        {
            var tabs = panel.Tabs;
            tabs.Remove(panel);
            _factory.Release(panel);
            RemoveIfEmpty(tabs);
            Changed();
        }

        public void Select(DockPanel panel)
        {
            panel.Tabs.Active = panel.Tabs.Panels.IndexOf(panel);
            // In place: rebuilding would detach the panels, ending a drag hovering the tab.
            this.Query<DockTabsView>().Where(view => view.Tabs == panel.Tabs).First()?.ShowActive();
            ScheduleSave();
        }

        /// <param name="index">Index among the tabs of <paramref name="target"/>, for <see cref="DockZone.Center"/>.
        /// </param>
        public void Move(DockPanel panel, DockTabs target, DockZone zone, int index)
        {
            var source = panel.Tabs;

            if (zone == DockZone.Center)
            {
                // Moving a tab to the right of itself: its index once taken out is one less.
                if (source == target && index > source.Panels.IndexOf(panel))
                    index--;

                source.Remove(panel);
                target.Add(panel, index);
            }
            else
            {
                source.Remove(panel);
                var vertical = zone is DockZone.Top or DockZone.Bottom;
                var before = zone is DockZone.Left or DockZone.Top;
                var added = new DockTabs(panel);
                var size = SizeOf(target, vertical) / 2;
                Replace(target, before
                    ? new DockSplit(vertical, 0, size, added, target)
                    : new DockSplit(vertical, 1, size, target, added));
            }

            if (source != target)
                RemoveIfEmpty(source);

            Changed();
        }

        public void ToggleMaximize(DockTabs tabs)
        {
            _maximized = _maximized == tabs ? null : tabs;
            Rebuild();
        }

        public bool IsMaximized(DockTabs tabs)
        {
            return _maximized == tabs;
        }

        internal void ShowMenu(DockPanel panel, DockTabs tabs, Vector2 position)
        {
            var menu = new PopupMenu();
            var addTab = menu.AddSubmenu("Add Tab");

            foreach (var kind in _factory.Kinds)
                addTab.AddItem(kind.Name, false, () => AddPanel(kind.Name, tabs), CanAdd(kind.Name));

            if (panel != null)
            {
                menu.AddItem("Close Tab", false, () => Close(panel));

                if (panel.Lockable)
                    menu.AddItem("Lock", panel.Locked, () => panel.Locked = !panel.Locked);
            }

            menu.AddSeparator();
            menu.AddItem("Maximize", IsMaximized(tabs), () => ToggleMaximize(tabs));
            menu.AddItem("Reset Layout", false, ResetLayout);
            menu.Show(this, position);
        }

        internal void Hover(DockTabs tabs)
        {
            _hovered = tabs;
        }

        /// <summary>Saves the layout soon, e.g. once the state of a panel (<see cref="DockPanel.SaveState"/>)
        /// changed.</summary>
        public void RequestSave()
        {
            ScheduleSave();
        }

        // A split's size is changed by dragging, which needs no rebuild.
        internal void SizeChanged()
        {
            ScheduleSave();
        }

        private bool CanAdd(string kind)
        {
            var multiple = _factory.Kinds.FirstOrDefault(k => k.Name == kind)?.Multiple ?? false;
            return multiple || Panels.All(panel => panel.Kind != kind);
        }

        private void Changed()
        {
            if (_maximized != null && !AllTabs(Root).Contains(_maximized))
                _maximized = null;

            Rebuild();
            ScheduleSave();
        }

        private void ScheduleSave()
        {
            _save?.Pause();
            _save = schedule.Execute(() =>
            {
                PlayerPrefs.SetString(_prefsKey, DockLayoutSerializer.Write(Root));
                PlayerPrefs.Save();
            }).StartingIn(500);
        }

        private void Rebuild()
        {
            Clear();
            Add(Build(_maximized ?? Root));
        }

        private VisualElement Build(DockNode node)
        {
            if (node is DockTabs tabs)
                return new DockTabsView(this, tabs);

            var split = (DockSplit)node;
            var view = new TwoPaneSplitView(split.FixedIndex, split.FixedSize,
                split.Vertical ? TwoPaneSplitViewOrientation.Vertical : TwoPaneSplitViewOrientation.Horizontal);
            view.AddToClassList("dock-split");
            view.Add(Build(split.First));
            view.Add(Build(split.Second));

            // Remembers the size the user drags the split to.
            var fixedView = view[split.FixedIndex];
            fixedView.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                var size = split.Vertical ? evt.newRect.height : evt.newRect.width;

                if (size > 0 && !Mathf.Approximately(size, split.FixedSize))
                {
                    split.FixedSize = size;
                    SizeChanged();
                }
            });

            return view;
        }

        private float SizeOf(DockNode node, bool vertical)
        {
            var view = this.Query<DockTabsView>().Where(v => v.Tabs == node).First();
            var size = view == null ? 0 : vertical ? view.layout.height : view.layout.width;
            return size > 0 ? size : 200;
        }

        private void RemoveIfEmpty(DockTabs tabs)
        {
            // The last group stays, empty, for panels to be added to it from its menu.
            if (tabs.Panels.Count > 0 || tabs == Root)
                return;

            var parent = ParentOf(tabs);
            Replace(parent, parent.First == tabs ? parent.Second : parent.First);
        }

        private void Replace(DockNode node, DockNode replacement)
        {
            if (node == Root)
            {
                Root = replacement;
                return;
            }

            var parent = ParentOf(node);

            if (parent.First == node)
                parent.First = replacement;
            else
                parent.Second = replacement;
        }

        private DockSplit ParentOf(DockNode node)
        {
            return AllNodes(Root).OfType<DockSplit>().First(split => split.First == node || split.Second == node);
        }

        private static IEnumerable<DockNode> AllNodes(DockNode node)
        {
            yield return node;

            if (node is not DockSplit split)
                yield break;

            foreach (var child in AllNodes(split.First).Concat(AllNodes(split.Second)))
                yield return child;
        }

        private static IEnumerable<DockTabs> AllTabs(DockNode node)
        {
            return AllNodes(node).OfType<DockTabs>();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Space || !evt.shiftKey || _hovered == null)
                return;

            ToggleMaximize(_hovered);
            evt.StopPropagation();
        }
    }
}
