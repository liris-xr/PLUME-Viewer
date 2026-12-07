using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The settings of a preview's view, in a popover under its settings button. Those of a buffer view: the opacity
    /// and the view's key setting, the depth's others under Advanced. Changes apply as they are made; a click
    /// elsewhere or Escape closes it.
    /// </summary>
    public static class ViewSettingsPopover
    {
        private const string StyleSheetPath = "UI/Styles/preview";
        private const float AnchorGap = 2;

        /// <param name="anchor">The button the popover opens under.</param>
        /// <param name="changed">Called on every change, to save it.</param>
        public static void Show(VisualElement anchor, BufferViewSettings settings, Action changed)
        {
            var popover = new VisualElement();

            if (settings.CameraBuffer != null && PreviewBuffer.Unavailability is { } unavailability)
                popover.Add(new HelpBox(unavailability, HelpBoxMessageType.Warning));

            void Add<T>(VisualElement parent, BaseField<T> field, T value, Action<T> set, string tooltip = null)
            {
                field.SetValueWithoutNotify(value);
                field.tooltip = tooltip;
                field.RegisterValueChangedCallback(evt =>
                {
                    set(evt.newValue);
                    changed();
                });
                parent.Add(field);
            }

            Add(popover, new Slider("Opacity:", 0, 1) { showInputField = true }, settings.opacity,
                v => settings.opacity = v, "Blends the view over the render.");

            switch (settings.view)
            {
                case BufferView.Depth:
                    Add(popover, new ColormapField("Color map:"), settings.colormap, v => settings.colormap = v);

                    var advanced = new Foldout { text = "Advanced", value = false };
                    popover.Add(advanced);
                    Add(advanced, new EnumField("Scale:", DepthScale.Inverse), settings.scale,
                        v => settings.scale = (DepthScale)v,
                        "Inverse: detail near the camera (common in depth papers); Linear: read distances directly.");
                    var near = new FloatField("Near (m):");
                    var far = new FloatField("Far (m):");
                    Add(advanced, new DropdownField("Range:", new List<string> { "Auto", "Manual" }, 0),
                        settings.autoRange ? "Auto" : "Manual", v =>
                        {
                            settings.autoRange = v == "Auto";
                            near.SetEnabled(!settings.autoRange);
                            far.SetEnabled(!settings.autoRange);
                        }, "Auto: from the nearest to the farthest surface in view.");
                    Add(advanced, near, settings.near, v => settings.near = v);
                    Add(advanced, far, settings.far, v => settings.far = v);
                    near.SetEnabled(!settings.autoRange);
                    far.SetEnabled(!settings.autoRange);
                    break;
                case BufferView.Normals:
                    Add(popover, new DropdownField("Space:", new List<string> { "World", "View" }, 0),
                        settings.viewSpaceNormals ? "View" : "World", v => settings.viewSpaceNormals = v == "View",
                        "Shading normals as the camera rendered them, normal maps included: in world space, or in " +
                        "the camera's (+Z towards it).");
                    break;
                case BufferView.WorldPosition:
                    Add(popover, new FloatField("Cell size (m):"), settings.cellSize, v => settings.cellSize = v,
                        "The colors repeat every cell, as a grid over the world.");
                    break;
                case BufferView.LocalPosition:
                    Add(popover, new Toggle("Metric stripes:"), settings.metricStripes,
                        v => settings.metricStripes = v,
                        "Stripes every 10 cm of the object's space, rather than its bounds from black to white.");
                    break;
            }

            Show(anchor, BufferViewSettings.Name(settings.view), popover);
        }

        /// <summary>Shows <paramref name="content"/>, e.g. a result's display settings, under a title.</summary>
        /// <param name="anchor">The button the popover opens under.</param>
        public static void Show(VisualElement anchor, string title, VisualElement content)
        {
            var root = anchor.panel.visualTree;

            // Takes the clicks outside of the popover, which close it. The fields' own menus open above it.
            var overlay = new VisualElement { focusable = true };
            overlay.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            overlay.AddToClassList("view-settings__overlay");
            overlay.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == overlay)
                    overlay.RemoveFromHierarchy();
            });
            overlay.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                    overlay.RemoveFromHierarchy();
            });

            var popover = new VisualElement();
            popover.AddToClassList("view-settings");
            var titleLabel = new Label(title);
            titleLabel.AddToClassList("view-settings__title");
            popover.Add(titleLabel);
            popover.Add(content);
            overlay.Add(popover);
            root.Add(overlay);

            // Placed once laid out, the popover's size being known only then; kept inside the window.
            popover.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                var bounds = root.WorldToLocal(anchor.worldBound);
                popover.style.left = Mathf.Max(0, Mathf.Min(bounds.xMin, root.layout.width - popover.layout.width));
                popover.style.top = bounds.yMax + AnchorGap;
            });
            overlay.Focus();
        }
    }
}
