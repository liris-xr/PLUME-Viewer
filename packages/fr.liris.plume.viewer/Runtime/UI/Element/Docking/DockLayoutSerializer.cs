using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.UI.Element.Docking
{
    /// <summary>Saves a layout of a <see cref="DockArea"/> as JSON, and reads it back.</summary>
    internal static class DockLayoutSerializer
    {
        // Bumped when a saved layout can no longer be read as is.
        private const int Version = 1;

        [Serializable]
        private sealed class LayoutData
        {
            public int version;
            public List<NodeData> nodes = new();
        }

        // JsonUtility does not serialize trees, so nodes are a list in which a split refers to its children by index;
        // the root is the first.
        [Serializable]
        private sealed class NodeData
        {
            public bool split;
            public bool vertical;
            public int fixedIndex;
            public float fixedSize;
            public int first;
            public int second;
            public int active;
            public List<PanelData> panels = new();
        }

        [Serializable]
        private sealed class PanelData
        {
            public string kind;
            public string state;
            public bool locked;
        }

        public static string Write(DockNode root)
        {
            var layout = new LayoutData { version = Version };
            Add(layout.nodes, root);
            return JsonUtility.ToJson(layout);
        }

        /// <returns>The layout, or null when there is none or it is of another version.</returns>
        public static DockNode Read(string json, IDockPanelFactory factory)
        {
            if (string.IsNullOrEmpty(json))
                return null;

            var layout = JsonUtility.FromJson<LayoutData>(json);

            if (layout == null || layout.version != Version || layout.nodes.Count == 0)
                return null;

            var opened = new HashSet<string>();
            return Prune(Read(layout.nodes, 0, factory, opened), true);
        }

        private static int Add(List<NodeData> nodes, DockNode node)
        {
            var data = new NodeData();
            nodes.Add(data);
            var index = nodes.Count - 1;

            if (node is DockSplit split)
            {
                data.split = true;
                data.vertical = split.Vertical;
                data.fixedIndex = split.FixedIndex;
                data.fixedSize = split.FixedSize;
                data.first = Add(nodes, split.First);
                data.second = Add(nodes, split.Second);
            }
            else
            {
                var tabs = (DockTabs)node;
                data.active = tabs.Active;
                data.panels = tabs.Panels.Select(panel => new PanelData
                    { kind = panel.Kind, state = panel.SaveState?.Invoke(), locked = panel.Locked }).ToList();
            }

            return index;
        }

        private static DockNode Read(List<NodeData> nodes, int index, IDockPanelFactory factory,
            HashSet<string> opened)
        {
            var data = nodes[index];

            if (data.split)
            {
                return new DockSplit(data.vertical, data.fixedIndex, data.fixedSize,
                    Read(nodes, data.first, factory, opened), Read(nodes, data.second, factory, opened));
            }

            var tabs = new DockTabs();

            foreach (var panelData in data.panels)
            {
                var kind = factory.Kinds.FirstOrDefault(k => k.Name == panelData.kind);

                // A kind removed since, or a panel of a single instance already open.
                if (kind == null || (!kind.Multiple && !opened.Add(kind.Name)))
                    continue;

                if (factory.Create(panelData.kind, panelData.state) is not { } panel)
                    continue;

                panel.Locked = panelData.locked;
                tabs.Add(panel, tabs.Panels.Count);
            }

            tabs.Active = Mathf.Clamp(data.active, 0, Mathf.Max(0, tabs.Panels.Count - 1));
            return tabs;
        }

        // Groups left empty (e.g. of a removed kind) are removed, except a single root group.
        private static DockNode Prune(DockNode node, bool isRoot)
        {
            if (node is DockTabs tabs)
                return tabs.Panels.Count > 0 || isRoot ? tabs : null;

            var split = (DockSplit)node;
            var first = Prune(split.First, false);
            var second = Prune(split.Second, false);

            if (first != null && second != null)
            {
                split.First = first;
                split.Second = second;
                return split;
            }

            return first ?? second ?? (isRoot ? new DockTabs() : null);
        }
    }
}
