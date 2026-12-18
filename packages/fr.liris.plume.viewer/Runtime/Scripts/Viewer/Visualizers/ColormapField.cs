using System;
using System.Collections.Generic;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Visualizers
{
    /// <summary>Color maps, from matplotlib's published tables (Google's turbo and ColorBrewer's YlOrRd and Greys
    /// among them), Attention, a green, yellow, red ramp linear in sRGB, and ColorBrewer's diverging RdBu and BrBG, for
    /// values on both sides of 0 (see <see cref="ColormapField.IsDiverging"/>).</summary>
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
        Attention,
        RdBu,
        BrBG
    }

    /// <summary>
    /// A field choosing a <see cref="Colormap"/>, each shown by its gradient and name, closed as in its menu: a
    /// popup field styled as the others, whose menu is the viewer's (see <see cref="PopupMenu"/>).
    /// </summary>
    public sealed class ColormapField : BaseField<Colormap>
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<ColormapField, UxmlTraits>
        {
        }

        public new class UxmlTraits : BaseFieldTraits<Colormap, UxmlEnumAttributeDescription<Colormap>>
        {
        }

        private static readonly Vector2 SwatchSize = new(60, 10);
        private const float SwatchMargin = 6;

        private readonly VisualElement _swatch = Swatch();
        private readonly Label _name = new();

        public ColormapField() : this(null)
        {
        }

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

        // Loaded once each: the views ask for theirs every frame, and naming one allocates.
        private static readonly Dictionary<int, Texture2D> Textures = new();

        /// <summary>The colors of <paramref name="colormap"/>, from the first to the last, in a texture one texel
        /// high.</summary>
        public static Texture2D Texture(Colormap colormap)
        {
            if (Textures.TryGetValue((int)colormap, out var texture) && texture != null)
                return texture;

            texture = Resources.Load<Texture2D>($"Textures/Colormaps/{colormap.ToString().ToLowerInvariant()}");
            Textures[(int)colormap] = texture;
            return texture;
        }

        /// <summary>Whether <paramref name="colormap"/> diverges from a neutral middle, e.g. for differences: a
        /// heatmap's auto range is then centred on 0.</summary>
        public static bool IsDiverging(Colormap colormap) => colormap is Colormap.RdBu or Colormap.BrBG;

        private static string Tooltip(Colormap colormap) => colormap == Colormap.Attention
            ? "Green → yellow → red, the classic gaze heatmap look; not perceptually uniform."
            : IsDiverging(colormap)
                ? "Diverging: for values on both sides of 0, e.g. differences. A heatmap's auto range is centred on 0."
                : null;

        public override void SetValueWithoutNotify(Colormap newValue)
        {
            base.SetValueWithoutNotify(newValue);
            _swatch.style.backgroundImage = Texture(newValue);
            _name.text = newValue.ToString();
            tooltip = Tooltip(newValue);
        }

        private void Open()
        {
            if (panel == null)
                return;

            var menu = new PopupMenu();
            foreach (Colormap colormap in Enum.GetValues(typeof(Colormap)))
            {
                var swatch = Swatch();
                swatch.style.backgroundImage = Texture(colormap);
                menu.AddItem(colormap.ToString(), colormap == value, () => value = colormap, icon: swatch,
                    tooltip: Tooltip(colormap));
            }

            menu.DropDown(this.Q(className: BasePopupField<string, string>.inputUssClassName));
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
#pragma warning restore CS0618
