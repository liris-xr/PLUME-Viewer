using System;
using System.Collections.Generic;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// The Layers panel: the analysis layers, each with its results as a viewport draws them, the top one first, to
    /// show or hide, move, remove; layers added, renamed and deleted; and what becomes of a result once generated.
    /// </summary>
    internal sealed class LayersPanel : IDisposable
    {
        private const string StyleSheetPath = "UI/Styles/layers";

        private static readonly List<string> AfterGenerateChoices = new() { "Ask", "Add to a new layer" };

        private readonly AnalysisLayers _layers;
        private readonly ResultPlacement _placement;
        private readonly ViewportViews _views;
        private readonly DropdownField _afterGenerate = new("After Generate:", AfterGenerateChoices, 0)
        {
            tooltip = "What becomes of a result once generated: ask which layers to add it to, or add it to a new " +
                      "layer of its own."
        };

        private readonly Label _empty = new("No analysis layers yet. Generate a result from Window ▸ Analysis: " +
                                            "you choose then which layer to add it to. A viewport draws a layer over " +
                                            "its render, as chosen in its Analysis Layer field.");

        private readonly VisualElement _list = new();

        public LayersPanel(AnalysisLayers layers, ResultPlacement placement, ViewportViews views)
        {
            _layers = layers;
            _placement = placement;
            _views = views;
            Root.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            Root.AddToClassList("layers-panel");

            var toolbar = new VisualElement();
            toolbar.AddToClassList("layers-panel__toolbar");
            var add = new Button(() => layers.Add()) { text = "New Layer", tooltip = "Add an empty analysis layer" };
            toolbar.Add(add);
            _afterGenerate.AddToClassList("layers-panel__after-generate");
            _afterGenerate.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _afterGenerate)
                    placement.AfterGenerate = (AfterGenerate)_afterGenerate.index;
            });
            toolbar.Add(_afterGenerate);
            Root.Add(toolbar);

            _empty.AddToClassList("layers-panel__empty");
            Root.Add(_empty);
            Root.Add(_list);

            // Results are renamed too.
            layers.Changed += Draw;
            placement.Changed += Draw;
            views.Changed += Draw;
            Draw();
        }

        /// <summary>The content of its dock panel.</summary>
        public VisualElement Root { get; } = new();

        public void Dispose()
        {
            _layers.Changed -= Draw;
            _placement.Changed -= Draw;
            _views.Changed -= Draw;
        }

        private void Draw()
        {
            _afterGenerate.SetValueWithoutNotify(AfterGenerateChoices[(int)_placement.AfterGenerate]);
            _empty.style.display = _layers.All.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _list.Clear();
            foreach (var layer in _layers.All)
                _list.Add(LayerElement(layer));
        }

        private VisualElement LayerElement(AnalysisLayer layer)
        {
            var element = new VisualElement();
            element.AddToClassList("layers-panel__layer");

            var header = new VisualElement();
            header.AddToClassList("layers-panel__header");
            // Renamed once typed, not at each key.
            var name = new TextField { value = layer.Name, isDelayed = true, tooltip = "The layer's name" };
            name.AddToClassList("layers-panel__name");
            name.RegisterValueChangedCallback(evt => _layers.Rename(layer, evt.newValue));
            header.Add(name);
            header.Add(IconButton("×", "Delete this layer; its results are kept", () => _layers.Remove(layer)));
            element.Add(header);

            var entries = layer.Entries;
            if (entries.Count == 0)
            {
                var hint = new Label("Empty: add results from their cards' Add to layer menu.");
                hint.AddToClassList("layers-panel__hint");
                element.Add(hint);
            }

            // As drawn: the top one first.
            for (var i = entries.Count - 1; i >= 0; i--)
                element.Add(EntryElement(layer, entries[i], i));
            return element;
        }

        private VisualElement EntryElement(AnalysisLayer layer, AnalysisLayerEntry entry, int index)
        {
            var view = entry.View;
            var row = new VisualElement();
            row.AddToClassList("layers-panel__entry");

            var visible = new Toggle { value = entry.Visible, tooltip = "Show or hide it in this layer" };
            visible.RegisterValueChangedCallback(evt => _layers.SetVisible(layer, view, evt.newValue));
            row.Add(visible);

            var label = new Label(view.Name) { tooltip = view.Caption }.AsWritten();
            label.AddToClassList("layers-panel__entry-name");
            label.EnableInClassList("layers-panel__entry-name--hidden", !entry.Visible);
            row.Add(label);

            var up = IconButton("▲", "Draw it over the one above", () => _layers.MoveEntry(layer, view, index + 1));
            up.SetEnabled(index < layer.Entries.Count - 1);
            row.Add(up);
            var down = IconButton("▼", "Draw it under the one below", () => _layers.MoveEntry(layer, view, index - 1));
            down.SetEnabled(index > 0);
            row.Add(down);
            row.Add(IconButton("×", "Remove it from this layer; the result is kept",
                () => _layers.RemoveEntry(layer, view)));
            return row;
        }

        private static Button IconButton(string text, string tooltip, Action clicked)
        {
            var button = new Button(clicked) { text = text, tooltip = tooltip };
            button.AddToClassList("layers-panel__button");
            return button;
        }
    }
}
