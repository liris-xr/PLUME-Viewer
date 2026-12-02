using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>
    /// Pane showing one of its children at a time, chosen with tabs like those of the Unity editor windows. The tabs
    /// are named, and given icons, in the order of the children. TabView only exists since Unity 2023.2.
    /// </summary>
    public class TabbedPaneElement : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<TabbedPaneElement, UxmlTraits>
        {
        }

        [Preserve]
        public new class UxmlTraits : VisualElement.UxmlTraits
        {
            private readonly UxmlStringAttributeDescription _tabs = new() { name = "tabs" };
            private readonly UxmlStringAttributeDescription _icons = new() { name = "icons" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                var pane = (TabbedPaneElement)ve;
                pane.SetTabs(Split(_tabs.GetValueFromBag(bag, cc)), Split(_icons.GetValueFromBag(bag, cc)));
            }

            private static string[] Split(string list)
            {
                return (list ?? "").Split(',').Select(item => item.Trim()).ToArray();
            }
        }

        /// <summary>Raised with the index of the tab selected.</summary>
        public event Action<int> selected;

        public int SelectedIndex { get; private set; }

        private readonly VisualElement _tabBar;
        private readonly VisualElement _content;

        public override VisualElement contentContainer => _content;

        public TabbedPaneElement()
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/tabbed_pane"));
            AddToClassList("tabbed-pane");

            _tabBar = new VisualElement();
            _tabBar.AddToClassList("tabbed-pane__tab-bar");
            hierarchy.Add(_tabBar);

            _content = new VisualElement();
            _content.AddToClassList("tabbed-pane__content");
            hierarchy.Add(_content);

            // The children are only known once the UXML is loaded.
            RegisterCallback<AttachToPanelEvent>(_ => Select(SelectedIndex));
        }

        /// <param name="labels">Label of the tab of each child, in order.</param>
        /// <param name="icons">Resource path of the icon of each tab, e.g. "UI/Images/Dark/inspector", or empty.
        /// </param>
        public void SetTabs(string[] labels, string[] icons)
        {
            _tabBar.Clear();

            for (var i = 0; i < labels.Length; i++)
            {
                var tab = new Tab(this, i);
                tab.AddToClassList("tabbed-pane__tab");

                if (i < icons.Length && icons[i].Length > 0)
                {
                    var icon = new VisualElement();
                    icon.AddToClassList("tabbed-pane__tab-icon");
                    icon.style.backgroundImage = Resources.Load<Texture2D>(icons[i]);
                    tab.Add(icon);
                }

                tab.Add(new Label(labels[i]));
                _tabBar.Add(tab);
            }

            Select(SelectedIndex);
        }

        // Shows its child when clicked, or hovered by a drag, so that it can be dropped in the child.
        private sealed class Tab : Button, IDragHoverTarget
        {
            private readonly TabbedPaneElement _pane;
            private readonly int _index;

            public Tab(TabbedPaneElement pane, int index)
            {
                _pane = pane;
                _index = index;
                clicked += () => _pane.Select(_index);
            }

            public void DragEnter()
            {
                _pane.Select(_index);
            }
        }

        public void Select(int index)
        {
            SelectedIndex = Mathf.Clamp(index, 0, Mathf.Max(0, _content.childCount - 1));

            for (var i = 0; i < _content.childCount; i++)
                _content[i].style.display = i == SelectedIndex ? DisplayStyle.Flex : DisplayStyle.None;

            for (var i = 0; i < _tabBar.childCount; i++)
                _tabBar[i].EnableInClassList("tabbed-pane__tab--selected", i == SelectedIndex);

            selected?.Invoke(SelectedIndex);
        }
    }
}
#pragma warning restore CS0618
