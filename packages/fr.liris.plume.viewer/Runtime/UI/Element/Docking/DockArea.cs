using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element.Docking
{
    /// <summary>Where a dragged tab goes, like in the Unity editor.</summary>
    public enum DockZone
    {
        /// <summary>Among the tabs of a group.</summary>
        Tabs,

        /// <summary>Beside a group, splitting it.</summary>
        Left,
        Right,
        Top,
        Bottom,

        /// <summary>Along a whole edge of the dock area.</summary>
        AreaLeft,
        AreaRight,
        AreaTop,
        AreaBottom,

        /// <summary>In a floating window.</summary>
        Float
    }

    /// <summary>Where a dragged tab would go, and the area it would take there.</summary>
    internal readonly struct DockDrop
    {
        public readonly DockZone Zone;
        public readonly DockTabs Target;
        public readonly int Index;

        /// <summary>Area the panel would take, in panel space; for <see cref="DockZone.Tabs"/>, a line where the tab
        /// goes among the tabs.</summary>
        public readonly Rect Preview;

        public DockDrop(DockZone zone, DockTabs target, int index, Rect preview)
        {
            Zone = zone;
            Target = target;
            Index = index;
            Preview = preview;
        }
    }

    /// <summary>
    /// Panels laid out like the windows of the Unity editor: in groups of tabs split side by side, and in floating
    /// windows. A tab dragged onto a tab bar goes among its tabs, near the edges of a group splits it, near the edges of
    /// the area docks along them, and anywhere else floats; the area it would take is shown meanwhile. Panels are added
    /// and closed from the tabs' menu (right click), a group is maximized with a double click on a tab or Shift+Space,
    /// and the layout is saved between sessions.
    /// </summary>
    public class DockArea : VisualElement
    {
        private const string StyleSheetPath = "UI/Styles/dock";

        // Distance from an edge of the area, in pixels, within which a tab docks along it (tab bars excepted).
        private const float AreaEdgeDistance = 12;

        // Part of the width or height of a group, near an edge, where a tab splits it.
        private const float GroupEdgeRatio = 0.25f;

        private static readonly Vector2 FloatSize = new(420, 320);

        public DockNode Root { get; private set; }

        public IReadOnlyList<DockFloat> Floats => _floats;

        private readonly List<DockFloat> _floats = new();
        private readonly VisualElement _preview;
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

            _preview = new VisualElement { pickingMode = PickingMode.Ignore };
            _preview.AddToClassList("dock-area__preview");
        }

        /// <summary>Lays out the panels as saved, or as <paramref name="defaultLayout"/> without a valid save.</summary>
        /// <param name="prefsKey">PlayerPrefs key under which the layout is saved.</param>
        public void Initialize(IDockPanelFactory factory, Func<IDockPanelFactory, DockNode> defaultLayout,
            string prefsKey)
        {
            _factory = factory;
            _defaultLayout = defaultLayout;
            _prefsKey = prefsKey;

            (DockNode root, List<DockFloat> floats) saved = (null, null);

            try
            {
                saved = DockLayoutSerializer.Read(PlayerPrefs.GetString(prefsKey, ""), factory);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Ignoring the saved layout, which cannot be read: {e.Message}");
            }

            Root = saved.root ?? defaultLayout(factory);

            if (saved.root != null)
                _floats.AddRange(saved.floats);

            Rebuild();
        }

        public IEnumerable<DockPanel> Panels => AllTabs().SelectMany(tabs => tabs.Panels);

        public void ResetLayout()
        {
            foreach (var panel in Panels.ToList())
                _factory.Release(panel);

            _maximized = null;
            _floats.Clear();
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

        /// <summary>
        /// Brings forward the panel of <paramref name="kind"/> if it is single and open, else opens a new one as the
        /// active tab of the group of a panel of its family, else of a panel of <paramref name="besideKind"/>, else in
        /// a floating window in the middle of the area.
        /// </summary>
        public void Open(string kind, string besideKind)
        {
            if (!CanAdd(kind))
            {
                Select(Panels.First(panel => panel.Kind == kind));
                return;
            }

            if (_factory.Create(kind, null) is not { } created)
                return;

            var family = FamilyOf(kind);
            var tabs = (Panels.FirstOrDefault(panel => FamilyOf(panel.Kind) == family) ??
                        Panels.FirstOrDefault(panel => panel.Kind == besideKind))?.Tabs;

            if (tabs != null)
            {
                tabs.Add(created, tabs.Panels.Count);
                tabs.Active = tabs.Panels.Count - 1;
            }
            else
            {
                var size = Vector2.Min(FloatSize, contentRect.size);
                _floats.Add(new DockFloat(new DockTabs(created), new Rect(contentRect.center - size / 2, size)));
            }

            Changed();
        }

        private string FamilyOf(string kind)
        {
            return _factory.Kinds.FirstOrDefault(k => k.Name == kind)?.Family ?? kind;
        }

        /// <summary>Lists the kinds of panels in <paramref name="menu"/>, in their order, those of a
        /// <see cref="DockPanelKind.Family"/> in its submenu.</summary>
        /// <param name="chosen">Called with the name of the kind chosen.</param>
        /// <param name="enabled">Whether a kind can be chosen, by its name; all when null.</param>
        public void AddPanelItems(PopupMenu menu, Action<string> chosen, Func<string, bool> enabled = null)
        {
            var submenus = new Dictionary<string, PopupMenu>();

            foreach (var kind in _factory.Kinds)
            {
                var parent = kind.Family == null ? menu
                    : submenus.TryGetValue(kind.Family, out var submenu) ? submenu
                    : submenus[kind.Family] = menu.AddSubmenu(kind.Family);
                parent.AddItem(kind.Title ?? kind.Name, false, () => chosen(kind.Name),
                    enabled?.Invoke(kind.Name) ?? true);
            }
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

        public void ToggleMaximize(DockTabs tabs)
        {
            // A floating window is as large as the user makes it.
            if (IsFloating(tabs))
                return;

            _maximized = _maximized == tabs ? null : tabs;
            Rebuild();
        }

        public bool IsMaximized(DockTabs tabs)
        {
            return _maximized == tabs;
        }

        /// <summary>Saves the layout soon, e.g. once the state of a panel (<see cref="DockPanel.SaveState"/>)
        /// changed.</summary>
        public void RequestSave()
        {
            ScheduleSave();
        }

        internal bool IsFloating(DockTabs tabs)
        {
            return _floats.Any(f => f.Tabs == tabs);
        }

        /// <summary>Where <paramref name="panel"/> would go if dropped at <paramref name="position"/> over
        /// <paramref name="view"/>, in panel space.</summary>
        internal DockDrop DropAt(DockTabsView view, DockPanel panel, Vector2 position)
        {
            var area = worldBound;
            var floating = IsFloating(view.Tabs);
            var alone = panel.Tabs == view.Tabs && view.Tabs.Panels.Count == 1;

            // Among the tabs, before the first one whose middle is right of the pointer.
            var tabBar = view.TabBar.worldBound;

            if (tabBar.Contains(position))
            {
                var tabs = view.TabWorldBounds().ToList();
                var index = tabs.Count(tab => tab.center.x < position.x);
                var x = index < tabs.Count ? tabs[index].xMin : tabs.Count > 0 ? tabs[^1].xMax : tabBar.xMin;
                return new DockDrop(DockZone.Tabs, view.Tabs, index, new Rect(x - 1, tabBar.yMin, 3, tabBar.height));
            }

            // Along an edge of the whole area, when docked groups show.
            if (_maximized == null && !floating)
            {
                var size = new Vector2(Mathf.Clamp(area.width / 4, 180, 380), Mathf.Clamp(area.height / 4, 150, 320));

                if (position.x - area.xMin < AreaEdgeDistance)
                    return new DockDrop(DockZone.AreaLeft, null, 0,
                        new Rect(area.xMin, area.yMin, size.x, area.height));
                if (area.xMax - position.x < AreaEdgeDistance)
                    return new DockDrop(DockZone.AreaRight, null, 0,
                        new Rect(area.xMax - size.x, area.yMin, size.x, area.height));
                if (position.y - area.yMin < AreaEdgeDistance)
                    return new DockDrop(DockZone.AreaTop, null, 0,
                        new Rect(area.xMin, area.yMin, area.width, size.y));
                if (area.yMax - position.y < AreaEdgeDistance)
                    return new DockDrop(DockZone.AreaBottom, null, 0,
                        new Rect(area.xMin, area.yMax - size.y, area.width, size.y));
            }

            var content = view.Content.worldBound;
            var u = (position.x - content.xMin) / content.width;
            var v = (position.y - content.yMin) / content.height;
            var nearest = Mathf.Min(Mathf.Min(u, 1 - u), Mathf.Min(v, 1 - v));

            // Beside the group, which takes half of it; not for a group split by its only tab, nor a floating one.
            if (nearest < GroupEdgeRatio && !alone && !floating)
            {
                var c = content;

                if (nearest == u)
                    return new DockDrop(DockZone.Left, view.Tabs, 0, new Rect(c.x, c.y, c.width / 2, c.height));
                if (nearest == 1 - u)
                    return new DockDrop(DockZone.Right, view.Tabs, 0,
                        new Rect(c.center.x, c.y, c.width / 2, c.height));
                if (nearest == v)
                    return new DockDrop(DockZone.Top, view.Tabs, 0, new Rect(c.x, c.y, c.width, c.height / 2));
                return new DockDrop(DockZone.Bottom, view.Tabs, 0,
                    new Rect(c.x, c.center.y, c.width, c.height / 2));
            }

            return new DockDrop(DockZone.Float, null, 0, FloatRect(position));
        }

        internal void ShowPreview(DockDrop drop)
        {
            var rect = this.WorldToLocal(drop.Preview);
            _preview.style.left = rect.x;
            _preview.style.top = rect.y;
            _preview.style.width = rect.width;
            _preview.style.height = rect.height;
            _preview.EnableInClassList("dock-area__preview--line", drop.Zone == DockZone.Tabs);
            _preview.style.display = DisplayStyle.Flex;
            _preview.BringToFront();
        }

        internal void HidePreview()
        {
            _preview.style.display = DisplayStyle.None;
        }

        internal void Drop(DockPanel panel, DockDrop drop)
        {
            var source = panel.Tabs;

            if (drop.Zone == DockZone.Tabs)
            {
                var index = drop.Index;

                // Moving a tab to the right of itself: its index once taken out is one less.
                if (source == drop.Target && index > source.Panels.IndexOf(panel))
                    index--;

                source.Remove(panel);
                drop.Target.Add(panel, index);
                RemoveIfEmpty(source);
                Changed();
                return;
            }

            source.Remove(panel);
            var added = new DockTabs(panel);

            switch (drop.Zone)
            {
                case DockZone.Float:
                    RemoveIfEmpty(source);
                    _floats.Add(new DockFloat(added, this.WorldToLocal(drop.Preview)));
                    break;
                case DockZone.AreaLeft or DockZone.AreaRight or DockZone.AreaTop or DockZone.AreaBottom:
                {
                    RemoveIfEmpty(source);
                    var vertical = drop.Zone is DockZone.AreaTop or DockZone.AreaBottom;
                    var size = vertical ? drop.Preview.height : drop.Preview.width;

                    // An empty area is all for the panel.
                    if (Root is DockTabs { Panels: { Count: 0 } })
                        Root = added;
                    else if (drop.Zone is DockZone.AreaLeft or DockZone.AreaTop)
                        Root = new DockSplit(vertical, 0, size, added, Root);
                    else
                        Root = new DockSplit(vertical, 1, size, Root, added);
                    break;
                }
                default:
                {
                    var vertical = drop.Zone is DockZone.Top or DockZone.Bottom;
                    var size = vertical ? drop.Preview.height : drop.Preview.width;
                    Replace(drop.Target, drop.Zone is DockZone.Left or DockZone.Top
                        ? new DockSplit(vertical, 0, size, added, drop.Target)
                        : new DockSplit(vertical, 1, size, drop.Target, added));

                    if (source != drop.Target)
                        RemoveIfEmpty(source);
                    break;
                }
            }

            Changed();
        }

        internal void ShowMenu(DockPanel panel, DockTabs tabs, Vector2 position)
        {
            var menu = new PopupMenu();
            AddPanelItems(menu.AddSubmenu("Add Tab"), kind => AddPanel(kind, tabs), CanAdd);

            if (panel != null)
            {
                menu.AddItem("Close Tab", false, () => Close(panel));

                if (panel.Lockable)
                    menu.AddItem("Lock", panel.Locked, () => panel.Locked = !panel.Locked);
            }

            menu.AddSeparator();

            if (!IsFloating(tabs))
                menu.AddItem("Maximize", IsMaximized(tabs), () => ToggleMaximize(tabs));

            menu.AddItem("Reset Layout", false, ResetLayout);
            menu.Show(this, position);
        }

        internal void Hover(DockTabs tabs)
        {
            _hovered = tabs;
        }

        // Moved or resized by dragging, which needs no rebuild.
        internal void LayoutChanged()
        {
            ScheduleSave();
        }

        private Rect FloatRect(Vector2 position)
        {
            // Under the pointer as if held by its tab, kept inside the area.
            var area = worldBound;
            var size = new Vector2(Mathf.Min(FloatSize.x, area.width), Mathf.Min(FloatSize.y, area.height));
            var x = Mathf.Clamp(position.x - 40, area.xMin, area.xMax - size.x);
            var y = Mathf.Clamp(position.y - 10, area.yMin, area.yMax - size.y);
            return new Rect(x, y, size.x, size.y);
        }

        internal bool IsScrollable(string kind)
        {
            return _factory.Kinds.FirstOrDefault(k => k.Name == kind)?.Scrollable ?? false;
        }

        private bool CanAdd(string kind)
        {
            var multiple = _factory.Kinds.FirstOrDefault(k => k.Name == kind)?.Multiple ?? false;
            return multiple || Panels.All(panel => panel.Kind != kind);
        }

        private void Changed()
        {
            if (_maximized != null && !AllNodes(Root).Contains(_maximized))
                _maximized = null;

            Rebuild();
            ScheduleSave();
        }

        private void ScheduleSave()
        {
            _save?.Pause();
            _save = schedule.Execute(() =>
            {
                PlayerPrefs.SetString(_prefsKey, DockLayoutSerializer.Write(Root, _floats));
                PlayerPrefs.Save();
            }).StartingIn(500);
        }

        private void Rebuild()
        {
            Clear();
            Add(Build(_maximized ?? Root));

            if (_maximized == null)
            {
                foreach (var floating in _floats)
                    Add(new DockFloatView(this, floating));
            }

            Add(_preview);
            HidePreview();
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
                    LayoutChanged();
                }
            });

            return view;
        }

        private void RemoveIfEmpty(DockTabs tabs)
        {
            if (tabs.Panels.Count > 0)
                return;

            // A floating window closes with its last tab.
            if (_floats.RemoveAll(f => f.Tabs == tabs) > 0)
                return;

            // The last docked group stays, empty, for panels to be added to it from its menu.
            if (tabs == Root)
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

        private IEnumerable<DockTabs> AllTabs()
        {
            return AllNodes(Root).OfType<DockTabs>().Concat(_floats.Select(f => f.Tabs));
        }

        private static IEnumerable<DockNode> AllNodes(DockNode node)
        {
            yield return node;

            if (node is not DockSplit split)
                yield break;

            foreach (var child in AllNodes(split.First).Concat(AllNodes(split.Second)))
                yield return child;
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
