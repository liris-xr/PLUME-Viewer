using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>Color maps, from matplotlib's published tables (Google's turbo and ColorBrewer's YlOrRd and Greys
    /// among them), and Attention, a green, yellow, red ramp linear in sRGB.</summary>
    public enum Colormap
    {
        Viridis,
        Inferno,
        Magma,
        Plasma,
        Turbo,
        Cividis,
        YlOrRd,
        Greys,
        Attention
    }

    /// <summary>
    /// A field choosing a <see cref="Colormap"/>, each shown by its gradient and name, closed as in its list: a
    /// popup field styled as the others, whose list is the one of Unity's dropdowns, with the gradients.
    /// </summary>
    public sealed class ColormapField : BaseField<Colormap>
    {
        private static readonly Vector2 SwatchSize = new(60, 10);
        private const float SwatchMargin = 6;

        private readonly VisualElement _swatch = Swatch();
        private readonly Label _name = new();
        private VisualElement _menu;

        public ColormapField(string label, Colormap value = Colormap.Viridis) : this(label, new VisualElement())
        {
            SetValueWithoutNotify(value);
        }

        private ColormapField(string label, VisualElement input) : base(label, input)
        {
            AddToClassList(BasePopupField<string, string>.ussClassName);
            AddToClassList(PopupField<string>.ussClassName);
            labelElement.AddToClassList(BasePopupField<string, string>.labelUssClassName);
            input.AddToClassList(BasePopupField<string, string>.inputUssClassName);
            input.style.flexDirection = FlexDirection.Row;
            input.style.alignItems = Align.Center;
            _name.AddToClassList(BasePopupField<string, string>.textUssClassName);
            _name.style.flexGrow = 1;
            var arrow = new VisualElement();
            arrow.AddToClassList(BasePopupField<string, string>.arrowUssClassName);
            input.Add(_swatch);
            input.Add(_name);
            input.Add(arrow);

            input.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == (int)MouseButton.LeftMouse)
                    Open();
            });
            RegisterCallback<NavigationSubmitEvent>(_ => Open());
            SetValueWithoutNotify(Colormap.Viridis);
        }

        /// <summary>The colors of <paramref name="colormap"/>, from the first to the last, in a texture one texel
        /// high.</summary>
        public static Texture2D Texture(Colormap colormap) =>
            Resources.Load<Texture2D>($"Textures/Colormaps/{colormap.ToString().ToLowerInvariant()}");

        /// <summary>The first color of <paramref name="colormap"/>, that of <see cref="Texture"/>'s first texel, which
        /// the CPU cannot read.</summary>
        public static Color LowestColor(Colormap colormap) => colormap switch
        {
            Colormap.Viridis => new Color32(0x44, 0x01, 0x54, 0xFF),
            Colormap.Inferno or Colormap.Magma => new Color32(0x00, 0x00, 0x04, 0xFF),
            Colormap.Plasma => new Color32(0x0D, 0x08, 0x87, 0xFF),
            Colormap.Turbo => new Color32(0x30, 0x12, 0x3B, 0xFF),
            Colormap.Cividis => new Color32(0x00, 0x22, 0x4E, 0xFF),
            Colormap.YlOrRd => new Color32(0xFF, 0xFF, 0xCC, 0xFF),
            Colormap.Greys => new Color32(0xFF, 0xFF, 0xFF, 0xFF),
            Colormap.Attention => new Color32(0x00, 0xC8, 0x00, 0xFF),
            _ => throw new ArgumentOutOfRangeException(nameof(colormap), colormap, null)
        };

        private static string Tooltip(Colormap colormap) => colormap == Colormap.Attention
            ? "Green → yellow → red, the classic gaze heatmap look; not perceptually uniform."
            : null;

        public override void SetValueWithoutNotify(Colormap newValue)
        {
            base.SetValueWithoutNotify(newValue);
            _swatch.style.backgroundImage = Texture(newValue);
            _name.text = newValue.ToString();
            tooltip = Tooltip(newValue);
        }

        // Unity's dropdown list under the field, closed by a choice or a click elsewhere.
        private void Open()
        {
            if (_menu != null || panel == null)
                return;

            var root = panel.visualTree;
            _menu = new VisualElement();
            _menu.AddToClassList(GenericDropdownMenu.ussClassName);
            _menu.style.position = Position.Absolute;
            _menu.style.left = _menu.style.top = _menu.style.right = _menu.style.bottom = 0;
            _menu.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == _menu)
                    Close();
            });

            var input = this.Q(className: BasePopupField<string, string>.inputUssClassName);
            var bounds = root.WorldToLocal(input.worldBound);
            var outer = new VisualElement();
            outer.AddToClassList(GenericDropdownMenu.containerOuterUssClassName);
            outer.style.position = Position.Absolute;
            outer.style.left = bounds.xMin;
            outer.style.top = bounds.yMax;
            outer.style.minWidth = bounds.width;
            var inner = new VisualElement();
            inner.AddToClassList(GenericDropdownMenu.containerInnerUssClassName);
            outer.Add(inner);
            _menu.Add(outer);

            foreach (Colormap colormap in Enum.GetValues(typeof(Colormap)))
            {
                var item = new VisualElement();
                item.AddToClassList(GenericDropdownMenu.itemUssClassName);
                item.tooltip = Tooltip(colormap);
                item.style.flexDirection = FlexDirection.Row;
                item.style.alignItems = Align.Center;
                var checkmark = new VisualElement();
                checkmark.AddToClassList(GenericDropdownMenu.checkmarkUssClassName);
                // As the dropdown style shows a checked item's, whose :checked state only Unity's own lists can set.
                if (colormap == value)
                {
                    checkmark.style.display = DisplayStyle.Flex;
                    item.style.paddingLeft = 0;
                }

                var swatch = Swatch();
                swatch.style.backgroundImage = Texture(colormap);
                var name = new Label(colormap.ToString());
                name.AddToClassList(GenericDropdownMenu.labelUssClassName);
                item.Add(checkmark);
                item.Add(swatch);
                item.Add(name);
                item.RegisterCallback<PointerUpEvent>(_ =>
                {
                    value = colormap;
                    Close();
                });
                inner.Add(item);
            }

            root.Add(_menu);
        }

        private void Close()
        {
            _menu?.RemoveFromHierarchy();
            _menu = null;
        }

        private static VisualElement Swatch()
        {
            var swatch = new VisualElement { pickingMode = PickingMode.Ignore };
            swatch.style.width = SwatchSize.x;
            swatch.style.height = SwatchSize.y;
            swatch.style.flexShrink = 0;
            swatch.style.marginRight = SwatchMargin;
            return swatch;
        }
    }
}
