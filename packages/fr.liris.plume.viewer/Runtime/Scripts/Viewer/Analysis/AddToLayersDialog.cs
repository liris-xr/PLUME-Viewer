using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Asks, once a result is generated, which analysis layers to add it to: some of those there are, a new one named
    /// after it, or none, discarding it. Escape closes it, the result kept in no layer, on its card. "Don't ask again"
    /// adds the next results to a new layer each, until changed back in the Layers panel.
    /// </summary>
    internal sealed class AddToLayersDialog
    {
        private const string StyleSheetPath = "UI/Styles/layers";

        private readonly ResultPlacement _placement;
        private readonly IViewportView _view;
        private readonly Action _discard;

        /// <param name="discard">Deletes the result.</param>
        public AddToLayersDialog(ResultPlacement placement, IViewportView view, Action discard)
        {
            _placement = placement;
            _view = view;
            _discard = discard;

            Root.AddToClassList("dialog-overlay");
            Root.AddToClassList("dialog-overlay--shown");
            Root.styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/global"));
            Root.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            // Kept from the viewer's own shortcuts meanwhile.
            Root.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                    Root.RemoveFromHierarchy();
                evt.StopPropagation();
            });

            var dialog = new VisualElement();
            dialog.AddToClassList("dialog");
            dialog.AddToClassList("add-to-layers");
            dialog.Add(Text($"{view.Name} is ready", "dialog__title"));
            dialog.Add(Text("Add it to the analysis layers a viewport draws over its render:", "dialog__text"));

            foreach (var layer in placement.Layers)
            {
                var toggle = new Toggle(layer.Name);
                toggle.AddToClassList("add-to-layers__layer");
                toggle.RegisterValueChangedCallback(_ => Refresh());
                LayerToggles.Add((layer, toggle));
                dialog.Add(toggle);
            }

            var newLayer = new VisualElement();
            newLayer.AddToClassList("add-to-layers__new");
            NewLayer.AddToClassList("add-to-layers__layer");
            NewLayer.RegisterValueChangedCallback(_ => Refresh());
            // Its name unless a layer has it, numbered then.
            NewLayerName.value = placement.Layers.Any(layer => layer.Name == view.Name) ? "" : view.Name;
            NewLayerName.AddToClassList("add-to-layers__name");
            NewLayerName.RegisterValueChangedCallback(_ => Refresh());
            newLayer.Add(NewLayer);
            newLayer.Add(NewLayerName);
            dialog.Add(newLayer);

            DontAskAgain.AddToClassList("add-to-layers__dont-ask");
            DontAskAgain.tooltip = "Changed back in the Layers panel, under After Generate.";
            dialog.Add(DontAskAgain);

            var buttons = new VisualElement();
            buttons.AddToClassList("dialog__buttons");
            DiscardButton.clicked += Discard;
            AddButton.clicked += Add;
            AddButton.AddToClassList("dialog__btn--primary");
            buttons.Add(DiscardButton);
            buttons.Add(AddButton);
            dialog.Add(buttons);
            Root.Add(dialog);
            Refresh();
        }

        /// <summary>The overlay over the window, with the dialog.</summary>
        public VisualElement Root { get; } = new() { focusable = true };

        /// <summary>One per layer there is, in their order, none ticked.</summary>
        internal List<(AnalysisLayer Layer, Toggle Toggle)> LayerToggles { get; } = new();

        /// <summary>A new layer, ticked, named after the result.</summary>
        internal Toggle NewLayer { get; } = new("New layer:") { value = true };

        internal TextField NewLayerName { get; } = new();

        internal Toggle DontAskAgain { get; } =
            new() { text = "Don't ask again: add each new result to a new layer of its own" };

        internal Button AddButton { get; } = new() { text = "Add" };
        internal Button DiscardButton { get; } = new() { text = "Discard", tooltip = "Delete the result" };

        /// <summary>Shows the dialog over <paramref name="root"/>, the root of the panel.</summary>
        public void Show(VisualElement root)
        {
            root.Add(Root);
            AddButton.Focus();
        }

        /// <summary>Adds the result to the layers ticked, as Add does.</summary>
        internal void Add()
        {
            if (!Chosen)
                return;

            KeepPreference();
            Root.RemoveFromHierarchy();
            _placement.Add(_view, LayerToggles.Where(choice => choice.Toggle.value).Select(choice => choice.Layer),
                NewLayer.value ? NewLayerName.value : null);
        }

        /// <summary>Deletes the result, as Discard does.</summary>
        internal void Discard()
        {
            KeepPreference();
            Root.RemoveFromHierarchy();
            _discard();
        }

        private void KeepPreference()
        {
            if (DontAskAgain.value)
                _placement.AfterGenerate = AfterGenerate.NewLayer;
        }

        private bool Chosen => NewLayer.value || LayerToggles.Any(choice => choice.Toggle.value);

        private void Refresh()
        {
            NewLayerName.SetEnabled(NewLayer.value);
            AddButton.SetEnabled(Chosen);
        }

        private static Label Text(string text, string className)
        {
            var label = new Label(text).AsWritten();
            label.AddToClassList(className);
            return label;
        }
    }
}
