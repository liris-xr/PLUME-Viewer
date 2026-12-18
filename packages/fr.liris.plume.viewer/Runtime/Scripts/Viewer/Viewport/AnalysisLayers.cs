using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>What becomes of a result once generated, without asking.</summary>
    public enum AfterGenerate
    {
        /// <summary>Ask which layers to add it to, or to discard it.</summary>
        Ask,

        /// <summary>Add it to a new layer of its own.</summary>
        NewLayer
    }

    /// <summary>
    /// A named stack of views of results, of any analyses, e.g. a gaze heatmap under its scanpath, that a viewport
    /// shows over its render, from the bottom entry up. Changed through <see cref="AnalysisLayers"/>.
    /// </summary>
    public sealed class AnalysisLayer
    {
        internal readonly List<AnalysisLayerEntry> entries = new();

        internal AnalysisLayer(string name) => Name = name;

        /// <summary>Unique among the layers, e.g. "Eye Gaze 1".</summary>
        public string Name { get; internal set; }

        /// <summary>The bottom one first, drawn first.</summary>
        public IReadOnlyList<AnalysisLayerEntry> Entries => entries;

        public bool Contains(IViewportView view) => IndexOf(view) >= 0;

        internal int IndexOf(IViewportView view) => entries.FindIndex(entry => entry.View == view);
    }

    /// <summary>A view of a result in an <see cref="AnalysisLayer"/>, shown or hidden there.</summary>
    public sealed class AnalysisLayerEntry
    {
        internal AnalysisLayerEntry(IViewportView view) => View = view;

        /// <summary>A result's data set, e.g. a heatmap, or a visualizer drawing it, e.g. the scanpath.</summary>
        public IViewportView View { get; }

        public bool Visible { get; internal set; } = true;
    }

    /// <summary>
    /// The analysis layers of the record open, owned by the player: each a stack of views of results that a viewport
    /// shows over its render, one layer at a time. A view is at most once in a layer, and in as many layers as wanted.
    /// They last the session, as the results do: a view removed from <see cref="ViewportViews"/>, e.g. its result
    /// deleted, leaves every layer.
    /// </summary>
    public sealed class AnalysisLayers
    {
        private const string DefaultPrefsKey = "PLUME.Viewer.AfterGenerate";

        private readonly ViewportViews _views;
        private readonly string _prefsKey;
        private readonly List<AnalysisLayer> _layers = new();

        public AnalysisLayers(ViewportViews views) : this(views, DefaultPrefsKey)
        {
        }

        /// <param name="prefsKey">Where <see cref="AfterGenerate"/> is kept, e.g. one of a test.</param>
        internal AnalysisLayers(ViewportViews views, string prefsKey)
        {
            _views = views;
            _prefsKey = prefsKey;
            views.Removed += (view, _) => RemoveEverywhere(view);
        }

        /// <summary>Raised once a layer or an entry was added, removed, renamed, moved, shown or hidden.</summary>
        public event Action Changed;

        /// <summary>In the order they were added.</summary>
        public IReadOnlyList<AnalysisLayer> All => _layers;

        /// <summary>What becomes of a result once generated, kept between sessions.</summary>
        public AfterGenerate AfterGenerate
        {
            get => PlayerPrefs.GetInt(_prefsKey, 0) == (int)AfterGenerate.NewLayer
                ? AfterGenerate.NewLayer
                : AfterGenerate.Ask;
            set
            {
                PlayerPrefs.SetInt(_prefsKey, (int)value);
                Changed?.Invoke();
            }
        }

        /// <param name="name">Made unique, e.g. "Eye Gaze 1 (2)"; empty for "Layer 1".</param>
        public AnalysisLayer Add(string name = null)
        {
            var layer = new AnalysisLayer(UniqueName(name));
            _layers.Add(layer);
            Changed?.Invoke();
            return layer;
        }

        /// <summary>Removes a layer; its results stay, in their other layers too.</summary>
        public void Remove(AnalysisLayer layer)
        {
            if (_layers.Remove(layer))
                Changed?.Invoke();
        }

        /// <param name="name">Made unique; empty keeps the name it has.</param>
        public void Rename(AnalysisLayer layer, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == layer.Name)
                return;

            layer.Name = UniqueName(name, layer);
            Changed?.Invoke();
        }

        /// <summary>Adds a view on top of a layer, shown; nothing if it is in it already.</summary>
        public void AddEntry(AnalysisLayer layer, IViewportView view)
        {
            if (layer.Contains(view))
                return;

            layer.entries.Add(new AnalysisLayerEntry(view));
            Changed?.Invoke();
        }

        public void RemoveEntry(AnalysisLayer layer, IViewportView view)
        {
            var index = layer.IndexOf(view);
            if (index < 0)
                return;

            layer.entries.RemoveAt(index);
            Changed?.Invoke();
        }

        /// <summary>Moves a view of a layer to <paramref name="index"/> from the bottom, clamped to the layer.
        /// </summary>
        public void MoveEntry(AnalysisLayer layer, IViewportView view, int index)
        {
            var from = layer.IndexOf(view);
            index = Mathf.Clamp(index, 0, layer.entries.Count - 1);
            if (from < 0 || from == index)
                return;

            var entry = layer.entries[from];
            layer.entries.RemoveAt(from);
            layer.entries.Insert(index, entry);
            Changed?.Invoke();
        }

        public void SetVisible(AnalysisLayer layer, IViewportView view, bool visible)
        {
            var index = layer.IndexOf(view);
            if (index < 0 || layer.entries[index].Visible == visible)
                return;

            layer.entries[index].Visible = visible;
            Changed?.Invoke();
        }

        /// <summary>
        /// Adds a new result's view on top of the layers chosen for it and of a new layer, if named; then, unless a
        /// viewport shows one of them, the first viewport showing its render and no layer shows the first of them.
        /// </summary>
        /// <param name="newLayer">The name of a new layer to add it to, or null for none.</param>
        /// <returns>The layers it was added to, the new one last.</returns>
        public IReadOnlyList<AnalysisLayer> AddResult(IViewportView view, IEnumerable<AnalysisLayer> layers,
            string newLayer)
        {
            var chosen = layers.Where(_layers.Contains).Distinct().ToList();
            if (newLayer != null)
                chosen.Add(Add(newLayer));
            foreach (var layer in chosen)
                AddEntry(layer, view);

            var viewports = _views.Viewports;
            if (chosen.Count > 0 && !viewports.Any(viewport => chosen.Contains(viewport.Layer)) &&
                viewports.FirstOrDefault(viewport => viewport.Kind == ViewKind.Rgb && viewport.Layer == null) is
                    { } free)
                free.ShowLayer(chosen[0]);

            return chosen;
        }

        private void RemoveEverywhere(IViewportView view)
        {
            var removed = false;
            foreach (var layer in _layers)
                removed |= layer.entries.RemoveAll(entry => entry.View == view) > 0;
            if (removed)
                Changed?.Invoke();
        }

        // The name, trimmed, numbered after the others of that name, e.g. "Eye Gaze 1 (2)"; but that of renamed.
        private string UniqueName(string name, AnalysisLayer renamed = null)
        {
            bool Taken(string candidate) => _layers.Any(layer => layer != renamed && layer.Name == candidate);

            if (string.IsNullOrWhiteSpace(name))
            {
                var number = 1;
                while (Taken($"Layer {number}"))
                    number++;
                return $"Layer {number}";
            }

            name = name.Trim();
            var unique = name;
            for (var number = 2; Taken(unique); number++)
                unique = $"{name} ({number})";
            return unique;
        }
    }
}
