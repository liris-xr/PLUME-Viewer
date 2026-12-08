using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element.Docking
{
    /// <summary>
    /// A tab of a <see cref="DockArea"/>, like an editor window of Unity: its content is shown in a group of tabs,
    /// from which the user can move it, close it, or lock it when it is <see cref="Lockable"/>.
    /// </summary>
    public sealed class DockPanel
    {
        public DockPanel(string kind, VisualElement content)
        {
            Kind = kind;
            Title = kind;
            Content = content;
        }

        /// <summary>What the panel is, e.g. "Hierarchy", to create one again from the saved layout.</summary>
        public string Kind { get; }

        /// <summary>Shown in the tab, updated there as it changes.</summary>
        public string Title
        {
            get => _title;
            set
            {
                if (_title == value)
                    return;

                _title = value;
                titleChanged?.Invoke();
            }
        }

        /// <summary>The tooltip of the tab, e.g. the title in full; null for none.</summary>
        public string Tooltip
        {
            get => _tooltip;
            set
            {
                if (_tooltip == value)
                    return;

                _tooltip = value;
                titleChanged?.Invoke();
            }
        }

        /// <summary>Raised when the title or its tooltip change.</summary>
        public event Action titleChanged;

        /// <summary>Resource path of the tab icon, e.g. "UI/Images/Dark/inspector", or null.</summary>
        public string Icon { get; set; }

        public VisualElement Content { get; }

        /// <summary>Shows a padlock in the tab, like the Unity inspector.</summary>
        public bool Lockable { get; set; }

        public bool Locked
        {
            get => _locked;
            set
            {
                if (_locked == value)
                    return;

                _locked = value;
                lockChanged?.Invoke(value);
            }
        }

        public event Action<bool> lockChanged;

        /// <summary>
        /// State saved with the layout and given back to <see cref="IDockPanelFactory.Create"/>, e.g. the camera of a
        /// preview; null when there is none.
        /// </summary>
        public Func<string> SaveState { get; set; }

        internal DockTabs Tabs;

        private bool _locked;
        private string _title;
        private string _tooltip;
    }

    /// <summary>A kind of panel the user can add to a <see cref="DockArea"/>.</summary>
    public sealed class DockPanelKind
    {
        public string Name;

        /// <summary>Shown in the Add Tab menu and the tabs of the kind, e.g. a name for users while
        /// <see cref="Name"/> stays the one saved layouts know; <see cref="Name"/> when null.</summary>
        public string Title;

        /// <summary>Resource path of the icon, e.g. "UI/Images/Dark/inspector".</summary>
        public string Icon;

        /// <summary>
        /// Family of the kind, e.g. "Analysis": its kinds share a submenu of the menus of panels, and open beside one
        /// another. Null for a kind of its own, whose panels open beside one another, e.g. previews.
        /// </summary>
        public string Family;

        /// <summary>Several panels of the kind can be open at once, e.g. previews.</summary>
        public bool Multiple;

        /// <summary>
        /// The dock scrolls the panels of the kind vertically, for content without scrolling of its own, e.g. a form.
        /// Other panels scroll their lists themselves, keeping their toolbars in view.
        /// </summary>
        public bool Scrollable;
    }

    /// <summary>Creates the panels of a <see cref="DockArea"/>, and takes them back once closed.</summary>
    public interface IDockPanelFactory
    {
        IReadOnlyList<DockPanelKind> Kinds { get; }

        /// <param name="state">The panel's <see cref="DockPanel.SaveState"/> of a saved layout, or null.</param>
        /// <returns>The panel, or null when it cannot be created.</returns>
        DockPanel Create(string kind, string state);

        void Release(DockPanel panel);
    }

    /// <summary>Node of the layout of a <see cref="DockArea"/>: a group of tabs, or a split in two.</summary>
    public abstract class DockNode
    {
    }

    /// <summary>Two nodes side by side, or one above the other, resized by dragging the line between them.</summary>
    public sealed class DockSplit : DockNode
    {
        public DockSplit(bool vertical, int fixedIndex, float fixedSize, DockNode first, DockNode second)
        {
            Vertical = vertical;
            FixedIndex = fixedIndex;
            FixedSize = fixedSize;
            First = first;
            Second = second;
        }

        /// <summary>One above the other.</summary>
        public bool Vertical { get; }

        /// <summary>Index of the node keeping its size when the area is resized: 0 for the first, 1 for the second.
        /// </summary>
        public int FixedIndex { get; }

        /// <summary>Width, or height when <see cref="Vertical"/>, of the fixed node.</summary>
        public float FixedSize { get; internal set; }

        public DockNode First { get; internal set; }
        public DockNode Second { get; internal set; }
    }

    /// <summary>A group of tabs in a window of its own, over the docked ones, like an undocked editor window.</summary>
    public sealed class DockFloat
    {
        public DockFloat(DockTabs tabs, Rect rect)
        {
            Tabs = tabs;
            Rect = rect;
        }

        public DockTabs Tabs { get; }

        /// <summary>Position and size in the dock area.</summary>
        public Rect Rect { get; internal set; }
    }

    /// <summary>Panels shown one at a time, chosen with their tabs.</summary>
    public sealed class DockTabs : DockNode
    {
        public DockTabs(params DockPanel[] panels)
        {
            foreach (var panel in panels)
                Add(panel, Panels.Count);
        }

        public List<DockPanel> Panels { get; } = new();

        public int Active { get; set; }

        public DockPanel ActivePanel => Panels.Count > 0 ? Panels[Mathf.Clamp(Active, 0, Panels.Count - 1)] : null;

        internal void Add(DockPanel panel, int index)
        {
            panel.Tabs = this;
            Panels.Insert(Mathf.Clamp(index, 0, Panels.Count), panel);
            Active = Panels.IndexOf(panel);
        }

        internal void Remove(DockPanel panel)
        {
            var wasActive = ActivePanel == panel;
            var index = Panels.IndexOf(panel);
            Panels.Remove(panel);
            panel.Tabs = null;

            if (wasActive || index < Active)
                Active = Mathf.Clamp(Active - (index < Active ? 1 : 0), 0, Mathf.Max(0, Panels.Count - 1));
        }
    }
}
